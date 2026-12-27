using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using DCE_Manager.Parameters;

namespace DCE_Manager
{
    // Suite de Map_Datacard : position des waypoints par rapport aux balises, pour les avions sans centrale à inertie.
    // Comme à l'époque : "46X  045°/32" = radiale 045 et 32 nm du TACAN canal 46X ; ou l'intersection de 2 radiales VOR.
    // Les balises sont celles des bases amies de db_airbases (champs TACAN et VOR), placées au point de la base.
    // Radiales et caps en magnétique quand la déclinaison est connue (Map_MagVar : WMM2025 ou magvar.ini).
    internal static partial class Map_Datacard
    {
        // Avions sans centrale à inertie et leur moyen de navigation. A MODIFIER ICI.
        //   "TACAN" : radiale + distance du TACAN ami le plus proche
        //   "VOR"   : pas de distance, intersection des radiales de 2 VOR amis
        // Un avion absent de la liste garde la latitude / longitude.
        // (plus tard : lire l'équipement dans les fichiers Lua de chaque module)
        private static readonly Dictionary<string, string> NoInsTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "F-100D", "TACAN" }, { "F-105D", "TACAN" }, { "F-5E", "TACAN" }, { "F-5E-3", "TACAN" },
            { "A-4E-C", "TACAN" }, { "MirageF1CE", "TACAN" },
            { "UH-1H", "VOR" }
        };

        private const double NavMaxM = 200 * 1852.0;      // balise prise jusqu'à 200 nm (portée d'un DME de l'époque), quelle que soit l'altitude
        private const double NavBaseM = 5000;              // départ / arrivée : nom de la base si elle est à moins de 5 km
        private const double NavOverM = 926;               // moins de 0,5 nm de la balise : "overhead"

        private class Beacon { public string Id = "", Name = ""; public double X, Y, Var; }

        // Ce qu'il faut pour écrire les positions d'un vol
        private class NavCtx
        {
            public string Kit = "TACAN";
            public Map_Projection Proj;
            public bool Magnetic;          // déclinaison connue : caps et radiales magnétiques
            public string Theatre = "";
            public DateTime Date;
            public readonly List<Beacon> Tacans = new List<Beacon>(), Vors = new List<Beacon>(), Bases = new List<Beacon>();
        }

        private static readonly Regex RegexTacanChannel = new Regex(@"\b(\d{1,3}[XY])\b", RegexOptions.IgnoreCase);

        // null = avion avec centrale (ou pas de bases) : la datacard garde la latitude / longitude
        private static NavCtx BuildNav(Map_Flight f, Dictionary<string, AirbaseInfo> bases, Map_Projection proj, string theatre, DateTime date)
        {
            string kit;
            if (f == null || bases == null || bases.Count == 0 || !NoInsTypes.TryGetValue(f.Type ?? "", out kit)) return null;

            var n = new NavCtx { Kit = kit, Proj = proj, Theatre = theatre ?? "", Date = date == DateTime.MinValue ? DateTime.Today : date };
            n.Magnetic = proj != null && f.Waypoints.Count > 0 && !double.IsNaN(Var(n, f.Waypoints[0].X, f.Waypoints[0].Y));

            foreach (KeyValuePair<string, AirbaseInfo> kv in bases)
            {
                AirbaseInfo a = kv.Value;
                bool placed = !(a.X == 0 && a.Y == 0) && Math.Abs(a.X) < 1e7 && Math.Abs(a.Y) < 1e7;
                if (!placed || a.BaseAirStart) continue;
                string name = !string.IsNullOrEmpty(a.AliasName) ? a.AliasName : kv.Key;       // le nom écrit dans le briefing
                n.Bases.Add(new Beacon { Name = name, X = a.X, Y = a.Y });

                // Balises : bases de notre camp, actives, fixes (un porte-avions bouge)
                if (a.Inactive || a.Ship || !string.Equals(a.Side, f.Side, StringComparison.OrdinalIgnoreCase)) continue;
                double decl = n.Magnetic ? Var(n, a.X, a.Y) : 0;
                if (double.IsNaN(decl)) decl = 0;

                Match m = RegexTacanChannel.Match(a.Tacan ?? "");
                if (m.Success) n.Tacans.Add(new Beacon { Id = m.Groups[1].Value.ToUpperInvariant(), Name = name, X = a.X, Y = a.Y, Var = decl });

                double mhz;
                if (double.TryParse((a.Vor ?? "").Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out mhz) && mhz > 100)
                    n.Vors.Add(new Beacon { Id = mhz.ToString("0.0#", CultureInfo.InvariantCulture), Name = name, X = a.X, Y = a.Y, Var = decl });
            }
            return n;
        }

        // Déclinaison au point DCS (degrés, est positif) ; NaN = inconnue
        private static double Var(NavCtx n, double x, double y)
        {
            if (n.Proj == null) return double.NaN;
            try
            {
                double lat, lon;
                string src;
                Map_Web.DcsToLatLon(n.Proj, x, y, out lat, out lon);
                return Map_MagVar.At(n.Theatre, lat, lon, n.Date, out src);
            }
            catch { return double.NaN; }
        }

        // Cap vrai de A vers B : sur le globe si la projection est connue, sinon sur la grille de la carte
        private static double TrueBearing(NavCtx n, double ax, double ay, double bx, double by)
        {
            if (n.Proj != null)
            {
                try
                {
                    double la1, lo1, la2, lo2;
                    Map_Web.DcsToLatLon(n.Proj, ax, ay, out la1, out lo1);
                    Map_Web.DcsToLatLon(n.Proj, bx, by, out la2, out lo2);
                    double p1 = la1 * Math.PI / 180, p2 = la2 * Math.PI / 180, dl = (lo2 - lo1) * Math.PI / 180;
                    double t = Math.Atan2(Math.Sin(dl) * Math.Cos(p2), Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl));
                    return (t * 180.0 / Math.PI + 360.0) % 360.0;
                }
                catch { }
            }
            return (Math.Atan2(by - ay, bx - ax) * 180.0 / Math.PI + 360.0) % 360.0;      // x = nord, y = est
        }

        // Cap d'un tronçon du plan de vol : magnétique si la déclinaison est connue
        private static double NavCourse(NavCtx n, Map_Waypoint a, Map_Waypoint b)
        {
            double h = TrueBearing(n, a.X, a.Y, b.X, b.Y);
            if (n.Magnetic)
            {
                double v = Var(n, a.X, a.Y);
                if (!double.IsNaN(v)) h -= v;
            }
            return h;
        }

        // 001 à 360, comme sur un compas
        private static string Deg(double d)
        {
            int i = (int)Math.Round(((d % 360.0) + 360.0) % 360.0);
            if (i == 0) i = 360;
            return i.ToString("000", CultureInfo.InvariantCulture);
        }

        private static double Range(Beacon b, Map_Waypoint w)
        {
            return Math.Sqrt((w.X - b.X) * (w.X - b.X) + (w.Y - b.Y) * (w.Y - b.Y));
        }

        // Radiale de la balise vers le point (magnétique avec la déclinaison de la balise)
        private static double Radial(NavCtx n, Beacon b, Map_Waypoint w)
        {
            return TrueBearing(n, b.X, b.Y, w.X, w.Y) - b.Var;
        }

        // Texte de la case "position" d'un waypoint ; "" = aucune balise utilisable
        private static string NavFix(NavCtx n, Map_Flight f, int i, bool imperial)
        {
            Map_Waypoint w = f.Waypoints[i];

            // Départ / arrivée : le nom de la base suffit
            if (i == 0 || i == f.Waypoints.Count - 1 || w.Role == "airfield")
            {
                Beacon b = n.Bases.OrderBy(x => Range(x, w)).FirstOrDefault();
                if (b != null && Range(b, w) <= NavBaseM) return b.Name;
            }

            if (n.Kit == "VOR") return VorCross(n, w);

            Beacon t = n.Tacans.OrderBy(x => Range(x, w)).FirstOrDefault();
            if (t == null) return "";
            double d = Range(t, w);
            if (d > NavMaxM) return "";
            if (d < NavOverM) return t.Id + "  overhead";
            return t.Id + "  " + Deg(Radial(n, t, w)) + "°/" + Dist(d, imperial);
        }

        // Intersection de 2 VOR : leurs directions vues du point doivent se croiser entre 30° et 150° (le plus près de 90°, balises proches)
        private static string VorCross(NavCtx n, Map_Waypoint w)
        {
            List<Beacon> near = n.Vors.Where(v => Range(v, w) <= NavMaxM).ToList();

            Beacon over = near.FirstOrDefault(v => Range(v, w) < NavOverM);
            if (over != null) return over.Id + "  overhead";

            Beacon b1 = null, b2 = null;
            double best = double.MaxValue;
            for (int i = 0; i < near.Count; i++)
                for (int k = i + 1; k < near.Count; k++)
                {
                    double ang = Math.Abs(TrueBearing(n, w.X, w.Y, near[i].X, near[i].Y) - TrueBearing(n, w.X, w.Y, near[k].X, near[k].Y)) % 360.0;
                    if (ang > 180) ang = 360 - ang;
                    if (ang < 30 || ang > 150) continue;
                    double score = Math.Abs(90 - ang) + (Range(near[i], w) + Range(near[k], w)) / 18520.0;      // 1 point par 10 nm
                    if (score < best) { best = score; b1 = near[i]; b2 = near[k]; }
                }
            if (b1 == null) return "";
            return b1.Id + " " + Deg(Radial(n, b1, w)) + "° x " + b2.Id + " " + Deg(Radial(n, b2, w)) + "°";
        }
    }
}
