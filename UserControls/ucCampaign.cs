using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Update;
using DCE_Manager.Utils;

namespace DCE_Manager.UserControls
{
    public partial class ucCampaign : UserControl
    {
        public DataGridView DataGridViewBlue => dataGridViewBlue;

        public DataGridView DataGridViewRed => dataGridViewRed;

        // Choix Init / Active fait par l'utilisateur, campagne par campagne, pendant cette session seulement.
        // true = Init, false = Active. Rien n'est écrit sur disque : à la fermeture de DCE_Manager, tout est oublié.
        private readonly Dictionary<string, bool> _oobChoice = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        public ucCampaign()
        {
            InitializeComponent();

            BuildWargameTab();
            BuildMapTab();
            BuildTimeTab();

            CampaignTab.Selected += CampaignTab_Selected;

            BuildExportTab();
            RefreshBugsTab();               // onglet Bugs caché dès le départ en mode joueur

            // CheckedChanged part sur les DEUX radios à chaque changement :
            // celui qui se décoche ET celui qui se coche. Sans le filtre ci-dessous,
            // Main_Form recevait donc systématiquement deux appels au lieu d'un.
            radioButton_INIT_CAMP.CheckedChanged += (s, e) =>
            {
                if (!radioButton_INIT_CAMP.Checked)
                    return;

                Main_Form.Instance?.radioButton_OOB_INIT_CheckedChanged(s, e);
            };

            radioButton_ACTIVE_CAMP.CheckedChanged += (s, e) =>
            {
                if (!radioButton_ACTIVE_CAMP.Checked)
                    return;

                Main_Form.Instance?.radioButton_OOB_ACTIVE_CheckedChanged(s, e);
            };

            // Click ne part que sur une action de l'utilisateur (souris ou clavier), jamais sur un
            // ".Checked = true" fait par le code. C'est ce qui permet de savoir que c'est bien lui qui a choisi.
            radioButton_INIT_CAMP.Click += (s, e) => RememberOobChoice();
            radioButton_ACTIVE_CAMP.Click += (s, e) => RememberOobChoice();
        }

        private void CampaignTab_Selected(object sender, TabControlEventArgs e)
        {
            Main_Form.Instance.CampaignGridLeft.UpdateCampaignButtonsVisibility();

            // Init/Active, Save et Reset ne servent à rien dans les onglets Wargame, Map et Time jump (ils ont leurs propres commandes)
            bool ownCommands = CampaignTab.SelectedTab == tabPage_wargame || CampaignTab.SelectedTab == _mapTab || CampaignTab.SelectedTab == _timeTab;
            panel_but_monitoring_campaign.Visible = !ownCommands;

            // Les dates sont relues à chaque ouverture de l'onglet : elles changent après une mission ou un saut
            if (CampaignTab.SelectedTab == _timeTab)
                RefreshTimeTab();
        }


        //les RadioButtons
        public bool IsOobInit
        {
            get { return radioButton_INIT_CAMP.Checked; }
        }

        public bool IsOobActive
        {
            get { return radioButton_ACTIVE_CAMP.Checked; }
        }


        //Puis : les boutons

        // Une seule méthode pour choisir la version affichée.
        // Pourquoi : deux setters indépendants permettaient de mettre les deux radios
        //            à true (ou à false) et de se retrouver dans un état impossible.
        public void SetOobMode(bool init)
        {
            if (init)
                radioButton_INIT_CAMP.Checked = true;
            else
                radioButton_ACTIVE_CAMP.Checked = true;
        }

        // Conservées pour ne pas casser les appels existants.
        public void SetOobInitMode(bool init)
        {
            SetOobMode(init);
        }

        public void SetOobActiveMode(bool active)
        {
            SetOobMode(!active);
        }

        // Mémorise le choix de l'utilisateur pour la campagne affichée (appelée seulement sur un vrai clic).
        private void RememberOobChoice()
        {
            string name = ParamCampaignSelected.NameCampaign;

            if (string.IsNullOrEmpty(name))
                return;

            _oobChoice[name] = radioButton_INIT_CAMP.Checked;
        }

        // Appelée quand on ouvre une campagne : remet le choix que l'utilisateur a fait pour elle pendant
        // cette session ; sinon le défaut (0 mission jouée = Init, une ou plusieurs = Active).
        // Les autres campagnes ne sont pas concernées : chacune a son propre choix.
        public void ApplyOobMode(string campaignName, int nbMissions)
        {
            bool init;

            if (string.IsNullOrEmpty(campaignName) || !_oobChoice.TryGetValue(campaignName, out init))
                init = nbMissions <= 0;

            SetOobMode(init);
        }

        // Les radios ne servent que dans les onglets OOB et Targets : ailleurs ils sont grisés, mais ils gardent leur valeur.
        public void EnableOobRadios(bool enabled)
        {
            radioButton_INIT_CAMP.Enabled = enabled;
            radioButton_ACTIVE_CAMP.Enabled = enabled;
        }

        public void EnableSaveButton(bool enabled)
        {
            buttonSaveChgtCampaign.Enabled = enabled;
        }

        public void EnableResetButton(bool enabled)
        {
            buttonResetBackup.Enabled = enabled;
        }

        //Ensuite : CampaignTab
        public void SelectMissionTab()
        {
            CampaignTab.SelectedIndex = 0;
        }

        public void SelectBlueTab()
        {
            CampaignTab.SelectedIndex = 1;
        }

        public void SelectRedTab()
        {
            CampaignTab.SelectedIndex = 2;
        }
        public int SelectedTabIndex
        {
            get { return CampaignTab.SelectedIndex; }
        }
        public bool IsOobTabSelected
        {
            get
            {
                return CampaignTab.SelectedTab == tabPage14 ||
                       CampaignTab.SelectedTab == tabPage15 ||
                       CampaignTab.SelectedTab == tabPageTargetsBlue ||
                       CampaignTab.SelectedTab == tabPageTargetsRed;
            }
        }

        //Label
        public void ShowCampaignName(bool visible)
        {
            label_Right_Campaign_Name.Visible = visible;
        }

        private void buttonSaveChgtCampaign_Click(object sender, EventArgs e)
        {
            Main_Form.Instance.CampaignGridLeft.CurrentCampaignEdit?.buttonSaveChgtCampaign_Click(sender, e);
        }

        private void buttonResetBackup_Click(object sender, EventArgs e)
        {
            Main_Form.Instance.CampaignGridLeft.CurrentCampaignEdit?.buttonResetBackup_Click(sender, e);
        }

        // =====================================================================
        //  ONGLET WARGAME
        //  - visible seulement si la campagne a un wargame (voir CampaignHasWargame)
        //  - joueur : carte en lecture seule + dernier rapport + légende
        //  - campaignMaker : en plus Init/Active, bouton "Edit wargame..." et liste de contrôle
        // =====================================================================

        private string _wgCampaign = "";
        private Image _wgImage;
        private ucWargameMapView _wgMap;
        private TextBox _wgReport;
        private Label _wgChecklist;
        private Button _wgEditButton;
        private RadioButton _wgRadioInit;
        private RadioButton _wgRadioActive;
        private bool _wgLoading;

        // Un wargame existe quand ses zones ont été créées (Init/Wargame/DCE_Generated/wargame_zones_init.lua).
        // Ce n'est pas camp.wargame_config : celle-ci est recopiée de la référence dans TOUTES les campagnes.
        public static bool CampaignHasWargame(string campaignName)
        {
            if (string.IsNullOrEmpty(campaignName))
                return false;

            return File.Exists(WargameZoneRepository.GetInitLuaPath(campaignName));
        }

        private void BuildWargameTab()
        {
            _wgEditButton = new Button { Text = "Edit wargame...", Left = 8, Top = 8, Width = 150, Height = 30, Visible = false };
            _wgEditButton.Click += (s, e) => EditWargame();

            _wgRadioInit = new RadioButton { Text = "Init", Left = 172, Top = 13, AutoSize = true, Checked = true, Visible = false };
            _wgRadioActive = new RadioButton { Text = "Active", Left = 232, Top = 13, AutoSize = true, Visible = false };
            _wgRadioInit.CheckedChanged += (s, e) => { if (_wgRadioInit.Checked) LoadWargameView(); };
            _wgRadioActive.CheckedChanged += (s, e) => { if (_wgRadioActive.Checked) LoadWargameView(); };

            _wgChecklist = new Label { Left = 310, Top = 15, AutoSize = true, Visible = false };

            var top = new Panel { Dock = DockStyle.Top, Height = 46 };
            top.Controls.Add(_wgEditButton);
            top.Controls.Add(_wgRadioInit);
            top.Controls.Add(_wgRadioActive);
            top.Controls.Add(_wgChecklist);

            _wgMap = new ucWargameMapView { ReadOnly = true, ShowAxes = false, ShowMissionUnits = false };
            var mapPanel = new NoAutoScrollPanel { Dock = DockStyle.Fill, AutoScroll = true };
            mapPanel.Controls.Add(_wgMap);

            var legend = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 34,
                Padding = new Padding(6, 4, 6, 0),
                Text = "Colored zones show who holds the ground. The report below tells what happened at the last turn."
            };

            _wgReport = new TextBox
            {
                Dock = DockStyle.Bottom,
                Height = 150,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 9f),
                BackColor = Color.White
            };

            // Ordre d'ajout : d'abord le Fill, ensuite Bottom puis Top
            tabPage_wargame.Controls.Add(mapPanel);
            tabPage_wargame.Controls.Add(_wgReport);
            tabPage_wargame.Controls.Add(legend);
            tabPage_wargame.Controls.Add(top);

            // Cachée par défaut : RefreshWargameTab la montre si la campagne a un wargame
            CampaignTab.TabPages.Remove(tabPage_wargame);
        }

        // Appelée à chaque changement de campagne affichée (campaignName vide = aucune campagne)
        // et quand le niveau d'utilisateur change.
        // Rafraîchit l'onglet Wargame, puis l'onglet Map, puis l'onglet Time jump (dans cet ordre : Map puis Time jump restent les derniers).
        public void RefreshWargameTab(string campaignName)
        {
            RefreshWargameTabOnly(campaignName);
            RefreshMapTab(campaignName);
            RefreshTimeTabVisibility(campaignName);
            RefreshExportTab(campaignName);
            RefreshBugsTab();
        }

        // Onglet Bugs : seulement pour le campaign maker, à sa place juste après Scoreboard
        private void RefreshBugsTab()
        {
            bool maker = ParamConf.UserLevel == UserLevel.CampaignMaker;
            bool shown = CampaignTab.TabPages.Contains(tabPage12);

            if (maker && !shown)
            {
                IntPtr handle = CampaignTab.Handle;     // sans "handle", Windows ignore Insert sans rien dire
                CampaignTab.TabPages.Insert(CampaignTab.TabPages.IndexOf(tabPage11) + 1, tabPage12);
            }
            else if (!maker && shown)
            {
                if (CampaignTab.SelectedTab == tabPage12)
                    CampaignTab.SelectedIndex = 0;

                CampaignTab.TabPages.Remove(tabPage12);
            }
        }

        private void RefreshWargameTabOnly(string campaignName)
        {
            _wgCampaign = campaignName ?? "";

            if (!CampaignHasWargame(_wgCampaign))
            {
                CampaignTab.TabPages.Remove(tabPage_wargame);
                return;
            }

            if (!CampaignTab.TabPages.Contains(tabPage_wargame))
                CampaignTab.TabPages.Add(tabPage_wargame);

            bool maker = ParamConf.UserLevel == UserLevel.CampaignMaker;
            _wgEditButton.Visible = maker;
            _wgRadioInit.Visible = maker;
            _wgRadioActive.Visible = maker;
            _wgChecklist.Visible = maker;

            // Joueur : l'état en cours s'il existe, sinon le départ. CampaignMaker : il choisit.
            _wgLoading = true;
            bool hasActive = File.Exists(WargameZoneRepository.GetActiveWargameZonesPath(_wgCampaign));
            if (!maker)
            {
                _wgRadioActive.Checked = hasActive;
                _wgRadioInit.Checked = !hasActive;
            }
            _wgLoading = false;

            LoadWargameView();
        }

        private void LoadWargameView()
        {
            if (_wgLoading || string.IsNullOrEmpty(_wgCampaign) || !CampaignHasWargame(_wgCampaign))
                return;

            try
            {
                string folder = WargameZoneRepository.GetCampaignFolder(_wgCampaign);
                bool showActive = _wgRadioActive.Checked;

                List<WargameZoneData> zones = WargameZoneRepository.LoadOrGenerateInit(_wgCampaign);
                List<WargameAxis> axes = WargameZoneRepository.State.Axes;
                WargameMapCalibration calibration = WargameMapCalibration.Load(WargameZoneRepository.GetCalibrationPath(_wgCampaign));

                // La liste de contrôle porte sur le départ (Init), donc AVANT d'appliquer l'état Active
                if (ParamConf.UserLevel == UserLevel.CampaignMaker)
                    _wgChecklist.Text = BuildChecklist(zones, axes, calibration);

                if (showActive)
                {
                    string activePath = WargameZoneRepository.GetActiveWargameZonesPath(_wgCampaign);
                    if (File.Exists(activePath))
                        new WargameZoneActiveLoader().ApplyActiveState(activePath, zones);
                }

                string targetlistPath = showActive
                    ? Path.Combine(folder, "Active", "targetlist.lua")
                    : Path.Combine(folder, "Init", "targetlist_init.lua");

                List<WargameObjective> objectives = File.Exists(targetlistPath)
                    ? new Parser_WargameObjectives().Load(targetlistPath)
                    : new List<WargameObjective>();

                // Image copiée en mémoire : le fichier ne reste pas verrouillé
                Image newImage = null;
                string imagePath = WargameZoneRepository.GetMapImagePath(_wgCampaign);
                if (File.Exists(imagePath))
                {
                    using (var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (var tmp = Image.FromStream(fs))
                        newImage = new Bitmap(tmp);
                }

                _wgMap.LoadMap(newImage, calibration, zones);
                _wgMap.SetObjectives(objectives);
                _wgMap.SetAxes(axes);

                _wgImage?.Dispose();
                _wgImage = newImage;

                string reportPath = Path.Combine(folder, "Active", "wargame_report.txt");
                _wgReport.Text = File.Exists(reportPath)
                    ? File.ReadAllText(reportPath).Replace("\r\n", "\n").Replace("\n", "\r\n")
                    : "No wargame report yet. It appears after the first debriefing.";
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LoadWargameView('" + _wgCampaign + "') a échoué : " + ex.Message);
                _wgReport.Text = "The wargame could not be displayed: " + ex.Message;
            }
        }

        // "Zones ✓  Map ✓  Camps ✗ ..." : ce qu'il reste à faire avant de livrer la campagne
        private static string BuildChecklist(List<WargameZoneData> zones, List<WargameAxis> axes, WargameMapCalibration calibration)
        {
            List<WargameZoneData> map = zones.Where(z => !WargameEngineCombat.IsReserveZone(z)).ToList();

            bool zonesOk = map.Count > 0;
            bool mapOk = calibration != null && calibration.IsCalibrated;
            bool campsOk = map.Count > 0 && map.All(z => z.Control == WargameSide.Blue || z.Control == WargameSide.Red);
            bool forcesOk = zones.Any(z => z.Control == WargameSide.Blue && z.Formations.Count > 0)
                         && zones.Any(z => z.Control == WargameSide.Red && z.Formations.Count > 0);
            bool axesOk = axes != null && axes.Count > 0 && axes.All(a => a.IsValid);

            Func<bool, string> mark = ok => ok ? "✓" : "✗";

            return "Zones " + mark(zonesOk) + "   Map " + mark(mapOk) + "   Camps " + mark(campsOk)
                 + "   Forces " + mark(forcesOk) + "   Axes " + mark(axesOk);
        }

        private void EditWargame()
        {
            if (string.IsNullOrEmpty(_wgCampaign))
                return;

            using (var form = new WargameEditor_Form(_wgCampaign))
            {
                form.ShowDialog(FindForm());
            }

            RefreshWargameTab(_wgCampaign);
        }

        // =====================================================================
        //  ONGLET MAPS
        //  - visible dès qu'une campagne est affichée ; toujours juste avant l'onglet Time jump (qui est le dernier)
        //  - quatre boutons : Wargame (éditeur, campaign maker), Map (bases + squadrons), Mission (mission en cours),
        //    Debriefing (carte des événements d'une mission passée : on choisit la mission dans une liste)
        // =====================================================================

        private TabPage _mapTab;
        private string _mapCampaign = "";
        private Button _mapWargameButton;
        private Label _mapWargameHelp;
        private Button _mapDebriefButton;
        private readonly ToolTip _mapTip = new ToolTip { AutoPopDelay = 15000 };

        private void BuildMapTab()
        {
            _mapTab = new TabPage("Maps") { UseVisualStyleBackColor = true };

            _mapWargameButton = new Button { Text = "Wargame...", Left = 8, Top = 8, Width = 150, Height = 30 };
            _mapWargameButton.Click += (s, e) => { _wgCampaign = _mapCampaign; EditWargame(); };
            _mapWargameHelp = MakeMapHelp(8, "Opens the wargame editor: zones, forces, axes, combat preview. (Campaign maker only.)");

            var mapButton = new Button { Text = "MAP Campaign", Left = 8, Top = 98, Width = 150, Height = 30 };
            mapButton.Click += (s, e) => OpenMap(false);

            var missionButton = new Button { Text = "MAP Briefing", Left = 8, Top = 188, Width = 150, Height = 30 };
            missionButton.Click += (s, e) => OpenMap(true);

            _mapDebriefButton = new Button { Text = "MAP Debriefing", Left = 8, Top = 278, Width = 150, Height = 30 };
            _mapDebriefButton.Click += (s, e) => ShowDebriefMenu();
            _mapTip.SetToolTip(_mapDebriefButton, "DEBRIEFING MAP\nShows the events of a past mission (kills, ejections, bomb impacts) on the map.\nYou choose the mission in a list: one file is kept for each debriefing.");

            _mapTab.Controls.Add(_mapWargameButton);
            _mapTab.Controls.Add(_mapWargameHelp);
            _mapTab.Controls.Add(mapButton);
            _mapTab.Controls.Add(MakeMapHelp(98, "Every airbase of the map, with the squadrons based on it. Click a base to see its squadrons."));
            _mapTab.Controls.Add(missionButton);
            _mapTab.Controls.Add(MakeMapHelp(188, "The mission in progress: players' flight plans with their waypoints, and the range of the SAM sites that are not hidden."));
            _mapTab.Controls.Add(_mapDebriefButton);
            _mapTab.Controls.Add(MakeMapHelp(278, "The events of a past mission: aircraft lost, vehicles, buildings, ejections, bomb impacts. You choose the mission in a list."));
        }

        private static Label MakeMapHelp(int buttonTop, string text)
        {
            return new Label
            {
                Left = 8,
                Top = buttonTop + 38,
                AutoSize = true,
                MaximumSize = new Size(620, 0),
                Text = text
            };
        }

        // Appelée par RefreshWargameTab : affiche ou cache l'onglet Map selon la campagne
        private void RefreshMapTab(string campaignName)
        {
            _mapCampaign = campaignName ?? "";

            if (string.IsNullOrEmpty(_mapCampaign))
            {
                CampaignTab.TabPages.Remove(_mapTab);
                return;
            }

            // Le bouton Wargame : seulement pour le campaign maker, et si la campagne a un wargame
            bool wargame = ParamConf.UserLevel == UserLevel.CampaignMaker && CampaignHasWargame(_mapCampaign);
            _mapWargameButton.Visible = wargame;
            _mapWargameHelp.Visible = wargame;

            if (!CampaignTab.TabPages.Contains(_mapTab))
            {
                CampaignTab.TabPages.Add(_mapTab);
            }
            else
            {
                // Bonne place de Maps : dernière, ou avant-dernière quand l'onglet Time jump est là (lui reste le dernier)
                int mapPlace = CampaignTab.TabPages.Count - (CampaignTab.TabPages.Contains(_timeTab) ? 2 : 1);

                if (CampaignTab.TabPages.IndexOf(_mapTab) != mapPlace && CampaignTab.SelectedTab != _mapTab)
                {
                    // Remis en place (l'onglet Wargame peut être apparu après lui)
                    CampaignTab.TabPages.Remove(_mapTab);
                    CampaignTab.TabPages.Add(_mapTab);
                }
            }
        }

        private void OpenMap(bool missionMode)
        {
            if (string.IsNullOrEmpty(_mapCampaign))
                return;

            try
            {
                using (var form = new Map_UI_Form(_mapCampaign, missionMode))
                {
                    form.ShowDialog(FindForm());
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OpenMap('" + _mapCampaign + "') a échoué : " + ex);
                MessageBox.Show("The map could not be opened: " + ex.Message, "Map");
            }
        }

        // ---- Debriefing : les fichiers "DebriefEvents <n>.lua" de la campagne (un par mission, écrits par DEBRIEF_ExportMap.lua) ----
        // Rangement actuel : Debriefing\Mission_NN\DebriefEvents <n>.lua. Ancien rangement (à plat) : Debriefing\DebriefEvents <n>.lua, gardé en repli.

        private static readonly Regex RxDebriefFile = new Regex(@"^DebriefEvents (\d+)\.lua$", RegexOptions.IgnoreCase);

        // Seuls les dossiers Mission_NN sont parcourus : les autres sous-dossiers (mission_02_a_prepa, ...) sont manuels et ignorés
        private static readonly Regex RxMissionFolder = new Regex(@"^Mission_\d+$", RegexOptions.IgnoreCase);

        // Renvoie (numéro de mission, chemin complet), la mission la plus récente en premier
        private static List<KeyValuePair<int, string>> ListDebriefFiles(string campaignName)
        {
            var byNumber = new Dictionary<int, string>();

            try
            {
                string dir = Path.Combine(WargameZoneRepository.GetCampaignFolder(campaignName), "Debriefing");
                if (Directory.Exists(dir))
                {
                    // 1. Rangement actuel : un dossier Mission_NN par mission
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        if (!RxMissionFolder.IsMatch(Path.GetFileName(sub)))
                            continue;

                        AddDebriefFiles(sub, byNumber);
                    }

                    // 2. Repli : ancien rangement à plat (une mission déjà trouvée dans un dossier n'est pas remplacée)
                    AddDebriefFiles(dir, byNumber);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("ListDebriefFiles('" + campaignName + "') a échoué : " + ex.Message);
            }

            var result = new List<KeyValuePair<int, string>>(byNumber);
            result.Sort((a, b) => b.Key.CompareTo(a.Key));
            return result;
        }

        // Ajoute les "DebriefEvents <n>.lua" de CE dossier (sans descendre plus bas), sauf les numéros déjà connus
        private static void AddDebriefFiles(string folder, Dictionary<int, string> byNumber)
        {
            foreach (string path in Directory.GetFiles(folder, "DebriefEvents *.lua"))
            {
                Match m = RxDebriefFile.Match(Path.GetFileName(path));
                int n;
                if (m.Success && int.TryParse(m.Groups[1].Value, out n) && !byNumber.ContainsKey(n))
                    byNumber[n] = path;
            }
        }

        // Bouton "Debriefing..." : petit menu sous le bouton, une ligne par mission trouvée
        private void ShowDebriefMenu()
        {
            if (string.IsNullOrEmpty(_mapCampaign))
                return;

            List<KeyValuePair<int, string>> files = ListDebriefFiles(_mapCampaign);
            if (files.Count == 0)
            {
                MessageBox.Show("No debriefing map saved yet for this campaign.\r\n\r\nOne file is written at each mission debriefing.", "Debriefing");
                return;
            }

            var menu = new ContextMenuStrip { ShowImageMargin = false };

            for (int i = 0; i < files.Count; i++)
            {
                string path = files[i].Value;
                string text = "Mission " + files[i].Key + "     " + File.GetLastWriteTime(path).ToString("yyyy-MM-dd  HH:mm") + (i == 0 ? "     (latest)" : "");

                var item = new ToolStripMenuItem(text);
                item.Click += (s, e) => OpenDebrief(path);
                menu.Items.Add(item);
            }

            menu.Closed += (s, e) => BeginInvoke(new Action(menu.Dispose));
            menu.Show(_mapDebriefButton, new Point(0, _mapDebriefButton.Height));
        }

        private void OpenDebrief(string eventsFile)
        {
            try
            {
                using (var form = new Map_Events_Form(_mapCampaign, eventsFile, false))
                {
                    form.ShowDialog(FindForm());
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OpenDebrief('" + eventsFile + "') a échoué : " + ex);
                MessageBox.Show("The debriefing map could not be opened: " + ex.Message, "Debriefing");
            }
        }
        // =====================================================================
        //  ONGLET TIME JUMP
        //  - toujours le dernier onglet, juste après Maps (voir RefreshMapTab)
        //  - visible pour TOUS (joueur comme campaign maker) dès qu'une campagne est affichée : date actuelle,
        //    choix libre d'une date, et les dates attendues par les triggers (Return.DatePassed) avec leur bouton ⏭
        //  - un saut = case "Apply this date to next mission" de la Config (Init\conf_mod.lua) + SkipMission (voir DoTimeJump)
        //  - les dates sont relues à chaque ouverture de l'onglet (voir CampaignTab_Selected)
        // =====================================================================

        private TabPage _timeTab;
        private TimeJump_View _timeView;
        private string _timeCampaign = "";

        private void BuildTimeTab()
        {
            _timeTab = new TabPage("Time jump")
            {
                BackColor = SystemColors.Control,
                UseVisualStyleBackColor = false,
                ToolTipText = "Move the campaign forward in time: choose a date, then make the next mission."
            };

            _timeView = new TimeJump_View { Dock = DockStyle.Fill };
            _timeView.JumpRequested += date => DoTimeJump(date);
            _timeTab.Controls.Add(_timeView);

            CampaignTab.ShowToolTips = true;
        }

        // Appelée par RefreshWargameTab, APRES l'onglet Map : affiche ou cache l'onglet, et le garde en dernière position
        private void RefreshTimeTabVisibility(string campaignName)
        {
            _timeCampaign = campaignName ?? "";

            if (string.IsNullOrEmpty(_timeCampaign))
            {
                CampaignTab.TabPages.Remove(_timeTab);
                return;
            }

            if (!CampaignTab.TabPages.Contains(_timeTab))
            {
                CampaignTab.TabPages.Add(_timeTab);
            }
            else if (CampaignTab.TabPages.IndexOf(_timeTab) != CampaignTab.TabPages.Count - 1 && CampaignTab.SelectedTab != _timeTab)
            {
                CampaignTab.TabPages.Remove(_timeTab);
                CampaignTab.TabPages.Add(_timeTab);
            }

            // Une autre campagne vient d'être choisie (ou le niveau a changé) alors que l'onglet est ouvert : on le remet à jour
            if (CampaignTab.SelectedTab == _timeTab)
                RefreshTimeTab();
        }

        private void RefreshTimeTab()
        {
            if (string.IsNullOrEmpty(_timeCampaign))
                return;

            // Les dates des triggers sont montrées à TOUT LE MONDE (joueur comme campaign maker) :
            // décision voulue, ne pas remettre de filtre sur le niveau d'utilisateur ici.
            try
            {
                DateTime current;
                bool hasCurrent = TimeJump_Data.ReadCurrentDate(_timeCampaign, out current);

                string error = null;
                List<TimeJump_Milestone> items = TimeJump_Data.ReadMilestones(_timeCampaign, out error);

                _timeView.SetData(hasCurrent, current, true, items, error);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RefreshTimeTab('" + _timeCampaign + "') a échoué : " + ex);
                _timeView.SetData(false, DateTime.MinValue, true, new List<TimeJump_Milestone>(), ex.Message);
            }
        }

        // Le saut : avertissement -> sauvegarde de Active -> date dans Init\conf_mod.lua (setDateInNextMission = true)
        // -> même chemin que le ⏭ de la grille (pertes wargame, nouvelles formations, SkipMission.bat dans la fenêtre ScriptsMod)
        // -> setDateInNextMission remis à false (BAT_SkipMission ne le fait qu'en mémoire), que la mission ait été générée ou non.
        private async void DoTimeJump(DateTime target)
        {
            string name = _timeCampaign;

            if (string.IsNullOrEmpty(name))
                return;

            DateTime current;
            if (!TimeJump_Data.ReadCurrentDate(name, out current))
            {
                MessageBox.Show("The campaign date could not be read, so no jump is possible.", "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (target.Date <= current.Date)
            {
                MessageBox.Show("Choose a date after " + current.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture) + ".\r\n\r\nYou cannot go back in time.",
                    "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            string folder = Path.Combine(ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\", name);

            if (!File.Exists(Path.Combine(folder, "SkipMission.bat")))
            {
                MessageBox.Show("SkipMission.bat was not found in the campaign folder:\r\n" + folder, "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            int days = (target.Date - current.Date).Days;
            string from = current.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
            string to = target.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);

            DialogResult answer = MessageBox.Show(
                "Jump from " + from + " to " + to + " (" + days + (days == 1 ? " day" : " days") + " later)?\r\n\r\n"
                + "The campaign date changes, then the next mission is made (like Skip mission).\r\n"
                + "The triggers are checked with the new date. The time of day does not change.\r\n\r\n"
                + "You cannot go back: all dates before " + to + " will be closed.\r\n"
                + "A copy of the Active folder is saved first, in Active_Backups.\r\n\r\n"
                + "Close DCS before you continue.",
                "Time jump - " + name, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);

            if (answer != DialogResult.Yes)
                return;

            // 1. Sauvegarde : si elle échoue, on ne touche à rien
            try
            {
                string backup = WargamePreviewExport.BackupActive(name, "TimeJump_" + target.ToString("yyyyMMdd"));
                FormUtils.LogRegister("TimeJump | '" + name + "' Active backup : " + backup);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("TimeJump | '" + name + "' backup failed : " + ex);
                MessageBox.Show("The Active folder could not be saved, so nothing was changed:\r\n" + ex.Message, "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // 2. La date dans Init\conf_mod.lua (même chose que la case "Apply this date to next mission" de la Config)
            string report = WargamePreviewExport.WriteConfModDate(folder, target);
            FormUtils.LogRegister("TimeJump | '" + name + "' " + current.ToString("yyyy-MM-dd") + " -> " + target.ToString("yyyy-MM-dd") + " : " + report);

            if (report.IndexOf("set to", StringComparison.Ordinal) < 0)
            {
                MessageBox.Show("The new date could not be written in Init\\conf_mod.lua, so no jump was made:\r\n" + report, "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // 3. Même chemin que le ⏭ de la grille des campagnes
            try
            {
                WargameEngineLosses.ProcessBeforeMission(name);
                Saver_TargetList_Wargame.WriteNewActiveFormations(name);
                await Main_Form.Instance.CampaignGridLeft.RunScriptsModInteractiveAsync(name, folder, "SkipMission.bat");
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("TimeJump | '" + name + "' SkipMission failed : " + ex);
                MessageBox.Show("The mission could not be made: " + ex.Message, "Time jump", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                // 4. Toujours : la case est décochée, sinon le Skip suivant reviendrait à cette date
                TimeJump_Data.ClearDateFlag(folder);
            }

            // La grille a été rechargée par RunScriptsModInteractiveAsync ; on relit la date (si la campagne affichée est toujours la même)
            if (name == _timeCampaign)
                RefreshTimeTab();
        }
    }
}
