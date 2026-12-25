using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Briefing d'un vol : le texte de la mission (dictionary) contient une "BRIEFING Part" par vol joueur, mises bout à bout.
    // Ici on retrouve la partie du vol choisi, et on la découpe en sections pour la datacard.
    internal static class Map_Briefing
    {
        private static readonly Regex RegexPart = new Regex(@"_{10,}\s*BRIEFING Part:\s*_{10,}", RegexOptions.IgnoreCase);
        private static readonly Regex RegexFlightName = new Regex(@"^\s*Pack\s+(\d+)\s+-\s+(.+)\s+-\s+(.+?)\s*$", RegexOptions.IgnoreCase);   // " - " avec espaces : le nom d'escadron peut contenir des tirets (VFA-106, 450 M-E/P-2)
        private static readonly Regex RegexPackage = new Regex(@"Package:\s*(\d+)", RegexOptions.IgnoreCase);

        // Titres de sections connus d'une partie de briefing (dans l'ordre où DCE les écrit)
        public static readonly string[] Sections = { "Target:", "Package:", "Flight:", "Bullseye:", "Flightplan:", "Radio Navigation:", "Communication:", "Meteo:" };

        // La partie du briefing qui concerne ce vol ("" si le texte n'en a pas pour lui).
        // Reconnaissance : nom du vol "Pack 1 - 450 M-E/P-2 - Strike 1" -> package 1, escadron "450 M-E/P-2", mission "Strike".
        public static string PartFor(Map_Flight f, string text)
        {
            if (f == null || string.IsNullOrEmpty(text)) return "";

            Match nm = RegexFlightName.Match(f.Name);
            if (!nm.Success) return "";
            string pack = nm.Groups[1].Value;
            string squad = nm.Groups[2].Value.Trim();
            string task = Regex.Replace(nm.Groups[3].Value, @"\s*\d+$", "").Trim();      // "Strike 1" -> "Strike"

            string[] parts = RegexPart.Split(text);
            var found = new List<string>();
            for (int i = 1; i < parts.Length; i++)
            {
                string part = parts[i].Trim('\n', '\r', ' ');

                // 1re ligne utile = titre : "____ SA342M 450 M-E/P-2 Strike ____"
                string title = part.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Replace("_", "").Trim() != "") ?? "";
                if (title.IndexOf(squad, StringComparison.OrdinalIgnoreCase) < 0 || title.IndexOf(task, StringComparison.OrdinalIgnoreCase) < 0) continue;

                Match pm = RegexPackage.Match(part);
                if (!pm.Success || pm.Groups[1].Value != pack) continue;
                found.Add(CleanPart(part));
            }
            return string.Join("\n\n", found);
        }

        // Ligne du vol dans le tableau "Air Tasking Order" (Pack / Sorties / Type / Mission / TOT), avec son en-tête.
        // Sert pour les vols sans partie de briefing (vols IA). "" si le vol n'y est pas.
        public static string AtoLine(Map_Flight f, string text)
        {
            if (f == null || f.Package < 0 || string.IsNullOrEmpty(text)) return "";

            string header = "", samePack = "", sameType = "";
            bool inTable = false;
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.TrimEnd('\r');
                if (l.TrimStart().StartsWith("Pack", StringComparison.OrdinalIgnoreCase) && l.IndexOf("Sorties", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    header = l.Trim();
                    inTable = true;
                    continue;
                }
                if (!inTable) continue;
                if (l.Trim() == "") { inTable = false; continue; }

                Match m = Regex.Match(l, @"^\s*(\d+)\s+\d+\s+(\S+)");
                if (!m.Success || m.Groups[1].Value != f.Package.ToString()) continue;
                if (samePack == "") samePack = l.Trim();
                if (sameType == "" && m.Groups[2].Value.Equals(f.Type, StringComparison.OrdinalIgnoreCase)) sameType = l.Trim();
            }
            string line = sameType != "" ? sameType : samePack;
            return line == "" ? "" : header + "\n" + line;
        }

        // Enlève les lignes de soulignés, garde le titre
        private static string CleanPart(string part)
        {
            var lines = new List<string>();
            foreach (string raw in part.Split('\n'))
            {
                string l = raw.TrimEnd('\r');
                string bare = l.Replace("_", "").Trim();
                if (l.Trim().Length > 5 && bare == "") continue;                // ligne de soulignés
                if (l.Trim().StartsWith("_") && bare != "") l = bare.ToUpperInvariant();   // ligne de titre
                lines.Add(l.TrimEnd());
            }
            return string.Join("\n", lines).Trim('\n');
        }

        // Texte d'une section (de son titre jusqu'au titre suivant), ou "" ; sans la ligne du titre
        public static string Section(string part, string title)
        {
            if (string.IsNullOrEmpty(part)) return "";
            string[] lines = part.Split('\n');
            var result = new List<string>();
            bool inside = false;
            foreach (string raw in lines)
            {
                string l = raw.TrimEnd('\r');
                string t = l.Trim();
                bool isTitle = Sections.Any(s => t.Equals(s, StringComparison.OrdinalIgnoreCase));
                if (isTitle) { inside = t.Equals(title, StringComparison.OrdinalIgnoreCase); continue; }
                if (inside) result.Add(l);
            }
            return string.Join("\n", result).Trim('\n', ' ');
        }
    }

    // Armement lu dans la charge (payload) d'un avion du vol : stations -> CLSID, carburant, leurres, canon
    internal class Map_Loadout
    {
        public string Name = "";        // nom du loadout, s'il est resté dans le fichier mission (sinon vide)
        public SortedDictionary<int, string> Pylons = new SortedDictionary<int, string>();
        public double Fuel = -1, Flare = -1, Chaff = -1, Gun = -1;

        public static Map_Loadout Of(Map_Flight f)
        {
            Dictionary<string, object> units = Sub(f.Source, "units");
            if (units == null) return null;

            // L'avion du joueur d'abord, sinon le premier
            Dictionary<string, object> pick = null;
            foreach (object uo in units.Values)
            {
                var u = uo as Dictionary<string, object>;
                if (u == null) continue;
                if (pick == null) pick = u;
                object sk;
                if (u.TryGetValue("skill", out sk) && (string.Equals(sk as string, "Player", StringComparison.OrdinalIgnoreCase) || string.Equals(sk as string, "Client", StringComparison.OrdinalIgnoreCase)))
                { pick = u; break; }
            }
            Dictionary<string, object> payload = Sub(pick, "payload");
            if (payload == null) return null;

            var lo = new Map_Loadout();
            Dictionary<string, object> pylons = Sub(payload, "pylons");
            if (pylons != null)
                foreach (KeyValuePair<string, object> kv in pylons)
                {
                    int n;
                    var st = kv.Value as Dictionary<string, object>;
                    object cl;
                    if (st == null || !int.TryParse(kv.Key, out n) || !st.TryGetValue("CLSID", out cl)) continue;
                    string id = cl as string;
                    if (!string.IsNullOrEmpty(id)) lo.Pylons[n] = id;
                }
            lo.Name = FindName(payload, pick, f.Source);
            lo.Fuel = Num(payload, "fuel");
            lo.Flare = Num(payload, "flare");
            lo.Chaff = Num(payload, "chaff");
            lo.Gun = Num(payload, "gun");
            return lo;
        }

        // DCS n'écrit normalement pas le nom du loadout dans la mission : on regarde les clés possibles (charge, avion, groupe)
        private static readonly string[] NameKeys = { "name", "loadout", "loadoutName", "payloadName", "payload_name", "Loadout", "pylonsName" };

        private static string FindName(Dictionary<string, object> payload, Dictionary<string, object> unit, Dictionary<string, object> group)
        {
            foreach (Dictionary<string, object> d in new[] { payload, unit, group })
            {
                if (d == null) continue;
                foreach (string k in NameKeys)
                {
                    if (k == "name" && d != payload) continue;          // avion / groupe : "name" = nom de l'unité, pas du loadout
                    object v;
                    string t = d.TryGetValue(k, out v) ? v as string : null;
                    if (!string.IsNullOrWhiteSpace(t)) return t.Trim();
                }
            }
            // Rien trouvé : on note les clés de la charge dans le journal (une fois) pour savoir où chercher
            if (!_logged)
            {
                _logged = true;
                DCE_Manager.Utils.FormUtils.LogRegister("Map_Loadout | no loadout name found. payload keys: " + string.Join(",", payload.Keys)
                    + " | unit keys: " + (unit == null ? "-" : string.Join(",", unit.Keys)));
            }
            return "";
        }
        private static bool _logged;

        private static Dictionary<string, object> Sub(Dictionary<string, object> d, string key)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) ? v as Dictionary<string, object> : null;
        }

        private static double Num(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v is double ? (double)v : -1;
        }

        // Nom lisible d'un CLSID. Les codes de type GUID ne sont pas traduisibles sans la base de données de DCS : on garde un code court.
        public static string Pretty(string clsid)
        {
            string s = clsid.Trim().Trim('{', '}');
            if (Regex.IsMatch(s, @"^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$"))
                return "store " + s.Substring(0, 8);
            int star = s.LastIndexOf('*');
            if (star >= 0 && star + 1 < s.Length) s = s.Substring(star + 1);         // "LAU-115_2*LAU-127_AIM-120C" -> "LAU-127_AIM-120C"
            s = Regex.Replace(s, @"^LAU-\d+[A-Z]?(/[A-Z])?_", "");
            return s.Replace('_', ' ').Trim();
        }

        // Famille de l'emport : décide de la forme dessinée
        public static string Kind(string clsid)
        {
            string u = clsid.ToUpperInvariant();
            if (u.Contains("TANK") || u.Contains("PTB") || u.Contains("FUEL") || u.Contains("DROP")) return "tank";
            if (u.Contains("POD") || u.Contains("ECM") || u.Contains("LANTIRN") || u.Contains("TGP") || u.Contains("ATFLIR") || u.Contains("LITENING")
                || u.Contains("SNIPER") || u.Contains("AN/") || u.Contains("JAMMER") || u.Contains("DEFLECTOR") || u.Contains("SMOKE")) return "pod";
            if (u.Contains("GBU") || u.Contains("CBU") || u.Contains("BLU") || u.Contains("MK-8") || u.Contains("MK_8") || u.Contains("MK8") || u.Contains("FAB")
                || u.Contains("BETAB") || u.Contains("ROCKEYE") || u.Contains("M117") || u.Contains("BDU") || u.Contains("BOMB") || u.Contains("KAB") || u.Contains("SAB")) return "bomb";
            if (u.Contains("S-8") || u.Contains("S-5") || u.Contains("S-13") || u.Contains("S-24") || u.Contains("UB-") || u.Contains("HYDRA") || u.Contains("ROCKET")
                || u.Contains("LAU-68") || u.Contains("LAU-61") || u.Contains("B-8") || u.Contains("B-13")) return "rocket";
            if (u.Contains("AIM") || u.Contains("AGM") || u.Contains("R-") || u.Contains("HOT") || u.Contains("MISSILE") || u.Contains("PHOENIX") || u.Contains("MAVERICK")
                || u.Contains("HELLFIRE") || u.Contains("MICA") || u.Contains("MAGIC") || u.Contains("KH-") || u.Contains("X-") || u.Contains("ATAKA") || u.Contains("VIKHR")) return "missile";
            return "other";
        }
    }

    

    // Petite fenêtre (non modale) avec le texte d'un élément au sol : nom du groupe / de l'unité, type, position et tous ses champs
    internal class Map_UI_GroundInfo : Form
    {
        private readonly TextBox _box;

        public Map_UI_GroundInfo()
        {
            Text = "Ground element";
            FormBorderStyle = FormBorderStyle.SizableToolWindow;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(430, 520);
            ShowInTaskbar = false;

            var btnCopy = new Button { Text = "Copy all", Dock = DockStyle.Top, Height = 26 };
            btnCopy.Click += (s, e) => { try { Clipboard.SetText(_box.Text); } catch (Exception ex) { MessageBox.Show(ex.Message, "Copy"); } };
            _box = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, Font = new Font("Consolas", 9f), BackColor = Color.White };
            Controls.Add(_box);
            Controls.Add(btnCopy);
        }

        public void ShowUnit(Map_GroundUnit u, Map_Projection proj)
        {
            CultureInfo c = CultureInfo.InvariantCulture;
            Map_GroundGroup g = u.Group;
            var sb = new StringBuilder();
            Text = (u.Red ? "Red" : "Blue") + " - " + (g != null ? g.Name : u.Name);

            if (g != null)
            {
                sb.AppendLine("GROUP : " + g.Name);
                sb.AppendLine("Side     : " + (g.Red ? "red" : "blue") + "   Country : " + g.Country + "   Kind : " + g.Category + "   Units : " + g.Units.Count);
                AppendFields(sb, g.Src, "units", "route");
                sb.AppendLine();
            }

            sb.AppendLine("UNIT : " + u.Name);
            sb.AppendLine("Type     : " + u.Type);
            sb.AppendLine("Position : x " + u.X.ToString("0", c) + "  y " + u.Y.ToString("0", c) + "  (x = north, y = east)");
            if (proj != null)
            {
                try
                {
                    double lat, lon;
                    Map_Web.DcsToLatLon(proj, u.X, u.Y, out lat, out lon);
                    sb.AppendLine("Lat/Lon  : " + lat.ToString("0.00000", c) + "  " + lon.ToString("0.00000", c));
                }
                catch { }
            }
            AppendFields(sb, u.Src, "x", "y", "name", "type");

            if (g != null && g.Units.Count > 1)
            {
                sb.AppendLine();
                sb.AppendLine("OTHER UNITS OF THE GROUP");
                foreach (Map_GroundUnit o in g.Units)
                    if (o != u) sb.AppendLine("  " + o.Name + "   [" + o.Type + "]");
            }

            _box.Text = sb.ToString();
            _box.SelectionStart = 0;
            _box.SelectionLength = 0;
        }

        // Tous les champs simples (texte, nombre, oui / non) d'une table Lua ; "heading" est en radians dans le fichier, on ajoute les degrés
        private static void AppendFields(StringBuilder sb, Dictionary<string, object> d, params string[] skip)
        {
            if (d == null) return;
            CultureInfo c = CultureInfo.InvariantCulture;
            foreach (KeyValuePair<string, object> kv in d.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (skip.Contains(kv.Key) || kv.Value is Dictionary<string, object> || kv.Value == null) continue;
                string v;
                if (kv.Value is double)
                {
                    double n = (double)kv.Value;
                    v = n.ToString("0.###", c);
                    if (kv.Key == "heading") v += "  (" + ((n * 180.0 / Math.PI + 360.0) % 360.0).ToString("0", c) + " deg)";
                }
                else v = Convert.ToString(kv.Value, c);
                sb.AppendLine(kv.Key.PadRight(9) + ": " + v);
            }
        }
    }

    
}
