using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_Drawings (voir Map_Drawings.cs) : briefing des vols joueurs refait après un déplacement / ajout / suppression de waypoints.
    // Appelé juste APRÈS SaveWaypoints (le .miz contient déjà les nouvelles positions, heures, vitesses).
    // Pour chaque vol joueur / client modifié, comme le fait DCE (ATO_FP_60_Loop.lua : WpHumanBriefing, DC_Briefing.lua : Flightplan) :
    //  1) les noms des waypoints du .miz : "Nom    cap / distance / durée" (et le TOTAL sur Land)
    //  2) le tableau "Flightplan:" de sa partie du briefing, et la ligne TOTAL
    //  3) l'heure de la phrase "Time On Target" et la ligne du vol dans "Takeoff time on the platform at ..."
    // Le reste du texte n'est pas touché.
    // SÉCURITÉ : avant d'écrire, on refait les noms et le tableau D'ORIGINE (positions et heures d'avant la modification).
    // S'ils ne retombent pas exactement sur le texte du fichier, ce vol n'est pas touché (on le dit dans le message).
    internal static partial class Map_Drawings
    {
        private static readonly Regex RegexBrPart = new Regex(@"_{10,}\s*BRIEFING Part:\s*_{10,}", RegexOptions.IgnoreCase);
        private static readonly Regex RegexBrFlight = new Regex(@"^\s*Pack\s+(\d+)\s+-\s+(.+)\s+-\s+(.+?)\s*$", RegexOptions.IgnoreCase);
        private static readonly Regex RegexBrPackage = new Regex(@"Package:\s*(\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex RegexBrDceName = new Regex(@"^(.*?)(\d{3})\s*/\s*(\d+)\s*/\s*(-?\d+)\s*mn\s*$");      // "Assemble027   / 11 /   2 mn"
        private static readonly Regex RegexBrTime = new Regex(@"\b(\d{2,})h(\d{2})\b");                                        // "02h43" (FormatTime "hh:mm")
        private static readonly Regex RegexBrPlatform = new Regex(@"^ (\d{2,}h\d{2}) - (.*)$");                                 // " 02h43 - Pack 7 - 4 F-100D - 615th TFS - Strike 1 - Player"
        private static readonly Regex RegexBrSep = new Regex(@"(\\\r?\n|\\n)");                                                 // fin de ligne dans une chaîne Lua : "\" + saut de ligne, ou "\n"

        private const string BrTotalLead = "                                                           TOTAL   ";     // comme DC_Briefing.lua

        // Un waypoint tel que DCE le voit pour le briefing
        private class BrWp
        {
            public double X, Y, Alt, Speed, Eta;
            public string Name = "";        // nom complet du fichier
            public string Base = "";        // nom sans "cap / distance / durée"
            public string Descr = "";       // briefing_name (colonne Descr), sinon le nom court
            public int Key;                 // numéro du point dans la route
            public Dictionary<string, object> Src;
        }

        // Réglages retrouvés pour un vol : variation magnétique, unité des distances, unités du tableau
        private class BrSetup
        {
            public double Variation;
            public bool Km;                 // distances en KM (instruments métriques), sinon NM
            public bool Metric;             // altitudes / vitesses du tableau en m / kph
            public int Checked;             // nombre de noms DCE qui ont servi au contrôle
        }

        // Retourne le texte à mettre dans la barre d'état ("" si rien à dire)
        internal static string UpdateBriefings(string file, IEnumerable<Map_Flight> flights)
        {
            var report = new List<string>();
            try
            {
                List<Map_Flight> todo = flights.Where(f => f.Edited && f.IsPlayer && f.Source != null).ToList();
                if (todo.Count == 0 || !file.EndsWith(".miz", StringComparison.OrdinalIgnoreCase)) return "";

                string missionText, dictText;
                using (ZipArchive zip = ZipFile.OpenRead(file))
                {
                    ZipArchiveEntry me = zip.GetEntry("mission"), de = zip.GetEntry("l10n/DEFAULT/dictionary");
                    if (me == null) return "Briefing not updated: no 'mission' file inside the .miz.";
                    using (var sr = new StreamReader(me.Open(), Encoding.UTF8)) missionText = sr.ReadToEnd();
                    dictText = null;
                    if (de != null) using (var sr = new StreamReader(de.Open(), Encoding.UTF8)) dictText = sr.ReadToEnd();
                }

                var spans = new Dictionary<object, Dictionary<string, int[]>>();
                Dictionary<string, object> root = ParseMissionText(missionText, spans);
                if (root == null) return "Briefing not updated: the mission file could not be read.";
                double start = Num(root, "start_time");

                // Dictionary : la table et la position de chaque texte
                var dspans = new Dictionary<object, Dictionary<string, int[]>>();
                Dictionary<string, object> dict = null;
                if (dictText != null)
                {
                    Match dm = Regex.Match(dictText, @"(?m)^\s*dictionary\s*=\s*\{");
                    if (dm.Success) dict = new LuaReader(dictText, dm.Index + dm.Length - 1, dspans).ReadValue() as Dictionary<string, object>;
                }

                var changes = new List<KeyValuePair<int[], string>>();                     // noms des waypoints dans "mission"
                var sideLines = new Dictionary<string, List<string>>();                    // texte du briefing par camp, en lignes brutes
                var sideSeps = new Dictionary<string, List<string>>();
                var sideKey = new Dictionary<string, string>();
                var sideDirty = new HashSet<string>();
                int nbNames = 0, nbBrief = 0;

                foreach (Map_Flight fl in todo)
                {
                    Dictionary<string, object> g = FindAirGroupByName(root, fl.Name);
                    List<BrWp> now = BrPoints(Sub(Sub(g, "route"), "points"));
                    List<BrWp> old = BrPoints(Sub(Sub(fl.Source, "route"), "points"));       // le vol tel qu'il était au chargement de la carte
                    if (now.Count < 2 || old.Count < 2) continue;

                    // 1) Variation magnétique et unité des distances, retrouvées dans les noms DCE d'origine
                    BrSetup setup;
                    string why;
                    if (!BrCalibrate(old, out setup, out why)) { report.Add(fl.Name + ": " + why); continue; }

                    string oldTotD, oldTotT, newTotD, newTotT;
                    List<string> oldNames = BrMakeNames(old, setup, out oldTotD, out oldTotT);
                    List<string> newNames = BrMakeNames(now, setup, out newTotD, out newTotT);

                    // Contrôle : les noms d'origine refaits = les noms du fichier d'origine
                    bool namesOk = true;
                    for (int i = 0; i < old.Count; i++)
                        if (oldNames[i].TrimEnd() != old[i].Name.TrimEnd()) { namesOk = false; break; }
                    if (!namesOk) { report.Add(fl.Name + ": waypoint names not in the DCE format, nothing changed"); continue; }

                    // Noms du .miz
                    for (int i = 0; i < now.Count; i++)
                    {
                        if (newNames[i] == now[i].Name) continue;
                        Dictionary<string, int[]> ks;
                        int[] sp;
                        if (now[i].Src == null || !spans.TryGetValue(now[i].Src, out ks)) continue;
                        if (ks.TryGetValue("name", out sp)) changes.Add(new KeyValuePair<int[], string>(sp, LuaText(newNames[i])));
                        else if (ks.TryGetValue("{", out sp)) changes.Add(new KeyValuePair<int[], string>(new[] { sp[0], sp[0] }, " [\"name\"] = " + LuaText(newNames[i]) + ","));     // point sans nom : ajouté (comme SaveWaypoints)
                        else continue;
                        nbNames++;
                    }

                    // 2) Briefing du camp
                    string side = fl.Side == "red" ? "red" : "blue";
                    if (dict == null) { report.Add(fl.Name + ": no dictionary in the .miz, briefing not changed"); continue; }
                    if (!sideLines.ContainsKey(side))
                    {
                        string key = Str(root, side == "red" ? "descriptionRedTask" : "descriptionBlueTask");
                        Dictionary<string, int[]> ks;
                        int[] sp;
                        if (key == "" || !dspans.TryGetValue(dict, out ks) || !ks.TryGetValue(key, out sp) || sp[1] - sp[0] < 2
                            || dictText[sp[0]] != '"' || dictText[sp[1] - 1] != '"')
                        { report.Add(fl.Name + ": briefing text not found, not changed"); continue; }
                        string raw = dictText.Substring(sp[0] + 1, sp[1] - sp[0] - 2);
                        string[] pieces = RegexBrSep.Split(raw);           // texte, séparateur, texte, séparateur...
                        var lines = new List<string>();
                        var seps = new List<string>();
                        for (int k = 0; k < pieces.Length; k++)
                            if (k % 2 == 0) lines.Add(pieces[k]); else seps.Add(pieces[k]);
                        sideLines[side] = lines;
                        sideSeps[side] = seps;
                        sideKey[side] = key;
                    }

                    string msg;
                    if (BrUpdatePart(sideLines[side], sideSeps[side], fl, todo, old, now, oldNames, newNames, oldTotD, oldTotT, newTotD, newTotT, setup, start, out msg))
                    {
                        sideDirty.Add(side);
                        nbBrief++;
                    }
                    if (msg != "") report.Add(fl.Name + ": " + msg);
                }

                if (changes.Count == 0 && sideDirty.Count == 0)
                    return report.Count == 0 ? "" : "Briefing: " + string.Join("; ", report.ToArray()) + ".";

                // Nouveau texte de la mission (noms)
                string newMission = missionText;
                if (changes.Count > 0)
                {
                    changes.Sort((a, b) => b.Key[0].CompareTo(a.Key[0]));
                    var sb = new StringBuilder(missionText);
                    foreach (KeyValuePair<int[], string> ch in changes)
                    {
                        sb.Remove(ch.Key[0], ch.Key[1] - ch.Key[0]);
                        sb.Insert(ch.Key[0], ch.Value);
                    }
                    newMission = sb.ToString();
                    Dictionary<string, object> check = ParseMissionText(newMission, null);
                    if (check == null || Sub(check, "coalition") == null) return "Briefing not updated: the new mission text could not be read back.";
                }

                // Nouveau dictionary (textes du briefing)
                string newDict = dictText;
                if (sideDirty.Count > 0)
                {
                    var edits = new List<KeyValuePair<int[], string>>();
                    Dictionary<string, int[]> ks = dspans[dict];
                    foreach (string side in sideDirty)
                    {
                        List<string> lines = sideLines[side], seps = sideSeps[side];
                        var sb = new StringBuilder();
                        for (int k = 0; k < lines.Count; k++)
                        {
                            sb.Append(lines[k]);
                            if (k < lines.Count - 1) sb.Append(k < seps.Count ? seps[k] : (seps.Count > 0 ? seps[0] : "\\n"));
                        }
                        int[] sp = ks[sideKey[side]];
                        edits.Add(new KeyValuePair<int[], string>(new[] { sp[0] + 1, sp[1] - 1 }, sb.ToString()));
                    }
                    edits.Sort((a, b) => b.Key[0].CompareTo(a.Key[0]));
                    var db = new StringBuilder(dictText);
                    foreach (KeyValuePair<int[], string> ed in edits)
                    {
                        db.Remove(ed.Key[0], ed.Key[1] - ed.Key[0]);
                        db.Insert(ed.Key[0], ed.Value);
                    }
                    newDict = db.ToString();
                    Match dm = Regex.Match(newDict, @"(?m)^\s*dictionary\s*=\s*\{");
                    if (!dm.Success || !(new LuaReader(newDict, dm.Index + dm.Length - 1).ReadValue() is Dictionary<string, object>))
                        return "Briefing not updated: the new briefing text could not be read back.";
                }

                // Écriture (la copie .wpt_backup a déjà été faite par SaveWaypoints)
                string backup = file + ".wpt_backup";
                if (!File.Exists(backup)) File.Copy(file, backup);
                string tmp = file + ".tmp_brief";
                File.Copy(file, tmp, true);
                using (ZipArchive zip = ZipFile.Open(tmp, ZipArchiveMode.Update))
                {
                    if (newMission != missionText) BrReplaceEntry(zip, "mission", newMission);
                    if (newDict != dictText) BrReplaceEntry(zip, "l10n/DEFAULT/dictionary", newDict);
                }
                File.Copy(tmp, file, true);
                File.Delete(tmp);
                lock (typeof(Map_Drawings)) { _rootKey = ""; _rootCache = null; }

                string result = "Briefing updated: " + nbBrief + " flight(s), " + nbNames + " waypoint name(s).";
                if (report.Count > 0) result += " WARNING - " + string.Join("; ", report.ToArray()) + ".";
                return result;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | update briefings : " + ex);
                return "Briefing not updated: " + ex.Message;
            }
        }

        private static void BrReplaceEntry(ZipArchive zip, string name, string text)
        {
            ZipArchiveEntry old = zip.GetEntry(name);
            if (old != null) old.Delete();
            ZipArchiveEntry created = zip.CreateEntry(name, CompressionLevel.Optimal);
            using (var sw = new StreamWriter(created.Open(), new UTF8Encoding(false)))
                sw.Write(text);
        }

        // Les points d'une route, dans l'ordre de leurs numéros
        private static List<BrWp> BrPoints(Dictionary<string, object> points)
        {
            var list = new List<KeyValuePair<int, BrWp>>();
            if (points == null) return new List<BrWp>();
            foreach (KeyValuePair<string, object> kv in points)
            {
                int n;
                var p = kv.Value as Dictionary<string, object>;
                if (p == null || !int.TryParse(kv.Key, out n)) continue;
                var w = new BrWp { Key = n, Src = p, X = Num(p, "x"), Y = Num(p, "y"), Alt = Num(p, "alt"), Speed = Num(p, "speed"), Eta = Num(p, "ETA"), Name = Str(p, "name") };
                w.Base = Regex.Replace(w.Name, @"\s*\d{1,3}\s*/.*$", "").Trim();
                if (w.Base == "") w.Base = "Nav";           // point ajouté sans nom : comme le nom par défaut de la carte
                string bn = p.ContainsKey("briefing_name") ? Str(p, "briefing_name") : "";
                w.Descr = bn != "" ? bn : w.Base;
                list.Add(new KeyValuePair<int, BrWp>(n, w));
            }
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return list.Select(k => k.Value).ToList();
        }

        // ---- copies exactes des fonctions de DCE ----

        // GetHeadingDegre (DCE) : cap vrai en degrés, 0 = nord ; x = nord, y = est
        private static double BrHeading(BrWp p1, BrWp p2)
        {
            double dx = p2.X - p1.X, dy = p2.Y - p1.Y;
            const double R = 180.0 / Math.PI;
            if (dx > 0 && dy == 0) return 0;
            if (dx > 0 && dy > 0) return Math.Atan(dy / dx) * R;
            if (dx == 0 && dy > 0) return 90;
            if (dx < 0 && dy > 0) return 90 - Math.Atan(dx / dy) * R;
            if (dx < 0 && dy == 0) return 180;
            if (dx < 0 && dy < 0) return 180 + Math.Atan(dy / dx) * R;
            if (dx == 0 && dy < 0) return 270;
            if (dx > 0 && dy < 0) return 270 - Math.Atan(dx / dy) * R;
            return 0;
        }

        private static double BrDist(BrWp a, BrWp b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // FormatTime (DCE) : "hh:mm" -> "02h43", "hh:mm:ss" -> "02h43mn 05" ; minutes tronquées, heures qui continuent après minuit
        private static string BrTime(double t, bool seconds)
        {
            double day = Math.Floor(t / 86400);
            double hour = Math.Floor((t % 86400) / 3600);
            double minute = Math.Floor((t % 3600) / 60);
            double second = Math.Floor(t % 60);
            string s = ((long)(hour + day * 24)).ToString("00", CultureInfo.InvariantCulture) + "h" + ((long)minute).ToString("00", CultureInfo.InvariantCulture);
            return seconds ? s + "mn " + ((long)second).ToString("00", CultureInfo.InvariantCulture) : s;
        }

        // FormatAlt (DCE)
        private static string BrAlt(double a, bool metric)
        {
            if (metric)
            {
                a = Math.Ceiling(a / 10) * 10;
                return BrNum(a) + (a <= 1000 ? " m AGL" : " m MSL");
            }
            a = a * 3.28;
            a = Math.Ceiling(a / 100) * 100;
            return BrNum(a) + (a <= 3300 ? " ft AGL" : " ft MSL");
        }

        // FormatSpeed (DCE)
        private static string BrSpeed(double a, bool metric)
        {
            if (metric) return BrNum(Math.Floor(a * 3.6 / 10) * 10) + " kph";
            return BrNum(Math.Floor(a * 1.94 / 5) * 5) + " kts";
        }

        // tostring(n) de Lua pour un nombre entier
        private static string BrNum(double n)
        {
            return ((long)Math.Round(n)).ToString(CultureInfo.InvariantCulture);
        }

        private static double BrNorm(double h)
        {
            h = h % 360;
            if (h < 0) h += 360;
            if (h > 180) h -= 360;
            return h;
        }

        // Variation magnétique et unité des distances : on les retrouve en comparant les caps / distances écrits par DCE dans les noms
        // d'origine avec ceux qu'on calcule sur les positions d'origine (la valeur qui revient le plus souvent).
        private static bool BrCalibrate(List<BrWp> old, out BrSetup setup, out string why)
        {
            setup = new BrSetup();
            why = "";
            var votes = new Dictionary<double, int>();
            int nm = 0, km = 0;
            for (int w = 1; w < old.Count; w++)
            {
                Match m = RegexBrDceName.Match(old[w].Name);
                if (!m.Success) continue;
                double dm = BrDist(old[w - 1], old[w]);
                if (old[w].Base == "Target" && w >= 2) dm = BrDist(old[w - 2], old[w]);
                if (dm <= 0) continue;

                double h = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                double v = BrNorm(Math.Floor(BrHeading(old[w - 1], old[w])) - h);
                int c;
                votes[v] = votes.TryGetValue(v, out c) ? c + 1 : 1;

                double d = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (Math.Ceiling(dm / 1000 * 0.539957) == d) nm++;
                if (Math.Ceiling(dm / 1000) == d) km++;
            }
            if (votes.Count == 0) { why = "no DCE waypoint name (heading / distance) to start from, nothing changed"; return false; }

            KeyValuePair<double, int> best = votes.OrderByDescending(k => k.Value).First();
            setup.Variation = best.Key;
            setup.Km = km > nm;
            setup.Checked = best.Value;
            return true;
        }

        // Noms DCE de tous les waypoints (WpHumanBriefing), avec le TOTAL (distance / temps) porté par le waypoint Land
        private static List<string> BrMakeNames(List<BrWp> wps, BrSetup s, out string totDist, out string totTime)
        {
            totDist = ""; totTime = "";
            var names = new List<string>();
            double tot = 0;
            for (int w = 0; w < wps.Count; w++)
            {
                BrWp p = wps[w];
                string name = p.Name;
                if (w >= 1)
                {
                    double dm = BrDist(wps[w - 1], p);
                    if (p.Base == "Target" && w >= 2) dm = BrDist(wps[w - 2], p);     // cible : distance depuis l'IP (comme DCE)
                    if (dm > 0)
                    {
                        double hdg = Math.Floor(BrHeading(wps[w - 1], p)) - s.Variation;
                        if (hdg < 0) hdg += 360;
                        else if (hdg > 359) hdg -= 360;
                        string hNum = BrNum(hdg);
                        string hStr = hNum.PadLeft(3, '0');
                        hStr += new string(' ', Math.Max(0, 4 - hNum.Length));

                        double dist = s.Km ? Math.Ceiling(dm / 1000) : Math.Ceiling(dm / 1000 * 0.539957);
                        tot += dist;

                        string ete = BrNum(Math.Floor(((p.Eta - wps[w - 1].Eta) / 60) + 0.5)) + " mn";
                        ete = ete.PadLeft(6);

                        name = p.Base.PadRight(7) + hStr + " / " + BrNum(dist) + " / " + ete;

                        if (p.Descr == "Land")
                        {
                            BrWp dep = wps.FirstOrDefault(q => q.Descr == "Departure");
                            double t = dep == null ? 0 : p.Eta - dep.Eta;
                            if (t != 0)
                            {
                                totTime = BrTime(t, false).PadLeft(6);
                                totDist = BrNum(tot) + (s.Km ? " KM" : " NM");
                            }
                        }
                    }
                }
                names.Add(name);
            }
            return names;
        }

        // Tableau "Flightplan:" (en-tête + lignes), comme DC_Briefing.lua. depEta = heure déjà écrite de la ligne Departure.
        private static List<string> BrMakeTable(List<BrWp> wps, List<string> names, double start, bool metric, string depEta)
        {
            string[] headers = { "WP", "Descr", "Altitude", "Speed", "ETA", "    Cap   /   Dist   /   ETE  " };
            int[] width = { 2, 5, 8, 5, 3, 28 };

            // Largeur des colonnes : la plus longue valeur + 3 (l'heure est mesurée au format hh:mm:ss, comme dans DCE)
            for (int w = 0; w < wps.Count; w++)
            {
                string[] e = { w.ToString(CultureInfo.InvariantCulture), wps[w].Descr, BrAlt(wps[w].Alt, metric), BrSpeed(wps[w].Speed, metric), BrTime(start + wps[w].Eta, true), names[w] };
                for (int k = 0; k < e.Length; k++) width[k] = Math.Max(width[k], e[k].Length + 3);
            }

            var lines = new List<string>();
            var sb = new StringBuilder();
            for (int k = 0; k < headers.Length; k++)
            {
                sb.Append(headers[k]);
                if (k < headers.Length - 1) sb.Append(' ', Math.Max(0, width[k] - headers[k].Length));
            }
            lines.Add(sb.ToString());

            int num = 0;
            for (int w = 0; w < wps.Count; w++)
            {
                if (wps[w].Descr == "Taxi") continue;          // DCE ne montre pas le roulage
                string eta = wps[w].Descr == "Departure" ? depEta : BrTime(start + wps[w].Eta, false);
                string[] e = { num.ToString(CultureInfo.InvariantCulture), wps[w].Descr, BrAlt(wps[w].Alt, metric), BrSpeed(wps[w].Speed, metric), eta, names[w] };
                num++;
                sb.Clear();
                for (int k = 0; k < e.Length; k++)
                {
                    sb.Append(e[k]);
                    if (k < e.Length - 1) sb.Append(' ', Math.Max(0, width[k] - e[k].Length));
                }
                lines.Add(sb.ToString());
            }
            return lines;
        }

        private static int BrMinutes(string hhmm)
        {
            Match m = RegexBrTime.Match(hhmm ?? "");
            if (!m.Success) return -1;
            return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 60 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        }

        private static int BrIndexOf(List<BrWp> wps, string descr)
        {
            return wps.FindIndex(q => q.Descr == descr);
        }

        // Waypoint d'origine dont l'heure est celle de la phrase "Time On Target" (tgt_wp de DCE, pas toujours le waypoint "Target").
        // Plusieurs à la même minute : d'abord la cible, puis le premier après la cible, sinon le premier. -1 si aucun.
        private static int BrTotWaypoint(List<BrWp> old, string hhmm, double start)
        {
            var cand = new List<int>();
            for (int j = 0; j < old.Count; j++) if (BrTime(start + old[j].Eta, false) == hhmm) cand.Add(j);
            if (cand.Count == 0) return -1;
            int tgt = old.FindIndex(q => q.Base.StartsWith("Target", StringComparison.OrdinalIgnoreCase));
            if (tgt >= 0 && cand.Contains(tgt)) return tgt;
            foreach (int j in cand) if (tgt >= 0 && j > tgt) return j;
            return cand[0];
        }

        // Place, dans la nouvelle route, du point qui avait ce numéro dans la route d'origine (-1 s'il a été supprimé).
        // Le fichier vient d'être écrit dans l'ordre de fl.Waypoints.
        private static int BrNowIndex(Map_Flight fl, int oldKey, int count)
        {
            int k = fl.Waypoints.FindIndex(w => !w.IsNew && w.Number == oldKey);
            return k < count ? k : -1;
        }

        // Met à jour la partie du briefing de ce vol (lignes brutes du texte du camp). msg = remarque ("" si tout va bien).
        private static bool BrUpdatePart(List<string> lines, List<string> seps, Map_Flight fl, List<Map_Flight> edited,
            List<BrWp> old, List<BrWp> now, List<string> oldNames, List<string> newNames,
            string oldTotD, string oldTotT, string newTotD, string newTotT, BrSetup setup, double start, out string msg)
        {
            msg = "";
            Match nm = RegexBrFlight.Match(fl.Name);
            if (!nm.Success) { msg = "flight name not in the 'Pack N - squadron - task' form, briefing not changed"; return false; }
            string pack = nm.Groups[1].Value, squad = nm.Groups[2].Value.Trim();
            string task = Regex.Replace(nm.Groups[3].Value, @"\s*\d+$", "").Trim();

            // Les parties du briefing qui peuvent être celles de ce vol (titre avec l'escadron et la tâche, même package)
            var parts = new List<int[]>();
            int startLine = -1;
            for (int i = 0; i <= lines.Count; i++)
            {
                bool cut = i == lines.Count || RegexBrPart.IsMatch(lines[i]);
                if (!cut) continue;
                if (startLine >= 0) parts.Add(new[] { startLine, i - 1 });
                startLine = i;
            }
            var mine = new List<int[]>();
            foreach (int[] p in parts)
            {
                string title = "";
                bool packOk = false;
                for (int i = p[0] + 1; i <= p[1]; i++)
                {
                    if (title == "" && lines[i].Replace("_", "").Trim() != "") title = lines[i];
                    Match pm = RegexBrPackage.Match(lines[i]);
                    if (pm.Success) { packOk = pm.Groups[1].Value == pack; break; }
                }
                if (packOk && title.IndexOf(squad, StringComparison.OrdinalIgnoreCase) >= 0 && title.IndexOf(task, StringComparison.OrdinalIgnoreCase) >= 0) mine.Add(p);
            }
            if (mine.Count == 0) { msg = "no briefing part for this flight"; return false; }

            // Heures du décollage : celle du fichier d'origine et la nouvelle
            int iDepOld = Math.Max(0, BrIndexOf(old, "Departure")), iDepNow = Math.Max(0, BrIndexOf(now, "Departure"));
            double depShift = now[iDepNow].Eta - old[iDepOld].Eta;


            bool changed = false, tableDone = false;
            var notes = new List<string>();
            // Du dernier au premier : changer le nombre de lignes d'une partie ne décale pas les parties d'avant
            foreach (int[] p in mine.OrderByDescending(q => q[0]))
            {
                // --- tableau Flightplan ---
                int f = -1;
                for (int i = p[0]; i <= p[1]; i++) if (lines[i].Trim() == "Flightplan:") { f = i; break; }
                if (f >= 0 && f + 1 <= p[1])
                {
                    int rowEnd = f + 2;
                    while (rowEnd <= p[1] && lines[rowEnd].Trim() != "") rowEnd++;          // première ligne vide après le tableau
                    int total = -1;
                    for (int i = rowEnd; i <= Math.Min(p[1], rowEnd + 2); i++) if (lines[i].TrimStart().StartsWith("TOTAL", StringComparison.Ordinal)) { total = i; break; }

                    List<string> rows = lines.GetRange(f + 1, rowEnd - f - 1);
                    bool metric = rows.Any(r => r.Contains(" kph") || r.Contains(" m AGL") || r.Contains(" m MSL"));
                    string depRow = rows.Skip(1).FirstOrDefault(r => Regex.IsMatch(r, @"^\d+\s+Departure\s"));
                    string depOldStr = "";
                    if (depRow != null) { Match tm = RegexBrTime.Match(depRow); if (tm.Success) depOldStr = tm.Value; }

                    // Contrôle : le tableau d'origine refait doit être celui du texte
                    List<string> test = BrMakeTable(old, oldNames, start, metric, depOldStr);
                    bool same = test.Count == rows.Count;
                    for (int i = 0; same && i < rows.Count; i++) same = test[i].TrimEnd() == rows[i].TrimEnd();
                    if (same && total >= 0 && oldTotD != "") same = lines[total].TrimEnd() == (BrTotalLead + oldTotD + " / " + oldTotT).TrimEnd();

                    if (same)
                    {
                        // Ligne Departure : DCE compte l'ETA du décollage deux fois (+ temps de mise en route du joueur) : l'écart compte double.
                        // La mise en route (inconnue ici) est prise comme un nombre entier de minutes, retrouvé avec l'heure déjà écrite.
                        string depNewStr = depOldStr;
                        int oldMin = BrMinutes(depOldStr);
                        if (oldMin >= 0)
                        {
                            double k = oldMin - Math.Floor((start + 2 * old[iDepOld].Eta) / 60);
                            depNewStr = BrTime(start + 2 * now[iDepNow].Eta + 60 * k, false);
                        }
                        List<string> table = BrMakeTable(now, newNames, start, metric, depNewStr);

                        if (total >= 0 && newTotD != "") lines[total] = BrTotalLead + newTotD + " / " + newTotT;
                        string sep = f + 1 < seps.Count ? seps[f + 1] : (seps.Count > 0 ? seps[0] : "\\n");
                        int oldCount = rowEnd - f - 1;
                        lines.RemoveRange(f + 1, oldCount);
                        lines.InsertRange(f + 1, table);
                        // Une ligne en plus ou en moins : même nombre de séparateurs
                        int diff = table.Count - oldCount;
                        if (diff > 0) seps.InsertRange(Math.Min(f + 1, seps.Count), Enumerable.Repeat(sep, diff));
                        else if (diff < 0) seps.RemoveRange(Math.Min(f + 1, seps.Count), Math.Min(-diff, Math.Max(0, seps.Count - (f + 1))));
                        p[1] += diff;
                        changed = true;
                        tableDone = true;
                    }
                    else if (mine.Count == 1) notes.Add("flightplan table not in the expected format, not changed");
                    else continue;          // plusieurs parties possibles : celle-ci n'est pas celle du vol (son tableau ne correspond pas)
                }

                // --- phrase "Time On Target" : première ligne "You are tasked..." de la partie ---
                // L'heure écrite est celle d'un waypoint d'origine (tgt_wp de DCE) : on le retrouve par son heure, puis on prend
                // la nouvelle heure de ce même waypoint
                for (int i = p[0]; i <= p[1]; i++)
                {
                    if (!lines[i].TrimStart().StartsWith("You are tasked", StringComparison.Ordinal)) continue;
                    Match tm = RegexBrTime.Match(lines[i]);
                    if (!tm.Success) break;
                    int j = BrTotWaypoint(old, tm.Value, start);
                    int k = j < 0 ? -1 : BrNowIndex(fl, old[j].Key, now.Count);
                    if (k < 0) break;
                    string totNew = BrTime(start + now[k].Eta, false);
                    if (totNew != tm.Value) { lines[i] = lines[i].Substring(0, tm.Index) + totNew + lines[i].Substring(tm.Index + tm.Length); changed = true; }
                    break;
                }

                // --- "Takeoff time on the platform at ..." : les lignes des vols modifiés, décalées de l'écart de leur décollage ---
                for (int i = p[0]; i <= p[1]; i++)
                {
                    if (lines[i].IndexOf("Takeoff time on the platform at", StringComparison.Ordinal) < 0) continue;
                    for (int j = i + 1; j <= p[1]; j++)
                    {
                        Match pm = RegexBrPlatform.Match(lines[j]);
                        if (!pm.Success) break;
                        double shift;
                        if (!BrPlatformShift(pm.Groups[2].Value, fl, edited, depShift, out shift) || Math.Abs(shift) < 1) continue;
                        int min = BrMinutes(pm.Groups[1].Value);
                        string t = BrTime(min * 60 + 30 + shift, false);          // milieu de la minute écrite : au plus 1 minute d'écart
                        lines[j] = " " + t + lines[j].Substring(1 + pm.Groups[1].Value.Length);
                        changed = true;
                    }
                }
                if (tableDone) break;       // la bonne partie est trouvée et faite
            }

            msg = string.Join(", ", notes.ToArray());
            return changed;
        }

        // Ligne " 02h43 - Pack 7 - 4 F-100D - 615th TFS - Strike 1 - Player" : est-ce un des vols modifiés ? shift = écart de son décollage (secondes)
        private static bool BrPlatformShift(string text, Map_Flight fl, List<Map_Flight> edited, double flShift, out double shift)
        {
            shift = 0;
            foreach (Map_Flight g in edited)
            {
                Match m = RegexBrFlight.Match(g.Name);
                if (!m.Success) continue;
                string head = "Pack " + m.Groups[1].Value + " - ";
                string tail = " - " + m.Groups[2].Value.Trim() + " - " + m.Groups[3].Value.Trim();
                int at = text.IndexOf(tail, StringComparison.Ordinal);
                if (!text.StartsWith(head, StringComparison.Ordinal) || at < 0) continue;
                string after = text.Substring(at + tail.Length);
                if (after != "" && !after.StartsWith(" ") && !after.StartsWith(".")) continue;        // "Strike 1" et pas "Strike 12"

                if (g == fl) { shift = flShift; return true; }
                List<BrWp> o = BrPoints(Sub(Sub(g.Source, "route"), "points"));
                int io = Math.Max(0, BrIndexOf(o, "Departure"));
                if (o.Count == 0 || g.Times == null || g.Times.Length == 0) return false;
                shift = g.Times[0] - o[io].Eta;
                return true;
            }
            return false;
        }
    }
}
