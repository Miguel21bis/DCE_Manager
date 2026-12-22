using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace DCE_Manager
{
    // Résultat de la lecture d'une position collée (voir Map_CoordParser.Parse)
    internal class Map_CoordResult
    {
        public bool Ok;
        public bool IsDcs;              // true : X / Y de la mission DCS (x = nord, y = est) ; false : latitude / longitude
        public double X, Y;             // si IsDcs
        public double Lat, Lon;         // sinon (degrés décimaux, sud et ouest en négatif)
        public string Format = "";      // comment le texte a été compris (affiché dans l'aperçu)
        public string Message = "";     // si Ok = false : pourquoi
    }

    // Lit une position écrite "n'importe comment" (une ou deux lignes), sans qu'on dise le format. Formats compris :
    //   N 66.46.17 E29.05.00            lettres N S E W, degrés.minutes.secondes avec des points
    //   N 66 46 17  E 29 05 00          idem avec des espaces, ou 66°46'17"N 29°05'00"E (lettre devant ou derrière)
    //   N 66 46.283  E 29 05.000        degrés + minutes décimales
    //   x = -100319.7, y = 329651.41,   X / Y de la mission DCS (x = nord, y = est), noms obligatoires
    //   -- lat 66.852971  lon 29.969821 noms lat / lon (dans n'importe quel ordre)
    //   66.852971  29.969821            deux nombres : latitude puis longitude (ou deux lignes)
    // Deux nombres sans nom : si le premier dépasse 90 et pas le second, ce sont longitude puis latitude ;
    // si aucun ne peut être une latitude / longitude, ce sont les X / Y de DCS.
    // 4 nombres = degrés + minutes (lat, lon) ; 6 nombres = degrés + minutes + secondes (lat, lon).
    internal static class Map_CoordParser
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // "66.46.17" (degrés.minutes.secondes) avant le nombre simple
        private static readonly Regex RxNum = new Regex(@"-?\d+(?:\.\d+){2,3}|-?\d+(?:[.,]\d+)?");

        public static Map_CoordResult Parse(string text)
        {
            var res = new Map_CoordResult();
            string t0 = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
            if (t0 == "")
            {
                res.Message = "Nothing to read.";
                return res;
            }

            try
            {
                // 1) x = ..., y = ... (position de la mission DCS)
                Match mx = Regex.Match(t0, @"(?<![A-Za-z])x\s*[=:]\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
                Match my = Regex.Match(t0, @"(?<![A-Za-z])y\s*[=:]\s*(-?\d+(?:\.\d+)?)", RegexOptions.IgnoreCase);
                if (mx.Success && my.Success)
                {
                    res.IsDcs = true;
                    res.X = double.Parse(mx.Groups[1].Value, Inv);
                    res.Y = double.Parse(my.Groups[1].Value, Inv);
                    res.Format = "DCS x / y";
                    res.Ok = true;
                    return res;
                }

                // 2) lat ... lon ... (degrés décimaux, dans n'importe quel ordre)
                Match ml = Regex.Match(t0, @"\blat(?:itude)?\b\s*[=:]?\s*(-?\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);
                Match mo = Regex.Match(t0, @"\blon(?:g|gitude)?\b\s*[=:]?\s*(-?\d+(?:[.,]\d+)?)", RegexOptions.IgnoreCase);
                if (ml.Success && mo.Success)
                {
                    res.Lat = Num(ml.Groups[1].Value);
                    res.Lon = Num(mo.Groups[1].Value);
                    res.Format = "lat / lon";
                    return CheckLatLon(res);
                }

                // 3) le reste : on enlève les noms et les signes ° ' " : = ;
                string t1 = Regex.Replace(t0, @"\b(?:latitude|longitude|lat|lon|long|lng)\b", " ", RegexOptions.IgnoreCase);
                t1 = t1.Replace("--", " ");
                foreach (char c in new[] { '°', 'º', '˚', '′', '″', '’', '‘', '“', '”', '\'', '"', ':', ';', '=' })
                    t1 = t1.Replace(c, ' ');
                t1 = Regex.Replace(t1, @"\s+", " ").Trim();

                if (Regex.IsMatch(t1, "[A-Za-z]"))
                    return ParseWithLetters(t1, res);
                return ParseNumbers(t1, res);
            }
            catch (Exception ex)
            {
                res.Ok = false;
                res.Message = "Could not read this position (" + ex.Message + ").";
                return res;
            }
        }

        // N 66.46.17 E29.05.00  /  66.46.17N 29.05.00E
        private static Map_CoordResult ParseWithLetters(string t1, Map_CoordResult res)
        {
            // Seules les lettres N S E W sont permises
            if (Regex.IsMatch(t1, "[A-DF-MO-RT-VX-Za-df-mo-rt-vx-z]"))
            {
                res.Message = "Unknown text in the position. Use N S E W, or lat / lon, or x = ..., y = ...";
                return res;
            }

            // Lettre devant (N 66.46.17 E29.05.00) ou derrière (66.46.17N 29.05.00E) : on regarde le premier caractère
            var parts = new List<KeyValuePair<char, string>>();
            if (char.IsLetter(t1[0]))
            {
                foreach (Match m in Regex.Matches(t1, @"([NSEW])\s*([0-9][0-9.,\s]*)", RegexOptions.IgnoreCase))
                    parts.Add(new KeyValuePair<char, string>(char.ToUpperInvariant(m.Groups[1].Value[0]), m.Groups[2].Value));
            }
            else
            {
                foreach (Match m in Regex.Matches(t1, @"([0-9][0-9.,\s]*?)\s*([NSEW])(?![A-Za-z])", RegexOptions.IgnoreCase))
                    parts.Add(new KeyValuePair<char, string>(char.ToUpperInvariant(m.Groups[2].Value[0]), m.Groups[1].Value));
            }

            if (parts.Count != 2)
            {
                res.Message = "Expected one latitude (N or S) and one longitude (E or W), found " + parts.Count + " value(s).";
                return res;
            }

            bool firstIsLat = parts[0].Key == 'N' || parts[0].Key == 'S';
            bool secondIsLat = parts[1].Key == 'N' || parts[1].Key == 'S';
            if (firstIsLat == secondIsLat)
            {
                res.Message = "Need one latitude (N or S) and one longitude (E or W).";
                return res;
            }

            KeyValuePair<char, string> pLat = firstIsLat ? parts[0] : parts[1];
            KeyValuePair<char, string> pLon = firstIsLat ? parts[1] : parts[0];

            double lat, lon;
            string err;
            if (!AngleFromTokens(TokensOf(pLat.Value), out lat, out err) || !AngleFromTokens(TokensOf(pLon.Value), out lon, out err))
            {
                res.Message = err;
                return res;
            }

            res.Lat = Math.Abs(lat) * (pLat.Key == 'S' ? -1 : 1);
            res.Lon = Math.Abs(lon) * (pLon.Key == 'W' ? -1 : 1);
            res.Format = "N S E W";
            return CheckLatLon(res);
        }

        // Nombres seuls : 2 = lat lon (ou x y), 4 = degrés + minutes, 6 = degrés + minutes + secondes
        private static Map_CoordResult ParseNumbers(string t1, Map_CoordResult res)
        {
            List<string> toks = TokensOf(t1);
            string err;

            if (toks.Count == 2)
            {
                double a, b;
                if (!AngleFromTokens(new List<string> { toks[0] }, out a, out err) && !IsPlainNumber(toks[0], out a)) { res.Message = err; return res; }
                if (!AngleFromTokens(new List<string> { toks[1] }, out b, out err) && !IsPlainNumber(toks[1], out b)) { res.Message = err; return res; }

                if (Math.Abs(a) <= 90 && Math.Abs(b) <= 180)
                {
                    res.Lat = a; res.Lon = b;
                    res.Format = "lat lon";
                    return CheckLatLon(res);
                }
                if (Math.Abs(b) <= 90 && Math.Abs(a) <= 180)
                {
                    res.Lat = b; res.Lon = a;
                    res.Format = "lon lat (swapped)";
                    return CheckLatLon(res);
                }

                // Ni l'un ni l'autre ne peut être une latitude / longitude : X (nord) et Y (est) de DCS
                res.IsDcs = true;
                res.X = a; res.Y = b;
                res.Format = "DCS x y";
                res.Ok = true;
                return res;
            }

            if (toks.Count == 4 || toks.Count == 6)
            {
                int n = toks.Count / 2;
                double lat, lon;
                if (!AngleFromTokens(toks.GetRange(0, n), out lat, out err) || !AngleFromTokens(toks.GetRange(n, n), out lon, out err))
                {
                    res.Message = err;
                    return res;
                }
                res.Lat = lat; res.Lon = lon;
                res.Format = n == 2 ? "deg + min" : "deg min sec";
                return CheckLatLon(res);
            }

            res.Message = toks.Count == 0 ? "No number found." : "Found " + toks.Count + " numbers. Expected 2 (lat lon, or x y), 4 or 6.";
            return res;
        }

        private static Map_CoordResult CheckLatLon(Map_CoordResult res)
        {
            if (Math.Abs(res.Lat) > 90 || Math.Abs(res.Lon) > 180)
            {
                res.Ok = false;
                res.Message = "Latitude must be between -90 and 90, longitude between -180 and 180.";
                return res;
            }
            res.Ok = true;
            return res;
        }

        private static List<string> TokensOf(string s)
        {
            return RxNum.Matches(s ?? "").Cast<Match>().Select(m => m.Value).ToList();
        }

        private static double Num(string s)
        {
            return double.Parse(s.Replace(',', '.'), NumberStyles.Float, Inv);
        }

        private static bool IsDotted(string tok)
        {
            return tok.TrimStart('-').Split('.').Length >= 3;
        }

        // Un nombre simple (pas de degrés.minutes.secondes) : sert pour les X / Y de DCS
        private static bool IsPlainNumber(string tok, out double v)
        {
            v = 0;
            if (IsDotted(tok)) return false;
            return double.TryParse(tok.Replace(',', '.'), NumberStyles.Float, Inv, out v);
        }

        // 1 nombre : degrés décimaux, ou 66.46.17 (degrés.minutes.secondes) ; 2 : degrés + minutes ; 3 : degrés + minutes + secondes
        private static bool AngleFromTokens(List<string> toks, out double deg, out string err)
        {
            deg = 0;
            err = "";
            if (toks == null || toks.Count < 1 || toks.Count > 3)
            {
                err = "A latitude / longitude has 1, 2 or 3 numbers (degrees, minutes, seconds).";
                return false;
            }

            bool neg = toks[0].StartsWith("-");
            List<string> p = toks.Select(s => s.TrimStart('-')).ToList();
            double d, m = 0, sec = 0;

            if (p.Count == 1 && IsDotted(p[0]))
            {
                string[] q = p[0].Split('.');
                d = Num(q[0]);
                m = Num(q[1]);
                sec = q.Length == 3 ? Num(q[2]) : Num(q[2] + "." + q[3]);
            }
            else
            {
                if (p.Any(IsDotted))
                {
                    err = "Unclear position: do not mix degrees.minutes.seconds with other numbers.";
                    return false;
                }
                d = Num(p[0]);
                if (p.Count > 1) m = Num(p[1]);
                if (p.Count > 2) sec = Num(p[2]);
            }

            if (m >= 60 || sec >= 60)
            {
                err = "Minutes and seconds must be below 60.";
                return false;
            }

            deg = d + m / 60.0 + sec / 3600.0;
            if (neg) deg = -deg;
            return true;
        }
    }
}
