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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : places d'hélicoptère (parkAlertSAR de db_airbases) : silhouettes, déplacement, cap
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Places d'hélicoptère (parkAlertSAR de db_airbases) : silhouette de CH-46 dans son cercle de sécurité.
        //  On tire la silhouette pour la déplacer, la poignée ronde pour tourner le cap. Les changements sont gardés par la fenêtre (Save).
        // ------------------------------------------------------------------

        public const double ParkRadiusM = 16.0;         // cercle : le CH-46 (2 rotors de 15,2 m, 25,7 m rotors tournants) y tient avec de la marge
        public const float MaxPxPerM = 8f;               // zoom maximum (pixels par mètre) : 8 px/m = échelle d'environ 10 m sur la barre ; au-delà de 2 px/m le fond de carte est agrandi (pixellisé)
        public const double ParkMinPxPerM = 1.0;        // taille minimale à l'écran (pixels par mètre) : à ce plancher la silhouette fait environ 27 pixels
        public const int BrandHeight = 30;      // bandeau "DCE" en haut à gauche : les encarts posés sur la carte commencent dessous

        public event Action<string> ParksEdited;                // base dont une place a été déplacée / tournée (au lâcher)
        public event Action<Map_ParkSpot> ParkSelected;         // place choisie (null = plus aucune)
        public event Action<Map_ParkSpot> ParkChanged;          // pendant le glissement (pour mettre à jour la fenêtre)
        public event Action<double, double> ParkAddClicked;     // clic de placement (x, y DCS) après "Add"
        public event Action ParkDeleteRequested;                // touche Suppr

        private bool _parkShow, _parkAdd;
        private Map_ParkSpot _parkSel, _parkDrag;
        private int _parkPart;                  // 0 = déplacer, 1 = tourner (poignée)
        private bool _parkMoved;
        private double _parkGrabX, _parkGrabY;

        public bool ParkShow
        {
            get { return _parkShow; }
            set { _parkShow = value; if (!value) { _parkAdd = false; _parkSel = null; _parkDrag = null; } Invalidate(); }
        }

        public bool ParkAddMode
        {
            get { return _parkAdd; }
            set { _parkAdd = value; Cursor = value ? Cursors.Cross : Cursors.Default; Invalidate(); }
        }

        public Map_ParkSpot SelectedPark
        {
            get { return _parkSel; }
            set { _parkSel = value; Invalidate(); }
        }

        // Taille à l'écran : réelle si le zoom le permet, sinon une taille minimale lisible
        private float ParkScale() { return (float)Math.Max(_scale, ParkMinPxPerM); }

        // Les places de la base choisie sont toujours montrées ; celles des autres bases seulement quand le zoom est assez grand
        private bool ParkBaseShown(Map_Base b)
        {
            return b.Parks.Count > 0 && (_scale >= 0.15 || string.Equals(b.Name, _selectedName, StringComparison.OrdinalIgnoreCase));
        }

        // Direction du cap à l'écran (vecteur unitaire) : calculée avec la même projection que la carte
        private bool ParkDir(Map_ParkSpot s, out PointF center, out PointF dir)
        {
            center = ToScreen(s.X, s.Y);
            PointF q = ToScreen(s.X + Math.Cos(s.Hdg), s.Y + Math.Sin(s.Hdg));
            float dx = q.X - center.X, dy = q.Y - center.Y, m = (float)Math.Sqrt(dx * dx + dy * dy);
            dir = m < 1e-6f ? new PointF(0, -1) : new PointF(dx / m, dy / m);
            return Finite(center);
        }

        private bool HitPark(Point mouse, out Map_ParkSpot hit, out int part)
        {
            hit = null; part = -1;
            if (!_parkShow) return false;

            // la poignée du cap de la place choisie
            if (_parkSel != null)
            {
                PointF c, d;
                if (ParkDir(_parkSel, out c, out d))
                {
                    float r = Math.Max(8f, (float)ParkRadiusM * ParkScale()) + 16f;
                    if (Dist2(new PointF(c.X + d.X * r, c.Y + d.Y * r), mouse) <= 9f * 9f) { hit = _parkSel; part = 1; return true; }
                }
            }

            float best = float.MaxValue;
            foreach (Map_Base b in _bases)
            {
                if (!ParkBaseShown(b)) continue;
                foreach (Map_ParkSpot s in b.Parks)
                {
                    PointF c, d;
                    if (!ParkDir(s, out c, out d)) continue;
                    float r = Math.Max(8f, (float)ParkRadiusM * ParkScale()) + 2f;
                    float dd = Dist2(c, mouse);
                    if (dd <= r * r && dd < best) { best = dd; hit = s; part = 0; }
                }
            }
            return hit != null;
        }

        private void DragPark(Point p)
        {
            if (!_parkMoved)
            {
                if (Math.Abs(p.X - _downPoint.X) <= 3 && Math.Abs(p.Y - _downPoint.Y) <= 3) return;
                _parkMoved = true;
            }

            double wx, wy;
            ToWorld(p.X, p.Y, out wx, out wy);
            if (_parkPart == 0)
            {
                _parkDrag.X = wx - _parkGrabX;
                _parkDrag.Y = wy - _parkGrabY;
            }
            else
            {
                double dn = wx - _parkDrag.X, de = wy - _parkDrag.Y;        // du centre vers la souris (nord, est)
                if (Math.Sqrt(dn * dn + de * de) < 0.5) return;
                double h = Math.Atan2(de, dn);
                if (h < 0) h += 2 * Math.PI;
                _parkDrag.Hdg = Math.Round(h, 4);
                _parkDrag.HasHdg = true;
            }
            ParkChanged?.Invoke(_parkDrag);
            Invalidate();
        }

        // Silhouette de CH-46 vue de dessus (mètres, nez vers le haut = y négatif) : fuselage, aileron arrière, deux rotors qui se recouvrent
        private static readonly PointF[] Ch46Body =
        {
            new PointF(0f, -7.4f), new PointF(1.2f, -6.6f), new PointF(1.5f, -4.8f), new PointF(1.5f, 3.2f), new PointF(1.25f, 5.0f),
            new PointF(1.0f, 7.2f), new PointF(-1.0f, 7.2f), new PointF(-1.25f, 5.0f), new PointF(-1.5f, 3.2f), new PointF(-1.5f, -4.8f), new PointF(-1.2f, -6.6f)
        };

        private void DrawParks(Graphics g, Map_Base selected)
        {
            foreach (Map_Base b in _bases)
            {
                if (!ParkBaseShown(b)) continue;
                foreach (Map_ParkSpot s in b.Parks)
                    DrawPark(g, s, ReferenceEquals(s, _parkSel));
            }
        }

        private void DrawPark(Graphics g, Map_ParkSpot s, bool selected)
        {
            PointF c, d;
            if (!ParkDir(s, out c, out d)) return;

            float sc = ParkScale();
            float r = (float)ParkRadiusM * sc;
            if (c.X < -60 - r || c.Y < -60 - r || c.X > Width + 60 + r || c.Y > Height + 60 + r) return;

            Color col = s.HasHdg ? Color.FromArgb(255, 190, 40) : Color.FromArgb(120, 200, 255);      // bleu clair : pas encore de cap dans le fichier
            float ang = (float)(Math.Atan2(d.X, -d.Y) * 180.0 / Math.PI);

            // cercle de sécurité (rayon ParkRadiusM) : pointillé tant que le cap n'est pas validé
            using (var br = new SolidBrush(Color.FromArgb(45, col))) g.FillEllipse(br, c.X - r, c.Y - r, 2 * r, 2 * r);
            using (var pen = new Pen(Color.FromArgb(230, col), selected ? 2.5f : 1.6f) { DashStyle = s.HasHdg ? DashStyle.Solid : DashStyle.Dash })
                g.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);

            GraphicsState st = g.Save();
            g.TranslateTransform(c.X, c.Y);
            g.RotateTransform(ang);

            // les deux rotors (traits fins)
            float rr = 7.75f * sc;
            using (var pen = new Pen(Color.FromArgb(150, 255, 255, 255), 1f) { DashStyle = DashStyle.Dash })
            {
                g.DrawEllipse(pen, -rr, -5.5f * sc - rr, 2 * rr, 2 * rr);
                g.DrawEllipse(pen, -rr, 5.5f * sc - rr, 2 * rr, 2 * rr);
            }

            // fuselage
            var pts = new PointF[Ch46Body.Length];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(Ch46Body[i].X * sc, Ch46Body[i].Y * sc);
            using (var br = new SolidBrush(Color.FromArgb(235, 235, 235, 235))) g.FillPolygon(br, pts);
            using (var pen = new Pen(Color.FromArgb(220, 30, 30, 30), 1.2f)) g.DrawPolygon(pen, pts);

            // nez : petit repère rouge ; moyeux des rotors
            using (var br = new SolidBrush(Color.FromArgb(220, 40, 40))) g.FillEllipse(br, -1.3f * sc, -7.0f * sc, 2.6f * sc, 2.6f * sc);
            g.FillEllipse(Brushes.DimGray, -0.8f * sc, -5.9f * sc, 1.6f * sc, 1.6f * sc);
            g.FillEllipse(Brushes.DimGray, -0.8f * sc, 4.7f * sc, 1.6f * sc, 1.6f * sc);
            g.Restore(st);

            if (!selected) return;

            using (var pen = new Pen(Color.Gold, 2.5f)) g.DrawEllipse(pen, c.X - r - 4, c.Y - r - 4, 2 * (r + 4), 2 * (r + 4));

            // poignée du cap
            float hr = Math.Max(8f, r) + 16f;
            PointF hp = new PointF(c.X + d.X * hr, c.Y + d.Y * hr);
            using (var pen = new Pen(Color.FromArgb(230, 60, 40), 2f)) g.DrawLine(pen, c, hp);
            g.FillEllipse(Brushes.White, hp.X - 6, hp.Y - 6, 12, 12);
            using (var pen = new Pen(Color.FromArgb(230, 60, 40), 2.5f)) g.DrawEllipse(pen, hp.X - 6, hp.Y - 6, 12, 12);

            double deg = s.Hdg * 180.0 / Math.PI;
            string txt = s.Base + "   " + deg.ToString("000.0") + "°   " + s.Hdg.ToString("0.000") + " rad" + (s.HasHdg ? "" : "   (no heading in the file: north)");
            SizeF sz = g.MeasureString(txt, _fontBold);
            float tx = c.X + r + 8, ty = c.Y - sz.Height / 2;
            using (var back = new SolidBrush(Color.FromArgb(200, 20, 20, 20)))
                g.FillRectangle(back, tx - 3, ty - 1, sz.Width + 6, sz.Height + 2);
            g.DrawString(txt, _fontBold, Brushes.White, tx, ty);
        }

    }
}
