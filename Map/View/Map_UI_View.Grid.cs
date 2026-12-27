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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : grille UTM, bandeau DCE, échelle, déclinaison magnétique et règle
    internal partial class Map_UI_View
    {
        // Quadrillage léger. Renvoie le pas choisi (en km), réutilisé par l'échelle.
        // Grille UTM (comme l'éditeur de DCS) : voir Map_Grids.cs. Quand elle est active, elle remplace le quadrillage X/Y.
        private bool _showUtm;
        private readonly Map_Grids _utmGrid = new Map_Grids();

        public bool ShowUtm
        {
            get { return _showUtm; }
            set { _showUtm = value; DropPlayBmp(); Invalidate(); }
        }

        // Quadrillage léger. Renvoie le pas choisi (en km), réutilisé par l'échelle.
        private double DrawGrid(Graphics g)
        {
            double[] steps = { 5, 10, 20, 50, 100, 200, 500 };
            double stepKm = steps[steps.Length - 1];
            foreach (double s in steps)
            {
                if (s * 1000 * _scale >= 70) { stepKm = s; break; }
            }
            double stepM = stepKm * 1000;

            if (_showUtm)
            {
                Map_Projection pr = _bg != null && _bg.Proj != null ? _bg.Proj : MagProj;
                if (pr != null)
                {
                    try
                    {
                        _utmGrid.Draw(g, this, pr, _scale, _ox, _oy, _fontLabel, _fontBold);
                        return stepKm;
                    }
                    catch (Exception ex)
                    {
                        _showUtm = false;
                        DCE_Manager.Utils.FormUtils.LogRegister("Map_UI_View | grille UTM : " + ex.Message);
                    }
                }
                else g.DrawString("UTM grid: no projection known for this theatre.", _fontBold, Brushes.Gold, 10, Height - 118);
            }

            double xTop, yLeft, xBottom, yRight;
            ToWorld(0, 0, out xTop, out yLeft);
            ToWorld(Width, Height, out xBottom, out yRight);

            using (var pen = new Pen(Color.FromArgb(40, 255, 255, 255), 1f))
            {
                for (double y = Math.Floor(yLeft / stepM) * stepM; y <= yRight; y += stepM)
                {
                    float sx = ToScreen(0, y).X;
                    g.DrawLine(pen, sx, 0, sx, Height);
                }
                for (double x = Math.Floor(xBottom / stepM) * stepM; x <= xTop; x += stepM)
                {
                    float sy = ToScreen(x, 0).Y;
                    g.DrawLine(pen, 0, sy, Width, sy);
                }
            }
            return stepKm;
        }

        // Nom "DCE" en haut à gauche : discret (blanc semi-transparent, ombre noire), signe les captures d'écran
        // + mention \"Validated by GC-22\" sur la même ligne, plus petite (la section météo est juste dessous : pas de place pour une 2e ligne)
        private readonly Font _fontBrand = new Font("Segoe UI", 15f, FontStyle.Bold);
        private readonly Font _fontBrandSub = new Font("Segoe UI", 9f, FontStyle.Italic);

        private void DrawBrand(Graphics g)
        {
            const string text = "\u00A9 DCE_Manager";
            const string sub = "Validated by GC-22";

            // la petite mention se cale à droite du nom, sur le bas de la ligne
            SizeF sz = g.MeasureString(text, _fontBrand);
            SizeF s2 = g.MeasureString(sub, _fontBrandSub);
            float sx = 14 + sz.Width, sy = 6 + sz.Height - s2.Height - 3;

            g.DrawString(text, _fontBrand, Brushes.Black, 15, 7);
            g.DrawString(sub, _fontBrandSub, Brushes.Black, sx + 1, sy + 1);
            using (var br = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
            {
                g.DrawString(text, _fontBrand, br, 14, 6);
                g.DrawString(sub, _fontBrandSub, br, sx, sy);
            }
        }

        // Échelle en bas à gauche, 2 barres : mètres / kilomètres (en haut), pieds / milles nautiques (en dessous). Chacune prend la plus petite valeur ronde qui fait au moins 70 pixels.
        private static readonly double[] ScaleStepsMetric = { 1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 50000, 100000, 200000, 500000 };                    // mètres
        private static readonly double[] ScaleStepsNautical = { 3.048, 6.096, 15.24, 30.48, 60.96, 152.4, 304.8, 609.6, 1524, 1852, 3704, 9260, 18520, 37040, 92600, 185200, 370400, 926000 };   // 10, 20, 50, 100, 200, 500, 1000, 2000, 5000 ft puis 1, 2, 5, 10, 20, 50, 100, 200, 500 Nm

        private void DrawScaleBar(Graphics g, double stepKm)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            float x = 14, y1 = Height - 40, y2 = Height - 20;

            double mM = ScaleStepsMetric[ScaleStepsMetric.Length - 1];
            foreach (double m in ScaleStepsMetric) if (m * _scale >= 70) { mM = m; break; }
            string tM = mM >= 1000 ? (mM / 1000).ToString("0.#", inv) + " km" : mM.ToString("0.#", inv) + " m";
            float lM = (float)(mM * _scale);
            g.DrawLine(Pens.Gainsboro, x, y1, x + lM, y1);
            g.DrawLine(Pens.Gainsboro, x, y1 - 4, x, y1 + 4);
            g.DrawLine(Pens.Gainsboro, x + lM, y1 - 4, x + lM, y1 + 4);
            g.DrawString(tM, _fontLabel, Brushes.Gainsboro, x + lM + 6, y1 - 9);

            double mN = ScaleStepsNautical[ScaleStepsNautical.Length - 1];
            foreach (double m in ScaleStepsNautical) if (m * _scale >= 70) { mN = m; break; }
            string tN = mN >= 1852 ? (mN / 1852).ToString("0.#", inv) + " Nm" : Math.Round(mN / 0.3048).ToString("0", inv) + " ft";
            float lN = (float)(mN * _scale);
            g.DrawLine(Pens.Gainsboro, x, y2, x + lN, y2);
            g.DrawLine(Pens.Gainsboro, x, y2 - 4, x, y2 + 4);
            g.DrawLine(Pens.Gainsboro, x + lN, y2 - 4, x + lN, y2 + 4);
            g.DrawString(tN, _fontLabel, Brushes.Gainsboro, x + lN + 6, y2 - 9);
        }


        // Cap vrai / magnétique de la règle : théâtre, projection et date sont donnés par la fenêtre (Map_MagVar.Setup)
        public string MagTheatre = "";
        public DateTime MagDate = DateTime.MinValue;       // MinValue = inconnue : aujourd'hui
        public Map_Projection MagProj;

        private double _mvX = double.NaN, _mvY, _mvVal;
        private string _mvKey = "", _mvSrc = "";

        // Variation magnétique (Est positif) au point DCS x, y ; NaN = inconnue. Mémorisée tant que le point A ne bouge pas.
        private double MagVarAt(double x, double y, out string src)
        {
            Map_Projection pr = _bg != null && _bg.Proj != null ? _bg.Proj : MagProj;
            DateTime dt = MagDate == DateTime.MinValue ? DateTime.Today : MagDate;
            string key = MagTheatre + "|" + dt.Ticks + "|" + (pr != null);
            if (key != _mvKey || x != _mvX || y != _mvY)
            {
                _mvKey = key; _mvX = x; _mvY = y;
                if (pr == null) { _mvVal = double.NaN; _mvSrc = ""; }
                else
                {
                    double lat, lon;
                    Map_Web.DcsToLatLon(pr, x, y, out lat, out lon);
                    _mvVal = Map_MagVar.At(MagTheatre, lat, lon, dt, out _mvSrc);
                }
            }
            src = _mvSrc;
            return _mvVal;
        }

        private static string Hdg(double deg)
        {
            int i = (int)Math.Round(((deg % 360.0) + 360.0) % 360.0);
            if (i == 0) i = 360;
            return i.ToString("000") + "°";
        }

        private void DrawRuler(Graphics g)
        {
            if (!_rulerEnabled || !_hasA)
                return;

            double bx, by;
            if (_hasB)
            {
                bx = _bx; by = _by;
            }
            else
            {
                if (_mouse == Point.Empty) return;
                ToWorld(_mouse.X, _mouse.Y, out bx, out by);
            }

            PointF a = ToScreen(_ax, _ay);
            PointF b = ToScreen(bx, by);

            using (var pen = new Pen(Color.Yellow, 2f) { DashStyle = DashStyle.Dash })
                g.DrawLine(pen, a, b);
            g.FillEllipse(Brushes.Yellow, a.X - 4, a.Y - 4, 8, 8);
            g.FillEllipse(Brushes.Yellow, b.X - 4, b.Y - 4, 8, 8);

            double dx = bx - _ax, dy = by - _ay;
            double meters = Math.Sqrt(dx * dx + dy * dy);
            string text = Map_Units.Dist(meters);

            if (meters >= 1.0)
            {
                // dx = nord, dy = est : 0 = nord, sens horaire (le "vrai" de la règle F10 de DCS = haut de la carte)
                double tru = Math.Atan2(dy, dx) * 180.0 / Math.PI;
                text += "\nTRUE " + Hdg(tru);

                string src;
                double mv = MagVarAt(_ax, _ay, out src);
                if (!double.IsNaN(mv))
                    text += "   MAG " + Hdg(tru - mv) + "\nvar " + Math.Abs(mv).ToString("0.0", CultureInfo.InvariantCulture) + "° " + (mv >= 0 ? "E" : "W") + "  (" + src + ")";
            }

            SizeF size = g.MeasureString(text, _fontBold);
            float tx = b.X + 14, ty = b.Y - size.Height - 8;
            if (tx + size.Width + 8 > Width) tx = b.X - size.Width - 22;
            if (ty < 2) ty = b.Y + 14;

            using (var back = new SolidBrush(Color.FromArgb(200, 0, 0, 0)))
                g.FillRectangle(back, tx - 4, ty - 2, size.Width + 8, size.Height + 4);
            g.DrawString(text, _fontBold, Brushes.Yellow, tx, ty);
        }

    }
}
