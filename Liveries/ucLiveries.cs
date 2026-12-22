// Fichier : ucLiveries.cs
// But : onglet "Liveries" de DCE_Manager.
//   - les livrees sont groupees par aeronef : un clic sur la ligne de l'aeronef les deplie
//   - noms d'aeronef propres et classement (avions puis helicos) : voir Campaign_Edit_Grid_Sort.cs
//   - liste les livrees custom (Saved Games) avec ce que disent leurs readme / licences (voir LiveryLicenses.cs)
//   - l'utilisateur peut corriger le statut, ajouter le lien de telechargement et des notes
//   - tout est enregistre dans Documents\DCE_Manager\LiveryLicenses\ (a l'abri d'une desinstallation)
//   - l'Export de campagne s'en sert : une livree "Forbidden" n'est pas mise dans le zip.
//
// Construit en code (pas de Designer), comme CampaignExportOptions_Form.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager.UserControls
{
    public class ucLiveries : UserControl
    {
        private const string FileVersion = "ucLiveries.cs v1.5";

        private const string AutoText = "(auto)";

        private readonly DataGridView grid;
        private readonly Button buttonScan;
        private readonly Button buttonFullScan;
        private readonly Button buttonCopy;
        private readonly Button buttonFolder;
        private readonly ComboBox comboFilter;
        private readonly TextBox textSearch;
        private readonly Label labelInfo;
        private readonly Label labelHelp;
        private readonly CheckBox checkSaved;
        private readonly CheckBox checkCore;

        // Livrees du jeu (DCS core) : lues seulement quand on coche la case, jamais enregistrees, lecture seule
        private const string CoreOrigin = "DCS core";
        private List<LiveryLicenseEntry> coreEntries = new List<LiveryLicenseEntry>();
        private Dictionary<string, LiveryLicenseEntry> coreByKey = new Dictionary<string, LiveryLicenseEntry>(StringComparer.OrdinalIgnoreCase);
        private bool coreLoaded;
        private bool coreLoading;

        private Dictionary<string, LiveryLicenseEntry> store = new Dictionary<string, LiveryLicenseEntry>(StringComparer.OrdinalIgnoreCase);
        private bool loading;
        private bool scanning;
        private string lastScanText = "";           // "Scan done in ..." affiche dans la barre du bas
        private readonly Font linkDetectedFont;     // gris italique : lien trouve par le scan (pas saisi par l'utilisateur)
        private readonly Font groupFont;            // gras : ligne d'un aeronef

        // Une ligne "aeronef" et ses livrees (Tag de la ligne ; les lignes de livree ont leur cle en Tag)
        private class Group
        {
            public string Key;          // nom + etiquette : "F-105D|VSN" et "F-105D|" restent deux groupes
            public string Name;         // nom affiche : "A-6E" (les dossiers A6E et A-6E sont reunis)
            public string Badge = "";   // VWV, VSN, M ou rien
            public bool Helicopter;
            public string SortName;
            public List<LiveryLicenseEntry> Entries = new List<LiveryLicenseEntry>();
        }

        // Groupes deplies : sans filtre, et pendant un filtre / une recherche
        private readonly HashSet<string> opened = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> openedFiltered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string lastFilterKey = "";
        private bool filtering;
        private int shownCount;                     // nombre de livrees apres filtre
        private const int AutoOpenLimit = 200;      // recherche : on deplie tout seul jusqu'a ce nombre

        private string sortColumn = ColFolder;
        private bool sortDown;

        // noms des colonnes
        private const string ColFolder = "colFolder";
        private const string ColLivery = "colLivery";
        private const string ColAuthor = "colAuthor";
        private const string ColOrigin = "colOrigin";
        private const string ColDetected = "colDetected";
        private const string ColStatus = "colStatus";
        private const string ColInMod = "colInMod";
        private const string ColLink = "colLink";
        private const string ColNotes = "colNotes";
        private const string ColEvidence = "colEvidence";
        private const string ColDisk = "colDisk";

        public ucLiveries()
        {
            Dock = DockStyle.Fill;

            // ----- barre du haut -----
            var top = new Panel { Dock = DockStyle.Top, Height = 124 };

            buttonScan = new Button { Text = "Scan liveries", Width = 110, Height = 28, Left = 10, Top = 8 };
            buttonScan.Click += ButtonScan_Click;

            buttonFullScan = new Button { Text = "Full rescan", Width = 100, Height = 28, Left = 128, Top = 8 };
            buttonFullScan.Click += ButtonScan_Click;

            buttonCopy = new Button { Text = "Save a copy to...", Width = 120, Height = 28, Left = 236, Top = 8 };
            buttonCopy.Click += ButtonCopy_Click;

            buttonFolder = new Button { Text = "Open folder", Width = 100, Height = 28, Left = 364, Top = 8 };
            buttonFolder.Click += ButtonFolder_Click;

            var labelFilter = new Label { Text = "Show:", AutoSize = true, Left = 480, Top = 14 };

            comboFilter = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130, Left = 525, Top = 10 };
            comboFilter.Items.AddRange(new object[] { "All", "Forbidden", "Unclear", "Permitted", "No info", "Not on this PC" });
            comboFilter.SelectedIndex = 0;
            comboFilter.SelectedIndexChanged += (s, e) => { if (!loading) FillGrid(); };

            var labelSearch = new Label { Text = "Search:", AutoSize = true, Left = 670, Top = 14 };

            textSearch = new TextBox { Width = 180, Left = 720, Top = 10 };
            textSearch.TextChanged += (s, e) => { if (!loading) FillGrid(); };

            checkSaved = new CheckBox { Text = "Saved Games", Checked = true, AutoSize = true, Left = 915, Top = 12 };
            checkSaved.CheckedChanged += (s, e) => { if (!loading) FillGrid(); };

            checkCore = new CheckBox { Text = "DCS core", Checked = false, AutoSize = true, Left = 1020, Top = 12 };
            checkCore.CheckedChanged += CheckCore_CheckedChanged;

            labelHelp = new Label
            {
                AutoSize = false,
                Left = 10,
                Top = 42,
                Height = 78,
                Width = 1000,
                ForeColor = Color.DimGray,
                Text = "Status (you): \"(auto)\" uses what the scan found. Choose Permitted / Unclear / Forbidden to override it. " +
                       "A Forbidden livery is NOT put in the exported campaign package; it is listed in Doc\\" + CampaignExporter.NotIncludedName + " with its link. " +
                       "\"In a mod\": the livery comes with an aircraft mod, it is not exported. " +
                       "Author and download link: grey italic = found by the scan, black = typed by you (clear the cell to go back to the found one; " +
                       "type - to show no author). " +
                       "\"Scan liveries\" is quick (unchanged liveries are skipped); use \"Full rescan\" after you edited a readme. Click an aircraft line to show or hide its liveries. Click a column title to sort " +
                       "(planes first, then helicopters). " +
                       "\"DCS core\" also shows the liveries of the game itself (read only, no licence check). " +
                       "Double-click a livery to open its folder, a link to open it, or \"What the scan found\" to read the file and the sentence."
            };

            top.Controls.Add(buttonScan);
            top.Controls.Add(buttonFullScan);
            top.Controls.Add(buttonCopy);
            top.Controls.Add(buttonFolder);
            top.Controls.Add(labelFilter);
            top.Controls.Add(comboFilter);
            top.Controls.Add(labelSearch);
            top.Controls.Add(textSearch);
            top.Controls.Add(checkSaved);
            top.Controls.Add(checkCore);
            top.Controls.Add(labelHelp);
            top.Resize += (s, e) => labelHelp.Width = top.Width - 20;     // le texte passe a la ligne

            // ----- barre du bas -----
            labelInfo = new Label { Dock = DockStyle.Bottom, Height = 36, Padding = new Padding(8, 4, 8, 4), ForeColor = Color.DimGray };

            // ----- grille -----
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
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };

            AddTextColumn(ColFolder, "Aircraft", 200, true);
            grid.Columns[ColFolder].DefaultCellStyle.Padding = Campaign_Edit_Grid_Sort.TagPadding;   // la place de l'etiquette
            AddTextColumn(ColLivery, "Livery", 190, true);
            AddTextColumn(ColAuthor, "Author", 120, false);
            AddTextColumn(ColOrigin, "Origin", 85, true);
            AddTextColumn(ColDetected, "Detected", 75, true);

            var status = new DataGridViewComboBoxColumn
            {
                Name = ColStatus,
                HeaderText = "Status (you)",
                Width = 90,
                FlatStyle = FlatStyle.Flat
            };
            status.Items.AddRange(new object[] { AutoText, LiveryLicenses.StatusPermitted, LiveryLicenses.StatusUnclear, LiveryLicenses.StatusForbidden });
            grid.Columns.Add(status);
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = ColInMod, HeaderText = "In a mod", Width = 65 });

            AddTextColumn(ColLink, "Download link", 240, false);
            AddTextColumn(ColNotes, "Notes (you)", 160, false);
            AddTextColumn(ColEvidence, "What the scan found", 500, true);
            AddTextColumn(ColDisk, "On this PC", 70, true);

            // le classement est fait ici (le tri automatique melangerait les aeronefs et leurs livrees)
            foreach (DataGridViewColumn c in grid.Columns)
                c.SortMode = DataGridViewColumnSortMode.Programmatic;

            linkDetectedFont = new Font(grid.Font, FontStyle.Italic);
            groupFont = new Font(grid.Font, FontStyle.Bold);

            grid.ColumnHeaderMouseClick += Grid_ColumnHeaderMouseClick;
            grid.CellClick += Grid_CellClick;
            grid.CellPainting += Grid_CellPainting;
            grid.CurrentCellDirtyStateChanged += Grid_CurrentCellDirtyStateChanged;
            grid.CellValueChanged += Grid_CellValueChanged;
            grid.CellDoubleClick += Grid_CellDoubleClick;
            grid.DataError += (s, e) => { e.ThrowException = false; };

            // IMPORTANT : le Fill (grille) est ajoute AVANT les Top / Bottom
            Controls.Add(grid);
            Controls.Add(labelInfo);
            Controls.Add(top);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && linkDetectedFont != null)
                linkDetectedFont.Dispose();

            if (disposing && groupFont != null)
                groupFont.Dispose();

            base.Dispose(disposing);
        }

        // Ordre de gravite : Forbidden, Unclear, Permitted, No info
        private static int SeverityRank(string status)
        {
            switch (status)
            {
                case LiveryLicenses.StatusForbidden: return 0;
                case LiveryLicenses.StatusUnclear: return 1;
                case LiveryLicenses.StatusPermitted: return 2;
                default: return 3;
            }
        }

        private void Grid_ColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.ColumnIndex < 0)
                return;

            string column = grid.Columns[e.ColumnIndex].Name;
            sortDown = column == sortColumn && !sortDown;
            sortColumn = column;

            int scroll = grid.HorizontalScrollingOffset;
            FillGrid();
            grid.HorizontalScrollingOffset = scroll;
        }

        // Classe les livrees d'un aeronef suivant la colonne choisie (la colonne "Aircraft" classe les aeronefs)
        private List<LiveryLicenseEntry> SortEntries(List<LiveryLicenseEntry> entries)
        {
            Func<LiveryLicenseEntry, object> value;

            switch (sortColumn)
            {
                case ColAuthor: value = e => e.EffectiveAuthor; break;
                case ColOrigin: value = e => e.Origin; break;
                case ColDetected: value = e => SeverityRank(e.DetectedStatus); break;   // le plus grave d'abord
                case ColStatus: value = e => SeverityRank(e.EffectiveStatus); break;
                case ColInMod: value = e => e.IsInMod ? 0 : 1; break;
                case ColLink: value = e => e.EffectiveLink; break;
                case ColNotes: value = e => e.Notes; break;
                case ColEvidence: value = e => e.Evidence; break;
                case ColDisk: value = e => e.OnDisk ? 1 : 0; break;
                default: value = e => e.Livery; break;
            }

            var natural = new Campaign_Edit_Grid_Sort.NaturalComparer();
            var comparer = Comparer<object>.Create((a, b) =>
                a is int ? ((int)a).CompareTo((int)b) : natural.Compare(Convert.ToString(a), Convert.ToString(b)));

            bool down = sortDown && sortColumn != ColFolder;
            var sorted = down ? entries.OrderByDescending(value, comparer) : entries.OrderBy(value, comparer);

            return sorted.ThenBy(e => e.Livery, natural).ToList();
        }

        // Range les livrees par aeronef : avions puis helicos
        private List<Group> MakeGroups(List<LiveryLicenseEntry> entries)
        {
            var groups = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in entries.GroupBy(e => e.Folder, StringComparer.OrdinalIgnoreCase))
            {
                string name = Campaign_Edit_Grid_Sort.DisplayName(folder.Key);

                string badge = Campaign_Edit_Grid_Sort.Badge(folder.Key);
                if (badge == "" && folder.Any(e => e.IsInModFolder))
                    badge = "M";

                // meme nom propre mais mods differents (ex. F-105D VSN et F-105D du jeu) : deux groupes
                // (les dossiers M et sans etiquette d'un meme nom restent ensemble)
                string key = name + "|" + (badge == "VWV" || badge == "VSN" ? badge : "");

                Group group;
                if (!groups.TryGetValue(key, out group))
                    groups[key] = group = new Group { Key = key, Name = name, SortName = Campaign_Edit_Grid_Sort.SortName(folder.Key) };

                group.Entries.AddRange(folder);

                // VWV / VSN passe avant le simple M
                if (badge != "" && (group.Badge == "" || group.Badge == "M"))
                    group.Badge = badge;

                group.Helicopter |= Campaign_Edit_Grid_Sort.IsHelicopterName(folder.Key);
            }

            var natural = new Campaign_Edit_Grid_Sort.NaturalComparer();
            var planesFirst = groups.Values.OrderBy(g => g.Helicopter);

            return (sortDown && sortColumn == ColFolder
                ? planesFirst.ThenByDescending(g => g.SortName, natural).ThenBy(g => g.Key)
                : planesFirst.ThenBy(g => g.SortName, natural).ThenBy(g => g.Key)).ToList();
        }

        private void AddTextColumn(string name, string header, int width, bool readOnly)
        {
            var col = new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = readOnly };
            grid.Columns.Add(col);
        }

        // ------------------------------------------------------------------
        //  Appele par Main_Form quand on ouvre l'onglet
        // ------------------------------------------------------------------
        public void RefreshFromDisk()
        {
            if (scanning)
                return;

            FormUtils.LogRegister(FileVersion + " | RefreshFromDisk | " + LiveryLicenses.BuildTag);

            Campaign_Edit_Grid_Sort.ReadModFolders();

            store = LiveryLicenses.Load();
            FillGrid();
        }

        // ------------------------------------------------------------------
        //  Remplissage de la grille (avec le filtre et la recherche)
        // ------------------------------------------------------------------
        private void FillGrid()
        {
            loading = true;

            try
            {
                string filter = comboFilter.SelectedItem as string ?? "All";
                string search = (textSearch.Text ?? "").Trim();

                IEnumerable<LiveryLicenseEntry> rows = checkSaved.Checked ? store.Values : Enumerable.Empty<LiveryLicenseEntry>();

                if (checkCore.Checked && coreLoaded)
                    rows = rows.Concat(coreEntries);

                if (filter == "Not on this PC")
                    rows = rows.Where(e => !e.OnDisk);
                else if (filter != "All")
                    rows = rows.Where(e => e.EffectiveStatus == filter);

                if (search != "")
                {
                    rows = rows.Where(e =>
                        e.Folder.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        Campaign_Edit_Grid_Sort.DisplayName(e.Folder).IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        e.Livery.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        e.EffectiveAuthor.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (e.Notes ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (e.Link ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                        (e.DetectedLinks ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0);
                }

                var list = rows.ToList();
                shownCount = list.Count;

                List<Group> groups = MakeGroups(list);

                // nouveau filtre ou nouvelle recherche : on deplie tout seul si le resultat est petit
                filtering = search != "" || filter != "All";
                string filterKey = filter + "\n" + search;

                if (filterKey != lastFilterKey)
                {
                    lastFilterKey = filterKey;
                    openedFiltered.Clear();

                    if (filtering && list.Count <= AutoOpenLimit)
                        openedFiltered.UnionWith(groups.Select(g => g.Key));
                }

                HashSet<string> open = filtering ? openedFiltered : opened;
                var gridRows = new List<DataGridViewRow>();

                foreach (Group group in groups)
                {
                    bool isOpen = open.Contains(group.Key);
                    gridRows.Add(MakeGroupRow(group, isOpen));

                    if (isOpen)
                        gridRows.AddRange(SortEntries(group.Entries).Select(MakeLiveryRow));
                }

                grid.SuspendLayout();
                grid.Rows.Clear();
                grid.Rows.AddRange(gridRows.ToArray());


                foreach (DataGridViewColumn c in grid.Columns)
                    c.HeaderCell.SortGlyphDirection = c.Name != sortColumn ? SortOrder.None
                        : sortDown ? SortOrder.Descending : SortOrder.Ascending;

                grid.ResumeLayout();

                UpdateInfo(shownCount);
            }
            finally
            {
                loading = false;
            }
        }

        // Ligne d'un aeronef (rien n'est modifiable)
        private DataGridViewRow MakeGroupRow(Group group, bool isOpen)
        {
            var row = new DataGridViewRow();
            row.CreateCells(grid);

            row.Tag = group;
            row.ReadOnly = true;
            row.DefaultCellStyle.BackColor = Color.FromArgb(232, 236, 243);
            row.DefaultCellStyle.Font = groupFont;

            SetGroupText(row, group, isOpen);
            return row;
        }

        private void SetGroupText(DataGridViewRow row, Group group, bool isOpen)
        {
            int forbidden = group.Entries.Count(e => e.EffectiveStatus == LiveryLicenses.StatusForbidden);
            int unclear = group.Entries.Count(e => e.EffectiveStatus == LiveryLicenses.StatusUnclear);

            string detail = "";
            if (forbidden > 0) detail = forbidden + " Forbidden";
            if (unclear > 0) detail += (detail == "" ? "" : ", ") + unclear + " Unclear";

            DataGridViewCell title = row.Cells[grid.Columns[ColFolder].Index];
            title.Value = (isOpen ? "\u25BC  " : "\u25B6  ") + group.Name;

            string folders = string.Join(", ", group.Entries.Select(e => e.Folder).Distinct(StringComparer.OrdinalIgnoreCase));
            title.ToolTipText = "Folder: " + folders + (group.Badge != "" ? "\r\nThis is a mod" : "");

            DataGridViewCell count = row.Cells[grid.Columns[ColLivery].Index];
            count.Value = group.Entries.Count + (group.Entries.Count == 1 ? " livery" : " liveries") + (detail == "" ? "" : "   (" + detail + ")");
            count.Style.BackColor = forbidden > 0 ? Color.FromArgb(255, 220, 220)
                                  : unclear > 0 ? Color.FromArgb(255, 245, 205) : Color.Empty;
        }

        private DataGridViewRow MakeLiveryRow(LiveryLicenseEntry e)
        {
            var row = new DataGridViewRow();
            row.CreateCells(grid);

            if (e.Origin == CoreOrigin)
                return MakeCoreRow(row, e);

            row.Tag = e.Key;

            Func<string, DataGridViewCell> cell = name => row.Cells[grid.Columns[name].Index];

            cell(ColFolder).Value = e.Folder;
            cell(ColFolder).Style.Padding = new Padding(20, 0, 0, 0);
            cell(ColLivery).Value = e.Livery;
            cell(ColOrigin).Value = e.Origin;
            cell(ColDetected).Value = e.DetectedStatus;
            cell(ColStatus).Value = string.IsNullOrEmpty(e.UserStatus) ? AutoText : e.UserStatus;
            cell(ColInMod).Value = e.IsInMod;
            ShowLink(row, e);
            ShowAuthor(row, e);
            cell(ColNotes).Value = e.Notes;
            cell(ColEvidence).Value = e.Evidence.Replace("\n", "   ||   ") + (string.IsNullOrEmpty(e.DetectedLinks) ? "" : "   [links: " + e.DetectedLinks + "]");
            cell(ColEvidence).ToolTipText = e.Evidence.Replace("\n", "\r\n\r\n");
            cell(ColDisk).Value = e.OnDisk ? "yes" : "NO";

            ColorRow(row, e);
            return row;
        }

        // Livree du jeu : lecture seule, rien a editer
        private DataGridViewRow MakeCoreRow(DataGridViewRow row, LiveryLicenseEntry e)
        {
            row.Tag = CoreKey(e);
            row.ReadOnly = true;

            Func<string, DataGridViewCell> cell = name => row.Cells[grid.Columns[name].Index];

            cell(ColFolder).Value = e.Folder;
            cell(ColFolder).Style.Padding = new Padding(20, 0, 0, 0);
            cell(ColLivery).Value = e.Livery;
            cell(ColOrigin).Value = e.Origin;
            cell(ColDetected).Value = "-";
            cell(ColStatus).Value = AutoText;
            ((DataGridViewComboBoxCell)cell(ColStatus)).DisplayStyle = DataGridViewComboBoxDisplayStyle.Nothing;
            cell(ColEvidence).Value = "Livery of the game: read only, rights are not checked.";

            row.DefaultCellStyle.BackColor = Color.White;
            row.DefaultCellStyle.ForeColor = Color.DimGray;
            return row;
        }

        private static string CoreKey(LiveryLicenseEntry e)
        {
            return "core|" + e.Folder + "|" + e.Livery;
        }

        // Case "DCS core" : la lecture du jeu se fait une seule fois, quand on coche
        private async void CheckCore_CheckedChanged(object sender, EventArgs ev)
        {
            if (loading)
                return;

            if (!checkCore.Checked || coreLoaded || coreLoading)
            {
                FillGrid();
                return;
            }

            coreLoading = true;
            checkCore.Enabled = false;
            Form form = FindForm();
            if (form != null) form.UseWaitCursor = true;
            labelInfo.Text = "Reading the liveries of DCS...";

            try
            {
                List<LiveryLicenseEntry> found = await Task.Run(() => ReadCoreLiveries());

                if (IsDisposed)
                    return;

                coreEntries = found;
                coreByKey = found.ToDictionary(x => CoreKey(x), StringComparer.OrdinalIgnoreCase);
                coreLoaded = true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister(FileVersion + " | liveries du jeu : " + ex);
                if (!IsDisposed)
                    MessageBox.Show("The liveries of DCS could not be read: " + ex.Message, "Liveries");
            }
            finally
            {
                coreLoading = false;

                if (!IsDisposed)
                {
                    checkCore.Enabled = true;
                    if (form != null && !form.IsDisposed) form.UseWaitCursor = false;
                    FillGrid();
                }
            }
        }

        // Noms seulement (dossiers et .zip), pas de lecture de fichiers : rapide meme avec des milliers de livrees
        private static List<LiveryLicenseEntry> ReadCoreLiveries()
        {
            var list = new List<LiveryLicenseEntry>();
            string dcs = (ParamConf.PATH_DCS_Root ?? "").Trim().Trim('"').TrimEnd('\\', '/');

            if (dcs == "" || !Directory.Exists(dcs))
                return list;

            var roots = new List<string> { Path.Combine(dcs, "Bazar", "Liveries") };

            foreach (string aircraft in new[] { Path.Combine(dcs, "CoreMods", "aircraft"), Path.Combine(dcs, "Mods", "aircraft") })
            {
                if (!Directory.Exists(aircraft))
                    continue;

                foreach (string module in Directory.GetDirectories(aircraft))
                    roots.Add(Path.Combine(module, "Liveries"));
            }

            foreach (string root in roots.Where(Directory.Exists))
            {
                foreach (string typeFolder in Directory.GetDirectories(root))
                {
                    string folder = Path.GetFileName(typeFolder);

                    foreach (string path in Directory.GetDirectories(typeFolder).Concat(Directory.GetFiles(typeFolder, "*.zip")))
                    {
                        list.Add(new LiveryLicenseEntry
                        {
                            Folder = folder,
                            Livery = path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path),
                            Origin = CoreOrigin,
                            Path = path,
                            OnDisk = true
                        });
                    }
                }
            }

            return list;
        }

        // Clic sur la ligne d'un aeronef : on montre ou on cache ses livrees (sans reconstruire la grille)
        private void Grid_CellClick(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0)
                return;

            DataGridViewRow header = grid.Rows[e.RowIndex];
            var group = header.Tag as Group;
            if (group == null)
                return;

            HashSet<string> open = filtering ? openedFiltered : opened;
            int next = e.RowIndex + 1;
            loading = true;

            try
            {
                if (open.Remove(group.Key))
                {
                    grid.CurrentCell = header.Cells[grid.Columns[ColFolder].Index];

                    while (next < grid.Rows.Count && grid.Rows[next].Tag is string)
                        grid.Rows.RemoveAt(next);

                    SetGroupText(header, group, false);
                }
                else
                {
                    open.Add(group.Key);
                    grid.Rows.InsertRange(next, SortEntries(group.Entries).Select(MakeLiveryRow).ToArray());
                    SetGroupText(header, group, true);
                }
            }
            finally { loading = false; }
        }

        // Lignes d'aeronef : etiquette VWV / VSN / M apres le nom, et ni liste deroulante ni case a cocher
        private void Grid_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            var group = grid.Rows[e.RowIndex].Tag as Group;
            if (group == null)
                return;

            string column = grid.Columns[e.ColumnIndex].Name;

            if (column == ColFolder && group.Badge != "")
            {
                Campaign_Edit_Grid_Sort.PaintBadge(e, group.Badge);
            }
            else if (column == ColStatus || column == ColInMod)
            {
                // fond et bordure seulement
                e.Paint(e.CellBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.Border
                    | DataGridViewPaintParts.SelectionBackground);
                e.Handled = true;
            }
        }

        // Colonne lien : le lien de l'utilisateur (noir), sinon celui trouve par le scan (gris italique)
        private void ShowLink(DataGridViewRow row, LiveryLicenseEntry e)
        {
            ShowValue(row.Cells[grid.Columns[ColLink].Index], (e.Link ?? "").Trim() == "-" ? "-" : e.EffectiveLink, !string.IsNullOrWhiteSpace(e.Link));
        }

        private void ShowAuthor(DataGridViewRow row, LiveryLicenseEntry e)
        {
            bool typed = !string.IsNullOrWhiteSpace(e.Author);
            ShowValue(row.Cells[grid.Columns[ColAuthor].Index], (e.Author ?? "").Trim() == "-" ? "-" : e.EffectiveAuthor, typed);
        }

        private void ShowValue(DataGridViewCell cell, string value, bool typed)
        {
            cell.Value = value;

            if (!typed && value != "")
            {
                cell.Style.ForeColor = Color.Gray;
                cell.Style.Font = linkDetectedFont;
            }
            else
            {
                cell.Style.ForeColor = Color.Empty;
                cell.Style.Font = null;
            }
        }

        // Rouge pale = interdit, jaune pale = pas clair, vert pale = autorise, gris = plus sur ce PC
        private void ColorRow(DataGridViewRow row, LiveryLicenseEntry e)
        {
            Color back = Color.White;

            switch (e.EffectiveStatus)
            {
                case LiveryLicenses.StatusForbidden: back = Color.FromArgb(255, 220, 220); break;
                case LiveryLicenses.StatusUnclear: back = Color.FromArgb(255, 245, 205); break;
                case LiveryLicenses.StatusPermitted: back = Color.FromArgb(220, 245, 220); break;
            }

            row.DefaultCellStyle.BackColor = back;
            row.DefaultCellStyle.ForeColor = e.OnDisk ? Color.Black : Color.Gray;
        }

        private void UpdateInfo(int shown)
        {
            int total = store.Count;
            int forbidden = store.Values.Count(e => e.EffectiveStatus == LiveryLicenses.StatusForbidden);
            int unclear = store.Values.Count(e => e.EffectiveStatus == LiveryLicenses.StatusUnclear);
            int permitted = store.Values.Count(e => e.EffectiveStatus == LiveryLicenses.StatusPermitted);
            int noInfo = store.Values.Count(e => e.EffectiveStatus == LiveryLicenses.StatusNoInfo);
            int missing = store.Values.Count(e => !e.OnDisk);

            if (total == 0)
            {
                labelInfo.Text = "No livery in the list yet. Click \"Scan liveries\" to read the liveries of your Saved Games folder.";
                return;
            }

            labelInfo.Text = shown + " shown of " + total + "   |   Forbidden " + forbidden + "   Unclear " + unclear
                + "   Permitted " + permitted + "   No info " + noInfo + "   Not on this PC " + missing
                + "\r\n" + (lastScanText != "" ? lastScanText + "   |   " : "") + "File: " + LiveryLicenses.FilePath;
        }

        // ------------------------------------------------------------------
        //  Scan (dans un thread a part : la fenetre reste utilisable)
        // ------------------------------------------------------------------
        private async void ButtonScan_Click(object sender, EventArgs e)
        {
            if (scanning)
                return;

            if (string.IsNullOrWhiteSpace(DCE_Manager.Parameters.ParamConf.PATH_SavedGames_DCS))
            {
                MessageBox.Show("Please set the Saved Games folder in the \"Install\" tab first.", "Liveries");
                return;
            }

            bool full = (sender == buttonFullScan);

            scanning = true;
            buttonScan.Enabled = false;
            buttonFullScan.Enabled = false;
            grid.Enabled = false;
            labelInfo.Text = "Scanning the liveries...";

            LiveryLicenses.ScanSummary summary = null;
            string error = null;

            try
            {
                // On repart du fichier : si l'utilisateur l'a modifie a la main, on garde ses changements
                store = LiveryLicenses.Load();
                Dictionary<string, LiveryLicenseEntry> work = store;

                Action<int, int> progress = (done, total) =>
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke(new Action(() => { labelInfo.Text = "Scanning the liveries... " + done + " / " + total; }));
                };

                summary = await Task.Run(() => LiveryLicenses.ScanAll(work, progress, full));

                LiveryLicenses.Save(store);
            }
            catch (Exception ex)
            {
                error = ex.Message;
                FormUtils.LogRegister(FileVersion + " | scan ERREUR : " + ex);
            }
            finally
            {
                scanning = false;
                buttonScan.Enabled = true;
                buttonFullScan.Enabled = true;
                grid.Enabled = true;
            }

            if (summary != null)
                lastScanText = "Scan done in " + (summary.Milliseconds / 1000.0).ToString("0.0") + " s (" + summary.Analyzed + " read, " + summary.Skipped + " unchanged)";

            FillGrid();

            if (error != null)
                MessageBox.Show("The scan stopped: " + error, "Liveries");
            else if (summary != null && summary.Found == 0)
                labelInfo.Text += "\r\nNo livery found in Saved Games\\Liveries or Saved Games\\Mods\\aircraft\\*\\Liveries.";
        }

        // ------------------------------------------------------------------
        //  Edition d'une cellule : on enregistre tout de suite
        // ------------------------------------------------------------------
        private void Grid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            // La liste deroulante "Status" doit valider son choix des le clic
            if (grid.IsCurrentCellDirty && (grid.CurrentCell is DataGridViewComboBoxCell || grid.CurrentCell is DataGridViewCheckBoxCell))
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        }

        private void Grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (loading || e.RowIndex < 0)
                return;

            DataGridViewRow row = grid.Rows[e.RowIndex];
            string key = row.Tag as string;
            LiveryLicenseEntry entry;

            if (key == null || !store.TryGetValue(key, out entry))
                return;

            string column = grid.Columns[e.ColumnIndex].Name;
            string value = (Convert.ToString(row.Cells[e.ColumnIndex].Value) ?? "").Trim();
            Action<LiveryLicenseEntry> change;

            if (column == ColStatus)
                change = x => x.UserStatus = (value == AutoText) ? "" : value;
            else if (column == ColInMod)
                change = x => x.SetInMod(row.Cells[ColInMod].Value is bool b && b);
            else if (column == ColLink)
                // vide ou identique au lien detecte : on revient au lien detecte (rien de saisi)
                change = x => x.Link = (value == "" || value == (x.DetectedLinks ?? "").Split(';')[0].Trim()) ? "" : value;
            else if (column == ColAuthor)
                change = x => x.Author = value == x.DetectedAuthor ? "" : value;
            else if (column == ColNotes)
                change = x => x.Notes = value;
            else
                return;

            // relu depuis le fichier : l'onglet Export Check a pu le modifier entre temps
            LiveryLicenseEntry updated = LiveryLicenses.Update(entry, change);

            if (updated == null)
            {
                MessageBox.Show("The file could not be saved:\r\n" + LiveryLicenses.FilePath, "Liveries");
                return;
            }

            updated.OnDisk = entry.OnDisk;
            store[key] = updated;

            // on remet l'affichage sans relancer cet evenement
            bool old = loading;
            loading = true;
            try
            {
                if (column == ColLink)
                    ShowLink(row, updated);
                if (column == ColAuthor)
                    ShowAuthor(row, updated);
                ColorRow(row, updated);
                UpdateGroupRow(row.Index, updated);
            }
            finally { loading = old; }

            FormUtils.LogRegister(FileVersion + " | modif " + updated.Folder + "\\" + updated.Livery + " | " + column + " | statut utilise = " + updated.EffectiveStatus);

            UpdateInfo(shownCount);
        }

        // Une livree a change : on met a jour le compte sur la ligne de son aeronef
        private void UpdateGroupRow(int rowIndex, LiveryLicenseEntry updated)
        {
            for (int i = rowIndex - 1; i >= 0; i--)
            {
                var group = grid.Rows[i].Tag as Group;
                if (group == null)
                    continue;

                int k = group.Entries.FindIndex(x => x.Key == updated.Key);
                if (k >= 0)
                    group.Entries[k] = updated;

                SetGroupText(grid.Rows[i], group, true);
                return;
            }
        }

        // Double clic : sur la livree -> son dossier ; sur le lien -> la page web ; sur "found" -> fichier et phrase
        private void Grid_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            DataGridViewRow row = grid.Rows[e.RowIndex];
            string key = row.Tag as string;
            LiveryLicenseEntry entry;

            if (key == null || !(store.TryGetValue(key, out entry) || coreByKey.TryGetValue(key, out entry)))
                return;

            string column = grid.Columns[e.ColumnIndex].Name;

            try
            {
                if (column == ColLivery || column == ColFolder || column == ColOrigin)
                {
                    if (!LiveryFinder.PathExists(entry.Path))
                        MessageBox.Show("This livery is not on this PC any more.", "Liveries");
                    else if (File.Exists(entry.Path))
                        Process.Start("explorer.exe", "/select,\"" + entry.Path + "\"");   // zip : on le montre dans son dossier
                    else
                        Process.Start(new ProcessStartInfo { FileName = entry.Path, UseShellExecute = true });
                }
                else if (column == ColEvidence)
                {
                    // Ctrl+C dans cette fenetre copie tout le texte
                    MessageBox.Show(entry.Folder + " / " + entry.Livery + "\r\n" + entry.Path + "\r\n\r\n"
                        + "Detected: " + entry.DetectedStatus + "\r\n\r\n"
                        + entry.Evidence.Replace("\n", "\r\n\r\n"), "What the scan found");
                }
                else if (column == ColLink)
                {
                    LiveryDownloads.OpenLinks(entry.EffectiveLink);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister(FileVersion + " | ouverture impossible : " + ex.Message);
            }
        }

        // ------------------------------------------------------------------
        //  Boutons
        // ------------------------------------------------------------------
        private void ButtonCopy_Click(object sender, EventArgs e)
        {
            if (!File.Exists(LiveryLicenses.FilePath))
            {
                MessageBox.Show("There is no file yet. Click \"Scan liveries\" first.", "Liveries");
                return;
            }

            using (var dlg = new SaveFileDialog())
            {
                dlg.Filter = "Tab separated text (*.tsv)|*.tsv|All files (*.*)|*.*";
                dlg.FileName = "livery_licenses_" + DateTime.Now.ToString("yyyyMMdd") + ".tsv";

                if (dlg.ShowDialog(this) != DialogResult.OK)
                    return;

                if (LiveryLicenses.CopyTo(dlg.FileName))
                    MessageBox.Show("Copy saved:\r\n" + dlg.FileName, "Liveries");
                else
                    MessageBox.Show("The copy could not be saved.", "Liveries");
            }
        }

        private void ButtonFolder_Click(object sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(LiveryLicenses.FolderPath);
                Process.Start(new ProcessStartInfo { FileName = LiveryLicenses.FolderPath, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister(FileVersion + " | ouverture du dossier impossible : " + ex.Message);
            }
        }
    }
}
