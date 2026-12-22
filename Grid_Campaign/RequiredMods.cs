// Fichier : RequiredMods.cs
// But : les mods dont une campagne a besoin (aeronefs, vehicules, bateaux...) et leur lien de telechargement.
//   - mods tech (bateaux, vehicules...) : ["requiredModules"] dans Init\base_mission.miz (fichier "mission")
//     et dans les .stm (Templates\ et Init\Wargame\), relie au declare_plugin des mods de Saved Games\DCS\Mods (InstalledMods.cs)
//   - aeronefs : les "type" de Init\oob_air_init.lua, relies au Name (ou make_flyable) des mods de Mods\aircraft
//   - un type de l'OOB sans mod installe est un avion officiel DCS : il n'a pas de ligne
//   - une ligne = un mod ; si le meme mod est cite par plusieurs sources, les sources s'ajoutent
//   - l'auteur est prerempli avec developerName de entry.lua (InstalledMods.cs) ; ce que le CampaignMaker saisit passe avant ;
//     l'auteur d'un pack vide = les auteurs de ses mods
//   - le CampaignMaker saisit auteur, lien et notes dans l'onglet Export Check ; il peut aussi ajouter une ligne a la main
//   - la liste (saisie comprise) est rangee dans Doc\Required_mods.tsv de la campagne : elle voyage avec la campagne
//     (ecrite en entier a chaque export). Chez le joueur, une ligne dont un type est dans l'OOB est demandee,
//     meme si son mod n'est pas installe : c'est comme ca que l'onglet Downloads sait ce qui manque.
//   - aucun scan de droits : tous les mods sont consideres comme "redistribution interdite" (jamais mis dans l'export)
//   - Build() ne leve jamais d'erreur : un fichier illisible est note dans Problems et on continue
//   - packs : plusieurs mods qui se telechargent ensemble (un seul lien). Un pack est propose d'apres le debut du nom
//     du dossier ("[VWV] EC-121" -> "[VWV]", "vwv_MiG-21PFM" -> "vwv", majuscules gardees) ; le CampaignMaker le
//     confirme ("Confirm pack") ou le refuse ("Not a pack"). Les packs sont ranges dans le meme fichier (lignes "@pack").

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Une ligne de la liste : un mod
    internal class RequiredModLine
    {
        public string Module = "";      // nom du dossier du mod (ou nom ecrit par DCS si le mod n'est pas installe ici)
        public string Author = "";
        public string Link = "";        // un ou plusieurs liens, comme pour les livrees
        public string Notes = "";
        public bool Manual;             // ligne ajoutee a la main
        public List<string> Types = new List<string>();     // types d'aeronef de l'OOB fournis par ce mod
        public string PluginId = "";    // identifiant du plugin (declare_plugin) : sert a verifier la presence chez le joueur
        public string Pack = "";        // nom du pack confirme ; "-" = sorti d'un pack a la main (seul, plus jamais propose)

        // non enregistre
        public List<string> Sources = new List<string>();   // fichiers de la campagne qui demandent ce mod (chemins relatifs)
        public bool Installed;                              // trouve dans Mods\aircraft ou Mods\tech de ce PC
        public string Info = "";                            // infobulle : dossier, version, fichier ou le type a ete trouve...
        public bool Aircraft;                               // mod de Mods\aircraft (affiche en premier)
        public string Suggested = "";                       // pack propose (pas encore confirme), calcule par ApplyPacks
        public List<string> Squads = new List<string>();    // escadrons de l'OOB qui volent sur ce mod : "Blue - 602nd FS (vwv_a1_skyraider)"

        public bool Required { get { return Sources.Count > 0; } }
    }

    // Un escadron de Init\oob_air_init.lua
    internal class OobSquad
    {
        public string Side = "";        // "Blue" ou "Red"
        public string Name = "";
        public string Type = "";
    }

    // Un pack : plusieurs mods, un seul lien de telechargement
    internal class RequiredModPack
    {
        public string Name = "";        // "[VWV]", "vwv", "VSN"... (majuscules gardees)
        public string Author = "";
        public string Link = "";
        public string Notes = "";
        public bool Confirmed = true;   // false = "Not a pack" : la proposition est refusee, les mods restent seuls
    }

    internal class RequiredModsInfo
    {
        public List<RequiredModLine> Lines = new List<RequiredModLine>();
        public List<RequiredModPack> Packs = new List<RequiredModPack>();
        public List<string> Problems = new List<string>();      // fichiers qu'on n'a pas pu lire
    }

    internal static class RequiredMods
    {
        public const string FileName = "Required_mods.tsv";

        private const string MizName = "base_mission.miz";
        private const string KeyText = "[\"requiredModules\"]";
        private const long MaxEntryBytes = 200L * 1024 * 1024;      // une entree du .miz plus grosse n'est pas lue

        // Toutes les valeurs texte du bloc : = "nom"
        private static readonly Regex StringValue = new Regex("=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

        // ["type"] = "A-10C"   ou   type = "A-10C"
        private static readonly Regex TypeRx = new Regex("(?:\\[\\s*\"type\"\\s*\\]|(?<![A-Za-z0-9_.\"])type)\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.Compiled);

        // Ce qui a deja ete lu : un fichier inchange n'est pas relu
        private class Stamp
        {
            public long Ticks;
            public long Length;
            public List<string> Modules;
        }

        private static readonly Dictionary<string, Stamp> _cache = new Dictionary<string, Stamp>(StringComparer.OrdinalIgnoreCase);

        public static string FilePath(string campaignsRoot, string nameCamp)
        {
            return Path.Combine(campaignsRoot, nameCamp, "Doc", FileName);
        }

        // Liste complete : ce que la campagne demande + ce que le CampaignMaker a saisi
        public static RequiredModsInfo Build(string campaignsRoot, string nameCamp, string savedGames)
        {
            var info = new RequiredModsInfo();

            try
            {
                string campaignPath = Path.Combine(campaignsRoot, nameCamp);

                // 1. ce que DCS demande : nom -> fichiers qui le demandent
                var asked = new List<KeyValuePair<string, List<string>>>();

                foreach (string file in FilesToRead(campaignPath))
                {
                    string source = file.Substring(campaignPath.Length).TrimStart('\\', '/');

                    foreach (string name in ModulesOf(file, source, info.Problems))
                    {
                        KeyValuePair<string, List<string>> one = asked.FirstOrDefault(a => Same(a.Key, name));

                        if (one.Value == null)
                            asked.Add(one = new KeyValuePair<string, List<string>>(name, new List<string>()));

                        one.Value.Add(source);
                    }
                }

                // 2. les types d'aeronef de l'OOB et les mods installes
                List<OobSquad> squads;
                List<string> types = TypesInOob(campaignPath, info.Problems, out squads);
                List<InstalledMod> installed = InstalledMods.Scan(savedGames).Where(m => m.Installed).ToList();
                List<AircraftHit> hits = InstalledMods.FindAircraft(installed, types);

                //// LOG de diagnostic : ce qui a ete scanne et ce qui a ete relie (a retirer quand tout marche)
                //var lg = new StringBuilder("RequiredMods | " + nameCamp + " | Saved Games = " + savedGames);
                //foreach (InstalledMod m in InstalledMods.Scan(savedGames))
                //    lg.Append("\r\n    scan " + (m.Aircraft ? "aircraft" : "tech    ") + " | folder=" + m.Folder + " | id=" + m.PluginId
                //        + " | installed=" + m.Installed + " | version=" + m.Version);
                //lg.Append("\r\n    OOB types : " + string.Join(", ", types.ToArray()));
                //foreach (string t in types)
                //    lg.Append("\r\n    type " + t + " -> " + (hits.Any(h => Same(h.Type, t)) ? string.Join(" ; ", hits.Where(h => Same(h.Type, t)).Select(h => h.Mod.Folder + " (" + h.Where + ")").ToArray()) : "no mod (official aircraft?)"));
                //foreach (KeyValuePair<string, List<string>> a in asked)
                //    lg.Append("\r\n    asked " + a.Key + " -> " + (installed.Any(m => Same(m.PluginId, a.Key)) ? string.Join(" ; ", installed.Where(m => Same(m.PluginId, a.Key)).Select(m => m.Folder).ToArray()) : "NO installed mod has this plugin id"));
                //FormUtils.LogRegister(lg.ToString());

                var lines = new List<RequiredModLine>();
                var byMod = new Dictionary<InstalledMod, RequiredModLine>();
                var details = new Dictionary<RequiredModLine, List<string>>();

                Func<InstalledMod, RequiredModLine> lineOf = mod =>
                {
                    RequiredModLine l;

                    if (!byMod.TryGetValue(mod, out l))
                    {
                        l = new RequiredModLine { Module = mod.Folder, PluginId = mod.PluginId, Installed = true, Aircraft = mod.Aircraft, Author = mod.Developer };
                        byMod[mod] = l;
                        details[l] = new List<string>();
                        lines.Add(l);
                    }

                    return l;
                };

                // aeronefs : un type de l'OOB trouve dans un mod installe
                foreach (string type in types)
                {
                    List<AircraftHit> forType = hits.Where(h => Same(h.Type, type)).ToList();

                    if (forType.Count == 0)
                        continue;                       // avion officiel (ou mod absent de ce PC) : pas de ligne

                    string note;
                    InstalledMod mod = InstalledMods.Pick(forType, out note);
                    RequiredModLine line = lineOf(mod);

                    if (!line.Types.Contains(type, StringComparer.OrdinalIgnoreCase))
                        line.Types.Add(type);

                    if (!line.Sources.Contains(OobSource))
                        line.Sources.Add(OobSource);

                    foreach (OobSquad sq in squads.Where(q => Same(q.Type, type)))
                        line.Squads.Add(sq.Side + " - " + sq.Name + " (" + sq.Type + ")");

                    details[line].Add(type + " : found in " + forType.First(h => h.Mod == mod).Where);

                    if (note != "")
                        details[line].Add(note);
                }

                // requiredModules : identifiant de plugin (mod tech ou aeronef)
                foreach (KeyValuePair<string, List<string>> a in asked)
                {
                    InstalledMod mod = installed
                        .Where(m => Same(m.PluginId, a.Key))
                        .OrderByDescending(m => m.Version, new VersionComparer())
                        .FirstOrDefault();

                    RequiredModLine line;

                    if (mod != null)
                    {
                        line = lineOf(mod);
                        List<InstalledMod> others = installed.Where(m => m != mod && Same(m.PluginId, a.Key)).ToList();

                        if (others.Count > 0)
                            details[line].Add("Same plugin also in: " + string.Join(", ", others.Select(m => m.Folder + " " + m.Version).ToArray()) + " (kept the highest version)");
                    }
                    else
                    {
                        line = new RequiredModLine { Module = a.Key, PluginId = a.Key };      // pas installe sur ce PC
                        lines.Add(line);
                        details[line] = new List<string>();
                    }

                    foreach (string source in a.Value)
                        if (!line.Sources.Contains(source, StringComparer.OrdinalIgnoreCase))
                            line.Sources.Add(source);
                }

                // 3. la saisie du CampaignMaker (et, chez le joueur, la liste complete ecrite par l'export)
                var taken = new HashSet<RequiredModLine>();

                // mod absent de ce PC mais dont un type est dans l'OOB : il est demande (chez le joueur : pas encore installe)
                Action<RequiredModLine, List<string>> askedByOob = (l, wantedTypes) =>
                {
                    List<string> wanted = wantedTypes.Where(t => types.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();

                    if (wanted.Count == 0)
                        return;

                    l.Aircraft = true;

                    if (!l.Sources.Contains(OobSource))
                        l.Sources.Add(OobSource);

                    foreach (OobSquad sq in squads.Where(q => wanted.Contains(q.Type, StringComparer.OrdinalIgnoreCase)))
                    {
                        string text = sq.Side + " - " + sq.Name + " (" + sq.Type + ")";

                        if (!l.Squads.Contains(text))
                            l.Squads.Add(text);
                    }
                };

                foreach (RequiredModLine saved in Load(campaignsRoot, nameCamp, info.Packs, info.Problems))
                {
                    RequiredModLine line = lines.FirstOrDefault(l => !taken.Contains(l) && (Same(l.Module, saved.Module)
                        || (saved.PluginId != "" && Same(l.PluginId, saved.PluginId))
                        || saved.Types.Any(t => l.Types.Contains(t, StringComparer.OrdinalIgnoreCase))));

                    if (line == null)
                    {
                        askedByOob(saved, saved.Types);
                        lines.Add(saved);                // sinon : ligne a la main, ou mod que la campagne ne demande plus
                        details[saved] = new List<string>();
                        continue;
                    }

                    taken.Add(line);

                    // mod demande par un fichier mais absent de ce PC : on reprend le nom du dossier et les types de la liste
                    if (!line.Installed)
                    {
                        line.Module = saved.Module;

                        foreach (string t in saved.Types.Where(t => !line.Types.Contains(t, StringComparer.OrdinalIgnoreCase)))
                            line.Types.Add(t);

                        askedByOob(line, line.Types);
                    }

                    if (saved.Author != "")
                        line.Author = saved.Author;         // la saisie passe avant l'auteur lu dans entry.lua
                    line.Link = saved.Link;
                    line.Notes = saved.Notes;
                    line.Pack = saved.Pack;
                }

                foreach (RequiredModLine l in lines)
                    l.Info = InfoText(l, byMod.FirstOrDefault(p => p.Value == l).Key, details[l]);

                // les aeronefs d'abord, puis le reste
                info.Lines = lines.OrderBy(l => l.Aircraft ? 0 : 1).ThenBy(l => l.Module, StringComparer.OrdinalIgnoreCase).ToList();
                ApplyPacks(info.Lines, info.Packs);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RequiredMods | " + nameCamp + " : " + ex);
                info.Problems.Add(nameCamp);
            }

            return info;
        }

        private const string OobSource = "Init\\oob_air_init.lua";

        private static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        private class VersionComparer : IComparer<string>
        {
            public int Compare(string a, string b)
            {
                return InstalledMods.CompareVersion(a, b);
            }
        }

        // Infobulle du nom : d'ou vient la ligne
        private static string InfoText(RequiredModLine l, InstalledMod mod, List<string> details)
        {
            var parts = new List<string>();

            if (mod != null)
            {
                parts.Add("Folder: " + (mod.Aircraft ? "Mods\\aircraft\\" : "Mods\\tech\\") + mod.Folder);
                parts.Add("Plugin id: " + mod.PluginId + (mod.Version != "" ? "   Version: " + mod.Version : ""));

                if (mod.Developer != "")
                    parts.Add("Developer: " + mod.Developer);
            }
            else if (l.Required)
            {
                parts.Add("Not installed on this PC." + (l.PluginId != "" ? " Plugin id: " + l.PluginId : ""));
            }

            if (l.Types.Count > 0)
                parts.Add("Aircraft types of the campaign: " + string.Join(", ", l.Types.ToArray()));

            parts.AddRange(details);
            return string.Join("\r\n", parts.ToArray());
        }

        // Les "type" de Init\oob_air_init.lua (types d'aeronef de la campagne) et les escadrons (camp, nom, type).
        // Escadron = table de niveau 2 sous ["blue"] / ["red"]. Si la forme du fichier n'est pas reconnue,
        // on garde au moins les types (lecture de tous les ["type"] = "...").
        private static List<string> TypesInOob(string campaignPath, List<string> problems, out List<OobSquad> squads)
        {
            var result = new List<string>();
            squads = new List<OobSquad>();
            string path = Path.Combine(campaignPath, "Init", "oob_air_init.lua");

            try
            {
                if (!File.Exists(path))
                    return result;

                string text = InstalledMods.StripComments(File.ReadAllText(path, Encoding.UTF8));
                squads = ReadSquads(text);

                IEnumerable<string> found = squads.Count > 0
                    ? squads.Select(q => q.Type)
                    : TypeRx.Matches(text).Cast<Match>().Select(m => m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\"));

                foreach (string t in found)
                {
                    string type = (t ?? "").Trim();

                    if (type != "" && !result.Contains(type, StringComparer.OrdinalIgnoreCase))
                        result.Add(type);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RequiredMods | oob_air_init illisible : " + path + " : " + ex.Message);
                problems.Add(OobSource);
            }

            return result;
        }

        // Une table { } du texte : position et profondeur
        private class LuaBlock
        {
            public int Open;
            public int Close = -1;
            public int Depth;               // nombre de tables ouvertes avant elle
            public LuaBlock Parent;
        }

        private static readonly Regex KeyBefore = new Regex("(?:\\[\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*\\]|([A-Za-z_]\\w*))\\s*=\\s*$", RegexOptions.Compiled);

        // Les escadrons : le texte doit deja etre sans commentaires
        internal static List<OobSquad> ReadSquads(string text)
        {
            var blocks = new List<LuaBlock>();
            var stack = new Stack<LuaBlock>();

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];

                if (c == '"' || c == '\'')
                {
                    int j = i + 1;

                    while (j < text.Length && text[j] != c && text[j] != '\n')
                        j += text[j] == '\\' ? 2 : 1;

                    i = Math.Min(j, text.Length - 1);
                    continue;
                }

                if (c == '{')
                {
                    var b = new LuaBlock { Open = i, Depth = stack.Count, Parent = stack.Count > 0 ? stack.Peek() : null };
                    blocks.Add(b);
                    stack.Push(b);
                }
                else if (c == '}' && stack.Count > 0)
                {
                    stack.Pop().Close = i;
                }
            }

            var list = new List<OobSquad>();

            foreach (LuaBlock side in blocks.Where(b => b.Depth == 1 && b.Close > b.Open))
            {
                string key = KeyOf(text, side.Open);
                string sideName = Same(key, "blue") ? "Blue" : Same(key, "red") ? "Red" : "";

                if (sideName == "")
                    continue;

                foreach (LuaBlock sq in blocks.Where(b => b.Parent == side && b.Close > b.Open))
                {
                    // le niveau direct de l'escadron : on efface ses tables imbriquees (tasks, liveries...)
                    var direct = new StringBuilder(text.Substring(sq.Open + 1, sq.Close - sq.Open - 1));

                    foreach (LuaBlock child in blocks.Where(b => b.Parent == sq && b.Close > b.Open))
                        for (int k = child.Open; k <= child.Close; k++)
                            direct[k - sq.Open - 1] = ' ';

                    string inner = direct.ToString();
                    string type = Field(inner, "type");

                    if (type != "")
                        list.Add(new OobSquad { Side = sideName, Name = Field(inner, "name"), Type = type });
                }
            }

            return list;
        }

        private static string KeyOf(string text, int open)
        {
            int start = Math.Max(0, open - 200);
            Match m = KeyBefore.Match(text.Substring(start, open - start));

            if (!m.Success)
                return "";

            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        // ["name"] = "x"   ou   name = "x"
        private static string Field(string inner, string name)
        {
            Match m = Regex.Match(inner, "(?:\\[\\s*\"" + name + "\"\\s*\\]|(?<![A-Za-z0-9_.\"])" + name + ")\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim() : "";
        }

        // "OOB aircraft + base mission", "3 templates"
        public static string SourceText(RequiredModLine line)
        {
            int miz = line.Sources.Count(s => s.EndsWith(".miz", StringComparison.OrdinalIgnoreCase));
            int oob = line.Sources.Count(s => s.EndsWith(".lua", StringComparison.OrdinalIgnoreCase));
            int stm = line.Sources.Count - miz - oob;
            var parts = new List<string>();

            if (oob > 0)
                parts.Add("OOB aircraft");

            if (miz > 0)
                parts.Add("base mission");

            if (stm == 1)
                parts.Add("1 template");
            else if (stm > 1)
                parts.Add(stm + " templates");

            return string.Join(" + ", parts);
        }

        // Pourquoi le mod est dans la liste, en court : "OOB Blue: 602nd FS, 603rd FS + Template: Cai_Rong_Harbor_Defenses"
        public static string WhyText(List<string> sources, List<string> squads)
        {
            var parts = new List<string>();
            List<string> sides = squads.Select(q => q.Split(new[] { " - " }, StringSplitOptions.None)[0]).Distinct().OrderBy(x => x).ToList();

            if (squads.Count > 0)
            {
                string side = sides.Count == 1 ? sides[0] : string.Join(" + ", sides.ToArray());

                if (squads.Count <= 2 && sides.Count == 1)
                    parts.Add("OOB " + side + ": " + string.Join(", ", squads.Select(SquadName).ToArray()));
                else
                    parts.Add("OOB " + side + " (" + squads.Count + " squadrons)");
            }
            else if (sources.Any(s => s.EndsWith(".lua", StringComparison.OrdinalIgnoreCase)))
            {
                parts.Add("OOB aircraft");
            }

            if (sources.Any(s => s.EndsWith(".miz", StringComparison.OrdinalIgnoreCase)))
                parts.Add("Base mission");

            List<string> stm = sources.Where(s => s.EndsWith(".stm", StringComparison.OrdinalIgnoreCase)).ToList();

            if (stm.Count == 1)
                parts.Add("Template: " + Path.GetFileNameWithoutExtension(stm[0]));
            else if (stm.Count > 1)
                parts.Add(stm.Count + " templates");

            return string.Join(" + ", parts.ToArray());
        }

        // "Blue - 602nd FS (vwv_a1_skyraider)" -> "602nd FS"
        private static string SquadName(string squad)
        {
            int dash = squad.IndexOf(" - ", StringComparison.Ordinal);
            int par = squad.LastIndexOf(" (", StringComparison.Ordinal);
            string n = dash >= 0 && par > dash ? squad.Substring(dash + 3, par - dash - 3) : squad;
            return n == "" ? "(no name)" : n;
        }

        // Pourquoi le mod est dans la liste, en entier (infobulle) : chaque escadron, chaque fichier
        public static string WhyTip(List<string> sources, List<string> squads)
        {
            var sb = new StringBuilder();

            if (squads.Count > 0)
            {
                sb.Append("Squadrons of the OOB (" + OobSource + "):");

                foreach (string q in squads.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    sb.Append("\r\n   ").Append(q);
            }

            List<string> files = sources.Where(s => !s.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => s.EndsWith(".miz", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();

            if (files.Count > 0)
            {
                if (sb.Length > 0)
                    sb.Append("\r\n\r\n");

                sb.Append("Asked by these campaign files (\"requiredModules\"):");

                foreach (string f in files)
                    sb.Append("\r\n   ").Append(f);
            }

            return sb.ToString();
        }

        // ------------------------------------------------------------------
        //  Packs
        // ------------------------------------------------------------------

        // Debut du nom qui propose un pack : "[VWV] EC-121" -> "[VWV]", "vwv_MiG-21PFM" -> "vwv", "VSN_F4" -> "VSN"
        // (majuscules et minuscules gardees telles quelles). "" si rien.
        public static string Prefix(string module)
        {
            string m = (module ?? "").Trim();

            if (m.StartsWith("["))
            {
                int close = m.IndexOf("] ", StringComparison.Ordinal);

                if (close > 1)
                    return m.Substring(0, close + 1);
            }

            int under = m.IndexOf('_');
            return under > 0 ? m.Substring(0, under) : "";
        }

        public static RequiredModPack FindPack(List<RequiredModPack> packs, string name)
        {
            return packs.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
        }

        // Le pack confirme de la ligne (null si elle est seule)
        public static RequiredModPack PackOf(RequiredModLine line, List<RequiredModPack> packs)
        {
            if (line.Pack == "" || line.Pack == "-")
                return null;

            RequiredModPack p = FindPack(packs, line.Pack);
            return p != null && p.Confirmed ? p : null;
        }

        // Le lien qui compte : celui du pack si la ligne est dans un pack confirme
        public static string LinkOf(RequiredModLine line, List<RequiredModPack> packs)
        {
            RequiredModPack p = PackOf(line, packs);
            return ((p != null ? p.Link : line.Link) ?? "").Trim();
        }

        // A appeler apres chaque changement :
        //   - une ligne seule dont le debut du nom est un pack confirme entre dans ce pack
        //   - une ligne dont le pack n'existe plus redevient seule
        //   - les lignes seules (au moins 2) qui ont le meme debut de nom recoivent une proposition de pack
        public static void ApplyPacks(List<RequiredModLine> lines, List<RequiredModPack> packs)
        {
            foreach (RequiredModLine l in lines)
            {
                l.Suggested = "";

                if (l.Pack != "" && l.Pack != "-")
                {
                    RequiredModPack p = FindPack(packs, l.Pack);

                    if (p == null || !p.Confirmed)
                        l.Pack = "";
                }

                if (l.Pack == "")
                {
                    RequiredModPack p = FindPack(packs, Prefix(l.Module));

                    if (p != null && p.Confirmed)
                        l.Pack = p.Name;
                }
            }

            foreach (IGrouping<string, RequiredModLine> g in lines.Where(l => l.Pack == "" && Prefix(l.Module) != "")
                         .GroupBy(l => Prefix(l.Module), StringComparer.Ordinal))
            {
                if (g.Count() < 2 || FindPack(packs, g.Key) != null)
                    continue;           // un seul mod, ou proposition deja refusee

                foreach (RequiredModLine l in g)
                    l.Suggested = g.Key;
            }

            // pack sans auteur : les auteurs de ses mods (sans doublon, les plus frequents d'abord)
            foreach (RequiredModPack p in packs.Where(p => p.Confirmed && Clean(p.Author) == ""))
                p.Author = PackAuthors(lines.Where(l => l.Pack == p.Name));

            packs.RemoveAll(p => p.Confirmed && !lines.Any(l => l.Pack == p.Name) && Clean(p.Link) == "" && Clean(p.Author) == "" && Clean(p.Notes) == "");
        }

        // "TeTeT, Hawkeye60, Odyseus" : les noms des auteurs des mods, une seule fois chacun (casse ignoree)
        public static string PackAuthors(IEnumerable<RequiredModLine> members)
        {
            var count = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var order = new List<string>();

            foreach (RequiredModLine l in members)
            {
                foreach (string part in Clean(l.Author).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    string name = part.Trim();

                    if (name == "" || name == "-")
                        continue;

                    if (!count.ContainsKey(name))
                    {
                        count[name] = 0;
                        order.Add(name);
                    }

                    count[name]++;
                }
            }

            return string.Join(", ", order.Select((n, i) => new { n, i }).OrderByDescending(x => count[x.n]).ThenBy(x => x.i).Select(x => x.n).ToArray());
        }

        // ------------------------------------------------------------------
        //  Lecture des fichiers de la campagne
        // ------------------------------------------------------------------
        private static List<string> FilesToRead(string campaignPath)
        {
            var files = new List<string>();

            string miz = Path.Combine(campaignPath, "Init", MizName);
            if (File.Exists(miz))
                files.Add(miz);

            foreach (string folder in new[] { Path.Combine(campaignPath, "Templates"), Path.Combine(campaignPath, "Init", "Wargame") })
            {
                try
                {
                    if (Directory.Exists(folder))
                        files.AddRange(Directory.EnumerateFiles(folder, "*.stm", SearchOption.AllDirectories));
                }
                catch (Exception ex)       // chemin trop long, dossier verrouille...
                {
                    FormUtils.LogRegister("RequiredMods | dossier non lu : " + folder + " : " + ex.Message);
                }
            }

            return files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Les modules demandes par un fichier (.miz ou .stm), avec cache
        private static List<string> ModulesOf(string file, string source, List<string> problems)
        {
            try
            {
                var info = new FileInfo(file);
                Stamp stamp;

                lock (_cache)
                {
                    if (_cache.TryGetValue(file, out stamp) && stamp.Ticks == info.LastWriteTimeUtc.Ticks && stamp.Length == info.Length)
                        return stamp.Modules;
                }

                List<string> modules = file.EndsWith(".miz", StringComparison.OrdinalIgnoreCase)
                    ? ReadMiz(file)
                    : ModulesInText(File.ReadAllText(file, Encoding.UTF8));

                lock (_cache)
                    _cache[file] = new Stamp { Ticks = info.LastWriteTimeUtc.Ticks, Length = info.Length, Modules = modules };

                return modules;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RequiredMods | fichier illisible : " + file + " : " + ex.Message);
                problems.Add(source);
                return new List<string>();
            }
        }

        // Dans un .miz : le fichier "mission" et les .lua de la racine (jamais les sous-dossiers : l10n, textures...)
        private static List<string> ReadMiz(string path)
        {
            var result = new List<string>();

            using (ZipArchive zip = ZipFile.OpenRead(path))
            {
                foreach (ZipArchiveEntry entry in zip.Entries)
                {
                    if (entry.FullName.IndexOf('/') >= 0 || entry.FullName.IndexOf('\\') >= 0 || entry.Length > MaxEntryBytes)
                        continue;

                    if (entry.Name != "mission" && !entry.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string text;
                    using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                        text = reader.ReadToEnd();

                    result.AddRange(ModulesInText(text));
                }
            }

            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Les noms du bloc ["requiredModules"] = { ... }. Le bloc ne contient que des textes : il se termine au premier "}".
        internal static List<string> ModulesInText(string text)
        {
            var result = new List<string>();
            int at = text.IndexOf(KeyText, StringComparison.Ordinal);

            while (at >= 0)
            {
                int open = text.IndexOf('{', at);
                int close = open < 0 ? -1 : text.IndexOf('}', open);

                if (close < 0)
                    break;

                foreach (Match m in StringValue.Matches(text.Substring(open, close - open)))
                {
                    string name = m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim();

                    if (name != "" && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
                        result.Add(name);
                }

                at = text.IndexOf(KeyText, close, StringComparison.Ordinal);
            }

            return result;
        }

        // ------------------------------------------------------------------
        //  Fichier Doc\Required_mods.tsv
        // ------------------------------------------------------------------
        private static List<RequiredModLine> Load(string campaignsRoot, string nameCamp, List<RequiredModPack> packs, List<string> problems)
        {
            var list = new List<RequiredModLine>();
            string path = FilePath(campaignsRoot, nameCamp);

            if (!File.Exists(path))
                return list;

            try
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    if (line.StartsWith("#") || line.Trim() == "")
                        continue;

                    string[] c = line.Split('\t');
                    string module = c[0].Trim();

                    // un pack : @pack  nom  auteur  lien  notes  pack / not a pack
                    if (module == PackMark)
                    {
                        string name = Cell(c, 1);

                        if (name != "" && name != "-" && FindPack(packs, name) == null)
                            packs.Add(new RequiredModPack { Name = name, Author = Cell(c, 2), Link = Cell(c, 3), Notes = Cell(c, 4), Confirmed = Cell(c, 5) != NotAPack });

                        continue;
                    }

                    if (module == "" || module == "Module" || !seen.Add(module))
                        continue;

                    list.Add(new RequiredModLine
                    {
                        Module = module,
                        Author = Cell(c, 1),
                        Link = Cell(c, 2),
                        Notes = Cell(c, 3),
                        Manual = Cell(c, 4) == "yes",
                        Types = Cell(c, 5).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t != "").ToList(),
                        PluginId = Cell(c, 6),
                        Pack = Cell(c, 7)
                    });
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RequiredMods | " + path + " : " + ex.Message);
                problems.Add(Path.Combine("Doc", FileName));
            }

            return list;
        }

        private static string Cell(string[] cells, int index)
        {
            return index < cells.Length ? cells[index].Trim() : "";
        }

        private const string PackMark = "@pack";
        private const string NotAPack = "not a pack";

        private static string Clean(string text)
        {
            return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        // Liste complete pour le joueur (onglet Downloads) : relue et ecrite a chaque export, Doc part toujours avec la campagne
        public static bool WriteFull(string campaignsRoot, string nameCamp, string savedGames)
        {
            RequiredModsInfo info = Build(campaignsRoot, nameCamp, savedGames);
            return Save(campaignsRoot, nameCamp, info.Lines, info.Packs);
        }

        // Toutes les lignes demandees par la campagne sont gardees (avec types et plugin id : le joueur s'en sert pour
        // savoir ce qui lui manque), plus les lignes a la main et celles qui ont une saisie.
        // Ecriture dans un fichier .tmp puis remplacement : un arret en cours d'ecriture ne laisse pas un fichier a moitie vide.
        public static bool Save(string campaignsRoot, string nameCamp, List<RequiredModLine> lines, List<RequiredModPack> packs)
        {
            string path = FilePath(campaignsRoot, nameCamp);

            try
            {
                List<RequiredModLine> keep = lines
                    .Where(l => Clean(l.Module) != "" && (l.Required || l.Manual || Clean(l.Author) != "" || Clean(l.Link) != "" || Clean(l.Notes) != "" || Clean(l.Pack) != ""))
                    .ToList();

                List<RequiredModPack> keepPacks = (packs ?? new List<RequiredModPack>()).Where(p => Clean(p.Name) != "").ToList();

                if (keep.Count == 0 && keepPacks.Count == 0)
                {
                    if (File.Exists(path))
                        File.Delete(path);      // plus rien a garder : un ancien fichier serait faux

                    return true;
                }

                var sb = new StringBuilder();
                sb.Append("# DCE_Manager - mods needed by this campaign (author and download link). Edited in the Export Check tab.\r\n");
                sb.Append("Module\tAuthor\tLink\tNotes\tManual\tTypes\tPluginId\tPack\r\n");

                foreach (RequiredModLine l in keep)
                {
                    sb.Append(Clean(l.Module)).Append('\t').Append(Clean(l.Author)).Append('\t').Append(Clean(l.Link)).Append('\t')
                      .Append(Clean(l.Notes)).Append('\t').Append(l.Manual ? "yes" : "").Append('\t')
                      .Append(string.Join(";", l.Types.Select(t => Clean(t).Replace(';', ' ')).ToArray())).Append('\t').Append(Clean(l.PluginId))
                      .Append('\t').Append(Clean(l.Pack)).Append("\r\n");
                }

                foreach (RequiredModPack p in keepPacks)
                {
                    sb.Append(PackMark).Append('\t').Append(Clean(p.Name)).Append('\t').Append(Clean(p.Author)).Append('\t').Append(Clean(p.Link))
                      .Append('\t').Append(Clean(p.Notes)).Append('\t').Append(p.Confirmed ? "pack" : NotAPack).Append("\r\n");
                }

                Directory.CreateDirectory(Path.GetDirectoryName(path));

                string temp = path + ".tmp";
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));

                if (File.Exists(path))
                    File.Replace(temp, path, null);
                else
                    File.Move(temp, path);

                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RequiredMods | enregistrement impossible : " + path + " : " + ex.Message);
                return false;
            }
        }
    }
}
