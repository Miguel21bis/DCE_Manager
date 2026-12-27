using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Une zone de la campagne (Init\camp_zones.lua). "Type" = à quoi elle sert, "Geo.Tool" = sa forme : tout type accepte toute forme.
    // La géométrie est un Map_DrawItem : on réutilise son dessin, ses poignées, son déplacement.
    internal class Map_Zone
    {
        public string Name = "";
        public string Type = "routePackage";
        public string Side = "blue";                    // blue / red / common
        public bool ShowInGame;                         // dessinée aussi dans base_mission.miz (visible des joueurs sur la carte F10)
        public string Army = "";                        // lue dans various_table.lua (RoutePackages) ; jamais écrite ici
        public Map_DrawItem Geo = new Map_DrawItem();   // Tool : polygon / line / circle / marker (= point) / oval
        public double Radius2, Angle;                   // ovale seulement : 2e rayon (m) et angle (degrés)

        // Champs que DCE_Manager ne connaît pas (ajoutés à la main par un campaignMaker) : clé -> texte Lua, réécrits tels quels
        public SortedDictionary<string, string> Extra = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public string Shape
        {
            get { return Geo.Tool == "marker" ? "point" : Geo.Tool; }
        }

        // Centre de la zone : toujours écrit dans le fichier (x, y), pour qu'un script qui ignore la forme ait un point
        public double[] Center()
        {
            if (Geo.Points.Count == 0) return new[] { 0.0, 0.0 };
            return new[] { Geo.Points.Average(p => p[0]), Geo.Points.Average(p => p[1]) };
        }

        public override string ToString()       // ligne de la liste du panneau
        {
            return Name + "   -   " + (Army == "" ? "no army" : Army) + "   (" + Shape + ")" + (ShowInGame ? "   [F10]" : "");
        }
    }

    // Lecture / écriture de Init\camp_zones.lua :  camp_zones = { ["nom"] = { type, shape, side, showInGame, x, y, radius, points }, }
    internal static class Map_Zones
    {
        private static readonly string[] KnownKeys = { "type", "shape", "side", "service", "showInGame", "x", "y", "radius", "radius2", "angle", "points" };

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

            foreach (object k in t.Keys)
            {
                string key = k as string;
                if (key == null || Array.IndexOf(KnownKeys, key) >= 0) continue;
                z.Extra[key] = LuaValue(t[key], 2);
            }
            return z;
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
                if (z.Geo.Tool == "line" || z.Geo.Tool == "polygon")
                {
                    sb.Append("        points = {\n");
                    for (int i = 0; i < z.Geo.Points.Count; i++)
                        sb.Append("            [").Append(i + 1).Append("] = { x = ").Append(N(z.Geo.Points[i][0]))
                          .Append(", y = ").Append(N(z.Geo.Points[i][1])).Append(" },\n");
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
            Color col = Map_Zones.ArmyColor(z.Army);
            var shape = new Map_DrawItem { Camp = z.Side, Col = col, Width = 3, Radius = z.Geo.Radius };
            if (z.Geo.Tool == "oval") { shape.Tool = "polygon"; shape.Points = Map_Zones.OvalPoints(z); }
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
}
