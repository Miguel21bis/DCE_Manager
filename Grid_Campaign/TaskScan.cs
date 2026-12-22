using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // TEMPORAIRE : bouton "Check tasks" (information pour le CampaignMaker, pas gardee dans le temps).
    // Scanne toutes les campagnes (Init et Active) et liste les tasks COCHEES qui ne sont pas dans le referentiel
    // (taskByPlane de DCEM_Function.lua pour le type d'avion). Resultat : log + MessageBox, rien n'est modifie.
    // Spotter et Escort Jammer sont ignorees (inventees par DCE). Un type absent de taskByPlane (avion de mod)
    // ne peut pas etre juge : il est liste a part.
    // Pour tout enlever plus tard : supprimer ce fichier et la ligne TaskScan_Button_Sync(); du constructeur de Main_Form.
    internal static class TaskScan
    {
        public class Hit
        {
            public string Campaign;
            public string Folder;
            public string Side;
            public string Squad;
            public string Type;
            public bool Inactive;
            public List<string> Tasks = new List<string>();
        }

        public class Result
        {
            public List<Hit> OutOfRef = new List<Hit>();      // type connu, task cochee non proposee
            public List<Hit> UnknownType = new List<Hit>();   // type absent du referentiel, tasks cochees
        }

        // La regle seule (sans lecture de fichier) : facile a tester
        public static Result Judge(string campaign, Dictionary<string, List<string>> taskByPlane, IEnumerable<Squad> squads)
        {
            var res = new Result();

            foreach (Squad s in squads)
            {
                if (s == null || s.Tasks == null || string.IsNullOrEmpty(s.Type))
                    continue;

                List<string> offeredList;
                bool known = taskByPlane.TryGetValue(s.Type, out offeredList);
                HashSet<string> offered = known ? new HashSet<string>(offeredList) : null;

                var hit = new Hit
                {
                    Campaign = campaign,
                    Folder = s.FolderFile + "",
                    Side = s.SideString + "",
                    Squad = s.Name,
                    Type = s.Type,
                    Inactive = s.Squad_Inactive
                };

                foreach (KeyValuePair<string, bool> kv in s.Tasks.OrderBy(k => k.Key))
                {
                    if (!kv.Value || LoadoutAlerts.IsFreeTask(kv.Key))
                        continue;

                    if (!known || !offered.Contains(kv.Key))
                        hit.Tasks.Add(kv.Key);
                }

                if (hit.Tasks.Count == 0)
                    continue;

                if (known) res.OutOfRef.Add(hit);
                else res.UnknownType.Add(hit);
            }

            return res;
        }

        // Une campagne non ouverte : lit son Lua et ses squads Init et Active.
        // Comme LoadoutAlerts.ScanCampaign : les variables static de l'appli sont remises comme avant. null = illisible.
        public static Result ScanCampaign(string campaignName)
        {
            List<Squad> savedSquads = List_oob_air_Manager.List_oob_air;
            List<CampaignSquad> savedCampaignSquads = List_oob_air_Manager.List_campaignSquads;
            bool savedNamesTouched = Parser_OobAir.NamesTouched;
            string savedFileParse = ParamCampaign.NameFileParse;
            CampaignLuaData savedCurrent = CampaignLuaData.Current;

            try
            {
                CampaignLuaData lua = new CampaignLuaLoader().Load(campaignName);

                if (lua == null || lua.TaskByPlane == null)
                    return null;

                new Parser_OobAir().LoadCampaignSquads(campaignName);

                List<Squad> squads = List_oob_air_Manager.List_oob_air.ToList();

                return Judge(campaignName, lua.TaskByPlane, squads);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("TaskScan.ScanCampaign('" + campaignName + "') : " + ex.Message);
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

        public static string Line(Hit h)
        {
            return h.Campaign + " | " + h.Folder + " | " + h.Side + " | " + h.Squad + " | " + h.Type
                + " | " + string.Join(", ", h.Tasks) + (h.Inactive ? " | inactive" : "");
        }
    }

    public partial class CampaignGridLeft
    {
        private bool _taskScanRunning = false;

        // Meme principe que LoadoutScan_All : fenetre modale avec progression et Cancel
        internal void TaskScan_All()
        {
            if (_taskScanRunning)
                return;

            DataGridView grid = _mainForm.dataGridViewCampaigns;
            var names = new List<string>();

            foreach (DataGridViewRow row in grid.Rows)
            {
                string name = row.Cells["Name"].Value?.ToString();

                if (DeleteSelectedRowTag.Equals(row.Tag) || string.IsNullOrEmpty(name) || _incompleteOrOrphanNames.Contains(name))
                    continue;

                names.Add(name);
            }

            if (names.Count == 0)
            {
                MessageBox.Show("No campaign to check.\r\nOpen the Campaigns tab first, so the list is loaded.",
                    "Tasks check", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            FormUtils.LogRegister("Tasks check : " + names.Count + " campaign(s) to check");

            // Tout est relu depuis le disque
            CampaignLuaLoader.ClearCache();

            var outOfRef = new List<TaskScan.Hit>();
            var unknownType = new List<TaskScan.Hit>();
            var unreadable = new List<string>();
            int nbDone = 0;
            bool cancelled = false;
            bool started = false;

            _taskScanRunning = true;
            _mainForm.UseWaitCursor = true;
            Cursor.Current = Cursors.WaitCursor;

            try
            {
                using (var dlg = new Form())
                {
                    dlg.Text = "Tasks check";
                    dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                    dlg.StartPosition = FormStartPosition.CenterParent;
                    dlg.MaximizeBox = false;
                    dlg.MinimizeBox = false;
                    dlg.ControlBox = false;
                    dlg.ShowInTaskbar = false;
                    dlg.ClientSize = new Size(440, 130);
                    dlg.UseWaitCursor = true;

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

                                TaskScan.Result r = TaskScan.ScanCampaign(name);

                                if (r == null)
                                {
                                    unreadable.Add(name);
                                }
                                else
                                {
                                    outOfRef.AddRange(r.OutOfRef);
                                    unknownType.AddRange(r.UnknownType);
                                }

                                nbDone++;
                            }
                        }
                        catch (Exception ex)
                        {
                            FormUtils.LogRegister("Tasks check : " + ex.Message);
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
                _taskScanRunning = false;
            }

            // Log : seulement ce qui est hors referentiel
            FormUtils.LogRegister("Tasks check : " + nbDone + " checked, " + outOfRef.Count + " squad(s) with ticked tasks out of the reference, "
                + unknownType.Count + " squad(s) of a type not in the reference, " + unreadable.Count + " unreadable");

            foreach (TaskScan.Hit h in outOfRef)
                FormUtils.LogRegister("Tasks check | OUT OF REFERENCE | " + TaskScan.Line(h));

            foreach (TaskScan.Hit h in unknownType)
                FormUtils.LogRegister("Tasks check | TYPE NOT IN REFERENCE | " + TaskScan.Line(h));

            foreach (string n in unreadable)
                FormUtils.LogRegister("Tasks check | UNREADABLE | " + n);

            // MessageBox : la meme chose, limitee en longueur (le reste est dans le log)
            var lines = new List<string>();
            lines.Add((cancelled ? "Tasks check stopped." : "Tasks check done.") + " Campaigns checked: " + nbDone + " of " + names.Count);
            lines.Add("");

            if (outOfRef.Count == 0)
            {
                lines.Add("No ticked task out of the reference.");
            }
            else
            {
                lines.Add("TICKED TASKS OUT OF THE REFERENCE (" + outOfRef.Count + "):");
                lines.AddRange(outOfRef.Take(20).Select(TaskScan.Line));
                if (outOfRef.Count > 20) lines.Add("... and " + (outOfRef.Count - 20) + " more (see the log).");
            }

            if (unknownType.Count > 0)
            {
                lines.Add("");
                lines.Add("TYPE NOT IN THE REFERENCE, cannot be judged (" + unknownType.Count + "):");

                // Par type : plus lisible qu'une ligne par squad
                foreach (var g in unknownType.GroupBy(h => h.Type).OrderBy(g => g.Key).Take(15))
                    lines.Add(g.Key + " : " + string.Join(", ", g.Select(h => h.Campaign).Distinct()));

                lines.Add("(details in the log)");
            }

            if (unreadable.Count > 0)
            {
                lines.Add("");
                lines.Add("Could not be read: " + string.Join(", ", unreadable));
            }

            MessageBox.Show(string.Join("\r\n", lines), "Tasks check", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    // Le bouton "Check tasks" : dans la ligne des onglets, juste a gauche du bouton "Check loadouts".
    // Il se cree et se place tout seul : il suffit d'appeler TaskScan_Button_Sync() une fois dans le constructeur de Main_Form,
    // apres LoadoutScan_Button_Sync().
    public partial class Main_Form
    {
        private Button _btnTaskScan;

        internal void TaskScan_Button_Sync()
        {
            try
            {
                if (_btnTaskScan == null)
                    TaskScan_Button_Create();

                TaskScan_Button_Place();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Tasks button : " + ex);
            }
        }

        private void TaskScan_Button_Create()
        {
            _btnTaskScan = new Button
            {
                Text = "Check tasks",
                Width = 95,
                Height = 22,
                TabStop = false,
                Visible = false
            };

            new ToolTip().SetToolTip(_btnTaskScan,
                "List the ticked tasks that are not in the reference (taskByPlane), in ALL campaigns (Init and Active).\r\n"
                + "Information only, nothing is changed. Result in a message box and in the log.");

            _btnTaskScan.Click += (s, e) =>
            {
                try
                {
                    if (CampaignGridLeft == null)
                    {
                        MessageBox.Show("The campaign list is not ready.", "Tasks check");
                        return;
                    }

                    CampaignGridLeft.TaskScan_All();
                }
                catch (Exception ex)
                {
                    UseWaitCursor = false;
                    FormUtils.LogRegister("Tasks check : " + ex);
                    MessageBox.Show("Tasks check failed:\r\n" + ex.Message, "Tasks check", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            Controls.Add(_btnTaskScan);

            tabControl_LEFT.SizeChanged += (s, e) => TaskScan_Button_Place();
            tabControl_LEFT.LocationChanged += (s, e) => TaskScan_Button_Place();
            tabControl_LEFT.SelectedIndexChanged += (s, e) => TaskScan_Button_Place();
            Shown += (s, e) => TaskScan_Button_Place();

            // Le bouton "Check loadouts" bouge de son cote (a son rythme) : on se recale quand l'appli ne fait rien.
            // Deux comparaisons seulement ; on ne touche au bouton que si ca a change.
            Application.Idle += (s, e) =>
            {
                if (_btnTaskScan != null && !_btnTaskScan.IsDisposed
                    && (_btnTaskScan.Visible != LoadoutScan_Button_Wanted() || _btnTaskScan.Location != TaskScan_Button_Target()))
                    TaskScan_Button_Place();
            };
        }

        private Point TaskScan_Button_Target()
        {
            Rectangle tab = tabControl_LEFT.GetTabRect(0);

            int left;
            if (_btnLoadoutScan != null && !_btnLoadoutScan.IsDisposed)
                left = _btnLoadoutScan.Left;
            else
                left = _webToggle != null ? _webToggle.Left : tabControl_LEFT.Right - 6;

            return new Point(left - _btnTaskScan.Width - 10, tabControl_LEFT.Top + tab.Top);
        }

        private void TaskScan_Button_Place()
        {
            if (_btnTaskScan == null || _btnTaskScan.IsDisposed || tabControl_LEFT.TabCount == 0)
                return;

            Rectangle tab = tabControl_LEFT.GetTabRect(0);

            _btnTaskScan.Height = tab.Height;
            _btnTaskScan.Location = TaskScan_Button_Target();
            _btnTaskScan.Visible = LoadoutScan_Button_Wanted();
            _btnTaskScan.BringToFront();
        }
    }
}
