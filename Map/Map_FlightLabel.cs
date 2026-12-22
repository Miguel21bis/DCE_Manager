using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Libellé d'un vol sur les cartes, au choix de l'utilisateur, et tri qui suit ce libellé :
    //   Type first : "F-4E - Pack 2 - 469th TFS - Escort 1-1"
    //   Pack first : "Pack 2 (F-4E) - 469th TFS - Escort 1-1"
    // Le choix est commun aux cartes et gardé d'une session à l'autre (comme les unités).
    internal static class Map_FlightLabel
    {
        private static readonly Regex RegexPackStart = new Regex(@"^\s*(Pack\s+\d+)\b(.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex RegexNumber = new Regex(@"\d+");

        private static bool _packFirst;                 // false au départ : l'affichage d'avant
        public static event EventHandler Changed;

        // Camp en tête de liste : celui du joueur (rempli par Map_Flights.Finish). Sans joueur, ou joueurs des deux côtés : les bleus.
        public static bool RedFirst;

        static Map_FlightLabel()
        {
            try
            {
                if (File.Exists(FilePath)) _packFirst = File.ReadAllText(FilePath).Trim().ToLowerInvariant() == "pack";
            }
            catch { }
        }

        private static string FilePath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DCE_Manager", "map_flightlabel.txt"); }
        }

        public static bool PackFirst { get { return _packFirst; } }

        public static void Set(bool packFirst)
        {
            if (packFirst == _packFirst) return;
            _packFirst = packFirst;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, packFirst ? "pack" : "type");
            }
            catch { }       // pas grave : le choix ne sera juste pas retenu
            if (Changed != null) Changed(null, EventArgs.Empty);
        }

        // Texte affiché pour un vol
        public static string Text(Map_Flight f)
        {
            return Text(f.Name, f.Type == "" ? "" : Map_Flights.TypeName(f.Type));
        }

        // Même chose à partir du nom du vol et du type déjà mis en forme (carte du debrief)
        public static string Text(string name, string type)
        {
            if (type == "") return name;
            if (!_packFirst) return type + " - " + name;

            Match m = RegexPackStart.Match(name);
            if (!m.Success) return name + " (" + type + ")";
            return m.Groups[1].Value + " (" + type + ")" + m.Groups[2].Value;
        }

        public static string SortKey(Map_Flight f)
        {
            return SortKey(f.Name, f.Type == "" ? "" : Map_Flights.TypeName(f.Type), f.Side == "red", RedFirst);
        }

        // Clé de tri : d'abord le camp, puis le libellé avec les nombres complétés par des zéros ("Pack 2" avant "Pack 10").
        // En "Pack first", les vols sans "Pack N" vont à la fin de leur camp.
        public static string SortKey(string name, string type, bool red, bool redFirst)
        {
            string key = RegexNumber.Replace(Text(name, type), m => m.Value.PadLeft(6, '0'));
            if (_packFirst) key = (RegexPackStart.IsMatch(name) ? "0" : "1") + key;
            return (red == redFirst ? "0" : "1") + key;
        }
    }

    // Partie de Map_UI_Form (voir Map_UI_Form.cs) : lignes au-dessus de la liste des vols (camps et choix du libellé)
    internal partial class Map_UI_Form : Form
    {
        private RadioButton _rbPackFirst, _rbTypeFirst;

        private void BuildListHeader(bool isCm)
        {
            // Choix du libellé : juste au-dessus de la liste
            var labels = new Panel { Dock = DockStyle.Top, Height = 26 };
            var lbl = new Label { Text = "Label:", AutoSize = true, Location = new Point(4, 6) };
            _rbPackFirst = new RadioButton { Text = "Pack N (Type)", AutoSize = true, Location = new Point(56, 4) };
            _rbTypeFirst = new RadioButton { Text = "Type - Pack N", AutoSize = true, Location = new Point(186, 4) };
            UpdateLabelRadios();
            _rbPackFirst.CheckedChanged += (s, e) => Map_FlightLabel.Set(_rbPackFirst.Checked);

            var tip = new ToolTip { AutoPopDelay = 20000, InitialDelay = 250, ReshowDelay = 100, ShowAlways = true };
            tip.SetToolTip(_rbPackFirst, "FLIGHT NAMES: package first\nPack 2 (F-4E) - ...\nThe list is sorted by package number. The choice is remembered.");
            tip.SetToolTip(_rbTypeFirst, "FLIGHT NAMES: aircraft type first\nF-4E - Pack 2 - ...\nThe list is sorted by aircraft type. The choice is remembered.");

            labels.Controls.Add(lbl);
            labels.Controls.Add(_rbPackFirst);
            labels.Controls.Add(_rbTypeFirst);
            _tabFlights.Controls.Add(labels);       // Top : le dernier ajouté est le plus haut

            // CampaignMaker : les deux camps sont chargés, ces cases en masquent un ou l'autre
            if (isCm)
            {
                var camps = new Panel { Dock = DockStyle.Top, Height = 26 };
                _chkBlueFlights = new CheckBox { Text = "Blue flights", Checked = true, AutoSize = true, Location = new Point(4, 4), ForeColor = Color.FromArgb(30, 90, 200) };
                _chkRedFlights = new CheckBox { Text = "Red flights", Checked = true, AutoSize = true, Location = new Point(120, 4), ForeColor = Color.FromArgb(200, 40, 40) };
                _chkBlueFlights.CheckedChanged += (s, e) => ApplyCampFilter();
                _chkRedFlights.CheckedChanged += (s, e) => ApplyCampFilter();
                camps.Controls.Add(_chkBlueFlights);
                camps.Controls.Add(_chkRedFlights);
                _tabFlights.Controls.Add(camps);
            }

            Map_FlightLabel.Changed += FlightLabelChanged;
            Disposed += (s, e) => Map_FlightLabel.Changed -= FlightLabelChanged;
        }

        private void UpdateLabelRadios()
        {
            _rbPackFirst.Checked = Map_FlightLabel.PackFirst;
            _rbTypeFirst.Checked = !Map_FlightLabel.PackFirst;
        }

        // Le choix a changé : liste (retriée), tracés de la carte et fiche. Le vol et le waypoint choisis le restent.
        private void FlightLabelChanged(object sender, EventArgs e)
        {
            UpdateLabelRadios();
            if (_missionData == null || _flightList == null) return;

            Map_Flight shown = _shownFlight;
            int wp = _wpList.SelectedIndex;

            RefillFlightItems();
            RefreshPlanDrawings();
            if (shown == null) return;

            ShowFlight(shown, _flightList.SelectedItems.Count);
            if (wp >= 0 && wp < _wpList.Items.Count)
            {
                _syncWp = true;
                _wpList.SelectedIndex = wp;
                _syncWp = false;
                ShowWaypoint(shown, wp);
            }
        }
    }
}
