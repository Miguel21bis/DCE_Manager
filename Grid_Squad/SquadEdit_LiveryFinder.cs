// Fichier : SquadEdit_LiveryFinder.cs
// But : lister les livrées (dossiers ou .zip) qui existent sur le disque pour un type d'avion.
// Pourquoi : proposer ces livrées dans la ComboBox de SquadEdit_Form au lieu de les taper à la main.
//
// Deux origines, dans la meme liste :
//   - Official = false : livrees de tiers, dans Saved Games (Liveries\ et Mods\aircraft\*\Liveries\)
//   - Official = true  : livrees du jeu, dans l'installation DCS
//                        (Bazar\Liveries\, CoreMods\aircraft\*\Liveries\ et Mods\aircraft\*\Liveries\)
//
// Une livrée est soit un dossier, soit un fichier .zip (le nom de la livrée = le nom du zip sans ".zip").
//
// Les chemins viennent de ParamConf (configuration active de DCE_Manager) : rien n'est ecrit en dur,
// chaque installation a donc son propre Saved Games et son propre dossier DCS.
//
// Des dossiers peuvent etre ajoutes par type d'avion (onglet Livery/MODEX) : ils sont gardes dans
// livery_folders.tsv, a cote du fichier des licences, et s'ajoutent aux dossiers ci-dessus.
//
// Chaque recherche ecrit son diagnostic dans le log (lignes "LiveryFinder |").

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Une livrée trouvée sur le disque
    internal class LiveryChoice
    {
        // Nom du dossier (ou du zip sans ".zip") = ce qui est écrit dans oob_air (champ livery)
        public string Name { get; set; }

        // Chemin complet du dossier ou du fichier .zip (pour le tooltip et l'export)
        public string Path { get; set; }

        // true = livrée officielle du jeu, false = livrée de tiers (Saved Games)
        public bool Official { get; set; }

        // true = la livrée est un fichier .zip
        public bool IsZip
        {
            get { return LiveryFinder.IsZipPath(Path); }
        }

        public override string ToString()
        {
            return Name;
        }
    }

    // Un dossier d'avion dans lequel on a cherche (affiche dans SquadEdit_Form)
    internal class LiveryFolder
    {
        public string Path = "";
        public int Count;           // nombre de livrees trouvees
        public bool Exists = true;
        public bool Added;          // ajoute a la main par l'utilisateur

        public override string ToString()
        {
            return Path + (Exists ? "  (" + Count + ")" : "  (not found)") + (Added ? "  [added]" : "");
        }
    }

    internal static class LiveryFinder
    {
        // Modules dont le dossier de livrees ne porte pas le nom du type d'avion
        private static readonly Dictionary<string, string> FolderAliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "A-10C_2", "A-10CII" }
        };

        // A changer a chaque envoi de fichier : permet de voir dans le log quelle version tourne vraiment
        public const string BuildTag = "LiveryFinder build 2026-12-14 a";

        // Lit Data_divers (UTIL_Data.lua) dans l'etat Lua deja charge par CampaignLuaLoader,
        // et remplit data.FolderModName (type d'avion -> dossier du module).
        // Appelee depuis CampaignLuaLoader.Load, dans le "using (Lua lua = ...)".
        public static void ReadFolderModName(Lua lua, CampaignLuaData data)
        {
            try
            {
                data.FolderModName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                LuaTable dataDivers = lua["Data_divers"] as LuaTable;

                if (dataDivers == null)
                {
                    FormUtils.LogRegister("LiveryFinder | ReadFolderModName : Data_divers introuvable dans l'etat Lua");
                    return;
                }

                int nbTypes = 0;

                foreach (object typeKey in dataDivers.Keys)
                {
                    nbTypes++;

                    LuaTable entry = dataDivers[typeKey] as LuaTable;
                    if (entry == null)
                        continue;

                    object folder = entry["folderModName"];

                    if (folder != null && !string.IsNullOrWhiteSpace(folder.ToString()))
                        data.FolderModName[typeKey.ToString()] = folder.ToString().Trim();
                }

                FormUtils.LogRegister("LiveryFinder | ReadFolderModName : " + nbTypes + " type(s) dans Data_divers, "
                    + data.FolderModName.Count + " avec folderModName");
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryFinder | ReadFolderModName ERREUR : " + ex.Message);
            }
        }

        // Les dossiers fouilles pour chaque liste renvoyee par Find (oublies avec la liste)
        private static readonly ConditionalWeakTable<List<LiveryChoice>, List<LiveryFolder>> FoldersByList =
            new ConditionalWeakTable<List<LiveryChoice>, List<LiveryFolder>>();

        // Dossiers d'avion fouilles pour obtenir cette liste de livrees
        public static List<LiveryFolder> FoldersOf(List<LiveryChoice> choices)
        {
            List<LiveryFolder> folders;
            return choices != null && FoldersByList.TryGetValue(choices, out folders)
                ? new List<LiveryFolder>(folders) : new List<LiveryFolder>();
        }

        // Liste des livrées disponibles pour un type d'avion (sans doublon, triée par nom)
        public static List<LiveryChoice> Find(string aircraftType, CampaignLuaData luaData)
        {
            var folders = new List<LiveryFolder>();
            var result = new List<LiveryChoice>();
            var log = new StringBuilder();

            log.Append("LiveryFinder | " + BuildTag + " | type = [" + aircraftType + "]");

            if (string.IsNullOrWhiteSpace(aircraftType))
            {
                log.Append("\r\n   type vide : rien a chercher");
                FormUtils.LogRegister(log.ToString());
                return result;
            }

            try
            {
                // Noms de dossier possibles sous "Liveries" : le type lui-même, et le nom du module (ex. Ka-50_3 -> Ka-50)
                List<string> names = GetFolderNames(aircraftType, luaData, log);

                log.Append("\r\n   noms de dossier cherches = " + string.Join(" | ", names));

                // 1) Livrées de tiers : Saved Games
                FindInSavedGames(names, result, log, folders);

                // 2) Livrées officielles : installation DCS
                FindInDcs(names, result, log, folders);

                // 3) Les dossiers ajoutes par l'utilisateur (en dernier : a nom egal, celle que DCS voit gagne)
                FindInAddedFolders(aircraftType, result, log, folders);
            }
            catch (Exception ex)
            {
                // Ne jamais bloquer l'ouverture du form pour une liste de confort
                log.Append("\r\n   ERREUR : " + ex);
            }

            List<LiveryChoice> sorted = result
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            log.Append("\r\n   => " + sorted.Count + " livree(s) ("
                + sorted.Count(c => !c.Official) + " custom, " + sorted.Count(c => c.Official) + " official, "
                + sorted.Count(c => c.IsZip) + " en zip) : "
                + string.Join(" | ", sorted.Take(30).Select(c => c.Name))
                + (sorted.Count > 30 ? " | ..." : ""));

            // Le gros diagnostic n'est ecrit qu'en cas d'erreur ; sinon une seule ligne
            if (log.ToString().Contains("ERREUR"))
                FormUtils.LogRegister(log.ToString());
            else
                FormUtils.LogRegister("LiveryFinder | type = [" + aircraftType + "] : " + sorted.Count + " livree(s)");

            FoldersByList.Add(sorted, folders);

            return sorted;
        }

        // ---------------------------------------------------------------
        //  Dossiers ajoutes par l'utilisateur
        // ---------------------------------------------------------------

        // Nom du dossier que DCS lit sous "Liveries" pour ce type d'avion
        public static string DcsFolder(string aircraftType)
        {
            string alias;
            string type = (aircraftType ?? "").Trim();
            return FolderAliases.TryGetValue(type, out alias) ? alias : type;
        }

        private static string FoldersFile
        {
            get { return System.IO.Path.Combine(System.IO.Path.GetDirectoryName(LiveryLicenses.FilePath), "livery_folders.tsv"); }
        }

        // Une ligne du fichier : configuration <tab> type d'avion <tab> dossier
        private static string FolderLine(string aircraftType, string path)
        {
            return ParamConf.CurrentConfigName + "\t" + (aircraftType ?? "").Trim() + "\t" + path;
        }

        public static List<string> AddedFolders(string aircraftType)
        {
            var list = new List<string>();

            try
            {
                if (!File.Exists(FoldersFile))
                    return list;

                string start = FolderLine(aircraftType, "");

                foreach (string line in File.ReadAllLines(FoldersFile))
                    if (line.StartsWith(start, StringComparison.OrdinalIgnoreCase) && line.Length > start.Length)
                        list.Add(line.Substring(start.Length));
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryFinder | AddedFolders : " + ex.Message);
            }

            return list;
        }

        // add = false : retire le dossier. Renvoie false si le fichier n'a pas pu etre ecrit.
        public static bool SaveAddedFolder(string aircraftType, string path, bool add)
        {
            try
            {
                string wanted = FolderLine(aircraftType, path);

                List<string> lines = File.Exists(FoldersFile) ? File.ReadAllLines(FoldersFile).ToList() : new List<string>();
                lines.RemoveAll(l => string.Equals(l, wanted, StringComparison.OrdinalIgnoreCase));

                if (add)
                    lines.Add(wanted);

                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FoldersFile));
                File.WriteAllLines(FoldersFile, lines);
                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryFinder | SaveAddedFolder : " + ex.Message);
                return false;
            }
        }

        // Remet en ordre le dossier choisi par l'utilisateur. Renvoie "" et un message si on ne peut pas le prendre.
        public static string CheckFolder(string aircraftType, CampaignLuaData luaData, string path, out string error)
        {
            error = "";
            path = CleanPath(path);

            try
            {
                if (!Directory.Exists(path))
                {
                    error = "This folder does not exist:\r\n" + path;
                    return "";
                }

                path = System.IO.Path.GetFullPath(path);

                // le dossier d'UNE livree a ete choisi : on prend le dossier au-dessus
                if (File.Exists(System.IO.Path.Combine(path, "description.lua")))
                    return System.IO.Path.GetDirectoryName(path);

                // un dossier "Liveries" a ete choisi : on prend le dossier de l'avion
                foreach (string name in GetFolderNames(aircraftType, luaData, new StringBuilder()))
                {
                    string inside = System.IO.Path.Combine(path, name);
                    if (Directory.Exists(inside))
                        return inside;
                }

                if (System.IO.Path.GetFileName(path).Equals("Liveries", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Choose the aircraft folder inside \"Liveries\".";
                    return "";
                }

                return path;
            }
            catch (Exception ex)
            {
                error = "This folder cannot be read: " + ex.Message;
                return "";
            }
        }

        // Ce qu'il faut savoir sur un dossier ajoute ("" = rien a signaler)
        public static string FolderWarning(string aircraftType, CampaignLuaData luaData, string path)
        {
            string warning = "";

            if (!IsUnder(path, ParamConf.PATH_SavedGames_DCS) && !IsUnder(path, ParamConf.PATH_DCS_Root))
                warning += "This folder is not in Saved Games or in DCS: DCS will not show these liveries on this PC.\r\n\r\n";

            string folder = System.IO.Path.GetFileName(path);

            if (!GetFolderNames(aircraftType, luaData, new StringBuilder()).Contains(folder, StringComparer.OrdinalIgnoreCase))
                warning += "DCS uses the folder name. \"" + folder + "\" must be the name DCS knows for this aircraft, "
                    + "or exported liveries will not work.";

            return warning.Trim();
        }

        private static bool IsUnder(string path, string root)
        {
            root = CleanPath(root);
            return root != "" && (path + "\\").Replace('/', '\\').StartsWith(root.Replace('/', '\\') + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static void FindInAddedFolders(string aircraftType, List<LiveryChoice> result, StringBuilder log,
            List<LiveryFolder> folders)
        {
            foreach (string path in AddedFolders(aircraftType))
            {
                bool exists = Directory.Exists(path);
                log.Append("\r\n   dossier ajoute [" + path + "] existe = " + exists);

                // dans l'installation DCS = livree du jeu, ailleurs = livree de tiers
                bool official = IsUnder(path, ParamConf.PATH_DCS_Root) && !IsUnder(path, ParamConf.PATH_SavedGames_DCS);
                int count = exists ? AddFolder(path, official, result, log) : 0;

                {
                    folders.RemoveAll(f => string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase));
                    folders.Add(new LiveryFolder { Path = path, Count = count, Exists = exists, Added = true });
                }
            }
        }

        // Ajoute les livrees d'un dossier d'avion, renvoie le nombre de livrees qu'il contient
        private static int AddFolder(string aircraftFolder, bool official, List<LiveryChoice> result, StringBuilder log)
        {
            List<KeyValuePair<string, string>> liveries = ListLiveries(aircraftFolder, !official, log);

            foreach (KeyValuePair<string, string> livery in liveries)
            {
                // Doublon (même nom déjà trouvé) : le premier gagne. Saved Games est lu avant l'installation DCS,
                // comme dans le jeu : une livree de Saved Games prend la place de celle du jeu.
                if (result.Any(c => string.Equals(c.Name, livery.Key, StringComparison.OrdinalIgnoreCase)))
                    continue;

                result.Add(new LiveryChoice { Name = livery.Key, Path = livery.Value, Official = official });
            }

            return liveries.Count;
        }

        // ---------------------------------------------------------------
        //  Dossiers et zip : utilisés aussi par le scan des licences et l'export
        // ---------------------------------------------------------------

        public static bool IsZipPath(string path)
        {
            return path != null && path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        }

        // La livrée est-elle toujours sur ce PC ? (dossier ou zip)
        public static bool PathExists(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return IsZipPath(path) ? (File.Exists(path) || Directory.Exists(path)) : Directory.Exists(path);
        }

        // Toutes les livrées d'un dossier d'avion : les sous-dossiers d'abord, puis les .zip.
        // checkZip = true (Saved Games) : un zip n'est gardé que s'il a un description.lua à sa racine
        // (sinon c'est sans doute un téléchargement pas encore installé).
        public static List<KeyValuePair<string, string>> ListLiveries(string aircraftFolder, bool checkZip, StringBuilder log)
        {
            var list = new List<KeyValuePair<string, string>>();   // Key = nom de la livrée, Value = chemin

            try
            {
                foreach (string dir in Directory.GetDirectories(aircraftFolder))
                    list.Add(new KeyValuePair<string, string>(System.IO.Path.GetFileName(dir), dir));

                foreach (string file in Directory.GetFiles(aircraftFolder, "*.zip"))
                {
                    if (!IsZipPath(file))
                        continue;

                    if (checkZip && !HasDescription(file))
                    {
                        log.Append("\r\n   zip ignore (pas de description.lua a sa racine) : " + file);
                        continue;
                    }

                    list.Add(new KeyValuePair<string, string>(System.IO.Path.GetFileNameWithoutExtension(file), file));
                }
            }
            catch (Exception ex)
            {
                log.Append("\r\n   dossier illisible [" + aircraftFolder + "] : " + ex.Message);
            }

            return list;
        }

        private static bool HasDescription(string zipPath)
        {
            try
            {
                using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                {
                    return zip.Entries.Any(e => e.FullName.Equals("description.lua", StringComparison.OrdinalIgnoreCase));
                }
            }
            catch
            {
                return false;
            }
        }

        // Enlève les espaces, les guillemets éventuels et le \ final d'un chemin saisi à la main
        private static string CleanPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return "";

            return path.Trim().Trim('"').TrimEnd('\\', '/');
        }

        // Type d'avion + nom de dossier du module (si différent), d'après Data_divers déjà chargé
        private static List<string> GetFolderNames(string aircraftType, CampaignLuaData luaData, StringBuilder log)
        {
            string type = aircraftType.Trim();
            var names = new List<string> { type };

            if (DcsFolder(type) != type)
                names.Add(DcsFolder(type));

            if (luaData == null || luaData.FolderModName == null)
            {
                log.Append("\r\n   folderModName : donnees Lua absentes (CampaignLuaData.FolderModName null)");
                return names;
            }

            string module;
            luaData.FolderModName.TryGetValue(type, out module);

            log.Append("\r\n   folderModName du type = [" + module + "] (table de " + luaData.FolderModName.Count + " entree(s))");

            if (!string.IsNullOrWhiteSpace(module) && !names.Contains(module, StringComparer.OrdinalIgnoreCase))
                names.Add(module);

            return names;
        }

        // ---------------------------------------------------------------
        //  Saved Games (livrees de tiers)
        // ---------------------------------------------------------------
        private static void FindInSavedGames(List<string> names, List<LiveryChoice> result, StringBuilder log,
            List<LiveryFolder> folders)
        {
            string savedGames = CleanPath(ParamConf.PATH_SavedGames_DCS);

            log.Append("\r\n   Saved Games (config \"" + ParamConf.CurrentConfigName + "\") = [" + savedGames + "]");

            if (string.IsNullOrEmpty(savedGames))
            {
                log.Append("\r\n   Saved Games vide dans la configuration : aucune livree de tiers cherchee");
                return;
            }

            if (!Directory.Exists(savedGames))
            {
                log.Append("\r\n   ce dossier Saved Games n'existe pas");
                return;
            }

            string main = System.IO.Path.Combine(savedGames, "Liveries");
            bool mainExists = Directory.Exists(main);
            log.Append("\r\n   test [" + main + "] existe = " + mainExists);

            if (mainExists)
                AddFromRoot(main, names, false, result, log, true, folders);

            AddFromModules(System.IO.Path.Combine(savedGames, "Mods", "aircraft"), names, false, result, log, folders);
        }

        // ---------------------------------------------------------------
        //  Installation DCS (livrees officielles)
        // ---------------------------------------------------------------
        private static void FindInDcs(List<string> names, List<LiveryChoice> result, StringBuilder log,
            List<LiveryFolder> folders)
        {
            string dcs = CleanPath(ParamConf.PATH_DCS_Root);

            log.Append("\r\n   DCS (config \"" + ParamConf.CurrentConfigName + "\") = [" + dcs + "]");

            if (string.IsNullOrEmpty(dcs))
            {
                log.Append("\r\n   dossier DCS vide dans la configuration : aucune livree officielle cherchee");
                return;
            }

            if (!Directory.Exists(dcs))
            {
                log.Append("\r\n   ce dossier DCS n'existe pas");
                return;
            }

            // Anciens avions : Bazar\Liveries (absent sur certaines versions de DCS, ce n'est pas une erreur)
            string bazar = System.IO.Path.Combine(dcs, "Bazar", "Liveries");
            bool bazarExists = Directory.Exists(bazar);
            log.Append("\r\n   test [" + bazar + "] existe = " + bazarExists);

            if (bazarExists)
                AddFromRoot(bazar, names, true, result, log, false, folders);

            // Modules (un dossier d'avion peut etre range dans le module d'un autre avion)
            AddFromModules(System.IO.Path.Combine(dcs, "CoreMods", "aircraft"), names, true, result, log, folders);
            AddFromModules(System.IO.Path.Combine(dcs, "Mods", "aircraft"), names, true, result, log, folders);
        }

        // Pour chaque module de "...\aircraft" qui a un dossier Liveries
        private static void AddFromModules(string aircraftRoot, List<string> names, bool official,
            List<LiveryChoice> result, StringBuilder log, List<LiveryFolder> folders)
        {
            bool exists = Directory.Exists(aircraftRoot);
            log.Append("\r\n   test [" + aircraftRoot + "] existe = " + exists);

            if (!exists)
                return;

            string[] modules;
            try
            {
                modules = Directory.GetDirectories(aircraftRoot);
            }
            catch (Exception ex)
            {
                log.Append("\r\n   " + aircraftRoot + " illisible : " + ex.Message);
                return;
            }

            int nbRoots = 0;

            foreach (string module in modules)
            {
                string liveries = System.IO.Path.Combine(module, "Liveries");
                if (!Directory.Exists(liveries))
                    continue;

                nbRoots++;
                AddFromRoot(liveries, names, official, result, log, false, folders);
            }

            log.Append("\r\n   " + modules.Length + " module(s), " + nbRoots + " avec un dossier Liveries");
        }

        // ---------------------------------------------------------------
        //  Dans une racine "Liveries" : cherche le(s) dossier(s) du type, ajoute chaque livree (dossier ou zip)
        // ---------------------------------------------------------------
        private static void AddFromRoot(string root, List<string> names, bool official, List<LiveryChoice> result,
            StringBuilder log, bool logIfEmpty, List<LiveryFolder> folders)
        {
            string[] aircraftFolders;
            try
            {
                aircraftFolders = Directory.GetDirectories(root);
            }
            catch (Exception ex)
            {
                log.Append("\r\n   racine illisible [" + root + "] : " + ex.Message);
                return;
            }

            int before = result.Count;

            foreach (string aircraftFolder in aircraftFolders)
            {
                string folderName = System.IO.Path.GetFileName(aircraftFolder);

                // La casse varie selon les mods (b-52h, F-5E-3...) : comparaison sans casse
                if (!names.Contains(folderName, StringComparer.OrdinalIgnoreCase))
                    continue;

                int count = AddFolder(aircraftFolder, official, result, log);

                folders.Add(new LiveryFolder { Path = aircraftFolder, Count = count });
            }

            int added = result.Count - before;

            if (added > 0 || logIfEmpty)
            {
                log.Append("\r\n   racine [" + root + "] (" + (official ? "official" : "custom") + ") : "
                    + aircraftFolders.Length + " dossier(s) d'avion, " + added + " livree(s) ajoutee(s)");

                // Pour comprendre un echec : les noms de dossiers d'avions presents (30 max)
                if (added == 0)
                {
                    log.Append("\r\n      dossiers presents : "
                        + string.Join(" | ", aircraftFolders.Take(30).Select(f => System.IO.Path.GetFileName(f)))
                        + (aircraftFolders.Length > 30 ? " | ..." : ""));
                }
            }
        }
    }
}
