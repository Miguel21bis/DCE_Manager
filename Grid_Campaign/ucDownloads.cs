// Fichier : ucDownloads.cs
// But : onglet "Get Liveries" d'une campagne (tous les utilisateurs) : les livrees de la campagne, et ce qui manque sur ce PC.
//   - toutes les livrees de la campagne sont listees ; case "Show only what is missing" (cochee au depart) : seulement celles qui manquent
//   - colonne "Installed" (Yes / No), comme l'onglet Get Mods ; une livree installee a un lien discret vers sa page
//   - un bouton par ligne : ouvrir la ou les pages, ou chercher sur le web
//   - des livrees qui se telechargent avec le meme lien : une ligne d'en-tete (nom du pack de Get Mods, sinon [VWV] / [VSN], sinon le site)
//     avec un seul bouton, et les livrees dessous, une par ligne, avec leur aeronef (comme les packs de Get Mods)
//   - plusieurs liens pour une skin : separes par ";" (deux liens qui menent au meme fichier sont un seul lien)
//   - installer une archive .zip, .7z, .rar (ou un dossier), par bouton ou glisser-deposer
//   - apres un clic sur une page : surveiller le dossier Telechargements et proposer d'installer
//   - montrer l'auteur de la livree, quand on le connait
//   - "Import links..." : ajoute les liens et auteurs d'un fichier Required_downloads.tsv recu (voir DownloadsDatabase.cs)
//   Rien n'est telecharge par DCE_Manager, rien n'est ecrase.
//   Contient aussi le fichier des liens ajoute a l'export (Doc\Required_downloads.tsv)
//   et, a la fin, le branchement de l'onglet sur ucCampaign.
//   Les .7z et .rar demandent le package NuGet "SharpCompress" (version 0.50.x).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using Microsoft.Win32;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace DCE_Manager
{
    // Une livree utilisee par la campagne (installee ou non sur ce PC)
    internal class MissingLivery
    {
        public string Type = "";
        public string Folder = "";      // dossier sous Saved Games\DCS\Liveries
        public string Name = "";
        public string Link = "";
        public string Author = "";
        public string Notes = "";       // notes saisies dans l'onglet Liveries
        public string Reason = "";      // ce que l'auteur de la campagne en savait (Packed, Forbidden, Official...)
        public bool Installed;          // trouvee sur ce PC
        public List<string> Squads = new List<string>();
    }

    internal class LiveryModPacks
    {
        public Dictionary<string, string> ByLink = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> ByType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    internal static class LiveryDownloads
    {
        public const string ManifestName = "Required_downloads.tsv";

        // extensions qu'une livree n'a aucune raison de contenir
        internal static readonly string[] BlockedExtensions =
            { ".exe", ".dll", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".scr", ".com", ".lnk", ".jar" };

        public static string LiveriesRoot
        {
            get { return Path.Combine((ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"').TrimEnd('\\', '/'), "Liveries"); }
        }

        // ------------------------------------------------------------------
        //  Fichier des liens : ecrit par l'export, relu chez le joueur
        // ------------------------------------------------------------------
        public static string ManifestText(ExportPlan plan)
        {
            var sb = new StringBuilder();
            sb.Append("# DCE_Manager - liveries of this campaign and where to download them. Do not edit.\r\n");
            sb.Append("Folder\tLivery\tType\tReason\tLink\tAuthor\r\n");

            foreach (ExportLivery l in plan.Rows)
            {
                sb.Append(Clean(l.Folder)).Append('\t').Append(Clean(l.Name)).Append('\t').Append(Clean(l.Type)).Append('\t')
                  .Append(Reason(l)).Append('\t').Append(Clean(l.Link)).Append('\t')
                  .Append(Clean(l.Author)).Append("\r\n");
            }

            return sb.ToString();
        }

        // Absente d'ici : on garde ce que la liste savait deja (livree du jeu, d'un mod, interdite)
        private static string Reason(ExportLivery l)
        {
            bool keep = l.State == LiveryState.Missing
                && (l.ListedReason == "Official" || l.ListedReason == "InMod" || l.ListedReason == "Forbidden");

            return keep ? l.ListedReason : l.State.ToString();
        }

        // Meme lien(s) = meme fichier a telecharger. Sans lien : "alone" (la livree reste seule)
        public static string FileKey(string link, string alone)
        {
            List<string> links = Links(link);
            return links.Count == 0 ? "\n" + alone : string.Join(" ", links.Select(LinkTools.Key).OrderBy(l => l, StringComparer.OrdinalIgnoreCase));
        }

        // Packs de mods de la campagne, calcules comme dans l'onglet Get Mods (RequiredMods) :
        //   ByLink : lien du pack -> nom du pack ("[VWV]"...)
        //   ByType : type d'aeronef de l'OOB -> nom du pack du mod qui le fournit
        // Sert a nommer un groupe de livrees et a trouver le bon mod d'un avion (ex. A-37 VWV ou A-37 Commission).
        // Rien lisible : listes vides.
        public static LiveryModPacks ModPacks(string campaignsRoot, string nameCamp, string savedGames)
        {
            var result = new LiveryModPacks();

            try
            {
                RequiredModsInfo info = RequiredMods.Build(campaignsRoot, nameCamp, savedGames);
                RequiredMods.ApplyPacks(info.Lines, info.Packs);

                foreach (RequiredModPack pack in info.Packs.Where(p => p.Confirmed))
                    foreach (string link in Links(pack.Link))
                        result.ByLink[LinkTools.Key(link)] = pack.Name;

                foreach (RequiredModLine line in info.Lines)
                {
                    RequiredModPack pack = RequiredMods.PackOf(line, info.Packs);

                    if (pack == null)
                        continue;

                    foreach (string type in line.Types)
                        if (!result.ByType.ContainsKey(type))
                            result.ByType[type] = pack.Name;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryDownloads | ModPacks : " + ex.Message);
            }

            return result;
        }

        private static string Clean(string text)
        {
            return (text ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }

        internal static List<MissingLivery> ReadManifest(string path)
        {
            var list = new List<MissingLivery>();

            if (!File.Exists(path))
                return list;

            try
            {
                foreach (string line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    string[] c = line.Split('\t');

                    if (line.StartsWith("#") || c.Length < 5 || c[0] == "Folder")
                        continue;

                    list.Add(new MissingLivery { Folder = c[0], Name = c[1], Type = c[2], Reason = c[3], Link = c[4],
                                                 Author = c.Length > 5 ? c[5] : "" });      // ancien fichier : 5 colonnes
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryDownloads | fichier des liens illisible : " + path + " : " + ex.Message);
            }

            return list;
        }

        // ------------------------------------------------------------------
        //  Les livrees de la campagne : installees ou non
        // ------------------------------------------------------------------
        public static List<MissingLivery> FindAll(string campaignsRoot, string nameCamp)
        {
            var result = new List<MissingLivery>();
            string campaignPath = Path.Combine(campaignsRoot, nameCamp);

            if (!Directory.Exists(campaignPath))
                return result;

            var pairs = CampaignExporter.CollectCampaignLiveries(campaignPath);
            List<MissingLivery> manifest = ReadManifest(Path.Combine(campaignPath, "Doc", ManifestName));
            Dictionary<string, LiveryLicenseEntry> licenses = LiveryLicenses.Load();
            var cache = new Dictionary<string, List<LiveryChoice>>(StringComparer.OrdinalIgnoreCase);

            // ce que sait la liste de la campagne enrichit le fichier des livrees de ce PC (rien n'est ecrase)
            try
            {
                if (LiveryLicenses.MergeInto(licenses, manifest) > 0)
                    LiveryLicenses.MergeKnown(manifest);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryDownloads | enrichissement : " + ex.Message);
            }

            foreach (var pair in pairs.Keys.OrderBy(p => p.type).ThenBy(p => p.livery))
            {
                List<LiveryChoice> choices;
                if (!cache.TryGetValue(pair.type, out choices))
                    cache[pair.type] = choices = LiveryFinder.Find(pair.type, CampaignLuaData.Current);

                LiveryChoice choice = choices.FirstOrDefault(c => Same(c.Name, pair.livery));

                MissingLivery known = manifest.FirstOrDefault(m => Same(m.Type, pair.type) && Same(m.Name, pair.livery))
                                   ?? manifest.FirstOrDefault(m => Same(m.Name, pair.livery));

                var item = new MissingLivery { Type = pair.type, Folder = pair.type, Name = pair.livery, Squads = new List<string>(pairs[pair]),
                                               Installed = choice != null };

                if (known != null)
                {
                    item.Reason = known.Reason;
                    item.Link = known.Link;
                    item.Author = known.Author;

                    // le fichier vient de l'exterieur : on n'accepte qu'un simple nom de dossier
                    if (IsSimpleName(known.Folder))
                        item.Folder = known.Folder;
                }

                if (choice != null && choice.Official && item.Reason == "")
                    item.Reason = "Official";

                // ce qui manque peut etre dans le fichier des licences de ce PC
                LiveryLicenseEntry mine;
                if (licenses.TryGetValue(LiveryLicenses.MakeKey(item.Folder, item.Name), out mine)
                    || licenses.TryGetValue(LiveryLicenses.MakeKey(LiveryFinder.DcsFolder(item.Folder), item.Name), out mine))
                {
                    if (item.Link == "")
                        item.Link = mine.EffectiveLink;
                    if (item.Author == "")
                        item.Author = mine.EffectiveAuthor;

                    item.Notes = mine.Notes ?? "";
                }

                item.Folder = LiveryFinder.DcsFolder(item.Folder);

                MissingLivery same = result.FirstOrDefault(m => Same(m.Folder, item.Folder) && Same(m.Name, item.Name));

                if (same != null)
                {
                    same.Squads = same.Squads.Union(item.Squads).ToList();
                    same.Installed |= item.Installed;
                }
                else
                    result.Add(item);
            }

            return result;
        }

        // Seulement celles qui manquent (onglet Get Liveries, avertissements, apres une installation de campagne)
        public static List<MissingLivery> FindMissing(string campaignsRoot, string nameCamp)
        {
            return FindAll(campaignsRoot, nameCamp).Where(m => !m.Installed).ToList();
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsSimpleName(string name)
        {
            return !string.IsNullOrWhiteSpace(name) && name != "." && name != ".."
                && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name.IndexOfAny(new[] { '/', '\\' }) < 0;
        }

        public static bool IsInside(string fullPath, string folder)
        {
            string root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        // Lien utilisable dans le navigateur ("" sinon). Le fichier vient de l'exterieur : http(s) seulement.
        public static string WebLink(string link)
        {
            link = (link ?? "").Trim();

            if (link != "" && !link.Contains("://"))
                link = "https://" + link;

            Uri uri;
            bool ok = Uri.TryCreate(link, UriKind.Absolute, out uri)
                   && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

            return ok ? uri.AbsoluteUri : "";
        }

        // Plusieurs liens pour une meme skin : "lien1 ; lien2" (deux liens vers le meme fichier : un seul)
        public static List<string> Links(string text)
        {
            var result = new List<string>();
            var keys = new HashSet<string>(StringComparer.Ordinal);

            foreach (string raw in (text ?? "").Split(';'))
            {
                string link = WebLink(raw);

                if (link != "" && keys.Add(LinkTools.Key(link)))
                    result.Add(link);
            }

            return result;
        }

        // Ouvre chaque lien dans le navigateur
        public static void OpenLinks(string text)
        {
            foreach (string link in Links(text))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = link, UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("LiveryDownloads | ouverture impossible : " + link + " : " + ex.Message);
                }
            }
        }

        // ------------------------------------------------------------------
        //  Installation d'une archive (.zip, .7z, .rar) ou d'un dossier
        // ------------------------------------------------------------------
        private class SourceFile
        {
            public string Path;              // chemin dans l'archive, avec des "/"
            public Func<Stream> Open;
        }

        private class Candidate
        {
            public string Root;              // dossier de la livree dans l'archive ("" = racine), ou le .zip lui-meme
            public string Name;
            public bool IsZip;
        }

        // ask(question) : true si l'utilisateur dit oui. Appelee sur le thread de la fenetre.
        // done : true si la livree attendue est en place (l'archive telechargee peut alors etre effacee)
        public static string Install(string source, List<MissingLivery> wanted, MissingLivery selected, Func<string, bool> ask, out bool done)
        {
            done = false;
            ZipArchive zip = null;
            string unpacked = null;     // dossier temporaire d'un .7z ou .rar
            int refused = 0;

            try
            {
                var files = new List<SourceFile>();

                if (Directory.Exists(source))
                {
                    string top = System.IO.Path.GetFileName(source.TrimEnd('\\', '/'));
                    int skip = source.TrimEnd('\\', '/').Length + 1;

                    foreach (string f in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                    {
                        string file = f;
                        files.Add(new SourceFile { Path = top + "/" + file.Substring(skip).Replace('\\', '/'), Open = () => File.OpenRead(file) });
                    }
                }
                else if (System.IO.Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zip = ZipFile.OpenRead(source);

                    foreach (ZipArchiveEntry e in zip.Entries.Where(x => x.Name != ""))
                    {
                        ZipArchiveEntry entry = e;
                        files.Add(new SourceFile { Path = entry.FullName.Replace('\\', '/'), Open = () => entry.Open() });
                    }
                }
                else if (LiveryArchive.Handles(source))
                {
                    try
                    {
                        unpacked = LiveryArchive.Unpack(source, out refused);
                    }
                    catch (Exception ex)
                    {
                        FormUtils.LogRegister("LiveryDownloads | " + source + " : " + ex);
                        return "This archive could not be opened (damaged, password protected or several volumes):\r\n" + ex.Message;
                    }

                    int skip = unpacked.Length + 1;

                    foreach (string f in Directory.GetFiles(unpacked, "*", SearchOption.AllDirectories))
                    {
                        string file = f;
                        files.Add(new SourceFile { Path = file.Substring(skip).Replace('\\', '/'), Open = () => File.OpenRead(file) });
                    }
                }
                else
                {
                    return "Only .zip, .7z, .rar files and folders can be installed.";
                }

                // chemins dangereux ou fichiers interdits : laisses de cote
                refused += files.RemoveAll(f => f.Path.Split('/').Any(p => !IsSimpleName(p))
                                                || BlockedExtensions.Contains(System.IO.Path.GetExtension(f.Path).ToLowerInvariant()));

                var candidates = new List<Candidate>();

                foreach (SourceFile f in files)
                {
                    int slash = f.Path.LastIndexOf('/');
                    string dir = slash < 0 ? "" : f.Path.Substring(0, slash);
                    string fileName = f.Path.Substring(slash + 1);

                    if (Same(fileName, "description.lua"))
                    {
                        string name = dir == "" ? System.IO.Path.GetFileNameWithoutExtension(source)
                                                : dir.Substring(dir.LastIndexOf('/') + 1);
                        candidates.Add(new Candidate { Root = dir, Name = name });
                    }
                    else if (Same(System.IO.Path.GetExtension(fileName), ".zip"))
                    {
                        candidates.Add(new Candidate { Root = f.Path, Name = System.IO.Path.GetFileNameWithoutExtension(fileName), IsZip = true });
                    }
                }

                // fichier de destination -> fichier source
                var copies = new Dictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);
                var names = new List<string>();

                if (candidates.Count == 0)
                {
                    // Sans description.lua : ce peut etre la 2eme partie (textures) d'une skin en plusieurs fichiers
                    if (selected == null || Links(selected.Link).Count < 2 || !IsSimpleName(selected.Folder))
                        return "No livery was found in this file (no description.lua).\r\n"
                             + "If it is a second part of a livery, select the line of this livery first.";

                    var extra = ExtraPart(files, selected);

                    if (extra.Count == 0)
                        return "Nothing to copy was found in this file. Unpack it and copy its folders yourself.";

                    string folders = string.Join("\r\n", extra.Keys.Select(k => "  " + k.Split('/')[0])
                        .Distinct(StringComparer.OrdinalIgnoreCase).Take(10));

                    if (!ask("This file has no description.lua.\r\nCopy its " + extra.Count + " file(s) as a part of \"" + selected.Name
                             + "\"?\r\n\r\nFolder(s) in Liveries\\" + selected.Folder + ":\r\n" + folders))
                        return "Nothing was installed.";

                    string aircraft = System.IO.Path.Combine(LiveriesRoot, selected.Folder);

                    foreach (var item in extra)
                    {
                        string destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(aircraft, item.Key));

                        if (IsInside(destination, LiveriesRoot))
                            copies[destination] = item.Value;
                    }

                    names.Add(selected.Name);
                }
                else
                {

                // livree de l'archive -> livree manquante
                var matches = new List<Tuple<Candidate, MissingLivery>>();

                foreach (Candidate c in candidates)
                {
                    MissingLivery w = wanted.FirstOrDefault(x => Same(x.Name, c.Name) && selected != null && Same(x.Folder, selected.Folder))
                                   ?? wanted.FirstOrDefault(x => Same(x.Name, c.Name));
                    if (w != null)
                        matches.Add(Tuple.Create(c, w));
                }

                if (matches.Count == 0)
                {
                    string found = string.Join("\r\n", candidates.Take(10).Select(c => "  " + c.Name));

                    if (candidates.Count != 1 || selected == null || !IsSimpleName(selected.Name))
                        return "This file has no livery with a missing name. It contains:\r\n" + found + "\r\n\r\nNothing was installed.";

                    if (!ask("This file contains \"" + candidates[0].Name + "\".\r\nThe campaign needs \"" + selected.Name
                             + "\" (the selected line).\r\n\r\nInstall it under the name \"" + selected.Name + "\"?"))
                        return "Nothing was installed.";

                    matches.Add(Tuple.Create(candidates[0], selected));
                }

                // un pack : la livree ET ses dossiers voisins (textures communes)
                foreach (var match in matches)
                {
                    Candidate c = match.Item1;
                    MissingLivery w = match.Item2;
                    string target = System.IO.Path.Combine(LiveriesRoot, w.Folder);

                    int slash = c.Root.LastIndexOf('/');
                    string parent = slash < 0 ? "" : c.Root.Substring(0, slash + 1);     // avec son "/" final

                    foreach (SourceFile f in files)
                    {
                        string relative;

                        if (!c.IsZip && c.Root == "")
                        {
                            relative = w.Name + "/" + f.Path;
                        }
                        else
                        {
                            if (!f.Path.StartsWith(parent, StringComparison.OrdinalIgnoreCase))
                                continue;

                            relative = f.Path.Substring(parent.Length);

                            if (c.IsZip && Same(f.Path, c.Root))
                                relative = w.Name + ".zip";
                            else if (!c.IsZip && f.Path.StartsWith(c.Root + "/", StringComparison.OrdinalIgnoreCase))
                                relative = w.Name + f.Path.Substring(c.Root.Length);
                            else if (relative.IndexOf('/') < 0 && !relative.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                                continue;                                                // readme en vrac : pas copie
                        }

                        string destination = System.IO.Path.GetFullPath(System.IO.Path.Combine(target, relative));

                        if (IsSimpleName(w.Folder) && IsInside(destination, LiveriesRoot))
                            copies[destination] = f;
                    }
                }

                    names.AddRange(matches.Select(m => m.Item2.Name).Distinct());
                }

                int installed = 0, already = 0, failed = 0;

                foreach (var copy in copies)
                {
                    if (File.Exists(copy.Key))
                    {
                        already++;
                        continue;
                    }

                    bool created = false;
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(copy.Key));

                        using (Stream input = copy.Value.Open())
                        using (var output = new FileStream(copy.Key, FileMode.CreateNew))
                        {
                            created = true;
                            input.CopyTo(output);
                        }
                        installed++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        FormUtils.LogRegister("LiveryDownloads | " + copy.Key + " : " + ex.Message);

                        if (created)
                        {
                            try { File.Delete(copy.Key); } catch { }
                        }
                    }
                }

                done = failed == 0 && copies.Count > 0;

                string report = "Installed: " + string.Join(", ", names)
                    + "\r\n" + installed + " file(s) copied to " + LiveriesRoot + ".";

                if (already > 0) report += "\r\n" + already + " file(s) were already there and were not replaced.";
                if (refused > 0) report += "\r\n" + refused + " unsafe file(s) were not copied.";
                if (failed > 0) report += "\r\n" + failed + " problem(s), see log.txt.";

                FormUtils.LogRegister("LiveryDownloads | " + source + " | " + report.Replace("\r\n", " | "));
                return report;
            }
            finally
            {
                zip?.Dispose();

                if (unpacked != null)
                    LiveryArchive.Delete(unpacked);
            }
        }

        // Ou mettre les fichiers d'une partie sans description.lua (chemin relatif au dossier de l'avion)
        private static Dictionary<string, SourceFile> ExtraPart(List<SourceFile> files, MissingLivery skin)
        {
            var result = new Dictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);

            foreach (SourceFile f in files)
            {
                string[] parts = f.Path.Split('/');
                int aircraft = Array.FindIndex(parts, p => Same(p, skin.Folder));
                int livery = Array.FindIndex(parts, p => Same(p, skin.Name));

                // apres le dossier de l'avion, sinon a partir du dossier de la skin, sinon tel quel
                int first = aircraft >= 0 && aircraft < parts.Length - 1 ? aircraft + 1 : Math.Max(livery, 0);

                // un fichier en vrac (readme...) n'est pas copie
                if (parts.Length - first >= 2)
                    result[string.Join("/", parts.Skip(first))] = f;
            }

            return result;
        }
    }

    // Archives .7z et .rar (bibliotheque SharpCompress), decompressees dans un dossier temporaire.
    // On ecrit nous-memes chaque fichier : aucun ne peut sortir du dossier temporaire.
    internal static class LiveryArchive
    {
        public static bool Handles(string path)
        {
            string extension = Path.GetExtension(path).ToLowerInvariant();
            return extension == ".7z" || extension == ".rar";
        }

        public static string Unpack(string archivePath, out int refused)
        {
            string folder = Path.Combine(Path.GetTempPath(), "DCE_Manager_unpack", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            int skipped = 0;

            try
            {
                using (IArchive archive = ArchiveFactory.OpenArchive(archivePath))
                {
                    // 7z et rar "solides" : lecture dans l'ordre (beaucoup plus rapide)
                    if (archive.IsSolid || archive.Type == ArchiveType.SevenZip)
                    {
                        using (IReader reader = archive.ExtractAllEntries())
                        {
                            while (reader.MoveToNextEntry())
                            {
                                if (!reader.Entry.IsDirectory && !Write(folder, reader.Entry, () => reader.OpenEntryStream()))
                                    skipped++;
                            }
                        }
                    }
                    else
                    {
                        foreach (IArchiveEntry e in archive.Entries.Where(x => !x.IsDirectory))
                        {
                            IArchiveEntry entry = e;

                            if (!Write(folder, entry, () => entry.OpenEntryStream()))
                                skipped++;
                        }
                    }
                }
            }
            catch
            {
                Delete(folder);
                throw;
            }

            refused = skipped;
            return folder;
        }

        // false : fichier refuse (chemin dangereux, lien ou type interdit)
        private static bool Write(string folder, IEntry entry, Func<Stream> open)
        {
            string name = (entry.Key ?? "").Replace('\\', '/');

            if (!string.IsNullOrEmpty(entry.LinkTarget)
                || !name.Split('/').All(LiveryDownloads.IsSimpleName)
                || LiveryDownloads.BlockedExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
                return false;

            string destination = Path.GetFullPath(Path.Combine(folder, name));

            if (!LiveryDownloads.IsInside(destination, folder))
                return false;

            Directory.CreateDirectory(Path.GetDirectoryName(destination));

            using (Stream input = open())
            using (var output = new FileStream(destination, FileMode.Create))
                input.CopyTo(output);

            return true;
        }

        public static void Delete(string folder)
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryArchive | dossier temporaire non efface : " + folder + " : " + ex.Message);
            }
        }
    }
}

namespace DCE_Manager
{
    // Repere les archives qui arrivent dans le dossier Telechargements
    internal class DownloadWatcher
    {
        private readonly string _folder;
        private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);    // deja la, ou deja signale
        private readonly Dictionary<string, long> _sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        // Le dossier Telechargements de Windows (l'utilisateur a pu le deplacer)
        public static string DownloadsFolder()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    var path = key?.GetValue("{374DE290-123F-4565-9164-39C4925E467B}") as string;

                    if (!string.IsNullOrWhiteSpace(path))
                        return Environment.ExpandEnvironmentVariables(path);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("DownloadWatcher | registre : " + ex.Message);
            }

            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        // Les archives deja presentes au depart sont ignorees
        public DownloadWatcher(string folder)
        {
            _folder = folder;

            foreach (FileInfo file in Archives())
                _seen.Add(Stamp(file));
        }

        private IEnumerable<FileInfo> Archives()
        {
            try
            {
                return new DirectoryInfo(_folder).GetFiles()
                    .Where(f => f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) || LiveryArchive.Handles(f.Name));
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("DownloadWatcher | " + _folder + " : " + ex.Message);
                return new FileInfo[0];
            }
        }

        private static string Stamp(FileInfo file)
        {
            return file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks;
        }

        // A appeler toutes les 2 secondes. Rend UNE archive nouvelle et complete, ou null.
        public string Next()
        {
            foreach (FileInfo file in Archives())
            {
                try
                {
                    if (file.Length == 0 || _seen.Contains(Stamp(file)))
                        continue;

                    // Firefox / Chrome : le telechargement en cours a un fichier a cote
                    if (File.Exists(file.FullName + ".part") || File.Exists(file.FullName + ".crdownload"))
                        continue;

                    // la taille doit etre la meme qu'au passage precedent
                    long previous;
                    if (!_sizes.TryGetValue(file.FullName, out previous) || previous != file.Length)
                    {
                        _sizes[file.FullName] = file.Length;
                        continue;
                    }

                    // encore ouvert par le navigateur (ou l'antivirus) : on attendra
                    using (new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.None)) { }

                    _seen.Add(Stamp(file));
                    return file.FullName;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            return null;
        }
    }
}

namespace DCE_Manager.UserControls
{
    public class ucDownloads : UserControl
    {
        private readonly DataGridView grid;
        private const string ColAction = "colAction";
        private const string ColFolder = "colFolder";
        private const string ColInstalled = "colInstalled";
        private readonly Label labelInfo = new Label { Dock = DockStyle.Bottom, Height = 72, Padding = new Padding(8, 4, 8, 0) };
        private readonly FlowLayoutPanel buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 74, Padding = new Padding(4) };

        // Barre du haut : la meme dans les 4 onglets (Check / Get, Liveries / Mods)
        private readonly Panel topBar = new Panel { Dock = DockStyle.Top, Height = 34 };
        private readonly Button buttonRefresh = new Button { Text = "Refresh", Width = 80, Height = 26, Location = new Point(8, 4) };
        private readonly CheckBox checkMissing = new CheckBox { Text = "Show only what is missing", Checked = true, AutoSize = true, Location = new Point(95, 8) };
        private readonly Label labelSummary = new Label { AutoSize = true, Location = new Point(290, 9) };

        // Attente d'un fichier dans Telechargements (apres un clic sur une page)
        private readonly System.Windows.Forms.Timer _timer = new System.Windows.Forms.Timer { Interval = 2000 };
        private DownloadWatcher _watcher;
        private MissingLivery _target;          // skin de la derniere page ouverte
        private DateTime _watchUntil;
        private string _info = "";             // texte normal sous le tableau

        private string _campaign = "";
        private List<MissingLivery> _all = new List<MissingLivery>();        // toutes les livrees de la campagne
        private List<MissingLivery> _missing = new List<MissingLivery>();    // celles qui manquent (pour l'installation)
        private bool _busy;
        private int _request;
        private LiveryModPacks _packs = new LiveryModPacks();     // packs de mods de la campagne (Get Mods)
        private Font _boldFont;

        private static readonly Color PackBack = Color.FromArgb(212, 222, 236);
        private static readonly Color MemberBack = Color.FromArgb(240, 245, 252);

        private static string CampaignsRoot
        {
            get { return ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns"; }
        }

        public ucDownloads()
        {
            Dock = DockStyle.Fill;

            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            AddColumn("Aircraft", 130);
            grid.Columns[0].DefaultCellStyle.Padding = Campaign_Edit_Grid_Sort.TagPadding;     // la place de l'etiquette VWV / VSN / M
            grid.CellPainting += Grid_CellPaintingAircraft;
            AddColumn("Livery", 170);
            grid.Columns[1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;     // plusieurs livrees : une par ligne
            AddColumn("Author", 100);
            AddColumn("Why", 110);
            AddColumn("Installed", 70);
            grid.Columns[grid.Columns.Count - 1].Name = ColInstalled;
            AddColumn("Source", 110);
            AddColumn("Notes", 160);
            grid.Columns[grid.Columns.Count - 1].DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.Columns.Add(new DataGridViewButtonColumn { Name = ColAction, HeaderText = "What to do", Width = 170 });
            // apres "What to do" : les lignes sont remplies par position, on ne decale rien
            grid.Columns.Add(new DataGridViewButtonColumn { Name = ColFolder, HeaderText = "", Width = 55, ToolTipText = "Opens the folder of this livery in Windows Explorer (the parent folder if it is not installed)." });

            _timer.Tick += (s, e) => CheckDownloads();
            AddButton("Copy name", () => CopyName());
            AddButton("Install a file...", () => PickAndInstall());
            AddButton("Liveries folder", () => OpenLiveriesFolder());
            AddButton("Import links...", () => ImportLinks());

            topBar.Controls.Add(buttonRefresh);
            topBar.Controls.Add(checkMissing);
            topBar.Controls.Add(labelSummary);
            checkMissing.CheckedChanged += (s, e) => { if (!_busy) FillGrid(); };
            buttonRefresh.Click += (s, e) => { if (!_busy) LoadCampaign(_campaign); };

            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy name", null, (s, e) => CopyName());
            menu.Items.Add("Search on the web", null, (s, e) => SearchOnWeb());
            menu.Items.Add("Open page", null, (s, e) => OpenPage());
            menu.Opening += (s, e) => { if (Selected == null) e.Cancel = true; };
            grid.ContextMenuStrip = menu;
            Disposed += (s, e) => menu.Dispose();

            // Le clic droit selectionne d'abord la ligne sous la souris
            grid.CellMouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                    grid.CurrentCell = grid[e.ColumnIndex, e.RowIndex];
            };
            grid.CellContentClick += Grid_CellContentClick;
            grid.CellDoubleClick += (s, e) =>
            {
                // le bouton reagit deja au simple clic
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name == ColAction || grid.Columns[e.ColumnIndex].Name == ColFolder || Selected == null)
                    return;

                if (LiveryDownloads.Links(Selected.Link).Count > 0)
                    OpenPage();
                else if (!AllInstalled(SelectedGroup))
                    SearchOnWeb();
            };
            grid.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C)
                {
                    CopyName();
                    e.Handled = true;
                }
            };

            // Glisser-deposer (ne marche pas si DCE_Manager est lance "en administrateur" : il reste le bouton)
            grid.AllowDrop = true;
            grid.DragEnter += OnDragEnter;
            grid.DragDrop += OnDragDrop;

            // le Fill est ajoute AVANT les Bottom et le Top
            Controls.Add(grid);
            Controls.Add(topBar);
            Controls.Add(labelInfo);
            Controls.Add(buttons);
        }

        private void AddColumn(string header, int width)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = header, Width = width, ReadOnly = true });
        }

        private void AddButton(string text, Action action)
        {
            var button = new Button { Text = text, AutoSize = true, Height = 28 };
            button.Click += (s, e) => action();
            buttons.Controls.Add(button);
        }

        // Une ligne = un fichier a telecharger : une ou plusieurs livrees
        private List<MissingLivery> SelectedGroup
        {
            get { return grid.CurrentRow?.Tag as List<MissingLivery>; }
        }

        private MissingLivery Selected
        {
            get { return SelectedGroup?[0]; }
        }

        private static bool AllInstalled(List<MissingLivery> group)
        {
            return group != null && group.All(x => x.Installed);
        }

        public async void LoadCampaign(string campaignName)
        {
            if (_campaign != (campaignName ?? ""))
                StopWatching();

            _campaign = campaignName ?? "";
            int request = ++_request;

            _all = new List<MissingLivery>();
            _missing = new List<MissingLivery>();
            _packs = new LiveryModPacks();
            grid.Rows.Clear();
            labelSummary.Text = "";

            if (_campaign == "")
            {
                ShowWait(false);
                return;
            }

            labelInfo.Text = "Looking for the liveries of this campaign...";
            ShowWait(true);

            try
            {
                string root = CampaignsRoot;
                string name = _campaign;
                string saved = ParamConf.PATH_SavedGames_DCS;
                LiveryModPacks packs = null;
                List<MissingLivery> found = await Task.Run(() =>
                {
                    packs = LiveryDownloads.ModPacks(root, name, saved);
                    return LiveryDownloads.FindAll(root, name);
                });

                if (IsDisposed || request != _request)
                    return;

                _packs = packs ?? _packs;
                _all = found;
                _missing = found.Where(x => !x.Installed).ToList();
                FillGrid();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloads | " + _campaign + " : " + ex);

                if (!IsDisposed && request == _request)
                    labelInfo.Text = "The campaign could not be read: " + ex.Message;
            }
            finally
            {
                // si une autre recherche a ete demandee entre temps, c'est elle qui arretera le sablier
                if (request == _request)
                    ShowWait(false);
            }
        }

        private Form _waitForm;     // fenetre qui affiche le sablier

        // Sablier pendant l'affichage de la liste
        private void ShowWait(bool wait)
        {
            if (wait)
                _waitForm = FindForm();

            if (_waitForm != null && !_waitForm.IsDisposed)
                _waitForm.UseWaitCursor = wait;

            Cursor.Current = wait ? Cursors.WaitCursor : Cursors.Default;
        }

        private void FillGrid()
        {
            if (_boldFont == null)
                _boldFont = new Font(grid.Font, FontStyle.Bold);

            grid.Rows.Clear();

            Campaign_Edit_Grid_Sort.ReadModFolders();

            // avions puis helicopteres, noms propres (voir Campaign_Edit_Grid_Sort.cs)
            var natural = new Campaign_Edit_Grid_Sort.NaturalComparer();

            // une famille = les livrees qui se telechargent avec le meme lien. Seule : une ligne simple.
            // Plusieurs : une ligne d'en-tete (un seul bouton), ses livrees dessous (comme les packs de Get Mods)
            List<List<MissingLivery>> families = _all
                .GroupBy(x => LiveryDownloads.FileKey(x.Link, x.Folder + "|" + x.Name), StringComparer.OrdinalIgnoreCase)
                .Select(g => g.ToList())
                .ToList();

            // ce qui manque d'abord, puis ce qui est installe
            IEnumerable<List<MissingLivery>> singles = Campaign_Edit_Grid_Sort.OrderByAircraft(
                    families.Where(g => g.Count == 1 && (!checkMissing.Checked || !g[0].Installed)).OrderBy(g => g[0].Installed ? 1 : 0), g => g[0].Type)
                .ThenBy(g => g[0].Name, natural);

            // un groupe incomplet reste visible en entier
            var groups = families.Where(g => g.Count > 1 && (!checkMissing.Checked || g.Any(x => !x.Installed)))
                .Select(g => new { Name = GroupName(g), Members = g })
                .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (List<MissingLivery> single in singles)
                AddRow(single);

            foreach (var group in groups)
            {
                AddHeaderRow(group.Name, group.Members);

                foreach (MissingLivery m in Campaign_Edit_Grid_Sort.OrderByAircraft(group.Members.Where(x => !checkMissing.Checked || !x.Installed), x => x.Type).ThenBy(x => x.Name, natural))
                    AddMemberRow(m);
            }

            int missing = _missing.Count;
            labelSummary.Text = _all.Count + " livery(ies) in this campaign: " + (_all.Count - missing) + " installed, " + missing + " missing.";

            _info = missing == 0
                ? "No livery is missing for this campaign."
                : missing + " livery(ies) missing. Open the page and download in your browser.\r\n"
                  + "DCE_Manager watches your Downloads folder and asks before it installs.\r\n"
                  + "You can also click \"Install a file...\" or drop a .zip, .7z, .rar (or folder) on the list.";
            ShowInfo();
        }

        // Le site du lien ("DCS User Files" pour les fichiers du site de DCS)
        private static string SourceOf(List<string> links)
        {
            if (links.Count == 0)
                return "(no link)";

            string host = new Uri(links[0]).Host;
            return host.EndsWith("digitalcombatsimulator.com", StringComparison.OrdinalIgnoreCase) ? "DCS User Files" : host;
        }

        // Etiquette de l'aeronef (VWV, VSN, M ou rien). Si le mod de cet aeronef est dans un pack de Get Mods
        // dont le nom contient VWV ou VSN, c'est ce pack qui compte (deux mods peuvent avoir le meme avion : A-37 VWV et A-37 Commission).
        private string BadgeOf(MissingLivery m)
        {
            string pack;

            if (_packs.ByType.TryGetValue(m.Type, out pack))
            {
                if (pack.IndexOf("VWV", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "VWV";

                if (pack.IndexOf("VSN", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "VSN";
            }

            return Campaign_Edit_Grid_Sort.Badge(m.Type);
        }

        // Nom d'un groupe : le pack de Get Mods qui a ce lien ; sinon le pack des mods de ses aeronefs ;
        // sinon l'etiquette VWV / VSN la plus frequente ; sinon le site
        private string GroupName(List<MissingLivery> group)
        {
            List<string> links = LiveryDownloads.Links(group[0].Link);

            foreach (string link in links)
            {
                string pack;

                if (_packs.ByLink.TryGetValue(LinkTools.Key(link), out pack))
                    return pack;
            }

            string byType = group.Select(x => { string pack; return _packs.ByType.TryGetValue(x.Type, out pack) ? pack : ""; })
                .Where(n => n != "")
                .GroupBy(n => n).OrderByDescending(g => g.Count())
                .Select(g => g.Key).FirstOrDefault();

            if (byType != null)
                return byType;

            string badge = group.Select(x => BadgeOf(x))
                .Where(b => b == "VWV" || b == "VSN")
                .GroupBy(b => b).OrderByDescending(g => g.Count())
                .Select(g => g.Key).FirstOrDefault();

            return badge != null ? "[" + badge + "]" : SourceOf(links);
        }

        // "Yes" / "No" / "3/12"
        private static string StateOf(List<MissingLivery> group)
        {
            int done = group.Count(x => x.Installed);
            return done == group.Count ? "Yes" : done == 0 ? "No" : done + "/" + group.Count;
        }

        private void ColorState(DataGridViewRow row, string state)
        {
            row.Cells[ColInstalled].Style.ForeColor = state == "Yes" ? Color.DarkGreen : state == "No" ? Color.Firebrick : Color.DarkOrange;
        }

        // Ligne d'en-tete d'un groupe : un seul bouton pour tout le groupe
        private void AddHeaderRow(string name, List<MissingLivery> group)
        {
            List<string> links = LiveryDownloads.Links(group[0].Link);
            bool installed = AllInstalled(group);
            string state = StateOf(group);

            int i = grid.Rows.Add(
                name,
                checkMissing.Checked ? group.Count(x => !x.Installed) + " missing of " + group.Count : group.Count + " liveries",
                string.Join(", ", group.Select(x => x.Author).Where(a => a != "").Distinct()),
                string.Join(", ", group.SelectMany(x => x.Squads).Distinct()),
                state, SourceOf(links),
                string.Join(" | ", group.Select(x => x.Notes).Where(n => n != "").Distinct()),
                installed ? (links.Count > 0 ? "Installed - visit page" : "")
                : links.Count > 1 ? "Open " + links.Count + " pages"
                : links.Count == 1 ? "Open page"
                : "Search on the web");
            DataGridViewRow row = grid.Rows[i];
            row.Tag = group;
            row.Cells[ColFolder] = new DataGridViewTextBoxCell();       // les livrees du groupe sont dessous : chacune a son bouton
            row.DefaultCellStyle.BackColor = PackBack;
            row.DefaultCellStyle.Font = _boldFont;
            row.Cells[0].ToolTipText = "One download for all these liveries.";
            ColorState(row, state);

            if (links.Count > 0)
                row.Cells[ColAction].ToolTipText = string.Join("\r\n", links)
                    + (installed ? "" : "\r\n\r\nDownload in your browser: DCE_Manager will see the file.");
            else if (installed)
                row.Cells[ColAction] = new DataGridViewTextBoxCell { Value = "" };
        }

        // Une livree d'un groupe : le bouton est sur la ligne d'en-tete
        private void AddMemberRow(MissingLivery m)
        {
            int i = grid.Rows.Add(
                Campaign_Edit_Grid_Sort.DisplayName(m.Type), m.Name, m.Author,
                string.Join(", ", m.Squads.Distinct()),
                m.Installed ? "Yes" : "No", "", m.Notes,
                m.Installed ? "Installed" : "Download the pack (line above)");
            DataGridViewRow row = grid.Rows[i];
            row.Tag = new List<MissingLivery> { m };
            row.Cells[ColFolder].Value = "Folder";
            row.DefaultCellStyle.BackColor = MemberBack;
            row.Cells[0].Tag = BadgeOf(m);                                                // etiquette dessinee a droite
            row.Cells[0].ToolTipText = m.Type;                                            // vrai nom
            row.Cells[0].Style.Padding = new Padding(18, 0, Campaign_Edit_Grid_Sort.TagPadding.Right, 0);
            ColorState(row, m.Installed ? "Yes" : "No");
            row.Cells[ColAction] = new DataGridViewTextBoxCell { Value = m.Installed ? "Installed" : "Download the pack (line above)" };
        }

        // Une livree seule (son propre lien, ou pas de lien)
        private void AddRow(List<MissingLivery> group)
        {
            MissingLivery m = group[0];
            List<string> links = LiveryDownloads.Links(m.Link);
            bool installed = AllInstalled(group);

            string source = SourceOf(links);

            string action = installed ? (links.Count > 0 ? "Installed - visit page" : "")
                          : links.Count > 1 ? "Open " + links.Count + " pages"
                          : links.Count == 1 ? "Open page"
                          : "Search on the web";
            string note = "";     // texte simple a la place du bouton

            if (m.Reason == "Official")
            {
                source = "DCS";
                if (links.Count == 0) note = installed ? "Installed" : "Needs the DCS module";
            }
            else if (m.Reason == "InMod")
            {
                if (links.Count == 0) { source = "Aircraft mod"; note = installed ? "Installed" : "Install the aircraft mod"; }
            }

            if (installed && note == "" && links.Count == 0)
                note = "Installed";

            string state = installed ? "Yes" : "No";

            int i = grid.Rows.Add(
                Campaign_Edit_Grid_Sort.DisplayName(m.Type),
                m.Name,
                m.Author,
                string.Join(", ", m.Squads.Distinct()),
                state, source,
                m.Notes,
                action);
            DataGridViewRow row = grid.Rows[i];
            row.Tag = group;
            row.Cells[ColFolder].Value = "Folder";
            row.Cells[0].Tag = BadgeOf(m);                                                // etiquette dessinee a droite
            row.Cells[0].ToolTipText = m.Type;                                            // vrai nom
            ColorState(row, state);

            if (note != "")
                row.Cells[ColAction] = new DataGridViewTextBoxCell { Value = note };
            else if (links.Count > 0)
                row.Cells[ColAction].ToolTipText = string.Join("\r\n", links)
                    + (installed ? "" : "\r\n\r\nDownload in your browser: DCE_Manager will see the file.");
            else if (installed)
                row.Cells[ColAction] = new DataGridViewTextBoxCell { Value = "" };
        }

        private void Grid_CellPaintingAircraft(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != 0)
                return;

            string badge = grid.Rows[e.RowIndex].Cells[0].Tag as string;

            if (!string.IsNullOrEmpty(badge))
                Campaign_Edit_Grid_Sort.PaintBadge(e, badge);
        }

        private void ShowInfo()
        {
            labelInfo.Text = _watcher == null ? _info : _info + "\r\nWaiting for the file of \"" + _target.Name + "\" in your Downloads folder...";
        }

        // Surveille Telechargements pendant 30 minutes apres un clic sur une page
        private void StartWatching(MissingLivery skin)
        {
            if (_watcher == null)
                _watcher = new DownloadWatcher(DownloadWatcher.DownloadsFolder());

            _target = skin;
            _watchUntil = DateTime.Now.AddMinutes(30);
            _timer.Start();
            ShowInfo();
        }

        private void StopWatching()
        {
            _timer.Stop();
            _watcher = null;
            _target = null;
        }

        private void CheckDownloads()
        {
            if (_busy)
                return;

            if (DateTime.Now > _watchUntil)
            {
                StopWatching();
                ShowInfo();
                return;
            }

            string file = _watcher.Next();

            if (file == null)
                return;

            // tout est bloque pendant la question : le minuteur n'en posera pas une deuxieme
            SetBusy(true);
            bool yes = Confirm("New file in your Downloads folder:\r\n" + Path.GetFileName(file)
                + "\r\n\r\nInstall it? (last page opened: \"" + _target.Name + "\")");
            SetBusy(false);

            if (yes)
                InstallAll(new[] { file }, _target);
        }

        private void CopyName()
        {
            if (Selected == null)
                return;

            try
            {
                Clipboard.SetText(string.Join("\r\n", SelectedGroup.Select(m => m.Name)));
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloads | CopyName : " + ex.Message);
            }
        }

        private void SearchOnWeb()
        {
            if (Selected == null)
                return;

            StartWatching(Selected);
            Open("https://www.google.com/search?q=" + Uri.EscapeDataString("DCS livery " + Selected.Type + " " + Selected.Name));
        }

        // Ouvre la page (ou toutes les pages) de la skin selectionnee
        private void OpenPage()
        {
            if (Selected == null)
                return;

            if (LiveryDownloads.Links(Selected.Link).Count == 0)
                MessageBox.Show("No download link is known for this livery.\r\nUse \"Search on the web\".", "Downloads");
            else
            {
                // deja installee : on ne surveille pas les telechargements
                if (!AllInstalled(SelectedGroup))
                    StartWatching(Selected);

                LiveryDownloads.OpenLinks(Selected.Link);
            }
        }

        // Bouton de la colonne "What to do"
        private void Grid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (!_busy && e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == ColFolder)
            {
                var group = grid.Rows[e.RowIndex].Tag as List<MissingLivery>;

                if (group != null && group.Count > 0 && grid[e.ColumnIndex, e.RowIndex] is DataGridViewButtonCell)
                    FolderOpener.Hint(grid, FolderOpener.OpenLivery(group[0].Folder != "" ? group[0].Folder : group[0].Type, group[0].Name, ""));

                return;
            }

            if (_busy || e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != ColAction
                || !(grid[e.ColumnIndex, e.RowIndex] is DataGridViewButtonCell))
                return;

            grid.CurrentCell = grid[e.ColumnIndex, e.RowIndex];

            if (LiveryDownloads.Links(Selected.Link).Count == 0)
                SearchOnWeb();
            else
                OpenPage();
        }

        private void OpenLiveriesFolder()
        {
            try
            {
                Directory.CreateDirectory(LiveryDownloads.LiveriesRoot);
                Open(LiveryDownloads.LiveriesRoot);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloads | OpenLiveriesFolder : " + ex.Message);
            }
        }

        private static void Open(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloads | ouverture impossible : " + target + " : " + ex.Message);
            }
        }

        // Ajoute les liens et auteurs d'un fichier Required_downloads.tsv recu (rien n'est ecrase)
        private void ImportLinks()
        {
            using (var dialog = new OpenFileDialog { Title = "Import links", Filter = "Download list (*.tsv)|*.tsv|All files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                string report = LiveryLicenses.ImportDownloadsFile(dialog.FileName);
                MessageBox.Show(report + "\r\n\r\nNothing existing was overwritten.", "Import links");
            }

            LoadCampaign(_campaign);
        }

        private void PickAndInstall()
        {
            using (var dialog = new OpenFileDialog { Title = "Install a livery", Filter = "Livery files (*.zip;*.7z;*.rar)|*.zip;*.7z;*.rar|All files (*.*)|*.*", Multiselect = true })
            {
                if (dialog.ShowDialog(FindForm()) == DialogResult.OK)
                    InstallAll(dialog.FileNames, Selected);
            }
        }

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = !_busy && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];

            // on rend la main a l'explorateur avant d'ouvrir des fenetres
            if (paths != null)
                BeginInvoke(new Action(() => InstallAll(paths, Selected)));
        }

        // selected : la skin visee (ligne selectionnee, ou derniere page ouverte)
        private async void InstallAll(string[] paths, MissingLivery selected)
        {
            if (_busy || _campaign == "")
                return;

            SetBusy(true);

            try
            {
                if (string.IsNullOrWhiteSpace(ParamConf.PATH_SavedGames_DCS))
                    return;

                var wanted = new List<MissingLivery>(_missing);

                // 2eme partie d'une skin : sa ligne a pu disparaitre apres la 1ere
                if (selected != null && !wanted.Any(m => m.Folder == selected.Folder && m.Name == selected.Name))
                    wanted.Add(selected);

                foreach (string path in paths)
                {
                    labelInfo.Text = "Installing " + Path.GetFileName(path) + "...";

                    Func<string, bool> ask = question => (bool)Invoke(new Func<bool>(() =>
                        MessageBox.Show(question, "Downloads", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes));

                    bool done;
                    string report = await Task.Run(() => LiveryDownloads.Install(path, wanted, selected, ask, out done));

                    MessageBox.Show(Path.GetFileName(path) + "\r\n\r\n" + report, "Downloads");
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloads | installation : " + ex);
                MessageBox.Show("The file could not be installed: " + ex.Message, "Downloads");
            }
            finally
            {
                SetBusy(false);
                LoadCampaign(_campaign);
            }
        }

        // Pendant un travail les boutons sont grises
        private void SetBusy(bool busy)
        {
            _busy = busy;

            foreach (Control control in buttons.Controls)
                control.Enabled = !busy;

            buttonRefresh.Enabled = !busy;
            checkMissing.Enabled = !busy;
        }

        private bool Confirm(string text)
        {
            return MessageBox.Show(text, "Downloads", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                _timer.Dispose();

            base.Dispose(disposing);
        }
    }

    // ---- Branchement sur le panneau de droite de la campagne ----
    // Appele par BuildExportTab et RefreshExportTab (ucExportCheck.cs) : rien a changer dans ucCampaign.cs
    public partial class ucCampaign
    {
        private TabPage _downloadsTab;
        private ucDownloads _downloadsView;
        private string _downloadsCampaign = "";

        private void BuildDownloadsTab()
        {
            _downloadsTab = new TabPage("Downloads") { UseVisualStyleBackColor = true };
            _downloadsView = new ucDownloads();
            _downloadsTab.Controls.Add(_downloadsView);

            CampaignTab.Selected += (s, e) =>
            {
                if (CampaignTab.SelectedTab != _downloadsTab)
                    return;

                panel_but_monitoring_campaign.Visible = false;
                _downloadsView.LoadCampaign(_downloadsCampaign);
            };
        }

        private void RefreshDownloadsTab(string campaignName)
        {
            _downloadsCampaign = campaignName ?? "";

            if (_downloadsCampaign == "")
            {
                CampaignTab.TabPages.Remove(_downloadsTab);
                return;
            }

            if (!CampaignTab.TabPages.Contains(_downloadsTab))
                CampaignTab.TabPages.Add(_downloadsTab);

            if (CampaignTab.SelectedTab == _downloadsTab)
                _downloadsView.LoadCampaign(_downloadsCampaign);
        }
    }
}
