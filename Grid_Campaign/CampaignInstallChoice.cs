using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Clone;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Installation d'une campagne dont le nom existe deja (onglet Install et catalogue).
    // Une seule fenetre propose : installer a cote ("X <version>", ou avec une lettre "a", "b"...),
    // ou ecraser (avec sauvegarde) "X <version>" si elle existe, ou "X".
    // Le renommage se fait sur une COPIE temporaire du zip (entrees renommees), donc les fonctions
    // d'extraction existantes ne changent pas et l'ancienne campagne n'est jamais touchee par erreur.
    internal static class CampaignInstallChoice
    {
        public class Decision
        {
            public bool Cancel;        // l'utilisateur annule : rien n'est ecrit
            public string NewName;     // nom final de la campagne (= nom du paquet si pas de renommage)
            public bool Overwrite;     // la cible existe deja : sauvegarde obligatoire avant d'ecraser
        }

        // Fichiers voisins du dossier de campagne, dans Campaigns\
        private static readonly string[] Suffixes = { "_first.miz", "_ongoing.miz", ".cmp", ".png" };

        private static readonly Regex VersionRegex = new Regex(
            "^\\s*version\\s*=\\s*\"([^\"]*)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        // Vrai si une campagne de ce nom existe (dossier ou fichiers voisins)
        public static bool Exists(string campaignsRoot, string name)
        {
            if (Directory.Exists(Path.Combine(campaignsRoot, name)))
                return true;

            foreach (string suffix in Suffixes)
            {
                if (File.Exists(Path.Combine(campaignsRoot, name + suffix)))
                    return true;
            }

            return false;
        }

        // Pose la question (une seule fenetre). Si le nom est libre : aucune fenetre, on installe tel quel.
        public static Decision Ask(IWin32Window owner, string campaignsRoot, string name, string packageVersion)
        {
            if (!Exists(campaignsRoot, name))
                return new Decision { NewName = name, Overwrite = false };

            string installedVersion = ReadInstalledVersion(campaignsRoot, name);
            string version = CleanName(packageVersion);

            // sans version dans le paquet : on passe directement aux lettres ("X a", "X b"...)
            string baseName = version == "" ? name : name + " " + version;
            bool baseExists = version != "" && Exists(campaignsRoot, baseName);

            // nom de la nouvelle copie : "X V2" s'il est libre, sinon "X V2 a", "X V2 b"... (null = plus de lettre)
            string copyName = Exists(campaignsRoot, baseName) ? null : baseName;

            for (char letter = 'a'; copyName == null && letter <= 'z'; letter++)
            {
                if (!Exists(campaignsRoot, baseName + " " + letter))
                    copyName = baseName + " " + letter;
            }

            // les choix, dans l'ordre d'affichage
            List<Decision> choices = new List<Decision>();
            List<string> titles = new List<string>();
            List<string> details = new List<string>();

            if (copyName != null)
            {
                choices.Add(new Decision { NewName = copyName, Overwrite = false });
                titles.Add("Install a new copy, as \"" + copyName + "\"");
                details.Add("Nothing is overwritten.");
            }

            if (baseExists)
            {
                string v = ReadInstalledVersion(campaignsRoot, baseName);

                choices.Add(new Decision { NewName = baseName, Overwrite = true });
                titles.Add("Overwrite \"" + baseName + "\"" + (v != "" ? " (version " + v + ")" : ""));
                details.Add("A backup copy is saved first.");
            }

            choices.Add(new Decision { NewName = name, Overwrite = true });
            titles.Add("Overwrite \"" + name + "\"" + (installedVersion != "" ? " (version " + installedVersion + ")" : ""));
            details.Add("A backup copy is saved first.");

            string info = "The campaign \"" + name + "\" is already installed.";

            if (version != "")
                info += "\r\nThe package you are installing is version " + version + ".";

            using (CampaignInstallChoice_Form form = new CampaignInstallChoice_Form(info, titles, details))
            {
                if (form.ShowDialog(owner) != DialogResult.OK)
                    return new Decision { Cancel = true };

                return choices[form.SelectedIndex];
            }
        }

        // Nom utilisable dans un nom de dossier / fichier
        private static string CleanName(string text)
        {
            text = (text ?? "").Trim();

            foreach (char bad in Path.GetInvalidFileNameChars())
                text = text.Replace(bad, '_');

            return text.TrimEnd('.', ' ');
        }

        // ---------- lecture des versions ----------

        private static string VersionFromLine(string line)
        {
            if (line.TrimStart().StartsWith("--"))
                return null;

            Match m = VersionRegex.Match(line);
            return m.Success ? m.Groups[1].Value.Trim() : null;
        }

        public static string ReadInstalledVersion(string campaignsRoot, string name)
        {
            try
            {
                string file = Path.Combine(campaignsRoot, name, "Init", "camp_init.lua");

                if (!File.Exists(file))
                    return "";

                foreach (string line in File.ReadLines(file))
                {
                    string v = VersionFromLine(line);
                    if (v != null)
                        return v;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignInstallChoice | cannot read installed version : " + ex.Message);
            }

            return "";
        }

        // Version ecrite dans Init/camp_init.lua du zip ("" si absente)
        public static string ReadZipVersion(string zipPath)
        {
            try
            {
                using (ZipArchive archive = ZipFile.OpenRead(zipPath))
                {
                    foreach (ZipArchiveEntry entry in archive.Entries)
                    {
                        string p = entry.FullName.Replace('\\', '/');

                        if (!p.Equals("Init/camp_init.lua", StringComparison.OrdinalIgnoreCase) &&
                            !p.EndsWith("/Init/camp_init.lua", StringComparison.OrdinalIgnoreCase))
                            continue;

                        using (StreamReader reader = new StreamReader(entry.Open()))
                        {
                            string line;

                            while ((line = reader.ReadLine()) != null)
                            {
                                string v = VersionFromLine(line);
                                if (v != null)
                                    return v;
                            }
                        }

                        return "";
                    }
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignInstallChoice | cannot read package version : " + ex.Message);
            }

            return "";
        }

        // Nom du dossier de campagne dans un zip "Export campagne" (meme regle que CampaignImporter)
        public static string ReadExportFolderName(string zipPath)
        {
            using (ZipArchive archive = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    string fn = entry.FullName;

                    if (!fn.Contains("/"))
                        continue;

                    string seg = fn.Split('/')[0];

                    if (!string.Equals(seg, "Liveries", StringComparison.OrdinalIgnoreCase))
                        return seg;
                }
            }

            return "";
        }

        // ---------- sauvegarde ----------

        // Copie le dossier de la campagne + ses fichiers voisins dans Documents\DCE_Manager\Backups.
        // Leve une exception si ca echoue : l'appelant s'arrete AVANT d'ecraser quoi que ce soit.
        // onProgress(pourcentage, fichier en cours) : facultatif.
        public static string Backup(string campaignsRoot, string name, Action<int, string> onProgress = null)
        {
            string backupRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DCE_Manager", "Backups");
            string dest = Path.Combine(backupRoot, name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));

            Directory.CreateDirectory(dest);

            // d'abord la liste des fichiers a copier, pour connaitre le total
            List<string> files = new List<string>();
            string source = Path.Combine(campaignsRoot, name);

            if (Directory.Exists(source))
            {
                // les dossiers vides (Active, Debug...) sont aussi recrees
                Directory.CreateDirectory(Path.Combine(dest, name));

                foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                    Directory.CreateDirectory(Path.Combine(dest, dir.Substring(campaignsRoot.Length).TrimStart('\\', '/')));

                files.AddRange(Directory.GetFiles(source, "*", SearchOption.AllDirectories));
            }

            foreach (string suffix in Suffixes)
            {
                string file = Path.Combine(campaignsRoot, name + suffix);

                if (File.Exists(file))
                    files.Add(file);
            }

            // pourcentage sur la taille (les .miz sont bien plus lourds que les .lua)
            long total = 0;

            foreach (string file in files)
                total += new FileInfo(file).Length;

            long done = 0;
            int lastPercent = -1;

            foreach (string file in files)
            {
                File.Copy(file, Path.Combine(dest, file.Substring(campaignsRoot.Length).TrimStart('\\', '/')), true);
                done += new FileInfo(file).Length;

                int percent = total > 0 ? (int)(done * 100 / total) : 100;

                if (onProgress != null && percent != lastPercent)
                {
                    lastPercent = percent;
                    onProgress(percent, Path.GetFileName(file));
                }
            }

            FormUtils.LogRegister("CampaignInstallChoice | backup of '" + name + "' saved in " + dest);
            return dest;
        }

        // ---------- renommage ----------

        // Nouveau nom d'une entree de zip. Seuls comptent le dossier de la campagne et ses fichiers
        // voisins (X_first.miz, X_ongoing.miz, X.cmp, X.png), juste sous "Campaigns" (ou a la racine
        // d'un zip "Export campagne"). Tout le reste est laisse tel quel.
        internal static string MapEntryName(string entryName, string oldName, string newName)
        {
            string name = entryName.Replace('\\', '/');
            string[] parts = name.Split('/');

            // position du nom de campagne : juste apres "Campaigns", sinon premier segment
            int index = 0;

            for (int k = 0; k < parts.Length - 1; k++)
            {
                if (parts[k].Equals("Campaigns", StringComparison.OrdinalIgnoreCase))
                {
                    index = k + 1;
                    break;
                }
            }

            string seg = parts[index];
            bool isLast = index == parts.Length - 1;

            if (seg == "")
                return name;

            if (!isLast && seg.Equals(oldName, StringComparison.OrdinalIgnoreCase))
            {
                parts[index] = newName;                       // dossier de la campagne
            }
            else if (isLast && seg.StartsWith(oldName, StringComparison.OrdinalIgnoreCase))
            {
                string rest = seg.Substring(oldName.Length);  // fichier voisin : _first.miz, .cmp...

                foreach (string suffix in Suffixes)
                {
                    if (rest.Equals(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        parts[index] = newName + rest;
                        break;
                    }
                }
            }

            return string.Join("/", parts);
        }

        // Copie le zip dans un dossier temporaire, avec les entrees renommees (meme nom de fichier zip).
        // Renvoie le chemin de la copie ; tempDir = dossier a supprimer apres l'installation.
        public static string MakeRenamedZip(string zipPath, string oldName, string newName, out string tempDir)
        {
            tempDir = Path.Combine(Path.GetTempPath(), "dcem_inst_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            string dest = Path.Combine(tempDir, Path.GetFileName(zipPath));

            using (ZipArchive source = ZipFile.OpenRead(zipPath))
            using (ZipArchive target = ZipFile.Open(dest, ZipArchiveMode.Create))
            {
                foreach (ZipArchiveEntry entry in source.Entries)
                {
                    string mapped = MapEntryName(entry.FullName, oldName, newName);
                    ZipArchiveEntry copy = target.CreateEntry(mapped, CompressionLevel.Fastest);

                    if (mapped.EndsWith("/"))
                        continue;   // entree de dossier : rien a copier

                    using (Stream input = entry.Open())
                    using (Stream output = copy.Open())
                        input.CopyTo(output);
                }
            }

            FormUtils.LogRegister("CampaignInstallChoice | renamed copy of the package : '" + oldName + "' -> '" + newName + "'");
            return dest;
        }

        public static void DeleteTemp(string tempDir)
        {
            if (string.IsNullOrEmpty(tempDir))
                return;

            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignInstallChoice | temp folder not deleted : " + tempDir + " : " + ex.Message);
            }
        }

        // Apres l'extraction : le titre dans Init\camp_init.lua et le texte du .cmp
        // (meme methodes que l'update des campagnes).
        public static void RenameInside(string campaignsRoot, string oldName, string newName)
        {
            CloneHelper.UpdateCampInit(Path.Combine(campaignsRoot, newName), oldName, newName);
            CloneHelper.UpdateCmpFile(Path.Combine(campaignsRoot, newName + ".cmp"), oldName, newName);
        }
    }

    // Petite fenetre : un choix par bouton radio (le premier est coche), OK / Cancel.
    internal class CampaignInstallChoice_Form : Form
    {
        private readonly List<RadioButton> _radios = new List<RadioButton>();

        // numero du choix coche
        public int SelectedIndex
        {
            get { return _radios.FindIndex(r => r.Checked); }
        }

        public CampaignInstallChoice_Form(string info, List<string> titles, List<string> details)
        {
            Text = "Campaign already installed";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;

            Controls.Add(new Label { Text = info, Left = 16, Top = 14, Width = 448, Height = 44 });

            int top = 66;

            for (int i = 0; i < titles.Count; i++)
            {
                RadioButton radio = new RadioButton { Text = titles[i], Left = 16, Top = top, Width = 448, Height = 22, Checked = i == 0 };
                _radios.Add(radio);

                Controls.Add(radio);
                Controls.Add(new Label { Text = details[i], Left = 36, Top = top + 24, Width = 428, Height = 20, ForeColor = Color.DimGray });

                top += 54;
            }

            ClientSize = new Size(480, top + 55);

            Button ok = new Button { Text = "OK", Left = 288, Top = top + 10, Width = 84, Height = 28, DialogResult = DialogResult.OK };
            Button cancel = new Button { Text = "Cancel", Left = 380, Top = top + 10, Width = 84, Height = 28, DialogResult = DialogResult.Cancel };

            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
