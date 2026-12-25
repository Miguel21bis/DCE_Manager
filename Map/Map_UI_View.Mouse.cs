using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Partie de Map_UI_View (voir Map_UI_View.cs) : clic enfoncé (OnMouseDown), clic droit : retirer un vol, menu du plan de vol (mode crayon),
    // glissé du temps (clic gauche + clic droit maintenus : seulement si TimeScrub est vrai, carte du debrief)
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Glissé du temps : les deux boutons enfoncés (dans n'importe quel ordre), la carte ne bouge plus et la fenêtre reçoit
        //  ScrubStart (point de départ), ScrubMove (chaque mouvement) et ScrubEnd (un des deux boutons relâché).
        //  Les relâchements qui suivent ne font rien (ni clic, ni sélection, ni "retirer le vol").
        //  false par défaut : les cartes de campagne et de mission ne changent pas.
        // ------------------------------------------------------------------
        public bool TimeScrub;
        public event Action<Point> ScrubStart;
        public event Action<Point> ScrubMove;
        public event Action ScrubEnd;
        private bool _scrub;            // glissé du temps en cours
        private bool _scrubSkipUp;      // les relâchements des boutons sont avalés jusqu'à ce que les deux soient levés

        private static bool BothButtons()
        {
            MouseButtons b = Control.MouseButtons;
            return (b & MouseButtons.Left) == MouseButtons.Left && (b & MouseButtons.Right) == MouseButtons.Right;
        }

        private static bool NoButton()
        {
            return (Control.MouseButtons & (MouseButtons.Left | MouseButtons.Right)) == MouseButtons.None;
        }

        // Appelé au début de OnMouseMove : vrai = mouvement pris par le glissé du temps
        // (aussi après le glissé, tant que l'autre bouton reste enfoncé : la carte ne se met pas à glisser)
        private bool ScrubMouseMove(MouseEventArgs e)
        {
            if (!_scrub && !_scrubSkipUp) return false;
            if (_scrub) ScrubMove?.Invoke(e.Location);
            return true;
        }

        // Appelé au début de OnMouseUp (avant base.OnMouseUp) : vrai = relâchement avalé
        private bool ScrubMouseUp(MouseEventArgs e)
        {
            if (_scrub)
            {
                _scrub = false;
                ScrubEnd?.Invoke();
            }
            if (!_scrubSkipUp) return false;
            if (NoButton()) _scrubSkipUp = false;
            return true;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (_scrub && NoButton())           // boutons relâchés hors de la carte : on arrête proprement
            {
                _scrub = false;
                _scrubSkipUp = false;
                ScrubEnd?.Invoke();
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            // Un nouveau clic simple : si un relâchement du glissé du temps a été perdu (hors de la carte), on n'avale plus rien
            if (!_scrub && _scrubSkipUp && !BothButtons()) _scrubSkipUp = false;

            // Deuxième bouton enfoncé alors que l'autre l'est déjà : glissé du temps
            if (TimeScrub && (e.Button == MouseButtons.Left || e.Button == MouseButtons.Right) && BothButtons())
            {
                _scrub = true;
                _scrubSkipUp = true;
                _panning = false;
                _dragFlight = "";
                Capture = true;
                ScrubStart?.Invoke(e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left && (ModifierKeys & Keys.Alt) == Keys.Alt)         // Alt + clic : copie la position, rien d'autre ne se passe
            {
                _altCopy = true;
                return;
            }
            base.OnMouseDown(e);
            Focus();

            if (e.Button == MouseButtons.Left)
            {
                _downPoint = e.Location;
                _lastMouse = e.Location;
                _panning = false;

                if (GroupMouseDown(e)) return;

                // Outil Select : une forme de dessin sous la souris se tire (la fenêtre décide)
                _drawGrab = false;
                if (_drawTool == "select" && DrawDragStart != null)
                {
                    double gwx, gwy;
                    ToWorld(e.X, e.Y, out gwx, out gwy);
                    _drawGrab = DrawDragStart(gwx, gwy, 1.0 / _scale);
                    if (_drawGrab) return;
                }

                // Mode déplacement : un waypoint du vol sélectionné sous la souris se tire (pas les terrains : décollage / atterrissage)
                _dragFlight = "";
                _dragMoved = false;

                // Places d'hélicoptère : une silhouette (ou sa poignée de cap) sous la souris se tire
                _parkDrag = null;
                if (_parkShow && !_parkAdd && !_rulerEnabled)
                {
                    Map_ParkSpot ps; int pp;
                    if (HitPark(e.Location, out ps, out pp))
                    {
                        _parkDrag = ps;
                        _parkPart = pp;
                        _parkMoved = false;
                        double gx, gy;
                        ToWorld(e.X, e.Y, out gx, out gy);
                        _parkGrabX = gx - ps.X; _parkGrabY = gy - ps.Y;
                        if (!ReferenceEquals(_parkSel, ps)) { _parkSel = ps; ParkSelected?.Invoke(ps); }
                        Invalidate();
                        return;
                    }
                }

                // Mode pistes : une poignée sous la souris se tire
                _rwDrag = null;
                if (_runwayEdit && !_rulerEnabled)
                {
                    Map_Runway hr; int hp;
                    if (HitRunwayHandle(e.Location, out hr, out hp))
                    {
                        _rwDrag = hr;
                        _rwPart = hp;
                        _rwMoved = false;

                        double ax, ay, bx, by;
                        RunwayEnds(hr, out ax, out ay, out bx, out by);
                        if (hp == 0) { _rwFixX = bx; _rwFixY = by; }
                        else if (hp == 1) { _rwFixX = ax; _rwFixY = ay; }
                        else
                        {
                            double wx, wy;
                            ToWorld(e.X, e.Y, out wx, out wy);
                            _rwGrabX = wx - hr.X; _rwGrabY = wy - hr.Y;
                        }
                        return;
                    }
                }

                if (_moveEnabled && !_rulerEnabled && _spread == null && _drawingGroups.ContainsKey("plans"))
                {
                    Map_Drawing wp = HitWaypoint(e.Location);
                    if (wp != null && _selSet.Contains(wp.Name) && wp.Text != "airfield")
                    {
                        _dragFlight = wp.Name;
                        _dragIndex = wp.Index;
                    }
                }
            }
            else if (e.Button == MouseButtons.Right && _rulerEnabled)
            {
                ClearRuler();
            }
            else if (e.Button == MouseButtons.Right && _moveEnabled && _spread == null && _drawingGroups.ContainsKey("plans"))
            {
                ShowPlanMenu(e.Location);
            }
        }

        // Retire de la sélection le vol dont le tracé est sous la souris.
        // Au départ la sélection est vide, ce qui veut dire "tous les vols" (rien n'est estompé) : le premier clic droit
        // sélectionne alors tous les vols SAUF celui-là. Un clic gauche dans le vide remet tout (sélection vide).
        private void DeselectFlightAt(Point p)
        {
            List<string> names = HitFlights(p);
            if (names.Count == 0) return;
            string n = names[0];

            if (_selSet.Count == 0)
            {
                List<Map_Drawing> list;
                if (!_drawingGroups.TryGetValue("plans", out list)) return;
                foreach (Map_Drawing d in list)
                    if (d.Kind == "Line" && d.Name != "" && d.Name != n) _selSet.Add(d.Name);
            }
            else if (!_selSet.Remove(n)) return;                // ce vol n'était déjà pas dans la sélection

            _selectedFlight = _selSet.Count > 0 ? _selSet.Last() : "";
            Invalidate();
            FlightsSelected?.Invoke(_selSet.ToList());
        }

        // Clic droit sur un waypoint du vol choisi : le supprimer. Sur un tronçon du vol choisi : y ajouter un waypoint (le point
        // est posé sur le trait lui-même, à l'endroit du clic).
        private void ShowPlanMenu(Point p)
        {
            var menu = new ContextMenuStrip { ShowImageMargin = false };

            Map_Drawing wp = HitWaypoint(p);
            if (wp != null && _selSet.Contains(wp.Name) && wp.Text != "airfield")
            {
                string fl = wp.Name;
                int ix = wp.Index;
                var del = new ToolStripMenuItem("Delete waypoint " + ix);
                del.Click += (s, e) => { if (WaypointDeleteRequested != null) WaypointDeleteRequested(fl, ix); };
                menu.Items.Add(del);
            }
            else
            {
                string name;
                int idx;
                double wx, wy;
                if (HitLeg(p, out name, out idx, out wx, out wy))
                {
                    var add = new ToolStripMenuItem("Add a waypoint here (new waypoint " + idx + ")");
                    add.Click += (s, e) => { if (WaypointInsertRequested != null) WaypointInsertRequested(name, idx, wx, wy); };
                    menu.Items.Add(add);
                }
            }

            if (menu.Items.Count == 0) { menu.Dispose(); return; }
            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(this, p);
        }

        // Tronçon d'un vol choisi sous le clic : nom du vol, place du nouveau waypoint (= numéro du waypoint d'arrivée du tronçon), point du trait le plus proche (monde)
        private bool HitLeg(Point p, out string flight, out int index, out double wx, out double wy)
        {
            flight = ""; index = -1; wx = 0; wy = 0;
            List<Map_Drawing> list;
            if (!_drawingGroups.TryGetValue("plans", out list)) return false;

            float best = 9f;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Map_Drawing d = list[i];
                if (d.Kind != "Line" || d.Index < 1 || d.Points.Count < 2 || !_selSet.Contains(d.Name)) continue;

                PointF a = ToScreen(d.Points[0][0], d.Points[0][1]);
                PointF b = ToScreen(d.Points[1][0], d.Points[1][1]);
                if (!Finite(a) || !Finite(b)) continue;

                float dist = DistToSegment(p, a, b);
                if (dist >= best) continue;

                float vx = b.X - a.X, vy = b.Y - a.Y, len2 = vx * vx + vy * vy;
                double t = len2 < 1e-6f ? 0.5 : ((p.X - a.X) * vx + (p.Y - a.Y) * vy) / len2;
                t = Math.Max(0.05, Math.Min(0.95, t));                  // pas collé à un waypoint existant

                best = dist;
                flight = d.Name;
                index = d.Index;
                wx = d.Points[0][0] + t * (d.Points[1][0] - d.Points[0][0]);
                wy = d.Points[0][1] + t * (d.Points[1][1] - d.Points[0][1]);
            }
            return index >= 1;
        }

    }
}
