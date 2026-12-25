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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : tas d'icônes écartées en cercle au clic (waypoints superposés)
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Éclatement des éléments superposés
        //  Un clic sur un tas d'icônes (waypoints de plusieurs vols, base comprise) les écarte en cercle autour du tas.
        //  Une petite ligne relie chaque icône à sa vraie position. Les places sont toujours les mêmes pour un même tas
        //  (tri par nom, angle selon le rang). Un clic sur une icône la choisit, un clic ailleurs / Échap referme.
        // ------------------------------------------------------------------

        private class SpreadItem
        {
            public string Flight = "";          // "" = c'est la base
            public int Index = -1;              // numéro de waypoint (-1 = pas de waypoint précis : terrain)
            public int Num = -1;                // numéro du marqueur dans son vol (même pour un terrain), pour afficher son nom
            public Map_Base Base;
            public double WX, WY;               // vraie position (monde)
            public string Shape = "";
            public Color Color = Color.White;
            public float TX, TY;                // place finale à l'écran
        }

        private List<SpreadItem> _spread;
        private int _spreadHover = -1;
        private DateTime _spreadStart;
        private bool _spreadPreview;            // la sélection a été changée pour l'aperçu (survol)
        private string _spreadPrevFlight = "";
        private List<string> _spreadPrevSet = new List<string>();
        private readonly Timer _spreadTimer = new Timer { Interval = 15 };
        private const float SpreadMs = 160f;
        private const float SpreadHitPx = 26f;

        private float SpreadEase()
        {
            float t = (float)((DateTime.Now - _spreadStart).TotalMilliseconds / SpreadMs);
            if (t >= 1f) return 1f;
            t = 1f - t;
            return 1f - t * t * t;              // part vite, ralentit à l'arrivée
        }

        private PointF SpreadPos(SpreadItem it, float k)
        {
            PointF r = ToScreen(it.WX, it.WY);
            return new PointF(r.X + (it.TX - r.X) * k, r.Y + (it.TY - r.Y) * k);
        }

        // Zone d'écran à redessiner pendant l'animation (seulement elle, pas toute la carte)
        private Rectangle SpreadBounds()
        {
            if (_spread == null || _spread.Count == 0) return Rectangle.Empty;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (SpreadItem it in _spread)
            {
                PointF r = ToScreen(it.WX, it.WY);
                x0 = Math.Min(x0, Math.Min(r.X, it.TX)); x1 = Math.Max(x1, Math.Max(r.X, it.TX));
                y0 = Math.Min(y0, Math.Min(r.Y, it.TY)); y1 = Math.Max(y1, Math.Max(r.Y, it.TY));
            }
            return Rectangle.Inflate(Rectangle.FromLTRB((int)x0, (int)y0, (int)x1, (int)y1), 280, 60);
        }

        private void SpreadTick(object sender, EventArgs e)
        {
            if (_spread == null) { _spreadTimer.Stop(); return; }
            Invalidate(SpreadBounds());
            if (SpreadEase() >= 1f) _spreadTimer.Stop();
        }

        private int SpreadHit(Point p)
        {
            if (_spread == null) return -1;
            float k = SpreadEase();
            int best = -1;
            float bestD = SpreadHitPx * SpreadHitPx;
            for (int i = 0; i < _spread.Count; i++)
            {
                PointF q = SpreadPos(_spread[i], k);
                float dx = q.X - p.X, dy = q.Y - p.Y;
                float d = dx * dx + dy * dy;
                if (d <= bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // Plusieurs icônes sous le clic : on les éclate. false = rien d'ambigu (ou un waypoint d'un vol déjà choisi :
        // c'est lui qu'on règle), le clic suit son cours normal.
        private bool TryPickSpread(Point p)
        {
            List<Map_Drawing> list;
            if (!_shownGroups.Contains("plans") || !_drawingGroups.TryGetValue("plans", out list)) return false;

            Map_Drawing own = HitWaypoint(p);
            if (own != null && own.Text != "airfield" && _selSet.Contains(own.Name)) return false;

            // Un élément par vol : son waypoint s'il y en a un sous le clic, sinon son marqueur de terrain
            var found = new Dictionary<string, SpreadItem>();
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Map_Drawing d = list[i];
                if (d.Kind != "Marker" || d.Points.Count == 0) continue;

                PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                if (!Finite(q)) continue;
                float dx = q.X - p.X, dy = q.Y - p.Y;
                if (Math.Sqrt(dx * dx + dy * dy) > Math.Max(9f, MarkerPx(d))) continue;

                bool wp = d.Text != "airfield";
                SpreadItem old;
                if (found.TryGetValue(d.Name, out old) && (old.Index >= 0 || !wp)) continue;

                found[d.Name] = new SpreadItem
                {
                    Flight = d.Name,
                    Index = wp ? d.Index : -1,
                    Num = d.Index,
                    WX = d.Points[0][0],
                    WY = d.Points[0][1],
                    Shape = d.Text,
                    Color = d.Line
                };
            }

            Map_Base hb = HitTest(p);
            if (found.Count + (hb != null ? 1 : 0) < 2) return false;

            var items = new List<SpreadItem>();
            if (hb != null) items.Add(new SpreadItem { Base = hb, WX = hb.X, WY = hb.Y });
            foreach (string n in found.Keys.OrderBy(x => x, StringComparer.Ordinal).Take(24))
                items.Add(found[n]);

            // Centre du tas (moyenne des vraies positions), cercle de rayon : 3 icônes au minimum, plus s'il y en a beaucoup
            float cx = 0, cy = 0;
            foreach (SpreadItem it in items) { PointF r = ToScreen(it.WX, it.WY); cx += r.X; cy += r.Y; }
            cx /= items.Count; cy /= items.Count;

            float radius = Math.Max(150f, items.Count * 95f / (float)(2 * Math.PI));
            for (int i = 0; i < items.Count; i++)
            {
                double ang = -Math.PI / 2 + 2 * Math.PI * i / items.Count;       // la base (ou le 1er) en haut, puis dans le sens horaire
                items[i].TX = Math.Max(30f, Math.Min(Width - 30f, cx + radius * (float)Math.Cos(ang)));
                items[i].TY = Math.Max(30f, Math.Min(Height - 30f, cy + radius * (float)Math.Sin(ang)));
            }

            _spreadPrevFlight = _selectedFlight;
            _spreadPrevSet = new List<string>(_selSet);
            _spreadPreview = false;
            _spreadHover = -1;
            _spread = items;
            _spreadStart = DateTime.Now;
            _spreadTimer.Start();
            Invalidate(SpreadBounds());
            return true;
        }

        // restore = true : on remet la sélection d'avant (si le survol l'a changée pour l'aperçu)
        private void CloseSpread(bool restore)
        {
            if (_spread == null) return;
            Rectangle r = SpreadBounds();
            _spread = null;
            _spreadHover = -1;
            _spreadTimer.Stop();

            bool full = false;
            if (_spreadPreview && restore)
            {
                _selectedFlight = _spreadPrevFlight;
                _selSet.Clear();
                foreach (string n in _spreadPrevSet) _selSet.Add(n);
                full = true;
            }
            _spreadPreview = false;
            if (full) Invalidate(); else Invalidate(r);
        }

        private void SpreadChoose(SpreadItem it)
        {
            if (it.Base != null)
            {
                string bn = it.Base.Name;
                CloseSpread(true);
                _selectedName = bn;
                Invalidate();
                BaseSelected?.Invoke(bn);
                return;
            }

            string name = it.Flight;
            CloseSpread(false);
            _selectedFlight = name;
            _selSet.Clear();
            _selSet.Add(name);
            if (it.Index >= 0)
            {
                SetSelectedWaypoint(name, it.Index);
                WaypointSelected?.Invoke(name, it.Index);
            }
            else
            {
                if (name != _selWpFlight) { _selWpFlight = ""; _selWpIndex = -1; }
                Invalidate();
                FlightsSelected?.Invoke(_selSet.ToList());
            }
        }

        // Survol : l'élément sous la souris est entouré, son nom s'affiche et son vol est mis en évidence sur la carte (aperçu)
        private void UpdateSpreadHover(Point p)
        {
            int h = SpreadHit(p);
            if (h == _spreadHover) return;
            _spreadHover = h;
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;

            if (h >= 0 && _spread[h].Base == null)
            {
                _selectedFlight = _spread[h].Flight;
                _selSet.Clear();
                _selSet.Add(_selectedFlight);
                _spreadPreview = true;
                Invalidate();
            }
            else if (_spreadPreview)
            {
                _selectedFlight = _spreadPrevFlight;
                _selSet.Clear();
                foreach (string n in _spreadPrevSet) _selSet.Add(n);
                _spreadPreview = false;
                Invalidate();
            }
            else Invalidate(SpreadBounds());
        }

        private void DrawSpread(Graphics g)
        {
            if (_spread == null) return;
            float k = SpreadEase();

            using (var leg = new Pen(Color.FromArgb(210, 255, 255, 255), 1.5f))
                foreach (SpreadItem it in _spread)
                {
                    PointF r = ToScreen(it.WX, it.WY);
                    PointF q = SpreadPos(it, k);
                    g.DrawLine(leg, r, q);
                    g.FillEllipse(Brushes.White, r.X - 2f, r.Y - 2f, 4f, 4f);
                }

            for (int i = 0; i < _spread.Count; i++)
            {
                SpreadItem it = _spread[i];
                PointF q = SpreadPos(it, k);
                bool hot = i == _spreadHover;

                using (var back = new SolidBrush(Color.FromArgb(215, 15, 15, 15)))
                    g.FillEllipse(back, q.X - 24f, q.Y - 24f, 48f, 48f);
                using (var ring = new Pen(hot ? Color.Gold : Color.White, hot ? 2.5f : 1.5f))
                    g.DrawEllipse(ring, q.X - 24f, q.Y - 24f, 48f, 48f);

                if (it.Base != null)
                {
                    using (var bigFont = new Font(_fontBold.FontFamily, 18f, FontStyle.Bold))
                    {
                        SizeF sz = g.MeasureString("B", bigFont);
                        g.DrawString("B", bigFont, Brushes.Gold, q.X - sz.Width / 2f, q.Y - sz.Height / 2f);
                    }
                }
                else DrawMarker(g, q, it.Shape, it.Color, 15f, 255);
            }

            // Nom de l'élément survolé, à côté de lui
            if (_spreadHover >= 0 && _spreadHover < _spread.Count)
            {
                SpreadItem it = _spread[_spreadHover];
                PointF q = SpreadPos(it, k);
                string text;
                if (it.Base != null) text = "Base: " + (string.IsNullOrEmpty(it.Base.Alias) ? it.Base.Name : it.Base.Name + " (" + it.Base.Alias + ")");
                else
                {
                    text = FlightLabel != null ? FlightLabel(it.Flight) : it.Flight;
                    string wl = WaypointLabel != null ? WaypointLabel(it.Flight, it.Num) : "";
                    if (wl != "") text += "\n" + wl;
                }

                SizeF sz = g.MeasureString(text, _fontBold);
                float bx = q.X + 32f, by = q.Y - sz.Height / 2f;
                if (bx + sz.Width + 10f > Width) bx = q.X - sz.Width - 42f;
                using (var back = new SolidBrush(Color.FromArgb(235, 20, 20, 20)))
                    g.FillRectangle(back, bx, by, sz.Width + 10f, sz.Height + 4f);
                g.DrawString(text, _fontBold, Brushes.White, bx + 5f, by + 2f);
            }
        }

    }
}
