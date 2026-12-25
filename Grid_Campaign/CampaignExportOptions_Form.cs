// Fichier : CampaignExportOptions_Form.cs
// But : choix avant un Export (contenu, zips separes, taille maximum) avec la taille prevue,
// puis lancement de l'export et compte-rendu.
// Le dossier Doc part toujours avec la campagne (plus de case a cocher) : il contient les listes du joueur
// (livrees et mods a telecharger, lues par l'onglet Downloads).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Fenetre ecrite entierement en code : pas de Designer.cs
    internal class CampaignExportOptions_Form : Form
    {
        private readonly RadioButton radioBoth = new RadioButton { Text = "Campaign and liveries", AutoSize = true, Checked = true };
        private readonly RadioButton radioCampaign = new RadioButton { Text = "Campaign only", AutoSize = true };
        private readonly RadioButton radioLiveries = new RadioButton { Text = "Liveries only (skins)", AutoSize = true };
        private readonly CheckBox checkSeparate = new CheckBox { Text = "Put the liveries in a separate zip", AutoSize = true };
        private readonly CheckBox checkLimit = new CheckBox { Text = "Maximum size of a zip (MB) :", AutoSize = true };
        private readonly NumericUpDown numericLimit = new NumericUpDown { Minimum = 100, Maximum = 2000, Increment = 100, Value = 500, Width = 80, Enabled = false };
        private readonly Label labelSize = new Label { AutoSize = true, Text = "Calculating size...", Margin = new Padding(3, 10, 3, 10) };
        private readonly Button buttonExport = new Button { Text = "Export", DialogResult = DialogResult.OK, Width = 90, Height = 28, Enabled = false };
        private readonly Button buttonCancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Width = 90, Height = 28 };
        private readonly CancellationTokenSource _cancelScan = new CancellationTokenSource();

        // Calcule a l'ouverture, puis reutilise par l'export (les livrees ne sont cherchees qu'une fois)
        private ExportPlan _plan;

        private CampaignExportOptions_Form(string campaignsRoot, string campaignName)
        {
            Text = "Export options — " + campaignName;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var panel = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                Padding = new Padding(12),
                MinimumSize = new Size(430, 0)
            };

            var limitLine = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            limitLine.Controls.Add(checkLimit);
            limitLine.Controls.Add(numericLimit);

            var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            buttons.Controls.Add(buttonExport);
            buttons.Controls.Add(buttonCancel);

            panel.Controls.AddRange(new Control[] { radioBoth, radioCampaign, radioLiveries, checkSeparate, limitLine, labelSize, buttons });
            Controls.Add(panel);

            AcceptButton = buttonExport;
            CancelButton = buttonCancel;

            EventHandler changed = (s, e) => RefreshChoices();
            radioBoth.CheckedChanged += changed;
            radioCampaign.CheckedChanged += changed;
            radioLiveries.CheckedChanged += changed;
            checkSeparate.CheckedChanged += changed;
            checkLimit.CheckedChanged += changed;
            numericLimit.ValueChanged += changed;

            FormClosed += (s, e) => _cancelScan.Cancel();

            Shown += async (s, e) =>
            {
                try
                {
                    CancellationToken token = _cancelScan.Token;
                    ExportPlan plan = await Task.Run(() => CampaignExporter.BuildPlan(campaignsRoot, campaignName, token), token);

                    if (IsDisposed)
                        return;

                    _plan = plan;
                    RefreshChoices();
                }
                catch (OperationCanceledException)
                {
                    // fenetre fermee pendant le calcul
                }
                catch (Exception ex)
                {
                    FormUtils.ErrorGeneral_BoxOrLog(ex, "Export campaign (size)", campaignName, true, true);
                    if (!IsDisposed)
                        labelSize.Text = "Size calculation failed, see log.txt.";
                }
            };

            RefreshChoices();
        }

        private ExportOptions Options
        {
            get
            {
                return new ExportOptions
                {
                    Campaign = !radioLiveries.Checked,
                    Liveries = !radioCampaign.Checked,
                    Doc = !radioLiveries.Checked,          // Doc part toujours avec la campagne
                    SeparateLiveries = checkSeparate.Checked,
                    MaxBytes = checkLimit.Checked ? (long)numericLimit.Value * 1024 * 1024 : 0
                };
            }
        }

        // Grise ce qui n'a pas de sens et recalcule le texte des tailles
        private void RefreshChoices()
        {
            checkSeparate.Enabled = radioBoth.Checked;
            numericLimit.Enabled = checkLimit.Checked;

            if (_plan == null)
                return;

            ExportOptions options = Options;
            long campaign = options.Campaign ? _plan.CampaignBytes + (options.Doc ? _plan.DocBytes : 0) : 0;
            long liveries = options.Liveries ? _plan.Liveries.Sum(l => l.Bytes) : 0;

            int liveryZips = 0;
            if (options.Liveries && CampaignExporter.UseSeparateZips(_plan, options))
                liveryZips = CampaignExporter.MakeGroups(_plan, options.MaxBytes).Count;

            string text = "Campaign : " + CampaignExporter.SizeText(campaign) + "\r\n"
                + "Liveries : " + (options.Liveries ? _plan.Liveries.Count + " to pack, " + CampaignExporter.SizeText(liveries) : "not packed") + "\r\n"
                + "Forbidden : " + _plan.Forbidden.Count + "     Not found on this PC : " + _plan.Missing.Count + "\r\n"
                + "Total : up to " + CampaignExporter.SizeText(campaign + liveries) + "\r\n"
                + "Result : " + (options.Campaign ? "1 campaign zip" : "") + (options.Campaign && liveryZips > 0 ? " + " : "")
                + (liveryZips > 0 ? liveryZips + " livery zip(s)" : "");

            if (options.MaxBytes > 0 && campaign > options.MaxBytes)
                text += "\r\nThe campaign alone is bigger than the maximum size (it is never split).";

            labelSize.Text = text;
            buttonExport.Enabled = options.Campaign || _plan.Liveries.Count > 0;
        }

        // Tout l'export : choix, nom du fichier, progression, compte-rendu
        public static async Task RunExportAsync(Form owner, string campaignsRoot, string name)
        {
            ExportOptions options;
            ExportPlan plan;

            using (var dialog = new CampaignExportOptions_Form(campaignsRoot, name))
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK)
                    return;

                options = dialog.Options;
                plan = dialog._plan;
            }

            string destination;

            using (var save = new SaveFileDialog())
            {
                save.Filter = "Campaign package (*.zip)|*.zip";
                save.FileName = options.Campaign ? name + ".zip" : name + "_Liveries.zip";
                save.Title = "Export campaign '" + name + "'";

                if (save.ShowDialog(owner) != DialogResult.OK)
                    return;

                destination = save.FileName;
            }

            ExportResult result = null;

            using (var progressForm = new CampaignProgress_Form("Export campaign"))
            {
                progressForm.Show(owner);
                owner.Enabled = false;

                var progress = new Progress<CampaignProgressInfo>(p => progressForm.UpdateProgress(p));
                IProgress<CampaignProgressInfo> reporter = progress;
                CancellationToken token = progressForm.Token;

                try
                {
                    // Long (livrees = centaines de Mo) : jamais sur le thread de l'interface
                    result = await Task.Run(() => CampaignExporter.ExportCampaign(
                        campaignsRoot, name, destination, options, plan, p => reporter.Report(p), token), token);
                }
                catch (OperationCanceledException)
                {
                    FormUtils.LogRegister("Export campaign | annule par l'utilisateur : " + name);
                }
                catch (Exception ex)
                {
                    owner.Enabled = true;
                    FormUtils.ErrorGeneral_BoxOrLog(ex, "Export campaign", name, true, true);
                    return;
                }
                finally
                {
                    owner.Enabled = true;
                }
            }

            if (result == null)
            {
                MessageBox.Show("Export cancelled.", "Export", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var lines = new List<string>(result.Report);

            if (result.Files.Count > 0)
            {
                lines.Insert(0, "Files created :\r\n" + string.Join("\r\n",
                    result.Files.Select(f => "  " + Path.GetFileName(f) + "  (" + CampaignExporter.SizeText(new FileInfo(f).Length) + ")")));

                if (result.Files.Count > 1)
                    lines.Add("Give ALL these files to the player, in the same folder. DCE_Manager installs them together.");
            }

            using (var reportForm = new CampaignExportReport_Form("Export result", string.Join("\r\n\r\n", lines)))
            {
                reportForm.ShowDialog(owner);
            }

            if (result.Files.Count > 0)
                Process.Start(new ProcessStartInfo { FileName = "explorer.exe", Arguments = "/select,\"" + result.Files[0] + "\"", UseShellExecute = true });
        }
    }
}
