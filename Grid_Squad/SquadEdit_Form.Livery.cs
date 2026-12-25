// Fichier : SquadEdit_Form.Livery.cs
// But : onglet Livery/MODEX.
//   - deux listes : "Available" (skins du PC) et "In squadron", une skin n'est jamais dans les deux
//   - cadre "Livery information" : droits, auteur, liens, notes de la skin cliquee. Ces saisies vont dans
//     le meme fichier que les onglets Liveries et Export Check : elles valent pour toutes les campagnes
//   - legende des couleurs, infobulle, copie et recherche du nom
//   - "Folder" : les dossiers fouilles pour ce type d'avion ; on peut en ajouter ("...") ou retirer ("X")
//   Tout est construit ici, au chargement : le Designer n'est pas modifie.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    public partial class SquadEdit_Form
    {
        private const string AutoRights = "(auto)";

        private ListBox _listAvailable;
        private TextBox _textFilter;
        private Control _liveryBox;                 // cadre "Livery"
        private float _scale = 1f;                  // taille de l'affichage Windows (125 % = 1.25)

        // ligne "Folder"
        private ComboBox _folderCombo;
        private Button _folderRemove;
        private List<LiveryChoice> _foldersShownFor;        // liste de livrees pour laquelle la ligne est a jour

        // cadre "Livery information"
        private GroupBox _infoBox;
        private Label _infoName;
        private Label _infoStatus;
        private TextBox _infoFolder;
        private ComboBox _infoRights;
        private CheckBox _infoInMod;
        private TextBox _infoAuthor;
        private TextBox _infoLinks;
        private TextBox _infoNotes;
        private TextBox _infoScan;
        private Button _infoOpenPage;
        private Button _infoOpenFolder;
        private bool _infoChanged;      // une information de livree a ete enregistree : la liste de la campagne doit suivre
        private Button _infoCopy;
        private Button _infoSearch;
        private readonly List<Control> _infoGrey = new List<Control>();     // grises quand il n'y a rien a regler

        // skin affichee dans le cadre
        private LiveryLicenseEntry _infoEntry;      // null = rien, ou livree du jeu
        private LiveryChoice _infoChoice;           // null = pas sur ce PC
        private string _infoLivery = "";
        private string _autoAuthor = "";            // valeur trouvee sans saisie (liste de la campagne ou scan)
        private string _autoLink = "";
        private bool _infoLoading;
        private Dictionary<string, LiveryLicenseEntry> _licenses;
        private List<MissingLivery> _listed = new List<MissingLivery>();    // Doc\Required_downloads.tsv

        // Les controles sont construits ici, au chargement de la fenetre (apres la mise a l'echelle de Windows)
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);

            _liveryBox = listBox_Livery.Parent;
            Control page = _liveryBox == null ? null : _liveryBox.Parent;

            if (page == null)
            {
                FormUtils.LogRegister("SquadEdit_Form | OnLoad : cadre Livery introuvable, onglet non reorganise");
                return;
            }

            try
            {
                using (Graphics g = CreateGraphics())
                    _scale = g.DpiX / 96f;

                BuildLiveryLists(page);
                BuildLiveryLegend(page);
                BuildLiveryInfo(page);
                BuildLiveryMenu(listBox_Livery);
                BuildLiveryMenu(_listAvailable);
                LoadListedLiveries();
                FillAvailableLiveries();

                FormClosing += (s, args) => SaveLiveryInfo();     // saisie encore en cours a la fermeture
                FormClosed += (s, args) =>
                {
                    if (_infoChanged)      // meme apres Cancel : ces informations sont deja enregistrees
                        CampaignExporter.AutoWriteDownloadList(_campaignContext?.CampaignName);
                };
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | OnLoad livery : " + ex);
            }
        }

        private int S(int pixels)
        {
            return (int)(pixels * _scale);
        }

        // ---------------------------------------------------------------
        //  Les deux listes
        // ---------------------------------------------------------------
        private void BuildLiveryLists(Control page)
        {
            var modexBox = listBox_LiveryModex.Parent;

            // les anciens controles du cadre (menu deroulant, + et -) sont caches
            foreach (Control control in _liveryBox.Controls)
                if (control != listBox_Livery)
                    control.Visible = false;

            _liveryBox.Size = new Size(Math.Max(_liveryBox.Width, S(490)), S(268));

            BuildFolderLine();

            var labelFilter = new Label { Text = "Filter", AutoSize = true, Location = new Point(S(10), S(52)) };
            _textFilter = new TextBox { Location = new Point(S(52), S(49)), Width = S(166) };
            var labelAvailable = new Label { Text = "Available", AutoSize = true, Location = new Point(S(10), S(76)) };
            var labelSquad = new Label { Text = "In squadron", AutoSize = true, Location = new Point(S(270), S(76)) };

            _listAvailable = new ListBox { Location = new Point(S(10), S(94)), Size = new Size(S(208), S(164)) };
            listBox_Livery.Location = new Point(S(270), S(94));
            listBox_Livery.Size = new Size(S(208), S(164));

            foreach (ListBox list in new[] { _listAvailable, listBox_Livery })
            {
                list.SelectionMode = SelectionMode.MultiExtended;
                list.HorizontalScrollbar = true;
                list.HorizontalExtent = S(320);
                list.IntegralHeight = false;
            }

            _listAvailable.DrawMode = DrawMode.OwnerDrawFixed;
            _listAvailable.DrawItem += ListBoxLivery_DrawItem;
            _listAvailable.MouseMove += ListBoxLivery_MouseMove;

            var add = new Button { Text = ">", Location = new Point(S(228), S(138)), Size = new Size(S(32), S(28)) };
            var remove = new Button { Text = "<", Location = new Point(S(228), S(174)), Size = new Size(S(32), S(28)) };

            add.Click += (s, e) => AddSelectedLiveries();
            remove.Click += (s, e) => RemoveSelectedLiveries();
            _listAvailable.DoubleClick += (s, e) => AddSelectedLiveries();
            listBox_Livery.DoubleClick += (s, e) => RemoveSelectedLiveries();

            _textFilter.TextChanged += (s, e) => FillAvailableLiveries();
            _textFilter.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter)
                    return;

                e.SuppressKeyPress = true;
                AddSelectedLiveries();
            };

            listBox_Livery.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete)
                    RemoveSelectedLiveries();
            };

            // un clic sur une skin remplit le cadre "Livery information"
            foreach (ListBox list in new[] { _listAvailable, listBox_Livery })
            {
                list.SelectedIndexChanged += (s, e) =>
                {
                    var box = (ListBox)s;
                    if (box.SelectedItem != null)
                        ShowLiveryInfo(box.SelectedItem.ToString());
                };
                list.MouseUp += (s, e) =>       // avec Ctrl : la skin sous la souris, pas la premiere selectionnee
                {
                    var box = (ListBox)s;
                    int index = box.IndexFromPoint(e.Location);
                    if (index >= 0)
                        ShowLiveryInfo(box.Items[index].ToString());
                };
            }

            comboBox_LiveryM.DropDownWidth = S(300);      // noms longs lisibles une fois deplie

            listBox_LiveryModex.SelectedIndexChanged += (s, e) =>
            {
                if (listBox_LiveryModex.SelectedItem is ModexItem item)
                    ShowLiveryInfo(item.Value);
            };
            comboBox_LiveryM.SelectionChangeCommitted += (s, e) => ShowLiveryInfo(comboBox_LiveryM.SelectedItem?.ToString());

            _liveryBox.Controls.AddRange(new Control[] { labelFilter, _textFilter, labelAvailable, labelSquad, _listAvailable, add, remove });

            // le cadre "MODEX Livery" descend sous le cadre "Livery"
            if (modexBox != null && modexBox != _liveryBox && modexBox.Parent == page)
            {
                modexBox.Location = new Point(_liveryBox.Left, _liveryBox.Bottom + S(12));
                modexBox.Width = _liveryBox.Width;

                // un ajout ou un retrait de MODEX est une modification du squad
                foreach (Button button in modexBox.Controls.OfType<Button>())
                    button.Click += (s, e) => MarkChanged();
            }

            var scroll = page as ScrollableControl;
            if (scroll != null)
                scroll.AutoScroll = true;
        }

        // ---------------------------------------------------------------
        //  Ligne "Folder"
        // ---------------------------------------------------------------
        private void BuildFolderLine()
        {
            var label = new Label { Text = "Folder", AutoSize = true, Location = new Point(S(10), S(23)) };

            _folderCombo = new ComboBox { Location = new Point(S(52), S(20)), Width = S(360), DropDownStyle = ComboBoxStyle.DropDown };
            var browse = new Button { Text = "...", Location = new Point(S(418), S(19)), Size = new Size(S(30), S(25)) };
            _folderRemove = new Button { Text = "X", Location = new Point(S(450), S(19)), Size = new Size(S(28), S(25)) };

            _liveryToolTip.SetToolTip(browse, "Add a folder for this aircraft");
            _liveryToolTip.SetToolTip(_folderRemove, "Remove this added folder");

            // Entree doit arriver dans la case, et pas appuyer sur le bouton Save de la fenetre
            _folderCombo.PreviewKeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) e.IsInputKey = true; };
            _folderCombo.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.Enter)
                    return;

                e.SuppressKeyPress = true;
                AddLiveryFolder(_folderCombo.Text);
            };
            _folderCombo.SelectedIndexChanged += (s, e) => ShowFolderButtons();
            _folderCombo.TextChanged += (s, e) =>
            {
                LiveryFolder shown = ShownFolder();
                _folderRemove.Enabled = shown != null && shown.Added;
            };

            browse.Click += (s, e) => BrowseLiveryFolder();
            _folderRemove.Click += (s, e) => RemoveLiveryFolder();

            _liveryBox.Controls.AddRange(new Control[] { label, _folderCombo, browse, _folderRemove });
        }

        private CampaignLuaData LiveryLua
        {
            get { return _campaignContext?.LuaData ?? CampaignLuaData.Current; }
        }

        // Relit les dossiers du type d'avion (quand la liste des livrees a change)
        private void ShowLiveryFolders()
        {
            List<LiveryFolder> folders = LiveryFinder.FoldersOf(_liveryChoices);

            // rien nulle part : on montre au moins ou le dossier etait attendu
            if (folders.Count == 0)
                folders.Add(new LiveryFolder
                {
                    Path = Path.Combine((ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"'), "Liveries", LiveryFinder.DcsFolder(EditedSquad.Type)),
                    Exists = false
                });

            _folderCombo.Items.Clear();
            _folderCombo.Items.AddRange(folders.Cast<object>().ToArray());

            // fermee, la liste montre le dossier qui a le plus de livrees
            _folderCombo.SelectedItem = folders.OrderByDescending(f => f.Count).First();
            _folderCombo.SelectionStart = _folderCombo.Text.Length;      // la fin du chemin est la plus utile
            _folderCombo.SelectionLength = 0;

            _folderCombo.DropDownWidth = Math.Max(_folderCombo.Width,
                folders.Max(f => TextRenderer.MeasureText(f.ToString(), _folderCombo.Font).Width) + S(20));

            _liveryToolTip.SetToolTip(_folderCombo, string.Join("\n", folders.Select(f => f.ToString()))
                + "\n\nType or paste a folder, then Enter, to add it.");

            ShowFolderButtons();
        }

        private void ShowFolderButtons()
        {
            var selected = _folderCombo.SelectedItem as LiveryFolder;
            _folderRemove.Enabled = selected != null && selected.Added;
        }

        // Le dossier de la liste affiche dans la case (null = un chemin tape par l'utilisateur)
        private LiveryFolder ShownFolder()
        {
            return _folderCombo.Items.Cast<LiveryFolder>().FirstOrDefault(f => Same(f.ToString(), _folderCombo.Text));
        }

        private void BrowseLiveryFolder()
        {
            LiveryFolder shown = ShownFolder();

            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "Choose the folder that holds the liveries of " + EditedSquad.Type;
                dialog.ShowNewFolderButton = false;
                dialog.SelectedPath = shown != null && shown.Exists ? shown.Path : (ParamConf.PATH_DCS_Root ?? "");

                if (dialog.ShowDialog(this) == DialogResult.OK)
                    AddLiveryFolder(dialog.SelectedPath);
            }
        }

        private void AddLiveryFolder(string typed)
        {
            if (string.IsNullOrWhiteSpace(typed) || ShownFolder() != null && typed == _folderCombo.Text)
                return;                                 // un dossier de la liste : rien a ajouter

            // le chemin a pu etre modifie sur place : on retire "(12)" et "[added]" de la fin
            typed = Regex.Replace(typed, @"\s+\((\d+|not found)\)(\s+\[added\])?\s*$", "");

            string error;
            string path = LiveryFinder.CheckFolder(EditedSquad.Type, LiveryLua, typed, out error);

            if (path == "")
            {
                MessageBox.Show(error, "Livery folder");
                return;
            }

            if (_folderCombo.Items.Cast<LiveryFolder>().Any(f => f.Exists && Same(f.Path, path)))
            {
                MessageBox.Show("This folder is already read:\r\n" + path, "Livery folder");
                return;
            }

            if (!LiveryFinder.SaveAddedFolder(EditedSquad.Type, path, true))
            {
                MessageBox.Show("The folder could not be saved.", "Livery folder");
                return;
            }

            ReloadLiveries();

            LiveryFolder added = _folderCombo.Items.Cast<LiveryFolder>().FirstOrDefault(f => Same(f.Path, path));
            if (added != null)
                _folderCombo.SelectedItem = added;

            string warning = LiveryFinder.FolderWarning(EditedSquad.Type, LiveryLua, path);

            if (added != null && added.Count == 0)
                warning = ("No livery found in this folder.\r\n\r\n" + warning).Trim();

            if (warning != "")
                MessageBox.Show(warning, "Livery folder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void RemoveLiveryFolder()
        {
            LiveryFolder shown = ShownFolder();

            if (shown == null || !shown.Added)
                return;

            if (LiveryFinder.SaveAddedFolder(EditedSquad.Type, shown.Path, false))
                ReloadLiveries();
        }

        // Les dossiers ont change : on relit les livrees et tout ce qui les montre
        private void ReloadLiveries()
        {
            Cursor.Current = Cursors.WaitCursor;

            RefreshLiveryChoices();         // relit le disque, la liste "Available" et la ligne "Folder"
            listBox_Livery.Invalidate();    // couleurs : une skin "not found" est peut-etre trouvee
            _listAvailable.Invalidate();

            if (_infoLivery != "")
                ShowLiveryInfo(_infoLivery);

            Cursor.Current = Cursors.Default;
        }

        // Skins du PC qui ne sont pas dans le squad. Appelee aussi par RefreshLiveryChoices (changement de type).
        private void FillAvailableLiveries()
        {
            if (_listAvailable == null)
                return;

            // nouvelle lecture du disque (ouverture, changement de type, dossier ajoute) : la ligne "Folder" suit
            if (_foldersShownFor != _liveryChoices)
            {
                _foldersShownFor = _liveryChoices;
                ShowLiveryFolders();
            }

            var inSquad = new HashSet<string>(NormalizeLivery().Values, StringComparer.OrdinalIgnoreCase);
            string filter = _textFilter.Text.Trim();

            _listAvailable.BeginUpdate();
            _listAvailable.Items.Clear();

            foreach (LiveryChoice choice in _liveryChoices)
                if (!inSquad.Contains(choice.Name) && choice.Name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    _listAvailable.Items.Add(choice.Name);

            _listAvailable.EndUpdate();

            // le menu MODEX montre toujours un nom
            if (comboBox_LiveryM.Items.Count > 0 && comboBox_LiveryM.SelectedIndex < 0)
                comboBox_LiveryM.SelectedIndex = 0;
        }

        // Les skins selectionnees dans "Available", sinon le nom tape dans "Filter"
        private void AddSelectedLiveries()
        {
            List<string> names = _listAvailable.SelectedItems.Cast<string>().ToList();

            if (names.Count == 0)
            {
                string typed = _textFilter.Text.Trim();
                if (typed == "")
                    return;

                LiveryChoice known = FindLiveryChoice(typed);

                if (known == null && MessageBox.Show("\"" + typed + "\" is not found on this PC.\r\nAdd it anyway?",
                        "Livery", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    return;

                names.Add(known == null ? typed : known.Name);
                _textFilter.Text = "";
            }

            var dict = NormalizeLivery();
            int next = dict.Count > 0 ? dict.Keys.Max() + 1 : 1;
            bool changed = false;

            foreach (string name in names)
            {
                if (dict.Values.Any(v => v.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    continue;

                FormUtils.LogRegister("SquadEdit_Form | Add livery [" + name + "]");
                dict[next++] = name;
                changed = true;
            }

            if (changed)
                LiveryListChanged();
        }

        private void RemoveSelectedLiveries()
        {
            if (listBox_Livery.SelectedIndices.Count == 0)
                return;

            // la liste est dans l'ordre des cles
            var ordered = NormalizeLivery().OrderBy(k => k.Key).Select(k => k.Value).ToList();
            var removed = new HashSet<int>(listBox_Livery.SelectedIndices.Cast<int>());

            FormUtils.LogRegister("SquadEdit_Form | Remove " + removed.Count + " livery(ies)");

            // renumerotation 1, 2, 3...
            EditedSquad.Livery = ordered.Where((name, i) => !removed.Contains(i))
                .Select((name, i) => new { Key = i + 1, name })
                .ToDictionary(x => x.Key, x => x.name);

            LiveryListChanged();
        }

        private void LiveryListChanged()
        {
            BuildLiveryArea();              // "In squadron" et le menu MODEX
            FillAvailableLiveries();
            MarkChanged();
        }

        // ---------------------------------------------------------------
        //  Legende
        // ---------------------------------------------------------------
        private void BuildLiveryLegend(Control page)
        {
            // a droite de ce qui est au-dessus du cadre "Livery" (MODEX Number)
            // (pas de test sur Visible : il est faux tant que l'onglet n'est pas affiche)
            Control above = page.Controls.Cast<Control>()
                .Where(c => c != _liveryBox && c.Bottom <= _liveryBox.Top + S(4))
                .OrderByDescending(c => c.Right).FirstOrDefault();

            var legend = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,     // sinon 100 de haut mini : il cachait MODEX Number
                Location = new Point(above == null ? _liveryBox.Left : above.Right + S(20), above == null ? S(4) : above.Top + S(6))
            };

            var colors = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new Padding(0) };
            AddLegendLine(colors, "■ Black : DCS livery", SystemColors.ControlText);
            AddLegendLine(colors, "■ Blue (custom) : Saved Games", LiveryColorCustom);
            AddLegendLine(colors, "■ Orange (not found) : not on this PC", LiveryColorMissing);
            legend.Controls.Add(colors);

            AddLegendLine(legend, "Ctrl or Shift selects several liveries, then > or <. Del removes.", SystemColors.GrayText);
            AddLegendLine(legend, "Not in the list? Type its name in Filter and press Enter.", SystemColors.GrayText);

            page.Controls.Add(legend);
            legend.BringToFront();
        }

        private static void AddLegendLine(FlowLayoutPanel legend, string text, Color color)
        {
            legend.Controls.Add(new Label { Text = text, ForeColor = color, AutoSize = true, Margin = new Padding(0, 0, 12, 5) });
        }

        // ---------------------------------------------------------------
        //  Cadre "Livery information"
        // ---------------------------------------------------------------
        private void BuildLiveryInfo(Control page)
        {
            int left = _liveryBox.Right + S(14);
            int width = Math.Max(S(360), page.ClientSize.Width - left - S(10));
            int field = width - S(70) - S(10);      // largeur des cases, apres les etiquettes
            bool maker = ParamConf.UserLevel == UserLevel.CampaignMaker;

            _infoBox = new GroupBox { Text = "Livery information", Location = new Point(left, _liveryBox.Top), Size = new Size(width, S(388)) };

            _infoName = new Label { Location = new Point(S(10), S(24)), Size = new Size(width - S(90), S(18)), AutoEllipsis = true,
                                    Font = new Font(Font, FontStyle.Bold), UseMnemonic = false };
            _infoCopy = new Button { Text = "Copy", Location = new Point(width - S(70), S(19)), Size = new Size(S(60), S(25)) };
            _infoStatus = new Label { Location = new Point(S(10), S(46)), Size = new Size(width - S(20), S(18)), ForeColor = SystemColors.GrayText };

            AddInfoLabel("Folder", S(70));
            _infoFolder = new TextBox { Location = new Point(S(70), S(67)), Width = field, ReadOnly = true };

            AddInfoLabel("Rights", S(100)).Visible = maker;
            _infoRights = new ComboBox { Location = new Point(S(70), S(97)), Width = S(110), DropDownStyle = ComboBoxStyle.DropDownList, Visible = maker };
            _infoRights.Items.AddRange(new object[] { AutoRights, LiveryLicenses.StatusPermitted, LiveryLicenses.StatusUnclear, LiveryLicenses.StatusForbidden });
            _infoInMod = new CheckBox { Text = "In a mod (not exported)", AutoSize = true, Location = new Point(S(192), S(99)), Visible = maker };

            AddInfoLabel("Author", S(130));
            _infoAuthor = new TextBox { Location = new Point(S(70), S(127)), Width = field };

            AddInfoLabel("Links", S(160));
            _infoLinks = new TextBox { Location = new Point(S(70), S(157)), Size = new Size(field, S(50)), Multiline = true,
                                       ScrollBars = ScrollBars.Both, WordWrap = false, AcceptsReturn = true };

            AddInfoLabel("Notes", S(216));
            _infoNotes = new TextBox { Location = new Point(S(70), S(213)), Size = new Size(field, S(36)), Multiline = true,
                                       ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };

            AddInfoLabel("Scan", S(258));
            _infoScan = new TextBox { Location = new Point(S(70), S(255)), Size = new Size(field, S(64)), Multiline = true,
                                      ScrollBars = ScrollBars.Vertical, ReadOnly = true };

            _infoOpenPage = new Button { Text = "Open page", Location = new Point(S(70), S(326)), Size = new Size(S(90), S(27)) };
            _infoSearch = new Button { Text = "Search", Location = new Point(S(166), S(326)), Size = new Size(S(70), S(27)) };
            _infoOpenFolder = new Button { Text = "Open folder", Location = new Point(S(242), S(326)), Size = new Size(S(95), S(27)) };

            var footer = new Label { Text = "Saved at once, for all squadrons and campaigns. \"-\" = none.", ForeColor = SystemColors.GrayText,
                                     Location = new Point(S(10), S(362)), Size = new Size(width - S(20), S(18)) };

            _infoBox.Controls.AddRange(new Control[] { _infoName, _infoCopy, _infoStatus, _infoFolder, _infoRights, _infoInMod,
                _infoAuthor, _infoLinks, _infoNotes, _infoScan, _infoOpenPage, _infoSearch, _infoOpenFolder, footer });

            // tout le cadre sauf le nom, l'explication et les boutons Copy / Search / Open folder
            _infoGrey.AddRange(_infoBox.Controls.Cast<Control>().Where(c => c != _infoName && c != _infoStatus
                && c != _infoCopy && c != _infoSearch && c != _infoOpenFolder));

            // on enregistre en quittant la case ; les listes a choix tout de suite
            _infoAuthor.Leave += (s, e) => SaveLiveryInfo();
            _infoLinks.Leave += (s, e) => SaveLiveryInfo();
            _infoNotes.Leave += (s, e) => SaveLiveryInfo();
            _infoRights.SelectionChangeCommitted += (s, e) => SaveLiveryInfo();
            _infoInMod.Click += (s, e) => SaveLiveryInfo();

            // des qu'on tape, la valeur devient la sienne (noir)
            foreach (TextBox box in new[] { _infoAuthor, _infoLinks })
                box.TextChanged += (s, e) => { if (!_infoLoading) ((TextBox)s).ForeColor = SystemColors.WindowText; };

            _infoCopy.Click += (s, e) => CopyText(_infoLivery);
            _infoSearch.Click += (s, e) => SearchLiveryOnWeb(_infoLivery);
            _infoOpenPage.Click += (s, e) =>
            {
                SaveLiveryInfo();
                LiveryDownloads.OpenLinks(string.Join(" ; ", _infoLinks.Lines));
            };
            _infoOpenFolder.Click += (s, e) => OpenLiveryFolder();

            page.Controls.Add(_infoBox);
            _infoBox.BringToFront();
            ShowLiveryInfo(null);
        }

        private Label AddInfoLabel(string text, int top)
        {
            var label = new Label { Text = text, AutoSize = true, Location = new Point(S(10), top) };
            _infoBox.Controls.Add(label);
            return label;
        }

        private void LoadListedLiveries()
        {
            string campaign = _campaignContext?.CampaignName;

            if (!string.IsNullOrWhiteSpace(campaign))
                _listed = LiveryDownloads.ReadManifest(Path.Combine(ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns",
                    campaign, "Doc", LiveryDownloads.ManifestName));
        }

        private void ShowLiveryInfo(string livery)
        {
            if (_infoBox == null)
                return;

            SaveLiveryInfo();       // la saisie de la skin precedente

            _infoLoading = true;
            Cursor.Current = Cursors.WaitCursor;

            try
            {
                _infoLivery = (livery ?? "").Trim();
                _infoEntry = null;
                _infoChoice = FindLiveryChoice(_infoLivery);
                _autoAuthor = "";
                _autoLink = "";

                bool official = _infoChoice != null && _infoChoice.Official;

                if (_infoLivery != "" && !official)
                    _infoEntry = FindLiveryEntry();

                _infoName.Text = _infoLivery == "" ? "Click a livery" : _infoLivery;
                _infoStatus.Text = _infoLivery == "" ? ""
                    : official ? "DCS livery, already in the game: nothing to set."
                    : _infoChoice == null ? "Not found on this PC. You can still give its author and link."
                    : "Custom livery (Saved Games)";
                _infoFolder.Text = _infoChoice == null ? "" : _infoChoice.Path;

                LiveryLicenseEntry e = _infoEntry;

                _infoRights.SelectedItem = e == null || e.UserStatus == "" ? AutoRights : e.UserStatus;
                _infoInMod.Checked = e != null && e.IsInMod;
                _infoNotes.Text = e == null ? "" : e.Notes;
                _infoScan.Text = e == null || e.DetectedStatus == "" ? ""
                    : e.DetectedStatus + "\r\n" + (e.Evidence ?? "").Replace("\r", "").Replace("\n", "\r\n");

                string author = e == null ? "" : e.Author.Trim();
                string link = e == null ? "" : e.Link.Trim();

                SetFound(_infoAuthor, author != "" ? author : _autoAuthor, author != "");
                SetFound(_infoLinks, ToLines(link != "" ? link : _autoLink), link != "");

                bool editable = e != null;
                foreach (Control control in _infoGrey)      // livree DCS ou rien de clique : tout est grise
                    control.Enabled = editable;

                _infoCopy.Enabled = _infoLivery != "";
                _infoSearch.Enabled = _infoLivery != "";
                _infoAuthor.ReadOnly = !editable;
                _infoLinks.ReadOnly = !editable;
                _infoNotes.ReadOnly = !editable;

                // champs de texte : fond gris quand il n'y a rien a regler
                foreach (TextBox box in _infoGrey.OfType<TextBox>())
                    box.BackColor = editable && !box.ReadOnly ? SystemColors.Window : SystemColors.Control;
                _infoOpenFolder.Enabled = _infoChoice != null;
            }
            catch (Exception ex)
            {
                _infoEntry = null;
                FormUtils.LogRegister("SquadEdit_Form | ShowLiveryInfo [" + livery + "] : " + ex);
            }
            finally
            {
                _infoLoading = false;
                Cursor.Current = Cursors.Default;
            }
        }

        // La ligne de cette skin dans le fichier des licences (creee en memoire si elle n'y est pas),
        // et les valeurs connues sans saisie : liste de la campagne, sinon scan
        private LiveryLicenseEntry FindLiveryEntry()
        {
            if (_licenses == null)
                _licenses = LiveryLicenses.Load();

            string type = EditedSquad.Type;
            MissingLivery listed = _listed.FirstOrDefault(m => Same(m.Name, _infoLivery) && Same(m.Type, type));
            LiveryLicenseEntry entry = null;

            if (_infoChoice != null)
            {
                string folder = Path.GetFileName(Path.GetDirectoryName(_infoChoice.Path));
                string savedGames = Path.Combine((ParamConf.PATH_SavedGames_DCS ?? "").Trim().Trim('"').TrimEnd('\\', '/'), "Liveries");
                string origin = _infoChoice.Path.StartsWith(savedGames, StringComparison.OrdinalIgnoreCase) ? "Saved Games" : "Mods";

                entry = LiveryLicenses.GetOrScan(_licenses, folder, _infoChoice.Name, _infoChoice.Path, origin);
            }
            else
            {
                // absente d'ici : meme ordre de recherche que Export Check
                var folders = new List<string>();
                if (listed != null && LiveryDownloads.IsSimpleName(listed.Folder))
                    folders.Add(listed.Folder);
                folders.Add(type);

                CampaignLuaData lua = _campaignContext?.LuaData ?? CampaignLuaData.Current;
                string module;
                if (lua?.FolderModName != null && lua.FolderModName.TryGetValue(type, out module))
                    folders.Add(module);

                foreach (string folder in folders)
                    if (_licenses.TryGetValue(LiveryLicenses.MakeKey(folder, _infoLivery), out entry))
                        break;

                if (entry == null)
                    entry = new LiveryLicenseEntry { Folder = folders[0], Livery = _infoLivery };
            }

            _autoAuthor = listed != null && listed.Author.Trim() != "" ? listed.Author.Trim() : (entry.DetectedAuthor ?? "");
            _autoLink = listed != null && listed.Link.Trim() != "" ? listed.Link.Trim()
                      : (entry.DetectedLinks ?? "").Split(';')[0].Trim();

            return entry;
        }

        private static bool Same(string a, string b)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        // Gris = trouve tout seul, noir = saisi
        private static void SetFound(TextBox box, string text, bool typed)
        {
            box.ReadOnly = false;
            box.BackColor = SystemColors.Window;
            box.Text = text;
            box.ForeColor = typed ? SystemColors.WindowText : SystemColors.GrayText;
        }

        private static string ToLines(string links)
        {
            return string.Join("\r\n", (links ?? "").Split(';').Select(l => l.Trim()).Where(l => l != ""));
        }

        private static string FromLines(string text)
        {
            return string.Join(" ; ", (text ?? "").Split(new[] { '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim()).Where(l => l != ""));
        }

        // N'ecrit que ce que l'utilisateur a change
        private void SaveLiveryInfo()
        {
            if (_infoLoading || _infoEntry == null)
                return;

            LiveryLicenseEntry e = _infoEntry;

            string rights = _infoRights.SelectedItem?.ToString() == AutoRights ? "" : (_infoRights.SelectedItem?.ToString() ?? "");
            string author = _infoAuthor.Text.Trim();
            string link = FromLines(_infoLinks.Text);
            string notes = _infoNotes.Text.Trim();
            bool inMod = _infoInMod.Checked;

            // vide ou identique a la valeur trouvee : rien de saisi
            if (author == _autoAuthor && e.Author.Trim() == "")
                author = "";
            if (link == FromLines(_autoLink) && e.Link.Trim() == "")
                link = "";

            bool rightsChanged = rights != e.UserStatus;
            bool authorChanged = author != e.Author.Trim();
            bool linkChanged = link != FromLines(e.Link);
            bool notesChanged = notes != (e.Notes ?? "").Trim();
            bool inModChanged = inMod != e.IsInMod;

            if (!rightsChanged && !authorChanged && !linkChanged && !notesChanged && !inModChanged)
                return;

            LiveryLicenseEntry updated = LiveryLicenses.Update(e, x =>
            {
                if (rightsChanged) x.UserStatus = rights;
                if (authorChanged) x.Author = author;
                if (linkChanged) x.Link = link;
                if (notesChanged) x.Notes = notes;
                if (inModChanged) x.SetInMod(inMod);
            });

            if (updated == null)
            {
                _infoEntry = null;      // une seule fois le message
                MessageBox.Show("The file could not be saved:\r\n" + LiveryLicenses.FilePath, "Livery");
                return;
            }

            _infoEntry = updated;
            _licenses[updated.Key] = updated;
            _infoChanged = true;

            // champ vide : la liste de la campagne ne doit pas remettre l'ancienne valeur
            bool noLink = linkChanged && link == "";
            bool noAuthor = authorChanged && author == "";

            if (noLink || noAuthor)
            {
                CampaignExporter.ForgetListed(updated.Key, noLink, noAuthor);

                foreach (MissingLivery m in _listed.Where(m => Same(m.Name, _infoLivery) && Same(m.Type, EditedSquad.Type)))
                {
                    if (noLink) m.Link = "";
                    if (noAuthor) m.Author = "";
                }
            }
        }

        private void OpenLiveryFolder()
        {
            if (_infoChoice == null)
                return;

            try
            {
                if (File.Exists(_infoChoice.Path))
                    Process.Start("explorer.exe", "/select,\"" + _infoChoice.Path + "\"");
                else
                    Process.Start(new ProcessStartInfo { FileName = _infoChoice.Path, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | OpenLiveryFolder : " + ex.Message);
            }
        }

        // ---------------------------------------------------------------
        //  Copie, recherche, dessin, infobulle
        // ---------------------------------------------------------------

        // Clic droit (Copy name / Search on the web) et Ctrl+C sur une liste
        private void BuildLiveryMenu(ListBox list)
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Copy name", null, (s, e) => CopyText(list.SelectedItem?.ToString()));
            menu.Items.Add("Search on the web", null, (s, e) => SearchLiveryOnWeb(list.SelectedItem?.ToString()));
            menu.Opening += (s, e) => { if (list.SelectedItem == null) e.Cancel = true; };

            list.ContextMenuStrip = menu;
            Disposed += (s, e) => menu.Dispose();

            // Le clic droit selectionne d'abord la ligne sous la souris
            list.MouseDown += (s, e) =>
            {
                int index = list.IndexFromPoint(e.Location);
                if (e.Button == MouseButtons.Right && index >= 0)
                {
                    list.ClearSelected();
                    list.SetSelected(index, true);
                }
            };

            list.KeyDown += (s, e) =>
            {
                if (e.Control && e.KeyCode == Keys.C)
                {
                    CopyText(string.Join("\r\n", list.SelectedItems.Cast<string>()));
                    e.Handled = true;
                }
            };
        }

        private void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | CopyText : presse-papiers indisponible : " + ex.Message);
            }
        }

        private void SearchLiveryOnWeb(string name)
        {
            if (string.IsNullOrEmpty(name))
                return;

            string url = "https://www.google.com/search?q=" + Uri.EscapeDataString("DCS livery " + EditedSquad.Type + " " + name);

            try
            {
                Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | SearchLiveryOnWeb : " + ex.Message);
            }
        }

        // Dessin d'une ligne des deux listes : noir = officielle, bleu + "(custom)" = Saved Games,
        // orange + "(not found)" = introuvable. Le nom enregistre dans le squad ne change pas.
        private void ListBoxLivery_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;

            ListBox list = (ListBox)sender;
            string name = list.Items[e.Index]?.ToString() ?? "";
            LiveryChoice choice = FindLiveryChoice(name);

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            e.DrawBackground();

            Color color = e.ForeColor;
            string text = name;

            if (choice == null)
            {
                text = name + " (not found)";
                if (!selected)
                    color = LiveryColorMissing;
            }
            else if (!choice.Official)
            {
                text = name + " (custom)";
                if (!selected)
                    color = LiveryColorCustom;
            }

            TextRenderer.DrawText(e.Graphics, text, e.Font, e.Bounds, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            e.DrawFocusRectangle();
        }

        // Infobulle des listes : chemin complet, ou quoi faire si la livree est introuvable
        private void ListBoxLivery_MouseMove(object sender, MouseEventArgs e)
        {
            var list = (ListBox)sender;
            int index = list.IndexFromPoint(e.Location);

            if (index == _liveryListHoverIndex)
                return;

            _liveryListHoverIndex = index;

            if (index < 0)
            {
                _liveryToolTip.SetToolTip(list, "");
                return;
            }

            string name = list.Items[index]?.ToString() ?? "";
            LiveryChoice choice = FindLiveryChoice(name);

            _liveryToolTip.SetToolTip(list, choice == null
                ? name + "\nNot found on this PC. The name is kept.\nInstall the livery or remove it."
                : LiveryTip(choice));
        }
    }
}
