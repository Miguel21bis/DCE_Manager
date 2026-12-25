using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using static DCE_Manager.Utils.FormUtils;

namespace DCE_Manager
{
    // Ce que l'utilisateur a choisi dans CampaignExportOptions_Form
    internal class ExportOptions
    {
        public bool Campaign = true;
        public bool Liveries = true;
        public bool Doc = true;
        public bool SeparateLiveries;
        public long MaxBytes;            // 0 = pas de limite
    }

    internal enum LiveryState { Packed, Forbidden, InMod, Missing, Official }

    // Une livree utilisee par la campagne
    internal class ExportLivery
    {
        public string Type;
        public string Folder;            // dossier d'avion sous Liveries\
        public string Name;
        public string Path;              // dossier ou .zip
        public bool IsZip;
        public long Bytes;
        public LiveryLicenseEntry License;     // null : livree DCS, ou introuvable et jamais vue
        public List<string> Squads = new List<string>();
        public bool Official;
        public bool Found;
        public bool OnlyActive;          // ligne d'information : dans Active, pas dans Init
        public string ActiveName = "";   // Active ecrit le nom un peu autrement (espaces)

        // Ce que l'export en fera (recalcule : l'utilisateur peut changer les droits ou "In a mod")
        public LiveryState State
        {
            get
            {
                if (Official) return LiveryState.Official;
                if (License != null && License.IsInMod) return LiveryState.InMod;
                if (!Found) return LiveryState.Missing;
                return License.EffectiveStatus == LiveryLicenses.StatusForbidden ? LiveryState.Forbidden : LiveryState.Packed;
            }
        }

        // Ce que disait deja la liste de la campagne (Doc\Required_downloads.tsv), utile sur un autre PC
        public string ListedLink = "";
        public string ListedAuthor = "";
        public string ListedReason = "";

        // Sans saisie sur ce PC : la liste de la campagne, sinon ce que le scan a trouve
        public string AutoLink
        {
            get { return ListedLink != "" ? ListedLink : (License?.DetectedLinks ?? "").Split(';')[0].Trim(); }
        }

        public string AutoAuthor
        {
            get { return ListedAuthor != "" ? ListedAuthor : (License?.DetectedAuthor ?? ""); }
        }

        // La saisie est prioritaire, "-" = rien
        public string Link
        {
            get
            {
                string typed = (License?.Link ?? "").Trim();
                return typed == "-" ? "" : (typed != "" ? typed : AutoLink);
            }
        }

        public string Author
        {
            get
            {
                string typed = (License?.Author ?? "").Trim();
                return typed == "-" ? "" : (typed != "" ? typed : AutoAuthor);
            }
        }
    }

    // Ce qui existe pour cette campagne, calcule avant l'export
    internal class ExportPlan
    {
        public long CampaignBytes;       // sans Doc
        public long DocBytes;
        public List<ExportLivery> Rows = new List<ExportLivery>();    // toutes les livrees de la campagne (Init)

        // Seulement dans Active : elles ne partiront pas (lignes grisees dans Export Check)
        public List<ExportLivery> ActiveOnly = new List<ExportLivery>();

        public List<ExportLivery> Liveries { get { return Rows.Where(r => r.State == LiveryState.Packed).ToList(); } }
        public List<ExportLivery> Forbidden { get { return Rows.Where(r => r.State == LiveryState.Forbidden).ToList(); } }
        public List<ExportLivery> Missing { get { return Rows.Where(r => r.State == LiveryState.Missing).ToList(); } }
        public List<ExportLivery> InMod { get { return Rows.Where(r => r.State == LiveryState.InMod).ToList(); } }
        public List<ExportLivery> Official { get { return Rows.Where(r => r.State == LiveryState.Official).ToList(); } }

        public List<string> Notes = new List<string>();
    }

    internal class ExportResult
    {
        public List<string> Files = new List<string>();
        public List<string> Report = new List<string>();
    }

    // Empaquette une campagne installée dans un ou plusieurs .zip distribuables.
    // Active / Debug / Debriefing sont vides dans le paquet. Les livrées custom utilisées par les squads
    // de Init (la campagne qui part) sont embarquées, jamais les avions/mods ni les livrées officielles du jeu.
    // Les livrées interdites de diffusion (ou introuvables) sont listées dans Doc\Liveries_not_included.txt.
    // Si tout ne tient pas dans la taille demandée : un zip pour la campagne, un ou plusieurs zips de livrées.
    // Chaque zip est un zip normal ; DCE_Manager les installe ensemble (voir CampaignLiveryPackages).
    internal static class CampaignExporter
    {
        public const string BuildTag = "CampaignExporter build 2026-12-14 a";
        public const string MarkerName = "DCE_Manager_package.txt";
        public const string NotIncludedName = "Required_downloads.txt";
        private const string OldListName = "Liveries_not_included.txt";

        private static readonly string[] FoldersToEmpty = { "Active", "Debug", "Debriefing" };

        // Fichiers déposés par DCS à la racine du dossier de campagne à la fin d'une mission.
        // Ils appartiennent à la partie en cours de l'auteur : jamais dans un paquet distribué.
        private static readonly string[] EndOfMissionFiles =
        {
            "camp_status.lua", "MissionEventsLog.lua", "scen_destroyed.lua", "zoneSAR.lua", "Mission_LL_Positions.lua"
        };

        public static string SizeText(long bytes)
        {
            return bytes == 0 ? "0 MB" : Math.Max(1, (long)Math.Ceiling(bytes / 1048576.0)) + " MB";
        }

        // Fichiers du dossier de campagne qui partent dans le paquet (Doc compris)
        private static List<string> CampaignFiles(string campaignPath)
        {
            return Directory.GetFiles(campaignPath, "*", SearchOption.AllDirectories)
                .Where(f => !IsInEmptiedFolder(campaignPath, f) && !IsEndOfMissionFile(campaignPath, f))
                // ces deux fichiers sont refaits à chaque export
                .Where(f => !Path.GetFileName(f).Equals(MarkerName, StringComparison.OrdinalIgnoreCase)
                         && !Path.GetFileName(f).Equals(NotIncludedName, StringComparison.OrdinalIgnoreCase)
                         && !Path.GetFileName(f).Equals(OldListName, StringComparison.OrdinalIgnoreCase)
                         && !Path.GetFileName(f).Equals(LiveryDownloads.ManifestName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        // Fichiers "satellites", à côté du dossier de campagne
        private static List<string> SatelliteFiles(string campaignsRoot, string nameCamp)
        {
            return new[] { nameCamp + "_first.miz", nameCamp + "_ongoing.miz", nameCamp + ".cmp", nameCamp + ".png" }
                .Select(n => Path.Combine(campaignsRoot, n))
                .Where(File.Exists)
                .ToList();
        }

        private static long FolderBytes(string folder)
        {
            return Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
        }

        // Cherche les livrées (LiveryFinder), leurs droits (LiveryLicenses) et les tailles
        public static ExportPlan BuildPlan(string campaignsRoot, string nameCamp, CancellationToken token)
        {
            string campaignPath = Path.Combine(campaignsRoot, nameCamp);

            if (!Directory.Exists(campaignPath))
                throw new DirectoryNotFoundException("Campaign folder not found: " + campaignPath);

            var plan = new ExportPlan();

            foreach (string file in CampaignFiles(campaignPath))
            {
                long size = new FileInfo(file).Length;

                if (IsDirectlyUnderFolder(campaignPath, file, "Doc"))
                    plan.DocBytes += size;
                else
                    plan.CampaignBytes += size;
            }

            plan.CampaignBytes += SatelliteFiles(campaignsRoot, nameCamp).Sum(f => new FileInfo(f).Length);

            var pairs = CollectCampaignLiveries(campaignPath);

            if (pairs.Count == 0)
            {
                plan.ActiveOnly = FindActiveOnly(campaignPath, pairs, plan.Rows);
                return plan;
            }

            // Table type -> dossier du module (Data_divers), lue une fois par CampaignLuaLoader.
            CampaignLuaData luaData = CampaignLuaData.Current;

            if (luaData == null || luaData.FolderModName == null || luaData.FolderModName.Count == 0)
            {
                plan.Notes.Add("Note: the aircraft folder names (UTIL_Data.lua) are not loaded, raw type names were used instead. " +
                               "Some custom liveries stored under another folder name may have been missed.");
            }

            Dictionary<string, LiveryLicenseEntry> licenses = LiveryLicenses.Load();
            var finderCache = new Dictionary<string, List<LiveryChoice>>(StringComparer.OrdinalIgnoreCase);
            var done = new Dictionary<string, ExportLivery>(StringComparer.OrdinalIgnoreCase);

            string savedGamesLiveries = Path.Combine((ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"').TrimEnd('\\', '/'), "Liveries");

            foreach (var pair in pairs.Keys.OrderBy(p => p.type).ThenBy(p => p.livery))
            {
                token.ThrowIfCancellationRequested();

                List<LiveryChoice> choices;
                if (!finderCache.TryGetValue(pair.type, out choices))
                {
                    choices = LiveryFinder.Find(pair.type, luaData);
                    finderCache[pair.type] = choices;
                }

                LiveryChoice choice = choices.FirstOrDefault(c => string.Equals(c.Name, pair.livery, StringComparison.OrdinalIgnoreCase));

                // Même livrée atteinte par deux types (ex. F-4E et F-4E-45MC) : une seule ligne
                string rowKey = choice == null ? pair.type + "|" + pair.livery : choice.Path;
                ExportLivery row;

                if (done.TryGetValue(rowKey, out row))
                {
                    row.Squads = row.Squads.Union(pairs[pair]).ToList();
                    continue;
                }

                row = new ExportLivery { Type = pair.type, Name = pair.livery, Folder = pair.type, Squads = new List<string>(pairs[pair]) };
                done[rowKey] = row;
                plan.Rows.Add(row);

                if (choice == null)
                {
                    // Le lien a pu être saisi un jour (onglet Liveries ou Export Check)
                    // (jamais par le seul nom : "IRIAF" existe pour plusieurs avions)
                    LiveryLicenseEntry known;
                    string module;
                    if (!licenses.TryGetValue(LiveryLicenses.MakeKey(pair.type, pair.livery), out known)
                        && luaData?.FolderModName != null && luaData.FolderModName.TryGetValue(pair.type, out module))
                        licenses.TryGetValue(LiveryLicenses.MakeKey(module, pair.livery), out known);

                    row.License = known;
                    if (row.License != null)
                        row.Folder = row.License.Folder;
                    FormUtils.LogRegister("CampaignExporter | livree introuvable : " + pair.type + " / " + pair.livery);
                    continue;
                }

                row.Found = true;
                row.Name = choice.Name;
                row.Path = choice.Path;
                row.IsZip = choice.IsZip;

                if (choice.Official)
                {
                    row.Official = true;
                    continue;
                }

                // Dossier d'avion réel sous Liveries\ (ex. CH-47F), c'est lui qui doit se retrouver dans le zip
                row.Folder = Path.GetFileName(Path.GetDirectoryName(choice.Path));
                string origin = choice.Path.StartsWith(savedGamesLiveries, StringComparison.OrdinalIgnoreCase) ? "Saved Games" : "Mods";

                row.License = LiveryLicenses.GetOrScan(licenses, row.Folder, choice.Name, choice.Path, origin);
                row.Bytes = choice.IsZip ? new FileInfo(choice.Path).Length : FolderBytes(choice.Path);
            }

            // Les livrées vues pour la première fois sont gardées dans le fichier des licences
            // Le calcul peut durer : on reprend ce que l'utilisateur a saisi entre temps, pour ne rien écraser
            foreach (var fresh in LiveryLicenses.Load())
            {
                LiveryLicenseEntry mine;
                if (!licenses.TryGetValue(fresh.Key, out mine))
                {
                    licenses[fresh.Key] = fresh.Value;
                    continue;
                }

                mine.UserStatus = fresh.Value.UserStatus;
                mine.Link = fresh.Value.Link;
                mine.Notes = fresh.Value.Notes;
                mine.InMod = fresh.Value.InMod;
                mine.Author = fresh.Value.Author;
            }

            LiveryLicenses.Save(licenses);

            ReadListed(campaignPath, plan.Rows, licenses);
            DropForgotten(plan.Rows);

            plan.ActiveOnly = FindActiveOnly(campaignPath, pairs, plan.Rows);

            return plan;
        }

        // Reprend les liens et les auteurs deja ecrits dans la liste de la campagne : sans cela,
        // la reecrire depuis un autre PC les perdrait
        private static void ReadListed(string campaignPath, List<ExportLivery> rows, Dictionary<string, LiveryLicenseEntry> licenses)
        {
            List<MissingLivery> listed = LiveryDownloads.ReadManifest(Path.Combine(campaignPath, "Doc", LiveryDownloads.ManifestName));

            foreach (ExportLivery row in rows)
            {
                MissingLivery line = listed.FirstOrDefault(m => string.Equals(m.Name, row.Name, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(m.Type, row.Type, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(m.Folder, row.Folder, StringComparison.OrdinalIgnoreCase)));

                if (line == null)
                    continue;

                row.ListedLink = line.Link.Trim();
                row.ListedAuthor = line.Author.Trim();
                row.ListedReason = line.Reason;

                // livree absente d'ici : son dossier est celui note par la liste
                if (!row.Found && LiveryDownloads.IsSimpleName(line.Folder))
                {
                    row.Folder = line.Folder;

                    LiveryLicenseEntry mine;
                    if (licenses.TryGetValue(LiveryLicenses.MakeKey(row.Folder, row.Name), out mine))
                        row.License = mine;
                }
            }
        }

        // (type, livree) -> squadrons qui l'utilisent. Seulement Init : c'est la campagne que l'on envoie,
        // Active est la partie en cours sur ce PC (dossier vidé à l'export).
        internal static Dictionary<(string type, string livery), List<string>> CollectCampaignLiveries(string campaignPath)
        {
            var pairs = new Dictionary<(string type, string livery), List<string>>();
            CollectLiveryPairsFromOobAirFile(Path.Combine(campaignPath, "Init", "oob_air_init.lua"), pairs);
            return pairs;
        }

        // Les livrées ajoutées dans Active et absentes de Init. On ne signale pas celles qui n'ont
        // rien à envoyer (livrée DCS, "In a mod") ni celles qui partent déjà sous un autre type.
        // Un nom introuvable qui ne diffère d'un nom de Init que par des espaces est noté sur la ligne de Init.
        private static List<ExportLivery> FindActiveOnly(string campaignPath,
            Dictionary<(string type, string livery), List<string>> initPairs, List<ExportLivery> initRows)
        {
            var result = new List<ExportLivery>();
            var activePairs = new Dictionary<(string type, string livery), List<string>>();
            CollectLiveryPairsFromOobAirFile(Path.Combine(campaignPath, "Active", "oob_air.lua"), activePairs);

            if (activePairs.Count == 0)
                return result;

            var inInit = new HashSet<string>(initPairs.Keys.Select(p => p.type + "|" + p.livery), StringComparer.OrdinalIgnoreCase);
            var finderCache = new Dictionary<string, List<LiveryChoice>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, LiveryLicenseEntry> licenses = LiveryLicenses.Load();

            foreach (var pair in activePairs.Keys.OrderBy(p => p.type).ThenBy(p => p.livery))
            {
                if (inInit.Contains(pair.type + "|" + pair.livery))
                    continue;

                List<LiveryChoice> choices;
                if (!finderCache.TryGetValue(pair.type, out choices))
                    finderCache[pair.type] = choices = LiveryFinder.Find(pair.type, CampaignLuaData.Current);

                LiveryChoice choice = choices.FirstOrDefault(c => string.Equals(c.Name, pair.livery, StringComparison.OrdinalIgnoreCase));
                string folder = pair.type;

                if (choice != null)
                {
                    if (choice.Official || initRows.Any(r => string.Equals(r.Path, choice.Path, StringComparison.OrdinalIgnoreCase)))
                        continue;

                    folder = Path.GetFileName(Path.GetDirectoryName(choice.Path));
                }
                else
                {
                    ExportLivery near = initRows.FirstOrDefault(r => string.Equals(r.Type, pair.type, StringComparison.OrdinalIgnoreCase)
                                                                  && NoSpaces(r.Name) == NoSpaces(pair.livery));
                    if (near != null)
                    {
                        near.ActiveName = pair.livery;
                        continue;
                    }
                }

                LiveryLicenseEntry known;
                if (licenses.TryGetValue(LiveryLicenses.MakeKey(folder, pair.livery), out known) && known.IsInMod)
                    continue;

                result.Add(new ExportLivery
                {
                    Type = pair.type, Name = pair.livery, Folder = folder, OnlyActive = true,
                    Found = choice != null, Path = choice?.Path,
                    Squads = new List<string>(activePairs[pair])
                });
            }

            return result;
        }

        // Pour comparer deux noms qui ne different que par les espaces ou les majuscules
        private static string NoSpaces(string name)
        {
            return new string((name ?? "").Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
        }

        // Faut-il des zips de livrées à part ?
        public static bool UseSeparateZips(ExportPlan plan, ExportOptions options)
        {
            if (!options.Liveries)
                return false;

            if (!options.Campaign || options.SeparateLiveries)
                return true;

            long total = plan.CampaignBytes + (options.Doc ? plan.DocBytes : 0) + plan.Liveries.Sum(l => l.Bytes);

            return options.MaxBytes > 0 && total > options.MaxBytes;
        }

        // Répartit les livrées en zips. Tailles non compressées : le zip réel reste sous la limite.
        // Une livrée n'est jamais coupée ; si elle dépasse seule la limite, elle a son propre zip.
        public static List<List<ExportLivery>> MakeGroups(ExportPlan plan, long maxBytes)
        {
            var groups = new List<List<ExportLivery>>();
            long limit = maxBytes > 0 ? maxBytes - maxBytes / 50 : long.MaxValue;   // 2 % de marge pour l'index du zip
            long size = 0;

            foreach (ExportLivery livery in plan.Liveries)
            {
                if (groups.Count == 0 || (size > 0 && size + livery.Bytes > limit))
                {
                    groups.Add(new List<ExportLivery>());
                    size = 0;
                }

                groups[groups.Count - 1].Add(livery);
                size += livery.Bytes;
            }

            return groups;
        }

        // campaignsRoot = dossier "...\Missions\Campaigns". destinationZipPath = zip principal choisi.
        // Si annulation ou erreur : les zips déjà commencés sont supprimés.
        public static ExportResult ExportCampaign(string campaignsRoot, string nameCamp, string destinationZipPath,
            ExportOptions options, ExportPlan plan, Action<CampaignProgressInfo> progress, CancellationToken token)
        {
            string campaignPath = Path.Combine(campaignsRoot, nameCamp);
            var result = new ExportResult();
            var created = new List<string>();

            bool separate = UseSeparateZips(plan, options);
            var groups = separate ? MakeGroups(plan, options.MaxBytes) : new List<List<ExportLivery>>();
            string exportId = Guid.NewGuid().ToString("N");

            long total = (options.Campaign ? plan.CampaignBytes + (options.Doc ? plan.DocBytes : 0) : 0)
                       + (options.Liveries ? plan.Liveries.Sum(l => l.Bytes) : 0);
            long done = 0;

            // Avancement compté en octets : une grosse livrée ne bloque plus la barre
            Action<string, string, long> step = (title, detail, bytes) =>
            {
                token.ThrowIfCancellationRequested();
                done += bytes;
                if (progress == null)
                    return;
                int percent = total <= 0 ? 0 : (int)Math.Min(100, 100 * done / total);
                progress(new CampaignProgressInfo { OverallPercent = percent, OverallText = title, DetailPercent = percent, DetailText = detail });
            };

            FormUtils.LogRegister("CampaignExporter | " + BuildTag + " | Export de '" + nameCamp + "' | campagne=" + options.Campaign
                + " livrees=" + options.Liveries + " doc=" + options.Doc + " max=" + options.MaxBytes + " | zips livrees=" + groups.Count);

            bool listNeeded = HasDownloads(plan, options.Liveries);

            try
            {
                if (options.Campaign)
                {
                    RequiredMods.WriteFull(campaignsRoot, nameCamp, ParamConf.PATH_SavedGames_DCS);     // liste complete des mods dans Doc (onglet Downloads du joueur)

                    using (ZipArchive zip = NewZip(destinationZipPath, created))
                    {
                        AddCampaign(zip, campaignsRoot, nameCamp, options.Doc, step);

                        WriteTextEntry(zip, nameCamp + "/" + MarkerName, MarkerText(nameCamp, exportId, 0, groups.Count));

                        if (listNeeded)
                            WriteTextEntry(zip, nameCamp + "/Doc/" + NotIncludedName, BuildNotIncludedText(nameCamp, plan, options.Liveries));

                        // fichier des liens pour l'onglet Downloads du joueur
                        if (plan.Rows.Count > 0)
                            WriteTextEntry(zip, nameCamp + "/Doc/" + LiveryDownloads.ManifestName, LiveryDownloads.ManifestText(plan));

                        if (options.Liveries && !separate)
                        {
                            foreach (ExportLivery livery in plan.Liveries)
                                AddLivery(zip, livery, step);
                        }
                    }
                }

                string folder = Path.GetDirectoryName(destinationZipPath);
                string baseName = Path.GetFileNameWithoutExtension(destinationZipPath) + (options.Campaign ? "_Liveries" : "");

                for (int i = 0; i < groups.Count; i++)
                {
                    string part = groups.Count > 1 ? "_part" + (i + 1) + "of" + groups.Count : "";
                    string path = Path.Combine(folder, baseName + part + ".zip");

                    using (ZipArchive zip = NewZip(path, created))
                    {
                        WriteTextEntry(zip, MarkerName, MarkerText(nameCamp, exportId, i + 1, groups.Count));

                        if (!options.Campaign && i == 0 && listNeeded)
                            WriteTextEntry(zip, NotIncludedName, BuildNotIncludedText(nameCamp, plan, true));

                        if (!options.Campaign && i == 0)
                            WriteTextEntry(zip, LiveryDownloads.ManifestName, LiveryDownloads.ManifestText(plan));

                        foreach (ExportLivery livery in groups[i])
                            AddLivery(zip, livery, step);
                    }
                }
            }
            catch
            {
                foreach (string path in created)
                {
                    try { File.Delete(path); }
                    catch (Exception ex) { FormUtils.LogRegister("CampaignExporter | zip partiel non supprimé : " + path + " : " + ex.Message); }
                }
                throw;
            }

            result.Files = created;
            result.Report.AddRange(plan.Notes);

            if (options.Liveries)
            {
                int unclear = plan.Liveries.Count(l => l.License.EffectiveStatus == LiveryLicenses.StatusUnclear);
                result.Report.Add(plan.Liveries.Count + " liveries packed" + (unclear > 0 ? " (" + unclear + " with unclear rights)." : "."));
            }

            foreach (ExportLivery l in plan.Forbidden)
                result.Report.Add("NOT included (its license forbids sharing): " + l.Folder + " / " + l.Name + (l.Link == "" ? "  - NO download link, add it in the Export Check tab" : ""));

            foreach (ExportLivery l in plan.Missing)
                result.Report.Add("Not found on this PC, not included: " + l.Type + " / " + l.Name);

            if (plan.InMod.Count > 0)
                result.Report.Add("In a mod, not included: " + string.Join(", ", plan.InMod.Select(l => l.Folder + " / " + l.Name)));

            if (plan.Official.Count > 0)
                result.Report.Add("Official DCS liveries, not included (already in the game): " + string.Join(", ", plan.Official.Select(l => l.Type + " / " + l.Name)));

            if (listNeeded)
                result.Report.Add("The list of what must be downloaded is " + (options.Campaign ? "in Doc\\" : "at the root of the first zip: ") + NotIncludedName + ".");

            if (options.MaxBytes > 0)
            {
                foreach (string path in created.Where(p => new FileInfo(p).Length > options.MaxBytes))
                    result.Report.Add("Bigger than the maximum size (cannot be split): " + Path.GetFileName(path));
            }

            FormUtils.LogRegister("CampaignExporter | Export terminé pour '" + nameCamp + "' | " + string.Join(" ; ", created));

            return result;
        }

        private static ZipArchive NewZip(string path, List<string> created)
        {
            if (File.Exists(path))
                File.Delete(path);

            created.Add(path);
            return ZipFile.Open(path, ZipArchiveMode.Create);
        }

        private static string MarkerText(string nameCamp, string exportId, int part, int liveryZips)
        {
            return "campaign=" + nameCamp + "\r\nexport=" + exportId + "\r\npart=" + part + "\r\nliveryZips=" + liveryZips + "\r\n";
        }

        private static void AddCampaign(ZipArchive zip, string campaignsRoot, string nameCamp, bool includeDoc,
            Action<string, string, long> step)
        {
            string campaignPath = Path.Combine(campaignsRoot, nameCamp);

            foreach (string filePath in CampaignFiles(campaignPath))
            {
                if (!includeDoc && IsDirectlyUnderFolder(campaignPath, filePath, "Doc"))
                    continue;

                string relative = GetRelativePath(campaignPath, filePath);
                step("Packing campaign files...", relative, new FileInfo(filePath).Length);
                zip.CreateEntryFromFile(filePath, nameCamp + "/" + relative.Replace('\\', '/'), CompressionLevel.Optimal);
            }

            // Dossiers VIDES de la campagne : sans entrée explicite, ils disparaissaient du paquet
            foreach (string dirPath in Directory.GetDirectories(campaignPath, "*", SearchOption.AllDirectories))
            {
                if (Directory.EnumerateFileSystemEntries(dirPath).Any())
                    continue;

                string relativeDir = GetRelativePath(campaignPath, dirPath);
                string firstSegment = relativeDir.Split(Path.DirectorySeparatorChar)[0];

                if (FoldersToEmpty.Any(f => string.Equals(f, firstSegment, StringComparison.OrdinalIgnoreCase)))
                    continue;

                if (!includeDoc && string.Equals(firstSegment, "Doc", StringComparison.OrdinalIgnoreCase))
                    continue;

                zip.CreateEntry(nameCamp + "/" + relativeDir.Replace('\\', '/') + "/");
            }

            // Dossiers "session" : présents mais vides
            foreach (string folderName in FoldersToEmpty)
            {
                if (Directory.Exists(Path.Combine(campaignPath, folderName)))
                    zip.CreateEntry(nameCamp + "/" + folderName + "/");
            }

            // Satellites à la racine du zip, pour retomber à côté du dossier de campagne
            foreach (string filePath in SatelliteFiles(campaignsRoot, nameCamp))
            {
                step("Packing campaign files...", Path.GetFileName(filePath), new FileInfo(filePath).Length);
                zip.CreateEntryFromFile(filePath, Path.GetFileName(filePath), CompressionLevel.Optimal);
            }
        }

        private static void AddLivery(ZipArchive zip, ExportLivery livery, Action<string, string, long> step)
        {
            string root = "Liveries/" + livery.Folder + "/";
            string detail = livery.Type + " / " + livery.Name;

            if (livery.IsZip)
            {
                // Copié tel quel (déjà compressé). Le fichier d'information est posé À CÔTÉ :
                // un dossier du même nom masquerait le zip.
                step("Packing liveries...", detail, livery.Bytes);
                zip.CreateEntryFromFile(livery.Path, root + Path.GetFileName(livery.Path), CompressionLevel.NoCompression);
                WriteTextEntry(zip, root + livery.Name + ".DCE_Manager_info.txt", LiveryLicenses.BuildInfoText(livery.License));
            }
            else
            {
                foreach (string filePath in Directory.GetFiles(livery.Path, "*", SearchOption.AllDirectories))
                {
                    long size = new FileInfo(filePath).Length;
                    step("Packing liveries...", detail, size);

                    // un ancien fichier d'information est remplacé
                    if (Path.GetFileName(filePath).Equals("DCE_Manager_info.txt", StringComparison.OrdinalIgnoreCase))
                        continue;

                    zip.CreateEntryFromFile(filePath, root + livery.Name + "/" + GetRelativePath(livery.Path, filePath).Replace('\\', '/'), CompressionLevel.Optimal);
                }

                WriteTextEntry(zip, root + livery.Name + "/DCE_Manager_info.txt", LiveryLicenses.BuildInfoText(livery.License));
            }

            FormUtils.LogRegister("CampaignExporter | livree embarquee : " + livery.Folder + "\\" + livery.Name
                + " | droits = " + livery.License.EffectiveStatus + " | " + livery.Path);
        }

        // Ajoute un petit fichier texte dans le zip (UTF-8)
        private static void WriteTextEntry(ZipArchive zip, string entryName, string text)
        {
            ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);

            using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(true)))
            {
                writer.Write(text);
            }
        }

        // Y a-t-il quelque chose que le joueur devra télécharger ?
        private static bool HasDownloads(ExportPlan plan, bool liveriesPacked)
        {
            return plan.Forbidden.Count > 0 || plan.Missing.Count > 0 || (!liveriesPacked && plan.Liveries.Count > 0);
        }

        // ---- Ecriture automatique de la liste (campaign maker seulement) ----

        private static readonly object _listLock = new object();

        // numero de la derniere demande par campagne : un calcul plus ancien ne doit rien ecraser
        private static readonly Dictionary<string, int> _listRequests = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // liens et auteurs effaces par l'utilisateur : l'ancienne liste ne doit pas les remettre
        private static readonly HashSet<string> _forgottenLinks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> _forgottenAuthors = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static void ForgetListed(string key, bool link, bool author)
        {
            lock (_forgottenLinks)
            {
                if (link) _forgottenLinks.Add(key);
                if (author) _forgottenAuthors.Add(key);
            }
        }

        private static void DropForgotten(List<ExportLivery> rows)
        {
            lock (_forgottenLinks)
            {
                foreach (ExportLivery row in rows)
                {
                    string key = row.License != null ? row.License.Key : LiveryLicenses.MakeKey(row.Folder, row.Name);

                    if (_forgottenLinks.Contains(key)) row.ListedLink = "";
                    if (_forgottenAuthors.Contains(key)) row.ListedAuthor = "";
                }
            }
        }

        private static int NewRequest(string nameCamp)
        {
            lock (_listRequests)
            {
                int number;
                _listRequests.TryGetValue(nameCamp, out number);
                return _listRequests[nameCamp] = number + 1;
            }
        }

        private static bool IsLastRequest(string nameCamp, int number)
        {
            lock (_listRequests)
                return _listRequests[nameCamp] == number;
        }

        // Apres un enregistrement : relit la campagne en arriere-plan puis reecrit la liste, sans message
        public static void AutoWriteDownloadList(string nameCamp)
        {
            if (ParamConf.UserLevel != UserLevel.CampaignMaker || string.IsNullOrEmpty(nameCamp))
                return;

            string root = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns";
            int number = NewRequest(nameCamp);

            Task.Run(() =>
            {
                try
                {
                    ExportPlan plan = BuildPlan(root, nameCamp, CancellationToken.None);
                    WriteIfLast(root, nameCamp, plan, number);
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("CampaignExporter | liste automatique (" + nameCamp + ") : " + ex);
                }
            });
        }

        // Meme chose quand le calcul est deja fait (Export Check)
        public static void AutoWriteDownloadList(string campaignsRoot, string nameCamp, ExportPlan plan)
        {
            if (ParamConf.UserLevel != UserLevel.CampaignMaker || string.IsNullOrEmpty(nameCamp) || plan == null)
                return;

            WriteIfLast(campaignsRoot, nameCamp, plan, NewRequest(nameCamp));
        }

        private static void WriteIfLast(string campaignsRoot, string nameCamp, ExportPlan plan, int number)
        {
            lock (_listLock)
            {
                try
                {
                    // sans le fichier Init, ou sans les noms des dossiers d'avions, la liste serait fausse
                    if (!IsLastRequest(nameCamp, number)
                        || !File.Exists(Path.Combine(campaignsRoot, nameCamp, "Init", "oob_air_init.lua")))
                        return;

                    if (plan.Notes.Count > 0)
                    {
                        FormUtils.LogRegister("CampaignExporter | liste automatique non ecrite : " + plan.Notes[0]);
                        return;
                    }

                    WriteDownloadList(campaignsRoot, nameCamp, plan);
                }
                catch (Exception ex)       // fichier ouvert ailleurs... : ce sera pour la fois suivante
                {
                    FormUtils.LogRegister("CampaignExporter | liste non ecrite (" + nameCamp + ") : " + ex.Message);
                }
            }
        }

        // Écrit la liste dans Doc\ de la campagne. Null = rien à télécharger.
        public static string WriteDownloadList(string campaignsRoot, string nameCamp, ExportPlan plan)
        {
            string docPath = Path.Combine(campaignsRoot, nameCamp, "Doc");
            string path = Path.Combine(docPath, NotIncludedName);

            string manifest = Path.Combine(docPath, LiveryDownloads.ManifestName);

            if (plan.Rows.Count > 0)
            {
                Directory.CreateDirectory(docPath);
                File.WriteAllText(manifest, LiveryDownloads.ManifestText(plan), new UTF8Encoding(true));
            }
            else if (File.Exists(manifest))
            {
                File.Delete(manifest);      // plus aucune livree : l'ancienne liste serait fausse
            }

            if (!HasDownloads(plan, true))
            {
                // une ancienne liste deviendrait fausse
                if (File.Exists(path))
                    File.Delete(path);
                return null;
            }

            Directory.CreateDirectory(docPath);
            File.WriteAllText(path, BuildNotIncludedText(nameCamp, plan, true), new UTF8Encoding(true));
            FormUtils.LogRegister("CampaignExporter | liste des telechargements : " + path);

            return path;
        }

        // Regroupe les livrees qui ont le meme lien (sans lien : chacune de son cote)
        private static IEnumerable<List<ExportLivery>> ByFile(IEnumerable<ExportLivery> liveries)
        {
            return liveries.GroupBy(l => LiveryDownloads.FileKey(l.Link, l.Folder + "|" + l.Name),
                                    StringComparer.OrdinalIgnoreCase)
                           .Select(g => g.ToList());
        }

        // La liste de ce que le joueur doit télécharger lui-même (les mods viendront s'y ajouter)
        private static string BuildNotIncludedText(string nameCamp, ExportPlan plan, bool liveriesPacked)
        {
            var sb = new StringBuilder();
            sb.Append("Downloads needed for the campaign \"" + nameCamp + "\"\r\n");
            sb.Append("=====================================================================\r\n\r\n");
            sb.Append("LIVERIES (skins)\r\n");
            sb.Append("The campaign uses these liveries, they are NOT in the package.\r\n");
            sb.Append("Please download them from their author,\r\n");
            sb.Append("then put them in Saved Games\\DCS\\Liveries\\<aircraft>.\r\n\r\n");

            // Un bloc par fichier a telecharger : les livrees qui ont le meme lien sont ensemble
            Action<List<ExportLivery>, bool> add = (group, realFolder) =>
            {
                Func<ExportLivery, string> folder = l => realFolder ? l.Folder : l.Type;
                ExportLivery first = group[0];

                if (group.Count == 1)
                    sb.Append("- " + folder(first) + " / " + first.Name + "\r\n");
                else
                {
                    List<string> folders = group.Select(folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    sb.Append("- " + string.Join(", ", folders) + " : " + group.Count + " liveries in one file\r\n");

                    foreach (ExportLivery l in group)
                        sb.Append("    " + (folders.Count > 1 ? folder(l) + " / " : "") + l.Name + "\r\n");
                }

                foreach (string author in group.Select(l => l.Author).Where(a => a != "").Distinct())
                    sb.Append("    Author : " + author + "\r\n");

                List<string> links = LiveryDownloads.Links(first.Link);
                if (links.Count == 0)
                    links.Add(string.IsNullOrWhiteSpace(first.Link) ? "(unknown)" : first.Link);

                foreach (string one in links)
                    sb.Append("    Download / author page : " + one + "\r\n");
            };

            if (plan.Forbidden.Count > 0)
                sb.Append("## Sharing not allowed\r\n\r\n");

            foreach (List<ExportLivery> group in ByFile(plan.Forbidden))
            {
                add(group, true);

                if (group.Any(l => !string.IsNullOrEmpty(l.License.UserStatus)))
                    sb.Append("    Set as Forbidden by the exporter.\r\n");

                foreach (string evidence in group.Select(l => l.License.Evidence).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
                    sb.Append("    Found in its files :\r\n      " + evidence.Replace("\n", "\r\n      ") + "\r\n");

                foreach (string notes in group.Select(l => l.License.Notes).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
                    sb.Append("    Notes : " + notes + "\r\n");

                sb.Append("\r\n");
            }

            if (plan.Missing.Count > 0)
                sb.Append("## Not found on the PC of the exporter\r\n\r\n");

            foreach (List<ExportLivery> group in ByFile(plan.Missing))
            {
                add(group, false);
                sb.Append("\r\n");
            }

            if (!liveriesPacked && plan.Liveries.Count > 0)
            {
                sb.Append("## This package has no liveries\r\n\r\n");

                foreach (List<ExportLivery> group in ByFile(plan.Liveries))
                {
                    add(group, true);
                    sb.Append("\r\n");
                }
            }

            return sb.ToString();
        }

        // Lecture Lua autonome, volontairement séparée de Parser_OobAir : celui-ci alimente des
        // listes STATIQUES globales (List_oob_air_Manager), les réutiliser ici écraserait
        // silencieusement la campagne actuellement chargée dans l'UI si ce n'est pas la même.
        // On ne s'intéresse qu'à "type" et "livery", rien d'autre.
        private static void CollectLiveryPairsFromOobAirFile(string filePath, Dictionary<(string type, string livery), List<string>> pairs)
        {
            if (!File.Exists(filePath))
                return;

            LuaObject luaObj;
            try
            {
                luaObj = LuaParser.ParseFile(filePath, "oob_air");
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignExporter | lecture liveries ignorée (" + Path.GetFileName(filePath) + "): " + ex.Message);
                return;
            }

            var sides = luaObj?.luaobj as Dictionary<string, LuaObject>;
            if (sides == null)
                return;

            foreach (var sideEntry in sides) // "blue" / "red"
            {
                var squads = sideEntry.Value.luaobj as Dictionary<string, LuaObject>;
                if (squads == null)
                    continue;

                foreach (var squadEntry in squads)
                {
                    var props = squadEntry.Value.luaobj as Dictionary<string, LuaObject>;
                    if (props == null || !props.ContainsKey("type") || !props.ContainsKey("livery"))
                        continue;

                    string type = props["type"].luaobj?.ToString();
                    if (string.IsNullOrEmpty(type))
                        continue;

                    string squad = props.ContainsKey("name") ? props["name"].luaobj?.ToString() ?? "" : "";
                    object liveryRaw = props["livery"].luaobj;

                    if (liveryRaw is Dictionary<string, LuaObject> liveryDict)
                    {
                        foreach (LuaObject lv in liveryDict.Values)
                            AddPair(pairs, type, lv.luaobj?.ToString(), squad);
                    }
                    else
                    {
                        AddPair(pairs, type, liveryRaw?.ToString(), squad);
                    }
                }
            }
        }

        private static void AddPair(Dictionary<(string type, string livery), List<string>> pairs, string type, string livery, string squad)
        {
            if (string.IsNullOrEmpty(livery))
                return;

            List<string> squads;
            if (!pairs.TryGetValue((type, livery), out squads))
                pairs[(type, livery)] = squads = new List<string>();

            if (squad != "" && !squads.Contains(squad))
                squads.Add(squad);
        }

        // Vrai si le fichier est (directement ou plus profond) dans un des dossiers "session".
        private static bool IsInEmptiedFolder(string campaignPath, string filePath)
        {
            return FoldersToEmpty.Any(f => IsDirectlyUnderFolder(campaignPath, filePath, f));
        }

        // Vrai si le fichier est un des fichiers de fin de mission ET se trouve directement à la racine
        // de la campagne (un fichier du même nom dans un sous-dossier, ex: Doc\, n'est pas concerné).
        private static bool IsEndOfMissionFile(string campaignPath, string filePath)
        {
            string relative = GetRelativePath(campaignPath, filePath);

            return relative.IndexOf(Path.DirectorySeparatorChar) < 0 &&
                   EndOfMissionFiles.Contains(relative, StringComparer.OrdinalIgnoreCase);
        }

        // Vrai si le fichier vit directement sous campaignPath\<folderName>\... (à n'importe
        // quelle profondeur en dessous).
        private static bool IsDirectlyUnderFolder(string campaignPath, string filePath, string folderName)
        {
            string relative = GetRelativePath(campaignPath, filePath);
            string[] segments = relative.Split(Path.DirectorySeparatorChar);

            return segments.Length > 1 && string.Equals(segments[0], folderName, StringComparison.OrdinalIgnoreCase);
        }

        // .NET Framework 4.8 n'a pas Path.GetRelativePath. Avant, on passait par Uri : un nom contenant
        // "%" ou "#" (ex: "100%", "Op #1") était alors mal décodé. Ici, fullPath vient toujours de
        // Directory.GetFiles / GetDirectories sur rootPath : il commence donc par rootPath, on coupe simplement.
        private static string GetRelativePath(string rootPath, string fullPath)
        {
            string rootWithSlash = rootPath.EndsWith(Path.DirectorySeparatorChar.ToString())
                ? rootPath
                : rootPath + Path.DirectorySeparatorChar;

            return fullPath.Substring(rootWithSlash.Length);
        }
    }

    // Installation des zips de livrées créés par CampaignExporter.
    internal static class CampaignLiveryPackages
    {
        // Lit le marqueur d'un zip (null si ce n'est pas un paquet DCE_Manager)
        private static Dictionary<string, string> ReadMarker(string zipPath)
        {
            try
            {
                using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                {
                    ZipArchiveEntry entry = zip.Entries.FirstOrDefault(e =>
                        e.Name == CampaignExporter.MarkerName && e.FullName.Count(c => c == '/') <= 1);

                    if (entry == null)
                        return null;

                    var values = new Dictionary<string, string>();

                    using (var reader = new StreamReader(entry.Open()))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            int p = line.IndexOf('=');
                            if (p > 0)
                                values[line.Substring(0, p)] = line.Substring(p + 1);
                        }
                    }

                    return values.ContainsKey("export") && values.ContainsKey("part") && values.ContainsKey("liveryZips") ? values : null;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignLiveryPackages | zip illisible : " + zipPath + " : " + ex.Message);
                return null;
            }
        }

        // Les zips de livrées du même export, rangés dans le même dossier (part -> chemin)
        private static SortedDictionary<string, string> FindParts(string zipPath, string exportId)
        {
            var parts = new SortedDictionary<string, string>();

            foreach (string path in Directory.GetFiles(Path.GetDirectoryName(zipPath), "*Liveries*.zip"))
            {
                Dictionary<string, string> marker = ReadMarker(path);

                if (marker != null && marker["export"] == exportId && marker["part"] != "0")
                    parts[marker["part"].PadLeft(3, '0')] = path;
            }

            return parts;
        }

        // Zip de livrées seules déposé dans l'onglet Install. false = ce n'en est pas un.
        public static async Task<bool> TryInstallLiveryZipAsync(Form owner, string zipPath, string savedGamesRoot)
        {
            Dictionary<string, string> marker = ReadMarker(zipPath);

            if (marker == null || marker["part"] == "0")
                return false;

            SortedDictionary<string, string> parts = FindParts(zipPath, marker["export"]);
            parts[marker["part"].PadLeft(3, '0')] = zipPath;   // même si le fichier a été renommé

            await InstallAsync(owner, parts.Values.ToList(), marker["liveryZips"], savedGamesRoot);
            return true;
        }

        // Après l'installation d'une campagne : installe ses zips de livrées et montre la liste à télécharger
        public static async Task AfterCampaignImportAsync(Form owner, string zipPath, string savedGamesRoot, string campaignName)
        {
            Dictionary<string, string> marker = ReadMarker(zipPath);

            if (marker != null && marker["liveryZips"] != "0")
            {
                SortedDictionary<string, string> parts = FindParts(zipPath, marker["export"]);
                await InstallAsync(owner, parts.Values.ToList(), marker["liveryZips"], savedGamesRoot);
            }

            await TellMissingAsync(savedGamesRoot, campaignName);
        }

        // Apres un import : dit s'il manque des livrees (le detail est dans l'onglet Downloads)
        private static async Task TellMissingAsync(string savedGamesRoot, string campaignName)
        {
            try
            {
                string root = Path.Combine(savedGamesRoot, "Mods", "tech", "DCE", "Missions", "Campaigns");
                int count = await Task.Run(() => LiveryDownloads.FindMissing(root, campaignName).Count);

                if (count > 0)
                    MessageBox.Show(count + " livery(ies) used by this campaign seem to be missing on this PC.\r\n\r\n"
                        + "Select the campaign, then open the \"Downloads\" tab.", "Liveries", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignLiveryPackages | recherche des livrées manquantes : " + ex.Message);
            }
        }

        private static async Task InstallAsync(Form owner, List<string> zips, string expected, string savedGamesRoot)
        {
            string liveriesRoot = Path.GetFullPath(Path.Combine(savedGamesRoot, "Liveries"));
            bool hasList = false;
            int installed = 0;
            int failed = 0;

            if (zips.Count > 0)
            {
                using (var progressForm = new CampaignProgress_Form("Install liveries"))
                {
                    progressForm.Show(owner);
                    owner.Enabled = false;

                    var progress = new Progress<CampaignProgressInfo>(p => progressForm.UpdateProgress(p));
                    IProgress<CampaignProgressInfo> reporter = progress;

                    try
                    {
                        await Task.Run(() =>
                        {
                            for (int i = 0; i < zips.Count; i++)
                            {
                                try
                                {
                                    using (ZipArchive zip = ZipFile.OpenRead(zips[i]))
                                    {
                                        int n = 0;

                                        foreach (ZipArchiveEntry entry in zip.Entries)
                                        {
                                            n++;

                                            if (entry.FullName == CampaignExporter.NotIncludedName)
                                            {
                                                Directory.CreateDirectory(liveriesRoot);
                                                entry.ExtractToFile(Path.Combine(liveriesRoot, CampaignExporter.NotIncludedName), true);
                                                hasList = true;
                                                continue;
                                            }

                                            if (entry.FullName == LiveryDownloads.ManifestName)
                                            {
                                                CopyManifest(entry, zips[i], savedGamesRoot);
                                                continue;
                                            }

                                            if (!entry.FullName.StartsWith("Liveries/", StringComparison.OrdinalIgnoreCase) || entry.Name == "")
                                                continue;

                                            string destination = Path.GetFullPath(Path.Combine(savedGamesRoot, entry.FullName));

                                            // un zip ne doit jamais écrire hors de Saved Games\DCS\Liveries
                                            if (!LiveryDownloads.IsInside(destination, liveriesRoot))
                                            {
                                                failed++;
                                                FormUtils.LogRegister("CampaignLiveryPackages | chemin refusé : " + entry.FullName);
                                                continue;
                                            }

                                            try
                                            {
                                                Directory.CreateDirectory(Path.GetDirectoryName(destination));
                                                entry.ExtractToFile(destination, true);
                                                installed++;
                                            }
                                            catch (Exception ex)
                                            {
                                                failed++;
                                                FormUtils.LogRegister("CampaignLiveryPackages | " + entry.FullName + " : " + ex.Message);
                                            }

                                            int percent = (100 * i + 100 * n / zip.Entries.Count) / zips.Count;
                                            reporter.Report(new CampaignProgressInfo
                                            {
                                                OverallPercent = percent,
                                                OverallText = "Installing liveries...",
                                                DetailPercent = 100 * n / zip.Entries.Count,
                                                DetailText = Path.GetFileName(zips[i])
                                            });
                                        }
                                    }
                                }
                                catch (Exception ex)
                                {
                                    failed++;
                                    FormUtils.LogRegister("CampaignLiveryPackages | zip non installé : " + zips[i] + " : " + ex.Message);
                                }
                            }
                        });
                    }
                    finally
                    {
                        owner.Enabled = true;
                    }
                }
            }

            string text = installed + " livery file(s) installed from " + zips.Count + " zip(s) of " + expected + ".";
            bool complete = zips.Count.ToString() == expected && failed == 0;

            if (zips.Count.ToString() != expected)
                text += "\r\n\r\nSome livery zips are missing. Put them in the same folder and drop one of them on the Install tab.";

            if (failed > 0)
                text += "\r\n\r\n" + failed + " problem(s), see log.txt.";

            if (hasList)
                text += "\r\n\r\nSome liveries are not in the package: select the campaign, then open the \"Downloads\" tab.";

            FormUtils.LogRegister("CampaignLiveryPackages | " + text);
            MessageBox.Show(text, "Liveries", MessageBoxButtons.OK, complete ? MessageBoxIcon.Information : MessageBoxIcon.Warning);

        }

        // Zip de livrées seules : le fichier des liens va dans le Doc de la campagne, si elle est installée
        private static void CopyManifest(ZipArchiveEntry entry, string zipPath, string savedGamesRoot)
        {
            try
            {
                Dictionary<string, string> marker = ReadMarker(zipPath);
                string name;

                if (marker == null || !marker.TryGetValue("campaign", out name) || !LiveryDownloads.IsSimpleName(name))
                    return;

                string campaign = Path.Combine(savedGamesRoot, "Mods", "tech", "DCE", "Missions", "Campaigns", name);

                if (!Directory.Exists(campaign))
                    return;

                Directory.CreateDirectory(Path.Combine(campaign, "Doc"));
                entry.ExtractToFile(Path.Combine(campaign, "Doc", LiveryDownloads.ManifestName), true);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignLiveryPackages | fichier des liens non copié : " + ex.Message);
            }
        }
    }
}
