// Fichier : LiveryLicenses.cs
// But : savoir, pour chaque livree custom (Saved Games), ce que disent ses fichiers readme / licence
//       (diffusion interdite ? autorisee ? lien de telechargement ?), et garder ces infos dans un
//       fichier que l'utilisateur peut completer.
//       Ici : le fichier des licences (lecture / ecriture). Scan : LiveryLicenses.Scan.cs, analyse : LiveryLicenses.Analyze.cs.
//
// - Le fichier est range dans Documents\DCE_Manager\LiveryLicenses\ (a cote de log.txt) :
//   une desinstallation de DCE_Manager n'y touche pas. Des sauvegardes datees sont gardees dans Backups\.
// - Format : texte separe par des tabulations (.tsv). Il s'ouvre aussi dans Excel.
// - Un nouveau scan met a jour ce qui est DETECTE, mais ne touche jamais a ce que l'utilisateur a saisi
//   (statut, lien, notes).
// - La detection est faite par mots-cles : c'est une aide, pas un avis juridique.
//   Pas de mention claire = "Unclear" ou "No info", jamais "Forbidden".

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Une ligne du fichier : une livree
    internal class LiveryLicenseEntry
    {
        // ----- identite -----
        public string Folder = "";      // dossier d'avion sous Liveries\ (ex. CH-47F)
        public string Livery = "";      // nom de la livree : dossier, ou zip sans ".zip" (ex. RVNAF CH-47)
        public string Origin = "";      // "Saved Games" ou "Mods\<mod>"
        public string Path = "";        // dernier chemin complet connu (dossier ou .zip)

        // ----- detecte par le scan (remplace a chaque scan) -----
        public string DetectedStatus = LiveryLicenses.StatusNoInfo;
        public string DetectedLinks = "";   // liens http trouves dans les fichiers, separes par " ; "
        public string Evidence = "";        // une ligne par preuve : fichier + phrase exacte
        public string LastScan = "";
        public string FolderStamp = "";     // version des regles + date de la livree au dernier scan (inchange = sautee)

        // ----- saisi par l'utilisateur (jamais ecrase par un scan) -----
        public string UserStatus = "";      // "" = automatique (on prend le statut detecte)
        public string Link = "";            // lien de telechargement trouve par l'utilisateur
        public string Notes = "";
        public string InMod = "";           // "" = automatique, "yes" / "no" = choisi par l'utilisateur
        public string Author = "";          // auteur saisi par l'utilisateur ("-" = ne pas en afficher)
        public string DetectedAuthor = "";  // auteur trouve par le scan dans les fichiers de la livree

        // ----- non enregistre -----
        public bool OnDisk;

        public string Key
        {
            get { return LiveryLicenses.MakeKey(Folder, Livery); }
        }

        // Statut utilise par l'Export : ce que l'utilisateur a choisi, sinon ce que le scan a detecte
        public string EffectiveStatus
        {
            get { return string.IsNullOrEmpty(UserStatus) ? DetectedStatus : UserStatus; }
        }

        // Livree deja fournie par un mod : elle n'est pas mise dans l'export.
        // Automatique : oui si elle est rangee dans un dossier Mods\aircraft.
        public bool IsInMod
        {
            get
            {
                if (InMod == "yes") return true;
                if (InMod == "no") return false;
                return IsInModFolder;
            }
        }

        public bool IsInModFolder
        {
            get { return (Path ?? "").Replace('/', '\\').IndexOf("\\Mods\\aircraft\\", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        // Range la valeur de la case "In a mod" ("" si c'est la valeur automatique)
        public void SetInMod(bool value)
        {
            InMod = value == IsInModFolder ? "" : (value ? "yes" : "no");
        }

        // Auteur a citer : celui saisi, sinon celui trouve par le scan
        public string EffectiveAuthor
        {
            get
            {
                string typed = (Author ?? "").Trim();

                if (typed == "-")
                    return "";

                return typed != "" ? typed : (DetectedAuthor ?? "");
            }
        }

        // Lien a donner : celui de l'utilisateur, sinon le premier lien detecte
        public string EffectiveLink
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Link))
                    return Link.Trim();

                if (string.IsNullOrWhiteSpace(DetectedLinks))
                    return "";

                return DetectedLinks.Split(';')[0].Trim();
            }
        }
    }

    internal static partial class LiveryLicenses
    {
        public const string BuildTag = "LiveryLicenses build 2026-12-13 a";

        public const string StatusForbidden = "Forbidden";
        public const string StatusUnclear = "Unclear";
        public const string StatusPermitted = "Permitted";
        public const string StatusNoInfo = "No info";

        private static readonly object _fileLock = new object();

        // ---------------------------------------------------------------
        //  Emplacement du fichier
        // ---------------------------------------------------------------

        public static string FolderPath
        {
            get
            {
                return System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "DCE_Manager", "LiveryLicenses");
            }
        }

        public static string FilePath
        {
            get { return System.IO.Path.Combine(FolderPath, "livery_licenses.tsv"); }
        }

        private static string BackupFolder
        {
            get { return System.IO.Path.Combine(FolderPath, "Backups"); }
        }

        public static string MakeKey(string folder, string livery)
        {
            return ((folder ?? "").Trim() + "\\" + (livery ?? "").Trim()).ToLowerInvariant();
        }

        // ---------------------------------------------------------------
        //  Lecture / ecriture du fichier
        // ---------------------------------------------------------------

        public static Dictionary<string, LiveryLicenseEntry> Load()
        {
            var result = new Dictionary<string, LiveryLicenseEntry>(StringComparer.OrdinalIgnoreCase);

            lock (_fileLock)
            {
                try
                {
                    if (!File.Exists(FilePath))
                    {
                        FormUtils.LogRegister("LiveryLicenses | " + BuildTag + " | Load : pas encore de fichier (" + FilePath + ")");
                        return result;
                    }

                    string[] lines = File.ReadAllLines(FilePath, Encoding.UTF8);

                    foreach (string line in lines)
                    {
                        if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                            continue;

                        string[] c = line.Split('\t');

                        // ligne d'en-tete
                        if (c.Length > 1 && c[0] == "Folder" && c[1] == "Livery")
                            continue;

                        if (c.Length < 2)
                            continue;

                        var e = new LiveryLicenseEntry();
                        e.Folder = Unesc(Col(c, 0));
                        e.Livery = Unesc(Col(c, 1));
                        e.Origin = Unesc(Col(c, 2));
                        e.Path = Unesc(Col(c, 3));
                        e.DetectedStatus = Unesc(Col(c, 4));
                        e.DetectedLinks = Unesc(Col(c, 5));
                        e.Evidence = Unesc(Col(c, 6));
                        e.UserStatus = Unesc(Col(c, 7));
                        e.Link = Unesc(Col(c, 8));
                        e.Notes = Unesc(Col(c, 9));
                        e.LastScan = Unesc(Col(c, 10));
                        e.FolderStamp = Unesc(Col(c, 11));
                        e.InMod = Unesc(Col(c, 12));
                        e.Author = Unesc(Col(c, 13));
                        e.DetectedAuthor = Unesc(Col(c, 14));

                        if (string.IsNullOrEmpty(e.DetectedStatus))
                            e.DetectedStatus = StatusNoInfo;

                        e.OnDisk = LiveryFinder.PathExists(e.Path);

                        result[e.Key] = e;
                    }

                    FormUtils.LogRegister("LiveryLicenses | Load : " + result.Count + " livree(s) lue(s) dans " + FilePath);
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("LiveryLicenses | Load ERREUR : " + ex.Message);
                }
            }

            return result;
        }

        // Enregistre le fichier. Ne fait rien si le contenu n'a pas change.
        // Avant d'ecraser, garde une copie datee (au plus une toutes les 30 minutes, 10 copies maximum).
        public static bool Save(Dictionary<string, LiveryLicenseEntry> entries)
        {
            lock (_fileLock)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.Append("# DCE_Manager livery licenses - you can edit the columns UserStatus, Link, Notes, InMod and Author (here or in the Liveries tab)\r\n");
                    sb.Append("Folder\tLivery\tOrigin\tPath\tDetectedStatus\tDetectedLinks\tEvidence\tUserStatus\tLink\tNotes\tLastScan\tFolderStamp\tInMod\tAuthor\tDetectedAuthor\r\n");

                    foreach (LiveryLicenseEntry e in entries.Values
                        .OrderBy(x => x.Folder, StringComparer.OrdinalIgnoreCase)
                        .ThenBy(x => x.Livery, StringComparer.OrdinalIgnoreCase))
                    {
                        sb.Append(Esc(e.Folder)).Append('\t')
                          .Append(Esc(e.Livery)).Append('\t')
                          .Append(Esc(e.Origin)).Append('\t')
                          .Append(Esc(e.Path)).Append('\t')
                          .Append(Esc(e.DetectedStatus)).Append('\t')
                          .Append(Esc(e.DetectedLinks)).Append('\t')
                          .Append(Esc(e.Evidence)).Append('\t')
                          .Append(Esc(e.UserStatus)).Append('\t')
                          .Append(Esc(e.Link)).Append('\t')
                          .Append(Esc(e.Notes)).Append('\t')
                          .Append(Esc(e.LastScan)).Append('\t')
                          .Append(Esc(e.FolderStamp)).Append('\t')
                          .Append(Esc(e.InMod)).Append('\t')
                          .Append(Esc(e.Author)).Append('\t')
                          .Append(Esc(e.DetectedAuthor)).Append("\r\n");
                    }

                    string text = sb.ToString();

                    Directory.CreateDirectory(FolderPath);

                    if (File.Exists(FilePath))
                    {
                        string old = File.ReadAllText(FilePath, Encoding.UTF8);
                        if (old == text)
                            return true;

                        MakeBackupIfNeeded();
                    }

                    // On ecrit dans un fichier temporaire puis on remplace : un plantage ne laisse jamais un fichier a moitie ecrit
                    string temp = FilePath + ".tmp";
                    File.WriteAllText(temp, text, new UTF8Encoding(true));
                    File.Copy(temp, FilePath, true);
                    File.Delete(temp);

                    FormUtils.LogRegister("LiveryLicenses | Save : " + entries.Count + " livree(s) enregistree(s) dans " + FilePath);
                    return true;
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("LiveryLicenses | Save ERREUR : " + ex.Message);
                    return false;
                }
            }
        }

        // Modifie UNE livree : relit le fichier, applique le changement, enregistre.
        // Pourquoi : deux onglets modifient le meme fichier, aucun ne doit ecraser l'autre.
        // Retourne la ligne a jour, ou null si rien n'a ete enregistre.
        public static LiveryLicenseEntry Update(LiveryLicenseEntry source, Action<LiveryLicenseEntry> change)
        {
            Dictionary<string, LiveryLicenseEntry> store = Load();

            // fichier present mais illisible : on n'ecrit surtout pas par-dessus
            if (store.Count == 0 && File.Exists(FilePath) && new FileInfo(FilePath).Length > 1000)
                return null;

            LiveryLicenseEntry entry;
            if (!store.TryGetValue(source.Key, out entry))
            {
                entry = source;
                store[entry.Key] = entry;
            }

            change(entry);

            return Save(store) ? entry : null;
        }

        // Copie du fichier vers un autre endroit choisi par l'utilisateur
        public static bool CopyTo(string destination)
        {
            lock (_fileLock)
            {
                try
                {
                    if (!File.Exists(FilePath))
                        return false;

                    File.Copy(FilePath, destination, true);
                    FormUtils.LogRegister("LiveryLicenses | copie du fichier vers " + destination);
                    return true;
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("LiveryLicenses | CopyTo ERREUR : " + ex.Message);
                    return false;
                }
            }
        }

        private static void MakeBackupIfNeeded()
        {
            try
            {
                Directory.CreateDirectory(BackupFolder);

                string[] backups = Directory.GetFiles(BackupFolder, "livery_licenses_*.tsv");
                DateTime newest = DateTime.MinValue;

                foreach (string b in backups)
                {
                    DateTime t = File.GetLastWriteTime(b);
                    if (t > newest)
                        newest = t;
                }

                if (DateTime.Now - newest < TimeSpan.FromMinutes(30))
                    return;

                string name = "livery_licenses_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".tsv";
                File.Copy(FilePath, System.IO.Path.Combine(BackupFolder, name), true);

                // On garde les 10 plus recentes
                foreach (string old in Directory.GetFiles(BackupFolder, "livery_licenses_*.tsv")
                    .OrderByDescending(f => File.GetLastWriteTime(f)).Skip(10))
                {
                    File.Delete(old);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LiveryLicenses | sauvegarde datee impossible : " + ex.Message);
            }
        }

        private static string Col(string[] cols, int i)
        {
            return i < cols.Length ? cols[i] : "";
        }

        // Tabulations et retours a la ligne ne doivent pas casser le format
        private static string Esc(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "";

            return s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\r", "").Replace("\n", "\\n");
        }

        private static string Unesc(string s)
        {
            if (string.IsNullOrEmpty(s) || s.IndexOf('\\') < 0)
                return s ?? "";

            var sb = new StringBuilder();

            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];

                if (ch == '\\' && i + 1 < s.Length)
                {
                    char next = s[i + 1];

                    if (next == 't') { sb.Append('\t'); i++; continue; }
                    if (next == 'n') { sb.Append('\n'); i++; continue; }
                    if (next == '\\') { sb.Append('\\'); i++; continue; }
                }

                sb.Append(ch);
            }

            return sb.ToString();
        }

        // ---------------------------------------------------------------
        //  Textes pour l'Export
        // ---------------------------------------------------------------

        // Contenu de DCE_Manager_info.txt, ajoute a cote de la livree exportee
        public static string BuildInfoText(LiveryLicenseEntry e)
        {
            var sb = new StringBuilder();
            sb.Append("Livery info added by DCE_Manager (export)\r\n");
            sb.Append("Livery : " + e.Folder + " / " + e.Livery + "\r\n");
            sb.Append("Rights status : " + e.EffectiveStatus + (string.IsNullOrEmpty(e.UserStatus) ? " (detected automatically)" : " (set by the exporter)") + "\r\n");

            if (e.EffectiveAuthor != "")
                sb.Append("Author : " + e.EffectiveAuthor + "\r\n");

            if (!string.IsNullOrWhiteSpace(e.EffectiveLink))
                sb.Append("Download / author page : " + e.EffectiveLink + "\r\n");

            if (!string.IsNullOrWhiteSpace(e.Notes))
                sb.Append("Notes : " + e.Notes + "\r\n");

            if (!string.IsNullOrWhiteSpace(e.Evidence))
                sb.Append("Found in the livery files :\r\n  " + e.Evidence.Replace("\n", "\r\n  ") + "\r\n");

            sb.Append("\r\nThis file is only information. Please respect the rights of the livery author.\r\n");

            return sb.ToString();
        }
    }
}
