using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Carte des événements du debrief : barre du haut (filtres à gauche, bilan à droite), boutons de masquage, libellé des vols
    internal partial class Map_Events_Form
    {
        private const int TopFiltersW = 710;        // largeur de la partie filtres
        private const int TopStatsMinW = 560;       // moins de place que ça à droite : le bilan passe sous les filtres
        private const int TopRightColH = 114;       // 3 boutons empilés dans la colonne de droite

        private Panel _topInner, _filterPanel, _statsHost, _sidePanel;
        private Map_UI_TopToggle _chkTop;
        private RadioButton _rbPackFirst, _rbTypeFirst;
        private bool _inTopLayout;

        private Panel BuildTopBar(Panel strip, Panel right, Action<Control, string, string> hint)
        {
            Map_UI_SideToggle tglLeft, tglRight;
            Panel topBar = Map_UI_SideToggle.Wrap(150, out _topInner, out tglLeft, out tglRight);       // les 2 boutons de colonne, comme sur les autres cartes
            _chkLeft = tglLeft;
            _chkRight = tglRight;

            _filterPanel = new Panel { Location = new Point(0, 0), Size = new Size(TopFiltersW, 150) };
            _statsHost = new Panel { Location = new Point(TopFiltersW, 2), Size = new Size(300, 56) };
            _topInner.Controls.Add(_filterPanel);
            _topInner.Controls.Add(_statsHost);

            // --- Libellé des vols (même choix que sur la carte de mission) ---
            var lblLabel = new Label { Text = "Label:", Location = new Point(74, 7), AutoSize = true };
            _rbPackFirst = new RadioButton { Text = "Pack N (Type)", Location = new Point(156, 5), AutoSize = true };
            _rbTypeFirst = new RadioButton { Text = "Type - Pack N", Location = new Point(290, 5), AutoSize = true };
            UpdateLabelRadios();
            _rbPackFirst.CheckedChanged += (s, e) => Map_FlightLabel.Set(_rbPackFirst.Checked);
            hint(_rbPackFirst, "Flight names: package first", "Pack 2 (F-4E) - ...\nThe flight lists are sorted by package number, one side after the other. The choice is remembered.");
            hint(_rbTypeFirst, "Flight names: aircraft type first", "F-4E - Pack 2 - ...\nThe flight lists are sorted by aircraft type, one side after the other. The choice is remembered.");
            _filterPanel.Controls.Add(lblLabel);
            _filterPanel.Controls.Add(_rbPackFirst);
            _filterPanel.Controls.Add(_rbTypeFirst);

            // --- Camp : 3 boutons radio sous le bouton de la colonne de gauche (un seul clic, pas de place en plus) ---
            // Dans leur propre panneau : sinon ils forment un seul groupe avec les radios "Label" (même parent) et s'effacent entre eux
            Control leftCol = _chkLeft.Parent;
            leftCol.Width = 54;
            _sidePanel = new Panel { Location = new Point(0, 40), Size = new Size(54, 70) };
            leftCol.Controls.Add(_sidePanel);
            string[] sideText = { "All", "Blue", "Red" };
            string[] sideKey = { "", "blue", "red" };
            Color[] sideColor = { SystemColors.ControlText, Color.RoyalBlue, Color.Firebrick };
            for (int i = 0; i < 3; i++)
            {
                string key = sideKey[i];
                var rb = new RadioButton { Text = sideText[i], Location = new Point(2, 22 * i), Size = new Size(50, 20), ForeColor = sideColor[i], Checked = i == 0 };
                rb.CheckedChanged += (s, e) =>
                {
                    if (!rb.Checked || _selSide == key) return;
                    _selSide = key;
                    FillFlights();
                    ApplyFilters();
                };
                hint(rb, "Side", "Show only the events of one side: what this side lost (and, with a flight chosen, what it destroyed). All = both sides.");
                _sidePanel.Controls.Add(rb);
            }

            // Les cases "+ what it destroyed" et "Hide the rest" ne sont plus affichées : elles gardent leur valeur
            // de départ (victoires montrées, le reste en filigrane), que le reste du code continue de lire
            _chkKills = new CheckBox { Checked = true };
            _chkHide = new CheckBox();

            // --- 3 lignes de choix : avions, hélicoptères, sol ---
            for (int r = 0; r < 3; r++)
            {
                int row = r, ry = 30 + 29 * r;
                var lbl = new Label { Text = RowTitle[r], Location = new Point(74, ry + 4), AutoSize = true };
                var cf = new ComboBox { Location = new Point(156, ry), Width = 330, DropDownWidth = 640, DropDownStyle = ComboBoxStyle.DropDownList };
                var cu = new ComboBox { Location = new Point(492, ry), Width = 210, DropDownWidth = 640, DropDownStyle = ComboBoxStyle.DropDownList, Enabled = false };
                _fCombo[r] = cf; _uCombo[r] = cu;

                cf.SelectionChangeCommitted += (s, e) =>
                {
                    FlightItem chosen = cf.SelectedItem as FlightItem;
                    _comboFromClick = false;
                    _extraFlights.Clear();
                    _selFlight = (cf.SelectedIndex <= 0 || chosen == null) ? "" : chosen.Key;
                    _focus = "";
                    _selFromList = false;
                    ResetOtherRows(row);                    // une seule ligne active à la fois
                    FillUnits();
                    ApplyFilters();
                    if (_selFlight != "") FitFlights(new[] { _selFlight }, "");   // la carte se cale sur le vol choisi
                    if (_selected == null) _details.Text = FlightSummary();
                };
                cu.SelectionChangeCommitted += (s, e) =>
                {
                    FlightItem chosen = cu.SelectedItem as FlightItem;
                    _comboFromClick = false;
                    _selUnit = (cu.SelectedIndex <= 0 || chosen == null) ? "" : chosen.Key;
                    ApplyFilters();
                    if (_selFlight != "") FitFlights(new[] { _selFlight }, _selUnit);   // la carte se cale sur l'avion (ou le vol) choisi
                    if (_selected == null) _details.Text = FlightSummary();
                };

                if (r == 0)
                {
                    hint(cf, "Aircraft flight", "Put one whole flight of airplanes (all its aircraft) in focus: its events, flight plan and track are highlighted, the rest is faded. Clicking an icon, a track or a flight plan on the map fills this list for you. CTRL + click on a track or a flight plan adds a flight to the focus; right-click takes one out (at the start all flights count). Only one of the three lines (aircraft, helicopters, ground) is active at a time.");
                    hint(cu, "Aircraft", "Put one aircraft of the chosen flight in focus (its loss, its ejection, its pilot, its track). Clicking an icon or a track on the map fills this list for you.");
                }
                else if (r == 1)
                {
                    hint(cf, "Helicopter flight", "Put one whole flight of helicopters in focus (its rescues, landings, losses, kills). Choosing here puts the other two lines back on \"All\".");
                    hint(cu, "Chopper", "Put one helicopter of the chosen flight in focus.");
                }
                else
                {
                    hint(cf, "Ground shooters", "Ground groups that destroyed something in this mission: SAM, AAA, guns, artillery, ships... Put one in focus: what it destroyed is listed and its position is drawn. Only groups with at least one kill are in this list. Choosing here puts the other two lines back on \"All\".");
                    hint(cu, "Ground unit", "Put one unit of the chosen ground group in focus (only the units that destroyed something).");
                }

                _filterPanel.Controls.Add(lbl);
                _filterPanel.Controls.Add(cf);
                _filterPanel.Controls.Add(cu);
                if (r > 0) { _rowCtrls.Add(lbl); _rowCtrls.Add(cf); _rowCtrls.Add(cu); }
            }
            _cmbFlight = _fCombo[0];
            _cmbUnit = _uCombo[0];

            // --- Style de la carte web et ses outils (les positions sont celles des lignes 2 et 3 cachées) ---
            var lblStyle = new Label { Text = "Map style:", Location = new Point(74, 66), AutoSize = true };
            _filterPanel.Controls.Add(lblStyle);
            _cmbStyle = new ComboBox { Location = new Point(156, 62), Width = 290, DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (Map_Style st in Map_Web.Styles) _cmbStyle.Items.Add(st.Label);
            _cmbStyle.SelectedIndex = Math.Max(0, Map_Web.Styles.FindIndex(x => x.Id == Map_Web.CurrentStyle.Id));
            _cmbStyle.SelectionChangeCommitted += (s, e) => StyleChanged();
            hint(_cmbStyle, "Map style", "Look of the web map. The style is remembered for each campaign (same choice as the other maps). Satellite and shaded relief have no names at all.");
            _filterPanel.Controls.Add(_cmbStyle);

            _chkBg = MakeToggle("▤", 0);
            _chkBg.Location = new Point(454, 59);
            _chkBg.CheckedChanged += (s, e) => { _view.ShowBackground = _chkBg.Checked; if (_chkBg.Checked && _background == null) BuildBackgroundAsync(); };
            hint(_chkBg, "Web map", "Show or hide the web map. It is downloaded and placed automatically the first time, using the real airports (ICAO codes).");
            _filterPanel.Controls.Add(_chkBg);

            var btnArea = MakeToolButton("⌖", 0);
            btnArea.Location = new Point(492, 59);
            btnArea.Click += (s, e) => _view.LoadVisibleArea();
            hint(btnArea, "Load visible area", "Download the map tiles of what you see now, even far from the conflict zone. Then zoom in on this area and the detailed tiles come by themselves.");
            _filterPanel.Controls.Add(btnArea);

            var btnDetail = MakeToolButton("⊞", 0);
            btnDetail.Location = new Point(530, 59);
            btnDetail.Click += (s, e) => _view.ForceDetailHere();
            hint(btnDetail, "Detail now", "Load the detailed tiles of the zoom level you are at, right now (click here when the map looks blurry).");
            _filterPanel.Controls.Add(btnDetail);

            foreach (Control c in new Control[] { lblStyle, _cmbStyle, _chkBg, btnArea, btnDetail }) { c.Tag = c.Top; _mapRowCtrls.Add(c); }

            // --- Colonne de droite : sous le bouton du panneau de droite, masquage du haut puis lignes Helicopters / Ground ---
            Control rightCol = _chkRight.Parent;
            _chkTop = new Map_UI_TopToggle { Location = new Point(3, 40) };
            _chkTop.CheckedChanged += (s, e) => LayoutTop();
            hint(_chkTop, "Top bar", "Show or hide the top part: filters and summary. Hidden = a bigger map; only the title of the summary stays.");
            rightCol.Controls.Add(_chkTop);

            _btnSelRows = new Button { Location = new Point(3, 78), Size = new Size(34, 34), FlatStyle = FlatStyle.Flat, TabStop = false, Font = new Font("Segoe UI", 7.5f, FontStyle.Bold) };
            _btnSelRows.FlatAppearance.BorderColor = Color.Silver;
            _btnSelRows.Click += (s, e) => SetSelRows(!_selRowsOpen);
            hint(_btnSelRows, "Helicopters / Ground lines", "Show or hide the two extra selection lines (helicopters, ground shooters). Hidden = more room for the map; a choice made on those lines is put back on \"All\".");
            rightCol.Controls.Add(_btnSelRows);

            _chkRight.CheckedChanged += (s, e) => { right.Visible = _chkRight.Checked; _splitRight.Visible = _chkRight.Checked; };
            hint(_chkRight, "Events panel", "Show or hide the right part: list of events, aircraft with no position, details of the selected event. Hidden = a bigger map.");
            _chkLeft.CheckedChanged += (s, e) => strip.Visible = _chkLeft.Checked;
            hint(_chkLeft, "Tools column", "Show or hide the column of buttons on the left of the map (event kinds, ruler, zoom...). Hidden = a bigger map.");

            Map_FlightLabel.Changed += EventLabelChanged;
            Disposed += (s, e) => Map_FlightLabel.Changed -= EventLabelChanged;

            _topBarOuter = topBar;
            _topInner.Resize += (s, e) => LayoutTop();
            LayoutSelRows();
            return topBar;
        }

        // Le bilan (créé par BuildUi) est posé dans la barre du haut
        private void AttachStats()
        {
            _stats.Dock = DockStyle.None;
            _stats.Location = new Point(0, 0);
            _statsHost.Controls.Add(_stats);
            _stats.SizeChanged += (s, e) => LayoutTop();       // le nombre de lignes du bilan change : la barre suit
            LayoutTop();
        }

        private void LayoutSelRows()
        {
            int off = _selRowsOpen ? 58 : 0;
            foreach (Control c in _rowCtrls) c.Visible = _selRowsOpen;
            foreach (Control c in _mapRowCtrls) c.Top = (int)c.Tag + off;
            if (_btnSelRows != null) _btnSelRows.Text = _selRowsOpen ? "HG\n▴" : "HG\n▾";
            LayoutTop();
        }

        // Place les filtres, le bilan et les boutons de droite, et règle la hauteur de la barre
        private void LayoutTop()
        {
            if (_inTopLayout || _topBarOuter == null) return;
            _inTopLayout = true;

            bool open = _chkTop.Checked;
            _filterPanel.Visible = open;
            if (_sidePanel != null) _sidePanel.Visible = open;
            _btnSelRows.Visible = open;

            int filtersH = _selRowsOpen ? 150 : 92;
            _filterPanel.Height = filtersH;

            int w = _topInner.ClientSize.Width;
            bool beside = open && w - TopFiltersW >= TopStatsMinW;
            int x = beside ? TopFiltersW : 0;
            int y = !open ? 6 : (beside ? 2 : filtersH);
            int statsH = 0;
            if (_stats != null)
            {
                int sw = Math.Max(100, w - x);
                if (_stats.Width != sw) _stats.Width = sw;          // le bilan refait ses lignes
                statsH = open ? _stats.Height : 26;                 // masqué : seulement le titre
                _statsHost.SetBounds(x, y, sw, statsH);
            }

            int height = 76;                // masqué : les boutons "droite" et "haut" restent l'un sous l'autre
            if (open) height = Math.Max(TopRightColH, beside ? Math.Max(filtersH, y + statsH) : filtersH + statsH);
            if (_topBarOuter.Height != height) _topBarOuter.Height = height;

            _inTopLayout = false;
        }

        // ------------------------------------------------------------------
        //  Libellé des vols
        // ------------------------------------------------------------------

        private void UpdateLabelRadios()
        {
            _rbPackFirst.Checked = Map_FlightLabel.PackFirst;
            _rbTypeFirst.Checked = !Map_FlightLabel.PackFirst;
        }

        // Remplit la liste des vols d'une ligne (0 = avions, 1 = hélicoptères, 2 = tireurs au sol)
        private void FillFlightCombo(int k)
        {
            ComboBox cb = _fCombo[k];
            cb.Items.Clear();
            cb.Items.Add(new FlightItem("", RowAllFlights[k]));

            IEnumerable<KeyValuePair<string, string>> src = k == 2 ? _gndSide.AsEnumerable() : _flightSide.Where(kv => KindOf(kv.Key) == k);
            var list = src.Where(kv => _selSide == "" || kv.Value == _selSide)
                .Select(kv => new { Name = kv.Key, Side = kv.Value, Types = TypesOfFlight(kv.Key) }).ToList();

            if (k == 2)         // sol : inchangé
            {
                foreach (var f in list.OrderBy(q => NatKey(q.Name), StringComparer.Ordinal))
                    cb.Items.Add(new FlightItem(f.Name, f.Name + (f.Types != "" ? "   (" + f.Types + ")" : "")));
                return;
            }

            // Camp en tête : celui des joueurs (sans joueur, ou joueurs des deux côtés : les bleus)
            var playerSides = new HashSet<string>();
            foreach (string flight in _flightPlayers.Keys)
            {
                string side;
                if (_flightSide.TryGetValue(flight, out side)) playerSides.Add(side);
            }
            bool redFirst = playerSides.Contains("red") && !playerSides.Contains("blue");

            foreach (var f in list.OrderBy(q => Map_FlightLabel.SortKey(q.Name, q.Types, q.Side == "red", redFirst), StringComparer.OrdinalIgnoreCase))
            {
                List<string> players;
                string text = Map_FlightLabel.Text(f.Name, f.Types) + (_flightPlayers.TryGetValue(f.Name, out players) ? "   [" + string.Join(", ", players) + "]" : "");
                cb.Items.Add(new FlightItem(f.Name, text));
            }
        }

        // Le choix du libellé a changé : les listes sont refaites, le vol et l'avion choisis le restent
        private void EventLabelChanged(object sender, EventArgs e)
        {
            UpdateLabelRadios();
            if (_fCombo[0].Items.Count == 0) return;

            for (int k = 0; k < 2; k++)
            {
                var chosen = _fCombo[k].SelectedItem as FlightItem;
                string key = chosen == null ? "" : chosen.Key;
                FillFlightCombo(k);

                int sel = 0;
                for (int i = 1; i < _fCombo[k].Items.Count; i++)
                    if (((FlightItem)_fCombo[k].Items[i]).Key == key) { sel = i; break; }
                _fCombo[k].SelectedIndex = sel;
            }
        }
    }

    // Bouton qui montre / cache la barre du haut : même dessin que les boutons de colonne, avec la bande en haut
    internal class Map_UI_TopToggle : Map_UI_SideToggle
    {
        public Map_UI_TopToggle() : base(true) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : SystemColors.Control);

            Color body = Checked ? Color.FromArgb(40, 110, 200) : Color.FromArgb(160, 163, 172);
            var r = new RectangleF(4.5f, 8.5f, Width - 10f, Height - 17f);
            float h = r.Height * 0.38f;

            if (Checked) using (var br = new SolidBrush(body)) g.FillRectangle(br, r.X, r.Y, r.Width, h);
            using (var pen = new Pen(body, 1.8f)) g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
            using (var pen = new Pen(body, 1.2f)) g.DrawLine(pen, r.X, r.Y + h, r.Right, r.Y + h);
        }
    }
}
