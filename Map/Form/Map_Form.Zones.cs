using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_UI_Form (voir Map_UI_Form.cs) : encart "Zones" de la carte Map (un seul encart pour tous les types de zone).
    // Les zones sont dans Init\camp_zones.lua (Map_Zones), montrées dans le groupe "camp" de la carte.
    // Écriture au bouton Save de la carte seulement. Modification réservée au CampaignMaker.
    internal partial class Map_UI_Form : Form
    {
        // Types de zone : { type écrit dans le fichier, nom montré dans la liste, début du nom d'une zone neuve }
        // Pour ajouter un type plus tard : une ligne ici.
        private static readonly string[][] ZoneTypes =
        {
            new[] { "routePackage", "Route Package", "RP_" }
        };

        private ComboBox _cmbZoneType;
        private CheckBox _chkZoneInGame;
        private Dictionary<string, string> _zoneArmies = new Dictionary<string, string>();

        private string[] CurZoneType { get { return ZoneTypes[_cmbZoneType == null ? 0 : Math.Max(0, _cmbZoneType.SelectedIndex)]; } }

        private Map_UI_Section _secZones;
        private Panel _zonePanel;
        private CheckBox _chkZoneShow, _chkZoneEdit;
        private ListBox _zoneList;
        private TextBox _txtZoneName;
        private RadioButton _radZBlue, _radZRed, _radZCommon;
        private RadioButton _radShapePoly, _radShapeCircle, _radShapeLine, _radShapePoint;
        private Button _btnZoneNew, _btnZoneDel, _btnZoneUndo;
        private Label _lblZoneHelp;

        private List<Map_Zone> _campZones = new List<Map_Zone>();
        private Map_Zone _zoneSel, _zoneNew;            // zone choisie / zone en cours de dessin
        private int _zoneSelPt = -1;
        private int _zoneMode;                          // 0 = la carte est normale, 1 = modifier les zones, 2 = dessiner une nouvelle
        private bool _zonesDirty, _zoneSync;
        private string _zoneError = "";                 // fichier illisible : on ne modifie rien
        private double _zoneMx, _zoneMy, _zoneTol, _zoneDragX, _zoneDragY;
        private int _zoneDrag;                          // 0 rien, 1 déplacer, 2 tirer un point, 3 rayon
        private bool _zoneMoved;

        // Points liés = points au même endroit (moins d'1 m) dans plusieurs zones : rien de plus n'est écrit dans le fichier
        private readonly List<KeyValuePair<Map_Zone, int>> _zoneLinks = new List<KeyValuePair<Map_Zone, int>>();     // ceux qui suivent le point tiré

        // Ctrl+Z : copie de toutes les zones avant chaque changement (les 5 derniers). Vidé à l'enregistrement et à la relecture.
        private class ZoneStep
        {
            public List<Map_Zone> Zones;
            public string Selected;
            public bool Dirty;
        }
        private const int MaxZoneUndo = 5;
        private readonly List<ZoneStep> _zoneUndo = new List<ZoneStep>();
        private readonly ContextMenuStrip _zoneMenu = new ContextMenuStrip();     // clic droit : ajouter / retirer un point

        private bool ZoneCanEdit { get { return ParamConf.UserLevel == UserLevel.CampaignMaker && _zoneError == ""; } }

        // ------------------------------------------------------------------
        //  Panneau
        // ------------------------------------------------------------------

        private void BuildZonePanel()
        {
            var tip = new ToolTip { InitialDelay = 400, AutoPopDelay = 12000 };

            _secZones = new Map_UI_Section { Title = "Zones", Size = new Size(410, 24), Expanded = false };
            _view.Controls.Add(_secZones);
            _zonePanel = new Panel { Size = new Size(410, 356), Visible = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            _view.Controls.Add(_zonePanel);

            Func<string, int, int, int, Label> lab = (t, x, y, w) => new Label { Text = t, Location = new Point(x, y), Size = new Size(w, 22), TextAlign = ContentAlignment.MiddleLeft };
            // Une ligne de boutons radio a son propre panneau : chaque ligne est un choix à part
            Func<int, Panel> row = y => { var p = new Panel { Location = new Point(70, y), Size = new Size(336, 24) }; _zonePanel.Controls.Add(p); return p; };
            Func<Panel, string, int, int, string, RadioButton> radio = (p, t, x, w, help) =>
            {
                var r = new RadioButton { Text = t, Location = new Point(x, 1), Size = new Size(w, 22) };
                tip.SetToolTip(r, help);
                p.Controls.Add(r);
                return r;
            };

            _chkZoneShow = new CheckBox { Text = "Show the zones", Location = new Point(8, 6), Size = new Size(130, 22), Checked = true };
            tip.SetToolTip(_chkZoneShow, "Show or hide the zones on the map.");
            _chkZoneEdit = new CheckBox { Text = "\u270E Edit on the map", Appearance = Appearance.Button, TextAlign = ContentAlignment.MiddleCenter, Location = new Point(280, 4), Size = new Size(120, 26) };
            tip.SetToolTip(_chkZoneEdit, "Change the zones with the mouse.\nCtrl + click = choose a zone, Ctrl + drag = move it. Drag a yellow diamond = move a point.\nOnly for CampaignMaker.");

            _zonePanel.Controls.Add(lab("Type:", 8, 34, 60));
            _cmbZoneType = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(70, 34), Width = 180 };
            _cmbZoneType.Items.AddRange(ZoneTypes.Select(t => (object)t[1]).ToArray());
            _cmbZoneType.SelectedIndex = 0;
            tip.SetToolTip(_cmbZoneType, "The kind of zones shown in the list.");
            _zonePanel.Controls.Add(_cmbZoneType);

            _zoneList = new ListBox { Location = new Point(8, 62), Size = new Size(392, 90), IntegralHeight = false };
            tip.SetToolTip(_zoneList, "The zones of this type. Click one to choose it.\nThe army comes from Init\\various_table.lua (table RoutePackages).");

            _zonePanel.Controls.Add(_chkZoneShow);
            _zonePanel.Controls.Add(_chkZoneEdit);
            _zonePanel.Controls.Add(_zoneList);

            _zonePanel.Controls.Add(lab("Name:", 8, 158, 60));
            _txtZoneName = new TextBox { Location = new Point(70, 158), Width = 120 };
            tip.SetToolTip(_txtZoneName, "Name of the chosen zone, for example RP_6A. Two zones can not have the same name.");
            _zonePanel.Controls.Add(_txtZoneName);

            _zonePanel.Controls.Add(lab("Side:", 8, 184, 60));
            Panel side = row(184);
            _radZBlue = radio(side, "Blue", 0, 60, "Zone of the blue side.");
            _radZRed = radio(side, "Red", 64, 60, "Zone of the red side.");
            _radZCommon = radio(side, "Common", 148, 80, "Zone for both sides.");

            _zonePanel.Controls.Add(lab("New as:", 8, 210, 60));
            Panel shape = row(210);
            _radShapePoly = radio(shape, "Polygon", 0, 70, "New zone: a closed shape with several points.");
            _radShapeCircle = radio(shape, "Circle", 76, 60, "New zone: click the center, then the edge.");
            _radShapeLine = radio(shape, "Line", 148, 55, "New zone: a line with several points.");
            _radShapePoint = radio(shape, "Point", 210, 60, "New zone: one point.");
            _radShapePoly.Checked = true;

            _chkZoneInGame = new CheckBox { Text = "Write in base_mission (seen on F10)", Location = new Point(70, 236), Size = new Size(320, 22) };
            tip.SetToolTip(_chkZoneInGame, "Save also draws this zone and its name in Init\\base_mission.miz.\nThe side above decides who sees it in the game.\nOnly missions generated after that show it.");
            _zonePanel.Controls.Add(_chkZoneInGame);

            Func<string, int, int, string, Button> button = (t, x, w, help) =>
            {
                var b = new Button { Text = t, Location = new Point(x, 264), Size = new Size(w, 26) };
                tip.SetToolTip(b, help);
                _zonePanel.Controls.Add(b);
                return b;
            };
            _btnZoneNew = button("New zone", 8, 90, "Draw a new zone on the map. You can rename it after.");
            _btnZoneDel = button("Delete", 102, 70, "Delete the chosen zone.");
            _btnZoneUndo = button("Undo changes", 176, 110, "Read the file again. All changes not saved are lost. (Ctrl+Z undoes one change.)");

            _lblZoneHelp = new Label { Location = new Point(8, 296), Size = new Size(392, 56), ForeColor = Color.FromArgb(60, 60, 60) };
            _zonePanel.Controls.Add(_lblZoneHelp);

            // ---- Événements ----
            _secZones.Toggled += (s, e) =>
            {
                if (_secZones.Expanded) _secDraw.Expanded = false;
                else StopZoneMode(true);
                PlaceZonePanel();
            };
            // S'abonner après PlaceDrawCampaign : le panneau des zones se place sous celui des dessins
            _secDraw.Toggled += (s, e) => { if (_secDraw.Expanded) _secZones.Expanded = false; PlaceZonePanel(); };
            _view.Resize += (s, e) => PlaceZonePanel();
            if (_tglLeft != null) _tglLeft.CheckedChanged += (s, e) => { if (!_tglLeft.Checked) StopZoneMode(true); PlaceZonePanel(); };
            foreach (CheckBox b in _drawToolBtns.Values)
                b.CheckedChanged += (s, e) => { if (((CheckBox)s).Checked) StopZoneMode(false); };   // un outil de dessin prend la souris

            _chkZoneShow.CheckedChanged += (s, e) =>
            {
                if (!_chkZoneShow.Checked) StopZoneMode(true);
                _view.SetDrawingsVisible("camp", _chkZoneShow.Checked);
            };
            _chkZoneEdit.CheckedChanged += (s, e) => { if (!_zoneSync) { if (_chkZoneEdit.Checked) StartZoneMode(1); else { StopZoneMode(true); SelectZone(null); } } };
            _zoneList.SelectedIndexChanged += (s, e) => { if (!_zoneSync) SelectZone(_zoneList.SelectedItem as Map_Zone); };
            _zoneList.KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) SelectZone(null); };
            _txtZoneName.Leave += (s, e) => RenameZone();
            _txtZoneName.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RenameZone(); } };
            _cmbZoneType.SelectedIndexChanged += (s, e) =>
            {
                StopZoneMode(true);
                _zoneSel = null;
                RefreshZoneList();
                RefreshZones();
                UpdateZoneUi();
            };
            _chkZoneInGame.CheckedChanged += (s, e) =>
            {
                if (_zoneSync || _zoneSel == null) return;
                PushZoneUndo();
                _zoneSel.ShowInGame = _chkZoneInGame.Checked;
                UpdateZoneLine();
                ZoneChanged();
            };
            _radZBlue.CheckedChanged += (s, e) => { if (_radZBlue.Checked) ZoneSideChanged("blue"); };
            _radZRed.CheckedChanged += (s, e) => { if (_radZRed.Checked) ZoneSideChanged("red"); };
            _radZCommon.CheckedChanged += (s, e) => { if (_radZCommon.Checked) ZoneSideChanged("common"); };
            _btnZoneNew.Click += (s, e) => StartZoneMode(2);
            _btnZoneDel.Click += (s, e) => DeleteZone();
            _btnZoneUndo.Click += (s, e) => UndoZones();

            _btnSave.Click += (s, e) => SaveZonesFromMap();     // après SaveCurrentMode, déjà abonné
            FormClosing += OnZonesClosing;

            _view.SetDrawingsVisible("camp", true);
            LoadZones();
            PlaceZonePanel();
        }

        private void PlaceZonePanel()
        {
            bool on = _tglLeft == null || _tglLeft.Checked;
            int y = 10 + Map_UI_View.BrandHeight + _secDraw.Height + 2;
            if (_secDraw.Expanded) y += _drawPanel.Height + 2;
            _secZones.Visible = on;
            _secZones.Location = new Point(10, y);
            _zonePanel.Visible = on && _secZones.Expanded;
            _zonePanel.Location = new Point(10, y + _secZones.Height + 2);
            _secZones.BringToFront();
            _zonePanel.BringToFront();
        }

        // ------------------------------------------------------------------
        //  Fichier
        // ------------------------------------------------------------------

        private void LoadZones()
        {
            StopZoneMode(true);
            _zoneError = "";
            try { _campZones = Map_Zones.Load(Map_Zones.FilePath(_campaign)); }
            catch (Exception ex)
            {
                _campZones = new List<Map_Zone>();
                _zoneError = ex.Message;
                FormUtils.LogRegister("Map_UI_Form | camp_zones : " + ex.Message);
            }
            _zonesDirty = false;
            _zoneUndo.Clear();
            _zoneSel = null;
            _zoneArmies = Map_Zones.LoadArmies(_campaign);
            foreach (Map_Zone z in _campZones) SetZoneArmy(z);
            RefreshZoneList();
            RefreshZones();
            UpdateZoneUi();
            UpdateTitle();
        }

        private void UndoZones()
        {
            if (_zonesDirty && MessageBox.Show(this, "Lose all changes of the zones not saved?", "Zones", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            LoadZones();
        }

        // D'abord camp_zones.lua (la référence), puis les dessins de base_mission.miz. Si les dessins échouent, Save reste allumé.
        private bool SaveZones()
        {
            if (!_zonesDirty) return true;
            Cursor old = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                Map_Zones.Save(Map_Zones.FilePath(_campaign), _campZones);
                string message;
                if (!Map_Drawings.SaveZoneDrawings(_campaign, _campZones, out message))
                {
                    MessageBox.Show(this, "The zones are saved in camp_zones.lua, but base_mission.miz could not be updated:\n\n" + message + "\n\nClick Save again after fixing it.", "Save");
                    return false;
                }
                _zonesDirty = false;
                _zoneUndo.Clear();
                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_UI_Form | save camp_zones : " + ex);
                MessageBox.Show(this, "The zones could not be saved: " + ex.Message, "Save");
                return false;
            }
            finally { Cursor = old; }
        }

        private void SaveZonesFromMap()
        {
            if (!_zonesDirty) return;
            if (SaveZones()) _lblStatus.Text = "Zones saved.";
            UpdateZoneUi();
            UpdateTitle();
        }

        private void SetZoneArmy(Map_Zone z)
        {
            string army;
            z.Army = _zoneArmies.TryGetValue(z.Name, out army) ? army : "";
        }

        private void OnZonesClosing(object sender, FormClosingEventArgs e)
        {
            if (e.Cancel) return;
            RenameZone();               // nom tapé mais pas encore validé
            if (!_zonesDirty) return;
            DialogResult r = MessageBox.Show(this, "The zones are not saved.\n\nYes = Save them\nNo = Close and lose them\nCancel = stay on the map",
                "Zones", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.Cancel || (r == DialogResult.Yes && !SaveZones())) e.Cancel = true;
        }

        // ------------------------------------------------------------------
        //  Liste et champs
        // ------------------------------------------------------------------

        private void RefreshZoneList()
        {
            _zoneSync = true;
            _zoneList.BeginUpdate();
            _zoneList.Items.Clear();
            foreach (Map_Zone z in _campZones.Where(q => q.Type == CurZoneType[0])) _zoneList.Items.Add(z);
            _zoneList.SelectedItem = _zoneSel;
            _zoneList.EndUpdate();
            _zoneSync = false;
        }

        private void SelectZone(Map_Zone z)
        {
            if (!ReferenceEquals(z, _zoneSel))
            {
                if (_txtZoneName.Focused) RenameZone();     // nom tapé, puis clic sur une autre zone de la carte
                _zoneSelPt = -1;
            }
            _zoneSel = z;
            _zoneSync = true;
            _zoneList.SelectedItem = z;
            _zoneSync = false;
            UpdateZoneUi();
            RefreshZones();
        }

        // Les champs prennent les valeurs de la zone choisie ; tout est grisé si on ne peut pas modifier
        private void UpdateZoneUi()
        {
            Map_Zone z = _zoneSel;
            bool can = ZoneCanEdit;
            _zoneSync = true;
            _txtZoneName.Text = z == null ? "" : z.Name;
            _chkZoneInGame.Checked = z != null && z.ShowInGame;
            _radZBlue.Checked = z != null && z.Side == "blue";
            _radZRed.Checked = z != null && z.Side == "red";
            _radZCommon.Checked = z != null && z.Side == "common";
            _zoneSync = false;

            foreach (Control c in new Control[] { _txtZoneName, _radZBlue, _radZRed, _radZCommon, _chkZoneInGame, _btnZoneDel })
                c.Enabled = can && z != null;
            _btnZoneNew.Enabled = can;
            _chkZoneEdit.Enabled = can;
            _btnZoneUndo.Enabled = _zonesDirty || _zoneError != "";

            if (_zoneError != "")
                _lblZoneHelp.Text = "camp_zones.lua can not be read: " + _zoneError + "\nFix the file, then click Undo changes.";
            else if (!can)
                _lblZoneHelp.Text = "Only a CampaignMaker can change the zones.";
            else if (_zoneMode == 2)
                _lblZoneHelp.Text = _radShapeCircle.Checked ? "Click the center, then click the edge. Esc cancels."
                    : _radShapePoint.Checked ? "Click where the point goes. Esc cancels."
                    : "Click to add points. Right-click or Enter to finish. Backspace removes the last point. Esc cancels.";
            else if (_zoneMode == 1)
                _lblZoneHelp.Text = "Ctrl + click = choose a zone, Ctrl + drag = move it. Drag a diamond = move a point (Shift = this zone only). Right-click = add, delete or separate points. Click outside or Esc = deselect. Ctrl+Z = undo.";
            else
                _lblZoneHelp.Text = "Click New zone to draw one, or Edit on the map to change them. Click Save to write.";

            _secZones.Summary = _zoneList.Items.Count + (_zonesDirty ? " *" : "");
        }

        private void ZoneChanged()
        {
            _zonesDirty = true;
            UpdateZoneUi();
            RefreshZones();
            UpdateTitle();
        }

        // Met à jour la ligne de la zone choisie (sans refaire toute la liste)
        private void UpdateZoneLine()
        {
            int i = _zoneList.Items.IndexOf(_zoneSel);
            if (i < 0) return;
            _zoneSync = true;
            _zoneList.Items[i] = _zoneSel;
            _zoneList.SelectedIndex = i;
            _zoneSync = false;
        }

        private void RenameZone()
        {
            if (_zoneSync || _zoneSel == null) return;
            string name = _txtZoneName.Text.Trim();
            if (name == _zoneSel.Name) return;
            if (name == "" || _campZones.Any(q => q != _zoneSel && string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                _lblStatus.Text = name == "" ? "Type a name for this zone." : "'" + name + "' is already used. Type another name.";
                _txtZoneName.Text = _zoneSel.Name;
                return;
            }
            PushZoneUndo();
            _zoneSel.Name = name;
            SetZoneArmy(_zoneSel);
            UpdateZoneLine();
            ZoneChanged();
        }

        private void ZoneSideChanged(string side)
        {
            if (_zoneSync || _zoneSel == null || _zoneSel.Side == side) return;
            PushZoneUndo();
            _zoneSel.Side = side;
            ZoneChanged();
        }

        private void DeleteZone()
        {
            if (_zoneSel == null || !ZoneCanEdit) return;
            if (MessageBox.Show(this, "Delete the zone " + _zoneSel.Name + "?", "Zones", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            PushZoneUndo();
            _campZones.Remove(_zoneSel);
            _zoneSel = null;
            _zoneSelPt = -1;
            RefreshZoneList();
            ZoneChanged();
        }

        // ------------------------------------------------------------------
        //  Souris et clavier (abonnés seulement pendant qu'on modifie ou dessine)
        // ------------------------------------------------------------------

        private void StartZoneMode(int mode)
        {
            if (!ZoneCanEdit) return;
            StopZoneMode(false);
            SetDrawTool("");            // les outils de dessin lâchent la souris
            SelectDraw(null);
            RefreshDraft();
            _chkRuler.Checked = false;
            _chkZoneShow.Checked = true;

            _zoneMode = mode;
            // L'outil de dessin ne doit rien recevoir pendant ce temps (sinon Retour arrière effacerait aussi un dessin)
            ListenDrawTools(false);
            _view.DrawClicked += OnZoneClicked;
            _view.DrawMoved += OnZoneMouse;
            _view.DrawRightClicked += OnZoneRightClick;
            _view.DrawKey += OnZoneKey;
            _view.DrawDragStart += OnZoneDragStart;
            _view.DrawDragMove += OnZoneDragMove;
            _view.DrawDragEnd += OnZoneDragEnd;
            _view.DrawTool = mode == 1 ? "select" : "zone";
            _view.Focus();

            _zoneSync = true;
            _chkZoneEdit.Checked = mode == 1;
            _zoneSync = false;
            if (mode == 2) SelectZone(null);
            UpdateZoneUi();
        }

        // releaseMouse = false : un outil de dessin vient de prendre la carte, on ne touche pas à _view.DrawTool
        private void StopZoneMode(bool releaseMouse)
        {
            if (_zoneMode == 0) return;
            _zoneMode = 0;
            _zoneNew = null;
            _zoneDrag = 0;
            _zoneLinks.Clear();
            _view.DrawClicked -= OnZoneClicked;
            _view.DrawMoved -= OnZoneMouse;
            _view.DrawRightClicked -= OnZoneRightClick;
            _view.DrawKey -= OnZoneKey;
            _view.DrawDragStart -= OnZoneDragStart;
            _view.DrawDragMove -= OnZoneDragMove;
            _view.DrawDragEnd -= OnZoneDragEnd;
            ListenDrawTools(true);
            if (releaseMouse) { _view.DrawTool = ""; _view.Cursor = Cursors.Default; }

            _zoneSync = true;
            _chkZoneEdit.Checked = false;
            _zoneSync = false;
            UpdateZoneUi();
            RefreshZones();
        }

        // Branche / débranche les réceptions de l'outil de dessin (Map_UI_Form.Draw.cs, BuildDrawPanel)
        private void ListenDrawTools(bool on)
        {
            _view.DrawClicked -= OnDrawClicked;
            _view.DrawMoved -= OnDrawMoved;
            _view.DrawRightClicked -= OnDrawRightClick;
            _view.DrawKey -= OnDrawKey;
            _view.DrawDragStart -= OnDrawDragStart;
            _view.DrawDragMove -= OnDrawDragMove;
            _view.DrawDragEnd -= OnDrawDragEnd;
            if (!on) return;
            _view.DrawClicked += OnDrawClicked;
            _view.DrawMoved += OnDrawMoved;
            _view.DrawRightClicked += OnDrawRightClick;
            _view.DrawKey += OnDrawKey;
            _view.DrawDragStart += OnDrawDragStart;
            _view.DrawDragMove += OnDrawDragMove;
            _view.DrawDragEnd += OnDrawDragEnd;
        }

        private void OnZoneClicked(double x, double y, double metersPerPixel)
        {
            if (_zoneMode == 1)
            {
                if (PickZone(x, y, 10 * metersPerPixel) == null) SelectZone(null);     // clic en dehors des zones (sans glisser)
                return;
            }
            if (_zoneMode != 2) return;
            if (!_radShapeCircle.Checked) Magnet(ref x, ref y, 10 * metersPerPixel, null);

            if (_zoneNew == null)
            {
                _zoneNew = new Map_Zone { Type = CurZoneType[0] };
                _zoneNew.Geo.Tool = _radShapeCircle.Checked ? "circle" : _radShapeLine.Checked ? "line" : _radShapePoint.Checked ? "marker" : "polygon";
                _zoneNew.Geo.Points.Add(new[] { x, y });
                if (_zoneNew.Geo.Tool == "marker") FinishZone();
                else RefreshZones();
                return;
            }

            if (_zoneNew.Geo.Tool == "circle")
            {
                double dx = x - _zoneNew.Geo.Points[0][0], dy = y - _zoneNew.Geo.Points[0][1];
                double r = Math.Round(Math.Sqrt(dx * dx + dy * dy));
                if (r < 1) return;
                _zoneNew.Geo.Radius = r;
                FinishZone();
                return;
            }

            _zoneNew.Geo.Points.Add(new[] { x, y });
            RefreshZones();
        }

        // La forme est complète : elle reçoit un nom libre, puis on passe en modification
        private void FinishZone()
        {
            if (_zoneNew == null) return;
            Map_DrawItem g = _zoneNew.Geo;
            if ((g.Tool == "polygon" && g.Points.Count < 3) || (g.Tool == "line" && g.Points.Count < 2) || (g.Tool == "circle" && g.Radius < 1))
            {
                _lblStatus.Text = "This shape needs more points. Click to add one, or press Esc to cancel.";
                return;
            }

            string prefix = CurZoneType[2];
            int n = 1;
            while (_campZones.Any(q => string.Equals(q.Name, prefix + n, StringComparison.OrdinalIgnoreCase))) n++;
            Map_Zone z = _zoneNew;
            z.Name = prefix + n;
            SetZoneArmy(z);
            _zoneNew = null;
            PushZoneUndo();
            if (g.Tool == "line" || g.Tool == "polygon")
                foreach (double[] p in g.Points) StickToEdges(p[0], p[1]);
            _campZones.Add(z);

            StartZoneMode(1);
            _zoneSel = z;
            RefreshZoneList();
            ZoneChanged();
        }

        private void OnZoneMouse(double x, double y)
        {
            if (_zoneMode == 2 && !_radShapeCircle.Checked) Magnet(ref x, ref y, 10 * DrawMetersPerPixel(), null);
            _zoneMx = x; _zoneMy = y;
            if (_zoneNew != null) RefreshZones();       // le trait suit la souris
            else if (_zoneMode == 1 && _zoneDrag == 0) UpdateZoneCursor(x, y);
        }

        // Main sur un point de la zone choisie, 4 flèches si Ctrl sur cette zone (on peut la tirer).
        // Seuls les points de la zone choisie sont testés ; les autres zones seulement avec Ctrl. Le curseur n'est changé que s'il le faut.
        private void UpdateZoneCursor(double x, double y)
        {
            Cursor c = Cursors.Default;
            if (_zoneSel != null)
            {
                double tol = 10 * DrawMetersPerPixel();
                int h = _zoneSel.Geo.HitHandle(x, y, tol);
                if (h == -2) c = Cursors.SizeWE;
                else if (h >= 0) c = Cursors.Hand;
                else if ((Control.ModifierKeys & Keys.Control) == Keys.Control && PickZone(x, y, tol) == _zoneSel) c = Cursors.SizeAll;
            }
            if (_view.Cursor != c) _view.Cursor = c;
        }

        // Pendant le dessin : termine la forme. En modification : menu du point ou du bord de la zone choisie.
        private void OnZoneRightClick()
        {
            if (_zoneMode == 2) { FinishZone(); return; }

            double x = _zoneMx, y = _zoneMy, tol = 10 * DrawMetersPerPixel();
            // Clic droit sur un point lié sans avoir choisi la zone : on la choisit
            if (_zoneSel == null || _zoneSel.Geo.HitHandle(x, y, tol) < 0)
            {
                Map_Zone shared = PointZones().FirstOrDefault(z => z.Geo.Points.Any(p => Distance(p, x, y) <= tol && LinkedPoints(z, p[0], p[1]).Count > 0));
                if (shared != null) SelectZone(shared);
            }
            if (_zoneSel == null) return;
            Map_DrawItem g = _zoneSel.Geo;
            int h = g.HitHandle(x, y, tol);
            double[] pr = null;
            int seg = h >= 0 ? -1 : g.NearestSegment(x, y, tol, out pr);
            if (h < 0 && seg < 0) return;

            _zoneMenu.Items.Clear();
            if (h >= 0)
            {
                _zoneSelPt = h;
                RefreshZones();
                if (LinkedPoints(_zoneSel, g.Points[h][0], g.Points[h][1]).Count > 0 && (g.Tool == "line" || g.Tool == "polygon"))
                {
                    var split = new ToolStripMenuItem("Separate the points");
                    split.Click += (s, e) => SeparatePoints();
                    _zoneMenu.Items.Add(split);
                }
                var del = new ToolStripMenuItem("Delete this point") { Enabled = g.CanRemovePoint };
                del.Click += (s, e) => DeleteZonePoint();
                _zoneMenu.Items.Add(del);
            }
            else
            {
                double[] point = pr;
                var add = new ToolStripMenuItem("Add a point here");
                add.Click += (s, e) =>
                {
                    PushZoneUndo();
                    double[] a = g.Points[seg], b = g.Points[(seg + 1) % g.Points.Count];
                    InsertOnSharedEdge(_zoneSel, a, b, point);
                    g.Points.Insert(seg + 1, point);
                    _zoneSelPt = seg + 1;
                    ZoneChanged();
                };
                _zoneMenu.Items.Add(add);
            }
            _zoneMenu.Show(Cursor.Position);
        }

        private void DeleteZonePoint()
        {
            if (_zoneSel == null || _zoneSelPt < 0 || _zoneSelPt >= _zoneSel.Geo.Points.Count) return;
            if (!_zoneSel.Geo.CanRemovePoint)
            {
                _lblStatus.Text = "Not enough points to remove one. Use Delete to remove the whole zone.";
                return;
            }
            double[] p = _zoneSel.Geo.Points[_zoneSelPt];
            List<KeyValuePair<Map_Zone, int>> links = LinkedPoints(_zoneSel, p[0], p[1]);

            PushZoneUndo();
            _zoneSel.Geo.Points.RemoveAt(_zoneSelPt);
            foreach (KeyValuePair<Map_Zone, int> l in links)
                if (l.Key.Geo.CanRemovePoint) l.Key.Geo.Points.RemoveAt(l.Value);
            _zoneSelPt = -1;
            ZoneChanged();
        }

        // Dissocie un point lié : chaque zone recule son point de 15 pixels vers son propre centre
        private void SeparatePoints()
        {
            if (_zoneSel == null || _zoneSelPt < 0 || _zoneSelPt >= _zoneSel.Geo.Points.Count) return;
            double x = _zoneSel.Geo.Points[_zoneSelPt][0], y = _zoneSel.Geo.Points[_zoneSelPt][1];
            List<KeyValuePair<Map_Zone, int>> all = LinkedPoints(_zoneSel, x, y);
            if (all.Count == 0) return;
            all.Insert(0, new KeyValuePair<Map_Zone, int>(_zoneSel, _zoneSelPt));

            double px = DrawMetersPerPixel();       // 1 pixel en mètres
            var moved = new List<double[]>();
            foreach (KeyValuePair<Map_Zone, int> l in all)
            {
                List<double[]> pts = l.Key.Geo.Points;
                double dx = pts.Average(q => q[0]) - x, dy = pts.Average(q => q[1]) - y;
                double len = Math.Sqrt(dx * dx + dy * dy);
                moved.Add(len < 1 ? new[] { x, y } : new[] { x + dx / len * 15 * px, y + dy / len * 15 * px });
            }

            // Deux zones du même côté resteraient collées : on les place alors en rond autour de l'ancien point
            if (moved.Any(a => moved.Any(b => a != b && Distance(a, b[0], b[1]) < 11 * px)))
            {
                double r = Math.Max(15, 6 / Math.Sin(Math.PI / all.Count)) * px;
                for (int i = 0; i < moved.Count; i++)
                    moved[i] = new[] { x + r * Math.Cos(2 * Math.PI * i / all.Count), y + r * Math.Sin(2 * Math.PI * i / all.Count) };
            }

            PushZoneUndo();
            for (int i = 0; i < all.Count; i++) all[i].Key.Geo.Points[all[i].Value] = moved[i];
            ZoneChanged();
            _lblStatus.Text = "Points separated. Ctrl+Z to join them again.";
        }

        // ------------------------------------------------------------------
        //  Points liés, aimant, Ctrl+Z
        // ------------------------------------------------------------------

        private static bool SamePoint(double[] p, double x, double y)
        {
            return Math.Abs(p[0] - x) < 1 && Math.Abs(p[1] - y) < 1;
        }

        private static double Distance(double[] p, double x, double y)
        {
            return Math.Sqrt((p[0] - x) * (p[0] - x) + (p[1] - y) * (p[1] - y));
        }

        // Les zones à points (lignes et polygones) du type affiché
        private IEnumerable<Map_Zone> PointZones()
        {
            return _campZones.Where(z => z.Type == CurZoneType[0] && (z.Geo.Tool == "line" || z.Geo.Tool == "polygon"));
        }

        // Les points des AUTRES zones placés au même endroit (un seul par zone)
        private List<KeyValuePair<Map_Zone, int>> LinkedPoints(Map_Zone owner, double x, double y)
        {
            var res = new List<KeyValuePair<Map_Zone, int>>();
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner)) continue;
                int i = z.Geo.Points.FindIndex(p => SamePoint(p, x, y));
                if (i >= 0) res.Add(new KeyValuePair<Map_Zone, int>(z, i));
            }
            return res;
        }

        // Aimant : (x, y) prend les coordonnées exactes du point d'une autre zone le plus proche (à moins de tol).
        // Jamais sur un endroit où "owner" ou une zone liée a déjà un autre point (on aurait deux points confondus).
        private string SnapPoint(ref double x, ref double y, double tol, Map_Zone owner)
        {
            double best = tol;
            double[] target = null;
            string name = "";
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner) || _zoneLinks.Any(l => ReferenceEquals(l.Key, z))) continue;
                foreach (double[] p in z.Geo.Points)
                {
                    double d = Distance(p, x, y);
                    if (d < best) { best = d; target = p; name = z.Name; }
                }
            }
            if (target == null) return "";

            double tx = target[0], ty = target[1];
            if (owner != null)
            {
                for (int i = 0; i < owner.Geo.Points.Count; i++)
                    if (i != _zoneSelPt && SamePoint(owner.Geo.Points[i], tx, ty)) return "";
                foreach (KeyValuePair<Map_Zone, int> l in _zoneLinks)
                    for (int i = 0; i < l.Key.Geo.Points.Count; i++)
                        if (i != l.Value && SamePoint(l.Key.Geo.Points[i], tx, ty)) return "";
            }
            x = tx; y = ty;
            return name;
        }

        // Aimant complet : d'abord les points, sinon les bords
        private string Magnet(ref double x, ref double y, double tol, Map_Zone owner)
        {
            string name = SnapPoint(ref x, ref y, tol, owner);
            return name != "" ? name : SnapEdge(ref x, ref y, tol, owner);
        }

        // Aimant sur un bord : (x, y) se pose sur le bord le plus proche d'une autre zone (à moins de tol)
        private string SnapEdge(ref double x, ref double y, double tol, Map_Zone owner)
        {
            double best = tol;
            double[] target = null;
            string name = "";
            foreach (Map_Zone z in PointZones())
            {
                if (ReferenceEquals(z, owner) || _zoneLinks.Any(l => ReferenceEquals(l.Key, z))) continue;
                double[] pr;
                int seg = z.Geo.NearestSegment(x, y, best, out pr);
                if (seg < 0) continue;
                // près d'un coin : c'est l'aimant des points qui décide
                double[] a = z.Geo.Points[seg], b = z.Geo.Points[(seg + 1) % z.Geo.Points.Count];
                if (Distance(a, pr[0], pr[1]) < tol || Distance(b, pr[0], pr[1]) < tol) continue;
                best = Distance(pr, x, y); target = pr; name = z.Name;
            }
            if (target == null) return "";
            x = target[0]; y = target[1];
            return name;
        }

        // Un point posé sur le bord d'une autre zone y devient aussi un point : les deux zones restent liées
        private void StickToEdges(double x, double y)
        {
            foreach (Map_Zone z in PointZones().ToList())
            {
                if (z.Geo.Points.Any(p => SamePoint(p, x, y))) continue;     // elle a déjà ce point
                double[] pr;
                int seg = z.Geo.NearestSegment(x, y, 1, out pr);
                if (seg >= 0) z.Geo.Points.Insert(seg + 1, new[] { x, y });
            }
        }

        // Frontière commune : si une autre zone a aussi les deux points a et b à la suite, elle reçoit le nouveau point
        private void InsertOnSharedEdge(Map_Zone owner, double[] a, double[] b, double[] point)
        {
            foreach (Map_Zone z in PointZones().ToList())
            {
                if (ReferenceEquals(z, owner)) continue;
                List<double[]> pts = z.Geo.Points;
                int n = pts.Count, segs = z.Geo.Tool == "polygon" ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    double[] c = pts[i], d = pts[(i + 1) % n];
                    if ((SamePoint(c, a[0], a[1]) && SamePoint(d, b[0], b[1])) || (SamePoint(c, b[0], b[1]) && SamePoint(d, a[0], a[1])))
                    {
                        pts.Insert(i + 1, new[] { point[0], point[1] });
                        break;
                    }
                }
            }
        }

        private static Map_Zone CopyZone(Map_Zone z)
        {
            var c = new Map_Zone { Name = z.Name, Type = z.Type, Side = z.Side, ShowInGame = z.ShowInGame, Army = z.Army, Radius2 = z.Radius2, Angle = z.Angle, Geo = z.Geo.Clone() };
            foreach (KeyValuePair<string, string> e in z.Extra) c.Extra[e.Key] = e.Value;
            return c;
        }

        // A appeler AVANT de changer quelque chose
        private void PushZoneUndo()
        {
            _zoneUndo.Add(new ZoneStep { Zones = _campZones.Select(CopyZone).ToList(), Selected = _zoneSel == null ? "" : _zoneSel.Name, Dirty = _zonesDirty });
            if (_zoneUndo.Count > MaxZoneUndo) _zoneUndo.RemoveAt(0);
        }

        // Appelé par ProcessCmdKey (Map_UI_Form.Draw.cs). Dans une case de texte, Ctrl+Z garde son rôle normal.
        private bool CtrlZUndoZone(Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.Z) || _zoneUndo.Count == 0 || _zoneDrag != 0) return false;
            Control ac = ActiveControl;
            while (ac is ContainerControl && ((ContainerControl)ac).ActiveControl != null) ac = ((ContainerControl)ac).ActiveControl;
            if (ac is TextBoxBase && !((TextBoxBase)ac).ReadOnly) return false;

            ZoneStep step = _zoneUndo[_zoneUndo.Count - 1];
            _zoneUndo.RemoveAt(_zoneUndo.Count - 1);
            _campZones = step.Zones;
            _zonesDirty = step.Dirty;
            _zoneNew = null;
            _zoneSelPt = -1;
            _zoneSel = _campZones.FirstOrDefault(z => z.Name == step.Selected);
            RefreshZoneList();
            UpdateZoneUi();
            RefreshZones();
            UpdateTitle();
            _lblStatus.Text = "Zones: last change undone." + (_zoneUndo.Count > 0 ? " Ctrl+Z again: " + _zoneUndo.Count + " more." : "");
            return true;
        }

        private void OnZoneKey(Keys key)
        {
            if (key == Keys.Escape)
            {
                if (_zoneMode == 1 && _zoneSel != null) SelectZone(null);     // 1er Échap : désélectionne
                else StopZoneMode(true);
            }
            else if (key == Keys.Enter) FinishZone();
            else if (key == Keys.Back && _zoneNew != null)
            {
                _zoneNew.Geo.Points.RemoveAt(_zoneNew.Geo.Points.Count - 1);
                if (_zoneNew.Geo.Points.Count == 0) _zoneNew = null;
                RefreshZones();
            }
            else if (key == Keys.Delete && _zoneMode == 1) { if (_zoneSelPt >= 0) DeleteZonePoint(); else DeleteZone(); }
        }

        // Clic gauche : sans Ctrl la carte glisse toujours, sauf sur un losange de la zone choisie.
        // Ctrl + clic = choisir une zone ; Ctrl + glisser la zone déjà choisie = la déplacer.
        private bool OnZoneDragStart(double x, double y, double metersPerPixel)
        {
            if (_zoneMode != 1) return false;
            _zoneTol = 10 * metersPerPixel;
            _zoneMx = x; _zoneMy = y;
            _zoneDrag = 0;
            _zoneMoved = false;

            // 1) un point (ou le rayon) de la zone choisie
            if (_zoneSel != null)
            {
                int h = _zoneSel.Geo.HitHandle(x, y, _zoneTol);
                if (h == -2) _zoneDrag = 3;
                else if (h >= 0) { _zoneDrag = 2; _zoneSelPt = h; }
            }

            // Les points liés suivent, sauf avec Shift (on détache le point de la zone choisie)
            _zoneLinks.Clear();
            if (_zoneDrag == 2 && (_zoneSel.Geo.Tool == "line" || _zoneSel.Geo.Tool == "polygon"))
            {
                double[] p = _zoneSel.Geo.Points[_zoneSelPt];
                List<KeyValuePair<Map_Zone, int>> links = LinkedPoints(_zoneSel, p[0], p[1]);
                bool alone = (Control.ModifierKeys & Keys.Shift) == Keys.Shift;
                if (!alone) _zoneLinks.AddRange(links);
                if (links.Count > 0)
                    _lblStatus.Text = alone ? "Only the point of " + _zoneSel.Name + " moves."
                        : "Point shared with " + string.Join(", ", links.Select(l => l.Key.Name).ToArray()) + " (Shift + drag = this zone only).";
            }

            // 2) Ctrl : la zone sous la souris
            if (_zoneDrag == 0)
            {
                if ((Control.ModifierKeys & Keys.Control) != Keys.Control) return false;     // la carte glisse
                Map_Zone hit = PickZone(x, y, _zoneTol);
                if (hit == null) return false;
                _zoneSelPt = -1;
                if (ReferenceEquals(hit, _zoneSel)) _zoneDrag = 1;
                else SelectZone(hit);           // premier Ctrl + clic : on la choisit seulement
            }

            RefreshZones();
            _zoneDragX = x; _zoneDragY = y;
            return true;
        }

        private Map_Zone PickZone(double x, double y, double tol)
        {
            Map_Zone best = null;
            double bestD = double.MaxValue;
            foreach (Map_Zone z in _campZones)
            {
                if (z.Type != CurZoneType[0]) continue;
                Map_DrawItem g = z.Geo;
                // surfaces : cliquer dedans suffit (Filled est mis par RefreshZones)
                double d = g.Tool == "oval" ? Math.Sqrt(Math.Pow(x - g.Points[0][0], 2) + Math.Pow(y - g.Points[0][1], 2)) : g.Distance(x, y);
                if (g.Tool == "oval" && d <= g.Radius) d = 0;
                if (d < bestD || (d == bestD && ReferenceEquals(z, _zoneSel))) { bestD = d; best = z; }      // à égalité : la zone déjà choisie
            }
            return bestD <= tol ? best : null;
        }

        private void OnZoneDragMove(double x, double y)
        {
            _zoneMx = x; _zoneMy = y;
            if (_zoneSel == null || _zoneDrag == 0) return;
            double sx = x - _zoneDragX, sy = y - _zoneDragY;
            if (!_zoneMoved && Math.Sqrt(sx * sx + sy * sy) < _zoneTol * 0.3) return;      // simple clic

            if (!_zoneMoved) PushZoneUndo();        // une seule fois, avant le premier changement
            Map_DrawItem g = _zoneSel.Geo;
            if (_zoneDrag == 1) g.MoveBy(sx, sy);
            else if (_zoneDrag == 2)
            {
                double px = x, py = y;
                if (g.Tool == "line" || g.Tool == "polygon")
                {
                    string snapped = Magnet(ref px, ref py, _zoneTol, _zoneSel);
                    if (snapped != "") _lblStatus.Text = "Point stuck to " + snapped + ".";
                }
                g.Points[_zoneSelPt][0] = px; g.Points[_zoneSelPt][1] = py;
                foreach (KeyValuePair<Map_Zone, int> l in _zoneLinks) { l.Key.Geo.Points[l.Value][0] = px; l.Key.Geo.Points[l.Value][1] = py; }
            }
            else
            {
                double dx = x - g.Points[0][0], dy = y - g.Points[0][1];
                g.Radius = Math.Max(1, Math.Round(Math.Sqrt(dx * dx + dy * dy)));
            }
            _zoneDragX = x; _zoneDragY = y;
            _zoneMoved = true;
            RefreshZones();
        }

        private void OnZoneDragEnd()
        {
            bool moved = _zoneMoved;
            if (moved && _zoneDrag == 2 && (_zoneSel.Geo.Tool == "line" || _zoneSel.Geo.Tool == "polygon"))
                StickToEdges(_zoneSel.Geo.Points[_zoneSelPt][0], _zoneSel.Geo.Points[_zoneSelPt][1]);
            _zoneDrag = 0;
            _zoneMoved = false;
            _zoneLinks.Clear();
            if (moved) ZoneChanged();
        }

        // ------------------------------------------------------------------
        //  Dessin
        // ------------------------------------------------------------------

        private void RefreshZones()
        {
            var list = new List<Map_Drawing>();
            bool editing = _zoneMode == 1 && _zoneSel != null;

            foreach (Map_Zone z in _campZones)
                if (z.Type == CurZoneType[0]) AddZoneDrawings(list, z, ReferenceEquals(z, _zoneSel));

            if (editing) list.AddRange(_zoneSel.Geo.SelectionOver(_zoneSelPt));

            if (_zoneNew != null)
            {
                _zoneNew.Geo.Col = Color.Yellow;
                if (_zoneNew.Geo.Points.Count > 0) list.AddRange(_zoneNew.Geo.ToDrawings(true, _zoneMx, _zoneMy));
            }

            foreach (Map_Drawing d in list) d.Group = "camp";
            _view.SetDrawings("camp", list);
        }

        // La forme d'une zone avec son nom, couleur de son armée
        private static void AddZoneDrawings(List<Map_Drawing> list, Map_Zone z, bool sel)
        {
            Map_DrawItem g = z.Geo;
            g.Col = Map_Zones.ArmyColor(z.Army);
            g.Filled = true;
            g.Width = sel ? 4 : 2;
            g.Text = g.Tool == "marker" ? z.Name : "";

            if (sel) list.AddRange(g.SelectionUnder());

            List<Map_Drawing> shapes = g.Tool == "oval" ? new List<Map_Drawing> { OvalDrawing(z) } : g.ToDrawings(false, 0, 0);
            foreach (Map_Drawing d in shapes)
            {
                if (d.Kind == "Polygon" || d.Kind == "Circle")
                {
                    d.Label = z.Name;
                    d.Fill = Color.FromArgb(30, g.Col);
                }
                list.Add(d);
            }
        }

        // ------------------------------------------------------------------
        //  Joueur (pas CampaignMaker) : lecture seule, sans encart
        // ------------------------------------------------------------------

        // Les zones "base_mission" de son camp (celui de son squadron Player) et les zones Common.
        // Appelé à la fin de LoadFromDisk : les squadrons sont lus. Le bouton des dessins (drapeau) les affiche / masque.
        private void LoadPlayerZones()
        {
            if (_missionMode || ParamConf.UserLevel == UserLevel.CampaignMaker) return;

            var list = new List<Map_Drawing>();
            try
            {
                var sides = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "common" };
                foreach (CampaignSquad cs in _allSquads)
                    if ((cs.Init != null && cs.Init.Player) || (cs.Active != null && cs.Active.Player))
                        sides.Add((cs.SideString ?? (cs.Init ?? cs.Active).SideString ?? "").Trim());

                _zoneArmies = Map_Zones.LoadArmies(_campaign);
                foreach (Map_Zone z in Map_Zones.Load(Map_Zones.FilePath(_campaign)))
                {
                    if (!z.ShowInGame || !sides.Contains(z.Side)) continue;
                    SetZoneArmy(z);
                    AddZoneDrawings(list, z, false);
                }
            }
            catch (Exception ex) { FormUtils.LogRegister("Map_UI_Form | player zones : " + ex.Message); }

            foreach (Map_Drawing d in list) d.Group = "camp";
            _view.SetDrawings("camp", list);

            _chkDrawings.CheckedChanged -= PlayerZonesShown;     // pas deux fois après un rechargement
            _chkDrawings.CheckedChanged += PlayerZonesShown;
            if (list.Count > 0) { _chkDrawings.Enabled = true; _chkDrawings.Checked = true; }
            PlayerZonesShown(null, null);
        }

        private void PlayerZonesShown(object sender, EventArgs e)
        {
            _view.SetDrawingsVisible("camp", _chkDrawings.Checked);
        }

        // Ovale (pas encore d'outil pour le dessiner) : montré s'il a été écrit à la main dans le fichier
        private static Map_Drawing OvalDrawing(Map_Zone z)
        {
            var d = new Map_Drawing { Kind = "Polygon", Closed = true, Line = z.Geo.Col, Thickness = z.Geo.Width };
            d.Points.AddRange(Map_Zones.OvalPoints(z));
            return d;
        }
    }
}
