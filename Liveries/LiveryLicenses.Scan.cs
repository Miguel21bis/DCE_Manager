// Fichier : LiveryLicenses.Scan.cs
// But : scan de toutes les livrees custom (dossiers et .zip). L'analyse d'une livree est dans
//       LiveryLicenses.Analyze.cs.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    internal static partial class LiveryLicenses
    {
        // A changer quand la facon d'analyser change : le prochain scan rapide relit alors tout
        private const string RulesVersion = "r3";     // r3 : recherche de l'auteur

        // ---------------------------------------------------------------
        //  Scan de toutes les livrees custom
        // ---------------------------------------------------------------

        private class RootInfo
        {
            public string Path;
            public string Origin;
        }

        private class FoundLivery
        {
            public string Folder;
            public string Livery;
            public string Path;
            public string Origin;
        }

        // Saved Games\Liveries et Saved Games\Mods\aircraft\*\Liveries
        private static List<RootInfo> GetCustomRoots(StringBuilder log)
        {
            var roots = new List<RootInfo>();

            string savedGames = (ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"').TrimEnd('\\', '/');

            log.Append("\r\n   Saved Games (config \"" + ParamConf.CurrentConfigName + "\") = [" + savedGames + "]");

            if (string.IsNullOrEmpty(savedGames) || !Directory.Exists(savedGames))
            {
                log.Append("\r\n   Saved Games vide ou introuvable : rien a scanner");
                return roots;
            }

            string main = System.IO.Path.Combine(savedGames, "Liveries");
            bool mainExists = Directory.Exists(main);
            log.Append("\r\n   test [" + main + "] existe = " + mainExists);

            if (mainExists)
                roots.Add(new RootInfo { Path = main, Origin = "Saved Games" });

            string mods = System.IO.Path.Combine(savedGames, "Mods", "aircraft");
            bool modsExists = Directory.Exists(mods);
            log.Append("\r\n   test [" + mods + "] existe = " + modsExists);

            if (modsExists)
            {
                try
                {
                    foreach (string mod in Directory.GetDirectories(mods))
                    {
                        string liveries = System.IO.Path.Combine(mod, "Liveries");

                        if (Directory.Exists(liveries))
                            roots.Add(new RootInfo { Path = liveries, Origin = "Mods\\" + System.IO.Path.GetFileName(mod) });
                    }
                }
                catch (Exception ex)
                {
                    log.Append("\r\n   Mods\\aircraft illisible : " + ex.Message);
                }
            }

            return roots;
        }

        // Resultat d'un scan (pour l'affichage et le log)
        public class ScanSummary
        {
            public int Found;           // livrees trouvees sur le disque
            public int Analyzed;        // livrees lues pendant ce scan
            public int Skipped;         // livrees inchangees, sautees (scan rapide)
            public long Milliseconds;   // duree totale
        }

        // Scanne toutes les livrees custom et met a jour "store" (sans toucher a ce que l'utilisateur a saisi).
        // full = false : scan rapide, une livree qui n'a pas change depuis le dernier scan est sautee.
        // full = true  : tout est relu (utile si un readme a ete modifie sur place).
        // progress(fait, total) est appele pendant la lecture des livrees.
        public static ScanSummary ScanAll(Dictionary<string, LiveryLicenseEntry> store, Action<int, int> progress, bool full)
        {
            var watch = Stopwatch.StartNew();
            var log = new StringBuilder();
            log.Append("LiveryLicenses | " + BuildTag + " | ScanAll | mode = " + (full ? "FULL (tout est relu)" : "rapide (livrees inchangees sautees)"));

            List<RootInfo> roots = GetCustomRoots(log);
            var found = new List<FoundLivery>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (RootInfo root in roots)
            {
                int before = found.Count;

                try
                {
                    foreach (string aircraftDir in Directory.GetDirectories(root.Path))
                    {
                        string folder = System.IO.Path.GetFileName(aircraftDir);

                        foreach (KeyValuePair<string, string> livery in LiveryFinder.ListLiveries(aircraftDir, true, log))
                        {
                            // meme livree dans deux endroits : la premiere trouvee gagne (comme dans LiveryFinder)
                            if (!seen.Add(MakeKey(folder, livery.Key)))
                                continue;

                            found.Add(new FoundLivery { Folder = folder, Livery = livery.Key, Path = livery.Value, Origin = root.Origin });
                        }
                    }
                }
                catch (Exception ex)
                {
                    log.Append("\r\n   racine illisible [" + root.Path + "] : " + ex.Message);
                }

                log.Append("\r\n   racine [" + root.Path + "] (" + root.Origin + ") : " + (found.Count - before) + " livree(s)");
            }

            long listMs = watch.ElapsedMilliseconds;

            // Tout ce qui est dans le fichier est "plus sur le disque" tant qu'on ne l'a pas revu
            foreach (LiveryLicenseEntry old in store.Values)
                old.OnDisk = false;

            // Etape en serie : on rattache chaque livree trouvee a son entree et on decide si elle doit etre relue
            var foundEntries = new List<LiveryLicenseEntry>();
            var toAnalyze = new List<LiveryLicenseEntry>();
            int nbNew = 0;

            foreach (FoundLivery item in found)
            {
                string key = MakeKey(item.Folder, item.Livery);
                LiveryLicenseEntry entry;

                if (!store.TryGetValue(key, out entry))
                {
                    entry = new LiveryLicenseEntry { Folder = item.Folder, Livery = item.Livery };
                    store[key] = entry;
                    nbNew++;
                }

                string stamp = StampOf(item.Path);
                bool unchanged = !full && entry.LastScan != "" && stamp != "" && entry.FolderStamp == stamp && entry.Path == item.Path;

                entry.Origin = item.Origin;
                entry.Path = item.Path;
                entry.OnDisk = true;
                entry.FolderStamp = stamp;
                foundEntries.Add(entry);

                if (!unchanged)
                    toAnalyze.Add(entry);
            }

            int skipped = found.Count - toAnalyze.Count;

            if (progress != null)
                progress(0, toAnalyze.Count);

            // Lecture des livrees a relire : plusieurs en meme temps (chaque livree n'ecrit que dans sa propre entree)
            long readStart = watch.ElapsedMilliseconds;
            int done = 0;
            var parentCache = new ConcurrentDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);

            Parallel.ForEach(toAnalyze, new ParallelOptions { MaxDegreeOfParallelism = 4 }, entry =>
            {
                AnalyzeInto(entry, parentCache);

                int d = Interlocked.Increment(ref done);

                if (progress != null && (d % 5 == 0 || d == toAnalyze.Count))
                    progress(d, toAnalyze.Count);
            });

            long readMs = watch.ElapsedMilliseconds - readStart;

            int nbForbidden = 0, nbUnclear = 0, nbPermitted = 0, nbNoInfo = 0;
            int logged = 0;

            foreach (LiveryLicenseEntry entry in foundEntries)
            {
                switch (entry.DetectedStatus)
                {
                    case StatusForbidden: nbForbidden++; break;
                    case StatusUnclear: nbUnclear++; break;
                    case StatusPermitted: nbPermitted++; break;
                    default: nbNoInfo++; break;
                }
            }

            // Les livrees lues qui disent quelque chose (200 maximum)
            foreach (LiveryLicenseEntry entry in toAnalyze)
            {
                if (entry.DetectedStatus != StatusNoInfo && logged < 200)
                {
                    logged++;
                    log.Append("\r\n   [" + entry.DetectedStatus + "] " + entry.Folder + "\\" + entry.Livery
                        + "\r\n      " + entry.Evidence.Replace("\n", "\r\n      ")
                        + (string.IsNullOrEmpty(entry.DetectedLinks) ? "" : "\r\n      liens : " + entry.DetectedLinks));
                }
            }

            int missing = store.Values.Count(x => !x.OnDisk);

            watch.Stop();

            log.Append("\r\n   => " + found.Count + " livree(s) : " + nbForbidden + " Forbidden, " + nbUnclear + " Unclear, "
                + nbPermitted + " Permitted, " + nbNoInfo + " No info | " + nbNew + " nouvelle(s) | " + missing + " dans le fichier mais plus sur le disque");
            log.Append("\r\n   => lues : " + toAnalyze.Count + " | sautees (inchangees) : " + skipped);
            log.Append("\r\n   => temps : listage des dossiers " + listMs + " ms | lecture des livrees " + readMs + " ms | total " + watch.ElapsedMilliseconds + " ms");

            FormUtils.LogRegister(log.ToString());

            return new ScanSummary { Found = found.Count, Analyzed = toAnalyze.Count, Skipped = skipped, Milliseconds = watch.ElapsedMilliseconds };
        }

        // Version des regles + date de modification de la livree (dossier ou zip)
        private static string StampOf(string path)
        {
            try
            {
                DateTime time = LiveryFinder.IsZipPath(path) && File.Exists(path)
                    ? File.GetLastWriteTimeUtc(path)
                    : Directory.GetLastWriteTimeUtc(path);

                return RulesVersion + ":" + time.Ticks;
            }
            catch
            {
                return "";
            }
        }

        // Pour l'Export : l'entree du fichier, ou (jamais scannee, ou scannee avec d'anciennes regles) une analyse a l'instant.
        public static LiveryLicenseEntry GetOrScan(Dictionary<string, LiveryLicenseEntry> store, string folder, string livery, string path, string origin)
        {
            string key = MakeKey(folder, livery);
            LiveryLicenseEntry entry;

            if (!store.TryGetValue(key, out entry))
            {
                entry = new LiveryLicenseEntry { Folder = folder, Livery = livery };
                store[key] = entry;
            }

            // Pas de scan si la livree a deja ete analysee (le scan complet est dans l'onglet Liveries)
            bool toScan = string.IsNullOrEmpty(entry.LastScan)
                || !entry.FolderStamp.StartsWith(RulesVersion + ":")
                || !string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase);

            entry.Path = path;
            entry.OnDisk = true;

            if (string.IsNullOrEmpty(entry.Origin))
                entry.Origin = origin;

            if (toScan)
            {
                entry.FolderStamp = StampOf(path);
                AnalyzeInto(entry, null);
            }

            return entry;
        }
    }
}
