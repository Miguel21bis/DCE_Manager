// Fichier : ucModsCheck.cs
// But : onglet "Check Mods" d'une campagne (campaign maker seulement) : les mods dont la campagne a besoin.
//   - types d'aeronef de l'OOB, base_mission.miz et templates, relies aux mods installes (voir RequiredMods.cs)
//   - auteur, lien et notes a saisir ; "Add line" ajoute un mod non detecte ; bouton "Test" : ouvre le lien tape
//   - colonne "Why" : pourquoi le mod est demande (escadrons de l'OOB et leur camp, base mission, templates ; liste complete en infobulle)
//   - couleurs sur la case en defaut : "Installed" rouge = mod pas trouve sur ce PC ; "Download link" orange = pas de lien ;
//     "Result" dit ce qu'il faut faire et prend la couleur du defaut le plus grave
//   - packs : en-tete bleu-gris, mods du pack sur fond teinte, trait sous le pack ; les packs tout en bas, apres les mods seuls.
//     Clic sur le nom : plier / deplier. Clic droit : Confirm pack, Not a pack, Put in one pack..., Remove from pack.
//     Le lien d'un pack confirme est sur sa ligne et vaut pour tous ses mods.
//   - case "Show problems only" (decochee) : seulement les mods pas sur ce PC ou sans lien (meme idee que Get Mods)
//   - "Save a copy of the mod list..." et "Import..." : echanger la liste avec un collegue (voir DownloadsDatabase.cs, ModsDatabase)
//   La saisie est rangee dans Doc\Required_mods.tsv. L'onglet est branche sur ucCampaign dans ucExportCheck.cs.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager.UserControls
{
    public class ucModsCheck : UserControl
    {
        private const string ColModName = "colModName";
        private const string ColModInstalled = "colModInstalled";
        private const string ColModWhy = "colModWhy";
        private const string ColModAuthor = "colModAuthor";
        private const string ColModLink = "colModLink";
        private const string ColModTest = "colModTest";
        private const string ColModFolder = "colModFolder";
        private const string ColModNotes = "colModNotes";
        private const string ColModResult = "colModResult";

        private readonly DataGridView modsGrid;
        private readonly Label labelMods = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8, 4, 8, 0) };    // le resume, sous la barre
        private readonly Button buttonRefresh = new Button { Text = "Refresh", AutoSize = true, Left = 8, Top = 4, Height = 26 };
        private readonly CheckBox checkProblems = new CheckBox { Text = "Show problems only", AutoSize = true, Left = 95, Top = 8 };
        private readonly Button buttonAddMod = new Button { Text = "Add line", Width = 90, Height = 26, Left = 250, Top = 3 };
        private readonly Button buttonDeleteMod = new Button { Text = "Delete line", Width = 90, Height = 26, Left = 346, Top = 3 };
        private readonly Button buttonCopyMods = new Button { Text = "Save a copy of the mod list...", AutoSize = true, Height = 28 };
        private readonly Button buttonImportMods = new Button { Text = "Import...", AutoSize = true, Height = 28 };

        private string _campaign = "";
        private int _request;      // numero du dernier calcul demande : un resultat plus ancien est jete
        private Form _waitForm;    // fenetre qui affiche le sablier

        private List<RequiredModLine> _mods = new List<RequiredModLine>();           // mods requis (voir RequiredMods.cs)
        private List<string> _modsProblems = new List<string>();                     // fichiers qu'on n'a pas pu lire
        private List<RequiredModLine> _editedMods = new List<RequiredModLine>();     // lignes selectionnees au debut d'une saisie
        private bool _loadingMods;
        private List<RequiredModPack> _packs = new List<RequiredModPack>();          // packs (meme fichier que les mods)
        private readonly HashSet<string> _collapsed = new HashSet<string>(StringComparer.Ordinal);   // packs plies
        private readonly ContextMenuStrip modsMenu = new ContextMenuStrip();
        private Font _boldFont;
        private Font _italicFont;

        // Ligne d'en-tete d'un pack (confirme ou seulement propose)
        private class PackRow
        {
            public string Name = "";
            public bool Suggested;
            public List<RequiredModLine> Members = new List<RequiredModLine>();
        }

        private static readonly Color RedBack = Color.FromArgb(255, 205, 205);
        private static readonly Color RedFore = Color.FromArgb(150, 0, 0);
        private static readonly Color OrangeBack = Color.FromArgb(255, 225, 180);
        private static readonly Color PackBack = Color.FromArgb(212, 222, 236);     // en-tete d'un pack
        private static readonly Color MemberBack = Color.FromArgb(240, 245, 252);   // mods d'un pack (les mods seuls restent blancs)
        private static readonly Color PackLine = Color.FromArgb(110, 130, 165);     // trait sous un pack
        private readonly HashSet<int> _packEnds = new HashSet<int>();               // derniere ligne de chaque pack
        private static readonly Color GreyFore = Color.FromArgb(110, 110, 110);

        private static string CampaignsRoot
        {
            get { return ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns"; }
        }

        public ucModsCheck()
        {
            Dock = DockStyle.Fill;

            modsGrid = new DataGridView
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

            AddModText(ColModName, "Mod", 230, true);
            AddModText(ColModInstalled, "Installed", 65, true);
            modsGrid.Columns[ColModInstalled].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            AddModText(ColModWhy, "Why", 220, true);
            modsGrid.Columns[ColModWhy].ToolTipText = "Why this mod is needed: OOB squadrons, base mission, templates. The tooltip gives the full list.";
            AddModText(ColModAuthor, "Author", 110, false);
            AddModText(ColModLink, "Download link", 260, false);
            modsGrid.Columns.Add(new DataGridViewButtonColumn
            {
                Name = ColModTest, HeaderText = "", Width = 50,
                ToolTipText = "Opens the link in your browser, to check it."
            });
            modsGrid.Columns.Add(new DataGridViewButtonColumn
            {
                Name = ColModFolder, HeaderText = "", Width = 55,
                ToolTipText = "Opens the folder of this mod in Windows Explorer (the parent folder if it is not installed)."
            });
            AddModText(ColModNotes, "Notes", 150, false);
            AddModText(ColModResult, "Result", 280, true);
            modsGrid.Columns[ColModResult].MinimumWidth = 280;
            modsGrid.Columns[ColModResult].AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;    // prend la place qui reste
            modsGrid.Columns[ColModResult].ToolTipText = "What to do (red: mod missing on this PC, orange: no download link). Double-click to open the download link.";

            // la selection est notee avant la saisie : on pourra proposer le lien aux autres lignes
            modsGrid.CellBeginEdit += (s, e) => _editedMods = modsGrid.SelectedCells.Cast<DataGridViewCell>()
                .Select(c => c.RowIndex).Distinct().OrderBy(i => i)
                .Select(i => modsGrid.Rows[i].Tag as RequiredModLine).Where(l => l != null).ToList();
            modsGrid.CellValueChanged += ModsGrid_CellValueChanged;
            modsGrid.CellEndEdit += ModsGrid_CellEndEdit;
            modsGrid.CellDoubleClick += ModsGrid_CellDoubleClick;
            modsGrid.CellContentClick += ModsGrid_CellContentClick;
            modsGrid.DataError += (s, e) => { e.ThrowException = false; };
            modsGrid.CellPainting += ModsGrid_CellPainting;
            modsGrid.CellMouseDown += ModsGrid_CellMouseDown;
            modsGrid.CellMouseClick += ModsGrid_CellMouseClick;
            modsGrid.ContextMenuStrip = modsMenu;
            modsMenu.Opening += ModsMenu_Opening;

            var modsTop = new Panel { Dock = DockStyle.Top, Height = 32 };
            modsTop.Controls.AddRange(new Control[] { buttonRefresh, checkProblems, buttonAddMod, buttonDeleteMod });

            var modsButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(4) };
            modsButtons.Controls.AddRange(new Control[] { buttonCopyMods, buttonImportMods });

            // le Fill est ajoute AVANT les Top / Bottom
            Controls.Add(modsGrid);
            Controls.Add(modsButtons);
            Controls.Add(labelMods);
            Controls.Add(modsTop);

            buttonAddMod.Click += ButtonAddMod_Click;
            buttonDeleteMod.Click += ButtonDeleteMod_Click;
            buttonRefresh.Click += (s, e) => LoadCampaign(_campaign);
            buttonCopyMods.Click += ButtonCopyMods_Click;
            buttonImportMods.Click += ButtonImportMods_Click;
            checkProblems.CheckedChanged += (s, e) => { if (modsGrid.Enabled) { modsGrid.EndEdit(); FillMods(); } };
        }

        private void AddModText(string name, string header, int width, bool readOnly)
        {
            modsGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, HeaderText = header, Width = width, ReadOnly = readOnly });
        }

        // Relit la campagne (calcul dans un thread a part)
        public async void LoadCampaign(string campaignName)
        {
            modsGrid.EndEdit();
            _campaign = campaignName ?? "";
            int request = ++_request;

            _mods = new List<RequiredModLine>();
            _packs = new List<RequiredModPack>();
            _modsProblems = new List<string>();
            FillMods();
            SetBusy(true);

            if (_campaign == "")
            {
                ShowWait(false);
                return;
            }

            labelMods.Text = "Reading the required mods...";
            ShowWait(true);

            try
            {
                string root = CampaignsRoot;
                string name = _campaign;
                RequiredModsInfo mods = await Task.Run(() => RequiredMods.Build(root, name, ParamConf.PATH_SavedGames_DCS));

                if (IsDisposed || request != _request)
                    return;

                _mods = mods.Lines;
                _packs = mods.Packs;
                _modsProblems = mods.Problems;
                SetBusy(false);
                FillMods();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucModsCheck | " + _campaign + " : " + ex);

                if (!IsDisposed && request == _request)
                    labelMods.Text = "The mods of the campaign could not be read: " + ex.Message;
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
            modsGrid.Enabled = !busy;
            buttonAddMod.Enabled = !busy;
            buttonDeleteMod.Enabled = !busy;
            buttonCopyMods.Enabled = !busy;
            buttonImportMods.Enabled = !busy;
        }

        // Un mod a regarder : demande par la campagne et pas sur ce PC, ou sans lien
        private bool IsModProblem(RequiredModLine m)
        {
            return m.Module == "" || (m.Required && (!m.Installed || RequiredMods.LinkOf(m, _packs) == ""));
        }

        // ------------------------------------------------------------------
        //  Mods requis par la campagne
        // ------------------------------------------------------------------

        // Ce qui s'affiche, dans l'ordre : les mods seuls (aeronefs puis le reste), puis tous les packs (aeronefs puis le reste)
        private List<object> ModEntries()
        {
            var entries = new List<object>();

            foreach (IGrouping<string, RequiredModLine> g in _mods.Where(m => RequiredMods.PackOf(m, _packs) != null).GroupBy(m => m.Pack, StringComparer.Ordinal))
                entries.Add(new PackRow { Name = g.Key, Members = g.ToList() });

            foreach (IGrouping<string, RequiredModLine> g in _mods.Where(m => RequiredMods.PackOf(m, _packs) == null && m.Suggested != "").GroupBy(m => m.Suggested, StringComparer.Ordinal))
                entries.Add(new PackRow { Name = g.Key, Suggested = true, Members = g.ToList() });

            entries.AddRange(_mods.Where(m => RequiredMods.PackOf(m, _packs) == null && m.Suggested == ""));

            foreach (PackRow p in entries.OfType<PackRow>())
                p.Members = p.Members.OrderBy(m => m.Aircraft ? 0 : 1).ThenBy(m => m.Module, StringComparer.OrdinalIgnoreCase).ToList();

            return entries
                .OrderBy(x => x is PackRow ? 1 : (((RequiredModLine)x).Module == "" ? 2 : 0))
                .ThenBy(x => Section(x))
                .ThenBy(x => x is PackRow ? ((PackRow)x).Name : ((RequiredModLine)x).Module, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        // 0 = aeronefs, 1 = le reste, 2 = ligne a la main en cours de saisie (en bas)
        private static int Section(object entry)
        {
            var p = entry as PackRow;

            if (p != null)
                return p.Members.Any(m => m.Aircraft) ? 0 : 1;

            var m1 = (RequiredModLine)entry;
            return m1.Module == "" ? 2 : (m1.Aircraft ? 0 : 1);
        }

        private static string CollapseKey(PackRow p)
        {
            return (p.Suggested ? "s:" : "p:") + p.Name;
        }

        // Le lien le plus utilise par des mods ("" si aucun)
        private static string MostUsedLink(IEnumerable<RequiredModLine> lines)
        {
            return lines.Select(m => (m.Link ?? "").Trim()).Where(l => l != "")
                .GroupBy(l => l).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault() ?? "";
        }

        private void FillMods()
        {
            RequiredMods.ApplyPacks(_mods, _packs);

            if (_boldFont == null)
            {
                _boldFont = new Font(modsGrid.Font, FontStyle.Bold);
                _italicFont = new Font(modsGrid.Font, FontStyle.Bold | FontStyle.Italic);
            }

            int first = modsGrid.Rows.Count > 0 ? modsGrid.FirstDisplayedScrollingRowIndex : -1;
            _loadingMods = true;
            _packEnds.Clear();

            try
            {
                modsGrid.Rows.Clear();

                foreach (object entry in ModEntries())
                {
                    var pack = entry as PackRow;

                    if (pack == null)
                    {
                        if (!checkProblems.Checked || IsModProblem((RequiredModLine)entry))
                            AddModRow((RequiredModLine)entry);

                        continue;
                    }

                    if (checkProblems.Checked && !pack.Members.Any(IsModProblem))
                        continue;

                    AddPackRow(pack);

                    if (!_collapsed.Contains(CollapseKey(pack)))
                        foreach (RequiredModLine m in pack.Members.Where(x => !checkProblems.Checked || IsModProblem(x)))
                            AddModRow(m);

                    _packEnds.Add(modsGrid.Rows.Count - 1);      // trait sous la derniere ligne du pack
                }
            }
            finally
            {
                _loadingMods = false;
            }

            // on reste a peu pres au meme endroit de la liste
            try
            {
                if (first > 0 && first < modsGrid.Rows.Count)
                    modsGrid.FirstDisplayedScrollingRowIndex = first;
            }
            catch (InvalidOperationException)
            {
            }

            UpdateModsLabel();
        }

        private void AddModRow(RequiredModLine m)
        {
            DataGridViewRow row = modsGrid.Rows[modsGrid.Rows.Add()];
            row.Tag = m;
            // dossier du mod // identifiant du plugin (declare_plugin), quand ils sont differents
            row.Cells[ColModName].Value = m.Module + (m.Required && (m.PluginId ?? "") != "" && !string.Equals(m.PluginId, m.Module, StringComparison.OrdinalIgnoreCase) ? " // " + m.PluginId : "");
            row.Cells[ColModAuthor].Value = m.Author;
            row.Cells[ColModNotes].Value = m.Notes;

            row.Cells[ColModTest].Value = "Test";       // cache pour un mod d'un pack (voir NoTest)
            row.Cells[ColModFolder].Value = "Folder";

            ShowModRow(row, m);
        }

        // Ligne d'en-tete d'un pack : nom, combien de mods installes, pourquoi, auteur / lien / notes du pack
        private void AddPackRow(PackRow p)
        {
            DataGridViewRow row = modsGrid.Rows[modsGrid.Rows.Add()];
            row.Tag = p;

            RequiredModPack rec = p.Suggested ? null : RequiredMods.FindPack(_packs, p.Name);
            List<RequiredModLine> needed = p.Members.Where(m => m.Required).ToList();
            List<RequiredModLine> absent = needed.Where(m => !m.Installed).ToList();
            bool noLink = rec == null || (rec.Link ?? "").Trim() == "";

            row.Cells[ColModName].Value = (_collapsed.Contains(CollapseKey(p)) ? "\u25B6 " : "\u25BC ") + p.Name
                + "  (" + p.Members.Count + " mods" + (p.Suggested ? ", suggested" : "") + ")";
            row.Cells[ColModName].ToolTipText = p.Suggested
                ? "Suggested pack: these mods have the same start of name.\r\nRight-click > Confirm pack if they download together (one link), or Not a pack.\r\nClick the name to fold / unfold."
                : "Pack: one download link for all its mods. Type it on this line.\r\nClick the name to fold / unfold.";

            row.Cells[ColModInstalled].Value = needed.Count == 0 ? "-" : (absent.Count == 0 ? "Yes" : (absent.Count == needed.Count ? "No" : (needed.Count - absent.Count) + "/" + needed.Count));

            if (absent.Count > 0)
            {
                row.Cells[ColModInstalled].Style.BackColor = RedBack;
                row.Cells[ColModInstalled].Style.ForeColor = RedFore;
                row.Cells[ColModInstalled].ToolTipText = "Install these mods on this PC (needed to make the missions):\r\n   "
                    + string.Join("\r\n   ", absent.Select(m => m.Module).ToArray());
            }

            // pourquoi : tout ce que demandent ses mods
            List<string> sources = p.Members.SelectMany(m => m.Sources).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            List<string> squads = p.Members.SelectMany(m => m.Squads).Distinct().ToList();
            row.Cells[ColModWhy].Value = RequiredMods.WhyText(sources, squads);
            row.Cells[ColModWhy].ToolTipText = RequiredMods.WhyTip(sources, squads);

            row.Cells[ColModAuthor].Value = rec != null ? rec.Author : "";
            row.Cells[ColModNotes].Value = rec != null ? rec.Notes : "";

            // pack propose : on montre en gris le lien le plus utilise par ses mods (rien n'est encore enregistre)
            row.Cells[ColModLink].Value = rec != null ? rec.Link : MostUsedLink(p.Members);

            // ce qu'il faut faire
            var todo = new List<string>();

            if (absent.Count > 0)
                todo.Add("Install " + absent.Count + " mod(s) on this PC");

            if (p.Suggested)
                todo.Add("Right-click: Confirm pack (one link for all) or Not a pack");
            else if (noLink)
                todo.Add("Type the pack download link");

            string result = todo.Count > 0 ? string.Join(", then ", todo.ToArray()) : "OK, player downloads the pack";
            row.Cells[ColModResult].Value = result;
            row.Cells[ColModResult].ToolTipText = result;

            row.DefaultCellStyle.BackColor = PackBack;
            row.DefaultCellStyle.Font = p.Suggested ? _italicFont : _boldFont;
            row.DefaultCellStyle.ForeColor = p.Suggested ? GreyFore : Color.Empty;

            if (!p.Suggested && noLink)
                row.Cells[ColModLink].Style.BackColor = OrangeBack;

            ColorResult(row.Cells[ColModResult], absent.Count > 0, !p.Suggested && noLink);

            row.Cells[ColModTest].Value = "Test";       // cache pour un pack propose (voir NoTest)

            // pack replie : un bouton pour le dossier parent ; pack deplie : chaque mod a le sien
            if (_collapsed.Contains(CollapseKey(p)))
                row.Cells[ColModFolder].Value = "Folder";
            else
                row.Cells[ColModFolder] = new DataGridViewTextBoxCell();

            // un pack propose n'a pas encore de saisie
            row.ReadOnly = p.Suggested;
            row.Cells[ColModName].ReadOnly = true;
            row.Cells[ColModInstalled].ReadOnly = true;
            row.Cells[ColModWhy].ReadOnly = true;
            row.Cells[ColModResult].ReadOnly = true;
        }

        // "Result" prend la couleur du defaut le plus grave : rouge (mod absent), sinon orange (pas de lien)
        private static void ColorResult(DataGridViewCell cell, bool absent, bool noLink)
        {
            cell.Style = new DataGridViewCellStyle();

            if (absent)
            {
                cell.Style.BackColor = RedBack;
                cell.Style.ForeColor = RedFore;
            }
            else if (noLink)
            {
                cell.Style.BackColor = OrangeBack;
            }
        }

        // Couleurs, "Why", "Result", "Installed" et infobulles d'une ligne de mod
        private void ShowModRow(DataGridViewRow row, RequiredModLine m)
        {
            bool before = _loadingMods;
            _loadingMods = true;

            try
            {
                RequiredModPack pack = RequiredMods.PackOf(m, _packs);
                bool noLink = RequiredMods.LinkOf(m, _packs) == "";
                bool underHeader = pack != null || m.Suggested != "";
                bool absent = m.Required && !m.Installed;
                bool needLink = noLink && (m.Required || m.Manual);
                Color back = underHeader ? MemberBack : Color.White;
                Color fore = Color.Empty;

                // pourquoi la ligne est la
                DataGridViewCell why = row.Cells[ColModWhy];

                if (m.Required)
                {
                    why.Value = RequiredMods.WhyText(m.Sources, m.Squads);
                    why.ToolTipText = RequiredMods.WhyTip(m.Sources, m.Squads);
                }
                else
                {
                    why.Value = m.Manual ? "Added by hand" : "Not asked any more";
                    why.ToolTipText = m.Manual ? "You added this line with \"Add line\"." : "No file of the campaign asks for this mod now.";
                }

                // ce qu'il faut faire
                var todo = new List<string>();

                if (absent)
                    todo.Add("Install it on this PC (needed to make the missions)");

                if (needLink)
                    todo.Add(pack != null ? "Type the link on the pack line" : "Type its download link");

                string result;

                if (!m.Required && !m.Manual)
                {
                    result = "Delete the line if you do not need it";
                    back = Color.FromArgb(225, 225, 225);
                    fore = Color.FromArgb(90, 90, 90);
                }
                else if (todo.Count > 0)
                    result = string.Join(", then ", todo.ToArray());
                else
                    result = pack != null ? "OK (downloaded with the pack " + pack.Name + ")" : "OK, player downloads it";

                row.Cells[ColModResult].Value = result;
                row.Cells[ColModResult].ToolTipText = result;
                ColorResult(row.Cells[ColModResult], absent, needLink);

                row.Cells[ColModName].ToolTipText = m.Info != "" ? m.Info : m.Module;
                row.DefaultCellStyle.BackColor = back;
                row.DefaultCellStyle.ForeColor = fore;

                // nom : decale sous un en-tete de pack, jamais colore
                DataGridViewCell name = row.Cells[ColModName];
                name.Style = new DataGridViewCellStyle { Padding = new Padding(underHeader ? 18 : 0, 0, 0, 0) };

                // installe : rouge si le mod n'est pas sur ce PC
                DataGridViewCell inst = row.Cells[ColModInstalled];
                inst.Style = new DataGridViewCellStyle();
                inst.Value = m.Required ? (m.Installed ? "Yes" : "No") : "-";
                inst.ToolTipText = !m.Required ? "Not checked (line added by hand)"
                    : m.Installed ? "Found in Saved Games\\DCS\\Mods"
                    : "Not found in Saved Games\\DCS\\Mods: install it on this PC (needed to make the missions)";

                if (absent)
                {
                    inst.Style.BackColor = RedBack;
                    inst.Style.ForeColor = RedFore;
                }

                // lien : dans un pack confirme, il est sur la ligne du pack (case vide ici) ; orange s'il manque
                DataGridViewCell link = row.Cells[ColModLink];
                link.Style = new DataGridViewCellStyle();
                link.Value = pack != null ? "" : m.Link;
                link.ReadOnly = pack != null;
                link.ToolTipText = pack != null ? "The download link is on the pack line " + pack.Name : "";

                if (pack == null && needLink)
                    link.Style.BackColor = OrangeBack;

                // le nom ne se change que pour une ligne ajoutee a la main
                name.ReadOnly = !(m.Manual && !m.Required);
                why.ReadOnly = true;
            }
            finally
            {
                _loadingMods = before;
            }
        }

        // Dessin en plus : ce qu'il faut faire dans une case de lien vide (la case reste vide), trait sous chaque pack
        private void ModsGrid_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0)
                return;

            string hint = "";

            if (modsGrid.Columns[e.ColumnIndex].Name == ColModLink && Convert.ToString(e.Value) == ""
                && !(modsGrid.IsCurrentCellInEditMode && modsGrid.CurrentCell == modsGrid[e.ColumnIndex, e.RowIndex]))
            {
                object tag = modsGrid.Rows[e.RowIndex].Tag;
                var line = tag as RequiredModLine;
                var pack = tag as PackRow;

                if (pack != null)
                    hint = pack.Suggested ? "Confirm the pack first (right-click)" : "Need a link: type the pack download page";
                else if (line != null && RequiredMods.PackOf(line, _packs) == null && (line.Required || line.Manual))
                    hint = "Need a link: type the download page";
            }

            bool end = _packEnds.Contains(e.RowIndex);
            bool hide = modsGrid.Columns[e.ColumnIndex].Name == ColModTest && NoTest(e.RowIndex);    // case vide a la place du bouton

            if (hint == "" && !end && !hide)
                return;

            if (hide)
                e.PaintBackground(e.ClipBounds, false);
            else
                e.Paint(e.ClipBounds, DataGridViewPaintParts.All);

            if (hint != "")
            {
                Rectangle r = e.CellBounds;
                r.Inflate(-4, 0);
                TextRenderer.DrawText(e.Graphics, hint, e.CellStyle.Font ?? modsGrid.Font, r, Color.Gray,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            if (end)
            {
                using (var pen = new Pen(PackLine, 2))
                    e.Graphics.DrawLine(pen, e.CellBounds.Left, e.CellBounds.Bottom - 1, e.CellBounds.Right, e.CellBounds.Bottom - 1);
            }

            e.Handled = true;
        }

        private void UpdateModsLabel()
        {
            int noLink = _mods.Count(m => m.Required && RequiredMods.LinkOf(m, _packs) == "");
            int missing = _mods.Count(m => m.Required && !m.Installed);
            string text;

            if (_campaign == "")
                text = "";
            else if (_mods.Count == 0)
                text = "Required mods: none found in the campaign files. Use \"Add line\" for a mod that is not listed.";
            else
                text = "Required mods: " + _mods.Count + " line(s)."
                    + (missing > 0 ? " " + missing + " not on this PC (red): install them." : "")
                    + (noLink > 0 ? " " + noLink + " need a download link (orange): type it." : "")
                    + " Right-click to make packs.";

            if (_modsProblems.Count > 0)
                text += "  Could not read: " + string.Join(", ", _modsProblems);

            labelMods.Text = text;
        }

        // Ecrit Doc\Required_mods.tsv
        private bool SaveMods()
        {
            if (_campaign == "" || RequiredMods.Save(CampaignsRoot, _campaign, _mods, _packs))
                return true;

            MessageBox.Show("The file could not be saved:\r\n" + RequiredMods.FilePath(CampaignsRoot, _campaign), "Check Mods");
            return false;
        }

        private void ModsGrid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_loadingMods || e.RowIndex < 0)
                return;

            DataGridViewRow row = modsGrid.Rows[e.RowIndex];
            string column = modsGrid.Columns[e.ColumnIndex].Name;
            string value = (Convert.ToString(row.Cells[e.ColumnIndex].Value) ?? "").Trim();

            // saisie sur l'en-tete d'un pack confirme : auteur, lien, notes du pack
            var packRow = row.Tag as PackRow;

            if (packRow != null)
            {
                RequiredModPack rec = packRow.Suggested ? null : RequiredMods.FindPack(_packs, packRow.Name);

                if (rec == null)
                    return;

                if (column == ColModAuthor)
                    rec.Author = value;
                else if (column == ColModLink)
                    rec.Link = value;
                else if (column == ColModNotes)
                    rec.Notes = value;
                else
                    return;

                _editedMods = new List<RequiredModLine>();

                if (SaveMods())
                    BeginInvoke(new Action(FillMods));      // les mods du pack montrent le nouveau lien

                return;
            }

            var line = row.Tag as RequiredModLine;

            if (line == null)
                return;

            if (column == ColModName)
            {
                if (value == "")
                    return;         // une ligne sans nom est retiree a la fin de la saisie

                if (_mods.Any(m => m != line && string.Equals(m.Module, value, StringComparison.OrdinalIgnoreCase)))
                {
                    BeginInvoke(new Action(() =>
                    {
                        MessageBox.Show("This mod is already in the list.", "Check Mods");
                        _mods.Remove(line);
                        FillMods();
                    }));
                    return;
                }

                line.Module = value;
            }
            else if (column == ColModAuthor)
                line.Author = value;
            else if (column == ColModLink)
                line.Link = value;
            else if (column == ColModNotes)
                line.Notes = value;
            else
                return;

            // le lien tape vaut peut-etre pour les autres lignes selectionnees (hors packs : elles ont le lien du pack)
            List<RequiredModLine> others = column == ColModLink && _editedMods.Contains(line)
                ? _editedMods.Where(l => l != line && RequiredMods.PackOf(l, _packs) == null).ToList() : new List<RequiredModLine>();
            _editedMods = new List<RequiredModLine>();

            if (!SaveMods())
                return;

            ShowModRow(row, line);
            UpdateModsLabel();

            if (column == ColModName)
                BeginInvoke(new Action(FillMods));          // le nom peut faire entrer la ligne dans un pack

            if (others.Count > 0)
            {
                BeginInvoke(new Action(() =>
                {
                    if (MessageBox.Show("Use this link for the " + others.Count + " other selected lines too?",
                            "Check Mods", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                        return;

                    foreach (RequiredModLine other in others)
                        other.Link = value;

                    SaveMods();
                    FillMods();
                }));
            }
        }

        // Une ligne ajoutee a la main et laissee sans nom disparait
        private void ModsGrid_CellEndEdit(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || modsGrid.Columns[e.ColumnIndex].Name != ColModName)
                return;

            var line = modsGrid.Rows[e.RowIndex].Tag as RequiredModLine;

            if (line != null && line.Module == "")
            {
                BeginInvoke(new Action(() =>
                {
                    _mods.Remove(line);
                    FillMods();
                }));
            }
        }

        // Bouton "Folder" : le dossier du mod (ou le dossier parent des mods, pour un pack replie)
        private void OpenModFolder(int rowIndex)
        {
            object tag = modsGrid.Rows[rowIndex].Tag;
            var line = tag as RequiredModLine;

            if (line != null)
                FolderOpener.Hint(modsGrid, FolderOpener.OpenMod(line.Module, line.PluginId));
            else if (tag is PackRow)
                FolderOpener.Hint(modsGrid, FolderOpener.OpenModsParent());
        }

        // Pas de bouton "Test" : mod d'un pack confirme (le lien est sur la ligne du pack), pack seulement propose
        private bool NoTest(int rowIndex)
        {
            object tag = modsGrid.Rows[rowIndex].Tag;
            var line = tag as RequiredModLine;
            var pack = tag as PackRow;

            return (line != null && RequiredMods.PackOf(line, _packs) != null) || (pack != null && pack.Suggested) || tag == null;
        }

        // Bouton "Test" : ouvre le lien tel qu'il est tape, pour verifier qu'il marche
        private void ModsGrid_CellContentClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex >= 0 && e.ColumnIndex >= 0 && modsGrid.Columns[e.ColumnIndex].Name == ColModFolder)
            {
                if (modsGrid[e.ColumnIndex, e.RowIndex] is DataGridViewButtonCell)
                    OpenModFolder(e.RowIndex);

                return;
            }

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || modsGrid.Columns[e.ColumnIndex].Name != ColModTest || NoTest(e.RowIndex))
                return;

            modsGrid.EndEdit();     // un lien en cours de saisie est d'abord enregistre

            object tag = modsGrid.Rows[e.RowIndex].Tag;
            string link = "";

            if (tag is RequiredModLine)
                link = RequiredMods.LinkOf((RequiredModLine)tag, _packs);
            else if (tag is PackRow && !((PackRow)tag).Suggested)
                link = (RequiredMods.FindPack(_packs, ((PackRow)tag).Name)?.Link ?? "").Trim();

            if (link == "")
            {
                MessageBox.Show("Type the download link first, then click Test.", "Check Mods");
                return;
            }

            if (LiveryDownloads.Links(link).Count == 0)
            {
                MessageBox.Show("This is not a web address:\r\n" + link + "\r\n\r\nIt should look like https://github.com/... or discord.gg/...", "Check Mods");
                return;
            }

            try
            {
                LiveryDownloads.OpenLinks(link);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucModsCheck | ouverture du lien impossible : " + ex.Message);
            }
        }

        // Double clic sur "Result" : ouvre la page du mod (ou du pack)
        private void ModsGrid_CellDoubleClick(object sender, DataGridViewCellEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex < 0 || modsGrid.Columns[e.ColumnIndex].Name != ColModResult)
                return;

            object tag = modsGrid.Rows[e.RowIndex].Tag;
            string links = "";

            if (tag is RequiredModLine)
                links = RequiredMods.LinkOf((RequiredModLine)tag, _packs);
            else if (tag is PackRow && !((PackRow)tag).Suggested)
                links = RequiredMods.FindPack(_packs, ((PackRow)tag).Name)?.Link ?? "";

            if (LiveryDownloads.Links(links).Count == 0)
                return;

            try
            {
                LiveryDownloads.OpenLinks(links);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucModsCheck | ouverture du lien d'un mod impossible : " + ex.Message);
            }
        }

        // Clic droit : la case cliquee est selectionnee (si elle ne l'est pas deja) avant que le menu s'ouvre
        private void ModsGrid_CellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || e.RowIndex < 0 || e.ColumnIndex < 0 || !modsGrid.Enabled)
                return;

            DataGridViewCell cell = modsGrid[e.ColumnIndex, e.RowIndex];

            if (!cell.Selected)
            {
                modsGrid.EndEdit();
                modsGrid.ClearSelection();
                cell.Selected = true;
            }
        }

        // Clic sur le nom d'un pack : plier / deplier
        private void ModsGrid_CellMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.RowIndex < 0 || e.ColumnIndex < 0 || modsGrid.Columns[e.ColumnIndex].Name != ColModName)
                return;

            var p = modsGrid.Rows[e.RowIndex].Tag as PackRow;

            if (p == null)
                return;

            string key = CollapseKey(p);

            if (!_collapsed.Remove(key))
                _collapsed.Add(key);

            BeginInvoke(new Action(FillMods));
        }

        // Menu du clic droit, suivant ce qui est selectionne
        private void ModsMenu_Opening(object sender, System.ComponentModel.CancelEventArgs e)
        {
            modsMenu.Items.Clear();

            if (_campaign == "" || !modsGrid.Enabled)
            {
                e.Cancel = true;
                return;
            }

            List<object> tags = modsGrid.SelectedCells.Cast<DataGridViewCell>().Select(c => c.RowIndex).Distinct()
                .OrderBy(i => i).Select(i => modsGrid.Rows[i].Tag).Where(t => t != null).ToList();
            List<PackRow> packRows = tags.OfType<PackRow>().ToList();
            List<RequiredModLine> lines = tags.OfType<RequiredModLine>().Where(l => l.Module != "").ToList();

            if (packRows.Count == 1 && lines.Count == 0)
            {
                PackRow p = packRows[0];

                if (p.Suggested)
                {
                    modsMenu.Items.Add("Confirm pack \"" + p.Name + "\"", null, (s, a) => ConfirmPack(p));
                    modsMenu.Items.Add("Not a pack (keep these mods separate)", null, (s, a) => RejectPack(p.Name));
                }
                else
                {
                    modsMenu.Items.Add("Rename pack...", null, (s, a) => RenamePack(p));
                    modsMenu.Items.Add("Ungroup pack (keep these mods separate)", null, (s, a) => RejectPack(p.Name));
                }
            }

            if (lines.Count > 0)
            {
                modsMenu.Items.Add("Put in one pack...", null, (s, a) => PutInPack(lines));

                if (lines.Any(l => RequiredMods.PackOf(l, _packs) != null || l.Suggested != ""))
                    modsMenu.Items.Add("Remove from pack", null, (s, a) => RemoveFromPack(lines));
            }

            if (modsMenu.Items.Count == 0)
                e.Cancel = true;
        }

        // Le pack propose devient un vrai pack ; le lien le plus utilise par ses mods devient le lien du pack
        private void ConfirmPack(PackRow p)
        {
            RequiredModPack rec = RequiredMods.FindPack(_packs, p.Name);

            if (rec == null)
                _packs.Add(rec = new RequiredModPack { Name = p.Name });

            rec.Confirmed = true;

            if ((rec.Link ?? "").Trim() == "")
                rec.Link = MostUsedLink(p.Members);

            foreach (RequiredModLine m in p.Members)
                m.Pack = p.Name;

            SaveMods();
            FillMods();
        }

        // "Not a pack" (proposition refusee) ou "Ungroup pack" : les mods restent seuls, le nom n'est plus propose
        private void RejectPack(string name)
        {
            RequiredModPack rec = RequiredMods.FindPack(_packs, name);

            if (rec == null)
                _packs.Add(rec = new RequiredModPack { Name = name });

            rec.Confirmed = false;

            foreach (RequiredModLine m in _mods.Where(m => m.Pack == name))
                m.Pack = "";

            SaveMods();
            FillMods();
        }

        private void RenamePack(PackRow p)
        {
            RequiredModPack rec = RequiredMods.FindPack(_packs, p.Name);
            string name;

            if (rec == null || !AskName("Rename pack", p.Name, out name) || name == p.Name)
                return;

            if (name == "" || name == "-" || RequiredMods.FindPack(_packs, name) != null)
            {
                MessageBox.Show("This name is empty or already used. Type another name.\r\n"
                    + "To join two packs, select their mods, then right-click > Put in one pack...", "Check Mods");
                return;
            }

            rec.Name = name;

            foreach (RequiredModLine m in p.Members)
                m.Pack = name;

            SaveMods();
            FillMods();
        }

        // Un choix de la liste "Add to" de la fenetre "Put in one pack"
        private class PackChoice
        {
            public string Text = "";
            public string Name = "";                    // nom du pack propose dans la case "Pack name"
            public RequiredModPack Pack;                // pack confirme existant
            public List<RequiredModLine> Extra = new List<RequiredModLine>();   // mods qui rejoignent aussi le pack

            public override string ToString() { return Text; }
        }

        // Les mods selectionnes vont dans un pack : un pack existant, un pack propose, ou un nouveau pack avec un mod seul
        private void PutInPack(List<RequiredModLine> lines)
        {
            var choices = new List<PackChoice>();

            // nom propose pour un nouveau pack : le debut de nom commun
            List<string> prefixes = lines.Select(l => RequiredMods.Prefix(l.Module)).Distinct().ToList();
            choices.Add(new PackChoice { Text = "(new pack)", Name = prefixes.Count == 1 ? prefixes[0] : "" });

            foreach (RequiredModPack p in _packs.Where(p => p.Confirmed).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                choices.Add(new PackChoice { Text = "Pack: " + p.Name, Name = p.Name, Pack = p });

            foreach (IGrouping<string, RequiredModLine> g in _mods.Where(m => m.Suggested != "" && RequiredMods.PackOf(m, _packs) == null)
                         .GroupBy(m => m.Suggested, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                choices.Add(new PackChoice { Text = "Suggested pack: " + g.Key + " (" + g.Count() + " mods)", Name = g.Key, Extra = g.ToList() });

            foreach (RequiredModLine m in _mods.Where(m => m.Module != "" && !lines.Contains(m) && m.Suggested == "" && RequiredMods.PackOf(m, _packs) == null)
                         .OrderBy(m => m.Module, StringComparer.OrdinalIgnoreCase))
                choices.Add(new PackChoice { Text = "Single mod: " + m.Module, Name = m.Module, Extra = new List<RequiredModLine> { m } });

            // choix de depart : le pack (confirme ou propose) commun aux mods selectionnes, sinon "(new pack)"
            List<string> packs = lines.Select(l => RequiredMods.PackOf(l, _packs) != null ? l.Pack : "").Distinct().ToList();
            List<string> suggested = lines.Select(l => l.Suggested).Distinct().ToList();
            PackChoice start = null;

            if (packs.Count == 1 && packs[0] != "")
                start = choices.FirstOrDefault(c => c.Pack != null && c.Name == packs[0]);
            else if (suggested.Count == 1 && suggested[0] != "")
                start = choices.FirstOrDefault(c => c.Text.StartsWith("Suggested pack: ") && c.Name == suggested[0]);

            PackChoice choice;
            string name, link;

            if (!AskPutInPack(lines.Count, choices, start ?? choices[0], out choice, out name, out link))
                return;

            if (name == "" || name == "-")
            {
                MessageBox.Show("The pack needs a name. Type one in \"Pack name\".", "Check Mods");
                return;
            }

            RequiredModPack rec = RequiredMods.FindPack(_packs, name);

            if (rec == null)
                _packs.Add(rec = new RequiredModPack { Name = name });

            rec.Confirmed = true;

            if (link != "")
                rec.Link = link;

            foreach (RequiredModLine l in lines.Concat(choice.Extra))
                l.Pack = name;

            SaveMods();
            FillMods();
        }

        // Sorti d'un pack : le mod reste seul (il n'est plus propose dans un pack)
        private void RemoveFromPack(List<RequiredModLine> lines)
        {
            foreach (RequiredModLine l in lines)
                l.Pack = "-";

            SaveMods();
            FillMods();
        }

        // Fenetre "Put in one pack" : ou mettre les mods, nom et lien du pack
        private bool AskPutInPack(int count, List<PackChoice> choices, PackChoice start, out PackChoice choice, out string newName, out string newLink)
        {
            using (var f = new Form
            {
                Text = "Put " + count + " mod(s) in one pack",
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(500, 165)
            })
            {
                var labelTo = new Label { Text = "Add to:", Left = 12, Top = 16, AutoSize = true };
                var boxTo = new ComboBox { Left = 120, Top = 12, Width = 365, DropDownStyle = ComboBoxStyle.DropDownList, MaxDropDownItems = 20 };
                boxTo.Items.AddRange(choices.Cast<object>().ToArray());

                var labelName = new Label { Text = "Pack name:", Left = 12, Top = 51, AutoSize = true };
                var boxName = new TextBox { Left = 120, Top = 47, Width = 365 };

                var labelLink = new Label { Text = "Download link:", Left = 12, Top = 86, AutoSize = true };
                var boxLink = new TextBox { Left = 120, Top = 82, Width = 365 };

                // le choix remplit le nom et le lien
                boxTo.SelectedIndexChanged += (s, e) =>
                {
                    var c = boxTo.SelectedItem as PackChoice;

                    if (c == null)
                        return;

                    boxName.Text = c.Name;
                    boxName.ReadOnly = c.Pack != null;      // pack existant : son nom ne change pas ici (Rename pack)
                    boxLink.Text = c.Pack != null ? c.Pack.Link : MostUsedLink(c.Extra);
                };

                boxTo.SelectedItem = start;

                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 315, Top = 125, Width = 80 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 405, Top = 125, Width = 80 };

                f.Controls.AddRange(new Control[] { labelTo, boxTo, labelName, boxName, labelLink, boxLink, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                bool answer = f.ShowDialog(FindForm()) == DialogResult.OK;
                choice = boxTo.SelectedItem as PackChoice ?? choices[0];
                newName = (boxName.Text ?? "").Trim();
                newLink = (boxLink.Text ?? "").Trim();
                return answer;
            }
        }

        // Petite fenetre : un nom
        private bool AskName(string title, string name, out string newName)
        {
            using (var f = new Form
            {
                Text = title,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                MaximizeBox = false,
                MinimizeBox = false,
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(470, 90)
            })
            {
                var label = new Label { Text = "Pack name:", Left = 12, Top = 16, AutoSize = true };
                var box = new TextBox { Left = 115, Top = 12, Width = 340, Text = name };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Left = 285, Top = 50, Width = 80 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 375, Top = 50, Width = 80 };

                f.Controls.AddRange(new Control[] { label, box, ok, cancel });
                f.AcceptButton = ok;
                f.CancelButton = cancel;

                bool answer = f.ShowDialog(FindForm()) == DialogResult.OK;
                newName = (box.Text ?? "").Trim();
                return answer;
            }
        }

        private void ButtonAddMod_Click(object sender, EventArgs e)
        {
            if (_campaign == "" || !modsGrid.Enabled)
                return;

            modsGrid.EndEdit();
            _mods.RemoveAll(m => m.Module == "");

            var line = new RequiredModLine { Manual = true };
            _mods.Add(line);
            FillMods();

            DataGridViewRow row = modsGrid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.Tag == line);

            if (row == null)
                return;

            modsGrid.CurrentCell = row.Cells[ColModName];
            modsGrid.BeginEdit(true);
        }

        // Une copie de Doc\Required_mods.tsv, a donner a un collegue (bouton "Import...")
        private void ButtonCopyMods_Click(object sender, EventArgs e)
        {
            if (_campaign == "" || !modsGrid.Enabled)
                return;

            modsGrid.EndEdit();

            if (!SaveMods())        // le fichier de la campagne est d'abord mis a jour
                return;

            try
            {
                string file = RequiredMods.FilePath(CampaignsRoot, _campaign);

                if (!System.IO.File.Exists(file))
                {
                    MessageBox.Show("The mod list does not exist yet for this campaign.", "Check Mods");
                    return;
                }

                using (var dialog = new SaveFileDialog { Title = "Save a copy of the mod list", FileName = System.IO.Path.GetFileName(file), Filter = "Mod list (*.tsv)|*.tsv" })
                {
                    if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                        return;

                    System.IO.File.Copy(file, dialog.FileName, true);
                    MessageBox.Show("Done. Your colleague can use \"Import...\" in the Check Mods tab.", "Check Mods");
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ucModsCheck | copie de la liste impossible : " + ex.Message);
                MessageBox.Show("The copy failed: " + ex.Message, "Check Mods");
            }
        }

        // Ajoute les auteurs, liens et notes d'un fichier Required_mods.tsv recu a la base des mods (rien n'est ecrase)
        private void ButtonImportMods_Click(object sender, EventArgs e)
        {
            if (!modsGrid.Enabled)
                return;

            modsGrid.EndEdit();

            using (var dialog = new OpenFileDialog { Title = "Import a mod list", Filter = "Mod list (*.tsv)|*.tsv|All files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(FindForm()) != DialogResult.OK)
                    return;

                string report = ModsDatabase.ImportFile(dialog.FileName);
                MessageBox.Show(report + "\r\n\r\nNothing existing was overwritten. Missing links and authors are filled from your mods file.", "Check Mods");
            }

            LoadCampaign(_campaign);
        }

        private void ButtonDeleteMod_Click(object sender, EventArgs e)
        {
            if (!modsGrid.Enabled)
                return;

            if (modsGrid.CurrentRow?.Tag is PackRow)
            {
                MessageBox.Show("This is a pack line. Right-click it to ungroup the pack.", "Check Mods");
                return;
            }

            var line = modsGrid.CurrentRow?.Tag as RequiredModLine;

            if (line == null)
                return;

            modsGrid.EndEdit();

            if (line.Required)
            {
                MessageBox.Show("This mod is asked for by the campaign files, so its line stays.\r\n"
                    + "To remove what you typed, clear the author, link and notes cells.", "Check Mods");
                return;
            }

            if (line.Module != "" && MessageBox.Show("Delete the line \"" + line.Module + "\"?", "Check Mods",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            _mods.Remove(line);
            SaveMods();
            FillMods();
        }
    }
}
