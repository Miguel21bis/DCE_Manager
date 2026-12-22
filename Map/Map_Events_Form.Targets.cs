using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Carte des événements du debrief : cibles des packages : ATO du briefing, Active\targetlist.lua et .miz joué
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Cibles des packages : tous les éléments des cibles visées, intacts au début de la mission.
        //    - la cible de chaque package : colonne Mission de l'Air Tasking Order du briefing (= titleName de la cible),
        //      sinon (nom introuvable) la cible la plus proche du waypoint cible des vols du package (3 km au plus)
        //    - ses éléments : Active\targetlist.lua (bâtiments de la carte avec x / y), et le .miz joué (statiques, véhicules, navires)
        //    - ["blue"] de la targetlist = cibles que BLUE frappe : leurs éléments sont donc rouges (et inversement)
        //  Chaque élément détruit dans la mission bascule en "détruit" à l'heure de son kill (MarkDestroyedTargetObjects).
        // ------------------------------------------------------------------

        private class TlTarget
        {
            public string Title = "", Name = "", Class = "", Task = "", AttackSide = "";
            public double X, Y;
            public List<string[]> Elems = new List<string[]>();     // { nom, classe }
            public List<double[]> ElemPos = new List<double[]>();   // { x, y }, null si la targetlist n'en donne pas
            public List<string> Groups = new List<string>();        // groupes du .miz : name + additionalGroupName
        }

        private class MizUnit
        {
            public string Name = "", Type = "", Cat = "";
            public double X, Y;
            public bool Dead;
        }

        private static readonly Regex RxAtoLine = new Regex(@"^\s*(\d+)\s+(\d+)\s+(\S+)\s+(.+?)\s+(\d{1,2}h\d{2})\s*$", RegexOptions.CultureInvariant);
        private static readonly Regex RxPackFlight = new Regex(@"^\s*Pack\s+(\d+)\s+-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private void LoadPackageTargets()
        {
            _pkgInfo = "";
            Cursor = Cursors.WaitCursor;
            TLog("");
            TLog("=== Package targets");
            try
            {
                if (!_briefLoaded) LoadBriefing();          // le même .miz que l'encart Briefing : celui rangé avec ce debriefing
                string miz = FindPlayedMiz();
                TLog("Played mission file: " + (miz ?? "NOT FOUND (looked for *_first__NN.miz / *_ongoing__NN.miz in " + (string.IsNullOrEmpty(_file) ? "?" : Path.GetDirectoryName(_file)) + ", NN = " + DebriefNumber() + ")"));
                TLog("Briefing read: " + (_briefData != null ? "yes" : "NO - " + _briefError));
                if (_briefData == null || miz == null) { _pkgInfo = "Package targets: no mission file saved with this debriefing."; return; }
                TLog("  blue briefing " + (_briefData.BriefingBlue ?? "").Length + " chars, red briefing " + (_briefData.BriefingRed ?? "").Length + " chars, description " + (_briefData.BriefingGeneral ?? "").Length + " chars, flights " + _briefData.Flights.Count);

                List<string> airTitles;
                List<TlTarget> targets = LoadTargetList(out airTitles);
                TLog("Ground targets: " + targets.Count + " (blue strikes " + targets.Count(t => t.AttackSide == "blue") + ", red strikes " + targets.Count(t => t.AttackSide == "red") + "), air tasks: " + airTitles.Count);
                if (targets.Count == 0) { _pkgInfo = "Package targets: target list not found."; return; }

                var byUnit = new Dictionary<string, MizUnit>(StringComparer.Ordinal);
                var byGroup = new Dictionary<string, List<MizUnit>>(StringComparer.Ordinal);
                LoadMizUnits(miz, byUnit, byGroup);
                TLog("Mission units: " + byUnit.Count + " units, " + byGroup.Count + " groups (vehicles, ships, statics)");

                // Vols de chaque package, par camp : "blue|22" -> ses vols
                var packFlights = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                var flightNames = new HashSet<string>(_flightSide.Keys, StringComparer.OrdinalIgnoreCase);
                foreach (Map_Flight f in _briefData.Flights)
                    if (!string.IsNullOrEmpty(f.Name)) flightNames.Add(f.Name);
                foreach (string fn in flightNames)
                {
                    Match m = RxPackFlight.Match(fn);
                    if (!m.Success) continue;
                    string key = SideOfFlight(fn) + "|" + m.Groups[1].Value;
                    List<string> l;
                    if (!packFlights.TryGetValue(key, out l)) { l = new List<string>(); packFlights[key] = l; }
                    l.Add(fn);
                }
                TLog("Flights: " + flightNames.Count + ", packages found in the flight names: " + string.Join(" ", packFlights.Keys.OrderBy(k => NatKey(k), StringComparer.Ordinal).Select(k => k + "(" + packFlights[k].Count + ")")));

                var made = new Dictionary<string, Map_Event>(StringComparer.Ordinal);       // un élément visé par 2 packages = une seule icône
                var targetsUsed = new HashSet<TlTarget>();
                int notPlaced = 0, notFound = 0;
                var notFoundNames = new List<string>();

                foreach (string side in new[] { "blue", "red" })
                {
                    Dictionary<int, string> ato = ParseAto(side == "red" ? _briefData.BriefingRed : _briefData.BriefingBlue);
                    string from = side + " briefing";
                    // La description ne sert que si AUCUN camp n'a d'ATO dans son briefing (sinon elle contient l'ATO de l'autre camp)
                    if (ato.Count == 0 && ParseAto(_briefData.BriefingBlue).Count == 0 && ParseAto(_briefData.BriefingRed).Count == 0)
                    {
                        ato = ParseAto(_briefData.BriefingGeneral);
                        from = "description";
                    }
                    TLog("");
                    TLog("--- ATO " + side + ": " + ato.Count + " lines (read in the " + from + ")");
                    List<TlTarget> sideTargets = targets.Where(t => t.AttackSide == side).ToList();

                    foreach (KeyValuePair<int, string> kv in ato)
                    {
                        string head = "Pack " + kv.Key + " \"" + kv.Value + "\"";
                        List<string> flights;
                        if (!packFlights.TryGetValue(side + "|" + kv.Key, out flights) || flights.Count == 0) { TLog(head + " -> skipped: no " + side + " flight named \"Pack " + kv.Key + " - ...\""); continue; }

                        string how = "by name";
                        TlTarget tg = FindTargetByName(sideTargets, kv.Value);
                        if (tg == null)
                        {
                            if (airTitles.Any(a => string.Equals(a, kv.Value, StringComparison.OrdinalIgnoreCase))) { TLog(head + " -> skipped: air task (no class in the target list)"); continue; }
                            tg = FindTargetByWaypoint(sideTargets, flights, byGroup);
                            how = "by the target waypoint";
                        }
                        if (tg == null) { notFound++; notFoundNames.Add("Pack " + kv.Key + " (" + kv.Value + ")"); TLog(head + " -> NO TARGET FOUND (" + flights.Count + " flights: " + string.Join(", ", flights) + ")"); continue; }
                        if (tg.Task.IndexOf("Recon", StringComparison.OrdinalIgnoreCase) >= 0) { TLog(head + " -> skipped: reconnaissance target \"" + tg.Title + "\""); continue; }
                        targetsUsed.Add(tg);
                        TLog(head + " -> target \"" + tg.Title + "\" found " + how + ": class " + tg.Class + ", task " + tg.Task + ", " + tg.Elems.Count + " elements (" + tg.ElemPos.Count(p => p != null) + " with x / y), groups: " + (tg.Groups.Count == 0 ? "-" : string.Join(", ", tg.Groups.Select(g => g + (byGroup.ContainsKey(g) ? "(" + byGroup[g].Count + " units)" : "(not in the .miz)")))) + "   flights: " + string.Join(", ", flights));

                        string pkgText = "Pack " + kv.Key + " (" + kv.Value + ")";
                        string owner = side == "blue" ? "red" : "blue";

                        // éléments de la targetlist (position dans la targetlist, sinon dans le .miz)
                        for (int i = 0; i < tg.Elems.Count; i++)
                        {
                            string en = tg.Elems[i][0];
                            double[] pos = tg.ElemPos[i];
                            string src = pos != null ? "target list" : "";
                            MizUnit mu;
                            if (!byUnit.TryGetValue(en, out mu))
                            {
                                List<MizUnit> gl;
                                if (byGroup.TryGetValue(en, out gl)) mu = gl[0];
                            }
                            if (pos == null && mu != null) { pos = new[] { mu.X, mu.Y }; src = ".miz (" + mu.Cat + ")"; }
                            if (pos == null) { notPlaced++; TLog("    element \"" + en + "\" (" + tg.Elems[i][1] + "): NO POSITION (not in the target list, not in the .miz)"); continue; }
                            TLog("    element \"" + en + "\" (" + tg.Elems[i][1] + ") x " + pos[0].ToString("0", CultureInfo.InvariantCulture) + " y " + pos[1].ToString("0", CultureInfo.InvariantCulture) + " from " + src + (mu != null && mu.Dead ? " - DEAD in the .miz" : ""));
                            AddTargetElement(made, en, mu != null ? mu.Cat : (tg.Elems[i][1] != "" ? tg.Elems[i][1] : tg.Class), mu, pos, tg, owner, pkgText, flights);
                        }

                        // groupes du .miz (cibles véhicules ou navires, groupes ajoutés par additionalGroupName)
                        foreach (string gn in tg.Groups)
                        {
                            List<MizUnit> gl;
                            if (!byGroup.TryGetValue(gn, out gl)) continue;
                            foreach (MizUnit u in gl)
                            {
                                TLog("    unit \"" + u.Name + "\" (" + u.Cat + " " + u.Type + ") of group \"" + gn + "\" x " + u.X.ToString("0", CultureInfo.InvariantCulture) + " y " + u.Y.ToString("0", CultureInfo.InvariantCulture) + (u.Dead ? " - DEAD in the .miz" : ""));
                                AddTargetElement(made, u.Name, u.Cat, u, new[] { u.X, u.Y }, tg, owner, pkgText, flights);
                            }
                        }
                    }
                }

                // Les bâtiments "près des bombes" déjà lus dans le fichier debrief et aussi éléments d'une cible de package : la version package gagne
                foreach (Map_Event old in _targetObjs.Where(t => t.PkgFlights == null && made.ContainsKey(t.Name)).ToList())
                {
                    if (made[old.Name].Info == "") made[old.Name].Info = old.Info;
                    _targetObjs.Remove(old);
                }
                _targetObjs.RemoveAll(t => t.PkgFlights != null);       // relecture : on repart de zéro

                // Cibles des packages trouvées : elles remplacent l'ancien affichage "bâtiments intacts près des bombes" (gardé seulement pour les anciens fichiers)
                int removed = 0;
                if (made.Count > 0) removed = _targetObjs.RemoveAll(t => t.PkgFlights == null);

                _targetObjs.AddRange(made.Values);
                TLog("");
                TLog("Elements made: " + made.Count + " (" + notPlaced + " with no position), old 'near bombs' objects removed: " + removed + ", target objects now: " + _targetObjs.Count);
                MarkDestroyedTargetObjects(true);

                _pkgInfo = "Package targets: " + made.Count + " elements of " + targetsUsed.Count + " targets"
                    + (notPlaced > 0 ? " (" + notPlaced + " with no position)" : "")
                    + (notFound > 0 ? ", no target found for " + string.Join(", ", notFoundNames.Take(3)) + (notFound > 3 ? "..." : "") : "");
            }
            catch (Exception ex)
            {
                _pkgInfo = "Package targets not available: " + ex.Message;
                TLog("ERROR: " + ex);
                FormUtils.LogRegister("Map_Events_Form | cibles des packages : " + ex);
            }
            finally
            {
                Cursor = Cursors.Default;
                _chkTObj.Enabled = _targetObjs.Count > 0;
                TLog("Result: " + _pkgInfo);
                TLog("Button 'Target objects': " + (_chkTObj.Enabled ? "enabled" : "DISABLED") + ", " + (_chkTObj.Checked ? "ticked" : "NOT ticked") + "   Time: " + (TimeOn() ? "on" : "off"));
                TLogSave();
                if (_tlogFile != "") _pkgInfo += "   (log: Debug\\debrief_map_targets_log.txt)";
                UpdateStatus();
                _view.Invalidate();
            }
        }

        private void AddTargetElement(Dictionary<string, Map_Event> made, string name, string cls, MizUnit mu, double[] pos, TlTarget tg, string owner, string pkgText, List<string> flights)
        {
            if (string.IsNullOrEmpty(name)) return;
            Map_Event e;
            if (made.TryGetValue(name, out e))
            {
                // déjà visé par un autre package : on ajoute ce package et ses vols
                if (e.Pkg.IndexOf(pkgText, StringComparison.Ordinal) < 0) e.Pkg += ", " + pkgText;
                foreach (string f in flights) if (!e.PkgFlights.Contains(f)) e.PkgFlights.Add(f);
                return;
            }
            made[name] = new Map_Event
            {
                Id = --_pkgId, Kind = "target_obj", Group = "tobj", Name = name, Target = tg.Title, Side = owner,
                Category = cls ?? "", Type = mu != null ? mu.Type : "", Status = mu != null && mu.Dead ? "dead" : "",
                HasPos = true, X = pos[0], Y = pos[1], PosSrc = "scen", T = 0, Pkg = pkgText, PkgFlights = new List<string>(flights)
            };
        }

        private string SideOfFlight(string flight)
        {
            string s;
            if (_flightSide.TryGetValue(flight, out s) && s != "") return s;
            Map_Flight f = _briefData == null ? null : _briefData.Flights.FirstOrDefault(x => string.Equals(x.Name, flight, StringComparison.OrdinalIgnoreCase));
            return f != null ? (f.Side ?? "") : "";
        }

        // Air Tasking Order du briefing : n° de package -> colonne Mission (pour une frappe, c'est le titleName de la cible)
        //   Pack Sorties Type(main) Mission                       TOT
        //   22   3       F-105D     Road Bridge Vihn-5            09h10
        private static Dictionary<int, string> ParseAto(string text)
        {
            var res = new Dictionary<int, string>();
            if (string.IsNullOrEmpty(text)) return res;
            bool inTable = false;
            foreach (string raw in text.Split('\n'))
            {
                string l = raw.TrimEnd('\r');
                if (l.TrimStart().StartsWith("Pack", StringComparison.OrdinalIgnoreCase) && l.IndexOf("Sorties", StringComparison.OrdinalIgnoreCase) >= 0) { inTable = true; continue; }
                if (!inTable) continue;
                if (l.Trim() == "") { inTable = false; continue; }
                Match m = RxAtoLine.Match(l);
                int pack;
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pack) && !res.ContainsKey(pack))
                    res[pack] = m.Groups[4].Value.Trim();
            }
            return res;
        }

        // Le nom de l'ATO : titleName exact, sinon name, sinon début commun (la colonne Mission peut être coupée)
        private static TlTarget FindTargetByName(List<TlTarget> list, string mission)
        {
            if (string.IsNullOrWhiteSpace(mission)) return null;
            TlTarget t = list.FirstOrDefault(x => string.Equals(x.Title, mission, StringComparison.OrdinalIgnoreCase))
                      ?? list.FirstOrDefault(x => string.Equals(x.Name, mission, StringComparison.OrdinalIgnoreCase));
            if (t != null || mission.Length < 8) return t;
            return list.FirstOrDefault(x => x.Title.StartsWith(mission, StringComparison.OrdinalIgnoreCase));
        }

        // Secours : la cible la plus proche du waypoint cible (étoile) d'un vol du package, à 3 km au plus
        private TlTarget FindTargetByWaypoint(List<TlTarget> list, List<string> flights, Dictionary<string, List<MizUnit>> byGroup)
        {
            var points = new List<double[]>();
            foreach (Map_Flight f in _briefData.Flights)
            {
                if (!flights.Contains(f.Name)) continue;
                foreach (Map_Waypoint w in f.Waypoints)
                    if (w.Role == "target") points.Add(new[] { w.X, w.Y });
            }
            if (points.Count == 0) return null;

            TlTarget best = null;
            double bestD = 3000.0 * 3000.0;
            foreach (TlTarget t in list)
            {
                if (t.Task.IndexOf("Recon", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                double[] a = TargetAnchor(t, byGroup);
                if (a == null) continue;
                foreach (double[] p in points)
                {
                    double dx = p[0] - a[0], dy = p[1] - a[1], d = dx * dx + dy * dy;
                    if (d < bestD) { bestD = d; best = t; }
                }
            }
            return best;
        }

        // Une position pour la cible : la sienne, sinon celle de son premier élément, sinon celle de son premier groupe dans le .miz
        private static double[] TargetAnchor(TlTarget t, Dictionary<string, List<MizUnit>> byGroup)
        {
            if (!(t.X == 0 && t.Y == 0)) return new[] { t.X, t.Y };
            foreach (double[] p in t.ElemPos) if (p != null) return p;
            foreach (string gn in t.Groups)
            {
                List<MizUnit> gl;
                if (byGroup.TryGetValue(gn, out gl) && gl.Count > 0) return new[] { gl[0].X, gl[0].Y };
            }
            return null;
        }

        // Active\targetlist.lua (sinon Init\targetlist_init.lua) : les cibles au sol, et à part les noms des tâches aériennes (SAR, tanker, CAP...)
        private List<TlTarget> LoadTargetList(out List<string> airTitles)
        {
            var res = new List<TlTarget>();
            airTitles = new List<string>();
            string camp = Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns", _campaign);
            string file = Path.Combine(camp, "Active", "targetlist.lua");
            bool active = File.Exists(file);
            if (!active) file = Path.Combine(camp, "Init", "targetlist_init.lua");
            TLog("Target list: " + file + (File.Exists(file) ? "" : "   NOT FOUND"));
            if (!File.Exists(file)) return res;

            using (Lua lua = new Lua())
            {
                lua.DoFile(file);
                LuaTable root = lua["targetlist"] as LuaTable;
                if (root == null) return res;

                foreach (string side in new[] { "blue", "red" })
                {
                    LuaTable st = root[side] as LuaTable;
                    if (st == null) continue;
                    foreach (object key in st.Keys)
                    {
                        LuaTable t = st[key] as LuaTable;
                        if (t == null) continue;
                        string title = active ? Str(t, "titleName") : Convert.ToString(key, CultureInfo.InvariantCulture);
                        if (title == "") title = Str(t, "name");

                        if (t["class"] == null) { if (title != "") airTitles.Add(title); continue; }     // pas de "class" = tâche aérienne, pas une cible au sol

                        var tg = new TlTarget { AttackSide = side, Title = title, Name = Str(t, "name"), Class = Str(t, "class"), Task = Str(t, "task") };
                        double x, y;
                        if (Num(t, "x", out x) && Num(t, "y", out y)) { tg.X = x; tg.Y = y; }

                        LuaTable els = t["elements"] as LuaTable;
                        if (els != null)
                            foreach (object ek in els.Keys)
                            {
                                LuaTable el = els[ek] as LuaTable;
                                if (el == null || Str(el, "name") == "") continue;
                                double ex, ey;
                                tg.Elems.Add(new[] { Str(el, "name"), Str(el, "class") });
                                tg.ElemPos.Add(Num(el, "x", out ex) && Num(el, "y", out ey) && !(ex == 0 && ey == 0) ? new[] { ex, ey } : null);
                            }

                        if (tg.Name != "") tg.Groups.Add(tg.Name);
                        LuaTable add = t["additionalGroupName"] as LuaTable;
                        if (add != null)
                            foreach (object ak in add.Keys)
                            {
                                string gn = Convert.ToString(add[ak], CultureInfo.InvariantCulture);
                                if (!string.IsNullOrEmpty(gn) && !tg.Groups.Contains(gn)) tg.Groups.Add(gn);
                            }
                        res.Add(tg);
                    }
                }
            }
            return res;
        }

        // Unités du .miz joué (véhicules, navires, statiques), par nom d'unité et par nom de groupe. Statique "dead" = détruit avant cette mission.
        private static void LoadMizUnits(string miz, Dictionary<string, MizUnit> byUnit, Dictionary<string, List<MizUnit>> byGroup)
        {
            string text = null;
            using (var fs = new FileStream(miz, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry entry = zip.Entries.FirstOrDefault(en => en.FullName == "mission");
                if (entry == null) return;
                using (var sr = new StreamReader(entry.Open(), Encoding.UTF8)) text = sr.ReadToEnd();
            }

            using (Lua lua = new Lua())
            {
                lua.DoString("os = nil\nio = nil\nfile = nil\ndebug = nil");
                lua.DoString(text);
                LuaTable mission = lua["mission"] as LuaTable;
                LuaTable coal = mission == null ? null : mission["coalition"] as LuaTable;
                if (coal == null) return;

                foreach (object ck in coal.Keys)
                {
                    LuaTable side = coal[ck] as LuaTable;
                    LuaTable countries = side == null ? null : side["country"] as LuaTable;
                    if (countries == null) continue;
                    foreach (object nk in countries.Keys)
                    {
                        LuaTable country = countries[nk] as LuaTable;
                        if (country == null) continue;
                        foreach (string cat in new[] { "vehicle", "ship", "static" })
                        {
                            LuaTable catTable = country[cat] as LuaTable;
                            LuaTable groups = catTable == null ? null : catTable["group"] as LuaTable;
                            if (groups == null) continue;
                            foreach (object gk in groups.Keys)
                            {
                                LuaTable g = groups[gk] as LuaTable;
                                LuaTable units = g == null ? null : g["units"] as LuaTable;
                                if (units == null) continue;
                                bool groupDead = g["dead"] is bool && (bool)g["dead"];
                                var list = new List<MizUnit>();
                                foreach (object uk in units.Keys)
                                {
                                    LuaTable u = units[uk] as LuaTable;
                                    double ux, uy;
                                    if (u == null || !Num(u, "x", out ux) || !Num(u, "y", out uy)) continue;
                                    var mu = new MizUnit { Name = Str(u, "name"), Type = Str(u, "type"), Cat = cat, X = ux, Y = uy, Dead = groupDead || (u["dead"] is bool && (bool)u["dead"]) };
                                    list.Add(mu);
                                    if (mu.Name != "" && !byUnit.ContainsKey(mu.Name)) byUnit[mu.Name] = mu;
                                }
                                string gname = Str(g, "name");
                                if (gname != "" && list.Count > 0 && !byGroup.ContainsKey(gname)) byGroup[gname] = list;
                            }
                        }
                    }
                }
            }
        }
    }
}
