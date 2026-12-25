// Fichier : ucExportCheck.cs
// But : onglet "Check Liveries" d'une campagne (campaign maker seulement, autrefois "Export Check").
//   - montre les livrees des squadrons de la campagne (Init) et ce que l'export en fera
//   - case "Show Active" (decochee) : montre ce qui est different dans Active (livree en plus, nom ecrit autrement)
//   - auteur, droits, "In a mod" et lien sont modifiables ici : meme fichier que l'onglet Liveries
//   - la liste a telecharger (Doc\Required_downloads) est ecrite toute seule ; boutons : ouvrir son dossier, exporter,
//     "Save a copy of the download list..." (a donner a un collegue, voir DownloadsDatabase.cs)
//   - colonnes "Installed" (la livree est sur ce PC ?), "Notes", bouton "Test" (ouvre le lien tape)
//   Les mods de la campagne sont dans l'onglet "Check Mods" (ucModsCheck.cs).
//   La fin du fichier branche les onglets Check Liveries, Check Mods, Get Liveries et Get Mods sur ucCampaign
//   (barre d'onglets sur plusieurs rangees si besoin), et ajoute le bouton <=> (panneau assez large pour l'onglet ouvert).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager.UserControls
{
    public class ucExportCheck : UserControl
    {
        private const string AutoText = "(auto)";
        private const string WarningMark = "\u26A0 ";

        private const string ColAircraft = "colAircraft";
        private const string ColLivery = "colLivery";
        private const string ColAuthor = "colAuthor";
        private const string ColSquads = "colSquads";
        private const string ColInstalled = "colInstalled";
        private const string ColTest = "colTest";
        private const string ColFolder = "colFolder";
        private const string ColNotes = "colNotes";
        private const string ColSize = "colSize";
        private const string ColStatus = "colStatus";
        private const string ColInMod = "colInMod";
        private const string ColLink = "colLink";
        private const string ColResult = "colResult";

        private readonly DataGridView grid;
        private readonly Button buttonRefresh = new Button { Text = "Refresh", AutoSize = true, Left = 8, Top = 4, Height = 26 };
        private readonly CheckBox checkProblems = new CheckBox { Text = "Show problems only", AutoSize = true, Left = 95, Top = 8 };
        private readonly CheckBox checkActive = new CheckBox { Text = "Show Active", AutoSize = true, Left = 235, Top = 8 };
        private readonly Label labelInit = new Label { Text = "Based on Init: this is the campaign you send.", AutoSize = true, Left = 350, Top = 9 };
        private readonly Label labelSummary = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 4, 8, 0) };

        private readonly Button buttonFolder = new Button { Text = "Open folder", Width = 100, Height = 28 };
        private readonly Button buttonExport = new Button { Text = "Export...", Width = 100, Height = 28 };
        private readonly Button buttonCopyList = new Button { Text = "Save a copy of the download list...", AutoSize = true, Height = 28 };
        private readonly Button buttonImportList = new Button { Text = "Import links...", AutoSize = true, Height = 28 };

        private string _campaign = "";
        private ExportPlan _plan;
        private bool _loading;
        private Form _waitForm;     // fenetre qui affiche le sablier
        private List<ExportLivery> _editedRows = new List<ExportLivery>();    // lignes selectionnees au debut d'une saisie
        private Dictionary<string, int> _sameFile = new Dictionary<string, int>();    // fichier -> nombre de livrees
        private int _request;      // numero du dernier calcul demande : un resultat plus ancien est jete

        private static string CampaignsRoot
        {
            get { return ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns"; }
        }

        public ucExportCheck()
        {
            Dock = DockStyle.Fill;

            var top = new Panel { Dock = DockStyle.Top, Height = 34 };
            top.Controls.Add(buttonRefresh);
            top.Controls.Add(checkProblems);
            top.Controls.Add(checkActive);
            top.Controls.Add(labelInit);

            grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                BackgroundColor = Color.White,
                BorderStyle = BorderStyle.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            AddText(ColAircraft, "Aircraft", 120, true);
            grid.Columns[ColAircraft].DefaultCellStyle.Padding = Campaign_Edit_Grid_Sort.TagPadding;   // la place de l'etiquette VWV / VSN / M
            grid.CellPainting += Grid_CellPaintingAircraft;
            AddText(ColLivery, "Livery", 140, true);
            AddText(ColAuthor, "Author", 100, false);
            AddText(ColInstalled, "Installed", 65, true);
            grid.Columns[ColInstalled].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            AddText(ColSquads, "Why", 100, true);
            grid.Columns[ColSquads].ToolTipText = "Why this livery is needed: the squadrons of the campaign that use it.";
            AddText(ColSize, "Size", 55, true);

            var status = new DataGridViewComboBoxColumn { Name = ColStatus, HeaderText = "Rights", Width = 85, FlatStyle = FlatStyle.Flat };
            status.Items.AddRange(new object[] { AutoText, LiveryLicenses.StatusPermitted, LiveryLicenses.StatusUnclear, LiveryLicenses.StatusForbidden });
            grid.Columns.Add(status);
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = ColInMod, HeaderText = "In a mod", Width = 55 });
            AddText(ColLink, "Download link", 140, false);
            grid.Columns.Add(new DataGridViewButtonColumn
            {
                Name = ColTest, HeaderText = "", Width = 50,
                ToolTipText = "Opens the link in your browser, to check it."
            });
            grid.Columns.Add(new DataGridViewButtonColumn
            {
                Name = ColFolder, HeaderText = "", Width = 55,
                ToolTipText = "Opens the folder of this livery in Windows Explorer (the parent folder if it is not installed)."
            });
            AddText(ColNotes, "Notes", 140, false);
            AddText(ColResult, "Result", 340, true);

            grid.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (grid.IsCurrentCellDirty && (grid.CurrentCell is DataGridViewComboBoxCell || grid.CurrentCell is DataGridViewCheckBoxCell))
                    grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            grid.CellValueChanged += Grid_CellValueChanged;
            // la selection est notee avant la saisie : on pourra proposer le lien aux autres lignes
            grid.CellBeginEdit += (s, e) => _editedRows = grid.SelectedCells.Cast<DataGridViewCell>()
                .Select(c => c.RowIndex).Distinct().OrderBy(i => i)
                .Select(i => grid.Rows[i].Tag as ExportLivery).Where(l => l != null && !l.Official && !l.OnlyActive).ToList();
            grid.CellDoubleClick += Grid_CellDoubleClick;
            grid.CellContentClick += Grid_CellContentClick;
            grid.DataError += (s, e) => { e.ThrowException = false; };

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
            buttons.Controls.AddRange(new Control[] { buttonFolder, buttonExport, buttonCopyList, buttonImportList });

            // le Fill est ajoute AVANT les Top / Bottom (le dernier ajoute se place le plus a l'exterieur)
            Controls.Add(grid);
            Controls.Add(buttons);
            Controls.Add(labelSummary);     // le resume est en haut, sous la barre, comme dans les autres onglets
            Controls.Add(top);

            checkProblems.CheckedChanged += (s, e) => FillGrid();
            checkActive.CheckedChanged += (s, e) => FillGrid();
            buttonFolder.Click += ButtonFolder_Click;
            buttonExport.Click += ButtonExport_Click;
            buttonCopyList.Click += ButtonCopyList_Click;
            buttonImportList.Click += ButtonImportList_Click;
            buttonRefresh.Click += (s, e) => LoadCampaign(_campaign);
        }

        private void AddText(string name, string header, int width, bool readOnly)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = readOnly });
        }

        // Relit la campagne (calcul dans un thread a part)
        public async void LoadCampaign(string campaignName)
        {
            _campaign = campaignName ?? "";
            int request = ++_request;

            _plan = null;
            grid.Rows.Clear();
            SetBusy(true);

            if (_campaign == "")
            {
                ShowWait(false);
                return;
            }

            labelSummary.Text = "Reading the liveries of the campaign...";
            ShowWait(true);

            try
            {
                string root = CampaignsRoot;
                string name = _campaign;

                ExportPlan plan = await Task.Run(() => CampaignExporter.BuildPlan(root, name, CancellationToken.None));

                if (IsDisposed || request != _request)
                    return;

                _plan = plan;
                SetBusy(false);
                FillGrid();
                CampaignExporter.AutoWriteDownloadList(root, name, _plan);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucExportCheck | " + _campaign + " : " + ex);

                if (!IsDisposed && request == _request)
                    labelSummary.Text = "The campaign could not be read: " + ex.Message;
            }
            finally
            {
                // si un autre calcul a ete demande entre temps, c'est lui qui arretera le sablier
                if (request == _request)
                    ShowWait(false);
            }
        }

        // Sablier pendant la lecture de la campagne
        private void ShowWait(bool wait)
        {
            if (wait)
                _waitForm = FindForm();

            if (_waitForm != null && !_waitForm.IsDisposed)
                _waitForm.UseWaitCursor = wait;

            Cursor.Current = wait ? Cursors.WaitCursor : Cursors.Default;
        }

        private void SetBusy(bool busy)
        {
            grid.Enabled = !busy;
            buttonExport.Enabled = !busy;
        }

        // A regarder avant de diffuser : interdite, introuvable, ou droits pas clairs
        private bool IsProblem(ExportLivery l)
        {
            // en premier : une ligne "Active seulement" n'a pas de droits
            if (l.OnlyActive || (checkActive.Checked && l.ActiveName != ""))
                return true;

            return l.State == LiveryState.Forbidden || l.State == LiveryState.Missing
                || (l.State == LiveryState.Packed && l.License.EffectiveStatus == LiveryLicenses.StatusUnclear);
        }

        private void FillGrid()
        {
            if (_plan == null)
                return;

            _loading = true;
            try
            {
                grid.Rows.Clear();

                // Les livrees "Active seulement" sont rangees avec leur avion
                IEnumerable<ExportLivery> shown = _plan.Rows;
                if (checkActive.Checked)
                    shown = shown.Concat(_plan.ActiveOnly);

                // avions puis helicopteres, noms propres (voir Campaign_Edit_Grid_Sort.cs)
                var sorted = Campaign_Edit_Grid_Sort.OrderByAircraft(shown, r => r.Type).ThenBy(r => r.Name, new Campaign_Edit_Grid_Sort.NaturalComparer()).ToList();

                // Les livrees a telecharger d'un meme fichier (meme lien) se suivent
                var groups = sorted.Where(IsDownload).GroupBy(FileOf, StringComparer.OrdinalIgnoreCase).ToList();
                _sameFile = groups.ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                var place = new Dictionary<ExportLivery, int>();

                foreach (ExportLivery l in sorted)
                {
                    if (place.ContainsKey(l))
                        continue;

                    var together = IsDownload(l) ? groups.First(g => g.Contains(l)).ToList() : new List<ExportLivery> { l };

                    foreach (ExportLivery one in together)
                        place[one] = place.Count;
                }

                var all = sorted.OrderBy(l => place[l]);

                foreach (ExportLivery l in all.Where(r => !checkProblems.Checked || IsProblem(r)))
                {
                    DataGridViewRow row = grid.Rows[grid.Rows.Add()];
                    row.Tag = l;
                    row.Cells[ColFolder].Value = "Folder";

                    if (l.OnlyActive)
                        ShowActiveRow(row, l);
                    else
                        ShowRow(row, l);
                }
            }
            finally
            {
                _loading = false;
            }

            UpdateSummary();
        }

        private static bool IsDownload(ExportLivery l)
        {
            return !l.OnlyActive && (l.State == LiveryState.Forbidden || l.State == LiveryState.Missing);
        }

        private static string FileOf(ExportLivery l)
        {
            return LiveryDownloads.FileKey(l.Link, l.Folder + "|" + l.Name);
        }

        private void ShowInstalled(DataGridViewRow row, bool installed)
        {
            DataGridViewCell cell = row.Cells[ColInstalled];
            cell.Value = installed ? "Yes" : "No";
            cell.Style.ForeColor = installed ? Color.DarkGreen : Color.Firebrick;
        }

        // Nom propre (le vrai nom est dans l'infobulle) ; l'etiquette est dessinee a droite
        private void ShowAircraft(DataGridViewRow row, string type)
        {
            DataGridViewCell cell = row.Cells[ColAircraft];
            string badge = Campaign_Edit_Grid_Sort.Badge(type);

            cell.Value = Campaign_Edit_Grid_Sort.DisplayName(type);
            cell.Tag = badge;
            cell.ToolTipText = type + (badge != "" ? "  (mod)" : "");
        }

        private void Grid_CellPaintingAircraft(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            string columnName = grid.Columns[e.ColumnIndex].Name;

            // pas de bouton "Test" sur une livree du jeu ou "Active seulement" : case vide
            if (columnName == ColTest)
            {
                var one = grid.Rows[e.RowIndex].Tag as ExportLivery;

                if (one == null || one.Official || one.OnlyActive)
                {
                    e.PaintBackground(e.ClipBounds, false);
                    e.Handled = true;
                }

                return;
            }

            if (columnName != ColAircraft)
                return;

            string badge = grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Tag as string;

            if (!string.IsNullOrEmpty(badge))
                Campaign_Edit_Grid_Sort.PaintBadge(e, badge);
        }

        private void ShowRow(DataGridViewRow row, ExportLivery l)
        {
            ShowAircraft(row, l.Type);
            row.Cells[ColLivery].Value = l.Name;
            row.Cells[ColSquads].Value = string.Join(", ", l.Squads);
            ShowInstalled(row, l.State != LiveryState.Missing);
            row.Cells[ColTest].Value = "Test";
            row.Cells[ColNotes].Value = l.License != null ? (l.License.Notes ?? "") : "";
            row.Cells[ColSize].Value = l.Bytes > 0 ? CampaignExporter.SizeText(l.Bytes) : "";
            row.Cells[ColStatus].Value = l.License == null || l.License.UserStatus == "" ? AutoText : l.License.UserStatus;
            row.Cells[ColInMod].Value = l.License != null && l.License.IsInMod;
            row.Cells[ColLink].Value = l.License != null && l.License.Link.Trim() == "-" ? "-" : l.Link;
            // "-" reste visible : en vidant la case on revient a l'auteur trouve par le scan
            row.Cells[ColAuthor].Value = l.License != null && l.License.Author.Trim() == "-" ? "-" : l.Author;

            // Les livrees du jeu n'ont rien a regler
            if (l.Official)
                row.ReadOnly = true;

            string result;
            Color back = Color.White;

            switch (l.State)
            {
                case LiveryState.Official:
                    result = "DCS livery, already in the game";
                    break;
                case LiveryState.InMod:
                    result = "In a mod, not sent";
                    break;
                case LiveryState.Missing:
                    result = "Not on this PC - " + (l.Link == "" ? "ADD A LINK" : "player downloads it");
                    back = Color.FromArgb(255, 230, 190);
                    break;
                case LiveryState.Forbidden:
                    result = "Sharing not allowed - " + (l.Link == "" ? "ADD A LINK" : "player downloads it");
                    back = Color.FromArgb(255, 220, 220);
                    break;
                default:
                    result = "In package";
                    if (l.License.EffectiveStatus == LiveryLicenses.StatusUnclear)
                    {
                        result += ", rights unclear";
                        back = Color.FromArgb(255, 245, 205);
                    }
                    break;
            }

            int same;
            if (IsDownload(l) && _sameFile.TryGetValue(FileOf(l), out same) && same > 1)
                result += ", same file (" + same + " liveries)";

            row.Cells[ColResult].Value = result;
            row.DefaultCellStyle.BackColor = back;

            // Infobulle : ou est la livree et ce que ses fichiers disent
            string tip = (l.Path ?? "Not found on this PC")
                + (l.License == null || l.License.Evidence == "" ? "" : "\r\n\r\n" + l.License.Evidence.Replace("\n", "\r\n\r\n"));

            if (checkActive.Checked && l.ActiveName != "")
            {
                string warning = "Active writes this name differently:\r\n\"" + l.ActiveName + "\"\r\n"
                    + "Init is the one you send.";

                row.Cells[ColLivery].Value = WarningMark + l.Name;
                row.Cells[ColResult].ToolTipText = warning;
                tip = warning + "\r\n\r\n" + tip;
            }

            row.Cells[ColLivery].ToolTipText = tip;
        }

        // Ligne grisee : la livree est dans Active mais pas dans Init, rien a regler ici
        private void ShowActiveRow(DataGridViewRow row, ExportLivery l)
        {
            // pas de fleche de liste sur cette ligne (on ne remplace pas la cellule, on la masque)
            ((DataGridViewComboBoxCell)row.Cells[ColStatus]).DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing;

            ShowAircraft(row, l.Type);
            row.Cells[ColLivery].Value = WarningMark + l.Name;
            row.Cells[ColSquads].Value = string.Join(", ", l.Squads);
            ShowInstalled(row, l.Path != null);
            row.Cells[ColResult].Value = "Only in Active, not sent";

            row.ReadOnly = true;
            row.DefaultCellStyle.BackColor = Color.FromArgb(225, 225, 225);
            row.DefaultCellStyle.ForeColor = Color.FromArgb(90, 90, 90);

            string tip = "This livery is in Active but not in Init.\r\nIt will NOT be sent.\r\n"
                + "To send it, add it to the squadron in Init."
                + (l.Path == null ? "\r\n\r\nNot found on this PC." : "\r\n\r\n" + l.Path);

            row.Cells[ColLivery].ToolTipText = tip;
            row.Cells[ColResult].ToolTipText = tip;
        }

        private void UpdateSummary()
        {
            List<ExportLivery> packed = _plan.Liveries;
            int noLink = _plan.Forbidden.Concat(_plan.Missing).Count(l => l.Link == "");
            int unclear = packed.Count(l => l.License.EffectiveStatus == LiveryLicenses.StatusUnclear);
            int active = checkActive.Checked ? _plan.ActiveOnly.Count + _plan.Rows.Count(l => l.ActiveName != "") : 0;

            labelSummary.Text = packed.Count + " in package (" + CampaignExporter.SizeText(packed.Sum(l => l.Bytes)) + ")   "
                + "To download: " + (_plan.Forbidden.Count + _plan.Missing.Count) + "   In a mod: " + _plan.InMod.Count
                + "\r\nTo check: " + noLink + " without download link, " + unclear + " with unclear rights"
                + (active == 0 ? "." : ", " + active + " " + WarningMark + "Active differs.");

            if (_plan.Rows.Count == 0)
                labelSummary.Text = "No livery is used by the squadrons of this campaign.";

            // noms des dossiers d'avions absents : on le dit, la liste n'est pas reecrite
            if (_plan.Notes.Count > 0)
                labelSummary.Text = "Download list NOT written: aircraft folder names (UTIL_Data.lua) are not loaded.";
        }

        private void Grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_loading || e.RowIndex < 0)
                return;

            DataGridViewRow row = grid.Rows[e.RowIndex];
            var livery = row.Tag as ExportLivery;

            if (livery == null || livery.Official || livery.OnlyActive)
                return;

            string column = grid.Columns[e.ColumnIndex].Name;
            string value = (Convert.ToString(row.Cells[e.ColumnIndex].Value) ?? "").Trim();
            Action<LiveryLicenseEntry> change;

            if (column == ColStatus)
                change = x => x.UserStatus = value == AutoText ? "" : value;
            else if (column == ColInMod)
                change = x => x.SetInMod(row.Cells[ColInMod].Value is bool b && b);
            else if (column == ColNotes)
            {
                string notes = value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
                change = x => x.Notes = notes;
            }
            else if (column != ColAuthor && column != ColLink)
                return;
            else
                change = null;      // depend de chaque ligne, voir Save

            if (!Save(livery, column, value, change))
                return;

            // le lien tape vaut peut-etre pour toutes les lignes selectionnees (un fichier, plusieurs livrees)
            List<ExportLivery> others = column == ColLink && _editedRows.Contains(livery)
                ? _editedRows.Where(l => l != livery).ToList() : new List<ExportLivery>();
            _editedRows = new List<ExportLivery>();

            // on rafraichit apres la fin de la saisie (les lignes d'un meme fichier se regroupent)
            BeginInvoke(new Action(() =>
            {
                if (others.Count > 0 && MessageBox.Show("Use this link for the " + others.Count + " other selected liveries too?",
                        "Export Check", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    foreach (ExportLivery other in others)
                        if (!Save(other, ColLink, value, null))
                            break;
                }

                Redraw();
                CampaignExporter.AutoWriteDownloadList(CampaignsRoot, _campaign, _plan);
            }));
        }

        // Enregistre une saisie. Auteur et lien : identique a la valeur automatique, ou vide = rien de saisi
        private bool Save(ExportLivery livery, string column, string value, Action<LiveryLicenseEntry> change)
        {
            // une valeur deja saisie n'est pas effacee parce qu'elle est aussi dans la liste de la campagne
            if (change == null && column == ColAuthor)
                change = x => x.Author = value == livery.AutoAuthor && (x.Author ?? "").Trim() == "" ? "" : value;
            else if (change == null)
                change = x => x.Link = value == livery.AutoLink && (x.Link ?? "").Trim() == "" ? "" : value;

            // Livree introuvable et jamais vue : on lui cree sa ligne dans le fichier
            LiveryLicenseEntry source = livery.License
                ?? new LiveryLicenseEntry { Folder = livery.Folder, Livery = livery.Name, Path = livery.Path ?? "" };

            LiveryLicenseEntry updated = LiveryLicenses.Update(source, change);

            if (updated == null)
            {
                MessageBox.Show("The file could not be saved:\r\n" + LiveryLicenses.FilePath, "Export Check");
                return false;
            }

            livery.License = updated;

            // case videe : la liste de la campagne ne doit pas remettre l'ancienne valeur
            if (value == "" && column == ColLink)
            {
                CampaignExporter.ForgetListed(updated.Key, true, false);
                livery.ListedLink = "";
            }
            if (value == "" && column == ColAuthor)
            {
                CampaignExporter.ForgetListed(updated.Key, false, true);
                livery.ListedAuthor = "";
            }

            return true;
        }

        // Reaffiche la liste en gardant la position et la cellule courante
        private void Redraw()
        {
            if (IsDisposed || _plan == null || grid.IsCurrentCellInEditMode)
                return;

            var current = grid.CurrentRow?.Tag as ExportLivery;
            int column = grid.CurrentCell?.ColumnIndex ?? 0;
            int top = grid.FirstDisplayedScrollingRowIndex;

            FillGrid();

            DataGridViewRow row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag == current);
            if (row != null)
                grid.CurrentCell = row.Cells[column];

            if (top >= 0 && top < grid.Rows.Count)
                grid.FirstDisplayedScrollingRowIndex = top;
        }

        // Bouton "Test" : ouvre le lien tel qu'il est tape, pour verifier qu'il marche
        private void Grid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            // bouton "Folder" : le dossier de la livree
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && grid.Columns[e.ColumnIndex].Name == ColFolder)
            {
                var one = grid.Rows[e.RowIndex].Tag as ExportLivery;

                if (one != null)
                    FolderOpener.Hint(grid, FolderOpener.OpenLivery(!string.IsNullOrEmpty(one.Folder) ? one.Folder : one.Type, one.Name, one.Path));

                return;
            }

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != ColTest)
                return;

            var livery = grid.Rows[e.RowIndex].Tag as ExportLivery;

            if (livery == null || livery.Official || livery.OnlyActive)
                return;

            grid.EndEdit();     // un lien en cours de saisie est d'abord enregistre

            string link = (Convert.ToString(grid.Rows[e.RowIndex].Cells[ColLink].Value) ?? "").Trim();

            if (link == "" || link == "-")
            {
                MessageBox.Show("Type the download link first, then click Test.", "Check Liveries");
                return;
            }

            if (LiveryDownloads.Links(link).Count == 0)
            {
                MessageBox.Show("This is not a web address:\r\n" + link + "\r\n\r\nIt should look like https://github.com/... or discord.gg/...", "Check Liveries");
                return;
            }

            LiveryDownloads.OpenLinks(link);
        }

        // Double clic : sur la livree -> son dossier ; sur le lien (colonne Result) -> la page web
        private void Grid_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            var livery = grid.Rows[e.RowIndex].Tag as ExportLivery;
            if (livery == null)
                return;

            string column = grid.Columns[e.ColumnIndex].Name;

            try
            {
                if (column == ColLivery && livery.Path != null)
                {
                    if (File.Exists(livery.Path))
                        Process.Start("explorer.exe", "/select,\"" + livery.Path + "\"");
                    else if (Directory.Exists(livery.Path))
                        Process.Start(new ProcessStartInfo { FileName = livery.Path, UseShellExecute = true });
                }
                else if (column == ColResult)
                {
                    LiveryDownloads.OpenLinks(livery.Link);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucExportCheck | ouverture impossible : " + ex.Message);
            }
        }

        // Ouvre Doc\ de la campagne, sur la liste si elle existe
        private void ButtonFolder_Click(object sender, EventArgs e)
        {
            if (_campaign == "")
                return;

            try
            {
                string doc = Path.Combine(CampaignsRoot, _campaign, "Doc");
                string list = Path.Combine(doc, CampaignExporter.NotIncludedName);

                Directory.CreateDirectory(doc);

                if (File.Exists(list))
                    Process.Start("explorer.exe", "/select,\"" + list + "\"");
                else
                    Process.Start(new ProcessStartInfo { FileName = doc, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucExportCheck | ouverture du dossier impossible : " + ex.Message);
            }
        }

        // Une copie de Doc\Required_downloads.tsv, a donner a un collegue (Get Liveries > "Import links...")
        private void ButtonCopyList_Click(object sender, EventArgs e)
        {
            if (_campaign == "" || _plan == null)
                return;

            grid.EndEdit();

            try
            {
                CampaignExporter.AutoWriteDownloadList(CampaignsRoot, _campaign, _plan);      // la liste est a jour

                string list = Path.Combine(CampaignsRoot, _campaign, "Doc", LiveryDownloads.ManifestName);

                if (!File.Exists(list))
                {
                    MessageBox.Show("The download list does not exist yet for this campaign.", "Check Liveries");
                    return;
                }

                using (var dialog = new SaveFileDialog { Title = "Save a copy of the download list", FileName = LiveryDownloads.ManifestName, Filter = "Download list (*.tsv)|*.tsv" })
                {
                    if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                        return;

                    File.Copy(list, dialog.FileName, true);
                    MessageBox.Show("Done. Your colleague can use \"Import links...\" in the Get Liveries tab.", "Check Liveries");
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucExportCheck | copie de la liste impossible : " + ex.Message);
                MessageBox.Show("The copy failed: " + ex.Message, "Check Liveries");
            }
        }

        // Ajoute les liens et auteurs d'un fichier Required_downloads.tsv recu (rien n'est ecrase)
        private void ButtonImportList_Click(object sender, EventArgs e)
        {
            grid.EndEdit();

            using (var dialog = new OpenFileDialog { Title = "Import links", Filter = "Download list (*.tsv)|*.tsv|All files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                string report = LiveryLicenses.ImportDownloadsFile(dialog.FileName);
                MessageBox.Show(report + "\r\n\r\nNothing existing was overwritten.", "Check Liveries");
            }

            LoadCampaign(_campaign);
        }

        private async void ButtonExport_Click(object sender, EventArgs e)
        {
            grid.EndEdit();
            await CampaignExportOptions_Form.RunExportAsync(FindForm(), CampaignsRoot, _campaign);
        }
    }

    // ---- Branchement sur le panneau de droite de la campagne ----
    public partial class ucCampaign
    {
        private TabPage _exportTab;
        private ucExportCheck _exportView;
        private string _exportCampaign = "";
        private TabPage _modsTab;
        private ucModsCheck _modsView;

        // A appeler dans le constructeur, APRES "CampaignTab.Selected += CampaignTab_Selected;"
        private void BuildExportTab()
        {
            BuildDownloadsTab();      // onglet "Get Liveries" (ucDownloads.cs)
            _downloadsTab.Text = "Get Liveries";
            BuildDownloadModsPart();  // onglet "Get Mods" (ucDownloadMods.cs)
            BuildWideButton();        // bouton <=> en haut a droite
            BuildTabWarnings();       // triangles d'avertissement Get Mods / Get Liveries (CampaignTabWarnings.cs)

            // trop d'onglets pour une ligne : Windows les met sur plusieurs rangees, et suit la largeur
            CampaignTab.Multiline = true;
            CampaignTab.Appearance = TabAppearance.FlatButtons;

            _exportTab = new TabPage("Check Liveries") { UseVisualStyleBackColor = true };
            _exportView = new ucExportCheck();
            _exportTab.Controls.Add(_exportView);

            _modsTab = new TabPage("Check Mods") { UseVisualStyleBackColor = true };
            _modsView = new ucModsCheck();
            _modsTab.Controls.Add(_modsView);

            CampaignTab.Selected += (s, e) =>
            {
                if (CampaignTab.SelectedTab == _exportTab)
                {
                    panel_but_monitoring_campaign.Visible = false;   // Init/Active, Save et Reset ne servent pas ici
                    _exportView.LoadCampaign(_exportCampaign);       // relu a chaque ouverture
                }
                else if (CampaignTab.SelectedTab == _modsTab)
                {
                    panel_but_monitoring_campaign.Visible = false;
                    _modsView.LoadCampaign(_exportCampaign);
                }
            };
        }

        // Appelee par RefreshWargameTab, en DERNIER (apres RefreshTimeTabVisibility)
        private void RefreshExportTab(string campaignName)
        {
            _exportCampaign = campaignName ?? "";

            bool show = _exportCampaign != "" && ParamConf.UserLevel == UserLevel.CampaignMaker;

            foreach (TabPage page in new[] { _exportTab, _modsTab })
            {
                if (!show)
                    CampaignTab.TabPages.Remove(page);
                else if (!CampaignTab.TabPages.Contains(page))
                    CampaignTab.TabPages.Add(page);
            }

            RefreshDownloadsTab(campaignName);      // pour tous les utilisateurs
            RefreshDownloadModsPart();
            ArrangeLastTabs();

            if (show && CampaignTab.SelectedTab == _exportTab)
                _exportView.LoadCampaign(_exportCampaign);
            else if (show && CampaignTab.SelectedTab == _modsTab)
                _modsView.LoadCampaign(_exportCampaign);
        }

        // ---- Bouton <=> : le panneau de droite devient assez large pour l'onglet ouvert (re-clic : tout revient) ----
        private Button _wideButton;
        private readonly ToolTip _wideTip = new ToolTip();
        private const int WideMaxColumn = 450;      // une colonne ne demande jamais plus (un long lien ne prend pas tout l'ecran)

        private void BuildWideButton()
        {
            _wideButton = new Button
            {
                Text = "\u21D4",
                Width = 36,
                Height = 24,
                TabStop = false,
                FlatStyle = FlatStyle.Flat,
                Anchor = AnchorStyles.Top | AnchorStyles.Right,
                Font = new Font("Segoe UI", 10f, FontStyle.Bold)
            };
            _wideButton.Location = new Point(Width - _wideButton.Width - 4, 2);
            _wideTip.SetToolTip(_wideButton, "Make this panel wide enough for the open tab.\r\nClick again to go back.");

            Controls.Add(_wideButton);
            _wideButton.BringToFront();

            _wideButton.Click += (s, e) =>
            {
                Main_Form main = Main_Form.Instance;

                if (main == null)
                    return;

                // retour en arriere (mode large, ou separateur deplace a la main) : rien a mesurer
                bool goingBack = main.IsWide || main.HasManualSplit;
                int extra = goingBack ? 0 : MissingWidth();

                main.ToggleWideRight(extra);
                _wideButton.BackColor = main.IsWide ? Color.LightSkyBlue : SystemColors.Control;

                if (!goingBack && !main.IsWide)
                    _wideTip.Show(extra <= 0 ? "This tab already fits." : "The panel cannot be wider.", _wideButton, -120, _wideButton.Height + 2, 2000);
            };
        }

        // Largeur (px) qui manque a l'onglet ouvert pour tout montrer (plus large grille, ou texte de Bugs) ; -1 = rien a mesurer
        private int MissingWidth()
        {
            TabPage page = CampaignTab.SelectedTab;

            if (page == null)
                return -1;

            if (page == tabPage12)
                return MissingTextWidth(page.Controls.OfType<RichTextBox>().FirstOrDefault());

            List<DataGridView> grids = AllControls(page).OfType<DataGridView>().Where(g => g.Visible && g.Width > 0).ToList();

            if (grids.Count == 0)
                return -1;

            int missing = 0;

            foreach (DataGridView g in grids)
            {
                int need = (g.RowHeadersVisible ? g.RowHeadersWidth : 0) + SystemInformation.VerticalScrollBarWidth + 6;

                foreach (DataGridViewColumn col in g.Columns.Cast<DataGridViewColumn>().Where(c => c.Visible))
                {
                    int pref;

                    try
                    {
                        pref = col.GetPreferredWidth(DataGridViewAutoSizeColumnMode.AllCells, true);
                    }
                    catch (Exception)
                    {
                        pref = col.Width;
                    }

                    need += Math.Max(col.MinimumWidth, Math.Min(WideMaxColumn, pref));
                }

                missing = Math.Max(missing, need - g.ClientSize.Width);
            }

            return missing;
        }

        // Onglet Bugs : largeur qui manque pour voir en entier la ligne la plus longue
        private static int MissingTextWidth(RichTextBox box)
        {
            if (box == null || box.Lines.Length == 0)
                return -1;

            int longest = box.Lines.Max(line => TextRenderer.MeasureText(line, box.Font).Width);

            return longest + SystemInformation.VerticalScrollBarWidth + 30 - box.ClientSize.Width;
        }

        private static IEnumerable<Control> AllControls(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                yield return c;

                foreach (Control sub in AllControls(c))
                    yield return sub;
            }
        }

        // Ordre des derniers onglets, de gauche a droite : Maps, Time jump, Check Liveries, Check Mods, Get Liveries, Get Mods
        private void ArrangeLastTabs()
        {
            List<TabPage> now = CampaignTab.TabPages.Cast<TabPage>().ToList();
            List<TabPage> last = new[] { _mapTab, _timeTab, _exportTab, _modsTab, _downloadsTab, _getModsTab }.Where(now.Contains).ToList();

            if (now.SequenceEqual(now.Except(last).Concat(last)))
                return;                             // deja dans le bon ordre

            TabPage selected = CampaignTab.SelectedTab;

            foreach (TabPage page in last)
                CampaignTab.TabPages.Remove(page);

            foreach (TabPage page in last)
                CampaignTab.TabPages.Add(page);

            if (selected != null && CampaignTab.TabPages.Contains(selected))
                CampaignTab.SelectedTab = selected;
        }
    }
}
