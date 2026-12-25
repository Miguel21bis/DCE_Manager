using System;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Clone;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Installation d'une campagne dont le nom existe deja (onglet Install).
    // Propose : ecraser (avec sauvegarde), ou installer a cote sous le nom "X <version>",
    // ou, si ce nom existe aussi et que l'utilisateur refuse de l'ecraser, "X <version> a", "b", "c"...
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

        // Pose les questions. Si le nom est libre : aucune fenetre, on installe tel quel.
        public static Decision Ask(IWin32Window owner, string campaignsRoot, string name, string packageVersion)
        {
            if (!Exists(campaignsRoot, name))
                return new Decision { NewName = name, Overwrite = false };

            string installedVersion = ReadInstalledVersion(campaignsRoot, name);
            string version = CleanName(packageVersion);

            // sans version dans le paquet : on passe directement aux lettres ("X a", "X b"...)
            string baseName = version == "" ? name : name + " " + version;

            using (CampaignInstallChoice_Form form = new CampaignInstallChoice_Form(name, installedVersion, version, baseName))
            {
                if (form.ShowDialog(owner) != DialogResult.OK)
                    return new Decision { Cancel = true };

                if (!form.AddVersion)
                    return new Decision { NewName = name, Overwrite = true };
            }

            if (version != "")
            {
                if (!Exists(campaignsRoot, baseName))
                    return new Decision { NewName = baseName, Overwrite = false };

                DialogResult answer = MessageBox.Show(
                    "A campaign called \"" + baseName + "\" is also installed.\r\n\r\n" +
                    "Do you want to overwrite it?\r\n" +
                    "(A backup copy is saved first. If you answer No, a letter is added to the name.)",
                    "Campaign already installed",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (answer == DialogResult.Yes)
                    return new Decision { NewName = baseName, Overwrite = true };
            }

            // lettre incrementale : "X V2 a", "X V2 b"...
            for (char letter = 'a'; letter <= 'z'; letter++)
            {
                string candidate = baseName + " " + letter;

                if (!Exists(campaignsRoot, candidate))
                    return new Decision { NewName = candidate, Overwrite = false };
            }

            MessageBox.Show("No free name was found for this campaign (\"" + baseName + " a\" to \"" + baseName + " z\" are all used).\r\n" +
                            "Please delete an old copy and try again.", "Campaign already installed");

            return new Decision { Cancel = true };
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
        public static string Backup(string campaignsRoot, string name)
        {
            string backupRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DCE_Manager", "Backups");
            string dest = Path.Combine(backupRoot, name + " " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));

            Directory.CreateDirectory(dest);

            string source = Path.Combine(campaignsRoot, name);

            if (Directory.Exists(source))
                CopyFolder(source, Path.Combine(dest, name));

            foreach (string suffix in Suffixes)
            {
                string file = Path.Combine(campaignsRoot, name + suffix);

                if (File.Exists(file))
                    File.Copy(file, Path.Combine(dest, name + suffix), true);
            }

            FormUtils.LogRegister("CampaignInstallChoice | backup of '" + name + "' saved in " + dest);
            return dest;
        }

        private static void CopyFolder(string source, string target)
        {
            Directory.CreateDirectory(target);

            foreach (string dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, dir.Substring(source.Length).TrimStart('\\', '/')));

            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
                File.Copy(file, Path.Combine(target, file.Substring(source.Length).TrimStart('\\', '/')), true);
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

    // Petite fenetre : deux choix, OK / Cancel.
    internal class CampaignInstallChoice_Form : Form
    {
        private readonly RadioButton _rbVersion = new RadioButton();
        private readonly RadioButton _rbOverwrite = new RadioButton();

        // vrai = installer a cote de l'ancienne ; faux = ecraser
        public bool AddVersion
        {
            get { return _rbVersion.Checked; }
        }

        public CampaignInstallChoice_Form(string name, string installedVersion, string packageVersion, string baseName)
        {
            Text = "Campaign already installed";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(480, 250);

            string info = "The campaign \"" + name + "\" is already installed" +
                          (installedVersion != "" ? " (version " + installedVersion + ")" : "") + ".";

            if (packageVersion != "")
                info += "\r\nThe package you are installing is version " + packageVersion + ".";

            Label lblInfo = new Label { Text = info, Left = 16, Top = 14, Width = 448, Height = 44 };

            _rbVersion.Text = packageVersion != ""
                ? "Install it next to the old one, as \"" + baseName + "\""
                : "Install it next to the old one, with a letter added to the name";
            _rbVersion.Left = 16;
            _rbVersion.Top = 66;
            _rbVersion.Width = 448;
            _rbVersion.Height = 22;
            _rbVersion.Checked = true;

            Label lblVersion = new Label
            {
                Text = "The folder, the files and the title inside the campaign are renamed. " +
                       "If this name is already used, you are asked what to do.",
                Left = 36, Top = 90, Width = 428, Height = 34, ForeColor = Color.DimGray
            };

            _rbOverwrite.Text = "Overwrite the installed campaign";
            _rbOverwrite.Left = 16;
            _rbOverwrite.Top = 134;
            _rbOverwrite.Width = 448;
            _rbOverwrite.Height = 22;

            Label lblOverwrite = new Label
            {
                Text = "A backup copy of the installed campaign is saved first.",
                Left = 36, Top = 158, Width = 428, Height = 20, ForeColor = Color.DimGray
            };

            Button ok = new Button { Text = "OK", Left = 288, Top = 205, Width = 84, Height = 28, DialogResult = DialogResult.OK };
            Button cancel = new Button { Text = "Cancel", Left = 380, Top = 205, Width = 84, Height = 28, DialogResult = DialogResult.Cancel };

            Controls.Add(lblInfo);
            Controls.Add(_rbVersion);
            Controls.Add(lblVersion);
            Controls.Add(_rbOverwrite);
            Controls.Add(lblOverwrite);
            Controls.Add(ok);
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }
    }
}
