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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : groupes de dessins, outils de dessin (palette de la fenêtre), bases, zoom, cadrage, transformations monde <-> écran
    internal partial class Map_UI_View
    {
        // Un groupe de tracés (mission / zones / spawn)
        public void SetDrawings(string group, List<Map_Drawing> list)
        {
            _drawingGroups[group] = list ?? new List<Map_Drawing>();
            Invalidate();
        }

        public void SetDrawingsVisible(string group, bool visible)
        {
            if (visible) _shownGroups.Add(group);
            else _shownGroups.Remove(group);
            Invalidate();
        }

        public bool ShowBackground
        {
            get { return _showBg; }
            set { _showBg = value; _seenW = -1; Invalidate(); }
        }

        public bool RulerEnabled
        {
            get { return _rulerEnabled; }
            set
            {
                _rulerEnabled = value;
                ClearRuler();
                Cursor = value ? Cursors.Cross : Cursors.Default;
            }
        }

        // ------------------------------------------------------------------
        //  Outils de dessin (palette de la fenêtre) : la carte ne fait que transmettre les clics, la fenêtre garde les formes
        // ------------------------------------------------------------------
        private string _drawTool = "";
        public event Action<double, double, double> DrawClicked;    // x, y (monde), mètres par pixel
        public event Action<double, double> DrawMoved;
        public event Action DrawRightClicked;
        public event Action<Keys> DrawKey;
        public event Func<double, double, double, bool> DrawDragStart;      // outil Select, bouton enfoncé : x, y (monde), mètres par pixel -> true si une forme est prise (on la tire)
        public event Action<double, double> DrawDragMove;
        public event Action DrawDragEnd;
        private bool _drawGrab;

        public string DrawTool
        {
            get { return _drawTool; }
            set { _drawTool = value ?? ""; Cursor = _drawTool != "" ? Cursors.Cross : Cursors.Default; Invalidate(); }
        }

        // Remplace les bases affichées. On ne recadre que si l'utilisateur n'a pas encore zoomé.
        public void SetBases(List<Map_Base> bases)
        {
            _bases = bases ?? new List<Map_Base>();
            if (!_userMoved)
                Refit();
            Invalidate();
        }

        // Tout remettre dans la fenêtre (le bouton ⛶ : toute la carte, on oublie le zoom sur les vols)
        public void ResetZoom()
        {
            _fitFlights = null;
            FitAll();
            Invalidate();
        }

        // Cadre la carte sur une boîte (x = nord, y = est), au moins 5 km de côté (carte des événements du debrief)
        public void ZoomToBox(double minX, double maxX, double minY, double maxY)
        {
            if (Width < 20 || Height < 20) return;

            double rangeX = Math.Max((maxX - minX) * 1.2, 5000);
            double rangeY = Math.Max((maxY - minY) * 1.2, 5000);
            const float margin = 30f;

            float scale = (float)Math.Min((Width - 2 * margin) / rangeY, (Height - 2 * margin) / rangeX);
            _scale = Math.Max(_fitScale * 0.4f, Math.Min(MaxPxPerM, scale));

            double cx = (minX + maxX) / 2.0, cy = (minY + maxY) / 2.0;
            _ox = Width / 2f - (float)(cy * _scale);
            _oy = Height / 2f + (float)(cx * _scale);
            _userMoved = true;
            CloseSpread(true);
            Invalidate();
        }

        // Centre la carte sur un point, sans changer le zoom
        public void CenterOn(double x, double y)
        {
            if (Width < 20 || Height < 20) return;

            _ox = Width / 2f - (float)(y * _scale);
            _oy = Height / 2f + (float)(x * _scale);
            _userMoved = true;
            Invalidate();
        }

        // Cadre la carte juste autour de ces vols (leurs waypoints), avec une petite marge.
        // Tant que l'utilisateur ne zoome pas ni ne déplace, la vue garde ce cadrage (même si la fenêtre change de taille).
        public void ZoomToFlights(IEnumerable<string> names)
        {
            _fitFlights = new HashSet<string>(names ?? new string[0]);
            if (_fitFlights.Count == 0) _fitFlights = null;
            _userMoved = false;
            Refit();
            Invalidate();
        }

        private HashSet<string> _fitFlights;

        // Toute la carte, puis (s'il y a des vols à cadrer) le zoom sur ces vols
        private void Refit()
        {
            FitAll();
            if (_fitFlights != null) FitFlights();
        }

        private void FitFlights()
        {
            List<Map_Drawing> list;
            if (Width < 20 || Height < 20 || !_drawingGroups.TryGetValue("plans", out list))
                return;

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (Map_Drawing d in list)
            {
                // Waypoints et circuits d'attente (AWACS, tanker...) : les circuits sont larges, ils comptent dans le cadrage
                if ((d.Kind != "Marker" && d.Kind != "Polygon") || d.Points.Count == 0 || !_fitFlights.Contains(d.Name)) continue;
                foreach (double[] pt in d.Points)
                {
                    if (pt[0] < minX) minX = pt[0];
                    if (pt[0] > maxX) maxX = pt[0];
                    if (pt[1] < minY) minY = pt[1];
                    if (pt[1] > maxY) maxY = pt[1];
                }
            }
            if (minX > maxX) return;       // aucun waypoint trouvé : on garde la vue sur toute la carte

            // Marge d'environ 12 % autour des vols, et au moins 20 km de côté (un vol très court ne doit pas zoomer à l'extrême)
            double rangeX = Math.Max((maxX - minX) * 1.24, 20000);
            double rangeY = Math.Max((maxY - minY) * 1.24, 20000);
            const float margin = 30f;

            float scale = (float)Math.Min((Width - 2 * margin) / rangeY, (Height - 2 * margin) / rangeX);
            _scale = Math.Max(_fitScale * 0.4f, Math.Min(MaxPxPerM, scale));

            double cx = (minX + maxX) / 2.0;
            double cy = (minY + maxY) / 2.0;
            _ox = Width / 2f - (float)(cy * _scale);
            _oy = Height / 2f + (float)(cx * _scale);
        }

        public void ClearRuler()
        {
            _hasA = false;
            _hasB = false;
            Invalidate();
        }

        // ------------------------------------------------------------------
        //  Transformations
        // ------------------------------------------------------------------

        // Publiques : la carte des événements du debrief s'en sert pour dessiner par-dessus (OverlayPaint)
        public PointF ToScreen(double x, double y)
        {
            return new PointF(_ox + (float)(y * _scale), _oy - (float)(x * _scale));
        }

        public void ToWorld(float sx, float sy, out double x, out double y)
        {
            y = (sx - _ox) / _scale;
            x = (_oy - sy) / _scale;
        }

        private void FitAll()
        {
            if (Width < 20 || Height < 20)
                return;

            if (_bases.Count == 0)
            {
                _scale = _fitScale = 0.002f;
                _ox = Width / 2f;
                _oy = Height / 2f;
                _userMoved = false;
                return;
            }

            double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
            foreach (Map_Base b in _bases)
            {
                if (b.X < minX) minX = b.X;
                if (b.X > maxX) maxX = b.X;
                if (b.Y < minY) minY = b.Y;
                if (b.Y > maxY) maxY = b.Y;
            }

            double rangeX = Math.Max(maxX - minX, 20000);   // au moins 20 km, pour une seule base
            double rangeY = Math.Max(maxY - minY, 20000);
            const float margin = 70f;

            _scale = (float)Math.Min((Width - 2 * margin) / rangeY, (Height - 2 * margin) / rangeX);
            _fitScale = _scale;

            double cx = (minX + maxX) / 2.0;
            double cy = (minY + maxY) / 2.0;
            _ox = Width / 2f - (float)(cy * _scale);
            _oy = Height / 2f + (float)(cx * _scale);
            _userMoved = false;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (_lblCoord != null) _lblCoord.Location = new Point(250, Height - 48);
            DropDragCache();
            if (!_userMoved)
                Refit();
        }

    }
}
