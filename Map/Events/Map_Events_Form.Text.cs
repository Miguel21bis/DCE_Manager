using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Carte des événements du debrief : textes (libellés, info-bulles, fiche) et encart Briefing
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Textes
        // ------------------------------------------------------------------

        private static string FmtT(double t)
        {
            int s = (int)Math.Round(t);
            return "T+" + (s / 60) + ":" + (s % 60).ToString("00");
        }

        private static string KindLabel(Map_Event e)
        {
            switch (e.Kind)
            {
                case "air_lost": return e.Category == "helicopter" ? "Helicopter lost" : "Aircraft lost";
                case "target_obj": return e.Status == "dead" ? "Target object (destroyed earlier)" : (e.DeadAt >= 0 ? "Target object (destroyed later)" : "Target object NOT destroyed");
                case "ground_kill": return "Vehicle destroyed";
                case "ship_kill": return "Ship destroyed";
                case "static_kill": return "Static destroyed";
                case "scenery_kill": return e.Target != "" ? "Target object destroyed" : "Scenery destroyed";
                case "eject": return "Pilot ejected";
                case "pilot_dead": return "Pilot killed";
                case "pilot_sar": return e.Current ? "Pilot waiting (SAR)" : "Pilot waiting (old)";
                case "rescue": return "Pilot rescued";
                case "landing": return e.Cause == "airlift" ? "Airlift: landed" : "Helicopter landed away from its base";
                case "damage": return "Aircraft damaged";
                case "bomb": return "Bomb impact";
                default: return e.Kind;
            }
        }

        private static string DisplayName(Map_Event e)
        {
            if (e.Kind == "scenery_kill") return e.Element != "" ? e.Element : (e.Type != "" ? e.Type : "scenery object");
            if (e.Kind == "bomb") return e.Weapon != "" ? e.Weapon : "bomb";
            return e.Name != "" ? e.Name : e.Type;
        }

        private static string PosText(Map_Event e)
        {
            if (!e.HasPos) return "unknown (not in the mission log)";
            switch (e.PosSrc)
            {
                case "eject": return "exact (ejection point)";
                case "sar_approx": return "approximate (where the pilot landed)";
                case "oob_start": return "approximate (start position of the aircraft)";
                case "scen": return e.Kind == "target_obj" ? "position of the target object" : "position of the scenery object";
                case "sar": return "position of the SAR zone";
                case "impact": return "impact point";
                case "pickup": return "where the pilot was picked up";
                case "land": return "landing point";
                case "hit": return "position of the aircraft when hit";
                default: return e.PosSrc;
            }
        }

        // Texte de l'info-bulle : court, même architecture pour toutes les icônes (la fiche du panneau, elle, reste complète)
        //   ligne 0 : l'heure ; puis Type (alias) ; le nom ou le vol ; la cause ; et seulement l'indispensable (le tueur)
        private string TipText(Map_Event e)
        {
            if (e.Kind == "target_obj") return DisplayName(e) + (e.Target != "" ? "\nTarget: " + e.Target : "");       // le nom, et la cible dont il fait partie

            var sb = new StringBuilder();
            string tn = TypeName(e.Type);

            if (e.Kind == "killer_gnd")
            {
                sb.AppendLine(tn != "" ? tn : e.Name);
                if (e.Target != "") sb.AppendLine("Group: " + e.Target);
                if (e.Info != "") sb.AppendLine("Victim: " + e.Info);
                return sb.ToString().TrimEnd();
            }

            // Ligne 0 : l'heure (et, pour les icônes qu'on ne devine pas, un mot)
            string head = FmtT(e.T);
            switch (e.Kind)
            {
                case "eject": head += "   Ejected"; break;
                case "pilot_dead": head += "   Pilot killed"; break;
                case "pilot_sar": head = e.Current ? "Pilot waiting" : "Pilot waiting (old)"; break;
                case "rescue": head += "   Pilot rescued"; break;
                case "landing": head += "   Landed"; break;
                case "damage": head += "   Damaged"; break;
            }
            sb.AppendLine(head);

            switch (e.Kind)
            {
                case "bomb":
                    sb.AppendLine(e.Weapon != "" ? e.Weapon + (e.Mass > 0 ? " (" + e.Mass.ToString("0", CultureInfo.InvariantCulture) + " kg)" : "") : "bomb");
                    break;

                case "air_lost":
                case "damage":
                case "eject":
                case "pilot_dead":
                case "pilot_sar":
                case "landing":
                    if (tn != "") sb.AppendLine("Type: " + tn);
                    if (e.Flight != "") sb.AppendLine(e.Flight);
                    if (e.Pilot != "" && e.Kind != "air_lost" && e.Kind != "damage") sb.AppendLine("Pilot: " + e.Pilot);
                    if (e.Kind == "damage" && e.Health >= 0) sb.AppendLine("Life left: " + e.Health.ToString("0", CultureInfo.InvariantCulture) + " %");
                    if (e.Kind == "pilot_sar" && e.Status != "") sb.AppendLine("Status: " + e.Status);
                    if (e.Cause != "" && e.Kind != "pilot_sar") sb.AppendLine("Cause: " + e.Cause);
                    break;

                case "rescue":
                    if (e.Unit != "") sb.AppendLine(e.Unit);
                    break;

                default:        // ground_kill, static_kill, ship_kill, scenery_kill
                    if (tn != "") sb.AppendLine("Type: " + tn);
                    string nm = DisplayName(e);
                    if (nm != "" && nm != e.Type && nm != tn) sb.AppendLine(nm);
                    break;
            }

            // Le tueur : seulement l'essentiel (le vol, ou le type du tireur au sol)
            if (e.Kind != "bomb" && e.Kind != "eject" && e.Kind != "pilot_sar" && e.Kind != "rescue" && e.Kind != "landing")
            {
                string by = e.GroundKiller ? (TypeName(e.KillerType) != "" ? TypeName(e.KillerType) : e.Killer)
                                           : (e.KillerFlight != "" ? e.KillerFlight : (TypeName(e.KillerType) != "" ? TypeName(e.KillerType) : e.Killer));
                if (by != "") sb.AppendLine("By: " + by);
            }
            else if (e.Kind == "bomb" && e.KillerFlight != "") sb.AppendLine("By: " + e.KillerFlight);

            return sb.ToString().TrimEnd();
        }

        private string Describe(Map_Event e)
        {
            if (e.Kind == "killer_gnd")
                return "Ground unit that shot at the selected aircraft\nUnit:     " + e.Name + (e.Type != "" ? "  [" + e.Type + "]" : "") + "\nGroup:    " + e.Target + "  (the other units of the group are the small squares)\nSide:     " + e.Side
                    + "\nPosition: start position of the mission (the unit may have moved)" + (e.Info != "" ? "\nVictim:   " + e.Info : "");
            var sb = new StringBuilder();
            sb.AppendLine((e.Kind == "target_obj" ? "" : FmtT(e.T) + "   ") + KindLabel(e));
            if (e.TimeGuess) sb.AppendLine("(time estimated: no time in the file, time of the nearest bomb impact)");
            string name = DisplayName(e);
            if (name != "") sb.AppendLine(name);

            if (e.Side != "") sb.AppendLine("Side:     " + e.Side);
            if (e.Type != "" && e.Type != name) sb.AppendLine("Type:     " + TypeName(e.Type) + (TypeName(e.Type) != e.Type ? " [" + e.Type + "]" : "") + (e.Category != "" ? " (" + e.Category + ")" : ""));
            if (e.Flight != "") sb.AppendLine("Flight:   " + e.Flight);
            if (e.Flight != "" && PlayersOf(e.Flight).Count > 0) sb.AppendLine("Players:  " + string.Join(", ", PlayersOf(e.Flight)));
            if (e.Unit != "" && e.Kind == "pilot_sar") sb.AppendLine("Aircraft: " + e.Unit);
            if (e.Unit != "" && e.Kind == "rescue") sb.AppendLine("Helicopter: " + e.Unit);
            if (e.Kind == "damage" && e.Health >= 0) sb.AppendLine("Life left: " + e.Health.ToString("0", CultureInfo.InvariantCulture) + " %");
            if (e.Pilot != "") sb.AppendLine("Pilot:    " + e.Pilot);
            string victimWho;
            if (_unitPlayer.TryGetValue(UnitNameOf(e), out victimWho) && victimWho != e.Pilot) sb.AppendLine("Player:   " + victimWho);
            if (e.Kind == "pilot_sar")
            {
                if (e.MissionNo > 0) sb.AppendLine("Mission:  " + e.MissionNo + (e.Current ? " (this one)" : " (earlier)"));
                if (e.Status != "") sb.AppendLine("Status:   " + e.Status);
            }
            if (e.Cause != "") sb.AppendLine("Cause:    " + e.Cause);

            if (e.Killer != "")
            {
                string by = e.Killer + (e.KillerType != "" ? " [" + TypeName(e.KillerType) + "]" : "");
                if (e.KillerSide != "") by += "  (" + e.KillerSide + ")";
                sb.AppendLine("Killed by: " + by);
                if (e.KillerFlight != "") sb.AppendLine((e.GroundKiller ? "  group:   " : "  flight:  ") + e.KillerFlight);
                string killerWho;
                if (_unitPlayer.TryGetValue(e.Killer, out killerWho)) sb.AppendLine("  player:  " + killerWho);
            }
            if (e.Friendly) sb.AppendLine("FRIENDLY FIRE");
            if (e.Weapon != "") sb.AppendLine("Weapon:   " + e.Weapon + (e.Mass > 0 ? "  (" + e.Mass.ToString("0", CultureInfo.InvariantCulture) + " kg)" : ""));

            if (e.Target != "") sb.AppendLine("Target:   " + e.Target);
            if (e.Element != "" && e.Kind == "scenery_kill") sb.AppendLine("Element:  " + e.Element);
            if (e.Kind == "target_obj")
            {
                string cls = e.Category == "MapObject" ? "map building (MapObject)"
                           : e.Category == "vehicle" ? "vehicle"
                           : e.Category == "ship" ? "ship"
                           : "object added by the campaign (static)";
                sb.AppendLine("Class:    " + cls);
                if (e.Pkg != "") sb.AppendLine("Tasked:   " + e.Pkg);
                if (e.PkgFlights != null && e.PkgFlights.Count > 0) sb.AppendLine("Flights:  " + string.Join(", ", e.PkgFlights));
                if (e.DeadAt >= 0) sb.AppendLine("Destroyed at " + FmtT(e.DeadAt) + " (then shown with the destroyed icon)");
                if (e.Info != "") sb.AppendLine("Nearest bomb impact: " + e.Info + " m");
            }
            else if (e.Info != "" && e.Kind != "pilot_sar") sb.AppendLine("Info:     " + e.Info);
            else if (e.Info != "") sb.AppendLine("Zone:     " + e.Info);

            sb.AppendLine("Position: " + PosText(e));
            if (e.HasPos)
            {
                sb.AppendLine("  x (north) " + e.X.ToString("0", CultureInfo.InvariantCulture) + "   y (east) " + e.Y.ToString("0", CultureInfo.InvariantCulture)
                    + (e.Z != 0 ? "   alt " + Map_Units.Alt(e.Z) : ""));
            }
            return sb.ToString().TrimEnd();
        }

        // ------------------------------------------------------------------
        //  Encart "Briefing" : le briefing de la mission jouée (le .miz rangé avec ce debriefing)
        // ------------------------------------------------------------------

        private Map_UI_Section _secBrief;
        private Panel _briefPanel;
        private ComboBox _briefMode;
        private RichTextBox _briefBox;
        private Map_MissionData _briefData;
        private string _briefError = "", _briefKey = "";
        private bool _briefLoaded;

        private void BuildBriefing()
        {
            int top = 10 + Map_UI_View.BrandHeight;
            _secBrief = new Map_UI_Section { Title = "Briefing", Size = new Size(410, 24), Location = new Point(10, top), Expanded = false };
            _secBrief.Toggled += (s, e) => BriefingToggled();
            _view.Controls.Add(_secBrief);
            _secBrief.BringToFront();
            _tip.SetToolTip(_secBrief, "BRIEFING\nThe briefing of the mission that was played (read from the .miz saved with this debriefing). Click to open or fold.");

            _briefPanel = new Panel { Location = new Point(10, top + 26), Size = new Size(410, 300), Visible = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            _briefBox = new RichTextBox { Dock = DockStyle.Fill, ReadOnly = true, WordWrap = false, ScrollBars = RichTextBoxScrollBars.Both, Font = new Font("Consolas", 8.5f), BackColor = Color.FromArgb(250, 251, 253), BorderStyle = BorderStyle.None };
            _briefMode = new ComboBox { Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            _briefMode.Items.AddRange(new object[] { "This flight", "Mission description", "Blue briefing", "Red briefing" });
            _briefMode.SelectedIndex = 0;
            _briefMode.SelectionChangeCommitted += (s, e) => { _briefKey = ""; UpdateBriefing(); };
            _briefPanel.Controls.Add(_briefBox);        // Fill d'abord, puis Top
            _briefPanel.Controls.Add(_briefMode);
            _view.Controls.Add(_briefPanel);
            _briefPanel.BringToFront();
            _view.Resize += (s, e) => FitBriefPanel();
        }

        private void FitBriefPanel()
        {
            if (_briefPanel == null) return;
            _briefPanel.Height = Math.Max(120, Math.Min(420, _view.Height - _briefPanel.Top - 40));
        }

        private void BriefingToggled()
        {
            _briefPanel.Visible = _secBrief.Expanded;
            if (!_secBrief.Expanded) return;
            FitBriefPanel();
            if (!_briefLoaded) LoadBriefing();         // lu seulement à la première ouverture
            _briefKey = "";
            UpdateBriefing();
        }

        // Numéro de la mission débriefée : "DebriefEvents 3.lua" -> 3
        private int DebriefNumber()
        {
            Match m = Regex.Match(Path.GetFileName(_file ?? ""), @"(\d+)\.lua$", RegexOptions.IgnoreCase);
            return m.Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        }

        private string _playedMiz;                  // .miz retenu pour ce debriefing (cherché une seule fois)
        private bool _playedMizSearched;
        private Map_MissionData _playedMizData;     // ses données, déjà lues pendant la recherche (pas de 2e lecture)

        // Le .miz de CETTE mission.
        // Candidats : les .miz first / ongoing du dossier du fichier debrief (Mission_NN), du dossier Debriefing (ancien rangement à plat)
        // et des dossiers Mission voisins (NN - 1, NN + 1).
        // Le bon est celui dont les vols sont ceux du fichier debrief (table "flights") : le numéro __NN du nom ne suffit pas
        // (constaté : Mission_03\..._ongoing__03.miz contenait les vols d'une autre mission).
        // Ancien fichier debrief sans vols : l'ancienne règle (même numéro, le plus récent).
        private string FindPlayedMiz()
        {
            if (_playedMizSearched) return _playedMiz;
            _playedMizSearched = true;

            int n = DebriefNumber();
            string dir = string.IsNullOrEmpty(_file) ? "" : Path.GetDirectoryName(_file);
            if (dir == "" || !Directory.Exists(dir)) return null;

            // 1) l'ancienne règle : même numéro, dans le dossier du fichier debrief, le plus récent
            string byNumber = null;
            DateTime bestTime = DateTime.MinValue;
            foreach (string f in Directory.GetFiles(dir, "*.miz"))
            {
                Match m = Regex.Match(Path.GetFileNameWithoutExtension(f), @"_(first|ongoing)_+0*(\d+)$", RegexOptions.IgnoreCase);
                if (!m.Success || int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) != n) continue;
                DateTime t = File.GetLastWriteTime(f);
                if (t > bestTime) { byNumber = f; bestTime = t; }
            }

            if (!_flightsInFile || _flightSide.Count == 0)
            {
                TLog("Mission file: chosen by its number (the debrief file has no flight list): " + (byNumber ?? "none"));
                _playedMiz = byNumber;
                return _playedMiz;
            }

            // 2) les candidats, celui de la règle du numéro en premier
            var cands = new List<string>();
            if (byNumber != null) cands.Add(byNumber);
            var dirs = new List<string> { dir };
            string parent = Path.GetDirectoryName(dir);
            if (parent != null && Regex.IsMatch(Path.GetFileName(dir), @"^Mission_\d+$", RegexOptions.IgnoreCase))
            {
                dirs.Add(parent);
                foreach (int k in new[] { n - 1, n + 1 })
                    if (k >= 0)
                    {
                        dirs.Add(Path.Combine(parent, "Mission_" + k.ToString("00", CultureInfo.InvariantCulture)));
                        dirs.Add(Path.Combine(parent, "Mission_" + k.ToString(CultureInfo.InvariantCulture)));
                    }
            }
            foreach (string d in dirs)
            {
                if (!Directory.Exists(d)) continue;
                foreach (string f in Directory.GetFiles(d, "*.miz"))
                    if (Regex.IsMatch(Path.GetFileNameWithoutExtension(f), @"_(first|ongoing)", RegexOptions.IgnoreCase) && !cands.Contains(f, StringComparer.OrdinalIgnoreCase))
                        cands.Add(f);
            }

            // 3) chaque candidat : part de ses vols présents dans le fichier debrief. 80 % ou plus : c'est lui, on s'arrête.
            TLog("Mission file: " + cands.Count + " candidate(s), the debrief file has " + _flightSide.Count + " flights");
            string best = null;
            Map_MissionData bestData = null;
            double bestScore = -1;
            foreach (string f in cands)
            {
                Map_MissionData d = null;
                try { d = Map_Drawings.LoadMissionFromFile(f); }
                catch (Exception ex) { TLog("  " + f + ": not readable (" + ex.Message + ")"); continue; }
                if (d == null || d.Error != "" || d.Flights.Count == 0) { TLog("  " + f + ": not readable or no flight" + (d != null && d.Error != "" ? " (" + d.Error + ")" : "")); continue; }

                int same = d.Flights.Count(fl => !string.IsNullOrEmpty(fl.Name) && _flightSide.ContainsKey(fl.Name));
                double score = (double)same / d.Flights.Count;
                TLog("  " + f + ": " + same + " of its " + d.Flights.Count + " flights are in the debrief file (" + (score * 100).ToString("0", CultureInfo.InvariantCulture) + " %)");
                if (score > bestScore) { bestScore = score; best = f; bestData = d; }
                if (score >= 0.8) break;
            }

            if (best == null || bestScore < 0.5)
            {
                TLog("Mission file: NONE matches the flights of the debrief file (best " + (bestScore < 0 ? "-" : (bestScore * 100).ToString("0", CultureInfo.InvariantCulture) + " %") + ")");
                return null;
            }
            TLog("Mission file chosen: " + best);
            _playedMiz = best;
            _playedMizData = bestData;
            return _playedMiz;
        }

        private void LoadBriefing()
        {
            _briefLoaded = true;
            _briefData = null;
            string miz = FindPlayedMiz();
            if (miz == null)
            {
                _briefError = "No mission file saved for this debriefing.\n\nThe briefing is read from the .miz saved with the debriefing files (folder Debriefing\\Mission_NN). It is not there, so nothing is shown (the current mission file could be another mission).";
                return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                Map_MissionData d = _playedMizData ?? Map_Drawings.LoadMissionFromFile(miz);      // déjà lu par FindPlayedMiz si les vols ont servi à le choisir
                if (d.Error != "") _briefError = "The mission file could not be read: " + d.Error;
                else
                {
                    _briefData = d;
                    if ((d.BriefingNeutral ?? "") != "") _briefMode.Items.Add("Neutral briefing");
                }
            }
            catch (Exception ex)
            {
                _briefError = "The mission file could not be read: " + ex.Message;
                FormUtils.LogRegister("Map_Events_Form | briefing : " + ex);
            }
            finally { Cursor = Cursors.Default; }
        }

        // Rafraîchit le texte seulement si le vol ou le choix a changé (pas de saut de défilement)
        private void UpdateBriefing()
        {
            if (_briefBox == null || _secBrief == null || !_secBrief.Expanded || !_briefLoaded) return;
            string flight = FocusFlight();
            string mode = Convert.ToString(_briefMode.SelectedItem);
            string key = flight + "|" + mode;
            if (key == _briefKey) return;
            _briefKey = key;
            _briefBox.Text = BuildBriefingText(flight, mode);
        }

        private string BuildBriefingText(string flight, string mode)
        {
            if (_briefData == null) return _briefError;
            string general = _briefData.BriefingGeneral ?? "", blue = _briefData.BriefingBlue ?? "", red = _briefData.BriefingRed ?? "", neutral = _briefData.BriefingNeutral ?? "";

            switch (mode)
            {
                case "Mission description": return general != "" ? general : "This mission has no description text.";
                case "Blue briefing": return blue != "" ? blue : "This mission has no blue briefing text.";
                case "Red briefing": return red != "" ? red : "This mission has no red briefing text.";
                case "Neutral briefing": return neutral != "" ? neutral : "This mission has no neutral briefing text.";
            }

            // "This flight"
            if (flight == "")
                return "No flight chosen.\n\nChoose a flight (top bar) or click one on the map to see its briefing.\nThe list above this text gives the mission description and the side briefings.";

            Map_Flight f = _briefData.Flights.FirstOrDefault(x => string.Equals(x.Name, flight, StringComparison.OrdinalIgnoreCase));
            if (f == null)
                return flight + "\n\nThis flight is not in the mission file (a ground group, for example), so it has no briefing.";

            string all = (f.Side == "red" ? red : blue) + "\n" + general;
            string part = Map_Briefing.PartFor(f, all);
            if (part != "") return part;

            string ato = Map_Briefing.AtoLine(f, all);
            return "No individual briefing for this flight (only the player flights have one)."
                + (ato != "" ? "\n\nAir tasking order:\n" + ato : "")
                + "\n\nUse the list above to see the side briefing or the mission description.";
        }
    }
}
