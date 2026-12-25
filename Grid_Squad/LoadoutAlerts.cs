using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Alertes "loadout" (CampaignMaker seulement). Ce fichier contient deux classes :
    //   LoadoutAlerts  : les règles (un squad / une campagne), le cache des résultats, le scan d'une campagne
    //   CampaignGridLeft (partial) : la colonne "Loadouts" de la liste des campagnes + le scan de toutes les campagnes
    //   Main_Form (partial) : le bouton "Check loadouts" (à gauche du bouton Web MAP) qui lance ce scan directement
    //
    // Un squad est en alerte quand :
    //   - rouge  : aucune tâche proposée par son type n'a de loadout dans la campagne (pays compris),
    //              ou toutes ses tâches cochées sont impossibles
    //   - orange : au moins une tâche cochée est impossible (pas de loadout, autre pays, ou non proposée par le type)
    // Les squads désactivés (inactive) ne sont pas jugés : ils ne volent pas.
    // Les tâches inventées par DCE (Spotter, Escort Jammer) ne sont jamais jugées : pas de loadout dédié, pas dans taskByPlane.
    // La règle "loadout ou non" est dans CampaignLuaData.TaskHasLoadout (la même que la fenêtre d'édition du squad).
    internal static class LoadoutAlerts
    {
        public const int Unknown = -1;   // pas de données loadout (erreur Lua, campagne illisible)
        public const int Ok = 0;
        public const int Warning = 1;
        public const int Error = 2;

        public class CampaignResult
        {
            public int Level = Unknown;
            public string Text = "";
        }

        private class SquadAlert
        {
            public int Level;
            public string Text;
        }

        private static readonly Color ColorWarning = Color.DarkOrange;
        private static readonly Color ColorError = Color.Firebrick;

        // Dernier résultat connu par campagne (pour la session seulement)
        private static readonly Dictionary<string, CampaignResult> _results =
            new Dictionary<string, CampaignResult>(StringComparer.OrdinalIgnoreCase);

        // Alertes des squads de la campagne ouverte (clé = l'objet Squad affiché dans la grille)
        private static Dictionary<Squad, SquadAlert> _squadAlerts = new Dictionary<Squad, SquadAlert>();

        // La campagne ouverte (dernier remplissage des grilles de squads) : sert à la revérifier pendant le scan complet
        private static CampaignContext _lastContext;
        private static List<Squad> _lastSquads;
        private static readonly List<DataGridView> _lastGrids = new List<DataGridView>();

        // Tâches inventées par DCE : jamais jugées (ni "no loadout", ni "not offered")
        private static readonly HashSet<string> FreeTasks =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Spotter", "Escort Jammer" };

        public static bool IsFreeTask(string task)
        {
            return !string.IsNullOrEmpty(task) && FreeTasks.Contains(task);
        }

        public static CampaignResult Get(string campaignName)
        {
            CampaignResult r;
            return !string.IsNullOrEmpty(campaignName) && _results.TryGetValue(campaignName, out r) ? r : null;
        }

        public static void Set(string campaignName, CampaignResult result)
        {
            if (!string.IsNullOrEmpty(campaignName) && result != null)
                _results[campaignName] = result;
        }

        // Un squad : renvoie Ok / Warning / Error, et le texte d'explication (infobulle).
        // Pas de données loadout pour son type : Ok (on ne juge pas sans information).
        public static int CheckSquad(CampaignLuaData lua, Squad s, out string text)
        {
            text = "";

            if (lua == null || s == null || string.IsNullOrEmpty(s.Type) || !lua.LoadoutsKnownForType(s.Type))
                return Ok;

            string reason;
            string detail;

            // Tâches proposées par le type (DCEM_Function). Type absent de la table : on juge sur les loadouts connus.
            HashSet<string> offered = null;
            List<string> offeredList;
            if (lua.TaskByPlane != null && lua.TaskByPlane.TryGetValue(s.Type, out offeredList))
                offered = new HashSet<string>(offeredList);

            IEnumerable<string> pool = offered != null
                ? (IEnumerable<string>)offered
                : lua.LoadoutTasks[s.Type].Keys;

            bool anyValid = false;
            bool otherCountry = false;
            foreach (string t in pool)
            {
                if (IsFreeTask(t) || lua.TaskHasLoadout(s.Type, s.Country, t, out reason, out detail))
                {
                    anyValid = true;
                    break;
                }

                if (reason == "other country")
                    otherCountry = true;
            }

            if (!anyValid)
            {
                text = otherCountry
                    ? "No task of " + s.Type + " has a loadout for " + s.Country + " in this campaign (loadouts exist only for other countries)."
                    : "No task of " + s.Type + " has a loadout in this campaign.";
                return Error;
            }

            var bad = new List<string>();
            int validTicked = 0;

            if (s.Tasks != null)
            {
                foreach (KeyValuePair<string, bool> kv in s.Tasks.OrderBy(k => k.Key))
                {
                    if (!kv.Value)
                        continue;

                    if (IsFreeTask(kv.Key))
                    {
                        validTicked++;
                        continue;
                    }

                    if (offered != null && !offered.Contains(kv.Key))
                    {
                        bad.Add(kv.Key + " (not offered by the type)");
                        continue;
                    }

                    if (lua.TaskHasLoadout(s.Type, s.Country, kv.Key, out reason, out detail))
                        validTicked++;
                    else
                        bad.Add(kv.Key + " (" + reason + ")");
                }
            }

            if (bad.Count == 0)
                return Ok;

            text = "Ticked but impossible: " + string.Join(", ", bad) + ".";

            return validTicked == 0 ? Error : Warning;
        }

        // Une campagne : tous ses squads (Init et Active). Remplit aussi perSquad si on le donne.
        private static CampaignResult Evaluate(CampaignLuaData lua, IEnumerable<Squad> squads, Dictionary<Squad, SquadAlert> perSquad)
        {
            var result = new CampaignResult();

            // Pas de données loadout : Unknown, on ne grise ni n'alerte rien
            if (lua == null || lua.LoadoutTasks == null || squads == null)
                return result;

            result.Level = Ok;

            var lines = new List<string>();
            int total = 0;

            foreach (Squad s in squads)
            {
                if (s == null || s.Squad_Inactive)
                    continue;

                string text;
                int level = CheckSquad(lua, s, out text);

                if (level == Ok)
                    continue;

                if (perSquad != null)
                    perSquad[s] = new SquadAlert { Level = level, Text = text };

                if (level > result.Level)
                    result.Level = level;

                total++;

                if (lines.Count < 12)
                    lines.Add((level == Error ? "[!] " : "[~] ") + s.FolderFile + " " + s.SideString + " - " + s.Name + " (" + s.Type + "): " + text);
            }

            if (total > lines.Count)
                lines.Add("... and " + (total - lines.Count) + " more.");

            result.Text = string.Join(Environment.NewLine, lines);

            return result;
        }

        // Appelée à chaque remplissage d'une grille de squads (Campaign_Edit_Grid_Right.LoadGridStatic).
        // CampaignMaker seulement : recalcule les alertes des squads et le résultat de la campagne ouverte.
        public static void RefreshSquads(DataGridView grid, List<Squad> squads, CampaignContext context)
        {
            // Abonnement refait à chaque fois : le handler passe ainsi APRÈS celui de Campaign_Edit_Grid_Right
            // (qui est réabonné à chaque ouverture de campagne) et complète l'infobulle au lieu de la perdre.
            if (grid != null)
            {
                grid.CellFormatting -= Squad_CellFormatting;
                grid.CellFormatting += Squad_CellFormatting;
            }

            _squadAlerts = new Dictionary<Squad, SquadAlert>();

            // Mémorisé pour le scan complet (bouton Check loadouts), qui revérifie aussi la campagne ouverte
            if (context != _lastContext)
                _lastGrids.Clear();

            _lastContext = context;
            _lastSquads = squads;

            if (grid != null && !_lastGrids.Contains(grid))
                _lastGrids.Add(grid);

            if (ParamConf.UserLevel != UserLevel.CampaignMaker || context == null || squads == null)
                return;

            try
            {
                CampaignResult result = Evaluate(context.LuaData, squads, _squadAlerts);

                Set(context.CampaignName, result);

                if (Main_Form.Instance != null)
                    Main_Form.Instance.dataGridViewCampaigns.Invalidate();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LoadoutAlerts.RefreshSquads : " + ex.Message);
            }
        }

        // Nom du squad : ⚠ devant, couleur, et l'explication ajoutée à l'infobulle de la cellule.
        private static void Squad_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            DataGridView grid = sender as DataGridView;

            if (grid == null || e.RowIndex < 0 || e.ColumnIndex < 0 || _squadAlerts.Count == 0)
                return;

            if (grid.Columns[e.ColumnIndex].DataPropertyName != "DisplayName")
                return;

            Squad s = grid.Rows[e.RowIndex].DataBoundItem as Squad;
            SquadAlert alert;

            if (s == null || !_squadAlerts.TryGetValue(s, out alert))
                return;

            e.CellStyle.ForeColor = alert.Level == Error ? ColorError : ColorWarning;

            if (e.Value != null)
            {
                e.Value = "⚠ " + e.Value;
                e.FormattingApplied = true;
            }

            DataGridViewCell cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            string current = cell.ToolTipText ?? "";

            if (current.IndexOf(alert.Text, StringComparison.Ordinal) < 0)
                cell.ToolTipText = current.Length == 0 ? alert.Text : current + Environment.NewLine + alert.Text;
        }

        // Scan complet, campagne ouverte : Lua relu depuis le disque (dossier Mods et db_loadouts compris),
        // jugé sur les squads affichés (modifications pas encore sauvées comprises), et grilles de squads redessinées.
        // La fenêtre d'édition des squads profite aussi du Lua relu. Renvoie null si ce n'est pas la campagne ouverte.
        public static CampaignResult RescanOpenCampaign(string campaignName)
        {
            if (_lastContext == null || _lastSquads == null
                || !string.Equals(_lastContext.CampaignName, campaignName, StringComparison.OrdinalIgnoreCase))
                return null;

            CampaignLuaData savedCurrent = CampaignLuaData.Current;
            CampaignLuaData lua = null;

            try
            {
                lua = new CampaignLuaLoader().Load(campaignName);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LoadoutAlerts.RescanOpenCampaign('" + campaignName + "') : " + ex.Message);
            }

            if (lua == null)
            {
                CampaignLuaData.Current = savedCurrent;
                return new CampaignResult();   // illisible
            }

            // La campagne ouverte prend les nouvelles données ; sinon on remet ce qui était là
            if (savedCurrent != null && savedCurrent != _lastContext.LuaData)
                CampaignLuaData.Current = savedCurrent;

            _lastContext.LuaData = lua;

            var perSquad = new Dictionary<Squad, SquadAlert>();
            CampaignResult result = Evaluate(lua, _lastSquads, perSquad);
            _squadAlerts = perSquad;

            foreach (DataGridView g in _lastGrids)
            {
                if (g != null && !g.IsDisposed)
                    g.Invalidate();
            }

            return result;
        }

        // Scan d'une campagne qui n'est pas ouverte : charge son Lua et lit ses squads Init et Active.
        // Parser_OobAir et CampaignLuaLoader écrivent dans des variables static (liste des squads de la campagne
        // ouverte, CampaignLuaData.Current...) : on les remet exactement comme elles étaient.
        // Renvoie null si la campagne est illisible.
        public static CampaignResult ScanCampaign(string campaignName)
        {
            List<Squad> savedSquads = List_oob_air_Manager.List_oob_air;
            List<CampaignSquad> savedCampaignSquads = List_oob_air_Manager.List_campaignSquads;
            bool savedNamesTouched = Parser_OobAir.NamesTouched;
            string savedFileParse = ParamCampaign.NameFileParse;
            CampaignLuaData savedCurrent = CampaignLuaData.Current;

            try
            {
                CampaignLuaData lua = new CampaignLuaLoader().Load(campaignName);

                if (lua == null)
                    return null;

                new Parser_OobAir().LoadCampaignSquads(campaignName);

                List<Squad> squads = List_oob_air_Manager.List_oob_air.ToList();

                return Evaluate(lua, squads, null);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LoadoutAlerts.ScanCampaign('" + campaignName + "') : " + ex.Message);
                return null;
            }
            finally
            {
                List_oob_air_Manager.List_oob_air = savedSquads;
                List_oob_air_Manager.List_campaignSquads = savedCampaignSquads;
                Parser_OobAir.NamesTouched = savedNamesTouched;
                ParamCampaign.NameFileParse = savedFileParse;
                CampaignLuaData.Current = savedCurrent;
            }
        }
    }

    // Colonne "Loadouts" de la liste des campagnes (CampaignMaker seulement).
    // Vide = pas encore vérifiée. ✔ vert = rien à signaler. ⚠ orange / rouge = voir l'infobulle.
    // Le résultat d'une campagne est mis à jour à chaque ouverture ; le bouton "Check loadouts"
    // (en haut, à gauche du bouton Web MAP) vérifie toutes les campagnes d'un coup.
    public partial class CampaignGridLeft
    {
        private const string LoadoutColumn = "LoadoutAlert";

        private bool _loadoutAlertHooked = false;
        private bool _loadoutScanRunning = false;

        // Crée la colonne (une seule fois) et la montre ou la cache selon le niveau utilisateur.
        // Appelée au clic sur "Check loadouts" (avant le scan) et, si la ligne a été ajoutée, par UpdateCampaignSetupColumnVisibility.
        internal void GridCampaigns_LoadoutAlert_Sync()
        {
            DataGridView grid = _mainForm.dataGridViewCampaigns;

            if (grid.Columns.Count == 0)
                return;

            if (!grid.Columns.Contains(LoadoutColumn))
            {
                var col = new DataGridViewTextBoxColumn()
                {
                    Name = LoadoutColumn,
                    HeaderText = "Loadouts",
                    ToolTipText = "Result of the loadouts check. Use the Check loadouts button at the top to check ALL campaigns.",
                    Width = 70,
                    ReadOnly = true,
                    SortMode = DataGridViewColumnSortMode.NotSortable
                };

                grid.Columns.Add(col);

                try
                {
                    if (grid.Columns.Contains("Wargame"))
                        col.DisplayIndex = grid.Columns["Wargame"].DisplayIndex + 1;
                }
                catch (Exception ex)
                {
                    FormUtils.LogRegister("Loadouts column : DisplayIndex impossible : " + ex.Message);
                }
            }

            grid.Columns[LoadoutColumn].Visible = ParamConf.UserLevel == UserLevel.CampaignMaker;

            if (!_loadoutAlertHooked)
            {
                _loadoutAlertHooked = true;
                grid.CellPainting += GridCampaigns_LoadoutAlert_CellPainting;
                grid.CellToolTipTextNeeded += GridCampaigns_LoadoutAlert_ToolTip;
            }

            // Le bouton suit le niveau utilisateur
            _mainForm.LoadoutScan_Button_Sync();
        }

        private void GridCampaigns_LoadoutAlert_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            DataGridView grid = _mainForm.dataGridViewCampaigns;

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != LoadoutColumn)
                return;

            e.PaintBackground(e.ClipBounds, true);
            e.Handled = true;

            DataGridViewRow row = grid.Rows[e.RowIndex];
            string name = row.Cells["Name"].Value?.ToString();

            if (DeleteSelectedRowTag.Equals(row.Tag) || string.IsNullOrEmpty(name) || _incompleteOrOrphanNames.Contains(name))
                return;

            LoadoutAlerts.CampaignResult result = LoadoutAlerts.Get(name);

            if (result == null || result.Level == LoadoutAlerts.Unknown)
                return;

            string symbol;
            Color color;

            if (result.Level == LoadoutAlerts.Error)
            {
                symbol = "⚠";
                color = Color.Firebrick;
            }
            else if (result.Level == LoadoutAlerts.Warning)
            {
                symbol = "⚠";
                color = Color.DarkOrange;
            }
            else
            {
                symbol = "✔";
                color = Color.SeaGreen;
            }

            using (var font = new Font("Segoe UI", 14, FontStyle.Bold))
            {
                TextRenderer.DrawText(e.Graphics, symbol, font, e.CellBounds, color,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private void GridCampaigns_LoadoutAlert_ToolTip(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
        {
            DataGridView grid = _mainForm.dataGridViewCampaigns;

            if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != LoadoutColumn)
                return;

            string name = grid.Rows[e.RowIndex].Cells["Name"].Value?.ToString();

            if (string.IsNullOrEmpty(name) || DeleteSelectedRowTag.Equals(grid.Rows[e.RowIndex].Tag))
                return;

            LoadoutAlerts.CampaignResult result = LoadoutAlerts.Get(name);

            if (result == null)
                e.ToolTipText = "Not checked yet. Open the campaign, or use the Check loadouts button at the top.";
            else if (result.Level == LoadoutAlerts.Unknown)
                e.ToolTipText = "The loadouts of this campaign could not be read (see the log).";
            else if (result.Level == LoadoutAlerts.Ok)
                e.ToolTipText = "Every ticked task of every active squad has a loadout.";
            else
                e.ToolTipText = result.Text;
        }

        // Vérifie toutes les campagnes (Init et Active). Appelée directement par le bouton "Check loadouts".
        // Fenêtre modale avec sablier, progression et bouton Cancel :
        // pendant ce temps rien d'autre ne peut être cliqué (le scan touche à des variables static de l'appli).
        internal void LoadoutScan_All()
        {
            if (_loadoutScanRunning)
                return;

            // La colonne doit exister avant le scan (sinon rien ne s'affiche)
            GridCampaigns_LoadoutAlert_Sync();

            DataGridView grid = _mainForm.dataGridViewCampaigns;

            var names = new List<string>();

            foreach (DataGridViewRow row in grid.Rows)
            {
                string name = row.Cells["Name"].Value?.ToString();

                if (DeleteSelectedRowTag.Equals(row.Tag) || string.IsNullOrEmpty(name) || _incompleteOrOrphanNames.Contains(name))
                    continue;

                names.Add(name);
            }

            FormUtils.LogRegister("Loadouts check : " + names.Count + " campaign(s) to check");

            if (names.Count == 0)
            {
                MessageBox.Show("No campaign to check.\r\nOpen the Campaigns tab first, so the list is loaded.",
                    "Loadouts check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Tout est relu depuis le disque : le cache Lua ne voit pas les changements du dossier Mods ni des db_loadouts
            CampaignLuaLoader.ClearCache();

            // La campagne ouverte est jugée sur ses squads affichés (modifications pas encore sauvées comprises)
            string openName = CurrentCampaignEdit != null ? ParamCampaignSelected.NameCampaign : "";

            int nbOk = 0;
            int nbAlert = 0;
            int nbUnreadable = 0;
            int nbDone = 0;
            bool cancelled = false;
            bool started = false;

            _loadoutScanRunning = true;
            _mainForm.UseWaitCursor = true;   // sablier
            Cursor.Current = Cursors.WaitCursor;

            try
            {
                using (var dlg = new Form())
                {
                    dlg.Text = "Loadouts check";
                    dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.MaximizeBox = false;
                    dlg.MinimizeBox = false;
                    dlg.ControlBox = false;
                    dlg.ShowInTaskbar = false;
                    dlg.ClientSize = new Size(440, 130);
                    dlg.UseWaitCursor = true;     // sablier sur toute la fenêtre

                    var lbl = new Label { Location = new Point(12, 14), Size = new Size(416, 20), Text = "Starting..." };
                    var bar = new ProgressBar { Location = new Point(12, 42), Size = new Size(416, 22), Minimum = 0, Maximum = names.Count };
                    var btnCancel = new Button { Text = "Cancel", Location = new Point(338, 84), Size = new Size(90, 28) };

                    btnCancel.Click += (s, e) =>
                    {
                        cancelled = true;
                        btnCancel.Enabled = false;
                        lbl.Text = "Stopping after this campaign...";
                    };

                    dlg.Controls.Add(lbl);
                    dlg.Controls.Add(bar);
                    dlg.Controls.Add(btnCancel);

                    dlg.Shown += (s, e) =>
                    {
                        if (started)
                            return;

                        started = true;

                        try
                        {
                            foreach (string name in names)
                            {
                                if (cancelled)
                                    break;

                                lbl.Text = (nbDone + 1) + " / " + names.Count + " : " + name;

                                bar.Value = nbDone;
                                dlg.Refresh();
                                Application.DoEvents();

                                LoadoutAlerts.CampaignResult result;

                                result = null;

                                if (string.Equals(name, openName, StringComparison.OrdinalIgnoreCase))
                                    result = LoadoutAlerts.RescanOpenCampaign(name);

                                if (result == null)
                                    result = LoadoutAlerts.ScanCampaign(name);

                                if (result == null || result.Level == LoadoutAlerts.Unknown)
                                {
                                    nbUnreadable++;

                                    // Illisible : résultat "inconnu" (case vide, infobulle explicative)
                                    LoadoutAlerts.Set(name, new LoadoutAlerts.CampaignResult());
                                }
                                else
                                {
                                    LoadoutAlerts.Set(name, result);

                                    if (result.Level == LoadoutAlerts.Ok) nbOk++;
                                    else nbAlert++;
                                }

                                nbDone++;
                                grid.InvalidateColumn(grid.Columns[LoadoutColumn].Index);
                            }
                        }
                        catch (Exception ex)
                        {
                            FormUtils.LogRegister("Loadouts check : " + ex.Message);
                        }
                        finally
                        {
                            dlg.Close();
                        }
                    };

                    dlg.ShowDialog(_mainForm);
                }
            }
            finally
            {
                _mainForm.UseWaitCursor = false;
                Cursor.Current = Cursors.Default;
                _loadoutScanRunning = false;
                grid.Invalidate();
            }

            FormUtils.LogRegister("Loadouts check : " + nbDone + " checked, " + nbOk + " ok, " + nbAlert + " with alerts, " + nbUnreadable + " unreadable");

            MessageBox.Show(
                (cancelled ? "Loadouts check stopped.\r\n\r\n" : "Loadouts check done.\r\n\r\n")
                + "Campaigns checked: " + nbDone + " of " + names.Count + "\r\n"
                + "No problem: " + nbOk + "\r\n"
                + "With alerts: " + nbAlert + "\r\n"
                + "Could not be read: " + nbUnreadable + "\r\n\r\n"
                + "Move the mouse over the symbol in the Loadouts column to see the details.",
                "Loadouts check", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // Le bouton "Check loadouts" (un seul, pour toutes les campagnes) : dans la ligne des onglets,
    // juste à gauche du bouton Web MAP. Visible sur l'onglet Campaigns, en CampaignMaker seulement.
    // Il se crée, se place et se montre tout seul : il suffit d'appeler LoadoutScan_Button_Sync() une fois
    // dans le constructeur de Main_Form, après la création du bouton Web MAP.
    public partial class Main_Form
    {
        private Button _btnLoadoutScan;
        private ToolTip _tipLoadoutScan;

        internal void LoadoutScan_Button_Sync()
        {
            try
            {
                if (_btnLoadoutScan == null)
                    LoadoutScan_Button_Create();

                LoadoutScan_Button_Place();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Loadouts button : " + ex);
            }
        }

        private void LoadoutScan_Button_Create()
        {
            _btnLoadoutScan = new Button
            {
                Text = "Check loadouts",
                Width = 110,
                Height = 22,
                TabStop = false,
                Visible = false
            };

            _tipLoadoutScan = new ToolTip();
            _tipLoadoutScan.SetToolTip(_btnLoadoutScan,
                "Check the loadouts of ALL campaigns (Init and Active).\r\n"
                + "The result appears in the Loadouts column of the list. It can take a while.");

            // Appel direct de la liste des campagnes : rien d'autre à brancher pour que le bouton marche
            _btnLoadoutScan.Click += (s, e) =>
            {
                try
                {
                    if (CampaignGridLeft == null)
                    {
                        MessageBox.Show("The campaign list is not ready.", "Loadouts check");
                        return;
                    }

                    CampaignGridLeft.LoadoutScan_All();
                }
                catch (Exception ex)
                {
                    UseWaitCursor = false;
                    FormUtils.LogRegister("Loadouts check : " + ex);
                    MessageBox.Show("Loadouts check failed:\r\n" + ex.Message, "Loadouts check",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            // Sur la fenêtre elle-même, comme le bouton Web MAP
            Controls.Add(_btnLoadoutScan);

            // Il suit la ligne des onglets (redimensionnement, bandeau d'aide) et l'onglet choisi
            tabControl_LEFT.SizeChanged += (s, e) => LoadoutScan_Button_Place();
            tabControl_LEFT.LocationChanged += (s, e) => LoadoutScan_Button_Place();
            tabControl_LEFT.SelectedIndexChanged += (s, e) => LoadoutScan_Button_Place();
            Shown += (s, e) => LoadoutScan_Button_Place();

            // Le passage Player / CampMaker n'a pas d'évènement : on vérifie quand l'appli ne fait rien.
            // Ça ne coûte qu'une comparaison, et on ne touche au bouton que si ça a changé.
            Application.Idle += (s, e) =>
            {
                if (_btnLoadoutScan != null && !_btnLoadoutScan.IsDisposed && _btnLoadoutScan.Visible != LoadoutScan_Button_Wanted())
                    LoadoutScan_Button_Place();
            };

            FormUtils.LogRegister("Loadouts button created");
        }

        // Onglet Campaigns et CampaignMaker
        private bool LoadoutScan_Button_Wanted()
        {
            return tabControl_LEFT.SelectedTab == tabPageLeft_Campaigns
                && ParamConf.UserLevel == UserLevel.CampaignMaker;
        }

        private void LoadoutScan_Button_Place()
        {
            if (_btnLoadoutScan == null || _btnLoadoutScan.IsDisposed || tabControl_LEFT.TabCount == 0)
                return;

            // Même ligne que les onglets (même calcul que PlaceWebToggle), juste à gauche du bouton Web MAP
            Rectangle tab = tabControl_LEFT.GetTabRect(0);
            int webLeft = _webToggle != null ? _webToggle.Left : tabControl_LEFT.Right - 6;

            _btnLoadoutScan.Height = tab.Height;
            _btnLoadoutScan.Location = new Point(webLeft - _btnLoadoutScan.Width - 10, tabControl_LEFT.Top + tab.Top);
            _btnLoadoutScan.Visible = LoadoutScan_Button_Wanted();
            _btnLoadoutScan.BringToFront();
        }
    }
    // io.popen sans fenêtre DOS.
    // Le io.popen d'origine lance cmd.exe avec une console : DCE_Manager étant une appli fenêtrée, chaque appel
    // fait clignoter une fenêtre noire (DCEM_Function.lua liste ainsi db_loadouts et le dossier Mods, 2 fois par campagne).
    // On le remplace, dans chaque état Lua de DCE_Manager, par la même commande lancée sans fenêtre.
    // Seule la lecture ("r", le cas de tous les scripts) est remplacée ; l'écriture ("w") garde l'original.
    // Branché dans DcemLua.NewState().
    public static class LuaHiddenPopen
    {
        public static void Install(Lua lua)
        {
            try
            {
                lua.RegisterFunction("DCEM_HiddenPopenRun", typeof(LuaHiddenPopen).GetMethod("Run"));

                lua.DoString(@"
if io and io.popen and DCEM_HiddenPopenRun then
    local run = DCEM_HiddenPopenRun
    local original = io.popen

    io.popen = function(cmd, mode)
        if mode ~= nil and mode ~= 'r' then
            return original(cmd, mode)
        end

        local out = run(cmd)
        if out == nil then
            return nil, 'popen failed'
        end

        local pos = 1
        local f = {}

        function f:read(fmt)
            fmt = fmt or 'l'
            if type(fmt) == 'string' then
                fmt = fmt:gsub('^%*', '')
                fmt = fmt:sub(1, 1)
            end

            if fmt == 'a' then
                local r = out:sub(pos)
                pos = #out + 1
                return r
            end

            if pos > #out then
                return nil
            end

            if fmt == 'l' or fmt == 'L' then
                local s, e = out:find('\r?\n', pos)
                local line
                if s then
                    if fmt == 'L' then line = out:sub(pos, e) else line = out:sub(pos, s - 1) end
                    pos = e + 1
                else
                    line = out:sub(pos)
                    pos = #out + 1
                end
                return line
            end

            return nil
        end

        function f:lines()
            return function() return f:read('l') end
        end

        function f:close()
            return true, 'exit', 0
        end

        return f
    end
end
");
            }
            catch (Exception ex)
            {
                // En cas de souci, le io.popen d'origine reste en place (fenêtres DOS, mais ça marche)
                FormUtils.LogRegister("LuaHiddenPopen.Install : " + ex.Message);
            }
        }

        // Même chose que io.popen : "cmd.exe /c <commande>", mais sans fenêtre. Renvoie la sortie, ou null si échec.
        public static string Run(string command)
        {
            try
            {
                var psi = new ProcessStartInfo("cmd.exe", "/c " + command)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    // dir et reg écrivent dans le jeu de caractères de la console (OEM)
                    StandardOutputEncoding = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage)
                };

                using (Process p = Process.Start(psi))
                {
                    p.ErrorDataReceived += (s, e) => { };   // vidé à part, sinon le processus peut se bloquer
                    p.BeginErrorReadLine();

                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(30000);

                    return output;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("LuaHiddenPopen.Run('" + command + "') : " + ex.Message);
                return null;
            }
        }
    }
}
