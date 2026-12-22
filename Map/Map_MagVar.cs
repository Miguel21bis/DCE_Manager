using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace DCE_Manager
{
    // Déclinaison magnétique (variation) d'un point : modèle WMM2025 (celui qu'utilise DCS, mais avec les coefficients d'aujourd'hui).
    // Résultat en degrés, EST positif (magnétique = vrai - variation).
    // Valeur à la main possible pour un théâtre : fichier %AppData%\DCE_Manager\magvar.ini, une ligne par théâtre, par exemple :
    //     Kola=15.2          ; commentaire
    //     Normandy=-10
    // (utile pour les cartes de la 2e guerre mondiale : le modèle ne remonte pas avant l'an 2000)
    internal static class Map_MagVar
    {
        private const int N = 12;
        private const double Epoch = 2025.0;

        // n, m, g, h, g', h' (WMM2025.COF, domaine public NOAA / BGS)
        private static readonly double[] Cof =
        {
            1, 0, -29351.8, 0.0, 12.0, 0.0, 1, 1, -1410.8, 4545.4, 9.7, -21.5, 2, 0, -2556.6, 0.0, -11.6, 0.0,
            2, 1, 2951.1, -3133.6, -5.2, -27.7, 2, 2, 1649.3, -815.1, -8.0, -12.1, 3, 0, 1361.0, 0.0, -1.3, 0.0,
            3, 1, -2404.1, -56.6, -4.2, 4.0, 3, 2, 1243.8, 237.5, 0.4, -0.3, 3, 3, 453.6, -549.5, -15.6, -4.1,
            4, 0, 895.0, 0.0, -1.6, 0.0, 4, 1, 799.5, 278.6, -2.4, -1.1, 4, 2, 55.7, -133.9, -6.0, 4.1,
            4, 3, -281.1, 212.0, 5.6, 1.6, 4, 4, 12.1, -375.6, -7.0, -4.4, 5, 0, -233.2, 0.0, 0.6, 0.0,
            5, 1, 368.9, 45.4, 1.4, -0.5, 5, 2, 187.2, 220.2, 0.0, 2.2, 5, 3, -138.7, -122.9, 0.6, 0.4,
            5, 4, -142.0, 43.0, 2.2, 1.7, 5, 5, 20.9, 106.1, 0.9, 1.9, 6, 0, 64.4, 0.0, -0.2, 0.0,
            6, 1, 63.8, -18.4, -0.4, 0.3, 6, 2, 76.9, 16.8, 0.9, -1.6, 6, 3, -115.7, 48.8, 1.2, -0.4,
            6, 4, -40.9, -59.8, -0.9, 0.9, 6, 5, 14.9, 10.9, 0.3, 0.7, 6, 6, -60.7, 72.7, 0.9, 0.9,
            7, 0, 79.5, 0.0, -0.0, 0.0, 7, 1, -77.0, -48.9, -0.1, 0.6, 7, 2, -8.8, -14.4, -0.1, 0.5,
            7, 3, 59.3, -1.0, 0.5, -0.8, 7, 4, 15.8, 23.4, -0.1, 0.0, 7, 5, 2.5, -7.4, -0.8, -1.0,
            7, 6, -11.1, -25.1, -0.8, 0.6, 7, 7, 14.2, -2.3, 0.8, -0.2, 8, 0, 23.2, 0.0, -0.1, 0.0,
            8, 1, 10.8, 7.1, 0.2, -0.2, 8, 2, -17.5, -12.6, 0.0, 0.5, 8, 3, 2.0, 11.4, 0.5, -0.4,
            8, 4, -21.7, -9.7, -0.1, 0.4, 8, 5, 16.9, 12.7, 0.3, -0.5, 8, 6, 15.0, 0.7, 0.2, -0.6,
            8, 7, -16.8, -5.2, -0.0, 0.3, 8, 8, 0.9, 3.9, 0.2, 0.2, 9, 0, 4.6, 0.0, -0.0, 0.0,
            9, 1, 7.8, -24.8, -0.1, -0.3, 9, 2, 3.0, 12.2, 0.1, 0.3, 9, 3, -0.2, 8.3, 0.3, -0.3,
            9, 4, -2.5, -3.3, -0.3, 0.3, 9, 5, -13.1, -5.2, 0.0, 0.2, 9, 6, 2.4, 7.2, 0.3, -0.1,
            9, 7, 8.6, -0.6, -0.1, -0.2, 9, 8, -8.7, 0.8, 0.1, 0.4, 9, 9, -12.9, 10.0, -0.1, 0.1,
            10, 0, -1.3, 0.0, 0.1, 0.0, 10, 1, -6.4, 3.3, 0.0, 0.0, 10, 2, 0.2, 0.0, 0.1, -0.0,
            10, 3, 2.0, 2.4, 0.1, -0.2, 10, 4, -1.0, 5.3, -0.0, 0.1, 10, 5, -0.6, -9.1, -0.3, -0.1,
            10, 6, -0.9, 0.4, 0.0, 0.1, 10, 7, 1.5, -4.2, -0.1, 0.0, 10, 8, 0.9, -3.8, -0.1, -0.1,
            10, 9, -2.7, 0.9, -0.0, 0.2, 10, 10, -3.9, -9.1, -0.0, -0.0, 11, 0, 2.9, 0.0, 0.0, 0.0,
            11, 1, -1.5, 0.0, -0.0, -0.0, 11, 2, -2.5, 2.9, 0.0, 0.1, 11, 3, 2.4, -0.6, 0.0, -0.0,
            11, 4, -0.6, 0.2, 0.0, 0.1, 11, 5, -0.1, 0.5, -0.1, -0.0, 11, 6, -0.6, -0.3, 0.0, -0.0,
            11, 7, -0.1, -1.2, -0.0, 0.1, 11, 8, 1.1, -1.7, -0.1, -0.0, 11, 9, -1.0, -2.9, -0.1, 0.0,
            11, 10, -0.2, -1.8, -0.1, 0.0, 11, 11, 2.6, -2.3, -0.1, 0.0, 12, 0, -2.0, 0.0, 0.0, 0.0,
            12, 1, -0.2, -1.3, 0.0, -0.0, 12, 2, 0.3, 0.7, -0.0, 0.0, 12, 3, 1.2, 1.0, -0.0, -0.1,
            12, 4, -1.3, -1.4, -0.0, 0.1, 12, 5, 0.6, -0.0, -0.0, -0.0, 12, 6, 0.6, 0.6, 0.1, -0.0,
            12, 7, 0.5, -0.1, -0.0, -0.0, 12, 8, -0.1, 0.8, 0.0, 0.0, 12, 9, -0.4, 0.1, 0.0, -0.0,
            12, 10, -0.2, -1.0, -0.1, -0.0, 12, 11, -1.3, 0.1, -0.0, 0.0, 12, 12, -0.7, 0.2, -0.1, -0.1
        };

        private static Dictionary<string, double> _manual;
        private static DateTime _manualStamp = DateTime.MinValue;

        private static string ManualPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DCE_Manager", "magvar.ini"); }
        }

        // Valeur à la main pour ce théâtre (relue si le fichier a changé)
        private static bool TryManual(string theatre, out double value)
        {
            value = 0;
            if (string.IsNullOrEmpty(theatre)) return false;
            try
            {
                string f = ManualPath;
                if (!File.Exists(f)) { _manual = null; return false; }
                DateTime stamp = File.GetLastWriteTime(f);
                if (_manual == null || stamp != _manualStamp)
                {
                    var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    foreach (string raw in File.ReadAllLines(f))
                    {
                        string line = raw;
                        int c = line.IndexOfAny(new[] { ';', '#' });
                        if (c >= 0) line = line.Substring(0, c);
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        double v;
                        if (double.TryParse(line.Substring(eq + 1).Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                            d[line.Substring(0, eq).Trim()] = v;
                    }
                    _manual = d;
                    _manualStamp = stamp;
                }
                return _manual.TryGetValue(theatre.Trim(), out value);
            }
            catch { return false; }
        }

        // Variation en degrés (est positif) ; NaN si le calcul est impossible. source = d'où vient la valeur (affichée dans l'infobulle).
        public static double At(string theatre, double lat, double lon, DateTime date, out string source)
        {
            double manual;
            if (TryManual(theatre, out manual)) { source = "magvar.ini"; return manual; }

            source = "WMM2025";
            if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 89.5) return double.NaN;

            double year = date.Year + (date.DayOfYear - 1) / 365.25;
            if (year < 2000.0) { year = 2000.0; source = "WMM2025, approx. (date before 2000)"; }
            else if (year > 2032.0) year = 2032.0;

            return Declination(lat, lon, year);
        }

        // Déclinaison WMM (degrés, est positif) à la latitude / longitude géodésiques, altitude 0, année décimale
        public static double Declination(double lat, double lon, double year)
        {
            const double A = 6378.137, B = 6356.7523142, RE = 6371.2;
            double dt = year - Epoch;

            var g = new double[N + 1, N + 1];
            var h = new double[N + 1, N + 1];
            for (int i = 0; i + 5 < Cof.Length; i += 6)
            {
                int n = (int)Cof[i], m = (int)Cof[i + 1];
                g[n, m] = Cof[i + 2] + dt * Cof[i + 4];
                h[n, m] = Cof[i + 3] + dt * Cof[i + 5];
            }

            double phi = lat * Math.PI / 180.0, lam = lon * Math.PI / 180.0;
            double a2 = A * A, b2 = B * B;
            double psi = Math.Atan((b2 / a2) * Math.Tan(phi));             // latitude géocentrique
            double r = Math.Sqrt((a2 * a2 * Math.Cos(phi) * Math.Cos(phi) + b2 * b2 * Math.Sin(phi) * Math.Sin(phi))
                                 / (a2 * Math.Cos(phi) * Math.Cos(phi) + b2 * Math.Sin(phi) * Math.Sin(phi)));
            double s = Math.Sin(psi), c = Math.Cos(psi);

            // Polynômes de Legendre (P) et leur dérivée (dP), normalisation de Schmidt appliquée plus bas
            var P = new double[N + 1, N + 1];
            var dP = new double[N + 1, N + 1];
            P[0, 0] = 1;
            for (int n = 1; n <= N; n++)
            {
                for (int m = 0; m <= n; m++)
                {
                    if (n == m)
                    {
                        P[n, n] = c * P[n - 1, n - 1];
                        dP[n, n] = c * dP[n - 1, n - 1] + s * P[n - 1, n - 1];
                    }
                    else if (n == 1 && m == 0)
                    {
                        P[1, 0] = s * P[0, 0];
                        dP[1, 0] = s * dP[0, 0] - c * P[0, 0];
                    }
                    else
                    {
                        double k = n > 1 ? ((n - 1.0) * (n - 1.0) - m * (double)m) / ((2.0 * n - 1.0) * (2.0 * n - 3.0)) : 0.0;
                        double p2 = n >= 2 ? P[n - 2, m] : 0.0, d2 = n >= 2 ? dP[n - 2, m] : 0.0;
                        P[n, m] = s * P[n - 1, m] - k * p2;
                        dP[n, m] = s * dP[n - 1, m] - c * P[n - 1, m] - k * d2;
                    }
                }
            }

            var sn = new double[N + 1, N + 1];
            sn[0, 0] = 1;
            for (int n = 1; n <= N; n++)
            {
                sn[n, 0] = sn[n - 1, 0] * (2.0 * n - 1.0) / n;
                for (int m = 1; m <= n; m++)
                    sn[n, m] = sn[n, m - 1] * Math.Sqrt(((n - m + 1.0) * (m == 1 ? 2.0 : 1.0)) / (n + m));
            }

            double X = 0, Y = 0, Z = 0;
            double cc = Math.Abs(c) > 1e-9 ? c : 1e-9;
            for (int n = 1; n <= N; n++)
            {
                double f = Math.Pow(RE / r, n + 2);
                for (int m = 0; m <= n; m++)
                {
                    double cm = Math.Cos(m * lam), sm = Math.Sin(m * lam);
                    double pn = P[n, m] * sn[n, m], dpn = dP[n, m] * sn[n, m];
                    double gc = g[n, m] * cm + h[n, m] * sm;
                    X += f * gc * dpn;
                    Y += f * m * (g[n, m] * sm - h[n, m] * cm) * pn / cc;
                    Z -= f * (n + 1) * gc * pn;
                }
            }

            double dpsi = phi - psi;
            double Xg = X * Math.Cos(dpsi) + Z * Math.Sin(dpsi);
            return Math.Atan2(Y, Xg) * 180.0 / Math.PI;
        }

        // Une ligne pour la fenêtre : donne à la carte le théâtre, la projection et la date de la campagne (la variation change de moins de 0,2 degré par an : le jour exact ne compte pas).
        // sourceFile = le .miz affiché si on le connaît, sinon le plus récent de la campagne.
        public static void Setup(Map_UI_View view, string campaign, string sourceFile = null)
        {
            if (view == null || string.IsNullOrEmpty(campaign)) return;
            try
            {
                string theatre;
                view.MagProj = Map_Web.KnownProjection(campaign, out theatre);
                view.MagTheatre = theatre ?? "";

                string file = sourceFile ?? Map_Drawings.FindMissionSource(campaign, true);
                DateTime date = DateTime.Today;
                if (file != null)
                {
                    Dictionary<string, object> root = Map_Drawings.ReadMissionRoot(file);
                    Dictionary<string, object> d = root != null && root.ContainsKey("date") ? root["date"] as Dictionary<string, object> : null;
                    if (d != null)
                    {
                        int y = (int)ToD(d, "Year", date.Year), m = (int)ToD(d, "Month", 6), day = (int)ToD(d, "Day", 15);
                        if (y >= 1753 && y <= 9998 && m >= 1 && m <= 12)
                            date = new DateTime(y, m, Math.Max(1, Math.Min(DateTime.DaysInMonth(y, m), day)));
                    }
                }
                view.MagDate = date;
            }
            catch (Exception ex)
            {
                DCE_Manager.Utils.FormUtils.LogRegister("Map_MagVar | " + ex.Message);
            }
        }

        private static double ToD(Dictionary<string, object> d, string key, double def)
        {
            object o;
            if (!d.TryGetValue(key, out o) || o == null) return def;
            try { return Convert.ToDouble(o, CultureInfo.InvariantCulture); }
            catch { return def; }
        }
    }
}
