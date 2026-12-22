using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // 1. On implémente IDisposable
    public class Campaign_Edit_Grid_Right : IDisposable
    {
        private readonly Main_Form _form1;
        private readonly string _campaignName;
        private static CampaignContext _campaignContext;
        private readonly CampaignGridLeft _campGridLft;

        private void ResetUi() { }
        private void DisplayErrors() { }

        public List<Squad> CurrentSquads { get; private set; } = new List<Squad>();
        public List<CampaignSquad> CurrentCampaignSquads { get; private set; } = new List<CampaignSquad>();
        public string BriefingCampaign { get; set; }

        public Campaign_Edit_Grid_Right(Main_Form form1, CampaignGridLeft campGridLft, string campaignName)
        {
            _form1 = form1;
            _campGridLft = campGridLft;
            _campaignName = campaignName;

            Main_Form.Instance.CampaignView.label_Right_Campaign_Name.Text = _campaignName;

            new ConfModTemplateUpdater().UpdateCampaign(_campaignName);

            InitializeGridEvents();
            InitializeCampaign();
        }

        private void InitializeCampaign()
        {
            _campaignContext = new CampaignContext();
            _campaignContext.CampaignEditRef = this;
            _campaignContext.CampaignName = _campaignName;

            ResetUi();

            // IMPORTANT : si la campagne vient d'être supprimée (ou est incomplète, fichier
            // manquant), LoadLuaData()/LoadSquads()/etc. peuvent lever une exception (ex: NLua
            // qui échoue à ouvrir oob_air_init.lua). Sans ce try/catch, l'exception remonte
            // jusqu'à la boucle de messages Windows Forms et plante toute l'application.
            try
            {
                LoadLuaData();
                LoadAirbases();
                LoadTrigger();
                LoadTargets();
                SetCampaignImage();
                LoadSquads();
                LoadScoreboard();
                LoadBugList();   // <-- nouvelle ligne
                Main_Form.Instance.CampaignView.RefreshWargameTab(_campaignName);
                DisplayErrors();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister($"InitializeCampaign('{_campaignName}') a échoué : {ex.Message}");

                MessageBox.Show(
                    "Impossible de charger la campagne '" + _campaignName + "'.\n\n" +
                    "Elle a peut-être été supprimée ou un fichier est manquant/corrompu.\n\n" +
                    "Détail : " + ex.Message,
                    "Chargement de la campagne impossible",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
            }
        }

        private void InitializeGridEvents()
        {
            Main_Form.Instance.CampaignView.CampaignTab.Text = "";
            ParamCampaignSelected.NameCampaign = _campaignName;
            Main_Form.Instance.ShowCampaign();

            RegisterGrid(Main_Form.Instance.CampaignView.DataGridViewBlue);
            RegisterGrid(Main_Form.Instance.CampaignView.DataGridViewRed);
        }

        private void RegisterGrid(DataGridView grid)
        {
            if (grid == null) return;

            // Double buffering : DoubleBuffered est protégée sur DataGridView, d'où la reflection (réduit le scintillement)
            try
            {
                typeof(DataGridView).GetProperty("DoubleBuffered",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .SetValue(grid, true, null);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("RegisterGrid | double buffering impossible : " + ex.Message);
            }

            grid.CellMouseDown -= Grid_CellMouseDown;
            grid.CellMouseDown += Grid_CellMouseDown;

            grid.CellValueChanged -= Grid_CellValueChanged;
            grid.CellValueChanged += Grid_CellValueChanged;

            grid.CurrentCellDirtyStateChanged -= Grid_CurrentCellDirtyStateChanged;
            grid.CurrentCellDirtyStateChanged += Grid_CurrentCellDirtyStateChanged;

            grid.DataError -= TargetsGrid_DataError;
            grid.DataError += TargetsGrid_DataError;

            grid.CellFormatting -= Grid_CellFormatting;
            grid.CellFormatting += Grid_CellFormatting;
        }


        public void LoadLuaData()
        {
            var loader = new CampaignLuaLoader();
            _campaignContext.LuaData = loader.Load(_campaignName);
        }

        // fixTasks = false : on vient de remettre le backup (bouton Reset), on ne le corrige pas aussitot
        public void LoadSquads(bool fixTasks = true)
        {
            Parser_OobAir.NamesTouched = false;   // rechargement depuis les fichiers : plus rien à propager
            var parser = new Parser_OobAir();
            CurrentCampaignSquads = parser.LoadCampaignSquads(_campaignName);
            CurrentSquads = List_oob_air_Manager.List_oob_air;
            _form1.currentSquads = CurrentSquads;

            // Vieux fichiers : remet les tasks des squads en accord avec UTIL_Data et les mods (voir FixTasksOfSquads)
            if (fixTasks)
                FixTasksOfSquads();

            _campGridLft.RefreshGrids();
        }

        // Campagnes pour lesquelles la question a deja ete posee pendant cette session du programme (une fois par campagne)
        private static readonly HashSet<string> _tasksFixAsked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Ce qu'il faudrait corriger pour un squad (calcule d'abord, applique seulement si le CampaignMaker est d'accord)
        private class TasksFixPlan
        {
            public Squad Sq;
            public string Who;
            public bool IsActive;
            public List<string> Added = new List<string>();          // tasks a ajouter (decochees)
            public List<string> RemovedKeys = new List<string>();    // tasks a retirer
            public List<string> RemovedLabels = new List<string>();  // idem, pour le log
            public List<string> RemovedTicked = new List<string>();  // celles qui valaient true
            public List<string> Kept = new List<string>();           // laissees en place
        }

        // Aligne les tasks de tous les squads (Init et Active) sur celles que propose leur type (TaskByPlane = UTIL_Data + fichiers des mods).
        // CampaignMaker SEULEMENT, et seulement si le CampaignMaker est d'accord :
        //   1. on calcule les corrections sans rien changer ;
        //   2. s'il y en a, une question Oui/Non les liste (une seule question pour tout, posee une fois par session et par campagne) ;
        //   3. Oui : corrections appliquees et fichiers reecrits. Non : rien ne change (ni memoire, ni fichiers).
        // Regles de correction :
        //   - task proposee par le type et absente du squad -> ajoutee DECOCHEE (coef 1)
        //   - task decochee que le type ne propose pas      -> retiree
        //   - tache COCHEE non proposee                     -> jamais touchee (signalee en orange dans la fenetre d'edition)
        //   - Spotter                                       -> jamais touchee (inventee par DCE)
        //   - Escort Jammer : meme regle que Spotter TANT QUE UTIL_Data ne le propose a aucun type ;
        //                     des qu'un type l'offre (addonTasks), il devient une task normale et est retire, meme coche,
        //                     des types qui ne le proposent pas
        //   - type absent de TaskByPlane, ou squad sans tasks : le squad n'est pas touche
        // Le log contient tout (propose, reponse, resultat).
        private void FixTasksOfSquads()
        {
            try
            {
                if (ParamConf.UserLevel != UserLevel.CampaignMaker)
                {
                    FormUtils.LogRegister("FixTasksOfSquads | " + _campaignName + " | pas de correction : niveau utilisateur different de CampaignMaker");
                    return;
                }

                Dictionary<string, List<string>> map = _campaignContext?.LuaData?.TaskByPlane;

                if (map == null || map.Count == 0 || CurrentSquads == null)
                {
                    FormUtils.LogRegister("FixTasksOfSquads | " + _campaignName + " | rien verifie : TaskByPlane "
                        + (map == null ? "absent" : map.Count == 0 ? "vide" : "present") + ", squads " + (CurrentSquads == null ? "absents" : "presents"));
                    return;
                }

                bool jammerManaged = map.Values.Any(l => l != null && l.Contains("Escort Jammer"));

                var plans = new List<TasksFixPlan>();
                var notes = new List<string>();   // log : ce qui sera laisse en place, et pourquoi
                var unknownTypes = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
                int nbChecked = 0;

                // ---- 1. Calcul (rien n'est modifie) ----
                foreach (Squad sq in CurrentSquads)
                {
                    if (sq == null || string.IsNullOrEmpty(sq.Type) || sq.Tasks == null || sq.Tasks.Count == 0)
                        continue;

                    List<string> offeredList;

                    if (!map.TryGetValue(sq.Type, out offeredList) || offeredList == null || offeredList.Count == 0)
                    {
                        unknownTypes.Add(sq.Type);
                        continue;
                    }

                    nbChecked++;

                    bool isActive = string.Equals(sq.FolderFile, "Active", StringComparison.OrdinalIgnoreCase);
                    var plan = new TasksFixPlan
                    {
                        Sq = sq,
                        IsActive = isActive,
                        Who = sq.Name + " (" + sq.Type + ", " + (isActive ? "Active" : "Init") + ") : "
                    };

                    var offered = new HashSet<string>(offeredList);

                    foreach (string t in offered.OrderBy(x => x))
                    {
                        if (!sq.Tasks.ContainsKey(t))
                            plan.Added.Add(t);
                    }

                    // Les tasks que le type ne propose pas
                    foreach (KeyValuePair<string, bool> k in sq.Tasks.OrderBy(x => x.Key))
                    {
                        if (offered.Contains(k.Key))
                            continue;

                        bool jammer = string.Equals(k.Key, "Escort Jammer", StringComparison.OrdinalIgnoreCase);

                        if (jammer && jammerManaged)
                        {
                            // UTIL_Data gere Escort Jammer : ce type ne le propose pas, on le retire meme coche
                            plan.RemovedKeys.Add(k.Key);
                            plan.RemovedLabels.Add(k.Key + (k.Value ? " (was ticked)" : ""));

                            if (k.Value)
                                plan.RemovedTicked.Add(k.Key);
                        }
                        else if (LoadoutAlerts.IsFreeTask(k.Key))
                        {
                            plan.Kept.Add(k.Key + " (free task" + (jammer ? ", UTIL_Data does not offer it to any type yet" : "") + ")");
                        }
                        else if (!k.Value)
                        {
                            plan.RemovedKeys.Add(k.Key);
                            plan.RemovedLabels.Add(k.Key);
                        }
                        else
                        {
                            plan.Kept.Add(k.Key + " (ticked, not offered)");
                        }
                    }

                    if (plan.Kept.Count > 0)
                        notes.Add(plan.Who + "left as is : " + string.Join(", ", plan.Kept) + "   [offered by the type : " + string.Join(", ", offered.OrderBy(x => x)) + "]");

                    if (plan.Added.Count > 0 || plan.RemovedKeys.Count > 0)
                        plans.Add(plan);
                }

                var lines = new List<string>();

                foreach (TasksFixPlan p in plans)
                    lines.Add(p.Who + (p.Added.Count > 0 ? "add " + string.Join(", ", p.Added) : "")
                        + (p.Added.Count > 0 && p.RemovedLabels.Count > 0 ? " ; " : "")
                        + (p.RemovedLabels.Count > 0 ? "remove " + string.Join(", ", p.RemovedLabels) : ""));

                string head = "FixTasksOfSquads | " + _campaignName + " | " + CurrentSquads.Count + " squad(s), " + nbChecked + " checked, "
                    + plans.Count + " to correct | Escort Jammer managed by UTIL_Data : " + (jammerManaged ? "yes" : "no")
                    + (unknownTypes.Count > 0 ? " | types not in TaskByPlane (not checked) : " + string.Join(", ", unknownTypes) : "");

                string details = (lines.Count > 0 ? "\r\n    " + string.Join("\r\n    ", lines.ToArray()) : "")
                    + (notes.Count > 0 ? "\r\n    -- left as is --\r\n    " + string.Join("\r\n    ", notes.ToArray()) : "");

                if (plans.Count == 0)
                {
                    FormUtils.LogRegister(head + " | nothing to correct, nothing written" + details);
                    return;
                }

                // Une seule fois par session et par campagne
                if (!_tasksFixAsked.Add(_campaignName))
                {
                    FormUtils.LogRegister(head + " | already asked in this session, nothing changed" + details);
                    return;
                }

                // ---- 2. La question ----
                var popupLines = new List<string>();
                int nbAdded = 0;
                int nbRemovedUnticked = 0;

                foreach (TasksFixPlan p in plans)
                {
                    nbAdded += p.Added.Count;
                    nbRemovedUnticked += p.RemovedKeys.Count - p.RemovedTicked.Count;

                    if (p.RemovedTicked.Count > 0)
                        popupLines.Add(p.Who + string.Join(", ", p.RemovedTicked));
                }

                string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DCE_Manager", "log.txt");

                var text = new System.Text.StringBuilder();
                text.Append("Some squads do not match the tasks of their aircraft (UTIL_Data and the mod files).\r\n");
                text.Append("Squads to correct: " + plans.Count + "\r\n");

                if (popupLines.Count > 0)
                {
                    text.Append("\r\nTicked tasks that would be REMOVED:\r\n");

                    foreach (string line in popupLines.Take(15))
                        text.Append(line + "\r\n");

                    if (popupLines.Count > 15)
                        text.Append("... and " + (popupLines.Count - 15) + " more.\r\n");
                }

                text.Append("\r\nUnticked tasks to add: " + nbAdded + "\r\n");
                text.Append("Unticked tasks to remove: " + nbRemovedUnticked + "\r\n");
                text.Append("\r\nCorrect them now and save the files?\r\n");
                text.Append("(No = nothing changes. You will not be asked again for this campaign until the program is restarted.)\r\n");
                text.Append("\r\nThe full list is written in the log:\r\n" + logPath);

                DialogResult answer = MessageBox.Show(Main_Form.Instance, text.ToString(), "Squad tasks to correct", MessageBoxButtons.YesNo, MessageBoxIcon.Question);

                if (answer != DialogResult.Yes)
                {
                    FormUtils.LogRegister(head + " | answer: NO, nothing changed" + details);
                    return;
                }

                // ---- 3. Application ----
                bool initChanged = false;
                bool activeChanged = false;

                foreach (TasksFixPlan p in plans)
                {
                    if (p.Sq.TasksCoef == null)
                        p.Sq.TasksCoef = new Dictionary<string, double>();

                    foreach (string t in p.Added)
                    {
                        p.Sq.Tasks[t] = false;

                        if (!p.Sq.TasksCoef.ContainsKey(t))
                            p.Sq.TasksCoef[t] = 1.0;
                    }

                    foreach (string t in p.RemovedKeys)
                    {
                        p.Sq.Tasks.Remove(t);
                        p.Sq.TasksCoef.Remove(t);
                    }

                    if (p.IsActive) activeChanged = true; else initChanged = true;
                }

                // Ecriture : pas si des squads en doublon ont ete renommes en memoire (c'est a l'utilisateur de decider du nouveau nom)
                string saveText;

                if (Parser_OobAir.NamesTouched)
                {
                    saveText = "The files were NOT saved yet, because some squads have duplicate names. Rename them, then click Save Campaign.";
                }
                else
                {
                    var failed = new List<string>();

                    if (initChanged && !WriteTasksPart("Init"))
                        failed.Add("Init\\oob_air_init.lua");

                    if (activeChanged && !WriteTasksPart("Active"))
                        failed.Add("Active\\oob_air.lua");

                    saveText = failed.Count == 0
                        ? "The files were saved."
                        : "NOT saved: " + string.Join(", ", failed) + ". The corrections are kept in memory: click Save Campaign.";
                }

                FormUtils.LogRegister(head + " | answer: YES, corrected | " + saveText + details);

                // Un message seulement s'il y a un probleme d'enregistrement
                if (saveText != "The files were saved.")
                    MessageBox.Show(Main_Form.Instance, "The tasks were corrected. " + saveText + "\r\n\r\nSee the log:\r\n" + logPath,
                        "Squad tasks corrected", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("FixTasksOfSquads('" + _campaignName + "') a échoué : " + ex);
            }
        }

        // Reecrit le fichier oob_air d'une partie (Init ou Active). false = fichier absent, ou rien n'a ete ecrit.
        private bool WriteTasksPart(string part)
        {
            string campaign = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + _campaignName;
            string path = part == "Init" ? campaign + @"\Init\oob_air_init.lua" : campaign + @"\Active\oob_air.lua";

            try
            {
                if (!File.Exists(path))
                    return false;

                DateTime before = File.GetLastWriteTimeUtc(path);

                modifiedCampaign(path, part == "Init" ? campaign + @"\Init\oob_air_init_backup_DTT.lua" : null, part, false);

                return File.GetLastWriteTimeUtc(path) != before;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("FixTasksOfSquads | ecriture de " + path + " : " + ex);
                return false;
            }
        }

        // 2. Implémentation de Dispose()
        public void Dispose()
        {
            // On se désabonne des évènements pour libérer les grilles et éviter les fuites mémoire
            UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewBlue);
            UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewRed);

            // Indique au Garbage Collector qu'il n'a pas besoin de repasser dessus
            GC.SuppressFinalize(this);
        }

        // N'oubliez pas de garder/ajouter les signatures des méthodes d'évènements si elles sont dans ce fichier :
        // (Grid_CellMouseDown, Grid_CellValueChanged, LoadAirbases, LoadTrigger, SetCampaignImage, etc.)




        // Cette fonction charge le briefing depuis camp_triggers_init.lua.
        // Pourquoi : le parser retourne maintenant simplement une chaîne.
        private void LoadTrigger()
        {
            var parser = new TriggerParser();

            BriefingCampaign = parser.LoadBriefingCampaign(_campaignName);

            SetBriefingText(BriefingCampaign);
        }

        private void LoadAirbases()
        {
            var parser = new Parser_db_airbases();
            _campaignContext.Airbases = parser.Load_db_airbases(_campaignName);
        }

        // Charge l'état des cibles au sol (Init ET Active, comme les squads) et affiche la
        // version correspondant au bouton Init/Active actuellement sélectionné.
        private void LoadTargets()
        {
            var parser = new Parser_TargetList();
            _campaignContext.Targets = parser.LoadTargets(_campaignName);

            // Abonnement aux radios Init/Active pour rafraîchir les grilles Targets quand on
            // bascule - désabonnement avant pour éviter les doublons (même campagne rouverte).
            Main_Form.Instance.CampaignView.radioButton_INIT_CAMP.CheckedChanged -= TargetsRadio_CheckedChanged;
            Main_Form.Instance.CampaignView.radioButton_INIT_CAMP.CheckedChanged += TargetsRadio_CheckedChanged;
            Main_Form.Instance.CampaignView.radioButton_ACTIVE_CAMP.CheckedChanged -= TargetsRadio_CheckedChanged;
            Main_Form.Instance.CampaignView.radioButton_ACTIVE_CAMP.CheckedChanged += TargetsRadio_CheckedChanged;

            RefreshTargetsGrids();
        }

        private void TargetsRadio_CheckedChanged(object sender, EventArgs e)
        {
            RefreshTargetsGrids();
        }

        private void RefreshTargetsGrids()
        {
            string state = Main_Form.Instance.CampaignView.IsOobInit ? "Init" : "Active";

            LoadGridTargets(Main_Form.Instance.CampaignView.dataGridViewTargetsBlue, _campaignContext.Targets, "blue", state);
            LoadGridTargets(Main_Form.Instance.CampaignView.dataGridViewTargetsRed, _campaignContext.Targets, "red", state);
        }

        // Mémorise, par grille, la colonne et le sens de tri en cours (clic sur l'en-tête).
        private static readonly Dictionary<DataGridView, (string Column, bool Ascending)> _targetsSortState =
            new Dictionary<DataGridView, (string, bool)>();

        // Remplit une grille Targets (Blue ou Red, Init ou Active) - lecture seule.
        public static void LoadGridTargets(DataGridView grid, List<TargetAssetInfo> targets, string side, string state)
        {
            var filtered = targets
                .Where(t => t.Side == side && t.FolderFile == state)
                .ToList();

            // Réapplique le tri en cours (si l'utilisateur avait cliqué une colonne), pour ne
            // pas le perdre à chaque bascule Init/Active.
            if (_targetsSortState.TryGetValue(grid, out var sortState))
                filtered = SortTargets(filtered, sortState.Column, sortState.Ascending);

            grid.Columns.Clear();
            grid.AutoGenerateColumns = false;
            grid.DataSource = null;
            grid.ScrollBars = ScrollBars.Both;
            grid.RowHeadersVisible = false;

            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Target",
                DataPropertyName = "TitleName",
                Width = 220,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Task",
                DataPropertyName = "Task",
                Width = 90,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Alive",
                DataPropertyName = "DisplayAlive",
                Width = 60,
                SortMode = DataGridViewColumnSortMode.Programmatic
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Priority",
                DataPropertyName = "Priority",
                Width = 60,
                SortMode = DataGridViewColumnSortMode.Programmatic,
                Name = "PriorityColumn"
            });

            grid.DataSource = filtered;

            foreach (DataGridViewColumn column in grid.Columns)
                column.ReadOnly = true;

            grid.Columns["PriorityColumn"].ReadOnly = false;

            grid.DataError -= TargetsGrid_DataError;
            grid.DataError += TargetsGrid_DataError;

            grid.ColumnHeaderMouseClick -= TargetsGrid_ColumnHeaderMouseClick;
            grid.ColumnHeaderMouseClick += TargetsGrid_ColumnHeaderMouseClick;
        }

        // Clic sur un en-tête : trie sur cette colonne (inverse le sens si on reclique dessus).
        private static void TargetsGrid_ColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null) return;

            string columnName = grid.Columns[e.ColumnIndex].DataPropertyName;
            if (string.IsNullOrEmpty(columnName)) return;

            bool ascending = true;
            if (_targetsSortState.TryGetValue(grid, out var previous) && previous.Column == columnName)
                ascending = !previous.Ascending;

            _targetsSortState[grid] = (columnName, ascending);

            var current = (grid.DataSource as List<TargetAssetInfo>) ?? new List<TargetAssetInfo>();
            var sorted = SortTargets(current, columnName, ascending);

            grid.DataSource = null;
            grid.DataSource = sorted;

            foreach (DataGridViewColumn column in grid.Columns)
                column.ReadOnly = true;
        }

        // Version static de Grid_DataError, utilisable depuis LoadGridTargets qui est static.
        // Évite juste l'exception WinForms si l'utilisateur tape un texte non numérique
        // dans la colonne Priority.
        private static void TargetsGrid_DataError(object sender, DataGridViewDataErrorEventArgs e)
        {
            e.ThrowException = false;
        }

        private static List<TargetAssetInfo> SortTargets(List<TargetAssetInfo> targets, string columnName, bool ascending)
        {
            switch (columnName)
            {
                case "TitleName":
                    return ascending
                        ? targets.OrderBy(t => t.TitleName).ToList()
                        : targets.OrderByDescending(t => t.TitleName).ToList();

                case "Task":
                    return ascending
                        ? targets.OrderBy(t => t.Task).ToList()
                        : targets.OrderByDescending(t => t.Task).ToList();

                case "DisplayAlive": // trié sur la vraie valeur numérique, pas le texte "70%"
                    return ascending
                        ? targets.OrderBy(t => t.Alive).ToList()
                        : targets.OrderByDescending(t => t.Alive).ToList();

                case "Priority":
                    return ascending
                        ? targets.OrderBy(t => t.Priority).ToList()
                        : targets.OrderByDescending(t => t.Priority).ToList();

                default:
                    return targets;
            }
        }

        // Cette fonction affiche le briefing dans la textbox.
        // Pourquoi : on force un texte vide plutôt qu'un null.
        private void SetBriefingText(string txt)
        {
            Main_Form.Instance.CampaignView.textBoxCampBriefing.Text = txt ?? "";
        }

        private void SetCampaignImage()
        {
            string basePath = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + _campaignName;

            string bmpPath = basePath + ".bmp";
            string pngPath = basePath + ".png";

            string imagePath = null;

            // priorité au PNG (plus moderne)
            if (File.Exists(pngPath))
            {
                imagePath = pngPath;
            }
            else if (File.Exists(bmpPath))
            {
                imagePath = bmpPath;
            }

            // si une image existe
            if (imagePath != null)
            {
                using (Image image = Image.FromFile(imagePath))
                {
                    Main_Form.Instance.CampaignView.pictureBoxCampImage.Image?.Dispose();
                    Main_Form.Instance.CampaignView.pictureBoxCampImage.Image = new Bitmap(image);
                }
            }
            else
            {
                // aucune image → on nettoie
                Main_Form.Instance.CampaignView.pictureBoxCampImage.Image?.Dispose();
                Main_Form.Instance.CampaignView.pictureBoxCampImage.Image = null;
            }

        }

        // Construit le tableau Scoreboard (à partir du dernier fichier Debriefing) et l'affiche
        // à la place du contenu actuel de l'onglet Options.
        // TODO Miguel : remplacer "tabPageOptions" par le vrai nom (Properties > Name dans le Designer)
        private void LoadScoreboard()
        {
            TabPage tab = Main_Form.Instance.CampaignView.tabPage11;

            tab.Controls.Clear();
            tab.Text = "Scoreboard";

            var entries = new Parser_Debriefing_Scoreboard().LoadLatestScoreboard(_campaignName);

            if (entries.Count == 0)
            {
                tab.Controls.Add(new Label
                {
                    Text = "No Debriefing file found yet for this campaign.",
                    AutoSize = true,
                    Padding = new Padding(10)
                });
                return;
            }

            var grid = new DataGridView
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.None, // largeurs fixées à la main plus bas
                SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
                ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
                EnableHeadersVisualStyles = false,
                BackgroundColor = Color.White,
                Font = new Font("Segoe UI", 8.5f) // un peu plus compact que la police par défaut
            };

            grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(30, 30, 60);
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Color.White;
            grid.ColumnHeadersDefaultCellStyle.Font = new Font(grid.Font, FontStyle.Bold);
            grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(220, 230, 255);
            grid.DefaultCellStyle.SelectionForeColor = Color.Black;

            // Colonne Player : large, ancrée à gauche. Colonnes de stats : compactes, chiffres centrés.
            grid.Columns.Add("Player", "Player");
            grid.Columns["Player"].Width = 170;
            grid.Columns["Player"].MinimumWidth = 170;

            foreach (string label in new[] { "Missions", "Air", "Ground", "Ship", "Rescue", "Crashed", "Ejected", "MIA", "Rescued", "POW", "Dead" })
            {
                grid.Columns.Add(label, label);
                grid.Columns[label].Width = 55;
                grid.Columns[label].DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                grid.Columns[label].HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }

            // Classement par total de kills (air + sol + navire), décroissant
            var sorted = entries.OrderByDescending(KillsAir).ToList();

            for (int r = 0; r < sorted.Count; r++)
            {
                ScoreboardEntry e = sorted[r];
                string medal = r == 0 ? "🥇 " : r == 1 ? "🥈 " : r == 2 ? "🥉 " : "";

                var row = new object[1 + e.Stats.Count];
                row[0] = medal + e.PlayerName;
                for (int c = 0; c < e.Stats.Count; c++)
                    row[c + 1] = FormatStat(e.Stats[c]);

                int idx = grid.Rows.Add(row);

                // Tooltip = nom complet, au cas où il serait quand même coupé
                grid.Rows[idx].Cells[0].ToolTipText = e.PlayerName;

                if (r % 2 == 1)
                    grid.Rows[idx].DefaultCellStyle.BackColor = Color.FromArgb(245, 245, 250);

                // Vert pour les stats qui ont progressé lors de ce debriefing
                for (int c = 0; c < e.Stats.Count; c++)
                {
                    if (e.Stats[c].HasDelta && e.Stats[c].Delta > 0)
                        grid.Rows[idx].Cells[c + 1].Style.ForeColor = Color.SeaGreen;
                }
            }

            tab.Controls.Add(grid);
        }

        private static int KillsAir(ScoreboardEntry e)
        {
            var stat = e.Stats.FirstOrDefault(s => s.Label == "Kills Air");
            return stat?.Value ?? 0;
        }

        private static string FormatStat(ScoreboardStat s)
        {
            if (s.Raw == "-" || string.IsNullOrWhiteSpace(s.Raw))
                return "-";

            return s.HasDelta ? $"{s.Value} (+{s.Delta})" : s.Value.ToString();
        }

        private void LoadBugList()
        {
            var bugs = new Parser_BugList().LoadBugList(_campaignName);

            TabPage tab = Main_Form.Instance.CampaignView.tabPage12;
            tab.Controls.Clear();

            var richTextBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                WordWrap = false,                          // nécessaire pour l'ascenseur horizontal
                ScrollBars = RichTextBoxScrollBars.Both,
                BackColor = Color.White,
                Font = new Font("Consolas", 9.5f),
                BorderStyle = BorderStyle.None
            };

            tab.Controls.Add(richTextBox);

            if (bugs.Count == 0)
            {
                richTextBox.Text = "No bugs recorded for this campaign.";
                return;
            }

            foreach (string bug in bugs)
            {
                AppendBugLine(richTextBox, bug);
                richTextBox.AppendText(Environment.NewLine + Environment.NewLine);
            }

            richTextBox.SelectionStart = 0;
        }

        // Ajoute une ligne colorée selon les mots-clés habituels (Error/Echec, Warning/strange, sinon Info)
        private void AppendBugLine(RichTextBox rtb, string bug)
        {
            string lower = bug.ToLowerInvariant();

            string icon;
            Color color;

            if (lower.Contains("error") || lower.Contains("echec") || lower.Contains("fail"))
            {
                icon = "❌";
                color = Color.Firebrick;
            }
            else if (lower.Contains("warning") || lower.Contains("attention") || lower.Contains("strange") || lower.Contains("unavailable"))
            {
                icon = "⚠";
                color = Color.DarkOrange;
            }
            else
            {
                icon = "ℹ";
                color = Color.SteelBlue;
            }

            rtb.SelectionColor = color;
            rtb.SelectionFont = new Font(rtb.Font, FontStyle.Bold);
            rtb.AppendText(icon + " ");

            rtb.SelectionColor = Color.Black;
            rtb.SelectionFont = rtb.Font;
            rtb.AppendText(bug);
        }


        // Familles de squads encore en doublon (clés renvoyées par DuplicateKey).
        // Recalculé à chaque rafraîchissement de grille : renommer un squad remet donc les autres en couleur normale.
        private static HashSet<string> _duplicateKeys = new HashSet<string>();

        // Clé de famille : camp + nom. Les squads "DOUBLON-174 ARW-1", "DOUBLON-174 ARW-2"... forment UNE famille
        // (clé "d:174 arw") ; un nom normal forme sa propre famille avec les squads de même nom exact.
        private static string DuplicateKey(Squad s)
        {
            string name = (s.Name ?? "").Trim();
            string family = "";

            if (Parser_OobAir.IsDoublonName(name))
            {
                family = "d:";
                name = name.Substring(Parser_OobAir.DoublonPrefix.Length);

                int dash = name.LastIndexOf('-');
                int number;
                if (dash > 0 && int.TryParse(name.Substring(dash + 1), out number))
                    name = name.Substring(0, dash);
            }

            return ((s.SideString ?? "") + "|" + family + name).ToLowerInvariant();
        }

        // Squad "en défaut" : sa famille compte encore au moins 2 squads dans Init ou dans Active.
        // Un squad DOUBLON-... resté seul de sa famille (les autres ont été renommés) n'est plus en défaut.
        private static bool IsBugSquad(Squad s)
        {
            return s != null && _duplicateKeys.Contains(DuplicateKey(s));
        }

        // Recalcule les familles en doublon et met (ou retire) le petit ⚠ sur les onglets OOB Blue / OOB Red.
        // Init ET Active comptent : un défaut dans l'un des deux suffit.
        private static void RefreshDuplicateState(List<Squad> squads)
        {
            _duplicateKeys = new HashSet<string>();

            foreach (var family in squads.GroupBy(DuplicateKey))
            {
                int nbInit = family.Count(s => s.FolderFile == "Init");
                int nbActive = family.Count(s => s.FolderFile == "Active");

                if (nbInit > 1 || nbActive > 1)
                    _duplicateKeys.Add(family.Key);
            }

            bool blue = false;
            bool red = false;

            foreach (Squad s in squads)
            {
                if (!IsBugSquad(s)) continue;

                if (s.SideString == "blue") blue = true;
                else if (s.SideString == "red") red = true;
            }

            var view = Main_Form.Instance?.CampaignView;
            if (view == null) return;

            view.tabPage14.Text = blue ? "OOB Blue ⚠" : "OOB Blue";
            view.tabPage15.Text = red ? "OOB Red ⚠" : "OOB Red";
        }

        public static void LoadGridStatic(DataGridView grid, List<Squad> squads, string side, string state)
        {
            RefreshDuplicateState(squads);

            LoadoutAlerts.RefreshSquads(grid, squads, _campaignContext);

            var filtered = squads
                .Where(s => s.SideString == side && s.FolderFile == state)
                .ToList();

            grid.Columns.Clear();
            grid.AutoGenerateColumns = false;
            grid.DataSource = null;
            grid.ScrollBars = ScrollBars.Both;
            grid.RowHeadersVisible = false;

            // Colonne Edit
            grid.Columns.Add(new DataGridViewButtonColumn()
            {
                Name = "EditColumn",
                HeaderText = "Edit",
                Text = "✏",//🔧
                UseColumnTextForButtonValue = true,
                Width = 30
            });

            grid.Columns.Add(new DataGridViewButtonColumn()
            {
                Name = "CloneColumn",
                HeaderText = "Clone",
                Text = "+",
                UseColumnTextForButtonValue = true,
                Width = 30
            });
            grid.Columns.Add(new DataGridViewButtonColumn()
            {
                Name = "DeleteColumn",
                HeaderText = "Delete",
                Text = "X",
                UseColumnTextForButtonValue = true,
                Width = 30
            });

            grid.Columns.Add(new DataGridViewCheckBoxColumn()
            {
                HeaderText = "Actif",
                DataPropertyName = "Squad_Active",
                Width = 50,
                Name = "ActifColumn"
            });

            // Colonne Player
            var playerColumn = new DataGridViewCheckBoxColumn()
            {
                HeaderText = "Player",
                DataPropertyName = "Player",
                Width = 50,
                Name = "PlayerColumn"
            };
            grid.Columns.Add(playerColumn);

            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                //HeaderText = "Name",
                //DataPropertyName = "Name",
                HeaderText = "DisplayName",
                DataPropertyName = "DisplayName",
                Width = 140
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Type",
                DataPropertyName = "Type",
                Width = 80
            });

            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Base",
                DataPropertyName = "Base",
                Width = 120
            });
            grid.Columns.Add(new DataGridViewTextBoxColumn()
            {
                HeaderText = "Ready",
                //DataPropertyName = "DisplayReady",
                DataPropertyName = "DisplayReady",
                Width = 60
            });

            grid.DataSource = filtered;

            grid.DataBindingComplete -= Grid_DataBindingComplete; // sécurité pour ne pas doubler
            grid.DataBindingComplete += Grid_DataBindingComplete;

            foreach (DataGridViewColumn column in grid.Columns)
            {
                bool editable =
                    column.Name == "ActifColumn" ||
                    column.Name == "PlayerColumn" ||
                    column.Name == "CloneColumn" ||
                    column.Name == "DeleteColumn";

                column.ReadOnly = !editable;
            }
            Campaign_Edit_Grid_Sort.Attach(grid);
        }

        //méthode
        private void Grid_CellMouseDown(object sender, DataGridViewCellMouseEventArgs e)
        {

            if (e.RowIndex < 0)
                return;

            if (e.ColumnIndex < 0)
                return;

            bool isActive = Main_Form.Instance.CampaignView.IsOobInit;

            CampaignSquad campaignSquad;

            Squad squadToEdit;

            DataGridView grid = (DataGridView)sender;

            DataGridViewRow row = grid.Rows[e.RowIndex];
            Squad squad = row.DataBoundItem as Squad;

            if (squad == null)
                return;

            // Version du squad cliqué (c'est elle qui est dans la grille affichée)
            isActive = string.Equals(squad.FolderFile, "Active", StringComparison.OrdinalIgnoreCase);

            if (e.ColumnIndex < 0)
            {
                // comportement header (ou return)
                return;
            }

            string columnName = e.ColumnIndex >= 0
            ? grid.Columns[e.ColumnIndex].Name
            : "";


            if (columnName != "EditColumn" &&
                columnName != "CloneColumn" &&
                columnName != "DeleteColumn")
            {
                return; // ← plus d'ouverture automatique
            }

            // Actif + Player : on laisse juste la checkbox fonctionner
            if (columnName == "PlayerColumn" || columnName == "ActifColumn")
                return;

            if (columnName == "EditColumn")
            {
                //string squadKey = squad.SideString.Trim().ToLowerInvariant() + "|" + squad.Name.Trim().ToLowerInvariant();

                //campaignSquad = OobAirParser.FindCampaignSquad(squadKey);

                campaignSquad = CurrentCampaignSquads
                .FirstOrDefault(cs =>
                    (cs.Init != null && cs.Init.IdSquad == squad.IdSquad)
                    ||
                    (cs.Active != null && cs.Active.IdSquad == squad.IdSquad)
                );

                squadToEdit = squad;   // la ligne cliquée (et non l'autre version Init/Active)

                // Fenêtre modale : on travaille sur une copie, rien ne change dans la campagne sans clic sur Save
                using (var frm = new SquadEdit_Form(squadToEdit, _campaignContext, false, "EditColumn"))
                {
                    if (frm.ShowDialog(Main_Form.Instance) == DialogResult.OK)
                    {
                        // Le Player unique a déjà été appliqué par le Save de la fenêtre
                        _campGridLft.RefreshGrids();
                    }
                }
                return;
            }


            // Clone
            if (columnName == "CloneColumn")
            {
                if (columnName == "CloneColumn")
                {

                    campaignSquad = CurrentCampaignSquads
                    .FirstOrDefault(cs =>
                        (cs.Init != null && cs.Init.IdSquad == squad.IdSquad)
                        ||
                        (cs.Active != null && cs.Active.IdSquad == squad.IdSquad)
                    );

                    squadToEdit = squad;   // la ligne cliquée (et non l'autre version Init/Active)

                    // -------------------------------------------------
                    // Création clone DIRECTE
                    // -------------------------------------------------

                    Squad clonedSquad = squadToEdit.Clone();

                    clonedSquad.GenerateCloneIdentity(CurrentSquads);

                    // -------------------------------------------------
                    // Création CampaignSquad complet
                    // -------------------------------------------------

                    CampaignSquad newCampaignSquad = new CampaignSquad();

                    if (isActive)
                    {
                        newCampaignSquad.Active = clonedSquad;

                        Squad initClone = clonedSquad.Clone();
                        initClone.FolderFile = "Init";

                        newCampaignSquad.Init = initClone;
                    }
                    else
                    {
                        newCampaignSquad.Init = clonedSquad;

                        Squad activeClone = clonedSquad.Clone();
                        activeClone.FolderFile = "Active";

                        newCampaignSquad.Active = activeClone;
                    }

                    // -------------------------------------------------
                    // Ajout IMMÉDIAT
                    // -------------------------------------------------

                    CurrentCampaignSquads.Add(newCampaignSquad);

                    if (newCampaignSquad.Init != null)
                        CurrentSquads.Add(newCampaignSquad.Init);

                    if (newCampaignSquad.Active != null)
                        CurrentSquads.Add(newCampaignSquad.Active);

                    _form1.currentSquads = CurrentSquads;

                    // -------------------------------------------------
                    // REFRESH IMMÉDIAT
                    // -------------------------------------------------

                    _campGridLft.RefreshGrids();

                    // -------------------------------------------------
                    // OUVERTURE ÉDITION SUR LE CLONE
                    // -------------------------------------------------

                    using (var frm = new SquadEdit_Form(clonedSquad, _campaignContext, false, "CloneLive"))
                    {
                        if (frm.ShowDialog(Main_Form.Instance) != DialogResult.OK)
                        {
                            // Cancel : le clone n'est pas gardé
                            CurrentCampaignSquads.Remove(newCampaignSquad);
                            if (newCampaignSquad.Init != null) CurrentSquads.Remove(newCampaignSquad.Init);
                            if (newCampaignSquad.Active != null) CurrentSquads.Remove(newCampaignSquad.Active);
                            _form1.currentSquads = CurrentSquads;
                        }
                    }

                    _campGridLft.RefreshGrids();

                    return;
                }

                //frm.Show();
                //return;
            }

            // Delete
            if (columnName == "DeleteColumn")
            {
                if (MessageBox.Show(
                    "Delete squad \"" + squad.Name + "\" ?",
                    "Confirm delete",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    _form1.currentSquads.Remove(squad);
                    _campGridLft.RefreshGrids();
                }

                return;
            }

        }



        //méthode
        private void Grid_CurrentCellDirtyStateChanged(object sender, EventArgs e)
        {
            var grid = sender as DataGridView;

            if (grid.CurrentCell is DataGridViewCheckBoxCell)
            {
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
            }
        }

        // Vrai pendant le traitement d'un clic sur Player : empêche que le traitement relance l'évènement (scintillement)
        private bool _playerChanging;

        // Seule la colonne Player a changé : on redessine les deux grilles, on ne les reconstruit pas.
        // Pourquoi : RefreshGrids() reconstruit colonnes et données des deux grilles (lent, et ça scintille).
        private void RepaintOobGrids()
        {
            Main_Form.Instance.CampaignView.DataGridViewBlue.Invalidate();
            Main_Form.Instance.CampaignView.DataGridViewRed.Invalidate();
        }

        //méthode
        private void Grid_CellValueChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (_playerChanging)
                return;

            if (e.RowIndex < 0)
                return;

            var grid = sender as DataGridView;

            // colonne "Player"ow.Cells["PlayerColumn"] = new DataGridViewTextBoxCell();
            if (grid.Columns[e.ColumnIndex].Name != "PlayerColumn")
                return;

            var squadTest = grid.Rows[e.RowIndex].DataBoundItem as Squad;

            //if (squadTest == null || !_playableList.Contains(squadTest.Type))
            if (squadTest == null || !_campaignContext.LuaData.PlayableAircraft.Contains(squadTest.Type))
                return;

            var selectedSquad = grid.Rows[e.RowIndex].DataBoundItem as Squad;

            if (selectedSquad == null)
                return;

            //éviter de recalculer quand on décoche
            if (!selectedSquad.Player)
                return;
            // si on coche ce squad, on décoche tous les autres
            selectedSquad = grid.Rows[e.RowIndex].DataBoundItem as Squad;

            if (selectedSquad == null)
                return;

            _playerChanging = true;

            try
            {
                // 🔒 Empêche suppression du dernier Player
                if (!selectedSquad.Player)
                {
                    bool anotherPlayerExists = CurrentCampaignSquads.Any(cs =>
                        (cs.Active != selectedSquad && cs.Active.Player) ||
                        (cs.Init != selectedSquad && cs.Init.Player)
                    );

                    if (!anotherPlayerExists)
                    {
                        MessageBox.Show(
                            "You must select another Player squad first.",
                            "Player required",
                            MessageBoxButtons.OK,
                            MessageBoxIcon.Information
                        );

                        selectedSquad.Player = true;
                        grid.Refresh();
                        return;
                    }

                    return;
                }

                // colonne Player
                if (grid.Columns[e.ColumnIndex].Name != "PlayerColumn")
                    return;

                selectedSquad = grid.Rows[e.RowIndex].DataBoundItem as Squad;

                if (selectedSquad == null)
                    return;

                // uniquement si on coche
                if (selectedSquad.Player)
                {
                    SetSinglePlayerSquad(selectedSquad, false);
                }
                else
                {
                    // protection dernier player (optionnel, tu peux garder ton code actuel)
                    bool anotherPlayerExists = CurrentCampaignSquads.Any(cs =>
                        (cs.Init != selectedSquad && cs.Init.Player) ||
                        (cs.Active != selectedSquad && cs.Active.Player)
                    );

                    if (!anotherPlayerExists)
                    {
                        MessageBox.Show("You must select another Player squad first.");
                        selectedSquad.Player = true;
                        grid.Refresh();
                    }
                }

                // redessine (sans reconstruire les grilles)
                RepaintOobGrids();
            }
            finally
            {
                _playerChanging = false;
            }
        }
        //méthode
        // ⚡ Méthode pour désactiver la case Player pour les avions non jouables
        // ⚡ Méthode pour désactiver la case Player pour les avions non jouables
        private static void Grid_DataBindingComplete(object sender, DataGridViewBindingCompleteEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null) return;

            // Cet événement peut arriver avant que la campagne soit chargée
            // (contexte ou liste des avions jouables encore null) : on ne fait rien.
            var playableAircraft = _campaignContext?.LuaData?.PlayableAircraft;
            if (playableAircraft == null) return;

            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.DataBoundItem is Squad squad)
                {
                    bool playable = playableAircraft.Contains(squad.Type);
                    if (!playable)
                    {
                        // Remplacer la checkbox Player par une cellule texte
                        row.Cells["PlayerColumn"] = new DataGridViewTextBoxCell();
                        row.Cells["PlayerColumn"].ReadOnly = true;
                        row.Cells["PlayerColumn"].Style.BackColor = grid.DefaultCellStyle.BackColor;
                        row.Cells["PlayerColumn"].Style.SelectionBackColor = grid.DefaultCellStyle.BackColor;
                        row.Cells["PlayerColumn"].Value = null;
                    }
                }
            }

            grid.Invalidate(); // demande le redessin (Refresh() forçait un dessin immédiat à chaque évènement : scintillement)
        }

        private void Grid_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null || e.RowIndex < 0 || e.ColumnIndex < 0) return;

            // Squad en défaut (famille encore en doublon) : toute la ligne est colorée,
            // avec une infobulle qui explique pourquoi. Voir IsBugSquad / RefreshDuplicateState.
            Squad rowSquad = grid.Rows[e.RowIndex].DataBoundItem as Squad;

            if (IsBugSquad(rowSquad))
            {
                e.CellStyle.BackColor = Color.FromArgb(255, 232, 190);
                e.CellStyle.SelectionBackColor = Color.FromArgb(255, 205, 130);
                e.CellStyle.SelectionForeColor = Color.Black;

                grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ToolTipText =
                    Parser_OobAir.IsDoublonName(rowSquad.Name)
                    ? "Several squads had the same name, so they were renamed DOUBLON-... "
                      + "Give each one a real name (remove DOUBLON-), then click Save."
                    : "Another squad has the same name. DCE needs unique names. Rename one of them.";
            }

            // colonne Player
            if (grid.Columns[e.ColumnIndex].Name != "PlayerColumn")
                return;

            var squad = grid.Rows[e.RowIndex].DataBoundItem as Squad;
            if (squad == null)
                return;

            var playableAircraft = _campaignContext?.LuaData?.PlayableAircraft;
            if (playableAircraft == null)
                return;

            bool playable = playableAircraft.Contains(squad.Type);

            if (!playable)
            {
                grid.Rows[e.RowIndex].Cells[e.ColumnIndex].ReadOnly = true;
                grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Style.ForeColor =
                    grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Style.BackColor;
                grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Style.SelectionForeColor =
                    grid.Rows[e.RowIndex].Cells[e.ColumnIndex].Style.SelectionBackColor;
            }
        }

        private void Grid_DataError(object sender, DataGridViewDataErrorEventArgs e)
        {
            e.ThrowException = false;
        }


        // 🔧 Nettoie les events pour éviter les duplications
        // Pourquoi : sinon les anciennes instances restent abonnées aux grids du Main_Form
        private void UnregisterGrid(DataGridView grid)
        {
            grid.CellMouseDown -= Grid_CellMouseDown;
            grid.CellValueChanged -= Grid_CellValueChanged;
            grid.CurrentCellDirtyStateChanged -= Grid_CurrentCellDirtyStateChanged;
            grid.DataError -= Grid_DataError;
            grid.CellFormatting -= Grid_CellFormatting;
        }
        // 🔧 Se désabonne quand la fenêtre est fermée
        // Pourquoi : empêcher les handlers fantômes
        private void CampaignEdit_FormClosed(object sender, FormClosedEventArgs e)
        {
            UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewBlue);
            UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewRed);
        }

        //// 🔧 Nettoyage manuel des events
        //// Pourquoi : éviter accumulation des handlers sur Main_Form
        //protected override void Dispose(bool disposing)
        //{
        //    if (disposing)
        //    {
        //        UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewBlue);
        //        UnregisterGrid(Main_Form.Instance.CampaignView.DataGridViewRed);
        //    }

        //    base.Dispose(disposing);
        //}

        // Garantit qu'il n'y a qu'un seul squad Player dans la campagne
        // Pourquoi : centraliser toute la logique (Init + Active)
        // refresh = false : l'appelant s'occupe lui-même de redessiner (clic sur la case Player de la grille)
        public void SetSinglePlayerSquad(Squad selectedSquad, bool refresh = true)
        {
            if (selectedSquad == null)
                return;

            foreach (var cs in CurrentCampaignSquads)
            {
                if (cs.Init != null)
                    cs.Init.Player = false;

                if (cs.Active != null)
                    cs.Active.Player = false;
            }

            // Active uniquement celui sélectionné
            selectedSquad.Player = true;

            if (refresh)
                _campGridLft.RefreshGrids();
        }


        public void modifiedCampaign(string pathFile, string pathFileBackup, string folderName, bool showMessage = true)
        {
            //sauvegarde la fichier oob_air_init pour éviter de l'écraser et le réutiliser si pb
            if (pathFileBackup != null && !File.Exists(pathFileBackup))
            {
                try
                {
                    File.Copy(pathFile, pathFileBackup, true);
                }
                catch (IOException iox)
                {
                    FormUtils.ShowErrorMessage(iox.Message);
                    //MessageBox.Show(iox.Message, "Info");
                }
            }
            //Main_Form.groupBoxCampEdit.Text = nameCamp;

            string[,,,] TEMPtableOobAirBBB = new string[3, 100, 100, 4];

            TEMPtableOobAirBBB = PublicTable.tableOobAiriNIT;


            //active l'unité du squad sélectionné
            foreach (var squad in List_oob_air_Manager.List_oob_air)
            {

                if (squad.Player)
                {
                    squad.Squad_Inactive = false;
                }
            }

            ////ecrit les Class de tous les squad dans le fichier oob_air
            //FormUtils.WriteListClassSquadsToFile(pathFile, folderName);

            if (!List_oob_air_Manager.List_oob_air.Any())
            {
                MessageBox.Show("No squads to save.");
                return;
            }
            // REF: FormMain - remplacer modifiedCampaign
            Saver_Campaign.Save(pathFile, pathFileBackup, folderName);

            if (folderName == "Init") CampaignExporter.AutoWriteDownloadList(ParamCampaignSelected.NameCampaign);

            if (showMessage)
                MessageBox.Show("Changes saved.", "Report");
        }

        // Sauve les priorités des Targets modifiées dans le fichier Lua correspondant
        // à l'état actuellement affiché (Init ou Active).
        private void SaveTargetsPriorities()
        {
            string folderName = Main_Form.Instance.CampaignView.IsOobInit ? "Init" : "Active";

            if (folderName == "Init")
            {
                string pathFile = Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns",
                    _campaignName, "Init", "targetlist_init.lua");
                Saver_TargetList.SaveInit(pathFile, _campaignContext.Targets);
            }
            else
            {
                string pathFile = Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns",
                    _campaignName, "Active", "targetlist.lua");
                Saver_TargetList.SaveActive(pathFile, _campaignContext.Targets);
            }

            MessageBox.Show("Changes saved.", "Report");
        }

        public void buttonSaveChgtCampaign_Click(object sender, EventArgs e)
        {
            // Onglets Targets Blue/Red : on sauve les priorités et on s'arrête là,
            // le reste de la méthode (squads oob_air) ne les concerne pas.
            var selectedTab = Main_Form.Instance.CampaignView.CampaignTab.SelectedTab;
            if (selectedTab == Main_Form.Instance.CampaignView.tabPageTargetsBlue ||
                selectedTab == Main_Form.Instance.CampaignView.tabPageTargetsRed)
            {
                SaveTargetsPriorities();
                return;
            }

            string pathFileBackup = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Init\oob_air_init_backup_DTT.lua";

            string pathFile = "";
            string FolderName = "";

            if (Main_Form.Instance.CampaignView.IsOobInit)
            {
                pathFile = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Init\oob_air_init.lua";
                FolderName = "Init";
            }
            else if (Main_Form.Instance.CampaignView.IsOobActive)
            {
                pathFile = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Active\oob_air.lua";

                FolderName = "Active";
            }

            FormUtils.LogRegister("buttonSaveChgtCampaign_Click pathFile: " + pathFile + ", pathFileBackup: " + pathFileBackup + ", FolderName: " + FolderName);

            // Le backup est celui du fichier Init : on ne l'utilise jamais pour sauver Active
            modifiedCampaign(pathFile, FolderName == "Init" ? pathFileBackup : null, FolderName);

            // Des noms de squads ont changé (doublons renommés, ou renommage dans l'éditeur) :
            // l'autre fichier doit suivre, sinon Init et Active n'auraient plus les mêmes noms.
            if (Parser_OobAir.NamesTouched)
            {
                string otherFolder = FolderName == "Init" ? "Active" : "Init";
                string otherFile = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign
                    + (otherFolder == "Init" ? @"\Init\oob_air_init.lua" : @"\Active\oob_air.lua");

                if (File.Exists(otherFile))
                    modifiedCampaign(otherFile, otherFolder == "Init" ? pathFileBackup : null, otherFolder, false);

                Parser_OobAir.NamesTouched = false;
            }

            // Recherche le squad actuellement marqué Player = true
            Squad playerSquad = _form1.currentSquads.FirstOrDefault(s => s.Player);

            // Si aucun squad player trouvé, on ne fait rien
            if (playerSquad != null && !string.IsNullOrEmpty(playerSquad.Type))
            {
                string newType = playerSquad.Type;

                // Planescreen du type ET du pays (voir CampaignGridLeft.FindPlaneScreen), recopié tout de suite sur l'image de la campagne
                string imagePath = CampaignGridLeft.FindPlaneScreen(ParamCampaignSelected.NameCampaign, newType, playerSquad.Country,
                    _form1.currentSquads.Select(s => s.Country));

                _campGridLft.ApplyPlaneScreen(ParamCampaignSelected.NameCampaign, imagePath, true);

                for (int i = 0; i < _form1.dataGridViewCampaigns.Rows.Count; i++)
                {
                    string rowName = _form1.dataGridViewCampaigns.Rows[i].Cells["Name"].Value?.ToString();

                    if (rowName == ParamCampaignSelected.NameCampaign)
                    {
                        // Met à jour la colonne Aircraft
                        _form1.dataGridViewCampaigns.Rows[i].Cells["Aircraft"].Value = newType;

                        // Met à jour aussi l'image si un planescreen convient
                        if (imagePath != null)
                        {
                            using (var temp = Image.FromFile(imagePath))
                            {
                                _form1.dataGridViewCampaigns.Rows[i].Cells["Image"].Value = new Bitmap(temp);
                            }
                        }

                        break;
                    }
                }
            }

            PublicTable.errorTable.Clear();
            Main_Form.Instance.CampaignView.textBox_Bugs.Text = "";
            Main_Form.Instance.CampaignView.tabPage12.Text = "Bugs";

        }

        //public void buttonSaveActive_Click(object sender, EventArgs e)
        //{
        //    string pathFile = _form1.textBox_SavedGames.Text + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Active\oob_air.lua";

        //    modifiedCampaign(pathFile, null, "Active");

        //    PublicTable.errorTable.Clear();
        //    _form1.textBox_Bugs.Text = "";
        //    _form1.tabPage12.Text = "Bugs";

        //    //CampaignEdit1(sender, e, pathFile, groupBoxCampEdit.Text);
        //}

        public void buttonResetBackup_Click(object sender, EventArgs e)
        {
            // Initializes the variables to pass to the MessageBox.Show method.
            string message = "Do you really want to go back to the original values?";
            string caption = "Caution";
            MessageBoxButtons buttons = MessageBoxButtons.YesNo;
            DialogResult result;

            // Displays the MessageBox.
            result = MessageBox.Show(message, caption, buttons);
            if (result == System.Windows.Forms.DialogResult.Yes)
            {
                string pathFileBackup = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Init\oob_air_init_backup_DTT.lua";
                string pathFile = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Init\oob_air_init.lua";
                //string pathFile = _form1.textBox_SavedGames.Text + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign + @"\Init\oob_air_initCLONE.lua";

                //sauvegarde la fichier oob_air_init pour éviter de l'écraser et le réutiliser si pb
                if (File.Exists(pathFileBackup))
                {
                    try
                    {
                        File.Copy(pathFileBackup, pathFile, true);
                    }
                    catch (IOException iox)
                    {
                        //MessageBox.Show(iox.Message, "Info");
                        FormUtils.ShowErrorMessage(iox.Message);
                    }
                }
            }

            // Remplacez l'appel statique CampaignEdit.LoadSquads(); par un appel sur l'instance CurrentCampaignEdit
            if (this != null)
            {
                this.LoadSquads(false);
            }


            string path = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + ParamCampaignSelected.NameCampaign;

        }

    }
}
