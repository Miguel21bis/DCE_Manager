// Fichier à remplacer : FormSquadEdit.cs
// But : remplir automatiquement la grande fenêtre avec toutes les données du squad.
// Pourquoi : permettre d'afficher et modifier immédiatement toutes les variables connues et futures.

using System;
using System.Collections;

//using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Reflection;

//using System.Web.UI.WebControls;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    public partial class SquadEdit_Form : Form
    {
        public Squad EditedSquad { get; private set; }

        private readonly CampaignContext _campaignContext;

        // Cette liste mémorise les contrôles dynamiques des tâches.
        // Pourquoi : récupérer facilement les valeurs lors du Save.
        private readonly List<TaskRow> _taskRows = new List<TaskRow>();

        // Cette liste mémorise les contrôles dynamiques des variables additionnelles.
        // Pourquoi : permettre plus tard d'éditer également les nouvelles variables Lua.
        private readonly List<AdditionalRow> _additionalRows = new List<AdditionalRow>();

        private bool _isRefreshingCallsign;

        private readonly bool _isActiveVersion;
        // Vrai pendant le remplissage initial des contrôles.
        // Pourquoi : éviter que l'ouverture du form écrase le roster de la campagne.
        private bool _isLoading;

        // A changer a chaque envoi de fichier : permet de voir dans le log quelle version du form tourne vraiment
        private const string BuildTag = "SquadEdit build 2026-12-14 a";

        // On édite une COPIE du squad (EditedSquad). L'original (celui de la campagne en mémoire) n'est modifié qu'au clic sur Save.
        // null en mode clone : le clone est alors le résultat, rendu à l'appelant.
        private Squad _original;

        // Vrai dès que l'utilisateur a changé quelque chose (sert à demander confirmation à la fermeture)
        private bool _dirty;

        // Vrai pendant la construction de la zone des tâches (les NumericUpDown déclenchent ValueChanged en se remplissant)
        private bool _building;

        // Vrai quand on ferme avec Cancel : pas de question
        private bool _discard;

        // Vrai depuis les onglets OOB : Save ecrit tout de suite le fichier (la carte, elle, a son propre Save)
        private bool _writeNow;
        private bool _newClone;      // squad tout juste clone : il faut l'ecrire dans Init et dans Active

        private Button _btnSave;
        private Button _btnCancel;


        // Event déclenché à chaque modification importante du squad
        public event Action SquadUpdated;



        //CONSTRUCTEUR
        public SquadEdit_Form(Squad squad, CampaignContext campaignContext, bool cloneMode = false, String txt="")
        {
            // Un squad null n'a aucun sens ici.
            // Pourquoi : mieux vaut refuser tout de suite que construire une Form à moitié initialisée.
            if (squad == null)
                throw new ArgumentNullException(nameof(squad),
                    "SquadEdit_Form : squad null (version Init/Active inexistante ?)");

            InitializeComponent();

            FormUtils.LogRegister("SquadEdit_Form | " + BuildTag + " | squad=" + squad.Name + " | type=" + squad.Type + " | version=" + squad.FolderFile);

            // Affichage barré des bases inactives
            // Pourquoi : rendre visuellement cohérentes toutes les listes de bases
            comboBoxBase.DrawMode = DrawMode.OwnerDrawFixed;
            comboBoxBase.DrawItem += ComboBoxBase_DrawItem;

            comboBox_All_bases.DrawMode = DrawMode.OwnerDrawFixed;
            comboBox_All_bases.DrawItem += ComboBoxBase_DrawItem;

            listBoxBasesAlternat.DrawMode = DrawMode.OwnerDrawFixed;
            listBoxBasesAlternat.DrawItem += ListBoxBasesAlternat_DrawItem;

            // Couleurs des livrees : noir = officielle, bleu = custom (Saved Games), orange = introuvable (liste de droite)
            // Tooltip = chemin complet du dossier
            comboBox_AddSkin.DrawMode = DrawMode.OwnerDrawFixed;
            comboBox_AddSkin.DrawItem += ComboBoxSkin_DrawItem;
            comboBox_AddSkin.TextChanged += ComboBoxSkin_TextChanged;
            comboBox_AddSkin.DropDownClosed += (s, e) => _liveryToolTip.Hide(comboBox_AddSkin);

            listBox_Livery.DrawMode = DrawMode.OwnerDrawFixed;
            listBox_Livery.DrawItem += ListBoxLivery_DrawItem;
            listBox_Livery.MouseMove += ListBoxLivery_MouseMove;

            Disposed += (s, e) => { _liveryToolTip.Dispose(); _taskToolTip.Dispose(); };

            _campaignContext = campaignContext;

            _isActiveVersion = squad.FolderFile == "Active";

            // On clone le squad pour éviter de modifier l'original avant Save.
            // Pourquoi : l'utilisateur peut encore annuler.
            _original = cloneMode ? null : squad;
            EditedSquad = cloneMode ? CloneSquad(squad) : MakeWorkingCopy(squad);

            _writeNow = !cloneMode && (txt == "EditColumn" || txt == "CloneLive") && campaignContext?.CampaignEditRef != null;
            _newClone = txt == "CloneLive";

            // Abonnement APRÈS l'affectation de EditedSquad.
            // Pourquoi : le handler s'en sert, il ne doit jamais tomber sur un null.
            textBoxName.TextChanged += (s, e) =>
            {
                if (EditedSquad == null || _isLoading)
                    return;

                EditedSquad.Name = textBoxName.Text.Trim();
                EditedSquad.DisplayName = textBoxName.Text.Trim();
                MarkChanged();
            };

            Text = cloneMode
            ? "Clone Squad - " + EditedSquad.DisplayName
            : "Edit Squad - " + EditedSquad.DisplayName + " (" + squad.FolderFile + ")";     // Init ou Active

            // ---- Donnees Lua fraiches + taches du squad alignees sur le type (ajout 2026-12-20) ----
            // Pourquoi : le Lua est garde en memoire ; apres une correction (mod, scriptsMod) _campaignContext.LuaData peut etre perime,
            // et le squad garde alors les taches "larges" d'avant. Ici on relit (Load ne relance le Lua que si un fichier a change)
            // puis on aligne les taches de la copie de travail sur celles du type. L'original n'est touche qu'au Save.
            try
            {
                if (_campaignContext != null && !string.IsNullOrEmpty(_campaignContext.CampaignName))
                {
                    CampaignLuaData fresh = new CampaignLuaLoader().Load(_campaignContext.CampaignName);
                    if (fresh != null && !ReferenceEquals(fresh, _campaignContext.LuaData))
                    {
                        _campaignContext.LuaData = fresh;
                        FormUtils.LogRegister("SquadEdit_Form | donnees Lua rechargees (celles du contexte etaient perimees)");
                    }
                }

                Dictionary<string, List<string>> typeMap = _campaignContext?.LuaData?.TaskByPlane;
                List<string> typeTasks;

                if (typeMap != null && !string.IsNullOrEmpty(EditedSquad.Type) && typeMap.TryGetValue(EditedSquad.Type, out typeTasks))
                {
                    if (EditedSquad.Tasks == null)
                        EditedSquad.Tasks = new Dictionary<string, bool>();
                    if (EditedSquad.TasksCoef == null)
                        EditedSquad.TasksCoef = new Dictionary<string, double>();

                    var offeredTasks = new HashSet<string>(typeTasks);

                    // Taches decochees que le type ne propose pas : retirees (Spotter, Escort Jammer sont inventees par DCE : gardees)
                    List<string> toDrop = EditedSquad.Tasks
                        .Where(k => !k.Value && !offeredTasks.Contains(k.Key) && !LoadoutAlerts.IsFreeTask(k.Key))
                        .Select(k => k.Key)
                        .ToList();

                    foreach (string t in toDrop)
                    {
                        EditedSquad.Tasks.Remove(t);
                        EditedSquad.TasksCoef.Remove(t);
                    }

                    // Taches proposees par le type et absentes du squad : ajoutees decochees, coef 1
                    int addedCount = 0;
                    foreach (string t in offeredTasks)
                    {
                        if (EditedSquad.Tasks.ContainsKey(t))
                            continue;

                        EditedSquad.Tasks[t] = false;
                        if (!EditedSquad.TasksCoef.ContainsKey(t))
                            EditedSquad.TasksCoef[t] = 1.0;
                        addedCount++;
                    }

                    // Cochees mais non proposees : on ne touche pas (elles s'affichent en orange "not offered !")
                    FormUtils.LogRegister("SquadEdit_Form | taches alignees | type=" + EditedSquad.Type
                        + " | proposees=" + string.Join(",", offeredTasks.OrderBy(t => t))
                        + " | retirees=" + string.Join(",", toDrop) + " | ajoutees=" + addedCount);
                }
                else
                {
                    FormUtils.LogRegister("SquadEdit_Form | taches : type '" + EditedSquad.Type + "' absent de TaskByPlane, rien n'est masque ni aligne");
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | rechargement Lua / taches : " + ex.Message);
            }

            LoadStaticLists();

            _isLoading = true;
            FillControls();
            BuildGenericTables();
            BuildBase();
            BuildBasesAlternative();
            RefreshCallsignList();
            comboBoxCountry.SelectedIndexChanged += comboBoxCountry_SelectedIndexChanged;
            BuildParkingId();
            BuildLiveryArea();
            FormUtils.LogRegister("SquadEdit_Form | constructeur : avant RefreshLiveryChoices | type=" + EditedSquad.Type
                + " | livrees deja dans le squad=" + (EditedSquad.Livery == null ? 0 : EditedSquad.Livery.Count));
            RefreshLiveryChoices();
            FormUtils.LogRegister("SquadEdit_Form | constructeur : apres RefreshLiveryChoices | items ComboBox=" + comboBox_AddSkin.Items.Count);
            BuildLiveryModex();
            BuildTasksArea();
            BuildScoreArea();
            BuildSaveCancelButtons();

            // _isLoading reste vrai pendant toute la construction : rien de ce qui se remplit ici ne compte comme une modification
            _isLoading = false;
            FormUtils.LogRegister("SquadEdit_Form | constructeur termine | " + BuildTag + " | LiveryFinder = " + LiveryFinder.BuildTag);


        }

        // Cette fonction crée une copie manuelle du squad.
        // Pourquoi : éviter que le mode clone modifie le squad original.
        private Squad CloneSquad(Squad source)
        {
            // Clone de base automatique
            // Pourquoi : éviter de recopier chaque propriété manuellement
            Squad clone = source.Clone();

            // -------------------------------------------------
            // Copie profonde des collections
            // Pourquoi : éviter que clone et original partagent les mêmes références
            // -------------------------------------------------

            clone.BaseAlternative = source.BaseAlternative != null
                ? new List<string>(source.BaseAlternative)
                : new List<string>();

            clone.Tasks = source.Tasks != null
                ? new Dictionary<string, bool>(source.Tasks)
                : new Dictionary<string, bool>();

            clone.TasksCoef = source.TasksCoef != null
                ? new Dictionary<string, double>(source.TasksCoef)
                : new Dictionary<string, double>();

            clone.Roster = source.Roster != null
                ? new Dictionary<string, object>(source.Roster)
                : new Dictionary<string, object>();

            clone.Score = source.Score != null
                ? new Dictionary<string, object>(source.Score)
                : new Dictionary<string, object>();

            clone.AdditionalProperties = source.AdditionalProperties != null
                ? new Dictionary<string, object>(source.AdditionalProperties)
                : new Dictionary<string, object>();

            clone.parking_id = source.parking_id != null
                ? new Dictionary<string, object>(source.parking_id)
                : new Dictionary<string, object>();

            clone.Livery = source.Livery != null
                ? new Dictionary<int, string>(source.Livery)
                : new Dictionary<int, string>();

            clone.LiveryModex = source.LiveryModex != null
                ? new Dictionary<int, string>(source.LiveryModex)
                : new Dictionary<int, string>();

            // -------------------------------------------------
            // Nouveau nom unique
            // Pourquoi : éviter conflits Lua/DCE
            // -------------------------------------------------

            clone.Name = GenerateCloneName(source.Name);
            clone.DisplayName = clone.Name;

            // -------------------------------------------------
            // Nouvel ID unique
            // Pourquoi : DCE utilise IdSquad comme identifiant interne
            // -------------------------------------------------

            clone.IdSquad = GenerateNewSquadId();

            // -------------------------------------------------
            // Le clone ne doit pas être Player par défaut
            // Pourquoi : éviter plusieurs Player squads
            // -------------------------------------------------

            clone.Player = false;

            return clone;
        }

        // Génère un nom de clone unique
        // Pourquoi : éviter les doublons dans la campagne
        private string GenerateCloneName(string baseName)
        {
            string candidate = baseName + "_Copy";
            int index = 1;

            var existingNames = _campaignContext.CampaignEditRef
                .CurrentCampaignSquads
                .SelectMany(s => new[] { s.Active, s.Init })
                .Where(s => s != null)
                .Select(s => s.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            while (existingNames.Contains(candidate))
            {
                candidate = baseName + "_Copy" + index;
                index++;
            }

            return candidate;
        }

        // Génère un nouvel IdSquad unique
        // Pourquoi : éviter collisions entre squads
        private int GenerateNewSquadId()
        {
            var usedIds = _campaignContext.CampaignEditRef
                .CurrentCampaignSquads
                .SelectMany(s => new[] { s.Active, s.Init })
                .Where(s => s != null)
                .Select(s => s.IdSquad);

            if (!usedIds.Any())
                return 1;

            return usedIds.Max() + 1;
        }

        // Cette fonction remplit les listes connues des ComboBox.
        // Pourquoi : proposer directement les choix possibles à l'utilisateur.
        private void LoadStaticLists()
        {

            comboBoxCountry.Items.Clear();

            if (_campaignContext != null &&
                _campaignContext.LuaData != null &&
                _campaignContext.LuaData.Country != null)
            {
                comboBoxCountry.Items.AddRange(
                    _campaignContext.LuaData.Country.ToArray()
                );
            }

            comboBoxType.Items.Clear();

            if (_campaignContext != null &&
                _campaignContext.LuaData != null &&
                _campaignContext.LuaData.AllPlaneHeli != null)
            {
                // avions puis hélicoptères, noms propres (le nom du fichier reste dans la zone de texte)
                Campaign_Edit_Grid_Sort.ReadModFolders();
                comboBoxType.Items.AddRange(Campaign_Edit_Grid_Sort.SortTypes(_campaignContext.LuaData.AllPlaneHeli).ToArray());
            }

            // La liste montre le nom propre à gauche et l'étiquette (VWV / VSN / M) à droite
            comboBoxType.DrawMode = DrawMode.OwnerDrawFixed;
            comboBoxType.DropDownWidth = Math.Max(comboBoxType.Width, 260);
            comboBoxType.DrawItem -= comboBoxType_DrawItem;
            comboBoxType.DrawItem += comboBoxType_DrawItem;

        }



        private void BuildBase()
        {
            comboBoxBase.BeginUpdate();


            comboBoxBase.Items.Clear();

            if (_campaignContext != null &&
                _campaignContext.Airbases != null)
            {
                IEnumerable<AirbaseInfo> bases = _campaignContext.Airbases.Values;

                // Si le squad a un side connu, on filtre la liste.
                if (!string.IsNullOrEmpty(EditedSquad.SideString))
                {
                    bases = bases.Where(a =>
                        string.Equals(a.Side, EditedSquad.SideString,
                            StringComparison.OrdinalIgnoreCase));
                }

                foreach (AirbaseInfo airbase in bases.OrderBy(a => a.Name))
                {
                    comboBoxBase.Items.Add(airbase.Name);
                    comboBox_All_bases.Items.Add(airbase.Name);
                }
            }

            // On garde la base actuelle visible même si elle n'est plus dans la liste.
            if (!string.IsNullOrEmpty(EditedSquad.Base))
            {
                if (!comboBoxBase.Items.Contains(EditedSquad.Base))
                {
                    comboBoxBase.Items.Add(EditedSquad.Base);
                }

                comboBoxBase.SelectedItem = EditedSquad.Base;
            }

            comboBoxBase.EndUpdate();
        }


        // Cette fonction charge les propriétés simples du squad dans les contrôles.
        // Pourquoi : préremplir immédiatement la fenêtre d'édition.
        private void FillControls()
        {
            textBoxName.Text = EditedSquad.Name;

            comboBoxType.Text = EditedSquad.Type;
            UpdateTypeBadge();
            comboBoxCountry.Text = EditedSquad.Country;
            comboBoxBase.Text = EditedSquad.Base;
            comboBoxSkill.Text = EditedSquad.Skill;

            checkBoxPlayer.Checked = EditedSquad.Player;
            checkBox_HumainOnly.Checked = EditedSquad.HumainOnly;
            checkBoxActive.Checked = EditedSquad.Squad_Active;

            numericNumber.Value = EditedSquad.Number;
            numericReserve.Value = EditedSquad.Reserve;

            textBox_ModexNb_Min.Text = EditedSquad.SideNumberMin.ToString();
            textBox_ModexNb_Max.Text = EditedSquad.SideNumberMax.ToString();
        }


        //***********************BASE ALT START

        // Synchronise Base + BaseAlternative depuis la ListBox
        // Pourquoi : garder une logique unique et cohérente partout
        private void SyncBases()
        {
            List<string> bases = listBoxBasesAlternat.Items
                .Cast<object>()
                .Select(x => x.ToString())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // -------------------------------------------------
            // Base principale = première base ACTIVE
            // -------------------------------------------------

            string activeBase = bases
                .FirstOrDefault(b => !IsAirbaseInactive(b));

            EditedSquad.Base = activeBase;

            // -------------------------------------------------
            // BaseAlternative
            // -------------------------------------------------

            if (bases.Count <= 1)
            {
                EditedSquad.BaseAlternative = new List<string>();
            }
            else
            {
                EditedSquad.BaseAlternative = new List<string>(bases);
            }

            // -------------------------------------------------
            // Refresh combo base
            // -------------------------------------------------

            comboBoxBase.SelectedItem = EditedSquad.Base;

            MarkChanged();
        }

        // Cette fonction remplit la ListBox des bases alternatives.
        // Pourquoi : afficher uniquement les bases de repli (sans la base principale).
        // Cette fonction remplit la ListBox des bases possibles.
        // Pourquoi : afficher la vraie liste priorisée des bases.
        private void BuildBasesAlternative()
        {
            listBoxBasesAlternat.Items.Clear();

            // -------------------------------------------------
            // Cas multi-bases
            // -------------------------------------------------

            if (EditedSquad.BaseAlternative != null
                && EditedSquad.BaseAlternative.Count > 0)
            {
                foreach (string airbase in EditedSquad.BaseAlternative)
                {
                    listBoxBasesAlternat.Items.Add(airbase);
                }

                return;
            }


        }
        // Ajoute une base alternative depuis la comboBox_All_bases.
        // Pourquoi : permettre d'ajouter une base de repli sans doublon ni incohérence.
        private void button_base_plus_Click(object sender, EventArgs e)
        {
            string selectedBase = comboBox_All_bases.SelectedItem as string;

            if (string.IsNullOrEmpty(selectedBase))
                return;

            // Interdit : doublon
            foreach (var item in listBoxBasesAlternat.Items)
            {
                if (string.Equals(item.ToString(), selectedBase, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            // -------------------------------------------------
            // Transition mono-base -> multi-bases
            // -------------------------------------------------

            if (listBoxBasesAlternat.Items.Count == 0
                && !string.IsNullOrWhiteSpace(EditedSquad.Base))
            {
                listBoxBasesAlternat.Items.Add(EditedSquad.Base);
            }

            listBoxBasesAlternat.Items.Add(selectedBase);

            SyncBases();

        }
        // Supprime la base alternative sélectionnée.
        // Pourquoi : permettre de retirer une base de repli.
        // Supprime la base sélectionnée.
        // Pourquoi : maintenir automatiquement les priorités cohérentes.
        private void buttonBaseMoins_Click(object sender, EventArgs e)
        {
            int index = listBoxBasesAlternat.SelectedIndex;

            if (index >= 0)
            {
                listBoxBasesAlternat.Items.RemoveAt(index);

                SyncBases();
            }
        }
        // Remonte la base sélectionnée d'un cran.
        // Pourquoi : modifier la priorité des bases de repli.
        private void button_Base_Haut_Click(object sender, EventArgs e)
        {
            int index = listBoxBasesAlternat.SelectedIndex;

            if (index > 0)
            {
                object item = listBoxBasesAlternat.Items[index];

                listBoxBasesAlternat.Items.RemoveAt(index);
                listBoxBasesAlternat.Items.Insert(index - 1, item);

                listBoxBasesAlternat.SelectedIndex = index - 1;
            }
            SyncBases();
        }
        // Descend la base sélectionnée d'un cran.
        // Pourquoi : modifier la priorité des bases de repli.
        private void button_Base_Down_Click(object sender, EventArgs e)
        {
            int index = listBoxBasesAlternat.SelectedIndex;

            if (index >= 0 && index < listBoxBasesAlternat.Items.Count - 1)
            {
                object item = listBoxBasesAlternat.Items[index];

                listBoxBasesAlternat.Items.RemoveAt(index);
                listBoxBasesAlternat.Items.Insert(index + 1, item);

                listBoxBasesAlternat.SelectedIndex = index + 1;
            }
            SyncBases();
        }
        // Quand la base principale change.
        // Pourquoi : déplacer cette base en priorité 0.
        private void comboBoxBase_SelectedIndexChanged(object sender, EventArgs e)
        {
            string newBase = comboBoxBase.SelectedItem as string;

            if (string.IsNullOrWhiteSpace(newBase))
                return;

            // -------------------------------------------------
            // Cas mono-base
            // -------------------------------------------------

            if (listBoxBasesAlternat.Items.Count == 0)
            {
                EditedSquad.Base = newBase;

                MarkChanged();

                return;
            }

            // -------------------------------------------------
            // Retire ancienne occurrence
            // -------------------------------------------------

            for (int i = listBoxBasesAlternat.Items.Count - 1; i >= 0; i--)
            {
                if (string.Equals(
                    listBoxBasesAlternat.Items[i].ToString(),
                    newBase,
                    StringComparison.OrdinalIgnoreCase))
                {
                    listBoxBasesAlternat.Items.RemoveAt(i);
                }
            }

            // -------------------------------------------------
            // Insère en priorité 0
            // -------------------------------------------------

            listBoxBasesAlternat.Items.Insert(0, newBase);

            listBoxBasesAlternat.SelectedIndex = 0;

            SyncBases();
        }

        //***********************
        //***********************BASE ALT FIN



        //***********************
        //***********************ParkingId START

        private void BuildParkingId()
        {
            listBox_ParkingId.Items.Clear();

            if (EditedSquad.parking_id == null)
                return;

            foreach (var kvp in EditedSquad.parking_id)
            {
                string key = kvp.Key;
                List<int> values = ConvertToIntList(kvp.Value);

                listBox_ParkingId.Items.Add(FormatParkingDisplay(key, values));
            }
        }
        private List<int> ConvertToIntList(object value)
        {
            var list = new List<int>();

            if (value is IEnumerable<object> objList)
            {
                foreach (var v in objList)
                    list.Add(Convert.ToInt32(v));
            }
            else if (value is IEnumerable enumerable)
            {
                foreach (var v in enumerable)
                    list.Add(Convert.ToInt32(v));
            }

            return list;
        }
        private string FormatParkingDisplay(string key, List<int> values)
        {
            string prefix = string.IsNullOrEmpty(key) ? "_" : key;

            if (values.Count == 2)
            {
                int a = values[0];
                int b = values[1];
                return $"{prefix} : {a} to {b}";
            }

            return $"{prefix} : " + string.Join(",", values);
        }

        private void button_ParkingId_Add_Click(object sender, EventArgs e)
        {
            string prefix = textBox_ParkingId_Prefix.Text.Trim();
            string intText = textBox_ParkingId_Int.Text.Trim();

            if (string.IsNullOrEmpty(intText))
                return;

            // Parse les valeurs séparées par virgule
            List<int> values = intText
                .Split(new[] { '.',',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(v => Convert.ToInt32(v))
                .ToList();

            if (EditedSquad.parking_id == null)
                EditedSquad.parking_id = new Dictionary<string, object>();

            // Si la clé existe déjà → on fusionne
            if (EditedSquad.parking_id.ContainsKey(prefix))
            {
                var existing = ConvertToIntList(EditedSquad.parking_id[prefix]);
                existing.AddRange(values);
                existing = existing.Distinct().OrderBy(v => v).ToList();
                EditedSquad.parking_id[prefix] = existing;
            }
            else
            {
                EditedSquad.parking_id[prefix] = values;
            }

            BuildParkingId();

            textBox_ParkingId_Prefix.Clear();
            textBox_ParkingId_Int.Clear();
        }

        // Supprime la ParkingId sélectionnée.
        // Pourquoi : permettre de retirer un ParkingId
        private void button_ParkingId_Remove_Click(object sender, EventArgs e)
        {
            int index = listBox_ParkingId.SelectedIndex;
            if (index < 0)
                return;

            string line = listBox_ParkingId.Items[index].ToString();

            string key = line.Split(':')[0].Trim();
            if (key == "_") key = "";

            if (EditedSquad.parking_id.ContainsKey(key))
                EditedSquad.parking_id.Remove(key);

            BuildParkingId();
        }

        //***********************
        //***********************ParkingId END


        private void comboBox_Callsign_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isRefreshingCallsign)
                return;

            var selected = comboBox_Callsign.SelectedItem as string;

            if (selected == "Automatic")
            {
                EditedSquad.Callsign = null;
            }
            else
            {
                EditedSquad.Callsign = selected;
            }

            MarkChanged();
        }


        // Construit la liste des liveries.
        // Pourquoi : affichage simple + cohérent avec les autres listes.
        private void BuildLiveryArea()
        {
            listBox_Livery.Items.Clear();
            comboBox_LiveryM.Items.Clear();

            var dict = NormalizeLivery();

            foreach (var entry in dict.OrderBy(x => x.Key))
            {
                listBox_Livery.Items.Add(entry.Value);
                comboBox_LiveryM.Items.Add(entry.Value);
            }
        }

        // Convertit Livery en Dictionary<int,string> sûr.
        // Pourquoi : garantir un format unique partout.
        private Dictionary<int, string> NormalizeLivery()
        {
            if (EditedSquad.Livery == null)
            {
                EditedSquad.Livery = new Dictionary<int, string>();
            }

            return EditedSquad.Livery;
        }

        // Remplit la ComboBox des livrées trouvées sur le disque pour le type d'avion actuel
        // Pourquoi : proposer les livrées existantes au lieu de les taper à la main
        private List<LiveryChoice> _liveryChoices = new List<LiveryChoice>();

        // Couleurs : noir = livree officielle du jeu, bleu = livree de tiers (Saved Games), orange = introuvable sur le disque
        private static readonly Color LiveryColorCustom = Color.RoyalBlue;
        private static readonly Color LiveryColorMissing = Color.DarkOrange;

        private readonly ToolTip _liveryToolTip = new ToolTip();

        // Explications des tâches grisées (pas de loadout)
        private readonly ToolTip _taskToolTip = new ToolTip();
        private int _liveryListHoverIndex = -1;

        // Livree trouvee sur le disque pour ce nom (null = pas trouvee)
        private LiveryChoice FindLiveryChoice(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return null;

            return _liveryChoices.FirstOrDefault(c => string.Equals(c.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        // Texte du tooltip pour une livree
        private static string LiveryTip(LiveryChoice choice)
        {
            return (choice.Official ? "Official livery" : "Custom livery (Saved Games)") + "\n" + choice.Path;
        }

        // Dessin d'une ligne de la ComboBox d'ajout : noir = officielle, bleu + "(custom)" = Saved Games
        private void ComboBoxSkin_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;

            ComboBox combo = (ComboBox)sender;
            string name = combo.Items[e.Index]?.ToString() ?? "";
            LiveryChoice choice = FindLiveryChoice(name);

            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;

            e.DrawBackground();

            // Ligne selectionnee : on garde la couleur du systeme (texte blanc sur fond bleu), sinon illisible
            Color color = e.ForeColor;
            string text = name;

            if (choice != null && !choice.Official)
            {
                text = name + " (custom)";
                if (!selected)
                    color = LiveryColorCustom;
            }

            TextRenderer.DrawText(e.Graphics, text, e.Font, e.Bounds, color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);

            e.DrawFocusRectangle();

            // Tooltip du chemin complet pendant que la liste est deployee
            if (selected && choice != null && combo.DroppedDown)
                _liveryToolTip.Show(LiveryTip(choice), combo, combo.Width + 4, 0, 5000);
        }

        // Texte saisi ou choisi : tooltip fixe sur la ComboBox si la livree est connue
        private void ComboBoxSkin_TextChanged(object sender, EventArgs e)
        {
            LiveryChoice choice = FindLiveryChoice(comboBox_AddSkin.Text);
            _liveryToolTip.SetToolTip(comboBox_AddSkin, choice == null ? "" : LiveryTip(choice));
        }


        private void RefreshLiveryChoices()
        {
            FormUtils.LogRegister("SquadEdit_Form | RefreshLiveryChoices appelee | type=" + EditedSquad.Type);

            try
            {
                comboBox_AddSkin.BeginUpdate();
                try
                {
                    string typed = comboBox_AddSkin.Text;
                    comboBox_AddSkin.Items.Clear();

                    _liveryChoices = LiveryFinder.Find(EditedSquad.Type, _campaignContext?.LuaData ?? CampaignLuaData.Current);

                    foreach (LiveryChoice choice in _liveryChoices)
                        comboBox_AddSkin.Items.Add(choice.Name);

                    comboBox_AddSkin.Text = typed;
                }
                finally
                {
                    comboBox_AddSkin.EndUpdate();
                }

                // Resume : chaque livree avec son origine et son chemin (40 max)
                var sb = new System.Text.StringBuilder();
                sb.Append("SquadEdit_Form | RefreshLiveryChoices terminee | " + _liveryChoices.Count + " livree(s) trouvee(s) | items ComboBox=" + comboBox_AddSkin.Items.Count);

                foreach (LiveryChoice c in _liveryChoices.Take(40))
                    sb.Append("\r\n   [" + (c.Official ? "official" : "custom") + "] " + c.Name + "  ->  " + c.Path);

                if (_liveryChoices.Count > 40)
                    sb.Append("\r\n   ... (" + (_liveryChoices.Count - 40) + " autre(s))");

                // Livrees deja dans le squad : trouvees sur le disque ou pas ?
                foreach (var entry in NormalizeLivery().OrderBy(x => x.Key))
                {
                    bool found = _liveryChoices.Any(c => string.Equals(c.Name, entry.Value, StringComparison.OrdinalIgnoreCase));
                    sb.Append("\r\n   squad livery " + entry.Key + " = [" + entry.Value + "] -> " + (found ? "trouvee sur le disque" : "PAS trouvee sur le disque"));
                }

                FormUtils.LogRegister(sb.ToString());

                // La liste du squad est dessinee avec les couleurs : on la redessine maintenant que les livrees sont connues
                listBox_Livery.Invalidate();
                FillAvailableLiveries();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | RefreshLiveryChoices ERREUR : " + ex);
            }
        }

        // Supprime la skin sélectionnée.
        // Pourquoi : permettre la gestion de la liste.
        private void button_RemoveSkin_Click(object sender, EventArgs e)
        {
            int index = listBox_Livery.SelectedIndex;

            if (index < 0)
                return;

            var dict = NormalizeLivery();

            // On récupère la clé réelle (important)
            var orderedKeys = dict.OrderBy(k => k.Key).Select(k => k.Key).ToList();

            if (index >= orderedKeys.Count)
                return;

            int keyToRemove = orderedKeys[index];
            FormUtils.LogRegister("SquadEdit_Form | Remove livery [" + dict[keyToRemove] + "]");

            // SUPPRESSION DANS LA CLASS
            dict.Remove(keyToRemove);

            // Reindex propre (évite trous 1,3,5)
            EditedSquad.Livery = dict
                .OrderBy(k => k.Key)
                .Select((kvp, i) => new { Key = i + 1, kvp.Value })
                .ToDictionary(x => x.Key, x => x.Value);

            // Refresh UI
            BuildLiveryArea();
            RefreshLiveryChoices();
        }

        // Ajoute une nouvelle skin.
        // Pourquoi : éviter doublons + garder cohérence UI.
        private void button_AddSkin_Click(object sender, EventArgs e)
        {
            string newSkin = comboBox_AddSkin.Text.Trim();

            LiveryChoice known = _liveryChoices.FirstOrDefault(c => string.Equals(c.Name, newSkin, StringComparison.OrdinalIgnoreCase));
            FormUtils.LogRegister("SquadEdit_Form | Add livery [" + newSkin + "] | "
                + (known == null ? "nom saisi a la main (pas dans la liste trouvee)" : (known.Official ? "official" : "custom") + " | " + known.Path));

            if (string.IsNullOrEmpty(newSkin))
                return;

            var dict = NormalizeLivery();

            // Vérifie doublon
            if (dict.Values.Any(v => v.Equals(newSkin, StringComparison.OrdinalIgnoreCase)))
                return;

            int newIndex = dict.Count > 0 ? dict.Keys.Max() + 1 : 1;

            // AJOUT DANS LA CLASS Squad (IMPORTANT)
            dict[newIndex] = newSkin;

            // Refresh complet UI
            BuildLiveryArea();

            comboBox_AddSkin.Text = "";
            comboBox_AddSkin.Focus();
        }

        // Construit la liste des liveries.
        // Pourquoi : affichage simple + cohérent avec les autres listes.
        private void BuildLiveryModex()
        {
            listBox_LiveryModex.Items.Clear();

            var dict = NormalizeModex();

            foreach (var entry in dict.OrderBy(x => x.Key))
            {
                listBox_LiveryModex.Items.Add(new ModexItem
                {
                    Key = entry.Key,
                    Value = entry.Value
                });
            }
        }

        // Convertit Livery en Dictionary<int,string> sûr.
        // Pourquoi : garantir un format unique partout.
        private Dictionary<int, string> NormalizeModex()
        {
            if (EditedSquad.LiveryModex == null)
            {
                EditedSquad.LiveryModex = new Dictionary<int, string>();
            }
            return EditedSquad.LiveryModex;
        }

        // Supprime la skin sélectionnée.
        // Pourquoi : permettre la gestion de la liste.
        private void button_LiveryModex_Moins_Click(object sender, EventArgs e)
        {
            int index = listBox_LiveryModex.SelectedIndex;
            if (index < 0)
                return;

            if (listBox_LiveryModex.Items[index] is ModexItem item)
            {
                // Supprime dans la classe Squad
                EditedSquad.LiveryModex.Remove(item.Key);
            }

            // Supprime dans la ListBox
            listBox_LiveryModex.Items.RemoveAt(index);
        }

        // Ajoute une nouvelle skin.
        // Pourquoi : éviter doublons + garder cohérence UI.
        private void button_LiveryModex_Plus_Click(object sender, EventArgs e)
        {
            if (!int.TryParse(textBox_Modex.Text.Trim(), out int modex))
                return;

            string skin = comboBox_LiveryM.SelectedItem?.ToString();
            if (string.IsNullOrEmpty(skin))
                return;

            // Vérifie doublon dans le dictionnaire
            if (EditedSquad.LiveryModex.ContainsKey(modex))
                return;

            // Ajoute dans la classe Squad
            EditedSquad.LiveryModex[modex] = skin;

            // Ajoute dans la ListBox
            listBox_LiveryModex.Items.Add(new ModexItem
            {
                Key = modex,
                Value = skin
            });

            textBox_Modex.Clear();
            textBox_Modex.Focus();
        }

        // Cette fonction construit dynamiquement la zone des Tasks.
        // Pourquoi : chaque squad peut avoir des Tasks différentes (selon son type d'avion).
        private void BuildTasksArea()
        {
            _building = true;

            try
            {
                flowLayoutPanelTasks.Controls.Clear();
                _taskRows.Clear();

                if (EditedSquad.Tasks == null)
                    return;

                if (EditedSquad.TasksCoef == null)
                    EditedSquad.TasksCoef = new Dictionary<string, double>();

                // Tâches que le type d'avion ne propose pas : masquées si elles sont décochées.
                // Cochées (campagne déjà existante) : montrées en orange avec "not offered !", pour pouvoir les décocher.
                HashSet<string> offered = OfferedTasksOrNull();

                foreach (var task in EditedSquad.Tasks.OrderBy(t => t.Key))
                {
                    string taskName = task.Key;
                    bool ticked = Convert.ToBoolean(task.Value);
                    bool notOffered = offered != null && !offered.Contains(taskName);

                    if (notOffered && !ticked)
                        continue;

                    System.Windows.Forms.Panel row = new System.Windows.Forms.Panel();
                    row.Width = 400;
                    row.Height = 32;

                    System.Windows.Forms.Label label = new System.Windows.Forms.Label();
                    label.Text = taskName;
                    label.Location = new Point(0, 7);
                    label.Width = 75;

                    System.Windows.Forms.CheckBox checkBox = new System.Windows.Forms.CheckBox();
                    checkBox.Checked = ticked;
                    checkBox.Location = new Point(75, 5);

                    // Loadout dispo pour ce type, cette campagne et ce pays ? (affichage seulement : les données ne bougent pas)
                    // Spotter, Escort Jammer : tâches inventées par DCE, jamais grisées ni signalées
                    string reason = "";
                    string detail = "";
                    bool usable;

                    if (LoadoutAlerts.IsFreeTask(taskName))
                    {
                        usable = true;
                    }
                    else if (notOffered)
                    {
                        usable = false;
                        reason = "not offered";
                        detail = "DCE does not offer the task " + taskName + " for the " + EditedSquad.Type + ".";
                    }
                    else
                    {
                        usable = TaskHasLoadout(taskName, out reason, out detail);
                    }

                    // Sans loadout : on ne peut pas cocher, mais on peut décocher une case déjà cochée
                    checkBox.Enabled = usable || checkBox.Checked;

                    // Gris = pas de loadout ; orange = cochée malgré l'absence de loadout (comme les livrées introuvables)
                    Color taskColor = SystemColors.ControlText;
                    if (!usable)
                        taskColor = checkBox.Checked ? LiveryColorMissing : SystemColors.GrayText;

                    label.ForeColor = taskColor;

                    System.Windows.Forms.Label note = null;
                    if (!usable)
                    {
                        note = new System.Windows.Forms.Label();
                        // x = 180 : le CheckBox (largeur 104 par défaut, depuis x = 75) recouvre tout ce qui est avant
                        note.Text = checkBox.Checked ? reason + " !" : reason;
                        note.Location = new Point(180, 7);
                        note.Width = 115;
                        note.AutoEllipsis = true;
                        note.ForeColor = taskColor;

                        string tip = checkBox.Checked ? detail + " It is ticked: untick it." : detail;
                        _taskToolTip.SetToolTip(label, tip);
                        _taskToolTip.SetToolTip(note, tip);
                        _taskToolTip.SetToolTip(row, tip);
                    }

                    // MAJ de la copie de travail quand on coche/décoche
                    checkBox.CheckedChanged += (s, e) =>
                    {
                        if (_building) return;
                        EditedSquad.Tasks[taskName] = checkBox.Checked;

                        // Décochée et sans loadout : elle redevient grisée
                        if (!usable && !checkBox.Checked)
                            checkBox.Enabled = false;

                        // AWACS / Refueling changent la famille de callsigns proposée
                        if (taskName == "AWACS" || taskName == "Refueling")
                            RefreshCallsignList();

                        MarkChanged();
                    };

                    System.Windows.Forms.Label labelCoef = new System.Windows.Forms.Label();
                    labelCoef.Text = "Coef";
                    labelCoef.Location = new Point(100, 7);
                    labelCoef.Width = 50;

                    NumericUpDown numericCoef = new NumericUpDown();
                    numericCoef.DecimalPlaces = 2;
                    numericCoef.Maximum = 999;
                    numericCoef.Minimum = -999;
                    numericCoef.Width = 80;
                    numericCoef.Location = new Point(300, 3);

                    if (EditedSquad.TasksCoef.ContainsKey(taskName))
                    {
                        decimal coef = Convert.ToDecimal(EditedSquad.TasksCoef[taskName]);
                        numericCoef.Value = Math.Max(numericCoef.Minimum, Math.Min(numericCoef.Maximum, coef));
                    }

                    // MAJ de la copie de travail du coef (abonné APRÈS le remplissage)
                    numericCoef.ValueChanged += (s, e) =>
                    {
                        if (_building) return;
                        EditedSquad.TasksCoef[taskName] = (double)numericCoef.Value;
                        MarkChanged();
                    };

                    row.Controls.Add(label);
                    row.Controls.Add(checkBox);
                    row.Controls.Add(labelCoef);
                    row.Controls.Add(numericCoef);

                    if (note != null)
                        row.Controls.Add(note);

                    flowLayoutPanelTasks.Controls.Add(row);

                    _taskRows.Add(new TaskRow
                    {
                        TaskName = taskName,
                        EnabledCheckBox = checkBox,
                        CoefNumeric = numericCoef
                    });
                }
            }
            finally
            {
                _building = false;
            }
        }

        // Tâches possibles pour un type d'avion (sans doublon, triées), d'après DCEM_Function.lua.
        // Type absent de la table : on propose toutes les tâches connues, à l'utilisateur de cocher.
        private List<string> TasksForType(string type)
        {
            Dictionary<string, List<string>> map = _campaignContext?.LuaData?.TaskByPlane;
            if (map == null)
                return null;

            List<string> list;
            if (!string.IsNullOrEmpty(type) && map.TryGetValue(type, out list))
                return list.Distinct().OrderBy(t => t).ToList();

            return map.Values.SelectMany(l => l).Distinct().OrderBy(t => t).ToList();
        }

        // Les loadouts de la campagne connaissent-ils ce type d'avion ? (sinon on ne grise rien et on ne coche rien tout seul)
        // La règle est dans CampaignLuaData : la liste des squads et le scan des campagnes s'en servent aussi.
        private bool LoadoutsKnownForType()
        {
            CampaignLuaData lua = _campaignContext?.LuaData;

            return lua != null && lua.LoadoutsKnownForType(EditedSquad.Type);
        }

        // Un loadout existe-t-il pour cette tâche, ce type d'avion, cette campagne et ce pays ?
        // reason = explication courte (affichée à côté de la tâche), detail = texte complet (infobulle).
        // Pas de données (erreur Lua, type inconnu) : true, on ne grise rien.
        private bool TaskHasLoadout(string task, out string reason, out string detail)
        {
            CampaignLuaData lua = _campaignContext?.LuaData;

            if (lua == null)
            {
                reason = "";
                detail = "";
                return true;
            }

            return lua.TaskHasLoadout(EditedSquad.Type, EditedSquad.Country, task, out reason, out detail);
        }

        // Tâches proposées par DCEM_Function pour le type du squad. null = type absent de la table (ex. avion du dossier Mods) :
        // on ne masque rien dans ce cas.
        private HashSet<string> OfferedTasksOrNull()
        {
            Dictionary<string, List<string>> map = _campaignContext?.LuaData?.TaskByPlane;
            List<string> list;

            if (map == null || string.IsNullOrEmpty(EditedSquad.Type) || !map.TryGetValue(EditedSquad.Type, out list))
                return null;

            return new HashSet<string>(list);
        }

        // Remplace les tâches du squad par celles du type choisi (nouvel avion).
        // Les coefs connus sont gardés (nouvelles tâches : coef 1) ; les tâches qui ne vont pas avec le type disparaissent.
        // Cases cochées : si les loadouts du type sont connus, on coche TOUTES les tâches qui ont un loadout (campagne + pays),
        //   sauf AWACS et Refueling : ils se cochent seulement s'ils sont la seule tâche proposée par le type
        //   (sinon ça changerait la famille de callsigns). Les anciennes cases ne comptent plus.
        // Loadouts inconnus : comme avant, une tâche déjà connue garde son état, les nouvelles sont décochées.
        private void ApplyTasksOfType()
        {
            List<string> wanted = TasksForType(EditedSquad.Type);
            if (wanted == null)
                return;

            Dictionary<string, bool> oldTasks = EditedSquad.Tasks ?? new Dictionary<string, bool>();
            Dictionary<string, double> oldCoef = EditedSquad.TasksCoef ?? new Dictionary<string, double>();

            var newTasks = new Dictionary<string, bool>();
            var newCoef = new Dictionary<string, double>();

            bool loadoutsKnown = LoadoutsKnownForType();
            bool dedicated = wanted.Count == 1;

            foreach (string t in wanted)
            {
                bool wasOn;
                double coef;
                oldTasks.TryGetValue(t, out wasOn);

                if (loadoutsKnown)
                {
                    string reason;
                    string detail;
                    bool usable = TaskHasLoadout(t, out reason, out detail);
                    bool autoTick = dedicated || (t != "AWACS" && t != "Refueling");

                    newTasks[t] = usable && autoTick;
                }
                else
                {
                    newTasks[t] = wasOn;
                }

                newCoef[t] = oldCoef.TryGetValue(t, out coef) ? coef : 1.0;
            }

            EditedSquad.Tasks = newTasks;
            EditedSquad.TasksCoef = newCoef;
        }

        // Ligne de la liste du type : nom propre à gauche, étiquette VWV / VSN / M à droite
        private void comboBoxType_DrawItem(object sender, DrawItemEventArgs e)
        {
            string type = e.Index >= 0 ? comboBoxType.Items[e.Index] as string : null;
            Campaign_Edit_Grid_Sort.DrawTypeItem(e, type, comboBoxType.Font);
        }

        // Infobulle de la zone de texte : le vrai nom du type et ce qu'est l'étiquette
        private readonly ToolTip _typeTip = new ToolTip();

        private void UpdateTypeBadge()
        {
            string type = EditedSquad == null ? "" : (EditedSquad.Type ?? "");
            string badge = Campaign_Edit_Grid_Sort.Badge(type);
            string shown = Campaign_Edit_Grid_Sort.DisplayName(type);

            string tip = (shown != type && shown != "" ? shown + "  (" + type + ")" : type);
            if (badge == "VWV") tip += "\r\nMod VWV (aircraft added to DCS)";
            else if (badge == "VSN") tip += "\r\nMod VSN (aircraft added to DCS)";
            else if (badge == "M") tip += "\r\nThis aircraft is a mod (found in Saved Games\\Mods\\aircraft)";

            _typeTip.SetToolTip(comboBoxType, tip);
        }

        // Changement de type d'avion : tâches et callsigns suivent le nouveau type
        private void ApplyType(string type)
        {
            EditedSquad.Type = type;
            UpdateTypeBadge();
            ApplyTasksOfType();
            BuildTasksArea();
            RefreshCallsignList();
            RefreshLiveryChoices();
            MarkChanged();
        }

        private void BuildScoreArea()
        {
            flowLayoutPanelScore.Controls.Clear();

            //FormUtils.LogRegister("BuildScoreArea() squad.Name " + EditedSquad.Name  );

            if (EditedSquad.Roster != null && EditedSquad.Roster.Count > 0)
            {
                var rawRoster = EditedSquad.Roster as System.Collections.IDictionary;

                if (rawRoster != null)
                {
                    EditedSquad.Roster = new Dictionary<string, object>();

                    // sécurité si null
                    if (EditedSquad.TasksCoef == null)
                        EditedSquad.TasksCoef = new Dictionary<string, double>();

                    foreach (System.Collections.DictionaryEntry entry in rawRoster)
                    {
                        object value = entry.Value;

                        if (value is LuaObject luaObj)
                            value = luaObj.luaobj;

                        EditedSquad.Roster[entry.Key.ToString()] = value;
                    }
                }
            }

            if (EditedSquad.Score != null && EditedSquad.Score.Count > 0)
            {
                var rawScore = EditedSquad.Score as System.Collections.IDictionary;

                if (rawScore != null)
                {
                    EditedSquad.Score = new Dictionary<string, object>();

                    foreach (System.Collections.DictionaryEntry entry in rawScore)
                    {
                        object value = entry.Value;

                        if (value is LuaObject luaObj)
                            value = luaObj.luaobj;

                        EditedSquad.Score[entry.Key.ToString()] = value;
                    }
                }
            }


            if (_isActiveVersion)
            {
                AddDictionarySection("Roster", EditedSquad.Roster);
                AddDictionarySection("Score", EditedSquad.Score);
            }

        }



        // Cette fonction ajoute une sous-section issue d'un dictionnaire.
        // Pourquoi : mutualiser l'affichage des roster, score et autres futurs blocs.
        private void AddDictionarySection(string title, Dictionary<string, object> dict)
        {
            if (dict == null)
                return;


            GroupBox group = new GroupBox();
            group.Text = title;
            group.Width = 430;
            //group.Height = 120;
            group.Height = Math.Max(120, 35 + (dict.Count * 28));
            group.Margin = new Padding(10);

            int y = 20;

            foreach (var item in dict)
            {
                System.Windows.Forms.Label label = new System.Windows.Forms.Label ();
                label.Text = item.Key;
                label.Location = new Point(10, y + 3);
                label.Width = 180;

                NumericUpDown numeric = new NumericUpDown();
                numeric.Maximum = 999999;
                numeric.Minimum = -999999;
                numeric.Location = new Point(200, y);
                numeric.Width = 100;

                int value;
                int.TryParse(item.Value?.ToString(), out value);
                numeric.Value = value;

                // Sauvegarde live dans le dictionnaire
                // Pourquoi : permettre au CampaignSaver d'écrire les nouvelles valeurs
                numeric.ValueChanged += (s, e) =>
                {
                    dict[item.Key] = (int)numeric.Value;

                    MarkChanged();
                };

                group.Controls.Add(label);
                group.Controls.Add(numeric);

                y += 28;
            }

            flowLayoutPanelScore.Controls.Add(group);
        }


        // ---------------------------------------------------------------
        //  Copie de travail, Save et Cancel
        // ---------------------------------------------------------------

        // Noter qu'un changement a été fait (hors remplissage initial)
        private void MarkChanged()
        {
            if (_isLoading || _building)
                return;

            _dirty = true;
        }

        // Copie de travail : tous les champs (privés compris) + copie profonde des collections.
        // Pourquoi : l'original ne doit pas bouger tant que l'utilisateur n'a pas cliqué sur Save.
        private static Squad MakeWorkingCopy(Squad source)
        {
            Squad copy = source.Clone();
            CopyValues(source, copy);

            copy.BaseAlternative = source.BaseAlternative != null ? new List<string>(source.BaseAlternative) : new List<string>();
            copy.Tasks = source.Tasks != null ? new Dictionary<string, bool>(source.Tasks) : new Dictionary<string, bool>();
            copy.TasksCoef = source.TasksCoef != null ? new Dictionary<string, double>(source.TasksCoef) : new Dictionary<string, double>();
            copy.TasksCoefPourcent = source.TasksCoefPourcent != null ? new Dictionary<string, int>(source.TasksCoefPourcent) : null;
            copy.Roster = source.Roster != null ? new Dictionary<string, object>(source.Roster) : null;
            copy.Score = source.Score != null ? new Dictionary<string, object>(source.Score) : null;
            copy.ScoreLast = source.ScoreLast != null ? new Dictionary<string, object>(source.ScoreLast) : null;
            copy.AdditionalProperties = source.AdditionalProperties != null ? new Dictionary<string, object>(source.AdditionalProperties) : new Dictionary<string, object>();
            copy.parking_id = source.parking_id != null ? new Dictionary<string, object>(source.parking_id) : new Dictionary<string, object>();
            copy.Livery = source.Livery != null ? new Dictionary<int, string>(source.Livery) : new Dictionary<int, string>();
            copy.LiveryModex = source.LiveryModex != null ? new Dictionary<int, string>(source.LiveryModex) : new Dictionary<int, string>();

            return copy;
        }

        // Recopie tous les champs (privés et classes parentes compris) d'un squad vers un autre
        private static void CopyValues(Squad from, Squad to)
        {
            for (Type t = typeof(Squad); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.IsInitOnly || f.IsLiteral) continue;
                    f.SetValue(to, f.GetValue(from));
                }
            }
        }

        // Boutons Save / Cancel en bas de la fenêtre
        private void BuildSaveCancelButtons()
        {
            var bar = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                Height = 46,
                FlowDirection = FlowDirection.RightToLeft,
                Padding = new Padding(8)
            };

            _btnCancel = new Button { Text = "Cancel", Width = 100, Height = 30 };
            _btnCancel.Click += buttonCancel_Click;

            _btnSave = new Button { Text = _writeNow ? "Save to " + _original.FolderFile : "Save", Width = 120, Height = 30 };
            _btnSave.Click += buttonSave_Click;

            bar.Controls.Add(_btnCancel);   // RightToLeft : le premier ajouté est tout à droite
            bar.Controls.Add(_btnSave);

            Controls.Add(bar);
            bar.SendToBack();               // le panneau prend sa place en bas AVANT les autres contrôles
        }

        // Save : la copie de travail est recopiée dans le squad de la campagne, puis l'appelant est prévenu
        private void buttonSave_Click(object sender, EventArgs e)
        {
            // Type tapé à la main sans être choisi dans la liste
            string typed = comboBoxType.Text.Trim();
            if (typed != EditedSquad.Type)
            {
                if (!comboBoxType.Items.Contains(typed))
                {
                    MessageBox.Show("Unknown aircraft type: " + typed, "Edit Squad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                ApplyType(typed);
            }

            if (_original != null)
            {
                bool typeChanged = _original.Type != EditedSquad.Type;

                bool stateChanged = _original.Squad_Inactive != EditedSquad.Squad_Inactive;

                bool nameChanged = _original.Name != EditedSquad.Name;

                CopyValues(EditedSquad, _original);

                // Le nom doit rester identique dans Init et Active (DCE les associe par le nom).
                // Au Save de la campagne, les deux fichiers seront écrits.
                if (nameChanged)
                {
                    SyncTwinName(_original);
                    Parser_OobAir.NamesTouched = true;
                }

                // Un squad existe en deux versions (Init et Active). Si le type d'avion change, l'autre version doit suivre,
                // sinon elle reste sur l'ancien type (A-10) et la génération de mission remet le squad à l'ancien type.
                if (typeChanged)
                    SyncTwinType(_original);

                if (stateChanged)
                    SyncTwinState(_original);

                EditedSquad = _original;   // les appelants lisent frm.EditedSquad : ils doivent voir le vrai squad

                // Un seul Player dans la campagne
                if (EditedSquad.Player)
                    _campaignContext.CampaignEditRef.SetSinglePlayerSquad(EditedSquad);

                if (_writeNow)
                    WriteCampaignFiles(_newClone || typeChanged || stateChanged || Parser_OobAir.NamesTouched);
            }

            _dirty = false;
            DialogResult = DialogResult.OK;
            SquadUpdated?.Invoke();
            Close();
        }

        // Ecrit le fichier de la partie modifiee (Init ou Active), et l'autre partie si le type,
        // le nom ou l'etat actif du squad a change
        private void WriteCampaignFiles(bool bothParts)
        {
            var written = new List<string>();
            var failed = new List<string>();

            string part = EditedSquad.FolderFile == "Active" ? "Active" : "Init";
            WriteOnePart(part, written, failed);

            if (bothParts)
                WriteOnePart(part == "Init" ? "Active" : "Init", written, failed);

            if (failed.Count == 0)
            {
                Parser_OobAir.NamesTouched = false;     // les deux fichiers sont a jour
                MessageBox.Show("Saved to:\r\n" + string.Join("\r\n", written), "Edit Squad");
            }
            else
            {
                MessageBox.Show("NOT written: " + string.Join(", ", failed)
                    + "\r\nYour change is kept in memory: use \"Save Campaign\".", "Edit Squad",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void WriteOnePart(string part, List<string> written, List<string> failed)
        {
            string campaign = ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns\" + _campaignContext.CampaignName;
            string shortName = part == "Init" ? @"Init\oob_air_init.lua" : @"Active\oob_air.lua";
            string path = campaign + @"\" + shortName;

            try
            {
                // campagne jamais lancee : pas de fichier Active a mettre a jour
                if (!System.IO.File.Exists(path))
                {
                    if (part == EditedSquad.FolderFile)
                        failed.Add(shortName);
                    return;
                }

                DateTime before = System.IO.File.GetLastWriteTimeUtc(path);

                _campaignContext.CampaignEditRef.modifiedCampaign(path,
                    part == "Init" ? campaign + @"\Init\oob_air_init_backup_DTT.lua" : null, part, false);

                // Saver_Campaign peut renoncer a ecrire (fichier genere incorrect) : on verifie
                if (System.IO.File.GetLastWriteTimeUtc(path) == before)
                    failed.Add(shortName);
                else
                    written.Add(shortName);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("SquadEdit_Form | ecriture de " + path + " : " + ex);
                failed.Add(shortName);
            }
        }

        // Nom : l'autre version (Init <-> Active) du même squad prend le même nom
        private void SyncTwinName(Squad edited)
        {
            var list = _campaignContext?.CampaignEditRef?.CurrentCampaignSquads;
            if (list == null)
                return;

            foreach (CampaignSquad cs in list)
            {
                Squad twin = ReferenceEquals(cs.Init, edited) ? cs.Active
                           : ReferenceEquals(cs.Active, edited) ? cs.Init
                           : null;

                if (twin == null || ReferenceEquals(twin, edited))
                    continue;

                twin.Name = edited.Name;
                twin.DisplayName = edited.Name;
                return;
            }
        }

        // Actif / inactif : l'export de la Preview relit la version Init, l'autre version doit donc suivre
        private void SyncTwinState(Squad edited)
        {
            var list = _campaignContext?.CampaignEditRef?.CurrentCampaignSquads;
            if (list == null)
                return;

            foreach (CampaignSquad cs in list)
            {
                Squad twin = ReferenceEquals(cs.Init, edited) ? cs.Active
                           : ReferenceEquals(cs.Active, edited) ? cs.Init
                           : null;

                if (twin == null || ReferenceEquals(twin, edited))
                    continue;

                twin.Squad_Inactive = edited.Squad_Inactive;
                return;
            }
        }

        // Recopie le type et ce qui en dépend (tâches, livrées, callsign) sur l'autre version (Init <-> Active) du même squad
        private void SyncTwinType(Squad edited)
        {
            var list = _campaignContext?.CampaignEditRef?.CurrentCampaignSquads;
            if (list == null)
                return;

            foreach (CampaignSquad cs in list)
            {
                Squad twin = ReferenceEquals(cs.Init, edited) ? cs.Active
                           : ReferenceEquals(cs.Active, edited) ? cs.Init
                           : null;

                if (twin == null || ReferenceEquals(twin, edited))
                    continue;

                twin.Type = edited.Type;
                twin.Tasks = new Dictionary<string, bool>(edited.Tasks);
                twin.TasksCoef = new Dictionary<string, double>(edited.TasksCoef);
                twin.TasksCoefPourcent = edited.TasksCoefPourcent != null ? new Dictionary<string, int>(edited.TasksCoefPourcent) : null;
                twin.Livery = new Dictionary<int, string>(edited.Livery);
                twin.LiveryModex = new Dictionary<int, string>(edited.LiveryModex);
                twin.Callsign = edited.Callsign;
                return;
            }
        }

        // Cancel : on jette la copie de travail, rien n'a été modifié dans la campagne
        private void buttonCancel_Click(object sender, EventArgs e)
        {
            _discard = true;
            DialogResult = DialogResult.Cancel;
            Close();
        }

        // Fermeture par la croix avec des changements non enregistrés : on demande
        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_discard && _dirty && DialogResult != DialogResult.OK && e.CloseReason == CloseReason.UserClosing)
            {
                DialogResult answer = MessageBox.Show(
                    "Discard your changes?",
                    "Edit Squad",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);

                if (answer != DialogResult.Yes)
                    e.Cancel = true;
            }

            base.OnFormClosing(e);
        }

        // Cette classe mémorise une ligne de tâche dynamique.
        private class TaskRow
        {
            public string TaskName { get; set; }
            public System.Windows.Forms.CheckBox EnabledCheckBox { get; set; }
            public NumericUpDown CoefNumeric { get; set; }
        }

        // Cette classe mémorise une ligne de propriété additionnelle.
        private class AdditionalRow
        {
            public string PropertyName { get; set; }
            public System.Windows.Forms.TextBox ValueTextBox { get; set; }
        }

        // Représente une entrée LiveryModex (clé + valeur)
        // Pourquoi : conserver le modex tout en affichant proprement dans la UI
        private class ModexItem
        {
            public int Key { get; set; }
            public string Value { get; set; }

            public override string ToString()
            {
                return Key + " - " + Value;
            }
        }

        private void comboBox1_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void labelSkill_Click(object sender, EventArgs e)
        {

        }

        private void labelBasesAdd_Click(object sender, EventArgs e)
        {

        }
        // Construit un éditeur générique pour table Lua
        // Pourquoi : éviter de coder 10 UI différents
        private void AddGenericTable(string title, object data)
        {
            if (data == null)
                return;

            GroupBox group = new GroupBox();
            //group.Text = title;
            group.Text = $"{title} ({data.GetType().Name})";
            group.Width = 520;
            group.Height = 220;

            System.Windows.Forms.ListBox list = new System.Windows.Forms.ListBox();
            list.Width = 480;
            list.Height = 120;
            list.Location = new Point(10, 20);

            System.Windows.Forms.TextBox textKey = new System.Windows.Forms.TextBox();
            textKey.Width = 100;
            textKey.Location = new Point(10, 150);

            System.Windows.Forms.TextBox textValue = new System.Windows.Forms.TextBox();
            textValue.Width = 200;
            textValue.Location = new Point(120, 150);

            System.Windows.Forms.Button btnAdd = new System.Windows.Forms.Button();
            btnAdd.Text = "+";
            btnAdd.Size = new Size(30, 25);
            btnAdd.Location = new Point(330, 148);

            System.Windows.Forms.Button btnRemove = new System.Windows.Forms.Button();
            btnRemove.Text = "-";
            btnRemove.Size = new Size(30, 25);
            btnRemove.Location = new Point(370, 148);

            // Type détecté
            bool hasKey = true;

            // Détection universelle
            // Pourquoi : supporter toutes les structures Lua sans ajouter de code
            if (data is System.Collections.IDictionary dict)
            {
                foreach (System.Collections.DictionaryEntry entry in dict)
                {
                    string key = entry.Key.ToString();

                    if (ReferenceEquals(entry.Value, data))
                    {
                        list.Items.Add($"{key} = (self reference)");
                        continue;
                    }


                    if (entry.Value is System.Collections.IEnumerable enumerable && !(entry.Value is string))
                    {
                        List<string> values = new List<string>();

                        foreach (var v in enumerable)
                        {
                            values.Add(v != null ? v.ToString() : "null");
                        }

                        // affichage simple demandé
                        list.Items.Add($"{key} = {string.Join(",", values)}");
                    }
                    else
                    {
                        list.Items.Add($"{key} = {entry.Value}");
                    }
                }
            }
            else if (data is System.Collections.IEnumerable enumerable && !(data is string))
            {
                foreach (var v in enumerable)
                {
                    list.Items.Add(v.ToString());
                }

                hasKey = false;
            }



            // Si pas de clé → on désactive le champ key
            //textKey.Enabled = hasKey;

            // ---------------------------
            // ➕ ADD
            // ---------------------------
            btnAdd.Click += (s, e) =>
            {
                string key = textKey.Text.Trim();
                string val = textValue.Text.Trim();

                if (string.IsNullOrEmpty(val))
                    return;

                if (hasKey)
                    list.Items.Add($"{key} = {val}");
                else
                    list.Items.Add(val);

                textKey.Clear();
                textValue.Clear();
            };

            // ---------------------------
            // ➖ REMOVE
            // ---------------------------
            btnRemove.Click += (s, e) =>
            {
                if (list.SelectedIndex >= 0)
                    list.Items.RemoveAt(list.SelectedIndex);
            };

            group.Controls.Add(list);
            group.Controls.Add(textKey);
            group.Controls.Add(textValue);
            group.Controls.Add(btnAdd);
            group.Controls.Add(btnRemove);

            //flowLayoutPanelAdditional.Controls.Add(group);
            flowLayoutPanelTables.Controls.Add(group);
        }

        // Construit automatiquement les tables typées du Squad
        // Pourquoi : éviter de déclarer chaque table à la main et rendre l'UI scalable
        private void BuildGenericTables()
        {
            flowLayoutPanelTables.Controls.Clear();

            var properties = typeof(Squad).GetProperties();

            foreach (var prop in properties)
            {
                if ( prop.Name == "AdditionalProperties")
                {
                }


                // EXCLUSIONS (UI spécifique déjà existante)
                if (
                    prop.Name == "Livery"
                    || prop.Name == "LiveryModex"
                    || prop.Name == "Tasks"
                    || prop.Name == "TasksCoef"
                    || prop.Name == "Roster"
                    || prop.Name == "Score"
                    || prop.Name == "BaseAlternative"
                    || prop.Name == "ScoreLast"
                    || prop.Name == "TasksCoefPourcent"
                    || prop.Name == "parking_id"
                    || prop.Name == "SideNumber"
                    || prop.Name == "score_last"
                    || prop.Name == "CallsignId"
                    || prop.Name == "InitNumber"
                    || prop.Name == "InitReserve"
                    // ||prop.Name == "AdditionalProperties"
                    )

                {
                    continue;
                }

                object value = prop.GetValue(EditedSquad);

                //    continue;
                if (value == null)
                {
                    // afficher quand même une table vide
                    if (prop.PropertyType != typeof(string))
                        AddGenericTable(prop.Name, new List<string>());
                    continue;
                }

                // Détection automatique table
                bool isDictionary = value is System.Collections.IDictionary;
                bool isList = value is System.Collections.IEnumerable && !(value is string);

                if (isDictionary || isList)
                {
                    //FormUtils.LogRegister($"TABLE ADDED: {prop.Name}");
                    AddGenericTable(prop.Name, value);
                }
            }
        }

        private void label_ModexNb_Min_Click(object sender, EventArgs e)
        {

        }

        private void groupBoxAdditional_Enter(object sender, EventArgs e)
        {

        }

        private void listBox1_SelectedIndexChanged(object sender, EventArgs e)
        {

        }

        private void textBox2_TextChanged(object sender, EventArgs e)
        {

        }

        private void comboBoxType_SelectedIndexChanged(object sender, EventArgs e)
        {
            // Pendant le remplissage initial, on ne touche à rien (sinon les tâches du fichier seraient remplacées)
            if (_isLoading)
                return;

            string type = comboBoxType.SelectedItem as string ?? comboBoxType.Text;
            if (string.IsNullOrWhiteSpace(type) || type == EditedSquad.Type)
                return;

            ApplyType(type);
        }

        private void comboBoxSkill_SelectedIndexChanged(object sender, EventArgs e)
        {
            EditedSquad.Skill = comboBoxSkill.Text;
            MarkChanged();
        }

        private void checkBoxPlayer_CheckedChanged(object sender, EventArgs e)
        {
            // Remplissage initial : rien à faire
            if (_isLoading)
                return;

            // Le vrai squad (celui de la liste) : on ne compare jamais avec la copie de travail
            Squad self = _original ?? EditedSquad;

            // Empêche de décocher si c'est le dernier Player
            if (!checkBoxPlayer.Checked)
            {
                bool anotherPlayerExists = _campaignContext.CampaignEditRef
                    .CurrentCampaignSquads
                    .Any(cs =>
                        (cs.Active != null && cs.Active != self && cs.Active.Player)
                        ||
                        (cs.Init != null && cs.Init != self && cs.Init.Player)
                    );

                if (!anotherPlayerExists)
                {
                    MessageBox.Show(
                        "You must select another Player squad first.",
                        "Player required",
                        MessageBoxButtons.OK,
                        MessageBoxIcon.Information
                    );

                    checkBoxPlayer.Checked = true;
                    return;
                }
            }

            // Un seul Player dans la campagne : la règle est appliquée au Save (SetSinglePlayerSquad)
            EditedSquad.Player = checkBoxPlayer.Checked;
            MarkChanged();
        }

        private void checkBox_HumainOnly_CheckedChanged(object sender, EventArgs e)
        {
            EditedSquad.HumainOnly = checkBox_HumainOnly.Checked;
            MarkChanged();
        }


        private void checkBoxActive_CheckedChanged(object sender, EventArgs e)
        {
            EditedSquad.Squad_Active = checkBoxActive.Checked;

            MarkChanged();
        }

        private void numericNumber_ValueChanged(object sender, EventArgs e)
        {
            if (_isLoading)
                return;

            EditedSquad.Number = (int)numericNumber.Value;
            EditedSquad.InitNumber = (int)numericNumber.Value;

            // Le roster n'existe que dans Active\oob_air.lua
            // Pourquoi : c'est lui que DCE lit, peu importe que le squad soit actif ou non
            if (_isActiveVersion)
            {
                if (EditedSquad.Roster == null)
                {
                    EditedSquad.Roster = new Dictionary<string, object>();
                }

                EditedSquad.Roster["ready"] = (int)numericNumber.Value;

                // Refresh UI live du roster
                BuildScoreArea();
            }

            MarkChanged();
        }


        private void numericReserve_ValueChanged(object sender, EventArgs e)
        {
            if (_isLoading)
                return;

            EditedSquad.Reserve = (int)numericReserve.Value;
            EditedSquad.InitReserve = (int)numericReserve.Value;

            // Le roster n'existe que dans Active\oob_air.lua
            // Pourquoi : c'est lui que DCE lit, peu importe que le squad soit actif ou non
            if (_isActiveVersion)
            {
                if (EditedSquad.Roster == null)
                {
                    EditedSquad.Roster = new Dictionary<string, object>();
                }

                EditedSquad.Roster["reserve"] = (int)numericReserve.Value;

                // Refresh UI live du roster
                BuildScoreArea();
            }

            MarkChanged();
        }


        private void textBox_ModexNb_Min_TextChanged(object sender, EventArgs e)
        {
            if (int.TryParse(textBox_ModexNb_Min.Text, out int value))
            {
                EditedSquad.SideNumberMin = value;
            }
            else
            {
                EditedSquad.SideNumberMin = 0;
            }
        }

        private void textBox_ModexNb_Max_TextChanged(object sender, EventArgs e)
        {
            if (int.TryParse(textBox_ModexNb_Max.Text, out int value))
            {
                EditedSquad.SideNumberMax = value;
            }
            else
            {
                EditedSquad.SideNumberMax = 0;
            }
        }

        // Famille de callsigns du squad : même règle que AssignCallnameSquad du scriptsMod,
        // d'après les tâches COCHÉES : AWACS coché -> AWACS, sinon Refueling coché -> tanker, sinon generic.
        private string CallsignFamilyOfSquad()
        {
            bool on;

            if (EditedSquad.Tasks != null)
            {
                if (EditedSquad.Tasks.TryGetValue("AWACS", out on) && on)
                    return "AWACS";

                if (EditedSquad.Tasks.TryGetValue("Refueling", out on) && on)
                    return "tanker";
            }

            return "generic";
        }

        // Recharge les callsigns selon camp / avion / pays
        // Pourquoi : garder la liste alignée avec ce que DCE sait donner à ce type d'avion
        // Camp rouge : "Automatic" seulement (les callsigns occidentaux ne s'appliquent pas)
        private void RefreshCallsignList()
        {
            _isRefreshingCallsign = true;

            try
            {
                comboBox_Callsign.Items.Clear();

                // Toujours proposer Automatic
                // Pourquoi : permettre retour au mode auto DCE
                comboBox_Callsign.Items.Add("Automatic");

                CampaignLuaData lua = _campaignContext?.LuaData;
                bool isBlue = string.Equals(EditedSquad.SideString, "blue", StringComparison.OrdinalIgnoreCase);

                // Rouge ou données Lua absentes : Automatic seulement, on ne touche pas à la valeur du squad
                if (lua == null || !isBlue)
                {
                    comboBox_Callsign.SelectedItem = "Automatic";
                    comboBox_Callsign.Enabled = false;
                    return;
                }

                string aircraft = EditedSquad.Type ?? "";
                string country = EditedSquad.Country ?? "";

                bool callsignAdded = false;

                // -------------------------------------------------
                // SpecificCallnames (avion + pays), triés par numéro
                // -------------------------------------------------

                Dictionary<string, Dictionary<string, string>> byCountry;
                Dictionary<string, string> specific;

                if (lua.SpecificCallnames != null
                    && lua.SpecificCallnames.TryGetValue(aircraft, out byCountry)
                    && byCountry.TryGetValue(country, out specific)
                    && specific.Count > 0)
                {
                    comboBox_Callsign.Items.AddRange(
                        specific
                            .OrderBy(k => { int n; return int.TryParse(k.Key, out n) ? n : int.MaxValue; })
                            .Select(k => k.Value)
                            .ToArray()
                    );

                    callsignAdded = true;
                }

                // -------------------------------------------------
                // Generic fallback (AWACS / tanker / generic selon les tâches cochées)
                // -------------------------------------------------

                if (!callsignAdded && lua.CallsignWest != null)
                {
                    string typeFCT = CallsignFamilyOfSquad();

                    List<string> names;
                    if (lua.CallsignWest.TryGetValue(typeFCT, out names))
                        comboBox_Callsign.Items.AddRange(names.ToArray());
                }

                // Vérifie si le callsign actuel existe encore
                string currentCallsign = EditedSquad.Callsign;

                if (!string.IsNullOrEmpty(currentCallsign)
                    && comboBox_Callsign.Items.Contains(currentCallsign))
                {
                    // On garde le callsign actuel
                    comboBox_Callsign.SelectedItem = currentCallsign;
                }
                else
                {
                    // Callsign invalide pour ce type / pays / tâche → retour automatique
                    EditedSquad.Callsign = null;
                    comboBox_Callsign.SelectedItem = "Automatic";
                }

                // Rien d'autre que Automatic à choisir : liste inutile
                comboBox_Callsign.Enabled = comboBox_Callsign.Items.Count > 1;
            }
            finally
            {
                _isRefreshingCallsign = false;
            }
        }

        // Recharge les callsigns quand le pays change
        // Pourquoi : afficher immédiatement les bons callsigns
        private void comboBoxCountry_SelectedIndexChanged(object sender, EventArgs e)
        {
            //EditedSquad.Country = comboBoxCountry.Text;

            if (comboBoxCountry.SelectedItem != null)
            {
                EditedSquad.Country = comboBoxCountry.SelectedItem.ToString();

                RefreshCallsignList();

                // Le pays peut changer les loadouts permis : on redessine le grisé des tâches (les cases cochées ne bougent pas)
                BuildTasksArea();

                MarkChanged();
            }
        }

        // Retourne true si la base est inactive
        // Pourquoi : centraliser la logique de détection
        //private bool IsAirbaseInactive(string airbaseName)
        //{
        //    if (string.IsNullOrWhiteSpace(airbaseName))
        //        return false;

        //    if (_campaignContext?.Airbases == null)
        //        return false;

        //    foreach (var airbase in _campaignContext.Airbases.Values)
        //    {
        //        if (string.Equals(
        //            airbase.Name,
        //            airbaseName,
        //            StringComparison.OrdinalIgnoreCase))
        //        {
        //            return airbase.Inactive;
        //        }
        //    }

        //    return false;
        //}

        // Vérifie si une base est inactive
        // Pourquoi : centraliser la logique de détection
        private bool IsAirbaseInactive(string airbaseName)
        {
            if (string.IsNullOrWhiteSpace(airbaseName))
                return false;

            if (_campaignContext?.Airbases == null)
                return false;

            foreach (var airbase in _campaignContext.Airbases.Values)
            {
                if (string.Equals(
                    airbase.Name,
                    airbaseName,
                    StringComparison.OrdinalIgnoreCase))
                {
                    return airbase.Inactive;
                }
            }

            return false;
        }

        // Dessine les bases alternatives
        // Pourquoi : afficher les bases inactives en barré
        //private void listBoxBasesAlternat_DrawItem(object sender, DrawItemEventArgs e)
        //{
        //    if (e.Index < 0)
        //        return;

        //    string text = listBoxBasesAlternat.Items[e.Index].ToString();

        //    e.DrawBackground();

        //    bool inactive = IsAirbaseInactive(text);

        //    Font font = inactive
        //        ? new Font(e.Font, FontStyle.Strikeout)
        //        : e.Font;

        //    TextRenderer.DrawText(
        //        e.Graphics,
        //        text,
        //        font,
        //        e.Bounds,
        //        e.ForeColor,
        //        TextFormatFlags.Left);

        //    e.DrawFocusRectangle();

        //    // Important
        //    if (inactive)
        //    {
        //        font.Dispose();
        //    }
        //}

        // Dessine les bases alternatives
        // Pourquoi : barrer les bases inactives
        private void ListBoxBasesAlternat_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;

            string text = listBoxBasesAlternat.Items[e.Index]?.ToString() ?? "";

            bool inactive = IsAirbaseInactive(text);

            e.DrawBackground();

            Font font = inactive
                ? new Font(e.Font, FontStyle.Strikeout)
                : e.Font;

            TextRenderer.DrawText(
                e.Graphics,
                text,
                font,
                e.Bounds,
                e.ForeColor,
                TextFormatFlags.Left);

            e.DrawFocusRectangle();

            if (inactive)
            {
                font.Dispose();
            }
        }

        // Dessine les bases inactives en barré
        // Pourquoi : rendre immédiatement visibles les bases inutilisables
        private void ComboBoxBase_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0)
                return;

            ComboBox combo = sender as ComboBox;

            string text = combo.Items[e.Index]?.ToString() ?? "";

            bool inactive = IsAirbaseInactive(text);

            e.DrawBackground();

            Font font = inactive
                ? new Font(e.Font, FontStyle.Strikeout)
                : e.Font;

            TextRenderer.DrawText(
                e.Graphics,
                text,
                font,
                e.Bounds,
                e.ForeColor,
                TextFormatFlags.Left);

            e.DrawFocusRectangle();

            // IMPORTANT
            // Pourquoi : éviter fuite GDI
            if (inactive)
            {
                font.Dispose();
            }
        }

    }
}
