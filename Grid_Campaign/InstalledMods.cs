// Fichier : InstalledMods.cs
// But : lire les mods installes dans Saved Games\DCS\Mods\aircraft et Mods\tech (lecture seule, aucun Lua execute).
//   - entry.lua : identifiant du plugin (declare_plugin), state / installed, version, auteur, make_flyable
//   - un mod est "installe" si state = "installed" ou installed = true
//   - aeronefs : on cherche le type de l'OOB comme valeur de  Name = '...'  ou  make_flyable('...')
//       1. make_flyable('type') dans entry.lua (avions pilotables)
//       2. Name = '...' dans les fichiers que entry.lua charge avec dofile (et ceux-ci, de proche en proche)
//       3. sinon Name = '...' dans tous les .lua du mod (sauf Liveries, Textures, Shapes, Skins, Sounds, Missions)
//   - le premier argument de declare_plugin ne sert PAS a trouver un aeronef (il sert aux mods tech)
//   - TagOfType : [VWV] / [VSN] au debut du DisplayName d'un type (etiquette de la grille OOB quand le type n'a pas de prefixe)
//   - un fichier inchange (chemin + date + taille) n'est pas relu : le premier scan est le plus long
//   - aucune fonction ne leve d'erreur : un fichier illisible est simplement ignore

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    internal class InstalledMod
    {
        public string Folder = "";          // nom du dossier dans Mods\aircraft ou Mods\tech
        public string Dir = "";             // chemin complet du dossier
        public bool Aircraft;               // true = Mods\aircraft, false = Mods\tech
        public string PluginId = "";        // 1er argument de declare_plugin
        public string DisplayName = "";
        public string Developer = "";
        public string Version = "";
        public bool Installed;
        public List<string> Flyable = new List<string>();     // make_flyable('...') de entry.lua
    }

    // Un type de l'OOB retrouve dans un mod
    internal class AircraftHit
    {
        public InstalledMod Mod;
        public string Type = "";
        public string Where = "";           // fichier (relatif au mod) ou "entry.lua (make_flyable)"
    }

    internal static class InstalledMods
    {
        private const long MaxLuaBytes = 3L * 1024 * 1024;      // un .lua plus gros n'est pas lu
        private const int MaxDepth = 6;                          // profondeur des dofile suivis

        private static readonly string[] SkippedFolders = { "Liveries", "Textures", "Shapes", "Skins", "Sounds", "Missions" };

        private static readonly Regex NameRx = new Regex("(?<![A-Za-z0-9_.])(?:[A-Za-z_][A-Za-z0-9_]*\\.)?Name\\s*=\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex FlyableRx = new Regex("\\bmake_flyable\\s*\\(\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex DofileRx = new Regex("\\bdofile\\s*\\(\\s*(?:current_mod_path\\s*\\.\\.\\s*)?(?:\"([^\"\\r\\n]*\\.lua)\"|'([^'\\r\\n]*\\.lua)')\\s*\\)", RegexOptions.Compiled);
        private static readonly Regex DeclareRx = new Regex("\\bdeclare_plugin\\s*\\(\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)'|([A-Za-z_][A-Za-z0-9_]*))", RegexOptions.Compiled);
        private static readonly Regex StateRx = new Regex("(?<![A-Za-z0-9_.])state\\s*=\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex InstalledRx = new Regex("(?<![A-Za-z0-9_.])installed\\s*=\\s*(true|false)", RegexOptions.Compiled);
        private static readonly Regex VersionRx = new Regex("(?<![A-Za-z0-9_.])version\\s*=\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex DeveloperRx = new Regex("(?<![A-Za-z0-9_.])developerName\\s*=\\s*(?:_\\(\\s*)?(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex FileMenuRx = new Regex("(?<![A-Za-z0-9_.])fileMenuName\\s*=\\s*(?:_\\(\\s*)?(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex InfoRx = new Regex("(?<![A-Za-z0-9_.])info\\s*=\\s*(?:_\\(\\s*)?(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);
        private static readonly Regex DisplayRx = new Regex("(?<![A-Za-z0-9_.])displayName\\s*=\\s*(?:_\\(\\s*)?(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')", RegexOptions.Compiled);

        // DisplayName = _("[VWV] UH-2B Seasprite")  ou  x.DisplayName = _('[VSN] F-4C') : l'etiquette au debut du nom affiche
        private static readonly Regex TagRx = new Regex("(?<![A-Za-z0-9_])DisplayName\\s*=\\s*(?:_\\(\\s*)?(?:\"\\s*\\[(VWV|VSN)\\]|'\\s*\\[(VWV|VSN)\\])", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Ce qu'on retient d'un .lua
        private class LuaFile
        {
            public long Ticks;
            public long Length;
            public HashSet<string> Names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public List<string> Dofiles = new List<string>();
            public List<string> Flyable = new List<string>();
            public string Tag = "";         // "VWV" ou "VSN" si un DisplayName du fichier commence par [VWV] / [VSN]
            public string Text = "";        // texte sans commentaires, garde seulement pour entry.lua (voir ReadEntry)
        }

        private static readonly ConcurrentDictionary<string, LuaFile> _files = new ConcurrentDictionary<string, LuaFile>(StringComparer.OrdinalIgnoreCase);

        // ------------------------------------------------------------------
        //  Liste des mods installes
        // ------------------------------------------------------------------
        public static List<InstalledMod> Scan(string savedGames)
        {
            var list = new List<InstalledMod>();

            if (string.IsNullOrWhiteSpace(savedGames))
                return list;

            foreach (bool aircraft in new[] { true, false })
            {
                string root = Path.Combine(savedGames, "Mods", aircraft ? "aircraft" : "tech");

                try
                {
                    if (!Directory.Exists(root))
                        continue;

                    foreach (string dir in Directory.EnumerateDirectories(root))
                    {
                        InstalledMod mod = ReadEntry(dir, aircraft);

                        if (mod != null)
                            list.Add(mod);
                    }
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("InstalledMods | dossier non lu : " + root + " : " + ex.Message);
                }
            }

            return list;
        }

        // entry.lua d'un mod ; null s'il n'y en a pas (ce n'est pas un mod DCS)
        private static InstalledMod ReadEntry(string dir, bool aircraft)
        {
            try
            {
                string entry = Path.Combine(dir, "entry.lua");

                if (!File.Exists(entry))
                    return null;

                LuaFile lf = ReadLua(entry, true);

                if (lf == null)
                    return null;

                string text = lf.Text;
                var mod = new InstalledMod { Dir = dir, Folder = Path.GetFileName(dir), Aircraft = aircraft };

                // declare_plugin("id", ...)  ou  declare_plugin(variable, ...)  avec  variable = "id"
                Match d = DeclareRx.Match(text);

                if (d.Success)
                {
                    if (d.Groups[3].Success)
                    {
                        var assign = new Regex("(?<![A-Za-z0-9_.])" + Regex.Escape(d.Groups[3].Value) + "\\s*=\\s*(?:\"([^\"\\r\\n]*)\"|'([^'\\r\\n]*)')");
                        mod.PluginId = Pick(assign.Match(text));
                    }
                    else
                    {
                        mod.PluginId = Pick(d);
                    }
                }

                mod.DisplayName = Pick(DisplayRx.Match(text));
                mod.Developer = AuthorOf(text, mod.DisplayName);
                mod.Version = Pick(VersionRx.Match(text));

                string state = Pick(StateRx.Match(text));
                Match inst = InstalledRx.Match(text);

                mod.Installed = string.Equals(state, "installed", StringComparison.OrdinalIgnoreCase)
                    || (inst.Success && inst.Groups[1].Value == "true");

                mod.Flyable = lf.Flyable.ToList();
                return mod;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("InstalledMods | entry.lua illisible : " + dir + " : " + ex.Message);
                return null;
            }
        }

        // Auteur d'un mod d'apres entry.lua : developerName, sinon la fin de  info = "... by xxx".
        // Ignore ce qui n'est pas un nom (vide, "---") et le nom du mod lui-meme (displayName / fileMenuName).
        private static string AuthorOf(string text, string displayName)
        {
            string dev = Pick(DeveloperRx.Match(text));
            string menu = Pick(FileMenuRx.Match(text));

            if (dev.Trim('-', ' ', '.') == "" || dev.Equals(displayName, StringComparison.OrdinalIgnoreCase) || dev.Equals(menu, StringComparison.OrdinalIgnoreCase))
                dev = "";

            if (dev != "")
                return dev;

            string info = Pick(InfoRx.Match(text));
            int by = info.LastIndexOf(" by ", StringComparison.OrdinalIgnoreCase);

            return by < 0 ? "" : info.Substring(by + 4).Trim(' ', '.', ',', ';');
        }

        // Premier groupe texte trouve (guillemets doubles, simples ou nom de variable)
        private static string Pick(Match m)
        {
            if (m == null || !m.Success)
                return "";

            for (int i = 1; i < m.Groups.Count; i++)
                if (m.Groups[i].Success)
                    return m.Groups[i].Value.Trim();

            return "";
        }

        // ------------------------------------------------------------------
        //  Types d'aeronefs de l'OOB -> mods
        // ------------------------------------------------------------------
        public static List<AircraftHit> FindAircraft(IEnumerable<InstalledMod> mods, ICollection<string> wanted)
        {
            var hits = new List<AircraftHit>();

            try
            {
                var wantedSet = new HashSet<string>(wanted, StringComparer.OrdinalIgnoreCase);
                List<InstalledMod> air = mods.Where(m => m.Aircraft && m.Installed).ToList();

                if (wantedSet.Count == 0 || air.Count == 0)
                    return hits;


                // 0 : le fichier donne par ScriptsMod (il execute le Lua, c'est plus sur que la recherche en texte)
                var data = DCE_Manager.Parameters.CampaignLuaData.Current;

                if (data != null)
                {
                    foreach (string type in wantedSet.ToList())
                    {
                        string path;

                        if (!data.EntryPathByType.TryGetValue(type, out path) || !File.Exists(path))
                            continue;                       // pas de chemin : recherche en texte, plus bas

                        string full = Path.GetFullPath(path);       // remet des \ partout
                        InstalledMod owner = air.FirstOrDefault(m => full.StartsWith(Path.GetFullPath(m.Dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

                        if (owner != null)
                        {
                            hits.Add(new AircraftHit { Mod = owner, Type = type, Where = Relative(Path.GetFullPath(owner.Dir), full) });
                            wantedSet.Remove(type);
                        }
                        else if (full.IndexOf("\\CoreMods\\", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            wantedSet.Remove(type);         // avion officiel DCS
                        }
                    }
                }


                // 1 et 2 : entry.lua et les fichiers qu'il charge
                foreach (InstalledMod mod in air)
                {
                    var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (string type in mod.Flyable)
                        if (wantedSet.Contains(type) && found.Add(type))
                            hits.Add(new AircraftHit { Mod = mod, Type = type, Where = "entry.lua (make_flyable)" });

                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    Follow(Path.Combine(mod.Dir, "entry.lua"), mod, wantedSet, found, hits, seen, 0);
                }

                // 3 : les types encore introuvables, dans tous les .lua
                var missing = new HashSet<string>(wantedSet.Where(t => !hits.Any(h => string.Equals(h.Type, t, StringComparison.OrdinalIgnoreCase))),
                    StringComparer.OrdinalIgnoreCase);

                if (missing.Count > 0)
                {
                    var found3 = new ConcurrentBag<AircraftHit>();

                    Parallel.ForEach(air, mod =>
                    {
                        var files = new List<string>();
                        ListLua(mod.Dir, files);
                        var foundHere = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                        foreach (string file in files)
                        {
                            LuaFile lf = ReadLua(file, false);

                            if (lf == null || lf.Names.Count == 0)
                                continue;

                            foreach (string type in missing)
                            {
                                if (lf.Names.Contains(type) && foundHere.Add(type))
                                    found3.Add(new AircraftHit { Mod = mod, Type = type, Where = Relative(mod.Dir, file) });
                            }
                        }
                    });

                    hits.AddRange(found3);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("InstalledMods | recherche des aeronefs : " + ex);
            }

            return hits;
        }

        // Lit un fichier, note les Name voulus, puis suit ses dofile
        private static void Follow(string file, InstalledMod mod, HashSet<string> wanted, HashSet<string> found,
            List<AircraftHit> hits, HashSet<string> seen, int depth)
        {
            if (depth > MaxDepth || !seen.Add(file))
                return;

            LuaFile lf = ReadLua(file, false);

            if (lf == null)
                return;

            foreach (string name in lf.Names)
                if (wanted.Contains(name) && found.Add(name))
                    hits.Add(new AircraftHit { Mod = mod, Type = name, Where = Relative(mod.Dir, file) });

            foreach (string rel in lf.Dofiles)
            {
                string target = Path.Combine(mod.Dir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));

                if (File.Exists(target))
                    Follow(target, mod, wanted, found, hits, seen, depth + 1);
            }
        }

        // Etiquette "VWV" / "VSN" ecrite au debut du DisplayName d'un type :  DisplayName = _("[VWV] UH-2B Seasprite")
        // On suit seulement entry.lua et ses dofile (peu de fichiers, gardes en memoire). "" si rien trouve.
        public static string TagOfType(string modDir, string type)
        {
            try
            {
                string entry = Path.Combine(modDir, "entry.lua");

                if (!File.Exists(entry))
                    return "";

                return TagFollow(entry, modDir, type, new HashSet<string>(StringComparer.OrdinalIgnoreCase), 0) ?? "";
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("InstalledMods | etiquette non lue : " + modDir + " : " + ex.Message);
                return "";
            }
        }

        // null = type pas trouve dans ce fichier ni ceux qu'il charge ; "" = trouve, sans etiquette
        private static string TagFollow(string file, string modDir, string type, HashSet<string> seen, int depth)
        {
            if (depth > MaxDepth || !seen.Add(file))
                return null;

            LuaFile lf = ReadLua(file, false);

            if (lf == null)
                return null;

            if (lf.Names.Contains(type))
                return lf.Tag;

            foreach (string rel in lf.Dofiles)
            {
                string target = Path.Combine(modDir, rel.TrimStart('/', '\\').Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar));

                if (!File.Exists(target))
                    continue;

                string tag = TagFollow(target, modDir, type, seen, depth + 1);

                if (tag != null)
                    return tag;
            }

            return null;
        }

        // Plusieurs mods donnent le meme type (ancienne et nouvelle version) : on garde la version la plus haute
        public static InstalledMod Pick(List<AircraftHit> forOneType, out string note)
        {
            note = "";

            List<InstalledMod> mods = forOneType.Select(h => h.Mod).Distinct().ToList();

            if (mods.Count == 1)
                return mods[0];

            InstalledMod best = mods[0];

            foreach (InstalledMod m in mods)
                if (CompareVersion(m.Version, best.Version) > 0)
                    best = m;

            note = "Same type also in: " + string.Join(", ", mods.Where(m => m != best).Select(m => m.Folder + " " + m.Version).ToArray())
                + " (kept the highest version)";
            return best;
        }

        // Compare deux numeros de version "2.9.14.207" ; texte non numerique = tres bas
        public static int CompareVersion(string a, string b)
        {
            int[] x = Numbers(a);
            int[] y = Numbers(b);

            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                int p = i < x.Length ? x[i] : 0;
                int q = i < y.Length ? y[i] : 0;

                if (p != q)
                    return p < q ? -1 : 1;
            }

            return 0;
        }

        private static int[] Numbers(string text)
        {
            var list = new List<int>();

            foreach (Match m in Regex.Matches(text ?? "", "[0-9]+"))
            {
                int n;
                list.Add(int.TryParse(m.Value, out n) ? n : 0);
            }

            return list.ToArray();
        }

        // ------------------------------------------------------------------
        //  Lecture d'un .lua
        // ------------------------------------------------------------------
        private static LuaFile ReadLua(string path, bool keepText)
        {
            try
            {
                var info = new FileInfo(path);
                LuaFile lf;

                if (_files.TryGetValue(path, out lf) && lf.Ticks == info.LastWriteTimeUtc.Ticks && lf.Length == info.Length && (!keepText || lf.Text != ""))
                    return lf;

                lf = new LuaFile { Ticks = info.LastWriteTimeUtc.Ticks, Length = info.Length };

                if (info.Length <= MaxLuaBytes)
                {
                    string text = StripComments(File.ReadAllText(path, Encoding.UTF8));

                    if (text.IndexOf("Name", StringComparison.Ordinal) >= 0)
                        foreach (Match m in NameRx.Matches(text))
                        {
                            string name = Pick(m);

                            if (name != "")
                                lf.Names.Add(name);
                        }

                    if (text.IndexOf("DisplayName", StringComparison.Ordinal) >= 0)
                        lf.Tag = Pick(TagRx.Match(text)).ToUpper();

                    foreach (Match m in FlyableRx.Matches(text))
                    {
                        string name = Pick(m);

                        if (name != "")
                            lf.Flyable.Add(name);
                    }

                    foreach (Match m in DofileRx.Matches(text))
                        lf.Dofiles.Add(Pick(m));

                    if (keepText)
                        lf.Text = text == "" ? " " : text;
                }

                _files[path] = lf;
                return lf;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("InstalledMods | .lua illisible : " + path + " : " + ex.Message);
                return null;
            }
        }

        // Tous les .lua d'un mod, sans les dossiers lourds qui ne contiennent pas de definition d'avion
        private static void ListLua(string dir, List<string> files)
        {
            try
            {
                files.AddRange(Directory.EnumerateFiles(dir, "*.lua"));

                foreach (string sub in Directory.EnumerateDirectories(dir))
                {
                    string name = Path.GetFileName(sub);

                    if (!SkippedFolders.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase)))
                        ListLua(sub, files);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("InstalledMods | dossier non lu : " + dir + " : " + ex.Message);
            }
        }

        private static string Relative(string dir, string file)
        {
            return file.StartsWith(dir, StringComparison.OrdinalIgnoreCase) ? file.Substring(dir.Length).TrimStart('\\', '/') : file;
        }

        // Retire les commentaires Lua : -- ligne, --[[ bloc ]] , --[==[ bloc ]==] (les textes entre guillemets sont respectes)
        internal static string StripComments(string text)
        {
            var sb = new StringBuilder(text.Length);
            int i = 0;

            while (i < text.Length)
            {
                char c = text[i];

                if (c == '"' || c == '\'')
                {
                    int j = i + 1;

                    while (j < text.Length && text[j] != c && text[j] != '\n')
                        j += text[j] == '\\' ? 2 : 1;

                    j = Math.Min(j + 1, text.Length);
                    sb.Append(text, i, j - i);
                    i = j;
                }
                else if (c == '-' && i + 1 < text.Length && text[i + 1] == '-')
                {
                    int level;
                    int open = BlockOpen(text, i + 2, out level);

                    if (open > 0)
                    {
                        string close = "]" + new string('=', level) + "]";
                        int end = text.IndexOf(close, open, StringComparison.Ordinal);
                        i = end < 0 ? text.Length : end + close.Length;
                    }
                    else
                    {
                        int end = text.IndexOf('\n', i);
                        i = end < 0 ? text.Length : end;       // le saut de ligne est garde
                    }
                }
                else
                {
                    sb.Append(c);
                    i++;
                }
            }

            return sb.ToString();
        }

        // "[[" ou "[==[" a la position donnee : renvoie la position apres l'ouverture, ou -1
        private static int BlockOpen(string text, int at, out int level)
        {
            level = 0;

            if (at >= text.Length || text[at] != '[')
                return -1;

            int j = at + 1;

            while (j < text.Length && text[j] == '=')
            {
                level++;
                j++;
            }

            return j < text.Length && text[j] == '[' ? j + 1 : -1;
        }
    }
}
