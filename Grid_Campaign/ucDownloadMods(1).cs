// Fichier : ucDownloadMods.cs
// But : onglet "Get Mods" d'une campagne (tous les utilisateurs), a cote de "Get Liveries".
//   - les mods dont la campagne a besoin (RequiredMods.cs : OOB, base mission, templates, et Doc\Required_mods.tsv
//     ecrit par l'export), installes ou non sur ce PC (Saved Games\DCS\Mods)
//   - un bouton par mod qui manque : ouvrir la ou les pages, ou chercher sur le web
//   - un mod installe qui a un lien : simple lien "Visit page" (pour voir s'il y a une mise a jour)
//   - un pack (plusieurs mods, un seul lien) : une ligne d'en-tete avec un seul bouton, ses mods dessous ;
//     vert = tout est installe, orange = incomplet (les mods qui manquent sont en rouge), rouge = rien
//   - case "Show only what is missing" (cochee au depart) : un pack incomplet reste visible en entier
//   - bouton "Import a mod list...": ajoute les auteurs, liens et notes d'un fichier Required_mods.tsv recu d'un collegue
//     a la base des mods (voir ModsDatabase dans DownloadsDatabase.cs) ; rien n'est ecrase
//   DCE_Manager n'installe aucun mod : il ouvre seulement la page.
//   La fin du fichier cree l'onglet "Get Mods" (appelee par BuildExportTab, ucExportCheck.cs).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager.UserControls
{
    public class ucDownloadMods : UserControl
    {
        private const string ColName = "colName";
        private const string ColInstalled = "colInstalled";
        private const string ColWhy = "colWhy";
        private const string ColAuthor = "colAuthor";
        private const string ColNotes = "colNotes";
        private const string ColAction = "colAction";
        private const string ColFolder = "colFolder";

        private static readonly Color RedBack = Color.FromArgb(255, 205, 205);
        private static readonly Color RedFore = Color.FromArgb(150, 0, 0);
        private static readonly Color OrangeBack = Color.FromArgb(255, 225, 180);
        private static readonly Color GreenBack = Color.FromArgb(205, 240, 205);
        private static readonly Color PackBack = Color.FromArgb(212, 222, 236);
        private static readonly Color MemberBack = Color.FromArgb(240, 245, 252);

        private readonly DataGridView grid;
        private readonly CheckBox checkMissing = new CheckBox { Text = "Show only what is missing", AutoSize = true, Checked = true, Left = 8, Top = 8 };
        private readonly Button buttonRefresh = new Button { Text = "Refresh", Width = 80, Height = 26, Top = 4 };
        private readonly Label labelInfo = new Label { AutoSize = true, Top = 9 };
        private Font _boldFont;

        private string _campaign = "";
        private List<RequiredModLine> _mods = new List<RequiredModLine>();
        private List<RequiredModPack> _packs = new List<RequiredModPack>();
        private int _request;

        // Ligne d'en-tete d'un pack confirme
        private class PackRow
        {
            public RequiredModPack Pack;
            public List<RequiredModLine> Members = new List<RequiredModLine>();
        }

        private static string CampaignsRoot
        {
            get { return ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns"; }
        }

        public ucDownloadMods()
        {
            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            AddColumn(ColName, "Mod", 230);
            AddColumn(ColInstalled, "Installed", 75);
            grid.Columns[ColInstalled].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            AddColumn(ColWhy, "Why", 220);
            grid.Columns[ColWhy].ToolTipText = "Why the campaign needs this mod. The tooltip gives the full list.";
            AddColumn(ColAuthor, "Author", 110);
            AddColumn(ColNotes, "Notes", 160);
            grid.Columns.Add(new DataGridViewButtonColumn { Name = ColFolder, HeaderText = "", Width = 55, ToolTipText = "Opens the folder of this mod in Windows Explorer (the parent folder if it is not installed)." });
            grid.Columns.Add(new DataGridViewButtonColumn { Name = ColAction, HeaderText = "What to do", Width = 170 });
            grid.Columns[ColAction].MinimumWidth = 150;
            grid.Columns[ColAction].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;

            grid.CellContentClick += Grid_CellContentClick;
            grid.CellDoubleClick += (s, e) =>
            {
                // le bouton reagit deja au simple clic
                if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name != ColAction && grid.Columns[e.ColumnIndex].Name != ColFolder)
                    DoAction(e.RowIndex);
            };

            var top = new Panel { Dock = DockStyle.Top, Height = 32 };
            top.Controls.AddRange(new Control[] { checkMissing, buttonRefresh, labelInfo });
            top.Resize += (s, e) => PlaceTop();
            checkMissing.CheckedChanged += (s, e) => FillGrid();
            buttonRefresh.Click += (s, e) => LoadCampaign(_campaign);

            var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
            var buttonImport = new Button { Text = "Import a mod list...", AutoSize = true, Height = 28 };
            buttonImport.Click += (s, e) => ImportList();
            bottom.Controls.Add(buttonImport);

            // le Fill est ajoute AVANT les Top / Bottom
            Controls.Add(grid);
            Controls.Add(bottom);
            Controls.Add(top);
            PlaceTop();
        }

        // Un fichier Required_mods.tsv recu d'un collegue : la base des mods s'enrichit, puis la campagne est relue
        private void ImportList()
        {
            using (var dialog = new OpenFileDialog { Title = "Import a mod list", Filter = "Mod list (*.tsv)|*.tsv|All files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                string report = ModsDatabase.ImportFile(dialog.FileName);
                MessageBox.Show(report + "\r\n\r\nNothing existing was overwritten. Missing links and authors are filled from your mods file.", "Get Mods");
            }

            LoadCampaign(_campaign);
        }

        private void PlaceTop()
        {
            // meme barre que les 3 autres onglets : Refresh, la case, le resume
            buttonRefresh.Left = 8;
            checkMissing.Left = 95;
            labelInfo.Left = checkMissing.Right + 12;
        }

        private void AddColumn(string name, string header, int width)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = true });
        }

        // Relit la campagne (calcul dans un thread a part)
        public async void LoadCampaign(string campaignName)
        {
            _campaign = campaignName ?? "";
            int request = ++_request;

            _mods = new List<RequiredModLine>();
            _packs = new List<RequiredModPack>();
            grid.Rows.Clear();

            if (_campaign == "")
            {
                labelInfo.Text = "";
                return;
            }

            labelInfo.Text = "Looking for the mods of the campaign...";

            try
            {
                string root = CampaignsRoot;
                string name = _campaign;
                RequiredModsInfo info = await Task.Run(() => RequiredMods.Build(root, name, ParamConf.PATH_SavedGames_DCS));

                if (IsDisposed || request != _request)
                    return;

                // seulement ce que la campagne demande, et les lignes ajoutees a la main par l'auteur
                _mods = info.Lines.Where(m => m.Required || m.Manual).ToList();
                _packs = info.Packs;
                RequiredMods.ApplyPacks(_mods, _packs);
                FillGrid();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloadMods | " + _campaign + " : " + ex);

                if (!IsDisposed && request == _request)
                    labelInfo.Text = "The mods of the campaign could not be read: " + ex.Message;
            }
        }

        // Un mod manque-t-il ? (une ligne a la main n'est pas verifiee : on la montre toujours)
        private static bool IsMissing(RequiredModLine m)
        {
            return m.Required ? !m.Installed : m.Manual;
        }

        private void FillGrid()
        {
            if (_boldFont == null)
                _boldFont = new Font(grid.Font, FontStyle.Bold);

            grid.Rows.Clear();

            // mods seuls (aeronefs d'abord), puis les packs ; un pack propose mais pas confirme ne compte pas
            List<RequiredModLine> singles = _mods.Where(m => RequiredMods.PackOf(m, _packs) == null)
                .OrderBy(m => m.Aircraft ? 0 : 1).ThenBy(m => m.Module, StringComparer.OrdinalIgnoreCase).ToList();

            List<PackRow> packs = _mods.Where(m => RequiredMods.PackOf(m, _packs) != null)
                .GroupBy(m => m.Pack, StringComparer.Ordinal)
                .Select(g => new PackRow
                {
                    Pack = RequiredMods.FindPack(_packs, g.Key),
                    Members = g.OrderBy(m => m.Aircraft ? 0 : 1).ThenBy(m => m.Module, StringComparer.OrdinalIgnoreCase).ToList()
                })
                .OrderBy(p => p.Pack.Name, StringComparer.OrdinalIgnoreCase).ToList();

            foreach (RequiredModLine m in singles.Where(m => !checkMissing.Checked || IsMissing(m)))
                AddModRow(m, false);

            foreach (PackRow p in packs.Where(p => !checkMissing.Checked || p.Members.Any(IsMissing)))
            {
                AddPackRow(p);

                foreach (RequiredModLine m in p.Members)
                    AddModRow(m, true);
            }

            int missing = singles.Count(IsMissing) + packs.Count(p => p.Members.Any(IsMissing));

            if (_mods.Count == 0)
                labelInfo.Text = "This campaign needs no mod (that DCE_Manager knows of).";
            else if (missing == 0)
                labelInfo.Text = "All the mods needed by this campaign are installed.";
            else
                labelInfo.Text = missing + " download(s) needed. Open the page, then install the mod yourself (DCE_Manager installs nothing).";
        }

        private void AddModRow(RequiredModLine m, bool inPack)
        {
            DataGridViewRow row = grid.Rows[grid.Rows.Add()];
            row.Tag = m;
            row.Cells[ColFolder].Value = "Folder";

            // dossier du mod // identifiant du plugin (declare_plugin), quand ils sont differents
            row.Cells[ColName].Value = m.Module + (m.Required && (m.PluginId ?? "") != "" && !string.Equals(m.PluginId, m.Module, StringComparison.OrdinalIgnoreCase) ? " // " + m.PluginId : "");
            row.Cells[ColName].ToolTipText = m.Info != "" ? m.Info : m.Module;
            row.Cells[ColName].Style.Padding = new Padding(inPack ? 18 : 0, 0, 0, 0);
            row.Cells[ColAuthor].Value = m.Author;
            row.Cells[ColNotes].Value = m.Notes;

            if (m.Required)
            {
                row.Cells[ColWhy].Value = RequiredMods.WhyText(m.Sources, m.Squads);
                row.Cells[ColWhy].ToolTipText = RequiredMods.WhyTip(m.Sources, m.Squads);
            }
            else
            {
                row.Cells[ColWhy].Value = "Added by the campaign maker";
            }

            DataGridViewCell inst = row.Cells[ColInstalled];

            if (!m.Required)
            {
                inst.Value = "?";
                inst.ToolTipText = "Not checked: see yourself if you have it.";
            }
            else if (m.Installed)
            {
                inst.Value = "Yes";
                inst.Style.BackColor = GreenBack;
            }
            else
            {
                inst.Value = "No";
                inst.Style.BackColor = RedBack;
                inst.Style.ForeColor = RedFore;
                inst.ToolTipText = "Not found in Saved Games\\DCS\\Mods";
            }

            if (inPack)
            {
                row.DefaultCellStyle.BackColor = MemberBack;
                SetText(row, IsMissing(m) ? "Download the pack (line above)" : "Installed");
            }
            else if (m.Required && m.Installed)
            {
                SetInstalled(row, m.Link);
            }
            else
            {
                List<string> links = LiveryDownloads.Links(m.Link);
                row.Cells[ColAction].Value = ActionText(links);
                row.Cells[ColAction].ToolTipText = links.Count > 0 ? string.Join("\r\n", links) : "No link is known: search the name on the web.";
            }
        }

        private void AddPackRow(PackRow p)
        {
            DataGridViewRow row = grid.Rows[grid.Rows.Add()];
            row.Tag = p;
            row.Cells[ColFolder] = new DataGridViewTextBoxCell();       // les mods du pack sont dessous : chacun a son bouton
            row.DefaultCellStyle.BackColor = PackBack;
            row.DefaultCellStyle.Font = _boldFont;

            List<RequiredModLine> needed = p.Members.Where(m => m.Required).ToList();
            List<RequiredModLine> absent = needed.Where(m => !m.Installed).ToList();

            row.Cells[ColName].Value = p.Pack.Name + "  (" + p.Members.Count + " mods)";
            row.Cells[ColName].ToolTipText = "Pack: one download for all its mods.";
            row.Cells[ColAuthor].Value = p.Pack.Author;
            row.Cells[ColNotes].Value = p.Pack.Notes;

            List<string> sources = p.Members.SelectMany(m => m.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<string> squads = p.Members.SelectMany(m => m.Squads).Distinct().ToList();
            row.Cells[ColWhy].Value = RequiredMods.WhyText(sources, squads);
            row.Cells[ColWhy].ToolTipText = RequiredMods.WhyTip(sources, squads);

            // tout / une partie / rien
            DataGridViewCell inst = row.Cells[ColInstalled];

            if (absent.Count == 0)
            {
                inst.Value = "Yes";
                inst.Style.BackColor = GreenBack;
                SetInstalled(row, p.Pack.Link);
                return;
            }

            if (absent.Count < needed.Count)
            {
                inst.Value = (needed.Count - absent.Count) + "/" + needed.Count;
                inst.Style.BackColor = OrangeBack;
                inst.ToolTipText = "Incomplete. Missing: " + string.Join(", ", absent.Select(m => m.Module).ToArray());
            }
            else
            {
                inst.Value = "No";
                inst.Style.BackColor = RedBack;
                inst.Style.ForeColor = RedFore;
                inst.ToolTipText = "None of its mods is installed.";
            }

            List<string> links = LiveryDownloads.Links(p.Pack.Link);
            row.Cells[ColAction].Value = ActionText(links);
            row.Cells[ColAction].ToolTipText = links.Count > 0 ? string.Join("\r\n", links) : "No link is known: search the name on the web.";
        }

        private static string ActionText(List<string> links)
        {
            return links.Count > 1 ? "Open " + links.Count + " pages" : links.Count == 1 ? "Open page" : "Search on the web";
        }

        // Installe : un lien discret vers sa page (mise a jour ?), ou juste "Installed" s'il n'y a pas de lien
        private static void SetInstalled(DataGridViewRow row, string link)
        {
            List<string> links = LiveryDownloads.Links(link);

            if (links.Count == 0)
            {
                SetText(row, "Installed");
                return;
            }

            row.Cells[ColAction] = new DataGridViewLinkCell
            {
                Value = "Installed - visit page",
                LinkBehavior = LinkBehavior.HoverUnderline,
                ToolTipText = "To see if there is an update:\r\n" + string.Join("\r\n", links)
            };
        }

        // Texte simple a la place du bouton
        private static void SetText(DataGridViewRow row, string text)
        {
            row.Cells[ColAction] = new DataGridViewTextBoxCell { Value = text };
        }

        private void Grid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == ColFolder)
            {
                var line = grid.Rows[e.RowIndex].Tag as RequiredModLine;

                if (line != null && grid[e.ColumnIndex, e.RowIndex] is DataGridViewButtonCell)
                    FolderOpener.Hint(grid, FolderOpener.OpenMod(line.Module, line.PluginId));

                return;
            }

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != ColAction
                || !(grid[e.ColumnIndex, e.RowIndex] is DataGridViewButtonCell || grid[e.ColumnIndex, e.RowIndex] is DataGridViewLinkCell))
                return;

            DoAction(e.RowIndex);
        }

        // Ouvre la page (ou les pages) du mod ou du pack, sinon une recherche sur le web
        private void DoAction(int rowIndex)
        {
            if (!(grid[ColAction, rowIndex] is DataGridViewButtonCell || grid[ColAction, rowIndex] is DataGridViewLinkCell))
                return;

            object tag = grid.Rows[rowIndex].Tag;
            string links, name;

            if (tag is PackRow)
            {
                links = ((PackRow)tag).Pack.Link;
                name = ((PackRow)tag).Pack.Name;
            }
            else if (tag is RequiredModLine)
            {
                links = ((RequiredModLine)tag).Link;
                name = ((RequiredModLine)tag).Module;
            }
            else
                return;

            if (LiveryDownloads.Links(links).Count > 0)
                LiveryDownloads.OpenLinks(links);
            else
                Open("https://www.google.com/search?q=" + Uri.EscapeDataString("DCS World mod " + name));
        }

        private static void Open(string target)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = target, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucDownloadMods | ouverture impossible : " + target + " : " + ex.Message);
            }
        }
    }

    // ---- Branchement : onglet "Get Mods" (ucDownloads.cs ne change pas) ----
    public partial class ucCampaign
    {
        private TabPage _getModsTab;
        private ucDownloadMods _downloadModsView;

        // Appelee par BuildExportTab (ucExportCheck.cs), APRES BuildDownloadsTab
        private void BuildDownloadModsPart()
        {
            _getModsTab = new TabPage("Get Mods") { UseVisualStyleBackColor = true };
            _downloadModsView = new ucDownloadMods { Dock = DockStyle.Fill };
            _getModsTab.Controls.Add(_downloadModsView);

            CampaignTab.Selected += (s, e) =>
            {
                if (CampaignTab.SelectedTab != _getModsTab)
                    return;

                panel_but_monitoring_campaign.Visible = false;
                _downloadModsView.LoadCampaign(_downloadsCampaign);
            };
        }

        // Appelee par RefreshExportTab (ucExportCheck.cs), APRES RefreshDownloadsTab : meme campagne, pour tous les utilisateurs
        private void RefreshDownloadModsPart()
        {
            if (_downloadsCampaign == "")
            {
                CampaignTab.TabPages.Remove(_getModsTab);
                return;
            }

            if (!CampaignTab.TabPages.Contains(_getModsTab))
                CampaignTab.TabPages.Add(_getModsTab);

            if (CampaignTab.SelectedTab == _getModsTab)
                _downloadModsView.LoadCampaign(_downloadsCampaign);
        }
    }
}
