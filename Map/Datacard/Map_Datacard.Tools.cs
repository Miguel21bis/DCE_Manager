using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Suite de Map_Datacard : lecture du briefing, unités de l'avion, choix des waypoints affichés, dessin de l'armement
    internal static partial class Map_Datacard
    {
        // ------------------------------------------------------------------
        //  Lecture du texte du briefing
        // ------------------------------------------------------------------

        private static string[] Lines(string part, string title, int max)
        {
            string body = Map_Briefing.Section(part, title);
            if (body == "") return new string[0];
            return body.Split('\n').Select(l => l.TrimEnd('\r', ' ')).Where(l => l.Trim() != "").Take(max).ToArray();
        }

        // Coupe une ligne de tableau texte sur les groupes de 2 espaces ou plus
        private static string[] Cells(string line)
        {
            return Regex.Split(line.Trim(), @"\s{2,}").Where(s => s != "").ToArray();
        }

        // Tableau "Package:" ou "Flight:" du briefing (la ligne 0 est l'en-tête)
        private static List<string[]> BriefRows(string part, string title)
        {
            return Lines(part, title, 12).Skip(1).Select(l => Cells(l)).Where(r => r.Length > 0).ToList();
        }

        // Une ligne de la radio-navigation : "Base: Larnaca Airbase VOR: 112.80 NDB: 432 ILS: RWY 228/110.80"
        private class NavLine { public string Role = "", Name = "", Tacan = "", Vor = "", Ndb = "", Ils = ""; }

        private static readonly Regex RegexNavKey = new Regex(@"\b(TACAN|VOR|NDB|ILS|ICLS):\s*", RegexOptions.IgnoreCase);
        private static readonly Regex RegexCommChannel = new Regex(@"\s*\bCOMM\s+Channel\s+(\S+)", RegexOptions.IgnoreCase);
        private static readonly Regex RegexAltFirst = new Regex(@"^((?:FL|A)\d{2,3})\s+", RegexOptions.IgnoreCase);
        private static readonly Regex RegexPattern = new Regex(@"\s*-?\s*(\S+\s*\(\d{1,2}h\d{2}\s*-\s*\d{1,2}h\d{2}\))", RegexOptions.IgnoreCase);
        private static readonly Regex RegexTacanFirst = new Regex(@"^(\d{1,3}[XY])\s+(.*)$", RegexOptions.IgnoreCase);

        private static List<NavLine> ParseNav(string[] lines)
        {
            var list = new List<NavLine>();
            foreach (string raw in lines)
            {
                int colon = raw.IndexOf(':');
                if (colon <= 0) continue;
                var n = new NavLine { Role = raw.Substring(0, colon).Trim() };
                string rest = raw.Substring(colon + 1).Trim();

                if (n.Role.Equals("Tanker", StringComparison.OrdinalIgnoreCase) || n.Role.Equals("AWACS", StringComparison.OrdinalIgnoreCase))
                {
                    // "17Y S-3B Tanker Shell41" : le TACAN est le premier mot
                    Match tm = RegexTacanFirst.Match(rest);
                    if (tm.Success) { n.Tacan = tm.Groups[1].Value.ToUpperInvariant(); n.Name = tm.Groups[2].Value.Trim(); }
                    else n.Name = rest;
                    list.Add(n);
                    continue;
                }

                MatchCollection keys = RegexNavKey.Matches(rest);
                n.Name = (keys.Count > 0 ? rest.Substring(0, keys[0].Index) : rest).Trim();
                for (int i = 0; i < keys.Count; i++)
                {
                    int s = keys[i].Index + keys[i].Length;
                    int e = i + 1 < keys.Count ? keys[i + 1].Index : rest.Length;
                    string v = rest.Substring(s, e - s).Trim();
                    string key = keys[i].Groups[1].Value.ToUpperInvariant();
                    switch (key)
                    {
                        case "TACAN": n.Tacan = v; break;
                        case "VOR": n.Vor = v; break;
                        case "NDB": n.Ndb = v; break;
                        default: n.Ils = (n.Ils == "" ? "" : n.Ils + "  ") + key + " " + v.Replace("RWY ", ""); break;
                    }
                }
                list.Add(n);
            }
            return list;
        }

        // Section "Communication:" -> MHz | Ch | Use | Name | TACAN | Notes ; "radio" = nom du premier poste
        private static List<string[]> CommRows(string part, List<NavLine> nav, Map_Flight flight, double missionStart, IEnumerable<Map_Flight> all, out string radio)
        {
            var rows = new List<string[]>();
            radio = "";
            foreach (string l in Lines(part, "Communication:", 60))
            {
                if (l.TrimStart().StartsWith("Radio:", StringComparison.OrdinalIgnoreCase))
                {
                    if (radio != "") break;                        // un seul poste radio (le premier)
                    radio = l.Substring(l.IndexOf(':') + 1).Trim();
                    continue;
                }
                // "ATC:   CVN-71 Theodore Roosevelt   127.500 MHz   Channel 2"  ->  cases séparées par 2 espaces ou plus
                string[] cells = Cells(l);
                string use = cells.Length > 0 ? cells[0] : "", freq = "", chan = "";
                var mid = new List<string>();
                for (int i = 1; i < cells.Length; i++)
                {
                    Match mf = Regex.Match(cells[i], @"^(\d+(?:\.\d+)?)\s*(MHz|kHz)$", RegexOptions.IgnoreCase);
                    Match mc = Regex.Match(cells[i], @"^Channel\s+(\S+)$", RegexOptions.IgnoreCase);
                    if (mf.Success) freq = mf.Groups[1].Value + (mf.Groups[2].Value.Equals("kHz", StringComparison.OrdinalIgnoreCase) ? " kHz" : "");
                    else if (mc.Success) chan = mc.Groups[1].Value;
                    else mid.Add(cells[i]);
                }
                int colon = use.IndexOf(':');
                if (colon >= 0)                                  // "Tanker: 59Y S-3B Tanker Shell41" -> Use = Tanker, le reste passe dans le nom
                {
                    string after = use.Substring(colon + 1).Trim();
                    use = use.Substring(0, colon).Trim();
                    if (after != "") mid.Insert(0, after);
                }
                string name = string.Join(" ", mid);

                // "... COMM Channel 6" dans le nom : le numéro va dans la colonne Ch
                Match mcc = RegexCommChannel.Match(name);
                if (mcc.Success)
                {
                    if (chan == "") chan = mcc.Groups[1].Value;
                    name = name.Remove(mcc.Index, mcc.Length).Trim();
                }
                // Horaires de passage "Texaco421 (16h54-17h08) - Texaco431 (17h08-23h08)" (ravitailleur, AWACS, AFAC) : ils vont dans Notes
                var pattern = new List<string>();
                foreach (Match mp in RegexPattern.Matches(name)) pattern.Add(mp.Groups[1].Value.Trim());
                if (pattern.Count > 0)
                {
                    name = RegexPattern.Replace(name, "").Trim(' ', '-');
                    for (int pi = 0; pi < pattern.Count; pi++) pattern[pi] = PatternMark(pattern[pi], flight, missionStart, all) + pattern[pi];
                }

                string tacan = "", ils = "";
                Match tm = RegexTacanFirst.Match(name);
                if (tm.Success) { tacan = tm.Groups[1].Value.ToUpperInvariant(); name = tm.Groups[2].Value; }      // ravitailleur : TACAN en tête du nom
                // Altitude du ravitailleur en tête du nom ("FL275 KC-135 ..." ou "A175 KC-135 ...") : elle va dans Notes
                string alt = "";
                Match am = RegexAltFirst.Match(name);
                if (am.Success) { alt = am.Groups[1].Value.ToUpperInvariant(); name = name.Substring(am.Length).Trim(); }
                NavLine hit = name == "" ? null : nav.FirstOrDefault(n => n.Name != "" && (name.IndexOf(n.Name, StringComparison.OrdinalIgnoreCase) >= 0 || n.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0));
                if (hit != null)
                {
                    if (tacan == "") tacan = hit.Tacan;
                    ils = hit.Ils != "" ? hit.Ils : (hit.Vor != "" ? "VOR " + hit.Vor : "");
                }
                // Use reste court : ce qui déborde passe dans Notes ("Strike Pack 9 F-105D" -> Use "Pack 9", Notes "Strike F-105D")
                const int UseMax = 9;
                Match pk = Regex.Match(use, @"^(\S+)\s+(Pack\s+\d+)\s*(.*)$", RegexOptions.IgnoreCase);
                string over = "";
                if (pk.Success) { use = pk.Groups[2].Value; over = (pk.Groups[1].Value + " " + pk.Groups[3].Value).Trim(); }
                else if (use.Length > UseMax)
                {
                    string[] words = use.Split(' ');
                    int k = 1, len = words[0].Length;
                    while (k < words.Length && len + 1 + words[k].Length <= UseMax) { len += 1 + words[k].Length; k++; }
                    over = string.Join(" ", words.Skip(k));
                    use = string.Join(" ", words.Take(k));
                }
                if (over != "") ils = ils == "" ? over : over + "  " + ils;
                if (alt != "") ils = ils == "" ? alt : alt + "  " + ils;
                if (pattern.Count > 0) ils = string.Join("\n", pattern) + (ils != "" ? "\n" + ils : "");
                if (freq == "" && chan == "") continue;          // ligne de texte (ex. "Da Nang Takeoff time..."), pas une radio
                rows.Add(new[] { freq, chan, use, name, tacan, ils });
            }
            return rows;
        }

        // ------------------------------------------------------------------
        //  Horaires de passage des ravitailleurs / AWACS : utiles pour ce vol, ou non
        // ------------------------------------------------------------------

        private const int NearMinutes = 20;     // durée minimale de présence près du ravitailleur (recherche dans +/- 20 min autour du passage)
        private static readonly Regex RegexPatternParts = new Regex(@"^(\S+)\s*\((\d{1,2})h(\d{2})\s*-\s*(\d{1,2})h(\d{2})\)$");

        private static string NormCallsign(string s)
        {
            return Regex.Replace(s ?? "", @"[^A-Za-z0-9]", "").ToLowerInvariant();         // "Texaco 421" et "Texaco421" -> "texaco421"
        }

        // Début de la ligne : MarkGood = horaire compatible, MarkBad = hors de la période du vol, rien = on ne sait pas
        private static string PatternMark(string entry, Map_Flight f, double missionStart, IEnumerable<Map_Flight> all)
        {
            Match m = RegexPatternParts.Match(entry);
            if (!m.Success || f == null || f.Times == null || f.Times.Length == 0) return "";

            double t1 = int.Parse(m.Groups[2].Value) * 3600 + int.Parse(m.Groups[3].Value) * 60;
            double t2 = int.Parse(m.Groups[4].Value) * 3600 + int.Parse(m.Groups[5].Value) * 60;

            // Par défaut : tout le vol. Si on retrouve le circuit du ravitailleur : seulement autour du moment où le vol passe près de lui
            double lo = missionStart + f.Times[0], hi = missionStart + f.Times[f.Times.Length - 1];
            double near;
            if (all != null && TimeNearTanker(f, m.Groups[1].Value, all, out near))
            {
                lo = missionStart + near - NearMinutes * 60;
                hi = missionStart + near + NearMinutes * 60;
            }

            // Il faut pouvoir rester NearMinutes minutes près du ravitailleur : la fenêtre doit recouvrir au moins ce temps
            double need = Math.Min(NearMinutes * 60, hi - lo);
            foreach (int day in new[] { -86400, 0, 86400 })        // heures au-delà de 24 h (jour suivant)
                if (Math.Min(t2 + day, hi) - Math.Max(t1 + day, lo) >= need) return MarkGood.ToString();
            return MarkBad.ToString();
        }

        // Heure (secondes depuis le début de la mission) où le vol est au plus près du circuit du ravitailleur / AWACS
        private static bool TimeNearTanker(Map_Flight f, string callsign, IEnumerable<Map_Flight> all, out double near)
        {
            near = 0;
            string key = NormCallsign(callsign);
            if (key == "" || f.Waypoints.Count == 0) return false;

            Map_Flight tk = null;
            foreach (Map_Flight x in all)
                if (!ReferenceEquals(x, f) && NormCallsign(x.Callsign) == key) { tk = x; break; }
            if (tk == null)             // indicatif un peu différent (numéro d'avion) : on accepte le même début
                foreach (Map_Flight x in all)
                {
                    string c = NormCallsign(x.Callsign);
                    if (!ReferenceEquals(x, f) && c.Length >= 5 && (key.StartsWith(c) || c.StartsWith(key))) { tk = x; break; }
                }
            if (tk == null) return false;

            // Le circuit : le point d'orbite (et, pour un hippodrome, le point suivant, relié par des points tous les 5 km)
            var orbit = new List<double[]>();
            for (int i = 0; i < tk.Waypoints.Count; i++)
            {
                Map_Waypoint w = tk.Waypoints[i];
                if (string.IsNullOrEmpty(w.OrbitPattern)) continue;
                orbit.Add(new[] { w.X, w.Y });
                if (w.OrbitPattern == "Race-Track" && i + 1 < tk.Waypoints.Count)
                {
                    Map_Waypoint b = tk.Waypoints[i + 1];
                    double len = Math.Sqrt((b.X - w.X) * (b.X - w.X) + (b.Y - w.Y) * (b.Y - w.Y));
                    int steps = Math.Max(1, (int)(len / 5000));
                    for (int s = 1; s <= steps; s++) orbit.Add(new[] { w.X + (b.X - w.X) * s / steps, w.Y + (b.Y - w.Y) * s / steps });
                }
            }
            if (orbit.Count == 0) return false;

            // Le trajet du vol, découpé tous les 2 km, avec l'heure de chaque point
            double best = double.MaxValue;
            for (int i = 0; i < f.Waypoints.Count; i++)
            {
                Map_Waypoint a = f.Waypoints[i > 0 ? i - 1 : 0], b = f.Waypoints[i];
                double len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                int steps = i == 0 ? 1 : Math.Max(1, (int)(len / 2000));
                for (int s = (i == 0 ? 1 : 0); s <= steps; s++)
                {
                    double fr = (double)s / steps;
                    double x = a.X + (b.X - a.X) * fr, y = a.Y + (b.Y - a.Y) * fr;
                    double t = i == 0 ? f.Times[0] : f.Times[i - 1] + (f.Times[i] - f.Times[i - 1]) * fr;
                    foreach (double[] o in orbit)
                    {
                        double d = (o[0] - x) * (o[0] - x) + (o[1] - y) * (o[1] - y);
                        if (d < best) { best = d; near = t; }
                    }
                }
            }
            return best < double.MaxValue;
        }

        // Météo : le texte s'arrête avant les règles d'engagement, la date et l'ordre de bataille (autres sujets, hors datacard)
        private static readonly Regex RegexMeteoEnd = new Regex(@"^(ROE\b|Order of Battle|[A-Z][a-z]+ \d{1,2}, \d{4})", RegexOptions.IgnoreCase);

        private static readonly Regex RegexMeteoLabel = new Regex(@"^[A-Za-z ]{2,20}\s*:");

        // On ne garde que les données météo : "Weather data", METAR (jusqu'au "=" final), ou lignes "Libellé : valeur".
        // Le texte de briefing qui suit (histoire, forces en présence...) est écarté.
        private static string[] MeteoLines(string part)
        {
            string[] all = Lines(part, "Meteo:", 40).TakeWhile(l => !RegexMeteoEnd.IsMatch(l.Trim())).ToArray();
            int m = Array.FindIndex(all, l => l.TrimStart().StartsWith("METAR", StringComparison.OrdinalIgnoreCase));
            if (m >= 0)
            {
                int end = m;
                while (end < all.Length - 1 && end - m < 2 && !all[end].TrimEnd().EndsWith("=")) end++;
                return all.Take(end + 1).ToArray();
            }
            return all.TakeWhile(l => RegexMeteoLabel.IsMatch(l.Trim())).Take(12).ToArray();
        }

        // "You are tasked to strike OBJ_Towla with a Time On Target of 06h58."
        private static string TaskedLine(string part)
        {
            if (string.IsNullOrEmpty(part)) return "";
            foreach (string l in part.Split('\n'))
                if (l.TrimStart().StartsWith("You are tasked", StringComparison.OrdinalIgnoreCase)) return l.Trim();
            return "";
        }

        // ------------------------------------------------------------------
        //  Unités : UTIL_Data.lua de ScriptsMod (instrumentUnits de l'avion, sinon de son parent
        //  "inheritedFrom"), sinon le réglage Metric / Imperial de la carte.
        //  Le fichier appelle des fonctions de ScriptsMod : on le lit comme du texte, sans l'exécuter.
        // ------------------------------------------------------------------

        private class AircraftData { public string Units = "", Parent = ""; }

        private static Dictionary<string, AircraftData> _aircraft;
        private static string _aircraftStamp = "";

        // Dans l'ordre : commentaires, début d'une entrée ["type"] = {, les 2 champs voulus, autres textes, accolades
        private static readonly Regex RegexLua = new Regex(
            @"(?<com>--\[\[.*?\]\]|--[^\n]*)" +
            @"|\[\s*""(?<key>[^""\n]+)""\s*\]\s*=\s*(?<kopen>\{)" +
            @"|\b(?<field>instrumentUnits|inheritedFrom)\s*=\s*""(?<value>[^""\n]*)""" +
            @"|(?<str>""(?:\\.|[^""\\\n])*""|'(?:\\.|[^'\\\n])*')" +
            @"|(?<open>\{)|(?<close>\})", RegexOptions.Singleline);

        private static bool UseImperial(string type)
        {
            string u = InstrumentUnits(type);
            if (u == "imperial") return true;
            if (u == "metric" || u == "russian") return false;     // "russian" = métrique
            return !Map_Units.Metric;
        }

        private static string InstrumentUnits(string type)
        {
            try
            {
                string path = Path.Combine(ParamConf.PATH_SavedGames_DCS ?? "", "Mods", "tech", "DCE", "ScriptsMod.NG", "UTIL_Data.lua");
                if (!File.Exists(path)) return "";

                string stamp = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
                if (_aircraft == null || stamp != _aircraftStamp)
                {
                    _aircraft = ReadAircraft(File.ReadAllText(path).Replace("\r", ""));
                    _aircraftStamp = stamp;
                }

                AircraftData a;
                for (int depth = 0; depth < 5 && type != null && _aircraft.TryGetValue(type, out a); depth++)
                {
                    if (a.Units != "") return a.Units;
                    type = a.Parent;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Datacard | UTIL_Data.lua : " + ex.Message);
            }
            return "";
        }

        private static Dictionary<string, AircraftData> ReadAircraft(string text)
        {
            var list = new Dictionary<string, AircraftData>(StringComparer.Ordinal);
            Match start = Regex.Match(text, @"^[ \t]*Data_divers\s*=\s*\{", RegexOptions.Multiline);
            if (!start.Success) return list;

            int depth = 1;
            AircraftData current = null;
            for (Match m = RegexLua.Match(text, start.Index + start.Length); m.Success && depth > 0; m = m.NextMatch())
            {
                if (m.Groups["kopen"].Success)
                {
                    if (depth == 1) { current = new AircraftData(); list[m.Groups["key"].Value] = current; }
                    depth++;
                }
                else if (m.Groups["open"].Success) depth++;
                else if (m.Groups["close"].Success) depth--;
                else if (m.Groups["field"].Success && depth == 2 && current != null)
                {
                    if (m.Groups["field"].Value == "instrumentUnits") current.Units = m.Groups["value"].Value.ToLowerInvariant();
                    else current.Parent = m.Groups["value"].Value;
                }
            }
            return list;
        }

        // ------------------------------------------------------------------
        //  Waypoints affichés dans le plan de vol
        // ------------------------------------------------------------------

        // Avions récents avec centrale à inertie : seuls les waypoints au nom utile sont gardés. A MODIFIER ICI.
        private static readonly string[] InsTypes =
        {
            "FA-18C_hornet", "F-16C_50", "A-10C", "A-10C_2", "JF-17", "F-15ESE", "F-15E",
            "AV8BNA", "AH-64D_BLK_II", "CH-47Fbl1", "OH58D"
        };

        // "Nav", "Nav 2" ou pas de nom
        private static readonly Regex RegexNoName = new Regex(@"^(NAV[\s_\-]*\d*)?$", RegexOptions.IgnoreCase);

        private static bool Apart(Map_Waypoint a, Map_Waypoint b)
        {
            return (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) >= 100.0 * 100.0;
        }

        // Numéros (d'origine) des waypoints à écrire
        private static List<int> ShownWaypoints(Map_Flight f)
        {
            int n = f.Waypoints.Count;
            Func<int, bool> useful = i => i == 0 || i == n - 1 || !RegexNoName.IsMatch(f.Waypoints[i].ShortName);

            // Tous les avions : de deux waypoints voisins superposés (moins de 100 m), un seul reste
            var list = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (list.Count == 0 || Apart(f.Waypoints[list[list.Count - 1]], f.Waypoints[i])) list.Add(i);
                else if (useful(i) && !useful(list[list.Count - 1])) list[list.Count - 1] = i;
            }

            if (InsTypes.Contains(f.Type)) list = list.Where(useful).ToList();
            return list;
        }

        // ------------------------------------------------------------------
        //  Armement : liste des stations
        // ------------------------------------------------------------------

        private const int StationH = 23;

        private static void DrawLoadout(Card c, Map_Loadout lo)
        {
            List<string> names = lo.Pylons.Select(p => p.Key + "  " + Map_Loadout.Pretty(p.Value)).ToList();

            // 3 colonnes si tous les noms y tiennent, sinon 2, sinon 1
            float widest = names.Max(s => c.Measure(s, c.Cell)) + 16;
            int cols = widest <= Full / 3f ? 3 : (widest <= Full / 2f ? 2 : 1);
            int rows = (names.Count + cols - 1) / cols;
            int boxH = rows * StationH + 4;

            c.Need(6 + BarH + boxH);
            c.HeaderBar("LOADOUT");
            int top = c.Y;

            float colW = Full / (float)cols;
            for (int i = 0; i < names.Count; i++)
            {
                int col = i / rows, row = i % rows;
                c.Text(names[i], c.Cell, new RectangleF(M + col * colW + 8, top + 2 + row * StationH, colW - 10, StationH), false);
            }
            for (int col = 1; col < cols; col++) c.G.DrawLine(c.ThinPen, M + col * colW, top, M + col * colW, top + boxH);
            c.G.DrawRectangle(c.GridPen, M, top, Full, boxH);
            c.Y = top + boxH;
        }
    }

    // Fenêtre d'aperçu de la datacard : les pages côte à côte, un seul Save (tous les PNG), un Copy par page
    internal class Map_UI_DatacardForm : Form
    {
        private readonly List<Bitmap> _pages;
        private readonly string _name;
        private readonly ToolTip _tip = new ToolTip();
        private readonly Panel _view = new Panel { Dock = DockStyle.Fill, BackColor = Color.DimGray };

        public Map_UI_DatacardForm(List<Bitmap> pages, string flightName)
        {
            _pages = pages;
            _name = flightName;
            Text = "Datacard - " + flightName;
            StartPosition = FormStartPosition.CenterParent;
            Rectangle screen = Screen.FromPoint(Cursor.Position).WorkingArea;
            Size = new Size(Math.Min(pages.Count * (Map_Datacard.W + 8) + 30, screen.Width),
                            Math.Min(Map_Datacard.H + 100, screen.Height));
            MinimumSize = new Size(600, 500);

            var buttons = new Panel { Dock = DockStyle.Top, Height = 38 };
            var btnSave = new Button { Text = "Save as PNG...", Location = new Point(8, 6), Size = new Size(120, 26) };
            btnSave.Click += (s, e) => Save();
            _tip.SetToolTip(btnSave, "Save all the pages: one PNG file for each page (name - 1, name - 2).");
            buttons.Controls.Add(btnSave);

            for (int i = 0; i < pages.Count; i++)
            {
                Bitmap page = pages[i];
                var btn = new Button { Text = "Copy page " + (i + 1), Location = new Point(140 + i * 108, 6), Size = new Size(102, 26) };
                btn.Click += (s, e) => { try { Clipboard.SetImage(page); } catch (Exception ex) { MessageBox.Show(ex.Message, "Datacard"); } };
                _tip.SetToolTip(btn, "Copy page " + (i + 1) + " to the clipboard.");
                buttons.Controls.Add(btn);
                _view.Controls.Add(new PictureBox { Image = page, SizeMode = PictureBoxSizeMode.Zoom });
            }

            Controls.Add(_view);
            Controls.Add(buttons);
            _view.Resize += (s, e) => PlacePages();
            PlacePages();
        }

        // Les pages sont réduites pour tenir dans la fenêtre (les PNG gardent leur taille)
        private void PlacePages()
        {
            const int gap = 8;
            int n = _view.Controls.Count;
            if (n == 0) return;
            float k = Math.Min((_view.ClientSize.Height - 2 * gap) / (float)Map_Datacard.H,
                               (_view.ClientSize.Width - (n + 1) * gap) / (float)(n * Map_Datacard.W));
            k = Math.Max(0.1f, Math.Min(1f, k));
            int w = (int)(Map_Datacard.W * k), h = (int)(Map_Datacard.H * k);
            int x = Math.Max(gap, (_view.ClientSize.Width - n * w - (n - 1) * gap) / 2);
            for (int i = 0; i < n; i++) _view.Controls[i].Bounds = new Rectangle(x + i * (w + gap), gap, w, h);
        }

        private void Save()
        {
            string safe = new string(_name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());
            using (var dlg = new SaveFileDialog { Filter = "PNG image|*.png", FileName = "Datacard - " + safe + ".png", OverwritePrompt = false })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string folder = Path.GetDirectoryName(dlg.FileName);
                    string stem = Path.GetFileNameWithoutExtension(dlg.FileName);
                    List<string> files = _pages.Select((p, i) => Path.Combine(folder, stem + " - " + (i + 1) + ".png")).ToList();

                    // Les fichiers écrits portent un numéro : la question "remplacer ?" est posée ici
                    if (files.Any(File.Exists)
                        && MessageBox.Show(this, "These files already exist. Replace them?\n\n" + string.Join("\n", files.Select(Path.GetFileName)),
                            "Datacard", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

                    for (int i = 0; i < _pages.Count; i++) _pages[i].Save(files[i], ImageFormat.Png);
                    MessageBox.Show(this, "Saved:\n\n" + string.Join("\n", files.Select(Path.GetFileName)), "Datacard");
                }
                catch (Exception ex) { MessageBox.Show(ex.Message, "Datacard"); }
            }
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            _tip.Dispose();
            foreach (Bitmap b in _pages) b.Dispose();
        }
    }
}
