using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;

namespace DCE_Manager
{
    // Grille UTM par-dessus la carte (comme l'éditeur de DCS) : lignes tous les 1, 10 ou 100 km selon le zoom, chiffres en km, zone + bande de latitude.
    // Les lignes sont calculées en UTM (zone par zone), puis converties en position DCS avec la projection du théâtre :
    // elles ne sont donc pas parallèles aux bords de l'écran quand on s'éloigne du méridien central (c'est normal, comme dans DCS).
    // Le résultat est mémorisé tant que la vue ne bouge pas.
    internal class Map_Grids
    {
        private const double A = 6378137.0, F = 1 / 298.257223563, K0 = 0.9996;
        private static readonly double E2 = F * (2 - F);
        private static readonly double EP2 = E2 / (1 - E2);

        private class GLine
        {
            public List<PointF[]> Runs = new List<PointF[]>();
            public bool Major, Boundary;
            public string Text = "";
            public PointF LabelAt;
            public bool HasLabel;
        }

        private readonly List<GLine> _lines = new List<GLine>();
        private string _key = "";
        private string _legend = "";

        // ------------------------------------------------------------------
        //  UTM (WGS84) : mêmes formules que Map_Web.Tm, avec le méridien central de la zone
        // ------------------------------------------------------------------

        public static int ZoneOf(double lon)
        {
            int z = (int)Math.Floor((lon + 180.0) / 6.0) + 1;
            return Math.Max(1, Math.Min(60, z));
        }

        public static string Band(double lat)
        {
            const string bands = "CDEFGHJKLMNPQRSTUVWX";
            if (lat < -80 || lat > 84) return "";
            int i = (int)Math.Floor((lat + 80.0) / 8.0);
            return bands[Math.Max(0, Math.Min(19, i))].ToString();
        }

        private static double CentralMeridian(int zone)
        {
            return (zone - 1) * 6 - 180 + 3;
        }

        public static void FromLatLon(double lat, double lon, int zone, bool south, out double easting, out double northing)
        {
            double phi = lat * Math.PI / 180, lam = (lon - CentralMeridian(zone)) * Math.PI / 180;
            double s = Math.Sin(phi), c = Math.Cos(phi), t = Math.Tan(phi);
            double N = A / Math.Sqrt(1 - E2 * s * s);
            double T = t * t, C = EP2 * c * c, Aa = lam * c;
            double e4 = E2 * E2, e6 = e4 * E2;
            double M = A * ((1 - E2 / 4 - 3 * e4 / 64 - 5 * e6 / 256) * phi
                          - (3 * E2 / 8 + 3 * e4 / 32 + 45 * e6 / 1024) * Math.Sin(2 * phi)
                          + (15 * e4 / 256 + 45 * e6 / 1024) * Math.Sin(4 * phi)
                          - (35 * e6 / 3072) * Math.Sin(6 * phi));

            easting = K0 * N * (Aa + (1 - T + C) * Math.Pow(Aa, 3) / 6 + (5 - 18 * T + T * T + 72 * C - 58 * EP2) * Math.Pow(Aa, 5) / 120) + 500000.0;
            northing = K0 * (M + N * t * (Aa * Aa / 2 + (5 - T + 9 * C + 4 * C * C) * Math.Pow(Aa, 4) / 24
                          + (61 - 58 * T + T * T + 600 * C - 330 * EP2) * Math.Pow(Aa, 6) / 720)) + (south ? 10000000.0 : 0.0);
        }

        public static void ToLatLon(double easting, double northing, int zone, bool south, out double lat, out double lon)
        {
            double x = easting - 500000.0, y = northing - (south ? 10000000.0 : 0.0);
            double M = y / K0;
            double e1 = (1 - Math.Sqrt(1 - E2)) / (1 + Math.Sqrt(1 - E2));
            double mu = M / (A * (1 - E2 / 4 - 3 * E2 * E2 / 64 - 5 * E2 * E2 * E2 / 256));
            double p1 = mu + (3 * e1 / 2 - 27 * Math.Pow(e1, 3) / 32) * Math.Sin(2 * mu)
                           + (21 * e1 * e1 / 16 - 55 * Math.Pow(e1, 4) / 32) * Math.Sin(4 * mu)
                           + (151 * Math.Pow(e1, 3) / 96) * Math.Sin(6 * mu)
                           + (1097 * Math.Pow(e1, 4) / 512) * Math.Sin(8 * mu);

            double s = Math.Sin(p1), c = Math.Cos(p1), t = Math.Tan(p1);
            double C1 = EP2 * c * c, T1 = t * t;
            double N1 = A / Math.Sqrt(1 - E2 * s * s);
            double R1 = A * (1 - E2) / Math.Pow(1 - E2 * s * s, 1.5);
            double D = x / (N1 * K0);

            double phi = p1 - (N1 * t / R1) * (D * D / 2 - (5 + 3 * T1 + 10 * C1 - 4 * C1 * C1 - 9 * EP2) * Math.Pow(D, 4) / 24
                           + (61 + 90 * T1 + 298 * C1 + 45 * T1 * T1 - 252 * EP2 - 3 * C1 * C1) * Math.Pow(D, 6) / 720);
            double lam = (D - (1 + 2 * T1 + C1) * Math.Pow(D, 3) / 6
                           + (5 - 2 * C1 + 28 * T1 - 3 * C1 * C1 + 8 * EP2 + 24 * T1 * T1) * Math.Pow(D, 5) / 120) / c;

            lat = phi * 180 / Math.PI;
            lon = CentralMeridian(zone) + lam * 180 / Math.PI;
        }

        // ------------------------------------------------------------------
        //  Construction des lignes (refaite seulement quand la vue change)
        // ------------------------------------------------------------------

        // Un point d'une ligne UTM : false = hors de la zone (ou hors de 80 S / 84 N)
        private static bool Pt(Map_UI_View view, Map_Projection pr, int zone, bool south, bool vertical, double fixedV, double p, out PointF s)
        {
            double e = vertical ? fixedV : p, n = vertical ? p : fixedV;
            double lat, lon;
            ToLatLon(e, n, zone, south, out lat, out lon);
            s = PointF.Empty;

            double lonL = (zone - 1) * 6 - 180;
            if (double.IsNaN(lat) || double.IsNaN(lon) || lon < lonL || lon > lonL + 6 || lat < -80 || lat > 84) return false;

            double x, y;
            Map_Web.LatLonToDcs(pr, lat, lon, out x, out y);
            s = view.ToScreen(x, y);
            return !(float.IsNaN(s.X) || float.IsNaN(s.Y) || float.IsInfinity(s.X) || float.IsInfinity(s.Y));
        }

        // Entre un point dedans (inP) et un point dehors (outP) : le bord de la zone, trouvé par dichotomie
        private static bool Edge(Map_UI_View view, Map_Projection pr, int zone, bool south, bool vertical, double fixedV, double inP, double outP, out PointF s)
        {
            double lo = inP, hi = outP;
            for (int i = 0; i < 12; i++)
            {
                double mid = (lo + hi) / 2;
                PointF tmp;
                if (Pt(view, pr, zone, south, vertical, fixedV, mid, out tmp)) lo = mid; else hi = mid;
            }
            return Pt(view, pr, zone, south, vertical, fixedV, lo, out s);
        }

        private GLine MakeLine(Map_UI_View view, Map_Projection pr, int zone, bool south, bool vertical, double fixedV, double a, double b, double scale, bool major)
        {
            var line = new GLine { Major = major };
            int n = (int)Math.Max(2, Math.Min(90, Math.Abs(b - a) * scale / 40.0 + 2));

            List<PointF> run = null;
            bool prevIn = false;
            double prevP = a;
            for (int i = 0; i <= n; i++)
            {
                double p = a + (b - a) * i / n;
                PointF s;
                bool inside = Pt(view, pr, zone, south, vertical, fixedV, p, out s);
                if (inside)
                {
                    if (run == null)
                    {
                        run = new List<PointF>();
                        PointF edge;
                        if (i > 0 && !prevIn && Edge(view, pr, zone, south, vertical, fixedV, p, prevP, out edge)) run.Add(edge);
                    }
                    run.Add(s);
                }
                else if (run != null)
                {
                    PointF edge;
                    if (Edge(view, pr, zone, south, vertical, fixedV, prevP, p, out edge)) run.Add(edge);
                    if (run.Count >= 2) line.Runs.Add(run.ToArray());
                    run = null;
                }
                prevIn = inside;
                prevP = p;
            }
            if (run != null && run.Count >= 2) line.Runs.Add(run.ToArray());
            return line;
        }

        // Place du chiffre : verticale = point le plus haut visible, horizontale = point le plus à gauche visible
        private static void PlaceLabel(GLine line, bool vertical, int w, int h)
        {
            bool found = false;
            PointF best = PointF.Empty;
            foreach (PointF[] run in line.Runs)
                foreach (PointF p in run)
                {
                    bool ok = vertical ? (p.X >= 6 && p.X <= w - 40 && p.Y >= 18 && p.Y <= h - 60)
                                       : (p.X >= 6 && p.X <= w - 40 && p.Y >= 20 && p.Y <= h - 130);
                    if (!ok) continue;
                    if (!found || (vertical ? p.Y < best.Y : p.X < best.X)) { best = p; found = true; }
                }
            line.HasLabel = found;
            line.LabelAt = vertical ? new PointF(best.X + 3, best.Y + 1) : new PointF(best.X + 4, best.Y - 15);
        }

        private void Build(Map_UI_View view, Map_Projection pr, double scale)
        {
            _lines.Clear();
            _legend = "";
            int w = view.Width, h = view.Height;
            if (w < 20 || h < 20 || scale <= 0) return;

            // Points de l'écran -> latitude / longitude
            var lats = new List<double>();
            var lons = new List<double>();
            for (int i = 0; i <= 8; i++)
                for (int j = 0; j <= 6; j++)
                {
                    double x, y, lat, lon;
                    view.ToWorld(w * i / 8f, h * j / 6f, out x, out y);
                    Map_Web.DcsToLatLon(pr, x, y, out lat, out lon);
                    if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 89) continue;
                    lats.Add(lat); lons.Add(lon);
                }
            if (lats.Count < 4) return;

            double latMin = lats.Min(), latMax = lats.Max(), lonMin = lons.Min(), lonMax = lons.Max();
            double latLo = Math.Max(-80, latMin), latHi = Math.Min(84, latMax);
            if (latLo >= latHi) return;

            // Pas de la grille : le plus fin qui laisse au moins 70 pixels entre deux lignes
            double stepKm = 100;
            foreach (double s in new[] { 1.0, 10.0, 100.0 })
                if (s * 1000.0 * scale >= 45.0) { stepKm = s; break; }
            double stepM = stepKm * 1000.0;

            int z0 = ZoneOf(lonMin), z1 = Math.Min(ZoneOf(lonMax), z0 + 6);
            bool south = (latMin + latMax) / 2 < 0;

            for (int z = z0; z <= z1; z++)
            {
                // Étendue UTM de l'écran dans cette zone (Est limité à la bande utile de la zone)
                double eMin = double.MaxValue, eMax = double.MinValue, nMin = double.MaxValue, nMax = double.MinValue;
                for (int k = 0; k < lats.Count; k++)
                {
                    double e, n;
                    FromLatLon(lats[k], lons[k], z, south, out e, out n);
                    if (e < eMin) eMin = e; if (e > eMax) eMax = e;
                    if (n < nMin) nMin = n; if (n > nMax) nMax = n;
                }
                eMin = Math.Max(100000.0, eMin - stepM); eMax = Math.Min(900000.0, eMax + stepM);
                nMin -= stepM; nMax += stepM;
                if (eMax <= eMin || (eMax - eMin) / stepM > 120 || (nMax - nMin) / stepM > 120) continue;

                for (double e = Math.Ceiling(eMin / stepM) * stepM; e <= eMax; e += stepM)
                {
                    long idx = (long)Math.Round(e / stepM);
                    GLine ln = MakeLine(view, pr, z, south, true, e, nMin, nMax, scale, stepKm >= 100 || idx % 10 == 0);
                    ln.Text = ((long)Math.Round(e / 1000.0)).ToString(CultureInfo.InvariantCulture);
                    PlaceLabel(ln, true, w, h);
                    if (ln.Runs.Count > 0) _lines.Add(ln);
                }
                for (double n = Math.Ceiling(nMin / stepM) * stepM; n <= nMax; n += stepM)
                {
                    long idx = (long)Math.Round(n / stepM);
                    GLine ln = MakeLine(view, pr, z, south, false, n, eMin, eMax, scale, stepKm >= 100 || idx % 10 == 0);
                    ln.Text = ((long)Math.Round(n / 1000.0)).ToString(CultureInfo.InvariantCulture);
                    PlaceLabel(ln, false, w, h);
                    if (ln.Runs.Count > 0) _lines.Add(ln);
                }
            }

            // Limites entre zones : méridien tous les 6 degrés, avec les deux numéros de zone
            for (int z = z0; z < z1; z++)
            {
                double lonB = z * 6 - 180;
                var pts = new List<PointF>();
                for (int i = 0; i <= 30; i++)
                {
                    double x, y;
                    Map_Web.LatLonToDcs(pr, latLo + (latHi - latLo) * i / 30.0, lonB, out x, out y);
                    PointF s = view.ToScreen(x, y);
                    if (!(float.IsNaN(s.X) || float.IsNaN(s.Y) || float.IsInfinity(s.X) || float.IsInfinity(s.Y))) pts.Add(s);
                }
                if (pts.Count < 2) continue;
                var ln = new GLine { Boundary = true, Text = "zone " + z + " | " + (z + 1) };
                ln.Runs.Add(pts.ToArray());
                PlaceLabel(ln, true, w, h);
                ln.LabelAt = new PointF(ln.LabelAt.X, ln.LabelAt.Y + 16);
                _lines.Add(ln);
            }

            double avgLat = (latMin + latMax) / 2, avgLon = (lonMin + lonMax) / 2;
            _legend = "UTM " + (z0 == z1 ? z0.ToString() : z0 + "-" + z1) + Band(avgLat) + "   lines every " + stepKm.ToString("0", CultureInfo.InvariantCulture) + " km   (numbers = km)";
        }

        // ------------------------------------------------------------------
        //  Dessin
        // ------------------------------------------------------------------

        public void Draw(Graphics g, Map_UI_View view, Map_Projection pr, float scale, float ox, float oy, Font fontLabel, Font fontBold)
        {
            string key = scale.ToString("R", CultureInfo.InvariantCulture) + "|" + ox.ToString("R", CultureInfo.InvariantCulture) + "|" + oy.ToString("R", CultureInfo.InvariantCulture)
                       + "|" + view.Width + "|" + view.Height + "|" + pr.Cm + "|" + pr.Fe + "|" + pr.Fn;
            if (key != _key)
            {
                _key = key;
                Build(view, pr, scale);
            }

            Color gold = Color.FromArgb(255, 190, 60);
            using (var minor = new Pen(Color.FromArgb(70, gold), 1f))
            using (var major = new Pen(Color.FromArgb(150, gold), 1.6f))
            using (var bound = new Pen(Color.FromArgb(210, 120, 220, 255), 2f) { DashStyle = DashStyle.Dash })
            using (var textBrush = new SolidBrush(Color.FromArgb(235, 255, 215, 120)))
            using (var boundBrush = new SolidBrush(Color.FromArgb(235, 150, 230, 255)))
            {
                foreach (GLine ln in _lines)
                {
                    Pen pen = ln.Boundary ? bound : (ln.Major ? major : minor);
                    foreach (PointF[] run in ln.Runs)
                        view.DrawClippedLines(g, pen, run, false);
                }
                foreach (GLine ln in _lines)
                {
                    if (!ln.HasLabel || ln.Text == "") continue;
                    g.DrawString(ln.Text, fontLabel, Brushes.Black, ln.LabelAt.X + 1, ln.LabelAt.Y + 1);
                    g.DrawString(ln.Text, fontLabel, ln.Boundary ? boundBrush : textBrush, ln.LabelAt.X, ln.LabelAt.Y);
                }
            }

            if (_legend != "")
            {
                float ly = view.Height - 118;
                g.DrawString(_legend, fontBold, Brushes.Black, 11, ly + 1);
                g.DrawString(_legend, fontBold, Brushes.Gold, 10, ly);
            }
        }
    }
}
