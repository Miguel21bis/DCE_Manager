using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Une zone de la campagne (Init\camp_zones.lua). "Type" = à quoi elle sert, "Geo.Tool" = sa forme : tout type accepte toute forme.
    // La géométrie est un Map_DrawItem : on réutilise son dessin, ses poignées, son déplacement.
    // Point d'origine d'une zone importée (nom et place de la trigger zone de base_mission) : gardé même si la forme change
    internal class Map_ZoneOrigin
    {
        public string Name = "";
        public double X, Y;
    }

    internal class Map_Zone
    {
        public string Name = "";
        public string Type = "routePackage";
        public string Side = "blue";                    // blue / red / common
        public bool ShowInGame;                         // dessinée aussi dans base_mission.miz (visible des joueurs sur la carte F10)
        public string Army = "";                        // lue dans various_table.lua (RoutePackages) ; jamais écrite ici
        public Map_DrawItem Geo = new Map_DrawItem();   // Tool : polygon / line / circle / marker (= point) / oval
        public double Radius2, Angle;                   // ovale seulement : 2e rayon (m) et angle (degrés)
        public List<Map_ZoneOrigin> Origin = new List<Map_ZoneOrigin>();   // vide pour une zone dessinée à la main

        // Champs que DCE_Manager ne connaît pas (ajoutés à la main par un campaignMaker) : clé -> texte Lua, réécrits tels quels
        public SortedDictionary<string, string> Extra = new SortedDictionary<string, string>(StringComparer.Ordinal);

        // Pattern (hippodrome) : Geo est une ligne de 2 points, [0] = Station 1, [1] = Station 2
        public bool Pattern;

        // Trigger zone lue dans base_mission (pas dans camp_zones.lua) : clé dans la table, "" pour une zone DCE_Manager
        public string MizKey = "";
        public int ZoneId;
        public bool InMission { get { return MizKey != ""; } }

        public string Shape
        {
            get { return Pattern ? "pattern" : Geo.Tool == "marker" ? "point" : Geo.Tool; }
        }

        // Centre de la zone : toujours écrit dans le fichier (x, y), pour qu'un script qui ignore la forme ait un point
        public double[] Center()
        {
            if (Geo.Points.Count == 0) return new[] { 0.0, 0.0 };
            return new[] { Geo.Points.Average(p => p[0]), Geo.Points.Average(p => p[1]) };
        }

        public override string ToString()       // ligne de la liste du panneau
        {
            if (InMission) return "[mission]  " + Name + "   (" + Shape + ")";
            if (Pattern) return Name + "   -   " + Side + "   (pattern " + Math.Round(Map_Zones.PatternAxis(this)) + "°)" + (ShowInGame ? "" : "   - hidden from players");
            return Name + "   -   " + Side + (Army == "" ? "" : ", " + Army) + "   (" + Shape + ")" + (ShowInGame ? "" : "   - hidden from players");
        }
    }

    // Lecture / écriture de Init\camp_zones.lua :  camp_zones = { ["nom"] = { type, shape, side, showInGame, x, y, radius, points }, }
    internal static class Map_Zones
    {
        private static readonly string[] KnownKeys = { "type", "shape", "side", "service", "showInGame", "x", "y", "radius", "radius2", "angle", "points", "origin", "axis", "length" };

        public static string FilePath(string campaign)
        {
            return DcemLua.CampaignInitFile(campaign, "camp_zones.lua");
        }

        // Fichier absent = liste vide, pas d'erreur. Fichier illisible = exception : l'appelant bloque alors l'écriture,
        // pour ne jamais écraser un fichier fait à la main avec une liste vide.
        public static List<Map_Zone> Load(string file)
        {
            var list = new List<Map_Zone>();
            if (!File.Exists(file)) return list;
            return Parse(File.ReadAllText(file, Encoding.UTF8));
        }

        private static List<Map_Zone> Parse(string text)
        {
            var list = new List<Map_Zone>();
            using (Lua lua = DcemLua.NewState())
            {
                lua.DoString("os = nil\nio = nil\nfile = nil\ndebug = nil");
                lua.DoString(text);

                LuaTable root = lua["camp_zones"] as LuaTable;
                if (root == null) throw new Exception("the table camp_zones was not found");

                foreach (object key in root.Keys)
                {
                    string name = key as string;
                    LuaTable t = root[key] as LuaTable;
                    if (name == null || t == null)
                        throw new Exception("each zone must be written [\"name\"] = { ... }  (problem with: " + key + ")");
                    list.Add(ReadZone(name, t));
                }
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static Map_Zone ReadZone(string name, LuaTable t)
        {
            var z = new Map_Zone
            {
                Name = name,
                Type = Text(t, "type", "routePackage"),
                Side = Text(t, "side", "blue"),
                ShowInGame = t["showInGame"] is bool && (bool)t["showInGame"]
            };

            string shape = Text(t, "shape", "polygon");
            if (shape == "pattern")
            {
                if (t["x"] == null || t["y"] == null || Num(t, "length") <= 0) throw new Exception(name + ": a pattern needs x, y, axis and length");
                z.Pattern = true;
                z.Geo.Tool = "line";
                z.Geo.Points = PatternStations(Num(t, "x"), Num(t, "y"), Num(t, "axis"), Num(t, "length"));
                ReadOriginAndExtra(z, t);
                return z;
            }
            z.Geo.Tool = shape == "point" ? "marker" : shape;
            if (z.Geo.Tool != "marker" && z.Geo.Tool != "line" && z.Geo.Tool != "polygon" && z.Geo.Tool != "circle" && z.Geo.Tool != "oval")
                throw new Exception(name + ": unknown shape '" + shape + "' (point, line, polygon, circle, oval)");

            if (z.Geo.Tool == "line" || z.Geo.Tool == "polygon")
            {
                LuaTable pts = t["points"] as LuaTable;
                if (pts != null)
                    for (int i = 1; pts[i] is LuaTable; i++)
                    {
                        LuaTable p = (LuaTable)pts[i];
                        z.Geo.Points.Add(new[] { Num(p, "x"), Num(p, "y") });
                    }
                int need = z.Geo.Tool == "polygon" ? 3 : 2;
                if (z.Geo.Points.Count < need) throw new Exception(name + ": a " + shape + " needs at least " + need + " points");
            }
            else
            {
                if (t["x"] == null || t["y"] == null) throw new Exception(name + ": a " + shape + " needs x and y");
                z.Geo.Points.Add(new[] { Num(t, "x"), Num(t, "y") });
                z.Geo.Radius = Num(t, "radius");
                z.Radius2 = Num(t, "radius2");
                z.Angle = Num(t, "angle");
            }

            ReadOriginAndExtra(z, t);
            return z;
        }

        private static void ReadOriginAndExtra(Map_Zone z, LuaTable t)
        {
            LuaTable origin = t["origin"] as LuaTable;
            if (origin != null)
                for (int i = 1; origin[i] is LuaTable; i++)
                {
                    LuaTable p = (LuaTable)origin[i];
                    z.Origin.Add(new Map_ZoneOrigin { Name = Text(p, "name", ""), X = Num(p, "x"), Y = Num(p, "y") });
                }

            foreach (object k in t.Keys)
            {
                string key = k as string;
                if (key == null || Array.IndexOf(KnownKeys, key) >= 0) continue;
                z.Extra[key] = LuaValue(t[key], 2);
            }
        }

        // Écrit le fichier. Le nouveau texte est relu avant ; l'ancien fichier est gardé en camp_zones.lua.bak.
        public static void Save(string file, List<Map_Zone> zones)
        {
            string text = Build(zones);
            if (Parse(text).Count != zones.Count) throw new Exception("check failed, nothing was written");

            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(file)) File.Replace(tmp, file, file + ".bak");
            else File.Move(tmp, file);
        }

        private static string Build(List<Map_Zone> zones)
        {
            var sb = new StringBuilder();
            sb.Append("-- Campaign zones, written by DCE_Manager (MAP Campaign). x = north, y = east, metres (DCS).\n");
            sb.Append("camp_zones = {\n");
            foreach (Map_Zone z in zones.OrderBy(q => q.Name, StringComparer.OrdinalIgnoreCase))
            {
                double[] c = z.Center();
                sb.Append("    [").Append(Quote(z.Name)).Append("] = {\n");
                sb.Append("        type = ").Append(Quote(z.Type)).Append(",\n");
                sb.Append("        shape = ").Append(Quote(z.Shape)).Append(",\n");
                sb.Append("        side = ").Append(Quote(z.Side)).Append(",\n");
                if (z.ShowInGame) sb.Append("        showInGame = true,\n");
                sb.Append("        x = ").Append(N(c[0])).Append(",\n");
                sb.Append("        y = ").Append(N(c[1])).Append(",\n");
                if (z.Geo.Tool == "circle" || z.Geo.Tool == "oval") sb.Append("        radius = ").Append(N(z.Geo.Radius)).Append(",\n");
                if (z.Geo.Tool == "oval")
                {
                    sb.Append("        radius2 = ").Append(N(z.Radius2)).Append(",\n");
                    sb.Append("        angle = ").Append(N(z.Angle)).Append(",\n");
                }
                if (z.Pattern)
                {
                    // x, y = centre ; axis = relèvement du centre vers la Station 1 ; length = d'une station à l'autre (m)
                    sb.Append("        axis = ").Append(N(PatternAxis(z))).Append(",\n");
                    sb.Append("        length = ").Append(N(PatternLength(z))).Append(",\n");
                }
                else if (z.Geo.Tool == "line" || z.Geo.Tool == "polygon")
                {
                    sb.Append("        points = {\n");
                    for (int i = 0; i < z.Geo.Points.Count; i++)
                        sb.Append("            [").Append(i + 1).Append("] = { x = ").Append(N(z.Geo.Points[i][0]))
                          .Append(", y = ").Append(N(z.Geo.Points[i][1])).Append(" },\n");
                    sb.Append("        },\n");
                }
                if (z.Origin.Count > 0)
                {
                    sb.Append("        origin = {   -- trigger zones of base_mission this zone comes from\n");
                    for (int i = 0; i < z.Origin.Count; i++)
                        sb.Append("            [").Append(i + 1).Append("] = { name = ").Append(Quote(z.Origin[i].Name))
                          .Append(", x = ").Append(N(z.Origin[i].X)).Append(", y = ").Append(N(z.Origin[i].Y)).Append(" },\n");
                    sb.Append("        },\n");
                }
                foreach (KeyValuePair<string, string> e in z.Extra)
                    sb.Append("        [").Append(Quote(e.Key)).Append("] = ").Append(e.Value).Append(",\n");
                sb.Append("    },\n");
            }
            sb.Append("}\n");
            return sb.ToString();
        }

        // Armée de chaque zone : table RoutePackages de Init\various_table.lua, écrite par le campaignMaker. DCE_Manager la LIT seulement.
        public static Dictionary<string, string> LoadArmies(string campaign)
        {
            var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string file = DcemLua.CampaignInitFile(campaign, "various_table.lua");
                if (!File.Exists(file)) return res;
                using (Lua lua = DcemLua.NewState())
                {
                    lua.DoString("os = nil\nio = nil\nfile = nil\ndebug = nil");
                    lua.DoString(File.ReadAllText(file, Encoding.UTF8));
                    LuaTable t = lua["RoutePackages"] as LuaTable;
                    if (t != null)
                        foreach (object k in t.Keys)
                            if (k is string && t[k] is string) res[(string)k] = (string)t[k];
                }
            }
            catch (Exception ex) { FormUtils.LogRegister("Map_Zones | various_table : " + ex.Message); }
            return res;
        }

        public static Color ArmyColor(string army)
        {
            if (army == "navy") return Color.FromArgb(0, 200, 255);
            if (army == "airForce") return Color.FromArgb(255, 180, 40);
            return Color.FromArgb(210, 210, 210);
        }

        // Route package : couleur de son armée. Autres zones : couleur du camp ("common" : armée, sinon gris).
        public static Color ZoneColor(Map_Zone z)
        {
            if (z.InMission) return Color.FromArgb(175, 175, 175);
            if (z.Type != "routePackage" && z.Side == "blue") return Color.FromArgb(70, 140, 255);
            if (z.Type != "routePackage" && z.Side == "red") return Color.FromArgb(235, 70, 70);
            return ArmyColor(z.Army);
        }

        // Contour d'un ovale (angle en degrés, 0 = nord)
        public static List<double[]> OvalPoints(Map_Zone z)
        {
            var res = new List<double[]>();
            double a = z.Angle * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
            for (int i = 0; i < 48; i++)
            {
                double t = i * Math.PI / 24;
                double u = z.Geo.Radius * Math.Cos(t), v = z.Radius2 * Math.Sin(t);
                res.Add(new[] { z.Geo.Points[0][0] + u * c - v * s, z.Geo.Points[0][1] + u * s + v * c });
            }
            return res;
        }

        // ---- Pattern (hippodrome). x = nord, y = est : l'axe est un relèvement (0 = nord, 90 = est) ----

        public static List<double[]> PatternStations(double x, double y, double axis, double length)
        {
            double a = axis * Math.PI / 180, dx = Math.Cos(a) * length / 2, dy = Math.Sin(a) * length / 2;
            return new List<double[]> { new[] { x + dx, y + dy }, new[] { x - dx, y - dy } };
        }

        public static double PatternAxis(Map_Zone z)
        {
            double[] c = z.Center(), a = z.Geo.Points[0];
            return (Math.Atan2(a[1] - c[1], a[0] - c[0]) * 180 / Math.PI + 360) % 360;
        }

        public static double PatternLength(Map_Zone z)
        {
            double[] a = z.Geo.Points[0], b = z.Geo.Points[1];
            return Math.Sqrt((a[0] - b[0]) * (a[0] - b[0]) + (a[1] - b[1]) * (a[1] - b[1]));
        }

        // Demi-largeur DESSINÉE seulement : en jeu les virages sont gérés par DCS
        public static double PatternHalfWidth(Map_Zone z)
        {
            return Math.Max(1000, Math.Min(6000, PatternLength(z) * 0.15));
        }

        public static List<double[]> PatternOutline(Map_Zone z)
        {
            var res = new List<double[]>();
            double axis = PatternAxis(z) * Math.PI / 180, r = PatternHalfWidth(z);
            for (int end = 0; end < 2; end++)
            {
                double[] c = z.Geo.Points[end];
                double from = axis + end * Math.PI - Math.PI / 2;
                for (int i = 0; i <= 12; i++)
                {
                    double t = from + i * Math.PI / 12;
                    res.Add(new[] { c[0] + r * Math.Cos(t), c[1] + r * Math.Sin(t) });
                }
            }
            return res;
        }

        // ---- Petits outils Lua ----

        private static string Text(LuaTable t, string key, string def)
        {
            string s = t[key] as string;
            return string.IsNullOrEmpty(s) ? def : s;
        }

        private static double Num(LuaTable t, string key)
        {
            object v = t[key];
            return v == null ? 0 : Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }

        private static string N(double v)
        {
            return Math.Round(v, 2).ToString(CultureInfo.InvariantCulture);
        }

        private static string Quote(string s)
        {
            return "\"" + (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "\\r").Replace("\n", "\\n") + "\"";
        }

        // Une valeur quelconque (texte, nombre, vrai / faux, table) remise en texte Lua
        private static string LuaValue(object v, int depth)
        {
            if (v is string) return Quote((string)v);
            if (v is bool) return (bool)v ? "true" : "false";
            LuaTable t = v as LuaTable;
            if (t == null) return Convert.ToString(v, CultureInfo.InvariantCulture);
            if (depth > 8) throw new Exception("a table is nested too deep");

            string ind = new string(' ', depth * 4);
            var lines = new List<string>();
            foreach (object k in t.Keys)
            {
                string key = k is string ? Quote((string)k) : Convert.ToString(k, CultureInfo.InvariantCulture);
                lines.Add(ind + "    [" + key + "] = " + LuaValue(t[k], depth + 1) + ",\n");
            }
            lines.Sort(StringComparer.Ordinal);
            return "{\n" + string.Concat(lines) + ind + "}";
        }
    }

    // ------------------------------------------------------------------
    //  Copie des zones "Show to players" en dessins dans Init\base_mission.miz (noms DCEZ_...)
    // ------------------------------------------------------------------
    internal static partial class Map_Drawings
    {
        public const string DrawPrefixZone = "DCEZ_";

        private const double ZonePointRadius = 1000;      // m : une zone "point" est montrée par un petit cercle

        // Réécrit tous les dessins DCEZ_ d'après les zones (une zone décochée ou supprimée disparaît). Les autres dessins ne sont pas touchés.
        public static bool SaveZoneDrawings(string campaign, List<Map_Zone> zones, out string message)
        {
            message = "";
            try
            {
                string file = DcemLua.CampaignInitFile(campaign, "base_mission.miz");
                List<Map_Zone> shown = zones.Where(z => z.ShowInGame && z.Geo.Points.Count > 0).ToList();
                if (!File.Exists(file))
                {
                    if (shown.Count == 0) return true;
                    message = "Init\\base_mission.miz was not found.";
                    return false;
                }

                // Les dessins de l'éditeur sont repassés tels quels : SaveDrawItems ne les touche pas.
                // Pas de try ici : une lecture ratée doit arrêter l'écriture, sinon ces dessins seraient pris pour supprimés.
                var items = new List<Map_DrawItem>();
                bool hadZones = false;
                Dictionary<string, object> layers = Sub(Sub(ReadMissionRoot(file), "drawings"), "layers");
                if (layers != null)
                    foreach (KeyValuePair<string, object> lk in layers)
                    {
                        Dictionary<string, object> objects = Sub(lk.Value as Dictionary<string, object>, "objects");
                        if (objects == null) continue;
                        foreach (KeyValuePair<string, object> ok in objects)
                        {
                            var d = ok.Value as Dictionary<string, object>;
                            if (d == null) continue;
                            if (Str(d, "name").StartsWith(DrawPrefixZone, StringComparison.Ordinal)) { hadZones = true; continue; }
                            Map_DrawItem native = NativeItem(d, lk.Key, ok.Key);
                            if (native != null) items.Add(native);
                        }
                    }

                if (!hadZones && shown.Count == 0) return true;       // rien à changer : on ne réécrit pas la mission

                string busy;
                if (MissionFileBusy(file, out busy)) { message = busy; return false; }

                foreach (Map_Zone z in shown) items.AddRange(ZoneItems(z));
                return SaveDrawItems(file, new[] { DrawPrefixZone }, items, out message);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | zone drawings : " + ex);
                message = ex.Message;
                return false;
            }
        }

        // La forme de la zone + son nom en texte, visibles par le camp de la zone
        private static List<Map_DrawItem> ZoneItems(Map_Zone z)
        {
            Color col = Map_Zones.ZoneColor(z);
            var shape = new Map_DrawItem { Camp = z.Side, Col = col, Width = 3, Radius = z.Geo.Radius };
            if (z.Pattern) { shape.Tool = "polygon"; shape.Points = Map_Zones.PatternOutline(z); }
            else if (z.Geo.Tool == "oval") { shape.Tool = "polygon"; shape.Points = Map_Zones.OvalPoints(z); }
            else if (z.Geo.Tool == "marker")        // surtout pas "marker" : ce serait un marqueur F10 de DCE_InGame
            {
                shape.Tool = "circle";
                shape.Radius = ZonePointRadius;
                shape.Points.Add(new[] { z.Geo.Points[0][0], z.Geo.Points[0][1] });
            }
            else
            {
                shape.Tool = z.Geo.Tool;
                foreach (double[] p in z.Geo.Points) shape.Points.Add(new[] { p[0], p[1] });
            }

            var label = new Map_DrawItem { Tool = "text", Camp = z.Side, Col = col, Text = z.Name };
            label.Points.Add(z.Center());
            return new List<Map_DrawItem> { shape, label };
        }
    }

    // ------------------------------------------------------------------
    //  Import des trigger zones de Init\base_mission.miz (lecture seule : la mission n'est pas modifiée)
    // ------------------------------------------------------------------
    internal static partial class Map_Drawings
    {
        private const double ImportPointRadius = 100;     // m : un cercle plus petit est un simple point

        // Une zone proposée par élément. Type = "" : nom pas reconnu. "already" = éléments déjà importés (non proposés).
        // Les zones d'un même Action.ShipMission (camp_triggers_init.lua) donnent UNE zone navale ; sinon regroupement par le nom.
        public static List<Map_Zone> ReadImportZones(string miz, string triggersFile, List<Map_Zone> existing, out int already)
        {
            already = 0;
            List<Map_Zone> all = ReadMissionZones(miz);                      // une par trigger zone, dans l'ordre du fichier
            foreach (Map_Zone z in all) z.MizKey = "";                       // ici ce sont des candidates à copier dans camp_zones.lua

            var byName = new Dictionary<string, Map_Zone>(StringComparer.Ordinal);
            foreach (Map_Zone z in all) byName[z.Name] = z;

            var result = new List<Map_Zone>();
            var grouped = new HashSet<string>(StringComparer.Ordinal);

            // 1) les groupes des missions navales
            var done = new HashSet<string>();
            foreach (List<string> names in ShipGroups(File.Exists(triggersFile) ? File.ReadAllText(triggersFile, Encoding.UTF8) : ""))
            {
                List<Map_Zone> members = names.Distinct().Where(byName.ContainsKey).Select(n => byName[n]).ToList();
                if (members.Count == 0 || !done.Add(string.Join("|", members.Select(z => z.Name).OrderBy(n => n).ToArray()))) continue;
                result.Add(members.Count == 1 ? Naval(members[0]) : MergeZones(members));
                foreach (Map_Zone z in members) grouped.Add(z.Name);
            }

            // 2) le reste ; les points navals d'une même série ("Ships 1-1", "Ships 1-2"...) sont regroupés
            var series = all.Where(z => !grouped.Contains(z.Name) && z.Type == "navalPatrol" && z.Geo.Tool == "marker")
                            .GroupBy(z => Regex.Replace(z.Name, "[-_ ]*\\d+$", ""))
                            .Where(g => g.Key != "" && g.Count() > 1).ToList();
            foreach (var g in series)
            {
                result.Add(MergeZones(g.ToList()));
                foreach (Map_Zone z in g) grouped.Add(z.Name);
            }
            result.AddRange(all.Where(z => !grouped.Contains(z.Name)));

            // Déjà importé = tous ses noms d'origine sont déjà dans une zone (même renommée)
            var known = new HashSet<string>(existing.SelectMany(z => z.Origin).Select(o => o.Name), StringComparer.Ordinal);
            already = result.RemoveAll(z => z.Origin.All(o => known.Contains(o.Name)));

            var used = new HashSet<string>(existing.Select(z => z.Name), StringComparer.OrdinalIgnoreCase);
            foreach (Map_Zone z in result)
            {
                string name = z.Name;
                for (int i = 2; !used.Add(name); i++) name = z.Name + " (" + i + ")";
                z.Name = name;
            }
            return result;
        }

        private static string ReadMissionText(string miz)
        {
            using (ZipArchive zip = ZipFile.OpenRead(miz))
            {
                ZipArchiveEntry entry = zip.GetEntry("mission");
                if (entry == null) throw new Exception("no mission file inside " + Path.GetFileName(miz));
                using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                    return sr.ReadToEnd();
            }
        }

        // Toutes les trigger zones de la mission, avec leur clé dans la table (pour les modifier ensuite)
        public static List<Map_Zone> ReadMissionZones(string miz)
        {
            var all = new List<Map_Zone>();
            string text = ReadMissionText(miz);
            Match m = Regex.Match(text, "\\[\"triggers\"\\]\\s*=\\s*\\{");
            if (!m.Success) return all;
            Dictionary<string, object> zones = Sub(new LuaReader(text, m.Index + m.Length - 1).ReadValue() as Dictionary<string, object>, "zones");
            if (zones == null) return all;
            foreach (KeyValuePair<string, object> zo in zones)
            {
                var d = zo.Value as Dictionary<string, object>;
                if (d == null || Str(d, "name") == "") continue;
                Map_Zone z = ImportZone(d);
                z.MizKey = zo.Key;
                all.Add(z);
            }
            return all;
        }

        // Empreinte d'une zone de la mission : sert à savoir ce qui a changé
        public static string MissionSignature(Map_Zone z)
        {
            return z.Name + "|" + z.ZoneId + "|" + Math.Round(z.Geo.Radius, 2) + "|"
                + string.Join(";", z.Geo.Points.Select(q => Math.Round(q[0], 2) + "," + Math.Round(q[1], 2)).ToArray());
        }

        // Réécrit la table triggers.zones de base_mission : zones retirées ou déplacées. Les autres gardent leur texte d'origine.
        // original : clé -> empreinte à la lecture. Si le fichier a changé entre-temps, rien n'est écrit.
        public static bool SaveMissionZones(string miz, List<Map_Zone> zones, Dictionary<string, string> original, out string message)
        {
            message = "";
            try
            {
                string busy;
                if (MissionFileBusy(miz, out busy)) { message = busy; return false; }

                string text = ReadMissionText(miz);
                var spans = new Dictionary<object, Dictionary<string, int[]>>();
                Dictionary<string, object> root = ParseMissionText(text, spans);
                Dictionary<string, object> triggers = Sub(root, "triggers");
                Dictionary<string, object> table = Sub(triggers, "zones");
                if (table == null) { message = "The trigger zones were not found in the mission."; return false; }

                var current = zones.ToDictionary(z => z.MizKey);
                var keys = table.Keys.OrderBy(k => { int n; return int.TryParse(k, out n) ? n : int.MaxValue; }).ToList();
                int found = 0;
                foreach (string key in keys)
                {
                    var d = table[key] as Dictionary<string, object>;
                    string sig;
                    if (d == null || Str(d, "name") == "") continue;
                    if (!original.TryGetValue(key, out sig) || sig != MissionSignature(KeyedZone(d, key)))
                    {
                        message = "base_mission.miz was changed by another program. Click 'Undo changes' to read it again.";
                        return false;
                    }
                    found++;
                }
                if (found != original.Count) { message = "base_mission.miz was changed by another program. Click 'Undo changes' to read it again."; return false; }

                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                string unit = text.Contains("\n\t") ? "\t" : "    ";
                int[] tableSpan = spans[triggers]["zones"];
                string ind = LineIndent(text, tableSpan[0]);

                var sb = new StringBuilder("{");
                var names = new List<string>();
                int index = 0;
                foreach (string key in keys)
                {
                    var d = table[key] as Dictionary<string, object>;
                    int[] span = spans[table][key];
                    string entry = text.Substring(span[0], span[1] - span[0]);
                    if (d != null && Str(d, "name") != "")
                    {
                        Map_Zone z;
                        if (!current.TryGetValue(key, out z)) continue;          // supprimée
                        if (MissionSignature(z) != original[key]) entry = ChangedEntry(text, spans, d, z, span);
                    }
                    index++;
                    names.Add(Str(d, "name"));
                    sb.Append(nl).Append(ind).Append(unit).Append("[").Append(index).Append("] = ").Append(nl);
                    sb.Append(ind).Append(unit).Append(entry).Append(", -- end of [").Append(index).Append("]");
                }
                sb.Append(nl).Append(ind).Append("}");

                string newText = text.Substring(0, tableSpan[0]) + sb + text.Substring(tableSpan[1]);

                // Relecture avant d'écrire : mêmes noms, dans le même ordre, et toujours du Lua
                Dictionary<string, object> check = ParseMissionText(newText, null);
                Dictionary<string, object> after = Sub(Sub(check, "triggers"), "zones");
                string luaErr = "";
                if (check == null || Sub(check, "coalition") == null || after == null || after.Count != names.Count
                    || !after.Values.Select(v => Str(v as Dictionary<string, object>, "name")).SequenceEqual(names) || !LuaSyntaxOk(newText, out luaErr))
                {
                    FormUtils.LogRegister("Map_Drawings | save mission zones check failed " + luaErr);
                    message = "Check failed, nothing was written.";
                    return false;
                }

                File.Copy(miz, miz + ".bak", true);
                WriteMissionText(miz, newText, miz.EndsWith(".miz", StringComparison.OrdinalIgnoreCase));
                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | save mission zones : " + ex);
                message = ex.Message;
                return false;
            }
        }

        private static Map_Zone KeyedZone(Dictionary<string, object> d, string key)
        {
            Map_Zone z = ImportZone(d);
            z.MizKey = key;
            return z;
        }

        // Le texte d'une zone avec ses nouvelles valeurs x, y, radius et coins (le reste ne bouge pas)
        private static string ChangedEntry(string text, Dictionary<object, Dictionary<string, int[]>> spans, Dictionary<string, object> d, Map_Zone z, int[] span)
        {
            var changes = new List<KeyValuePair<int[], double>>();
            Action<Dictionary<string, object>, string, double> put = (table, key, value) =>
                changes.Add(new KeyValuePair<int[], double>(spans[table][key], value));

            Map_Zone old = ImportZone(d);
            double[] c = z.Center(), o = old.Center();
            put(d, "x", Num(d, "x") + c[0] - o[0]);        // pour une zone à 4 coins, x,y suit le déplacement moyen
            put(d, "y", Num(d, "y") + c[1] - o[1]);
            if (z.Geo.Tool == "circle" && Math.Abs(z.Geo.Radius - old.Geo.Radius) >= 0.5) put(d, "radius", z.Geo.Radius);
            if (z.Geo.Tool == "polygon")
            {
                Dictionary<string, object> vert = Sub(d, "verticies");
                for (int i = 0; i < z.Geo.Points.Count; i++)
                {
                    Dictionary<string, object> v = Sub(vert, (i + 1).ToString());
                    put(v, "x", z.Geo.Points[i][0]);
                    put(v, "y", z.Geo.Points[i][1]);
                }
            }

            var sb = new StringBuilder(text.Substring(span[0], span[1] - span[0]));
            foreach (KeyValuePair<int[], double> ch in changes.OrderByDescending(q => q.Key[0]))
            {
                sb.Remove(ch.Key[0] - span[0], ch.Key[1] - ch.Key[0]);
                sb.Insert(ch.Key[0] - span[0], ch.Value.ToString("R", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        // Qui se sert de ces trigger zones ? nom de zone -> liste des endroits (fichiers Lua de la campagne, triggers de la mission)
        public static Dictionary<string, List<string>> ZoneUsers(string campaignFolder, string miz, List<Map_Zone> zones)
        {
            var res = new Dictionary<string, List<string>>();
            var texts = new List<KeyValuePair<string, string>>();
            foreach (string sub in new[] { "Init", "Active", "Status" })
            {
                string dir = Path.Combine(campaignFolder, sub);
                if (!Directory.Exists(dir)) continue;
                foreach (string f in Directory.GetFiles(dir, "*.lua"))
                    if (!string.Equals(Path.GetFileName(f), "camp_zones.lua", StringComparison.OrdinalIgnoreCase))
                        texts.Add(new KeyValuePair<string, string>(sub + "\\" + Path.GetFileName(f), File.ReadAllText(f)));
            }

            string mission = ReadMissionText(miz);
            var spans = new Dictionary<object, Dictionary<string, int[]>>();
            Dictionary<string, object> root = ParseMissionText(mission, spans);
            var trig = new StringBuilder();
            foreach (string key in new[] { "trig", "trigrules" })
            {
                int[] sp;
                if (root != null && spans[root].TryGetValue(key, out sp)) trig.Append(mission, sp[0], sp[1] - sp[0]).Append('\n');
            }
            string triggers = trig.ToString();

            foreach (Map_Zone z in zones)
            {
                var users = new List<string>();
                string quoted = "[\"']" + Regex.Escape(z.Name) + "\\\\?[\"']";
                foreach (KeyValuePair<string, string> t in texts)
                    if (Regex.IsMatch(t.Value, quoted)) users.Add(t.Key);
                string id = "(?<![\\d.])" + z.ZoneId + "(?![\\d.])";
                if (z.ZoneId > 0 && Regex.IsMatch(triggers, "\\[\"zone\"\\]\\s*=\\s*" + id + "|c_\\w*zone\\w*\\([^)\\n]*" + id)
                    || Regex.IsMatch(triggers, quoted))
                    users.Add("triggers of the mission");
                if (z.Name.StartsWith("AAA_ZONE_", StringComparison.Ordinal)) users.Add("in-game AAA script (by its name)");
                if (users.Count > 0) res[z.Name] = users;
            }
            return res;
        }

        private static Map_Zone ImportZone(Dictionary<string, object> d)
        {
            var z = new Map_Zone { Name = Str(d, "name"), ZoneId = (int)Num(d, "zoneId") };
            double x = Num(d, "x"), y = Num(d, "y"), r = Num(d, "radius");

            Dictionary<string, object> vert = Sub(d, "verticies");          // zone à 4 coins (type 2) : orthographe DCS
            if (Num(d, "type") == 2 && vert != null && vert.Count >= 3)
            {
                z.Geo.Tool = "polygon";
                for (int i = 1; Sub(vert, i.ToString()) != null; i++)
                {
                    Dictionary<string, object> v = Sub(vert, i.ToString());
                    z.Geo.Points.Add(new[] { Num(v, "x"), Num(v, "y") });
                    z.Origin.Add(new Map_ZoneOrigin { Name = z.Name, X = Num(v, "x"), Y = Num(v, "y") });
                }
            }
            else
            {
                z.Geo.Tool = r < ImportPointRadius ? "marker" : "circle";
                z.Geo.Points.Add(new[] { x, y });
                if (z.Geo.Tool == "circle") z.Geo.Radius = Math.Round(r);
                z.Origin.Add(new Map_ZoneOrigin { Name = z.Name, X = x, Y = y });
            }

            z.Type = ImportType(z.Name, z.Geo.Tool == "marker");
            z.Side = ImportSide(z.Name, z.Type, Sub(d, "color"));
            return z;
        }

        // Catégorie d'après le nom ("" = pas reconnu)
        private static string ImportType(string name, bool point)
        {
            Func<string, bool> has = p => Regex.IsMatch(name, p, RegexOptions.IgnoreCase);
            if (has("(?<![a-z])AFAC(?![a-z])")) return "afac";
            if (has("^AAA")) return "aaa";
            if (has("avoid|exclusion|nfz|no[ _-]?fly")) return "exclusion";
            if (has("^CAP(?![a-z])")) return "cap";
            if (has("tanker") && !has("convoy")) return "tanker";
            if (has("awacs")) return "awacs";
            if (has("recon")) return "recon";
            if (has("ship|convoy|fleet|(?<![a-z])TF(?![a-z])")) return "navalPatrol";
            if (has("^RP[ _-]?\\d")) return "routePackage";
            if (point && has(" \\d+-\\d+$")) return "navalPatrol";      // série "Indy 1-1"
            return "";
        }

        // Camp : d'abord le nom ("Blue" / "Red"), sinon la couleur, sinon common.
        // AAA : même règle que les hachures et AAA_Barrage (tout ce qui n'est pas AAA_ZONE_BLUE_ est rouge).
        private static string ImportSide(string name, string type, Dictionary<string, object> color)
        {
            if (type == "aaa" && name.StartsWith("AAA_ZONE_", StringComparison.Ordinal))
                return name.StartsWith("AAA_ZONE_BLUE_", StringComparison.Ordinal) ? "blue" : "red";
            Match m = Regex.Match(name, "(?<![a-z])(blue|red)(?![a-z])", RegexOptions.IgnoreCase);
            if (m.Success) return m.Value.ToLowerInvariant();
            double r = Num(color, "1"), g = Num(color, "2"), b = Num(color, "3");
            if (r > 0.4 && g < 0.2 && b < 0.2) return "red";
            if (b > 0.4 && r < 0.2) return "blue";
            return "common";
        }

        private static Map_Zone Naval(Map_Zone z)
        {
            z.Type = "navalPatrol";
            return z;
        }

        // Plusieurs points -> une zone navale. 3 points et plus : polygone rangé en tournant autour du centre (contour non croisé).
        private static Map_Zone MergeZones(List<Map_Zone> members)
        {
            string prefix = members[0].Name;
            foreach (Map_Zone z in members)
                while (!z.Name.StartsWith(prefix, StringComparison.Ordinal)) prefix = prefix.Substring(0, prefix.Length - 1);
            prefix = prefix.TrimEnd(' ', '-', '_');

            var res = new Map_Zone { Name = prefix.Length > 1 ? prefix : members[0].Name, Type = "navalPatrol" };
            res.Side = members.Select(z => z.Side).FirstOrDefault(s => s != "common") ?? "common";

            var pts = new List<double[]>();
            foreach (Map_Zone z in members)
            {
                double[] c = z.Center();
                pts.Add(c);
                res.Origin.Add(new Map_ZoneOrigin { Name = z.Name, X = c[0], Y = c[1] });
            }
            double cx = pts.Average(p => p[0]), cy = pts.Average(p => p[1]);
            res.Geo.Tool = pts.Count > 2 ? "polygon" : "line";
            res.Geo.Points = pts.Count > 2 ? pts.OrderBy(p => Math.Atan2(p[1] - cy, p[0] - cx)).ToList() : pts;
            return res;
        }

        // Les listes de zones des Action.ShipMission / Return.ShipGroupInPoly : {"a","b"} ou {{"a","b"},{"c","d"}}
        private static List<List<string>> ShipGroups(string lua)
        {
            var res = new List<List<string>>();
            lua = Regex.Replace(lua, "(?m)^\\s*--.*$", "");
            foreach (Match m in Regex.Matches(lua, "(?:ShipMission|ShipGroupInPoly)\\s*\\(\\s*\\\\?[\"'][^\"'\\n]*[\"']\\s*,\\s*\\{"))
            {
                var flat = new List<string>();
                List<string> sub = null;
                int depth = 1;
                for (int i = m.Index + m.Length; i < lua.Length && depth > 0; i++)
                {
                    char c = lua[i];
                    if (c == '{') { depth++; if (depth == 2) sub = new List<string>(); }
                    else if (c == '}') { depth--; if (depth == 1 && sub != null) { res.Add(sub); sub = null; } }
                    else if (c == '"' || c == '\'')
                    {
                        int end = lua.IndexOf(c, i + 1);
                        if (end < 0) break;
                        (sub ?? flat).Add(lua.Substring(i + 1, end - i - 1).TrimEnd('\\'));
                        i = end;
                    }
                }
                if (flat.Any(n => n != "")) res.Add(flat);
            }
            return res;
        }
    }
}
