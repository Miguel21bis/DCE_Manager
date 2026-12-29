using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_UI_Form : zones et dessins - souris, clavier, formes, points liés, aimant, Ctrl+Z
    internal partial class Map_UI_Form : Form
    {
        // Une zone importée est choisie : le dessin remplace sa forme (nom, camp et points d'origine gardés).
        // Pattern sur un point ou un pattern : le centre reste, un seul clic place la Station 1.
        private void StartShape(string shape)
        {
            Map_Zone target = _zoneMode == 2 ? _zoneRedraw : _zoneSel;
            if (!_showDce) _chkShowDce.Checked = true;
            // une zone choisie (pas déjà un pattern) le devient tout de suite, autour de son centre
            if (shape == "pattern" && ZoneCanEdit && target != null && !target.InMission && !target.Pattern && target.Type == _cat)
            {
                ConvertToPattern(target);
                return;
            }
            _zoneShape = shape;
            StartZoneMode(2);
            if (_zoneMode != 2 || target == null || target.InMission || target.Type != _cat) return;
            if (target.Origin.Count == 0 || shape == "pattern") return;
            _zoneRedraw = target;
            double[] c = target.Center();
            _zoneMx = c[0]; _zoneMy = c[1];
            _lblStatus.Text = "The new drawing replaces the shape of " + target.Name + ". Esc = keep the old shape.";
            UpdateZoneUi();
            RefreshZones();
        }

        private Map_Zone NewPattern(double[] station1, double[] station2)
        {
            var z = new Map_Zone { Type = _cat, ShowInGame = true, Pattern = true };
            z.Geo.Tool = "line";
            z.Geo.Points.Add(station1);
            z.Geo.Points.Add(station2);
            return z;
        }

        private const double PatternDefault = 18520;            // 10 Nm

        // Pattern neuf : centré sur (x, y), Station 1 au nord
        private Map_Zone NorthPattern(double x, double y)
        {
            List<double[]> s = Map_Zones.PatternStations(x, y, 0, PatternDefault);
            return NewPattern(s[0], s[1]);
        }

        // La zone garde son nom, son camp et ses points d'origine ; seule sa forme change
        private void ConvertToPattern(Map_Zone z)
        {
            double[] c = z.Center();
            PushZoneUndo();
            z.Geo = NorthPattern(c[0], c[1]).Geo;
            z.Pattern = true;
            z.Radius2 = z.Angle = 0;
            StartZoneMode(1);
            _zoneSels.Clear();
            _zoneSels.Add(z);
            RefreshZoneList();
            ZoneChanged();
            _lblStatus.Text = z.Name + " is now a pattern. Drag an end to change it. Ctrl+Z = undo.";
        }

        // Bout d'un pattern sous la souris (0 = Station 1, 1 = Station 2, -1 = aucun) : la station et tout son demi-tour.
        // La moitié centrale reste libre pour déplacer l'ensemble.
        private static int PatternEnd(Map_Zone z, double x, double y, double tol)
        {
            double[] c = z.Center();
            if (Distance(c, x, y) < Map_Zones.PatternLength(z) * 0.3) return -1;
            double axis = Map_Zones.PatternAxis(z) * Math.PI / 180, r = Map_Zones.PatternHalfWidth(z);
            for (int end = 0; end < 2; end++)
            {
                double[] s = z.Geo.Points[end];
                double way = end == 0 ? 1 : -1;
                double ux = way * Math.Cos(axis), uy = way * Math.Sin(axis);
                double t = Math.Max(0, Math.Min(r, (x - s[0]) * ux + (y - s[1]) * uy));       // de la station à la pointe du demi-tour
                if (Distance(new[] { s[0] + t * ux, s[1] + t * uy }, x, y) <= 1.5 * tol) return end;
            }
            return -1;
        }

        // Point ou rayon de la zone sous la souris (-2 = rayon d'un cercle)
        private static int HandleAt(Map_Zone z, double x, double y, double tol)
        {
            return z.Pattern ? PatternEnd(z, x, y, tol) : z.Geo.HitHandle(x, y, tol);
        }

        private static string PatternText(Map_Zone z)
        {
            return (Math.Round(Map_Zones.PatternAxis(z)) % 360).ToString("000") + "° / " + Map_Units.Dist(Map_Zones.PatternLength(z));
        }

        // ------------------------------------------------------------------
        //  Dessins libres : mêmes gestes que les zones
        // ------------------------------------------------------------------

        private void CampaignDrawHelp()
        {
            if (_drawTool != "select") return;
            const string t = "Ctrl + click = choose a drawing. Drag it = move it, drag elsewhere = move the map. Drag a diamond = move a point. Right-click = menu (add or delete a point, copy). Delete key.";
            if (_lblDrawHelp.Text != t) _lblDrawHelp.Text = t;
        }

        private void OnCampaignDrawClicked(double x, double y, double metersPerPixel)
        {
            if (_drawTool != "select") { OnDrawClicked(x, y, metersPerPixel); return; }
            if ((Control.ModifierKeys & Keys.Control) == Keys.Control)
            {
                Map_DrawItem hit = PickDraw(x, y, 10 * metersPerPixel);
                SelectDraw(ReferenceEquals(hit, _drawSel) ? null : hit);
            }
            else
            {
                SelectDraw(null);
                _view.PickBaseAt(x, y);
            }
            RefreshDraft();
        }

        private void OnCampaignDrawMoved(double x, double y)
        {
            if (_drawTool != "select") { OnDrawMoved(x, y); return; }
            _drawMx = x; _drawMy = y; _drawHasMouse = true;        // pour le clic droit et Ctrl+V (le curseur est choisi ici)
            double tol = 10 * DrawMetersPerPixel();
            Cursor c = Cursors.Default;
            if (_drawSel != null)
            {
                int h = _drawSel.HitHandle(x, y, tol);
                if (h == -2) c = Cursors.SizeWE;
                else if (h >= 0) c = Cursors.Hand;
                else if (_drawSel.Distance(x, y) <= tol) c = Cursors.SizeAll;
            }
            if (_view.Cursor != c) _view.Cursor = c;
        }

        private bool OnCampaignDrawDragStart(double x, double y, double metersPerPixel)
        {
            if (_drawTool != "select" || (Control.ModifierKeys & Keys.Control) == Keys.Control) return false;
            double tol = 10 * metersPerPixel;
            if (_drawSel == null || !DrawShown(_drawSel)) return false;                  // la carte glisse
            if (_drawSel.HitHandle(x, y, tol) != -1) return OnDrawDragStart(x, y, metersPerPixel);   // un point ou le rayon
            if (_drawSel.Distance(x, y) > tol) return false;

            _dragMode = 1;
            _dragMoved = false;
            _dragX = x; _dragY = y;
            _dragTol = 3 * metersPerPixel;
            return true;
        }

        private void OnCampaignDrawDragMove(double x, double y)
        {
            if (_drawSel == null || _dragMode == 0) return;
            if (!_liveDrag && Math.Sqrt((x - _dragX) * (x - _dragX) + (y - _dragY) * (y - _dragY)) >= _dragTol)
            {
                // le fond est mémorisé sans le dessin tiré
                var others = new List<Map_Drawing>();
                foreach (Map_DrawItem it in _drawItems)
                    if (DrawShown(it) && !ReferenceEquals(it, _drawSel)) others.AddRange(it.ToDrawings(false, 0, 0));
                _view.SetDrawings("draft", others);
                _view.BeginLive();
                _liveDrag = true;
            }
            OnDrawDragMove(x, y);
            if (!_liveDrag) return;
            var live = new List<Map_Drawing>();
            live.AddRange(_drawSel.SelectionUnder());
            live.AddRange(_drawSel.ToDrawings(false, 0, 0));
            live.AddRange(_drawSel.SelectionOver(_drawSelPt));
            _view.SetLive(live);
        }

        private void OnCampaignDrawDragEnd()
        {
            EndLiveDrag();
            OnDrawDragEnd();
            RefreshDraft();
        }

        private void EndLiveDrag()
        {
            if (!_liveDrag) return;
            _liveDrag = false;
            _zoneMoving.Clear();
            _view.EndLive();
        }

        // Branche / débranche les réceptions de l'outil de dessin (Map_UI_Form.Draw.cs, BuildDrawPanel)
        private void ListenDrawTools(bool on)
        {
            _view.DrawClicked -= OnDrawClicked;
            _view.DrawMoved -= OnDrawMoved;
            _view.DrawDragStart -= OnDrawDragStart;
            _view.DrawDragMove -= OnDrawDragMove;
            _view.DrawDragEnd -= OnDrawDragEnd;
            _view.DrawClicked -= OnCampaignDrawClicked;
            _view.DrawMoved -= OnCampaignDrawMoved;
            _view.DrawRightClicked -= OnDrawRightClick;
            _view.DrawKey -= OnDrawKey;
            _view.DrawDragStart -= OnCampaignDrawDragStart;
            _view.DrawDragMove -= OnCampaignDrawDragMove;
            _view.DrawDragEnd -= OnCampaignDrawDragEnd;
            if (!on) return;
            _view.DrawClicked += OnCampaignDrawClicked;
            _view.DrawMoved += OnCampaignDrawMoved;
            _view.DrawRightClicked += OnDrawRightClick;
            _view.DrawKey += OnDrawKey;
            _view.DrawDragStart += OnCampaignDrawDragStart;
            _view.DrawDragMove += OnCampaignDrawDragMove;
            _view.DrawDragEnd += OnCampaignDrawDragEnd;
        }

        // ------------------------------------------------------------------
        //  Souris et clavier (abonnés seulement pendant qu'on modifie ou dessine)
        // ------------------------------------------------------------------

        private void StartZoneMode(int mode)
        {
            if (!ZoneCanEdit || !ZoneCat) return;
            StopZoneMode(false);
            SetDrawTool("");            // les outils de dessin lâchent la souris
            SelectDraw(null);
            RefreshDraft();
            _chkRuler.Checked = false;

            _zoneMode = mode;
            // L'outil de dessin ne doit rien recevoir pendant ce temps (sinon Retour arrière effacerait aussi un dessin)
            ListenDrawTools(false);
            _view.DrawClicked += OnZoneClicked;
            _view.DrawMoved += OnZoneMouse;
            _view.DrawRightClicked += OnZoneRightClick;
            _view.DrawKey += OnZoneKey;
            _view.DrawDragStart += OnZoneDragStart;
            _view.DrawDragMove += OnZoneDragMove;
            _view.DrawDragEnd += OnZoneDragEnd;
            _view.DrawTool = mode == 1 ? "select" : "zone";
            _view.Focus();

            if (mode != 1) SelectZone(null);
            UpdateZoneUi();
            SyncTools();
        }

        // releaseMouse = false : un outil de dessin vient de prendre la carte, on ne touche pas à _view.DrawTool
        private void StopZoneMode(bool releaseMouse)
        {
            if (_zoneMode == 0) return;
            _zoneMode = 0;
            if (_zoneRedraw != null) _lblStatus.Text = "";
            _zoneNew = null;
            _zoneRedraw = null;
            _zoneDrag = 0;
            _zoneLinks.Clear();
            EndLiveDrag();
            _view.DrawClicked -= OnZoneClicked;
            _view.DrawMoved -= OnZoneMouse;
            _view.DrawRightClicked -= OnZoneRightClick;
            _view.DrawKey -= OnZoneKey;
            _view.DrawDragStart -= OnZoneDragStart;
            _view.DrawDragMove -= OnZoneDragMove;
            _view.DrawDragEnd -= OnZoneDragEnd;
            ListenDrawTools(true);
            if (releaseMouse) { _view.DrawTool = ""; _view.Cursor = Cursors.Default; }

            UpdateZoneUi();
            RefreshZones();
            SyncTools();
        }

        private void OnZoneClicked(double x, double y, double metersPerPixel)
        {
            if (_zoneMode == 1)
            {
                if ((Control.ModifierKeys & Keys.Control) == Keys.Control) ToggleZone(PickZone(x, y, 10 * metersPerPixel));
                else
                {
                    SelectZone(null);                   // clic simple ailleurs : on désélectionne
                    _view.PickBaseAt(x, y);             // les bases restent cliquables
                }
                return;
            }
            if (_zoneMode == 3)
            {
                Map_Zone hit = PickZone(x, y, 10 * metersPerPixel);
                if (hit == null) return;
                SelectZone(hit);
                DeleteZones(false);
                _lblStatus.Text = "Zone " + hit.Name + " deleted. Ctrl+Z to get it back.";
                return;
            }
            if (_zoneMode != 2) return;
            if (_zoneShape == "pattern") { PatternClick(x, y, metersPerPixel); return; }
            if (_zoneShape != "circle") Magnet(ref x, ref y, 10 * metersPerPixel, null);
            else if (_zoneNew == null) SnapOrigin(ref x, ref y, 10 * metersPerPixel, null);

            if (_zoneNew == null)
            {
                _zoneNew = new Map_Zone { Type = _cat, ShowInGame = true };
                _zoneNew.Geo.Tool = _zoneShape;
                _zoneNew.Geo.Points.Add(new[] { x, y });
                if (_zoneShape == "marker") FinishZone();
                else RefreshZones();
                return;
            }

            if (_zoneNew.Geo.Tool == "circle")
            {
                double dx = x - _zoneNew.Geo.Points[0][0], dy = y - _zoneNew.Geo.Points[0][1];
                double r = Math.Round(Math.Sqrt(dx * dx + dy * dy));
                if (r < 1) return;
                _zoneNew.Geo.Radius = r;
                FinishZone();
                return;
            }

            _zoneNew.Geo.Points.Add(new[] { x, y });
            RefreshZones();
        }

        private void PatternClick(double x, double y, double metersPerPixel)
        {
            SnapOrigin(ref x, ref y, 10 * metersPerPixel, null);
            _zoneNew = NorthPattern(x, y);
            FinishZone();
        }

        // La forme est complète : elle reçoit un nom libre, puis on passe en modification
        private void FinishZone()
        {
            if (_zoneNew == null) return;
            Map_DrawItem g = _zoneNew.Geo;
            bool pattern = _zoneNew.Pattern;
            if ((g.Tool == "polygon" && g.Points.Count < 3) || (g.Tool == "line" && g.Points.Count < 2) || (g.Tool == "circle" && g.Radius < 1))
            {
                _lblStatus.Text = "This shape needs more points. Click to add one, or press Esc to cancel.";
                return;
            }

            if (_zoneRedraw != null && _campZones.Contains(_zoneRedraw))
            {
                Map_Zone old = _zoneRedraw;
                PushZoneUndo();
                if (!pattern && (g.Tool == "line" || g.Tool == "polygon"))
                    foreach (double[] p in g.Points) StickToEdges(p[0], p[1]);
                old.Geo = g;
                old.Pattern = pattern;
                old.Radius2 = old.Angle = 0;
                StartZoneMode(1);
                _zoneSels.Clear();
                _zoneSels.Add(old);
                RefreshZoneList();
                ZoneChanged();
                return;
            }

            string prefix = CurZoneType[2];
            int n = 1;
            while (_campZones.Any(q => string.Equals(q.Name, prefix + n, StringComparison.OrdinalIgnoreCase))) n++;
            Map_Zone z = _zoneNew;
            z.Name = prefix + n;
            if (z.Type == "aaa") z.ShowInGame = false;     // la DCA ne se lit pas sur la carte F10 (case de la fiche pour la montrer)
            SetZoneArmy(z);
            _zoneNew = null;
            PushZoneUndo();
            if (!pattern && (g.Tool == "line" || g.Tool == "polygon"))
                foreach (double[] p in g.Points) StickToEdges(p[0], p[1]);
            _campZones.Add(z);

            StartZoneMode(1);
            _zoneSels.Clear();
            _zoneSels.Add(z);
            RefreshZoneList();
            ZoneChanged();
        }

        private void OnZoneMouse(double x, double y)
        {
            if (_zoneMode == 2 && _zoneShape != "circle" && _zoneShape != "pattern") Magnet(ref x, ref y, 10 * DrawMetersPerPixel(), null);
            _zoneMx = x; _zoneMy = y;
            if (_zoneNew != null)
            {
                RefreshZones();                          // le trait suit la souris
            }
            else if (_zoneMode == 1 && _zoneDrag == 0) UpdateZoneCursor(x, y);
        }

        // Main sur un point de la zone choisie, 4 flèches sur une zone choisie (on peut la tirer)
        private void UpdateZoneCursor(double x, double y)
        {
            double tol = 10 * DrawMetersPerPixel();
            int h = _zoneSel == null ? -1 : HandleAt(_zoneSel, x, y, tol);
            Cursor c = h == -2 ? Cursors.SizeWE : h >= 0 ? Cursors.Hand
                : _zoneSels.Any(z => ZoneDistance(z, x, y) <= tol) ? Cursors.SizeAll : Cursors.Default;
            if (_view.Cursor != c) _view.Cursor = c;
        }

        // Pendant le dessin : termine la forme. En modification : menu du point ou du bord de la zone choisie.
        private void OnZoneRightClick()
        {
            if (_zoneMode == 2) { FinishZone(); return; }

            double x = _zoneMx, y = _zoneMy, tol = 10 * DrawMetersPerPixel();
            // Clic droit sur un point lié sans avoir choisi la zone : on la choisit
            if (_zoneSel == null || _zoneSel.Geo.HitHandle(x, y, tol) < 0)
            {
                Map_Zone shared = !_showDce ? null : PointZones().FirstOrDefault(z => z.Geo.Points.Any(p => Distance(p, x, y) <= tol && LinkedPoints(z, p[0], p[1]).Count > 0));
                if (shared != null) SelectZone(shared);
            }
            _zoneMenu.Items.Clear();
            if (_zoneMode == 1) AddSelectItems(x, y, tol);
            AddPointItems(x, y, tol);
            if (_zoneMenu.Items.Count > 0) _zoneMenu.Show(Cursor.Position);
        }

        // Plusieurs éléments superposés : on les liste, celui survolé s'allume sur la carte
        private void AddSelectItems(double x, double y, double tol)
        {
            List<Map_Zone> under = PickList(x, y, tol);
            if (under.Count < 2) return;
            _zoneMenu.Items.Add(new ToolStripMenuItem("Select  (Ctrl = add to the choice)") { Enabled = false });
            foreach (Map_Zone item in under.Take(20))
            {
                Map_Zone z = item;
                string text = (z.InMission ? "[mission] " : "") + z.Name + " (" + z.Shape + ")";
                if (!z.InMission) text += "  - " + CategoryName(z.Type);
                var choice = new ToolStripMenuItem(text) { Checked = _zoneSels.Contains(z) };
                choice.MouseEnter += (s, e) => { _zoneHover = z; RefreshZones(); };
                choice.MouseLeave += (s, e) => { _zoneHover = null; RefreshZones(); };
                choice.Click += (s, e) => ChooseZone(z);
                _zoneMenu.Items.Add(choice);
            }
        }

        private void ChooseZone(Map_Zone z)
        {
            _zoneHover = null;
            bool add = (Control.ModifierKeys & Keys.Control) == Keys.Control;
            if (!add) SelectZone(z);
            else if (!_zoneSels.Contains(z)) ToggleZone(z);
            else RefreshZones();
        }

        // Ajouter / retirer / séparer des points de la zone choisie
        private void AddPointItems(double x, double y, double tol)
        {
            if (_zoneSel == null || _zoneSel.Pattern || _zoneSel.InMission) return;      // 2 stations / zone DCS : pas de points à ajouter
            Map_DrawItem g = _zoneSel.Geo;
            int h = g.HitHandle(x, y, tol);
            double[] pr = null;
            int seg = h >= 0 ? -1 : g.NearestSegment(x, y, tol, out pr);
            if (h < 0 && seg < 0) return;

            if (_zoneMenu.Items.Count > 0) _zoneMenu.Items.Add(new ToolStripSeparator());
            if (h >= 0)
            {
                _zoneSelPt = h;
                RefreshZones();
                if (LinkedPoints(_zoneSel, g.Points[h][0], g.Points[h][1]).Count > 0 && (g.Tool == "line" || g.Tool == "polygon"))
                {
                    var split = new ToolStripMenuItem("Separate the points");
                    split.Click += (s, e) => SeparatePoints();
                    _zoneMenu.Items.Add(split);
                }
                var del = new ToolStripMenuItem("Delete this point") { Enabled = g.CanRemovePoint };
                del.Click += (s, e) => DeleteZonePoint();
                _zoneMenu.Items.Add(del);
            }
            else
            {
                double[] point = pr;
                var add = new ToolStripMenuItem("Add a point here");
                add.Click += (s, e) =>
                {
                    PushZoneUndo();
                    double[] a = g.Points[seg], b = g.Points[(seg + 1) % g.Points.Count];
                    InsertOnSharedEdge(_zoneSel, a, b, point);
                    g.Points.Insert(seg + 1, point);
                    _zoneSelPt = seg + 1;
                    ZoneChanged();
                };
                _zoneMenu.Items.Add(add);
            }
        }

        private void DeleteZonePoint()
        {
            if (_zoneSel == null || _zoneSelPt < 0 || _zoneSelPt >= _zoneSel.Geo.Points.Count) return;
            if (!_zoneSel.Geo.CanRemovePoint)
            {
                _lblStatus.Text = "Not enough points to remove one. Use Delete to remove the whole zone.";
                return;
            }
            double[] p = _zoneSel.Geo.Points[_zoneSelPt];
            List<KeyValuePair<Map_Zone, int>> links = LinkedPoints(_zoneSel, p[0], p[1]);

            PushZoneUndo();
            _zoneSel.Geo.Points.RemoveAt(_zoneSelPt);
            foreach (KeyValuePair<Map_Zone, int> l in links)
                if (l.Key.Geo.CanRemovePoint) l.Key.Geo.Points.RemoveAt(l.Value);
            _zoneSelPt = -1;
            ZoneChanged();
        }

        // Dissocie un point lié : chaque zone recule son point de 15 pixels vers son propre centre
        private void SeparatePoints()
        {
            if (_zoneSel == null || _zoneSelPt < 0 || _zoneSelPt >= _zoneSel.Geo.Points.Count) return;
            double x = _zoneSel.Geo.Points[_zoneSelPt][0], y = _zoneSel.Geo.Points[_zoneSelPt][1];
            List<KeyValuePair<Map_Zone, int>> all = LinkedPoints(_zoneSel, x, y);
            if (all.Count == 0) return;
            all.Insert(0, new KeyValuePair<Map_Zone, int>(_zoneSel, _zoneSelPt));

            double px = DrawMetersPerPixel();       // 1 pixel en mètres
            var moved = new List<double[]>();
            foreach (KeyValuePair<Map_Zone, int> l in all)
            {
                List<double[]> pts = l.Key.Geo.Points;
                double dx = pts.Average(q => q[0]) - x, dy = pts.Average(q => q[1]) - y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                moved.Add(len < 1 ? new[] { x, y } : new[] { x + dx / len * 15 * px, y + dy / len * 15 * px });
            }

            // Deux zones du même côté resteraient collées : on les place alors en rond autour de l'ancien point
            if (moved.Any(a => moved.Any(b => a != b && Distance(a, b[0], b[1]) < 11 * px)))
            {
                double r = Math.Max(15, 6 / Math.Sin(Math.PI / all.Count)) * px;
                for (int i = 0; i < moved.Count; i++)
                    moved[i] = new[] { x + r * Math.Cos(2 * Math.PI * i / all.Count), y + r * Math.Sin(2 * Math.PI * i / all.Count) };
            }

            PushZoneUndo();
            for (int i = 0; i < all.Count; i++) all[i].Key.Geo.Points[all[i].Value] = moved[i];
            ZoneChanged();
            _lblStatus.Text = "Points separated. Ctrl+Z to join them again.";
        }

        // ------------------------------------------------------------------
        //  Points liés, aimant, Ctrl+Z
        // ------------------------------------------------------------------

        private static bool SamePoint(double[] p, double x, double y)
        {
            return Math.Abs(p[0] - x) < 1 && Math.Abs(p[1] - y) < 1;
        }

        private static double Distance(double[] p, double x, double y)
        {
            return Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y));
        }

        // Les zones à points (lignes et polygones) de la catégorie en cours
        private IEnumerable<Map_Zone> PointZones()
        {
            return _campZones.Where(z => z != _zoneRedraw && !z.Pattern && z.Type == _cat && (z.Geo.Tool == "line" || z.Geo.Tool == "polygon"));
        }

        // Les points des AUTRES zones placés au même endroit (un seul par zone)
        private List<KeyValuePair<Map_Zone, int>> LinkedPoints(Map_Zone owner, double x, double y)
        {
            var res = new List<KeyValuePair<Map_Zone, int>>();
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner)) continue;
                int i = z.Geo.Points.FindIndex(p => SamePoint(p, x, y));
                if (i >= 0) res.Add(new KeyValuePair<Map_Zone, int>(z, i));
            }
            return res;
        }

        // Aimant : (x, y) prend les coordonnées exactes du point d'une autre zone le plus proche (à moins de tol).
        // Jamais sur un endroit où "owner" ou une zone liée a déjà un autre point (on aurait deux points confondus).
        private string SnapPoint(ref double x, ref double y, double tol, Map_Zone owner)
        {
            double best = tol;
            double[] target = null;
            string name = "";
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner) || _zoneLinks.Any(l => ReferenceEquals(l.Key, z))) continue;
                foreach (double[] p in z.Geo.Points)
                {
                    double d = Distance(p, x, y);
                    if (d < best) { best = d; target = p; name = z.Name; }
                }
            }
            if (target == null) return "";

            double tx = target[0], ty = target[1];
            if (owner != null)
            {
                for (int i = 0; i < owner.Geo.Points.Count; i++)
                    if (i != _zoneSelPt && SamePoint(owner.Geo.Points[i], tx, ty)) return "";
                foreach (KeyValuePair<Map_Zone, int> l in _zoneLinks)
                    for (int i = 0; i < l.Key.Geo.Points.Count; i++)
                        if (i != l.Value && SamePoint(l.Key.Geo.Points[i], tx, ty)) return "";
            }
            x = tx; y = ty;
            return name;
        }

        // Aimant sur les points d'origine de la zone redessinée ou modifiée
        private string SnapOrigin(ref double x, ref double y, double tol, Map_Zone owner)
        {
            Map_Zone z = _zoneRedraw ?? owner;
            if (z == null) return "";
            double px = x, py = y;
            Map_ZoneOrigin o = z.Origin.Where(q => Distance(new[] { q.X, q.Y }, px, py) < tol)
                                       .OrderBy(q => Distance(new[] { q.X, q.Y }, px, py)).FirstOrDefault();
            if (o == null) return "";
            if (owner != null)
                for (int i = 0; i < owner.Geo.Points.Count; i++)
                    if (i != _zoneSelPt && SamePoint(owner.Geo.Points[i], o.X, o.Y)) return "";
            x = o.X; y = o.Y;
            return o.Name;
        }

        // Aimant complet : d'abord les points d'origine, puis les points, sinon les bords
        private string Magnet(ref double x, ref double y, double tol, Map_Zone owner)
        {
            string origin = SnapOrigin(ref x, ref y, tol, owner);
            if (origin != "") return origin;
            string name = SnapPoint(ref x, ref y, tol, owner);
            return name != "" ? name : SnapEdge(ref x, ref y, tol, owner);
        }

        // Aimant sur un bord : (x, y) se pose sur le bord le plus proche d'une autre zone (à moins de tol)
        private string SnapEdge(ref double x, ref double y, double tol, Map_Zone owner)
        {
            double best = tol;
            double[] target = null;
            string name = "";
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner) || _zoneLinks.Any(l => ReferenceEquals(l.Key, z))) continue;
                double[] pr;
                int seg = z.Geo.NearestSegment(x, y, best, out pr);
                if (seg < 0) continue;
                // près d'un coin : c'est l'aimant des points qui décide
                double[] a = z.Geo.Points[seg], b = z.Geo.Points[(seg + 1) % z.Geo.Points.Count];
                if (Distance(a, pr[0], pr[1]) < tol || Distance(b, pr[0], pr[1]) < tol) continue;
                best = Distance(pr, x, y); target = pr; name = z.Name;
            }
            if (target == null) return "";
            x = target[0]; y = target[1];
            return name;
        }

        // Un point posé sur le bord d'une autre zone y devient aussi un point : les deux zones restent liées
        private void StickToEdges(double x, double y)
        {
            foreach (Map_Zone z in PointZones().ToList())
            {
                if (z.Geo.Points.Any(p => SamePoint(p, x, y))) continue;     // elle a déjà ce point
                double[] pr;
                int seg = z.Geo.NearestSegment(x, y, 1, out pr);
                if (seg >= 0) z.Geo.Points.Insert(seg + 1, new[] { x, y });
            }
        }

        // Frontière commune : si une autre zone a aussi les deux points a et b à la suite, elle reçoit le nouveau point
        private void InsertOnSharedEdge(Map_Zone owner, double[] a, double[] b, double[] point)
        {
            foreach (Map_Zone z in PointZones().ToList())
            {
                if (ReferenceEquals(z, owner)) continue;
                List<double[]> pts = z.Geo.Points;
                int n = pts.Count, segs = z.Geo.Tool == "polygon" ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    double[] c = pts[i], d = pts[(i + 1) % n];
                    if ((SamePoint(c, a[0], a[1]) && SamePoint(d, b[0], b[1])) || (SamePoint(c, b[0], b[1]) && SamePoint(d, a[0], a[1])))
                    {
                        pts.Insert(i + 1, new[] { point[0], point[1] });
                        break;
                    }
                }
            }
        }

        private static Map_Zone CopyZone(Map_Zone z)
        {
            var c = new Map_Zone { Name = z.Name, Type = z.Type, Side = z.Side, ShowInGame = z.ShowInGame, Army = z.Army, Radius2 = z.Radius2, Angle = z.Angle, Geo = z.Geo.Clone(), Pattern = z.Pattern, MizKey = z.MizKey, ZoneId = z.ZoneId };
            c.Origin.AddRange(z.Origin);
            foreach (KeyValuePair<string, string> e in z.Extra) c.Extra[e.Key] = e.Value;
            return c;
        }

        // A appeler AVANT de changer quelque chose
        private void PushZoneUndo()
        {
            _zoneUndo.Add(new ZoneStep { Zones = _campZones.Select(CopyZone).ToList(), Miz = _mizOriginal.Count == 0 ? null : _mizZones.Select(CopyZone).ToList(), Selected = _zoneSels.Select(ZoneKeyOf).ToList(), Dirty = _zonesDirty });
            if (_zoneUndo.Count > MaxZoneUndo) _zoneUndo.RemoveAt(0);
        }

        // Dans une case de texte, Ctrl+Z garde son rôle normal.
        private bool CtrlZUndoZone(Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.Z) || !ZoneCat || _zoneView != "" || _zoneUndo.Count == 0 || _zoneDrag != 0) return false;
            Control ac = ActiveControl;
            while (ac is ContainerControl && ((ContainerControl)ac).ActiveControl != null) ac = ((ContainerControl)ac).ActiveControl;
            if (ac is TextBoxBase && !((TextBoxBase)ac).ReadOnly) return false;

            ZoneStep step = _zoneUndo[_zoneUndo.Count - 1];
            _zoneUndo.RemoveAt(_zoneUndo.Count - 1);
            _campZones = step.Zones;
            if (step.Miz != null) _mizZones = step.Miz;          // null = la mission n'était pas encore lue
            _zonesDirty = step.Dirty;
            _zoneNew = null;
            _zoneRedraw = null;
            _zoneSelPt = -1;
            _zoneSels.Clear();
            _zoneSels.AddRange(AllZones().Where(z => step.Selected.Contains(ZoneKeyOf(z))));
            RefreshZoneList();
            UpdateZoneUi();
            RefreshZones();
            UpdateTitle();
            _lblStatus.Text = "Zones: last change undone." + (_zoneUndo.Count > 0 ? " Ctrl+Z again: " + _zoneUndo.Count + " more." : "");
            return true;
        }

        private void OnZoneKey(Keys key)
        {
            if (key == Keys.Escape)
            {
                if (_zoneMode == 1 && _zoneSels.Count > 0) SelectZone(null);      // 1er Échap : désélectionne
                else if (_zoneRedraw != null) { Map_Zone old = _zoneRedraw; StartZoneMode(1); SelectZone(old); }
                else StopZoneMode(true);
            }
            else if (key == Keys.Enter) FinishZone();
            else if (key == Keys.Back && _zoneNew != null)
            {
                _zoneNew.Geo.Points.RemoveAt(_zoneNew.Geo.Points.Count - 1);
                if (_zoneNew.Geo.Points.Count == 0) _zoneNew = null;
                RefreshZones();
            }
            else if (key == Keys.Delete && _zoneMode == 1)
            {
                if (_zoneSelPt >= 0 && _zoneSel != null && !_zoneSel.Pattern && !_zoneSel.InMission) DeleteZonePoint();
                else DeleteZones(true);
            }
        }

        // Un glissé ne prend la souris que sur un point de la zone choisie ou sur une zone choisie : sinon la carte glisse.
        // Ctrl : jamais (Ctrl + clic choisit, voir OnZoneClicked).
        private bool OnZoneDragStart(double x, double y, double metersPerPixel)
        {
            if (_zoneMode != 1 || (Control.ModifierKeys & Keys.Control) == Keys.Control) return false;
            _zoneTol = 10 * metersPerPixel;
            _zoneMx = x; _zoneMy = y;
            _zoneDrag = 0;
            _zoneMoved = false;

            // 1) un point (ou le rayon) de la zone choisie
            if (_zoneSel != null)
            {
                int h = HandleAt(_zoneSel, x, y, _zoneTol);
                if (h == -2) _zoneDrag = 3;
                else if (h >= 0) { _zoneDrag = 2; _zoneSelPt = h; }
                // pattern : on peut le saisir un peu au-delà de la station, sans qu'il saute au premier mouvement
                if (h >= 0 && _zoneSel.Pattern) _patternGrab = Distance(_zoneSel.Center(), x, y) - Map_Zones.PatternLength(_zoneSel) / 2;
            }

            // Les points liés suivent, sauf avec Shift (on détache le point de la zone choisie)
            _zoneLinks.Clear();
            if (_zoneDrag == 2 && !_zoneSel.Pattern && !_zoneSel.InMission && (_zoneSel.Geo.Tool == "line" || _zoneSel.Geo.Tool == "polygon"))
            {
                double[] p = _zoneSel.Geo.Points[_zoneSelPt];
                List<KeyValuePair<Map_Zone, int>> links = LinkedPoints(_zoneSel, p[0], p[1]);
                bool alone = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
                if (!alone) _zoneLinks.AddRange(links);
                if (links.Count > 0)
                    _lblStatus.Text = alone ? "Only the point of " + _zoneSel.Name + " moves."
                        : "Point shared with " + string.Join(", ", links.Select(l => l.Key.Name).ToArray()) + " (Shift + drag = this zone only).";
            }

            // 2) une zone déjà choisie : on déplace toute la sélection
            if (_zoneDrag == 0 && _zoneSels.Any(z => ZoneDistance(z, x, y) <= _zoneTol)) { _zoneDrag = 1; _zoneSelPt = -1; }
            if (_zoneDrag == 0) return false;

            _zoneDragX = x; _zoneDragY = y;
            return true;
        }

        // Distance d'un point à la forme (0 à l'intérieur d'une surface)
        private static double ZoneDistance(Map_Zone z, double x, double y)
        {
            Map_DrawItem g = z.Geo;
            if (z.Pattern) return Math.Max(0, g.Distance(x, y) - Map_Zones.PatternHalfWidth(z));
            if (g.Tool != "oval") return g.Distance(x, y);
            double d = Math.Sqrt(Math.Pow(x - g.Points[0][0], 2) + Math.Pow(y - g.Points[0][1], 2));
            return d <= g.Radius ? 0 : d - g.Radius;
        }

        // Surface approchée : entre deux zones qui se recouvrent, la plus petite est prise
        private static double ZoneArea(Map_Zone z)
        {
            Map_DrawItem g = z.Geo;
            if (z.Pattern) return Map_Zones.PatternLength(z) * 2 * Map_Zones.PatternHalfWidth(z);
            if (g.Tool == "circle" || g.Tool == "oval") return Math.PI * g.Radius * g.Radius;
            if (g.Tool != "polygon") return 0;
            double a = 0;
            for (int i = 0; i < g.Points.Count; i++)
            {
                double[] p = g.Points[i], q = g.Points[(i + 1) % g.Points.Count];
                a += p[0] * q[1] - q[0] * p[1];
            }
            return Math.Abs(a) / 2;
        }

        // La zone visée par la souris : la première de la liste ci-dessous
        private Map_Zone PickZone(double x, double y, double tol)
        {
            return PickList(x, y, tol).FirstOrDefault();
        }

        // Toutes les zones affichées sous la souris, la plus précise d'abord : un point, puis un bord, puis une surface (la plus petite).
        // À précision égale : catégorie en cours, autres catégories, puis base_mission.
        private List<Map_Zone> PickList(double x, double y, double tol)
        {
            return AllZones().Where(z => (z.InMission || _shownCats.Contains(z.Type)) && ViewShows(z))
                .Select(z => { double d; int rank = PickRank(z, x, y, tol, out d); return new { z, rank, d }; })
                .Where(q => q.rank >= 0)
                .OrderBy(q => q.rank).ThenBy(q => q.z.InMission ? 2 : q.z.Type == _cat ? 0 : 1)
                .ThenBy(q => q.rank == 2 ? ZoneArea(q.z) : q.d).ThenBy(q => ZoneArea(q.z))
                .Select(q => q.z).ToList();
        }

        // 0 = sur un point (sommet, centre, station), 1 = sur un bord, 2 = à l'intérieur, -1 = à côté. d = distance au point ou au bord.
        private static int PickRank(Map_Zone z, double x, double y, double tol, out double d)
        {
            Map_DrawItem g = z.Geo;
            d = double.MaxValue;
            if (g.Points.Count == 0) return -1;
            bool circle = g.Tool == "circle" || g.Tool == "oval";

            foreach (double[] p in g.Points) d = Math.Min(d, Distance(p, x, y));
            if (z.Pattern) d = Math.Min(d, Distance(z.Center(), x, y));
            if (d <= tol) return 0;
            if (g.Tool == "marker" || g.Tool == "text") return -1;

            if (z.Pattern || circle)
            {
                // distance au contour, négative à l'intérieur
                double e = z.Pattern ? g.Distance(x, y) - Map_Zones.PatternHalfWidth(z) : Distance(g.Points[0], x, y) - g.Radius;
                d = Math.Abs(e);
                return d <= tol ? 1 : e < 0 ? 2 : -1;
            }

            double[] proj;
            if (g.NearestSegment(x, y, tol, out proj) >= 0) { d = Distance(proj, x, y); return 1; }
            if (g.Tool != "polygon") return -1;

            bool inside = false;
            for (int i = 0, j = g.Points.Count - 1; i < g.Points.Count; j = i++)
            {
                double[] a = g.Points[i], b = g.Points[j];
                if ((a[1] > y) != (b[1] > y) && x < (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]) + a[0]) inside = !inside;
            }
            return inside ? 2 : -1;
        }

        private void OnZoneDragMove(double x, double y)
        {
            _zoneMx = x; _zoneMy = y;
            if (_zoneSels.Count == 0 || _zoneDrag == 0) return;
            double sx = x - _zoneDragX, sy = y - _zoneDragY;
            if (!_zoneMoved && Math.Sqrt(sx * sx + sy * sy) < _zoneTol * 0.3) return;      // simple clic

            if (!_zoneMoved)        // une seule fois, avant le premier changement
            {
                PushZoneUndo();
                _zoneMoving.Clear();
                foreach (Map_Zone z in _zoneSels) _zoneMoving.Add(z);
                foreach (KeyValuePair<Map_Zone, int> l in _zoneLinks) _zoneMoving.Add(l.Key);
                _zoneMoved = true;
                _liveDrag = true;
                RefreshZones();             // le fond, sans les zones tirées
                _view.BeginLive();
            }

            if (_zoneDrag == 1)
                foreach (Map_Zone z in _zoneSels) z.Geo.MoveBy(sx, sy);
            else if (_zoneDrag == 2 && _zoneSel.Pattern)
            {
                // on tire un bout : le centre reste, la longueur et l'orientation suivent la souris
                double[] c = _zoneSel.Center();
                double d = Distance(c, x, y), half = Math.Max(500, d - _patternGrab);
                if (d >= 100)
                {
                    double dx = (x - c[0]) / d * half, dy = (y - c[1]) / d * half;
                    _zoneSel.Geo.Points[_zoneSelPt] = new[] { c[0] + dx, c[1] + dy };
                    _zoneSel.Geo.Points[1 - _zoneSelPt] = new[] { c[0] - dx, c[1] - dy };
                    _lblStatus.Text = _zoneSel.Name + ": " + PatternText(_zoneSel);
                }
            }
            else if (_zoneDrag == 2)
            {
                Map_DrawItem g = _zoneSel.Geo;
                double px = x, py = y;
                if (!_zoneSel.InMission && (g.Tool == "line" || g.Tool == "polygon"))
                {
                    string snapped = Magnet(ref px, ref py, _zoneTol, _zoneSel);
                    if (snapped != "") _lblStatus.Text = "Point stuck to " + snapped + ".";
                }
                g.Points[_zoneSelPt][0] = px; g.Points[_zoneSelPt][1] = py;
                foreach (KeyValuePair<Map_Zone, int> l in _zoneLinks) { l.Key.Geo.Points[l.Value][0] = px; l.Key.Geo.Points[l.Value][1] = py; }
            }
            else
            {
                Map_DrawItem g = _zoneSel.Geo;
                double dx = x - g.Points[0][0], dy = y - g.Points[0][1];
                g.Radius = Math.Max(1, Math.Round(Math.Sqrt(dx * dx + dy * dy)));
            }
            _zoneDragX = x; _zoneDragY = y;
            RefreshMovingZones();
        }

        private void OnZoneDragEnd()
        {
            bool moved = _zoneMoved;
            if (moved && _zoneDrag == 2 && !_zoneSel.Pattern && !_zoneSel.InMission && (_zoneSel.Geo.Tool == "line" || _zoneSel.Geo.Tool == "polygon"))
                StickToEdges(_zoneSel.Geo.Points[_zoneSelPt][0], _zoneSel.Geo.Points[_zoneSelPt][1]);
            int drag = _zoneDrag;
            _zoneDrag = 0;
            _zoneMoved = false;
            _zoneLinks.Clear();
            EndLiveDrag();
            if (moved) ZoneChanged();
            else
            {
                if (drag == 1) _view.PickBaseAt(_zoneDragX, _zoneDragY);      // clic sans bouger sur une base dans la zone choisie
                RefreshZones();
            }
        }
    }
}
