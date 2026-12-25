using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Partie de Map_UI_View (voir Map_UI_View.cs) : sélection de plusieurs waypoints et déplacement groupé (carte de mission).
    //  - CTRL + clic gauche GLISSÉ : rectangle de sélection, avec ou sans mode crayon (les waypoints de terrain - décollage / atterrissage - ne sont pas pris)
    //  - CTRL + clic gauche SANS glisser : comme avant, le vol sous la souris entre dans la sélection ou en sort
    //  - Mode crayon : on tire un des waypoints choisis -> ils suivent tous (même décalage). Les vols sont recalculés par la fenêtre (Map_UI_Form.Group.cs).
    //  - Clic dans le vide (sans faire glisser la carte) ou Échap : tout est désélectionné (waypoints et vols)
    // Seuls les waypoints d'un même package sont gardés : celui qui a le plus de waypoints dans le rectangle.
    internal partial class Map_UI_View
    {
        // Package d'un vol, donné par la fenêtre : texte affiché ("Pack 2 (blue)"), "" = pas de package (le vol est seul)
        public Func<string, string> PackageOf;

        // Déplacement groupé : début (les waypoints choisis), pendant (décalage x, y en mètres depuis le début), fin
        public event Action<List<WpPick>> GroupMoveStarted;
        public event Action<double, double> GroupMoving;
        public event Action GroupMoveDropped;

        // Déplacement d'un seul waypoint : envoyé juste avant son premier mouvement (la fenêtre garde sa position pour Ctrl+Z)
        public event Action<string, int> WaypointDragStarting;

        // Un waypoint choisi : nom du vol, numéro du waypoint dans le vol
        internal class WpPick
        {
            public string Flight = "";
            public int Index;
        }

        private readonly List<WpPick> _wpGroup = new List<WpPick>();
        private string _wpGroupText = "";
        private bool _boxDown, _boxOn, _groupHooked;
        private Point _boxEnd;
        private const int BoxMinPx = 5;         // en dessous de 5 pixels de glissé : c'est un clic, pas un rectangle

        // Déplacement groupé en cours
        private bool _grpDown, _grpMoved;
        private double _grpX0, _grpY0;          // position (monde) de la souris au début
        private readonly HashSet<string> _grpFlights = new HashSet<string>();
        private bool _singleNoted;              // WaypointDragStarting déjà envoyé pour ce clic

        internal List<WpPick> WpGroup { get { return _wpGroup; } }

        // Vide la sélection de waypoints (les vols restent sélectionnés). Appelé aussi par la fenêtre après un ajout / une suppression.
        public void ClearWpGroup()
        {
            if (_wpGroup.Count == 0) return;
            _wpGroup.Clear();
            _wpGroupText = "";
            Invalidate();
        }

        // Tout désélectionner : waypoints choisis, vols, anneau du waypoint
        private void ClearAllSelection()
        {
            _wpGroup.Clear();
            _wpGroupText = "";
            _selWpFlight = "";
            _selWpIndex = -1;
            bool had = _selSet.Count > 0;
            _selSet.Clear();
            _selectedFlight = "";
            Invalidate();
            if (had) FlightsSelected?.Invoke(new List<string>());
        }

        // Vol dont les tracés bougent pendant le déplacement groupé (dessinés par-dessus l'image mémorisée, voir OnPaint)
        private bool InGroupDrag(string flight)
        {
            return _grpDown && _grpMoved && _grpFlights.Contains(flight);
        }

        // Un des waypoints choisis est-il sous la souris ?
        private bool HitGroupWp(Point p)
        {
            List<Map_Drawing> list;
            if (_wpGroup.Count == 0 || !_shownGroups.Contains("plans") || !_drawingGroups.TryGetValue("plans", out list)) return false;

            var want = new HashSet<string>();
            foreach (WpPick w in _wpGroup) want.Add(w.Flight + "|" + w.Index);

            foreach (Map_Drawing d in list)
            {
                if (d.Kind != "Marker" || d.Points.Count == 0 || !want.Contains(d.Name + "|" + d.Index)) continue;
                PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                if (!Finite(q)) continue;
                float dx = q.X - p.X, dy = q.Y - p.Y;
                if (Math.Sqrt(dx * dx + dy * dy) < Math.Max(9f, MarkerPx(d))) return true;
            }
            return false;
        }

        // Début du clic gauche (après _downPoint). true = le clic est pris ici (rectangle ou déplacement groupé : la carte ne bouge pas)
        private bool GroupMouseDown(MouseEventArgs e)
        {
            if (!_groupHooked)
            {
                // Échap : tout est désélectionné (OnKeyDown appelle base.OnKeyDown, qui envoie cet événement)
                _groupHooked = true;
                KeyDown += (s, k) => { if (k.KeyCode == Keys.Escape && _wpGroup.Count > 0) ClearAllSelection(); };
            }

            _boxDown = false;
            _boxOn = false;
            _grpDown = false;
            _grpMoved = false;
            _singleNoted = false;
            if (e.Button != MouseButtons.Left) return false;
            if (_rulerEnabled || _drawTool != "" || _parkAdd || _spread != null) return false;
            if (!_shownGroups.Contains("plans") || !_drawingGroups.ContainsKey("plans")) return false;

            // CTRL : rectangle (ou CTRL + clic simple, décidé au relâcher)
            if ((ModifierKeys & Keys.Control) == Keys.Control)
            {
                _boxDown = true;
                _boxEnd = e.Location;
                return true;
            }

            // Mode crayon : un des waypoints choisis sous la souris -> déplacement groupé
            if (_moveEnabled && HitGroupWp(e.Location))
            {
                _grpDown = true;
                ToWorld(e.X, e.Y, out _grpX0, out _grpY0);
                _grpFlights.Clear();
                foreach (WpPick w in _wpGroup) _grpFlights.Add(w.Flight);
                return true;
            }
            return false;
        }

        // La souris bouge. true = c'est pris ici (rectangle ou déplacement groupé : la carte ne bouge pas)
        private bool GroupMouseMove(MouseEventArgs e)
        {
            if (_grpDown)
            {
                if (e.Button != MouseButtons.Left) { EndGroupDrag(); return false; }       // bouton relâché hors de la carte

                if (!_grpMoved)
                {
                    if (Math.Abs(e.X - _downPoint.X) <= 3 && Math.Abs(e.Y - _downPoint.Y) <= 3) return true;    // pas encore un glissé
                    _grpMoved = true;
                    GroupMoveStarted?.Invoke(_wpGroup.Select(w => new WpPick { Flight = w.Flight, Index = w.Index }).ToList());
                    BuildGroupCache();
                }

                double wx, wy;
                ToWorld(e.X, e.Y, out wx, out wy);
                GroupMoving?.Invoke(wx - _grpX0, wy - _grpY0);
                return true;
            }

            if (_boxDown)
            {
                if (e.Button != MouseButtons.Left)
                {
                    // bouton relâché hors de la carte : on abandonne le rectangle
                    _boxDown = false;
                    _boxOn = false;
                    Invalidate();
                    return false;
                }

                if (!_boxOn && (Math.Abs(e.X - _downPoint.X) >= BoxMinPx || Math.Abs(e.Y - _downPoint.Y) >= BoxMinPx))
                    _boxOn = true;
                _boxEnd = e.Location;
                if (_boxOn) Invalidate();
                return true;
            }

            // Déplacement d'un seul waypoint (Map_UI_View.MouseMove.cs) qui va commencer : la fenêtre note sa position (Ctrl+Z)
            if (e.Button == MouseButtons.Left && _dragFlight != "" && !_singleNoted)
            {
                _singleNoted = true;
                WaypointDragStarting?.Invoke(_dragFlight, _dragIndex);
            }
            return false;
        }

        // Fin du déplacement groupé
        private void EndGroupDrag()
        {
            bool moved = _grpMoved;
            _grpDown = false;
            _grpMoved = false;
            _grpFlights.Clear();
            _dragInfo = "";
            DropDragCache();
            Invalidate();
            if (moved) GroupMoveDropped?.Invoke();
        }

        // Bouton relâché. true = fini ici
        private bool GroupMouseUp(MouseEventArgs e)
        {
            if (_grpDown && e.Button == MouseButtons.Left)
            {
                bool moved = _grpMoved;
                EndGroupDrag();
                return moved;           // pas de glissé : simple clic sur un waypoint choisi, la suite (fiche du waypoint) se fait comme avant
            }

            if (_boxDown && e.Button == MouseButtons.Left)
            {
                bool drawn = _boxOn;
                _boxDown = false;
                _boxOn = false;
                if (drawn)
                {
                    PickInBox(Rect(_downPoint, e.Location));
                    return true;
                }
                return false;           // pas de glissé : c'est un CTRL + clic, la suite (vol ajouté / retiré de la sélection) se fait comme avant
            }

            // Pas de sélection de waypoints, carte déplacée, CTRL, ou un autre glissé en cours (waypoint seul, dessin, place, piste) : rien ici
            if (_wpGroup.Count == 0 || _panning || (ModifierKeys & Keys.Control) == Keys.Control) return false;
            if (_dragFlight != "" || _drawGrab || _parkDrag != null || _rwDrag != null) return false;

            if (e.Button == MouseButtons.Right)
            {
                ClearWpGroup();
                return false;
            }
            if (e.Button != MouseButtons.Left || HitGroupWp(e.Location)) return false;     // clic sur un waypoint choisi : la sélection reste

            // Clic dans le vide (ou ailleurs) : tout est désélectionné, ce clic ne fait rien d'autre
            ClearAllSelection();
            return true;
        }

        private static Rectangle Rect(Point a, Point b)
        {
            return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
        }

        // Pendant le déplacement groupé : la scène SANS les vols du groupe est dessinée une seule fois dans une image (comme BuildDragCache
        // pour un seul vol). Les vols du groupe sont redessinés par-dessus à chaque mouvement (OnPaint) -> fluide.
        private void BuildGroupCache()
        {
            DropDragCache();
            List<Map_Drawing> list;
            if (Width < 2 || Height < 2 || !_drawingGroups.TryGetValue("plans", out list)) return;

            _drawingGroups["plans"] = list.Where(d => !_grpFlights.Contains(d.Name)).ToList();
            _cacheSkip = "\u0001";          // pas d'anneau ni d'aide de glissé dans l'image (ils sont dessinés par-dessus)
            try
            {
                _dragCache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
                using (Graphics g2 = Graphics.FromImage(_dragCache))
                    PaintScene(g2);
            }
            catch (Exception ex)
            {
                DropDragCache();            // sans image : la carte est redessinée en entier, plus lent mais juste
                DCE_Manager.Utils.FormUtils.LogRegister("Map_UI_View | image du déplacement groupé : " + ex.Message);
            }
            finally
            {
                _drawingGroups["plans"] = list;
                _cacheSkip = "";
            }
        }

        // Les waypoints dans le rectangle, puis on ne garde que ceux du package le plus représenté
        private void PickInBox(Rectangle r)
        {
            _wpGroup.Clear();
            _wpGroupText = "";
            List<Map_Drawing> list;
            if (!_drawingGroups.TryGetValue("plans", out list)) { Invalidate(); return; }

            var byPack = new Dictionary<string, List<WpPick>>();
            var order = new List<string>();
            var seen = new HashSet<string>();
            int total = 0;
            foreach (Map_Drawing d in list)
            {
                if (d.Kind != "Marker" || d.Points.Count == 0 || d.Text == "airfield" || d.Name == "") continue;
                PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                if (!Finite(q) || !r.Contains((int)q.X, (int)q.Y)) continue;
                if (!seen.Add(d.Name + "|" + d.Index)) continue;

                string pack = PackageOf != null ? (PackageOf(d.Name) ?? "") : "";
                string key = pack != "" ? "P|" + pack : "F|" + d.Name;        // sans package : le vol est seul
                List<WpPick> l;
                if (!byPack.TryGetValue(key, out l))
                {
                    l = new List<WpPick>();
                    byPack[key] = l;
                    order.Add(key);
                }
                l.Add(new WpPick { Flight = d.Name, Index = d.Index });
                total++;
            }

            if (total == 0) { Invalidate(); return; }

            // Le package qui a le plus de waypoints dans le rectangle (à égalité : le premier trouvé)
            string best = order[0];
            foreach (string k in order)
                if (byPack[k].Count > byPack[best].Count) best = k;

            _wpGroup.AddRange(byPack[best].OrderBy(p => p.Flight, StringComparer.Ordinal).ThenBy(p => p.Index));
            int ignored = total - _wpGroup.Count;
            int nbFlights = _wpGroup.Select(p => p.Flight).Distinct().Count();
            string who = best.StartsWith("P|", StringComparison.Ordinal) ? best.Substring(2)
                : (FlightLabel != null ? FlightLabel(_wpGroup[0].Flight) : _wpGroup[0].Flight);

            _wpGroupText = _wpGroup.Count + " waypoint(s) selected in " + nbFlights + " flight(s) - " + who
                + (ignored > 0 ? "\n" + ignored + " waypoint(s) left out: other package" : "")
                + (_moveEnabled ? "\nDrag one of them to move them all" : "\nPencil mode: drag one of them to move them all")
                + "\nEsc or a click on the map = clear the selection";

            // Les vols concernés passent en surbrillance (comme une sélection de vols)
            _selSet.Clear();
            foreach (WpPick p in _wpGroup) _selSet.Add(p.Flight);
            _selectedFlight = _wpGroup[_wpGroup.Count - 1].Flight;
            Invalidate();
            FlightsSelected?.Invoke(_selSet.ToList());
        }

        // Rectangle en cours, anneau doré autour de chaque waypoint choisi, petit texte en haut au milieu
        private void DrawWpGroup(Graphics g)
        {
            if (_cacheSkip != "") return;       // image mémorisée d'un glissé en cours : dessiné par-dessus, pas dedans

            if (_boxDown && _boxOn)
            {
                Rectangle r = Rect(_downPoint, _boxEnd);
                using (var fill = new SolidBrush(Color.FromArgb(40, 255, 215, 0))) g.FillRectangle(fill, r);
                using (var pen = new Pen(Color.Gold, 1.5f) { DashStyle = DashStyle.Dash }) g.DrawRectangle(pen, r);
            }

            if (_wpGroup.Count == 0) return;

            List<Map_Drawing> list;
            if (!_shownGroups.Contains("plans") || !_drawingGroups.TryGetValue("plans", out list)) return;

            var want = new HashSet<string>();
            foreach (WpPick p in _wpGroup) want.Add(p.Flight + "|" + p.Index);

            using (var back = new Pen(Color.FromArgb(200, 0, 0, 0), 4.5f))
            using (var ring = new Pen(Color.Gold, 2.5f))
            {
                foreach (Map_Drawing d in list)
                {
                    if (d.Kind != "Marker" || d.Points.Count == 0 || !want.Contains(d.Name + "|" + d.Index)) continue;
                    PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (!Finite(q) || q.X < -30 || q.Y < -30 || q.X > Width + 30 || q.Y > Height + 30) continue;
                    float rr = Math.Max(11f, MarkerPx(d) + 5f);
                    g.DrawEllipse(back, q.X - rr, q.Y - rr, 2 * rr, 2 * rr);
                    g.DrawEllipse(ring, q.X - rr, q.Y - rr, 2 * rr, 2 * rr);
                }
            }

            if (_wpGroupText == "" || _grpMoved) return;        // pendant le glissé : l'aide près de la souris suffit
            SizeF sz = g.MeasureString(_wpGroupText, _fontBold);
            float bx = (Width - sz.Width) / 2f - 6, by = 40;
            using (var bb = new SolidBrush(Color.FromArgb(215, 20, 20, 20)))
                g.FillRectangle(bb, bx, by, sz.Width + 12, sz.Height + 6);
            g.DrawString(_wpGroupText, _fontBold, Brushes.Gold, bx + 6, by + 3);
        }
    }
}
