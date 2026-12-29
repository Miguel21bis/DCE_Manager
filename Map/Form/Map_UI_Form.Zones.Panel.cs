using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_UI_Form : zones - barre des catégories, encart "Map editing", liste et fiche
    internal partial class Map_UI_Form : Form
    {
        // ------------------------------------------------------------------
        //  Barre du haut et encart
        // ------------------------------------------------------------------

        private void BuildZonePanel()
        {
            var tip = new ToolTip { InitialDelay = 400, AutoPopDelay = 12000 };
            BuildCategoryBar(tip);

            _secZones = new Map_UI_Section { Title = "Map editing", Size = new Size(410, 24), Expanded = false };
            _view.Controls.Add(_secZones);
            _toolPanel = new Panel { Size = new Size(410, 44), Visible = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            _view.Controls.Add(_toolPanel);

            string[][] tools =
            {
                new[] { "select", "Select" }, new[] { "line", "Line" }, new[] { "polygon", "Polygon" }, new[] { "circle", "Circle" },
                new[] { "pattern", "Pattern" }, new[] { "text", "Text" }, new[] { "marker", "Marker" }, new[] { "erase", "Erase" }
            };
            int[] toolWidth = { 48, 38, 56, 46, 54, 40, 50, 44 };
            for (int i = 0, tx = 6; i < tools.Length; tx += toolWidth[i] + 3, i++)
            {
                string key = tools[i][0];
                var b = new CheckBox
                {
                    Appearance = Appearance.Button, Text = tools[i][1], TextAlign = ContentAlignment.MiddleCenter,
                    Location = new Point(tx, 7), Size = new Size(toolWidth[i], 28)
                };
                if (key == "pattern") tip.SetToolTip(b, "Racetrack: one click = 10 Nm long, heading north.\nWith a zone chosen: it becomes a pattern around its center (Ctrl+Z = undo).\nThen drag an end to change length and heading.");
                b.CheckedChanged += (s, e) => { if (!_editSync) ToolClicked(key, ((CheckBox)s).Checked); };
                _editBtns[key] = b;
                _toolPanel.Controls.Add(b);
            }

            // Réglages des dessins : le panneau de Map_UI_Form.Draw.cs sans ses boutons d'outils (remontés à la place)
            foreach (CheckBox b in _drawToolBtns.Values) b.Visible = false;
            foreach (Control c in _drawPanel.Controls.Cast<Control>().ToList())
                if (!_drawToolBtns.ContainsValue(c as CheckBox)) c.Top -= 36;
            _drawPanel.Height -= 36;

            // Champs des zones
            _zonePanel = new Panel { Size = new Size(410, 280), Visible = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            _view.Controls.Add(_zonePanel);


            _zoneList = new ListBox { Location = new Point(8, 8), Size = new Size(392, 170), IntegralHeight = false, SelectionMode = SelectionMode.MultiExtended };
            tip.SetToolTip(_zoneList, "The zones of the shown categories. Click = choose one, Ctrl + click = choose several.\nThe army of a route package comes from Init\\various_table.lua (table RoutePackages).");
            _zonePanel.Controls.Add(_zoneList);

            Func<string, int, int, string, Button> button = (t, x, w, help) =>
            {
                var b = new Button { Text = t, Location = new Point(x, 186), Size = new Size(w, 26) };
                tip.SetToolTip(b, help);
                _zonePanel.Controls.Add(b);
                return b;
            };
            _btnZoneUndo = button("Undo changes", 8, 110, "Read the file again. All changes not saved are lost. (Ctrl+Z undoes one change.)");
            _btnZoneImport = button("Import from base_mission", 122, 278, "Copy trigger zones of Init\\base_mission.miz here. base_mission is not changed.\nZones already imported are not imported again.");
            _btnZoneImport.Click += (s, e) => ImportZones();

            _lblZoneHelp = new Label { Location = new Point(8, 216), Size = new Size(392, 60), ForeColor = Color.FromArgb(60, 60, 60) };
            _zonePanel.Controls.Add(_lblZoneHelp);

            BuildCard(tip);

            // ---- Événements ----
            _secZones.Toggled += (s, e) =>
            {
                if (!_secZones.Expanded) StopEditing();
                else ActivateSelect();
                PlaceZonePanel();
            };
            // Ces abonnements viennent après PlaceDrawCampaign : PlaceZonePanel a donc le dernier mot sur _secDraw / _drawPanel
            _view.Resize += (s, e) => PlaceZonePanel();
            if (_tglLeft != null) _tglLeft.CheckedChanged += (s, e) => { if (!_tglLeft.Checked) StopEditing(); PlaceZonePanel(); };
            foreach (CheckBox b in _drawToolBtns.Values)
                b.CheckedChanged += (s, e) => { if (((CheckBox)s).Checked) StopZoneMode(false); SyncTools(); };
            _lblDrawHelp.TextChanged += (s, e) => CampaignDrawHelp();
            _lblDrawInfo.TextChanged += (s, e) => UpdateEditSummary();

            _zoneList.SelectedIndexChanged += (s, e) => { if (!_zoneSync) ListSelectionChanged(); };
            _zoneList.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) SelectZone(null);
                else if (e.KeyCode == Keys.Delete) DeleteZones(true);
            };
            _txtZoneName.Leave += (s, e) => RenameZone();
            _txtZoneName.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; RenameZone(); } };
            _btnZoneDel.Click += (s, e) => DeleteZones(true);
            _btnZoneUndo.Click += (s, e) => UndoZones();

            KeyDown += (s, e) => { if (CtrlZUndoZone(e.KeyData)) { e.Handled = true; e.SuppressKeyPress = true; } };
            _btnSave.Click += (s, e) => SaveZonesFromMap();     // après SaveCurrentMode, déjà abonné
            FormClosing += OnZonesClosing;

            ListenDrawTools(true);                              // gestes de la carte Map aussi pour les dessins
            _view.SetDrawingsVisible("camp", true);
            LoadZones();
            UpdateCategoryButtons();
            PlaceZonePanel();
        }

        // Fiche de l'élément choisi : posée sur le panneau de droite, cachée quand rien n'est choisi (on revoit les squadrons)
        private void BuildCard(ToolTip tip)
        {
            _card = new Panel { Location = Point.Empty, Size = _panelRight.ClientSize, Visible = false, AutoScroll = true, BackColor = SystemColors.Control,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            _panelRight.Controls.Add(_card);

            _lblCardTitle = new Label { Location = new Point(8, 8), Size = new Size(400, 26), Font = new Font("Segoe UI", 12f, FontStyle.Bold), AutoEllipsis = true };
            _card.Controls.Add(_lblCardTitle);

            int y = 46;
            Func<string, Control, Control[]> row = (text, field) =>
            {
                var l = new Label { Text = text, Location = new Point(8, y), Size = new Size(100, 22), TextAlign = ContentAlignment.MiddleLeft };
                field.Location = new Point(112, y);
                _card.Controls.Add(l);
                _card.Controls.Add(field);
                y += 30;
                return new[] { l, field };
            };

            _txtZoneName = new TextBox { Width = 200 };
            tip.SetToolTip(_txtZoneName, "Name of the chosen zone, for example RP_6A. Two zones can not have the same name.");
            row("Name:", _txtZoneName);

            _cmbCat = new ComboBox { Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (string[] t in ZoneTypes) _cmbCat.Items.Add(t[1]);
            tip.SetToolTip(_cmbCat, "Category of the chosen zones. You can change it.");
            _cmbCat.SelectionChangeCommitted += (s, e) => CategoryChosen(_cmbCat.SelectedIndex);
            row("Category:", _cmbCat);

            _lblCardShape = new Label { Size = new Size(290, 22), TextAlign = ContentAlignment.MiddleLeft };
            row("Shape:", _lblCardShape);

            var sidePanel = new Panel { Size = new Size(290, 24) };
            Func<string, int, int, string, RadioButton> radio = (t, x, w, key) =>
            {
                // AutoCheck = false : avec plusieurs zones de camps différents, aucun n'est coché
                var r = new RadioButton { Text = t, Location = new Point(x, 1), Size = new Size(w, 22), AutoCheck = false };
                r.Click += (s, e) => ZoneSideChanged(key);
                tip.SetToolTip(r, "Side of the chosen zones.");
                sidePanel.Controls.Add(r);
                return r;
            };
            _radZBlue = radio("Blue", 0, 60, "blue");
            _radZRed = radio("Red", 64, 60, "red");
            _radZCommon = radio("Common", 128, 90, "common");
            row("Side:", sidePanel);

            _chkZoneInGame = new CheckBox { Text = "Players can see it (F10)", Size = new Size(290, 22), AutoCheck = false };
            tip.SetToolTip(_chkZoneInGame, "Save also draws the zone and its name in Init\\base_mission.miz.\nThe side above decides who sees it.\nOnly missions generated after that show it in the game.");
            _chkZoneInGame.Click += (s, e) => ZoneInGameClicked();
            row("Players:", _chkZoneInGame);

            Func<string, TextBox> number = help =>
            {
                var t = new TextBox { Width = 90 };
                tip.SetToolTip(t, help + "\nPress Enter to apply.");
                t.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; CommitNumber((TextBox)s); } };
                t.Leave += (s, e) => CommitNumber((TextBox)s);
                return t;
            };
            _txtAxis = number("Heading from the center to Station 1, in degrees.");
            _rowAxis = row("Axis (°):", _txtAxis);
            _txtLength = number("Distance from Station 1 to Station 2.");
            _rowLength = row("Length:", _txtLength);
            _txtRadius = number("Radius of the circle.");
            _rowRadius = row("Radius:", _txtRadius);

            _lblCardInfo = new Label { Location = new Point(8, y + 4), Size = new Size(400, 170), ForeColor = Color.FromArgb(60, 60, 60) };
            _card.Controls.Add(_lblCardInfo);

            _btnZoneDel = new Button { Text = "Delete", Location = new Point(8, y + 180), Size = new Size(90, 28) };
            tip.SetToolTip(_btnZoneDel, "Delete the chosen zones (Delete key).");
            _card.Controls.Add(_btnZoneDel);

            Map_Units.Changed += ZoneUnitsChanged;
            FormClosed += (s, e) => Map_Units.Changed -= ZoneUnitsChanged;
        }

        // Metric <-> Imperial : l'affichage seulement, le fichier reste en mètres
        private void ZoneUnitsChanged(object sender, EventArgs e)
        {
            UpdateZoneUi();
            RefreshZones();
        }

        private static string CategoryName(string key)
        {
            string[] t = ZoneTypes.FirstOrDefault(q => q[0] == key);
            return t == null ? key : t[1];
        }

        private static string Num(double v, string format)
        {
            return v.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
        }

        private void ShowRow(Control[] row, bool visible)
        {
            foreach (Control c in row) c.Visible = visible;
        }

        // Remplit la fiche (les champs nom / camp / joueurs sont remplis par UpdateZoneUi)
        private void UpdateCard()
        {
            if (_card == null) return;
            bool any = _zoneSels.Count > 0;
            if (any) { _card.Visible = true; _card.BringToFront(); }
            else { _card.Visible = false; return; }

            Map_Zone z = _zoneSel;
            bool can = ZoneCanEdit, miz = _zoneSels.Any(q => q.InMission);
            _lblCardTitle.Text = z != null ? (z.InMission ? "[mission] " : "") + z.Name : _zoneSels.Count + " zones";

            _zoneSync = true;
            _cmbCat.SelectedIndex = !miz && _zoneSels.All(q => q.Type == _zoneSels[0].Type) ? Array.FindIndex(ZoneTypes, t => t[0] == _zoneSels[0].Type) : -1;
            _cmbCat.Enabled = can && !miz;
            _lblCardShape.Text = z != null ? z.Shape : string.Join(", ", _zoneSels.Select(q => q.Shape).Distinct().ToArray());

            bool pattern = z != null && z.Pattern, circle = z != null && !z.Pattern && z.Geo.Tool == "circle";
            ShowRow(_rowAxis, pattern);
            ShowRow(_rowLength, pattern);
            ShowRow(_rowRadius, circle);
            _rowLength[0].Text = "Length (" + Map_Units.DistUnit + "):";
            _rowRadius[0].Text = "Radius (" + Map_Units.DistUnit + "):";
            if (pattern)
            {
                SetNumber(_txtAxis, Num(Math.Round(Map_Zones.PatternAxis(z), 1) % 360, "0.#"), can);
                SetNumber(_txtLength, Num(Map_Units.DistVal(Map_Zones.PatternLength(z)), "0.0#"), can);
            }
            if (circle) SetNumber(_txtRadius, Num(Map_Units.DistVal(z.Geo.Radius), "0.0#"), can);
            _zoneSync = false;

            _lblCardInfo.Text = CardInfo();
        }

        // Tag = texte affiché : tant qu'il n'est pas modifié, on ne touche pas à la valeur (pas d'arrondi involontaire)
        private static void SetNumber(TextBox t, string text, bool can)
        {
            t.Text = text;
            t.Tag = text;
            t.Enabled = can;
        }

        private string CardInfo()
        {
            Map_Zone z = _zoneSel;
            if (z == null) return string.Join("\n", _zoneSels.Take(8).Select(q => q.Name + "  (" + q.Shape + ")").ToArray()) + (_zoneSels.Count > 8 ? "\n..." : "");

            Map_DrawItem g = z.Geo;
            if (g.Points.Count == 0) return "";
            double[] c = z.Center();
            var lines = new List<string> { "Center (DCS):  X " + Num(Math.Round(c[0]), "0") + "   Y " + Num(Math.Round(c[1]), "0") };

            if (!z.Pattern && (g.Tool == "line" || g.Tool == "polygon"))
            {
                bool closed = g.Tool == "polygon";
                double len = 0;
                for (int i = 0; i + 1 < g.Points.Count; i++) len += Distance(g.Points[i], g.Points[i + 1][0], g.Points[i + 1][1]);
                if (closed) len += Distance(g.Points[g.Points.Count - 1], g.Points[0][0], g.Points[0][1]);
                lines.Add("Points:  " + g.Points.Count);
                lines.Add((closed ? "Outline:  " : "Length:  ") + Map_Units.Dist(len));
            }
            if (g.Tool == "oval") lines.Add("Radius:  " + Map_Units.Dist(g.Radius) + " x " + Map_Units.Dist(z.Radius2) + "   angle " + Num(z.Angle, "0") + "°");
            if (z.Army != "" && z.Army != null) lines.Add("Army:  " + z.Army);
            if (z.Origin.Count > 0)
                lines.Add("Imported from:  " + string.Join(", ", z.Origin.Take(6).Select(o => o.Name).ToArray()) + (z.Origin.Count > 6 ? "..." : ""));
            if (z.InMission) lines.Add("Trigger zone of base_mission (zoneId " + z.ZoneId + "). Only its position and size can change.");
            return string.Join("\n", lines.ToArray());
        }

        // Axe, longueur ou rayon tapé. Le fichier garde toujours des mètres.
        private void CommitNumber(TextBox t)
        {
            if (_zoneSync || _zoneSel == null || !ZoneCanEdit || t.Text == (string)t.Tag) return;
            Map_Zone z = _zoneSel;
            double v;
            if (!double.TryParse(t.Text.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v)
                || double.IsNaN(v) || double.IsInfinity(v))
            {
                _lblStatus.Text = "Type a number.";
                t.Text = (string)t.Tag;
                return;
            }
            double metres = v * (Map_Units.Metric ? 1000.0 : 1852.0);
            bool ok = t == _txtAxis ? z.Pattern
                : t == _txtLength ? z.Pattern && metres >= 1000 && metres <= 500000
                : z.Geo.Tool == "circle" && metres >= 100 && metres <= 500000;
            if (!ok)
            {
                _lblStatus.Text = "This value is too small or too big.";
                t.Text = (string)t.Tag;
                return;
            }

            PushZoneUndo();
            if (t == _txtRadius) z.Geo.Radius = Math.Round(metres);
            else
            {
                double[] c = z.Center();
                double axis = t == _txtAxis ? ((v % 360) + 360) % 360 : Map_Zones.PatternAxis(z);
                double length = t == _txtLength ? metres : Map_Zones.PatternLength(z);
                z.Geo.Points = Map_Zones.PatternStations(c[0], c[1], axis, length);
            }
            _lblStatus.Text = "";
            ZoneChanged();
        }

        // Valeur tapée mais pas validée avec Entrée
        private void CommitTyped()
        {
            if (_txtZoneName == null) return;
            if (_txtZoneName.Focused) RenameZone();
            foreach (TextBox t in new[] { _txtAxis, _txtLength, _txtRadius })
                if (t.Focused) CommitNumber(t);
        }

        private void CategoryChosen(int index)
        {
            if (_zoneSync || index < 0 || !ZoneCanEdit || _zoneSels.Count == 0 || _zoneSels.Any(q => q.InMission)) return;
            string type = ZoneTypes[index][0];
            if (_zoneSels.All(q => q.Type == type)) return;
            PushZoneUndo();
            foreach (Map_Zone z in _zoneSels) { z.Type = type; SetZoneArmy(z); }
            _shownCats.Add(type);
            _cat = type;
            UpdateCategoryButtons();
            RefreshZoneList();
            ZoneChanged();
            PlaceZonePanel();
        }

        // La 2e rangée, juste sous la barre du haut
        private void BuildCategoryBar(ToolTip tip)
        {
            Control topBar = Controls.Cast<Control>().FirstOrDefault(c => c.Dock == DockStyle.Top);
            var bar = new Panel { Dock = DockStyle.Top, Height = 34, BackColor = Color.FromArgb(243, 243, 243) };
            Controls.Add(bar);
            if (topBar != null) Controls.SetChildIndex(bar, Controls.GetChildIndex(topBar));

            bar.Controls.Add(new Label { Text = "View:", Location = new Point(10, 9), AutoSize = true });
            var view = new Panel { Location = new Point(52, 5), Size = new Size(150, 24) };
            bar.Controls.Add(view);
            Action<string, string, int, int, string> side = (t, key, x, w, help) =>
            {
                var r = new RadioButton { Text = t, Location = new Point(x, 1), Size = new Size(w, 22), Checked = key == _zoneView };
                r.CheckedChanged += (s, e) => { if (r.Checked) SetZoneView(key); };
                tip.SetToolTip(r, help);
                view.Controls.Add(r);
            };
            side("All", "", 0, 42, "Everything. You can change it.");
            side("Blue", "blue", 44, 52, "What the blue players will see (blue and common). Read only.");
            side("Red", "red", 98, 50, "What the red players will see (red and common). Read only.");

            _fontCat = new Font("Segoe UI", 9f);
            _fontCatSel = new Font("Segoe UI", 9f, FontStyle.Bold);
            _btnAllCats = new Button { Text = "All", Location = new Point(208, 4), Size = new Size(40, 26), FlatStyle = FlatStyle.Flat, TabStop = false };
            _btnAllCats.FlatAppearance.BorderColor = Color.Silver;
            _btnAllCats.Click += (s, e) => AllCategoriesClicked();
            tip.SetToolTip(_btnAllCats, "Show all categories. Click again = hide all.");
            bar.Controls.Add(_btnAllCats);
            var flow = new List<Control> { _btnAllCats };
            Action<string, string, int> cat = (key, text, w) =>
            {
                var b = new Button { Text = text, Size = new Size(w, 26), FlatStyle = FlatStyle.Flat, TabStop = false };
                b.FlatAppearance.BorderColor = Color.Silver;
                b.Click += (s, e) => CategoryClicked(key, (Control.ModifierKeys & Keys.Control) == Keys.Control);
                tip.SetToolTip(b, text + "\nClick = show only this one. Ctrl + click = add or remove.\nYellow = shown. Bold = new drawings go in this category.");
                bar.Controls.Add(b);
                _catButtons[key] = b;
                flow.Add(b);
            };
            cat(CatDraw, "Drawings", 76);
            foreach (string[] t in ZoneTypes) cat(t[0], t[1], t[0] == "routePackage" ? 112 : 70);

            _chkShowDce = new CheckBox { Text = "DCE zones", Checked = true, Location = new Point(8, 3), Size = new Size(88, 22) };
            tip.SetToolTip(_chkShowDce, "Zones of Init\\camp_zones.lua.");
            _chkShowMiz = new CheckBox { Text = "base_mission", Location = new Point(98, 3), Size = new Size(110, 22) };
            tip.SetToolTip(_chkShowMiz, "Trigger zones of Init\\base_mission.miz (grey, dashed).\nYou can move, resize or delete them. Save writes the mission.");
            _chkShowDce.CheckedChanged += (s, e) => SourceChanged();
            _chkShowMiz.CheckedChanged += (s, e) => SourceChanged();
            var sources = new Panel { Size = new Size(210, 26) };          // les 2 cases restent ensemble
            sources.Controls.Add(_chkShowDce);
            sources.Controls.Add(_chkShowMiz);
            bar.Controls.Add(sources);
            flow.Add(sources);

            bar.Resize += (s, e) => LayoutCategoryBar(bar, flow);
            LayoutCategoryBar(bar, flow);
        }

        // Fenêtre trop étroite : les boutons passent à la ligne suivante (la barre grandit) ; élargie, ils remontent
        private static void LayoutCategoryBar(Panel bar, List<Control> flow)
        {
            const int left = 208;                   // après "View: All Blue Red"
            int x = left, y = 4;
            foreach (Control c in flow)
            {
                if (x > left && x + c.Width > bar.ClientSize.Width - 6) { x = left; y += 30; }
                c.Location = new Point(x, y);
                x += c.Width + 3;
            }
            bar.Height = y + 30;
        }

        private void UpdateCategoryButtons()
        {
            foreach (KeyValuePair<string, Button> kv in _catButtons)
            {
                bool cur = kv.Key == _cat, on = _shownCats.Contains(kv.Key);
                kv.Value.BackColor = cur && on ? Color.Gold : on ? Color.FromArgb(255, 236, 140) : Color.FromArgb(214, 214, 214);
                kv.Value.ForeColor = on ? Color.Black : Color.FromArgb(120, 120, 120);
                kv.Value.Font = cur && on ? _fontCatSel : _fontCat;
            }
        }

        // Clic = cette catégorie seule (sur la seule affichée : masquée). Ctrl + clic = l'ajouter ou la retirer.
        // La dernière catégorie allumée reçoit les nouveaux dessins.
        private void CategoryClicked(string key, bool several)
        {
            bool alone = _shownCats.Count == 1 && _shownCats.Contains(key);
            StopEditing();
            if (!several)
            {
                _shownCats.Clear();
                if (alone) _cat = null;
                else
                {
                    _shownCats.Add(key);
                    _cat = key;
                    _secZones.Expanded = true;
                }
            }
            else if (_shownCats.Contains(key))
            {
                _shownCats.Remove(key);
                if (_cat == key) _cat = _catButtons.Keys.FirstOrDefault(_shownCats.Contains);     // null = plus rien à modifier
            }
            else
            {
                _shownCats.Add(key);
                _cat = key;
                _secZones.Expanded = true;
            }
            CategoriesChanged();
        }

        private void AllCategoriesClicked()
        {
            StopEditing();
            if (_catButtons.Keys.All(_shownCats.Contains))
            {
                _shownCats.Clear();
                _cat = null;
            }
            else
            {
                foreach (string key in _catButtons.Keys) _shownCats.Add(key);
                if (_cat == null) _cat = "routePackage";
            }
            CategoriesChanged();
        }

        private void CategoriesChanged()
        {
            _view.SetDrawingsVisible("draft", _shownCats.Contains(CatDraw));
            UpdateCategoryButtons();
            RefreshZoneList();
            RefreshZones();
            UpdateZoneUi();
            if (_secZones.Expanded) ActivateSelect();
            PlaceZonePanel();
        }

        // Plus aucun outil, plus rien de choisi
        private void StopEditing()
        {
            CommitTyped();
            StopZoneMode(true);
            SetDrawTool("");
            SelectDraw(null);
            RefreshDraft();
            _zoneSels.Clear();
            _zoneSelPt = -1;
            RefreshZones();
            SyncTools();
        }

        // "Select" est l'outil de départ d'une catégorie
        private void ActivateSelect()
        {
            if (_zoneView != "" || _cat == null) return;
            if (ZoneCat) StartZoneMode(1);
            else SetDrawTool("select");
            SyncTools();
        }

        private void ToolClicked(string key, bool on)
        {
            if (_cat == null || _zoneView != "") { SyncTools(); return; }
            if (!ZoneCat) SetDrawTool(on ? key : "");
            else if (!on) StopZoneMode(true);
            else if (key == "select") StartZoneMode(1);
            else if (key == "erase") StartZoneMode(3);
            else StartShape(key);
            SyncTools();
        }

        private void SyncTools()
        {
            string cur = "";
            if (!ZoneCat) cur = _drawTool;
            else if (_zoneMode == 1) cur = "select";
            else if (_zoneMode == 2) cur = _zoneShape;
            else if (_zoneMode == 3) cur = "erase";

            bool can = _zoneView == "" && _cat != null && (!ZoneCat || ZoneCanEdit);
            _editSync = true;
            foreach (KeyValuePair<string, CheckBox> kv in _editBtns)
            {
                kv.Value.Checked = kv.Key == cur;
                kv.Value.Enabled = can && !(ZoneCat && kv.Key == "text") && !(!ZoneCat && kv.Key == "pattern");
            }
            _editBtns["marker"].Text = ZoneCat ? "Point" : "Marker";
            _editSync = false;
        }

        private void PlaceZonePanel()
        {
            bool on = _tglLeft == null || _tglLeft.Checked;
            bool open = on && _secZones.Expanded;
            int y = 10 + Map_UI_View.BrandHeight;

            _secDraw.Visible = false;               // remplacé par "Map editing"
            _secZones.Visible = on;
            _secZones.Location = new Point(10, y);
            y += _secZones.Height + 2;
            _toolPanel.Visible = open;
            _toolPanel.Location = new Point(10, y);
            y += _toolPanel.Height;

            _zonePanel.Visible = open && ZoneCat;
            _zonePanel.Location = new Point(10, y);
            _drawPanel.Visible = open && _cat == CatDraw;
            _drawPanel.Location = new Point(10, y);

            _secZones.BringToFront();
            _toolPanel.BringToFront();
            if (_zonePanel.Visible) _zonePanel.BringToFront();
            if (_drawPanel.Visible) _drawPanel.BringToFront();
            SyncTools();
            UpdateEditSummary();
        }

        private void UpdateEditSummary()
        {
            if (_secZones == null) return;
            if (_cat == null) _secZones.Summary = "";
            else if (ZoneCat) _secZones.Summary = _zoneList.Items.Count + " zones" + (_zonesDirty ? " *" : "");
            else _secZones.Summary = _drawItems.Count + " drawings" + (_drawDirty ? " *" : "");
        }

        private void SetZoneView(string side)
        {
            if (_zoneView == side) return;
            StopEditing();
            _zoneView = side;
            RefreshDraft();
            RefreshZoneList();
            RefreshZones();
            UpdateZoneUi();
            if (_secZones.Expanded) ActivateSelect();
            SyncTools();
        }

        // ------------------------------------------------------------------
        //  Liste et champs
        // ------------------------------------------------------------------

        private void RefreshZoneList()
        {
            _zoneSync = true;
            _zoneList.BeginUpdate();
            _zoneList.Items.Clear();
            if (_showDce)
                foreach (Map_Zone z in _campZones.Where(q => _shownCats.Contains(q.Type) && ViewShows(q))
                    .OrderBy(q => Array.FindIndex(ZoneTypes, t => t[0] == q.Type))) _zoneList.Items.Add(z);
            if (_showMiz)
                foreach (Map_Zone z in _mizZones.Where(ViewShows)) _zoneList.Items.Add(z);
            SelectInList();
            _zoneList.EndUpdate();
            _zoneSync = false;
        }

        private void SelectInList()
        {
            bool sync = _zoneSync;
            _zoneSync = true;
            _zoneList.ClearSelected();
            for (int i = 0; i < _zoneList.Items.Count; i++)
                if (_zoneSels.Contains((Map_Zone)_zoneList.Items[i])) _zoneList.SetSelected(i, true);
            _zoneSync = sync;
        }

        private void ListSelectionChanged()
        {
            CommitTyped();
            var before = new HashSet<Map_Zone>(_zoneSels);
            _zoneSels.Clear();
            _zoneSels.AddRange(_zoneList.SelectedItems.Cast<Map_Zone>());
            _zoneSelPt = -1;
            UpdateZoneUi();
            RefreshZones();
            // repère animé sur ce qui vient d'être choisi (pas sur ce qui l'était déjà)
            _view.Flash(_zoneSels.Where(z => !before.Contains(z)).Select(ZoneOutline).Where(l => l.Count > 0).ToList());
        }

        // Points (monde) qui entourent la zone, pour la cadrer et la montrer
        private static List<double[]> ZoneOutline(Map_Zone z)
        {
            var res = new List<double[]>();
            if (z.Geo.Points.Count == 0) return res;
            if (z.Geo.Tool == "oval") return Map_Zones.OvalPoints(z);
            if (z.Geo.Tool == "circle")
            {
                double[] c = z.Geo.Points[0];
                double r = z.Geo.Radius;
                res.Add(new[] { c[0] - r, c[1] - r });
                res.Add(new[] { c[0] + r, c[1] + r });
                return res;
            }
            res.AddRange(z.Geo.Points);
            return res;
        }

        // Choisit une seule zone (null = aucune)
        private void SelectZone(Map_Zone z)
        {
            CommitTyped();                              // valeur tapée, puis clic sur une autre zone de la carte
            if (!ReferenceEquals(z, _zoneSel)) _zoneSelPt = -1;
            _zoneSels.Clear();
            if (z != null) _zoneSels.Add(z);
            FollowCategory(z);
            SelectInList();
            UpdateZoneUi();
            RefreshZones();
        }

        // La catégorie en cours (bouton en gras) suit la zone choisie
        private void FollowCategory(Map_Zone z)
        {
            if (z == null || z.InMission || z.Type == _cat) return;
            _cat = z.Type;
            UpdateCategoryButtons();
            PlaceZonePanel();
        }

        // Ctrl + clic : la zone entre dans la sélection ou en sort
        private void ToggleZone(Map_Zone z)
        {
            if (z == null) return;
            CommitTyped();
            if (!_zoneSels.Remove(z)) { _zoneSels.Add(z); FollowCategory(z); }
            _zoneSelPt = -1;
            SelectInList();
            UpdateZoneUi();
            RefreshZones();
        }

        // Les champs prennent les valeurs des zones choisies ; tout est grisé si on ne peut pas modifier
        private void UpdateZoneUi()
        {
            Map_Zone z = _zoneSel;
            bool can = ZoneCanEdit, any = _zoneSels.Count > 0;
            _zoneSync = true;
            _txtZoneName.Text = z != null ? z.Name : "";
            _radZBlue.Checked = any && _zoneSels.All(q => q.Side == "blue");
            _radZRed.Checked = any && _zoneSels.All(q => q.Side == "red");
            _radZCommon.Checked = any && _zoneSels.All(q => q.Side == "common");
            _chkZoneInGame.CheckState = !any || !_zoneSels.Any(q => q.ShowInGame) ? CheckState.Unchecked
                : _zoneSels.All(q => q.ShowInGame) ? CheckState.Checked : CheckState.Indeterminate;
            _zoneSync = false;

            bool miz = _zoneSels.Any(q => q.InMission);      // une trigger zone de la mission : ni nom, ni camp, ni visibilité
            _txtZoneName.Enabled = can && z != null && !miz;
            foreach (Control c in new Control[] { _radZBlue, _radZRed, _radZCommon, _chkZoneInGame })
                c.Enabled = can && any && !miz;
            _btnZoneDel.Enabled = can && any;
            _btnZoneImport.Enabled = can;
            _btnZoneUndo.Enabled = _zonesDirty || _zoneError != "";

            if (_zoneError != "")
                _lblZoneHelp.Text = "camp_zones.lua can not be read: " + _zoneError + "\nFix the file, then click Undo changes.";
            else if (_zoneView != "")
                _lblZoneHelp.Text = "What the " + _zoneView + " players will see (read only). Choose All to change the map.";
            else if (!can)
                _lblZoneHelp.Text = "Only a CampaignMaker can change the zones.";
            else if (_zoneMode == 2 && _zoneShape == "pattern")
                _lblZoneHelp.Text = "Click where the center of the pattern goes (10 Nm, heading north). Esc cancels.";
            else if (miz && _zoneMode == 1)
                _lblZoneHelp.Text = "Trigger zone of base_mission: drag to move, drag the edge of a circle to resize, Delete to remove. Save writes base_mission.miz (a .bak copy is kept).";
            else if (_zoneMode == 2)
                _lblZoneHelp.Text = (_zoneRedraw == null ? "New " + CategoryName(_cat) + " zone. " : "Redraw " + _zoneRedraw.Name + ": ") + (_zoneShape == "circle" ? "Click the center, then click the edge. Esc cancels."
                    : _zoneShape == "marker" ? "Click where the point goes. Esc cancels."
                    : "Click to add points. Right-click or Enter to finish. Backspace removes the last point. Esc cancels.");
            else if (_zoneMode == 3)
                _lblZoneHelp.Text = "Click a zone to delete it. Ctrl+Z = undo.";
            else if (_zoneMode == 1)
                _lblZoneHelp.Text = "Ctrl + click = choose (several possible). Drag a chosen zone = move it, drag elsewhere = move the map. Drag a diamond = move a point (Shift = this zone only). Right-click = points menu. Ctrl+Z = undo.";
            else
                _lblZoneHelp.Text = "Choose a tool above. Click Save to write.";

            UpdateCard();
            UpdateEditSummary();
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
            if (_zoneSync || _zoneSel == null || _zoneSel.InMission) return;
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
            if (!ZoneCanEdit || _zoneSels.All(z => z.Side == side)) return;
            PushZoneUndo();
            foreach (Map_Zone z in _zoneSels) z.Side = side;
            RefreshZoneList();
            ZoneChanged();
        }

        // Plusieurs zones avec des valeurs différentes : le clic les rend toutes visibles
        private void ZoneInGameClicked()
        {
            if (!ZoneCanEdit || _zoneSels.Count == 0) return;
            bool value = !_zoneSels.All(z => z.ShowInGame);
            PushZoneUndo();
            foreach (Map_Zone z in _zoneSels) z.ShowInGame = value;
            RefreshZoneList();
            ZoneChanged();
        }

        private void DeleteZones(bool ask)
        {
            if (_zoneSels.Count == 0 || !ZoneCanEdit) return;
            string what = _zoneSel != null ? "the zone " + _zoneSel.Name : _zoneSels.Count + " zones";
            if (_zoneSels.Any(z => z.InMission))
            {
                if (!ConfirmMissionDelete(what)) return;
            }
            else if (ask && MessageBox.Show(this, "Delete " + what + "?", "Zones", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            PushZoneUndo();
            foreach (Map_Zone z in _zoneSels) { _campZones.Remove(z); _mizZones.Remove(z); }
            _zoneSels.Clear();
            _zoneSelPt = -1;
            RefreshZoneList();
            ZoneChanged();
        }

        // Avant de supprimer dans base_mission : on montre qui se sert de ces noms
        private bool ConfirmMissionDelete(string what)
        {
            var text = new System.Text.StringBuilder("Delete " + what + "?\n\nThe zones marked [mission] are removed from base_mission.miz when you click Save.\n");
            try
            {
                string miz = DcemLua.CampaignInitFile(_campaign, "base_mission.miz");
                Dictionary<string, List<string>> users = Map_Drawings.ZoneUsers(Path.GetDirectoryName(Path.GetDirectoryName(miz)), miz, _zoneSels.Where(z => z.InMission).ToList());
                if (users.Count == 0) text.Append("\nNo campaign file or mission trigger uses these names.");
                else
                {
                    text.Append("\nTHESE NAMES ARE USED - the campaign can break:\n");
                    foreach (KeyValuePair<string, List<string>> u in users.Take(12))
                        text.Append("  " + u.Key + "  ->  " + string.Join(", ", u.Value.ToArray()) + "\n");
                    if (users.Count > 12) text.Append("  ... and " + (users.Count - 12) + " other zones.\n");
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_UI_Form | zone users : " + ex);
                text.Append("\nWARNING: could not check if the campaign uses these zones (" + ex.Message + ").");
            }
            return MessageBox.Show(this, text.ToString(), "Zones", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }
    }
}
