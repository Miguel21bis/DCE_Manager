// Fichier : DownloadsDatabase.cs
// But : les "bases de donnees" de liens de telechargement et d'auteurs, qui s'enrichissent sans rien ecraser.
//   - livrees : la base est le fichier de l'onglet Liveries (Documents\DCE_Manager\LiveryLicenses\livery_licenses.tsv).
//     Ce que sait la liste d'une campagne (Doc\Required_downloads.tsv) ou un fichier recu y est ajoute.
//   - mods : nouveau fichier Documents\DCE_Manager\RequiredMods\mods_database.tsv (meme forme que Doc\Required_mods.tsv).
//     Chaque lecture d'une campagne y ajoute ce qu'elle sait, et la campagne y retrouve ce qui lui manque.
//   Regles : une case remplie n'est jamais changee. Un lien different (vraiment une autre page) est ajoute dans les notes,
//   sous la forme "Other link: ...", sans question. Deux liens qui menent au meme fichier sont identiques
//   (ex. DCS User Files en /en/ et en /fr/, avec ou sans www, avec ou sans "/" final).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    internal static class LinkTools
    {
        // https://files.digitalcombatsimulator.com/en/files/3346864/  =  .../fr/files/3346864/  =  https://www.digitalcombatsimulator.com/en/files/3346864/
        private static readonly Regex DcsFile = new Regex(@"digitalcombatsimulator\.com/(?:[A-Za-z]{2}/)?files/(\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        // Cle d'un lien : deux liens qui ont la meme cle menent au meme endroit
        public static string Key(string link)
        {
            string web = LiveryDownloads.WebLink(link);

            if (web == "")
                return (link ?? "").Trim();

            Match m = DcsFile.Match(web);

            if (m.Success)
                return "dcs-file:" + m.Groups[1].Value;

            var uri = new Uri(web);
            string host = uri.Host.ToLowerInvariant();

            if (host.StartsWith("www."))
                host = host.Substring(4);

            return host + uri.AbsolutePath.TrimEnd('/') + uri.Query;
        }

        public static bool Same(string a, string b)
        {
            return string.Equals(Key(a), Key(b), StringComparison.Ordinal);
        }

        // "lien1 ; lien2" -> liste
        public static List<string> Split(string text)
        {
            return (text ?? "").Split(';').Select(t => t.Trim()).Where(t => t != "").ToList();
        }

        // Les liens ecrits dans un texte libre (notes)
        public static List<string> LinksIn(string text)
        {
            return Regex.Split(text ?? "", @"[\s;|,]+")
                .Where(t => t.Length > 3 && t.Contains(".") && LiveryDownloads.WebLink(t) != "").ToList();
        }

        // Le lien saisi + ceux deja cites dans les notes
        public static List<string> AllLinks(string link, string notes)
        {
            return Split(link).Where(l => l != "-").Concat(LinksIn(notes)).ToList();
        }

        // Les liens de 'incoming' que 'known' ne connait pas encore
        public static List<string> NotIn(string known, string incoming)
        {
            var keys = new HashSet<string>(Split(known).Select(Key), StringComparer.Ordinal);
            var extra = new List<string>();

            foreach (string l in Split(incoming))
                if (l != "-" && keys.Add(Key(l)))
                    extra.Add(l);

            return extra;
        }

        // Ajoute "Other link: ..." aux notes (pas deux fois le meme lien)
        public static string AddOtherLinks(string notes, List<string> extra)
        {
            notes = (notes ?? "").Trim();
            var keys = new HashSet<string>(LinksIn(notes).Select(Key), StringComparer.Ordinal);
            var add = extra.Where(l => keys.Add(Key(l))).ToList();

            if (add.Count == 0)
                return notes;

            string text = "Other link: " + string.Join(" ; ", add);
            return notes == "" ? text : notes + " | " + text;
        }
    }

    // ---------------------------------------------------------------------------------------------
    //  Livrees : on enrichit livery_licenses.tsv
    // ---------------------------------------------------------------------------------------------
    internal static partial class LiveryLicenses
    {
        // Ce que sait une liste (campagne, fichier recu) est ajoute au fichier, rien n'est ecrase.
        // Rend le nombre de livrees changees.
        public static int MergeInto(Dictionary<string, LiveryLicenseEntry> store, IEnumerable<MissingLivery> known)
        {
            int changed = 0;

            foreach (MissingLivery k in known)
            {
                string link = (k.Link ?? "").Trim();
                string author = (k.Author ?? "").Trim();

                // le fichier vient de l'exterieur : de simples noms seulement
                if (!LiveryDownloads.IsSimpleName(k.Folder) || !LiveryDownloads.IsSimpleName(k.Name) || (link == "" && author == ""))
                    continue;

                LiveryLicenseEntry e;
                bool isNew = !store.TryGetValue(MakeKey(k.Folder, k.Name), out e);

                if (isNew)
                    e = new LiveryLicenseEntry { Folder = k.Folder.Trim(), Livery = k.Name.Trim() };

                bool touched = false;
                string typed = (e.Link ?? "").Trim();

                if (link != "" && link != "-" && typed != "-")
                {
                    if (typed == "" && (e.DetectedLinks ?? "").Trim() == "")
                    {
                        e.Link = link;
                        touched = true;
                    }
                    else
                    {
                        // un lien deja connu (saisi ou trouve par le scan) : un lien different va dans les notes
                        string have = string.Join(" ; ", LinkTools.AllLinks(typed != "" ? typed : e.DetectedLinks, e.Notes));
                        List<string> extra = LinkTools.NotIn(have, link);

                        if (extra.Count > 0)
                        {
                            e.Notes = LinkTools.AddOtherLinks(e.Notes, extra);
                            touched = true;
                        }
                    }
                }

                if (author != "" && author != "-" && (e.Author ?? "").Trim() == "" && (e.DetectedAuthor ?? "").Trim() == "")
                {
                    e.Author = author;
                    touched = true;
                }

                if (touched)
                {
                    changed++;

                    if (isNew)
                        store[e.Key] = e;
                }
            }

            return changed;
        }

        // Pareil sur le fichier du disque (relu juste avant : un autre onglet a pu le changer)
        public static int MergeKnown(IEnumerable<MissingLivery> known)
        {
            try
            {
                Dictionary<string, LiveryLicenseEntry> store = Load();

                // fichier present mais illisible : on n'ecrit surtout pas par-dessus
                if (store.Count == 0 && File.Exists(FilePath) && new FileInfo(FilePath).Length > 1000)
                    return 0;

                int changed = MergeInto(store, known);

                if (changed > 0 && !Save(store))
                    return 0;

                return changed;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryLicenses | enrichissement impossible : " + ex.Message);
                return 0;
            }
        }

        // Importe un fichier Required_downloads.tsv recu ; rend le texte du compte rendu
        public static string ImportDownloadsFile(string path)
        {
            List<MissingLivery> list = LiveryDownloads.ReadManifest(path);

            if (list.Count == 0)
                return "No livery was found in this file.\r\nIt should be a Required_downloads.tsv file.";

            int changed = MergeKnown(list);
            FormUtils.LogRegister("LiveryLicenses | import de " + path + " : " + changed + " / " + list.Count);

            return list.Count + " livery(ies) in the file.\r\n" + changed + " enriched (link or author added).\r\n"
                + (list.Count - changed) + " already known or without link.";
        }
    }

    // ---------------------------------------------------------------------------------------------
    //  Mods : Documents\DCE_Manager\RequiredMods\mods_database.tsv
    // ---------------------------------------------------------------------------------------------
    internal static class ModsDatabase
    {
        private static readonly object _lock = new object();
        private const string Header = "Module\tAuthor\tLink\tNotes\tManual\tTypes\tPluginId\tPack";
        private const string PackMark = "@pack";

        public static string FolderPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DCE_Manager", "RequiredMods"); }
        }

        public static string FilePath
        {
            get { return Path.Combine(FolderPath, "mods_database.tsv"); }
        }

        private static string Clean(string text)
        {
            return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static string Cell(string[] cells, int index)
        {
            return index < cells.Length ? cells[index].Trim() : "";
        }

        private static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // Lit un fichier au format Required_mods.tsv (exception si illisible)
        private static void ReadFile(string path, List<RequiredModLine> lines, List<RequiredModPack> packs)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
            {
                if (line.StartsWith("#") || line.Trim() == "")
                    continue;

                string[] c = line.Split('\t');
                string module = Cell(c, 0);

                if (module == PackMark)
                {
                    string name = Cell(c, 1);

                    if (name != "" && name != "-" && !packs.Any(p => Same(p.Name, name)))
                        packs.Add(new RequiredModPack { Name = name, Author = Cell(c, 2), Link = Cell(c, 3), Notes = Cell(c, 4) });

                    continue;
                }

                if (module == "" || module == "Module" || !seen.Add(module))
                    continue;

                lines.Add(new RequiredModLine
                {
                    Module = module,
                    Author = Cell(c, 1),
                    Link = Cell(c, 2),
                    Notes = Cell(c, 3),
                    Types = Cell(c, 5).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t != "").ToList(),
                    PluginId = Cell(c, 6)
                });
            }
        }

        // Une copie par jour, 7 gardees
        private static void Backup()
        {
            try
            {
                string folder = Path.Combine(FolderPath, "Backups");
                Directory.CreateDirectory(folder);
                string copy = Path.Combine(folder, "mods_database_" + DateTime.Now.ToString("yyyyMMdd") + ".tsv");

                if (!File.Exists(copy))
                    File.Copy(FilePath, copy);

                foreach (string old in Directory.GetFiles(folder, "mods_database_*.tsv").OrderByDescending(f => f).Skip(7))
                    File.Delete(old);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ModsDatabase | sauvegarde impossible : " + ex.Message);
            }
        }

        // Ecriture dans un fichier .tmp puis remplacement
        private static bool WriteFile(List<RequiredModLine> lines, List<RequiredModPack> packs)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append("# DCE_Manager - links and authors of the mods, filled by all your campaigns. It only grows: nothing is overwritten.\r\n");
                sb.Append(Header).Append("\r\n");

                foreach (RequiredModLine l in lines.OrderBy(x => x.Module, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append(Clean(l.Module)).Append('\t').Append(Clean(l.Author)).Append('\t').Append(Clean(l.Link)).Append('\t')
                      .Append(Clean(l.Notes)).Append("\t\t")
                      .Append(string.Join(";", l.Types.Select(t => Clean(t).Replace(';', ' ')).ToArray())).Append('\t')
                      .Append(Clean(l.PluginId)).Append("\t\r\n");
                }

                foreach (RequiredModPack p in packs.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
                {
                    sb.Append(PackMark).Append('\t').Append(Clean(p.Name)).Append('\t').Append(Clean(p.Author)).Append('\t').Append(Clean(p.Link))
                      .Append('\t').Append(Clean(p.Notes)).Append("\tpack\r\n");
                }

                Directory.CreateDirectory(FolderPath);

                if (File.Exists(FilePath))
                    Backup();

                string temp = FilePath + ".tmp";
                File.WriteAllText(temp, sb.ToString(), new UTF8Encoding(true));

                if (File.Exists(FilePath))
                    File.Replace(temp, FilePath, null);
                else
                    File.Move(temp, FilePath);

                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ModsDatabase | ecriture impossible : " + ex.Message);
                return false;
            }
        }

        // La ligne de la base qui parle du meme mod : meme plugin id, sinon meme nom (si l'un des deux n'a pas d'id)
        private static RequiredModLine Find(List<RequiredModLine> db, RequiredModLine l)
        {
            if (Clean(l.PluginId) != "")
            {
                RequiredModLine byId = db.FirstOrDefault(d => Same(d.PluginId, l.PluginId));

                if (byId != null)
                    return byId;
            }

            return db.FirstOrDefault(d => Same(d.Module, l.Module) && (Clean(d.PluginId) == "" || Clean(l.PluginId) == ""));
        }

        // Ajoute dans la base ce que savent les lignes et les packs donnes. Rend le nombre de changements.
        private static int Merge(List<RequiredModLine> db, List<RequiredModPack> dbPacks, IEnumerable<RequiredModLine> lines, IEnumerable<RequiredModPack> packs)
        {
            int changed = 0;

            foreach (RequiredModLine l in lines)
            {
                if (Clean(l.Module) == "")
                    continue;

                RequiredModLine d = Find(db, l);

                if (d == null)
                {
                    if (Clean(l.Author) == "" && Clean(l.Link) == "" && Clean(l.Notes) == "")
                        continue;       // rien a retenir

                    db.Add(new RequiredModLine
                    {
                        Module = Clean(l.Module), PluginId = Clean(l.PluginId), Author = Clean(l.Author),
                        Link = Clean(l.Link), Notes = Clean(l.Notes), Types = new List<string>(l.Types)
                    });
                    changed++;
                    continue;
                }

                bool touched = false;

                if (Clean(d.PluginId) == "" && Clean(l.PluginId) != "") { d.PluginId = Clean(l.PluginId); touched = true; }
                if (Clean(d.Author) == "" && Clean(l.Author) != "") { d.Author = Clean(l.Author); touched = true; }
                if (Clean(d.Notes) == "" && Clean(l.Notes) != "") { d.Notes = Clean(l.Notes); touched = true; }

                foreach (string t in l.Types.Where(t => !d.Types.Contains(t, StringComparer.OrdinalIgnoreCase)))
                {
                    d.Types.Add(t);
                    touched = true;
                }

                touched |= MergeLink(d, l.Link);

                if (touched)
                    changed++;
            }

            foreach (RequiredModPack p in packs)
            {
                if (Clean(p.Name) == "")
                    continue;

                RequiredModPack d = dbPacks.FirstOrDefault(x => Same(x.Name, p.Name));

                if (d == null)
                {
                    if (Clean(p.Author) == "" && Clean(p.Link) == "" && Clean(p.Notes) == "")
                        continue;

                    dbPacks.Add(new RequiredModPack { Name = Clean(p.Name), Author = Clean(p.Author), Link = Clean(p.Link), Notes = Clean(p.Notes) });
                    changed++;
                    continue;
                }

                bool touched = false;

                if (Clean(d.Author) == "" && Clean(p.Author) != "") { d.Author = Clean(p.Author); touched = true; }
                if (Clean(d.Notes) == "" && Clean(p.Notes) != "") { d.Notes = Clean(p.Notes); touched = true; }

                if (Clean(p.Link) != "")
                {
                    if (Clean(d.Link) == "")
                    {
                        d.Link = Clean(p.Link);
                        touched = true;
                    }
                    else
                    {
                        List<string> extra = LinkTools.NotIn(string.Join(" ; ", LinkTools.AllLinks(d.Link, d.Notes)), p.Link);

                        if (extra.Count > 0)
                        {
                            d.Notes = LinkTools.AddOtherLinks(d.Notes, extra);
                            touched = true;
                        }
                    }
                }

                if (touched)
                    changed++;
            }

            return changed;
        }

        // Lien d'une ligne : rempli s'il etait vide, sinon un lien different va dans les notes
        private static bool MergeLink(RequiredModLine d, string link)
        {
            link = Clean(link);

            if (link == "")
                return false;

            if (Clean(d.Link) == "")
            {
                d.Link = link;
                return true;
            }

            List<string> extra = LinkTools.NotIn(string.Join(" ; ", LinkTools.AllLinks(d.Link, d.Notes)), link);

            if (extra.Count == 0)
                return false;

            d.Notes = LinkTools.AddOtherLinks(d.Notes, extra);
            return true;
        }

        // La base donne a la campagne ce qui lui manque : auteur, lien, et les autres liens connus (dans les notes)
        private static void Apply(List<RequiredModLine> lines, List<RequiredModPack> packs, List<RequiredModLine> db, List<RequiredModPack> dbPacks)
        {
            foreach (RequiredModLine l in lines.Where(x => x.Required || x.Manual))
            {
                RequiredModLine d = Find(db, l);

                if (d == null)
                    continue;

                if (Clean(l.Author) == "" && Clean(d.Author) != "")
                    l.Author = d.Author;

                if (RequiredMods.PackOf(l, packs) != null)
                    continue;       // dans un pack confirme, le lien est sur la ligne du pack

                if (Clean(l.Link) == "" && Clean(d.Link) != "")
                    l.Link = d.Link;

                if (Clean(l.Link) != "")
                {
                    List<string> others = LinkTools.NotIn(string.Join(" ; ", LinkTools.AllLinks(l.Link, l.Notes)),
                                                          string.Join(" ; ", LinkTools.AllLinks(d.Link, d.Notes)));

                    if (others.Count > 0)
                        l.Notes = LinkTools.AddOtherLinks(l.Notes, others);
                }
            }

            foreach (RequiredModPack p in packs.Where(x => x.Confirmed))
            {
                RequiredModPack d = dbPacks.FirstOrDefault(x => Same(x.Name, p.Name));

                if (d == null)
                    continue;

                if (Clean(p.Author) == "" && Clean(d.Author) != "")
                    p.Author = d.Author;

                if (Clean(p.Link) == "" && Clean(d.Link) != "")
                    p.Link = d.Link;

                if (Clean(p.Link) != "")
                {
                    List<string> others = LinkTools.NotIn(string.Join(" ; ", LinkTools.AllLinks(p.Link, p.Notes)),
                                                          string.Join(" ; ", LinkTools.AllLinks(d.Link, d.Notes)));

                    if (others.Count > 0)
                        p.Notes = LinkTools.AddOtherLinks(p.Notes, others);
                }
            }
        }

        // Appelee par RequiredMods.Build : la base complete la campagne, puis la campagne enrichit la base.
        // Ne leve jamais d'erreur : sans la base, la campagne marche comme avant.
        public static void Enrich(List<RequiredModLine> lines, List<RequiredModPack> packs)
        {
            try
            {
                lock (_lock)
                {
                    var db = new List<RequiredModLine>();
                    var dbPacks = new List<RequiredModPack>();

                    if (File.Exists(FilePath))
                    {
                        try
                        {
                            ReadFile(FilePath, db, dbPacks);
                        }
                        catch (Exception ex)
                        {
                            // base illisible : on ne l'utilise pas et on n'ecrit surtout pas par-dessus
                            FormUtils.LogRegister("ModsDatabase | base illisible : " + ex.Message);
                            return;
                        }
                    }

                    Apply(lines, packs, db, dbPacks);

                    if (Merge(db, dbPacks, lines.Where(l => l.Required || l.Manual), packs) > 0)
                        WriteFile(db, dbPacks);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ModsDatabase | " + ex.Message);
            }
        }

        // Importe un fichier Required_mods.tsv recu ; rend le texte du compte rendu
        public static string ImportFile(string path)
        {
            try
            {
                var fileLines = new List<RequiredModLine>();
                var filePacks = new List<RequiredModPack>();
                ReadFile(path, fileLines, filePacks);

                if (fileLines.Count == 0 && filePacks.Count == 0)
                    return "No mod was found in this file.\r\nIt should be a Required_mods.tsv file.";

                lock (_lock)
                {
                    var db = new List<RequiredModLine>();
                    var dbPacks = new List<RequiredModPack>();

                    if (File.Exists(FilePath))
                        ReadFile(FilePath, db, dbPacks);         // illisible : on s'arrete (exception) sans rien ecrire

                    int changed = Merge(db, dbPacks, fileLines, filePacks);

                    if (changed > 0 && !WriteFile(db, dbPacks))
                        return "The mods file could not be saved:\r\n" + FilePath;

                    FormUtils.LogRegister("ModsDatabase | import de " + path + " : " + changed + " / " + (fileLines.Count + filePacks.Count));

                    return (fileLines.Count + filePacks.Count) + " line(s) in the file.\r\n" + changed + " enriched (author, link or note added).\r\n"
                        + (fileLines.Count + filePacks.Count - changed) + " already known.";
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ModsDatabase | import impossible : " + path + " : " + ex.Message);
                return "This file could not be read:\r\n" + ex.Message;
            }
        }
    }

    // Bouton "Folder" des 4 onglets (Check / Get, Liveries / Mods) : ouvre l'Explorateur sur le dossier d'une livree ou d'un mod.
    // Lecture seule : on n'ecrit jamais dans DCS. Si le dossier n'existe pas, on ouvre le plus proche dossier parent qui existe.
    // Cherche dans Saved Games ET dans le dossier d'installation de DCS.
    internal static class FolderOpener
    {
        private static ToolTip _tip;       // cree a la premiere bulle seulement

        private static string Saved { get { return (ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"').TrimEnd('\\', '/'); } }
        private static string Dcs { get { return (ParamConf.PATH_DCS_Root ?? "").Trim().Trim('"').TrimEnd('\\', '/'); } }

        private static List<string> SubDirs(string path)
        {
            try
            {
                if (path != "" && Directory.Exists(path))
                    return Directory.GetDirectories(path).ToList();
            }
            catch (Exception)
            {
            }

            return new List<string>();
        }

        // Premier dossier existant en remontant : "A\B\C" absent -> "A\B" -> "A" ; "" si rien n'existe
        public static string Climb(string path)
        {
            path = (path ?? "").Trim();

            while (path != "")
            {
                if (Directory.Exists(path))
                    return path;

                string parent;

                try
                {
                    parent = Path.GetDirectoryName(path);
                }
                catch (Exception)
                {
                    return "";
                }

                if (string.IsNullOrEmpty(parent) || parent == path)
                    return "";

                path = parent;
            }

            return "";
        }

        // Les dossiers "livrees de cet aeronef" connus : Saved Games, puis le dossier de DCS
        private static List<string> AircraftDirs(string folder)
        {
            var list = new List<string>();

            if (Saved != "")
            {
                list.Add(Path.Combine(Saved, "Liveries", folder));

                foreach (string mod in SubDirs(Path.Combine(Saved, @"Mods\aircraft")))
                    list.Add(Path.Combine(mod, "Liveries", folder));
            }

            if (Dcs != "")
            {
                list.Add(Path.Combine(Dcs, @"Bazar\Liveries", folder));

                foreach (string mod in SubDirs(Path.Combine(Dcs, @"CoreMods\aircraft")))
                    list.Add(Path.Combine(mod, "Liveries", folder));

                foreach (string mod in SubDirs(Path.Combine(Dcs, @"Mods\aircraft")))
                    list.Add(Path.Combine(mod, "Liveries", folder));
            }

            return list;
        }

        // Une livree : son dossier (ou son .zip, selectionne dans l'Explorateur). Rend "" si c'est le bon dossier, sinon un texte d'explication.
        public static string OpenLivery(string folder, string name, string knownPath)
        {
            folder = (folder ?? "").Trim();
            name = (name ?? "").Trim();
            knownPath = (knownPath ?? "").Trim();

            if (knownPath != "" && (Directory.Exists(knownPath) || File.Exists(knownPath)))
                return Launch(knownPath, "");

            List<string> dirs = folder != "" ? AircraftDirs(folder) : new List<string>();

            if (name != "")
            {
                foreach (string d in dirs)
                {
                    if (Directory.Exists(Path.Combine(d, name)))
                        return Launch(Path.Combine(d, name), "");

                    if (File.Exists(Path.Combine(d, name + ".zip")))
                        return Launch(Path.Combine(d, name + ".zip"), "");
                }
            }

            string note = "This livery is not installed: opening the nearest folder.";

            foreach (string d in dirs)
                if (Directory.Exists(d))
                    return Launch(d, note);

            string near = knownPath != "" ? Climb(knownPath) : "";

            if (near != "")
                return Launch(near, note);

            if (Saved != "" && Directory.Exists(Path.Combine(Saved, "Liveries")))
                return Launch(Path.Combine(Saved, "Liveries"), note);

            return Launch(Climb(Path.Combine(Saved, "Liveries")), note);
        }

        // Un mod : Saved Games\Mods\aircraft (ou tech), puis le dossier de DCS (Mods, CoreMods)
        public static string OpenMod(string module, string pluginId)
        {
            var names = new List<string>();

            if ((module ?? "").Trim() != "")
                names.Add(module.Trim());

            if ((pluginId ?? "").Trim() != "" && !names.Contains(pluginId.Trim(), StringComparer.OrdinalIgnoreCase))
                names.Add(pluginId.Trim());

            var roots = new List<string>();

            if (Saved != "")
            {
                roots.Add(Path.Combine(Saved, @"Mods\aircraft"));
                roots.Add(Path.Combine(Saved, @"Mods\tech"));
            }

            if (Dcs != "")
            {
                roots.Add(Path.Combine(Dcs, @"Mods\aircraft"));
                roots.Add(Path.Combine(Dcs, @"CoreMods\aircraft"));
                roots.Add(Path.Combine(Dcs, @"Mods\tech"));
                roots.Add(Path.Combine(Dcs, @"CoreMods\tech"));
            }

            foreach (string n in names)
                foreach (string r in roots)
                    if (Directory.Exists(Path.Combine(r, n)))
                        return Launch(Path.Combine(r, n), "");

            return OpenModsParent("This mod is not installed: opening the nearest folder.");
        }

        // Le dossier parent des mods d'aeronef (ligne d'un pack replie, ou mod absent)
        public static string OpenModsParent()
        {
            return OpenModsParent("");
        }

        private static string OpenModsParent(string note)
        {
            var parents = new List<string>();

            if (Saved != "")
            {
                parents.Add(Path.Combine(Saved, @"Mods\aircraft"));
                parents.Add(Path.Combine(Saved, "Mods"));
            }

            if (Dcs != "")
            {
                parents.Add(Path.Combine(Dcs, @"Mods\aircraft"));
                parents.Add(Path.Combine(Dcs, "Mods"));
            }

            foreach (string p in parents)
                if (Directory.Exists(p))
                    return Launch(p, note);

            return Launch(Climb(Saved), note);
        }

        // Ouvre l'Explorateur ; un fichier (.zip) est selectionne dans son dossier
        private static string Launch(string path, string note)
        {
            if (string.IsNullOrEmpty(path))
                return "No folder found. Check the DCS paths in the Install tab.";

            try
            {
                string args = File.Exists(path) ? "/select,\"" + path + "\"" : "\"" + path + "\"";
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = args, UseShellExecute = false });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("FolderOpener | ouverture impossible : " + path + " : " + ex.Message);
                return "The folder could not be opened.";
            }

            return note;
        }

        // Petite bulle pres de la souris (3 secondes), seulement s'il y a quelque chose a dire
        public static void Hint(Control where, string text)
        {
            if (string.IsNullOrEmpty(text) || where == null || where.IsDisposed)
                return;

            if (_tip == null)
                _tip = new ToolTip();

            _tip.Show(text, where, where.PointToClient(Cursor.Position), 3500);
        }
    }
}
