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
    // Carte des événements du debrief : construction de la fenêtre (barres, colonne d'outils, panneau de droite, barre de temps)
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Interface
        // ------------------------------------------------------------------

        private void BuildUi()
        {
            StartPosition = FormStartPosition.CenterParent;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            Size = new Size((int)(area.Width * 0.9), (int)(area.Height * 0.9));
            MinimumSize = new Size(1000, 600);
            Text = "MAP Debriefing - " + _campaign;

            _tip = new ToolTip { AutoPopDelay = 25000, InitialDelay = 250, ReshowDelay = 100, ShowAlways = true };
            _hoverTip = new ToolTip { InitialDelay = 0, ReshowDelay = 0, ShowAlways = true };
            Action<Control, string, string> hint = (c, title, text) => _tip.SetToolTip(c, title.ToUpper() + "\n" + text);

            // --- Carte ---
            _view = new Map_UI_View { Dock = DockStyle.Fill, ShowSilhouettes = false };
            _view.OverlayPaint += PaintEvents;
            _view.MouseDown += (s, e) => { _downPt = e.Location; };
            _view.MouseUp += (s, e) =>
            {
                bool still = Math.Abs(e.X - _downPt.X) <= 4 && Math.Abs(e.Y - _downPt.Y) <= 4;
                if (e.Button == MouseButtons.Left && !_view.RulerEnabled && still)
                    MapClicked(e.Location);
                else if (e.Button == MouseButtons.Right && !_view.RulerEnabled && still)
                {
                    string rf = FlightAt(e.Location);          // clic droit sur un tracé / un plan de vol : ce vol sort de la sélection
                    if (rf != "") RemoveFlight(rf);
                }
            };
            _view.MouseMove += (s, e) => { if (e.Button == MouseButtons.None) HoverAt(e.Location); };

            _view.MouseLeave += (s, e) => { _hoverKey = ""; _hoverTip.Hide(_view); };

            // Clic gauche + clic droit maintenus sur la carte, puis glisser à gauche / à droite : le temps recule / avance (voir Map_Events_Form.Tracks.cs)
            _view.TimeScrub = true;
            _view.ScrubStart += OnScrubStart;
            _view.ScrubMove += OnScrubMove;
            _view.ScrubEnd += OnScrubEnd;

            // --- Panneau de droite : liste des événements, puis ceux sans position, puis la fiche ---
            var right = new Panel { Dock = DockStyle.Right, Width = 500, Padding = new Padding(6) };

            _lblList = new Label { Dock = DockStyle.Top, Height = 22, Font = new Font("Segoe UI", 9f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Text = "Events" };
            _list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, HideSelection = false, MultiSelect = false };
            _list.Columns.Add("Time", 55);
            _list.Columns.Add("Event", 125);
            _list.Columns.Add("Name", 180);
            _list.Columns.Add("Type", 120);
            _list.SelectedIndexChanged += (s, e) =>
            {
                if (_syncSel || _list.SelectedItems.Count == 0) return;
                SelectEvent(_list.SelectedItems[0].Tag as Map_Event, true, true);       // clic dans la liste : on centre seulement, la sélection du haut ne bouge pas
            };
            hint(_list, "Events", "The events that pass the filters and have a position on the map. Click one: the map centers on it and the details are shown below.");

            var noPosPanel = new Panel { Dock = DockStyle.Bottom, Height = 150 };
            _lblNoPos = new Label { Dock = DockStyle.Top, Height = 22, Font = new Font("Segoe UI", 9f, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Text = "Position unknown" };
            _listNoPos = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, GridLines = true, HideSelection = false, MultiSelect = false };
            _listNoPos.Columns.Add("Time", 60);
            _listNoPos.Columns.Add("Aircraft", 190);
            _listNoPos.Columns.Add("Cause", 130);
            _listNoPos.SelectedIndexChanged += (s, e) =>
            {
                if (_syncSel || _listNoPos.SelectedItems.Count == 0) return;
                SelectEvent(_listNoPos.SelectedItems[0].Tag as Map_Event, false, true);
            };
            hint(_listNoPos, "Position unknown", "Aircraft lost with no position in the mission log: no ejection, no parachute seen. They can not be put on the map (nothing is invented). When the in-game tracker records the position of a kill, they will move to the map.");
            noPosPanel.Controls.Add(_listNoPos);
            noPosPanel.Controls.Add(_lblNoPos);

            _details = new TextBox { Dock = DockStyle.Bottom, Height = 190, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 9f), BackColor = Color.FromArgb(250, 251, 253) };
            hint(_details, "Details", "All the fields of the selected event (copyable).");

            // Ordre d'ajout : Fill, puis Bottom, puis Top (le dernier ajouté prend sa place en premier)
            // Bas du panneau : la grosse icône de l'événement choisi (à gauche), puis ses détails
            var detailsHost = new Panel { Dock = DockStyle.Bottom, Height = 190 };
            _details.Dock = DockStyle.Fill;
            _iconBox = new BufferedPanel { Dock = DockStyle.Left, Width = 104, BackColor = Color.FromArgb(246, 247, 249) };
            _iconBox.Paint += PaintSelectedIcon;
            hint(_iconBox, "Selected event", "The icon of the selected event, big, with its type and time.");
            detailsHost.Controls.Add(_details);
            detailsHost.Controls.Add(_iconBox);

            right.Controls.Add(_list);
            right.Controls.Add(noPosPanel);
            right.Controls.Add(detailsHost);
            right.Controls.Add(_lblList);

            // --- Bande de gauche : un bouton par famille d'icônes, puis plans de vol, fond, règle, cadrage ---
            var strip = new Panel { Dock = DockStyle.Left, Width = 38 + SystemInformation.VerticalScrollBarWidth, BackColor = Color.FromArgb(243, 243, 243), AutoScroll = true };      // ascenseur vertical : trop de boutons pour un petit écran
            int sy = 6;
            Func<int> nextY = () => { int r = sy; sy += 38; return r; };
            // Parties "carte" en haut (règle, cadrage, calques, noms, taille des icônes), puis les familles d'événements : même logique que les autres cartes
            _chkRuler = MakeToggle("⟷", nextY());
            _chkRuler.CheckedChanged += (s, e) => _view.RulerEnabled = _chkRuler.Checked;
            hint(_chkRuler, "Ruler", "Distance between two points: click A, move, click B. Right-click or Esc = clear. Untick to go back to normal clicks.");
            strip.Controls.Add(_chkRuler);

            var btnFit = MakeToolButton("⛶", nextY());
            btnFit.Click += (s, e) => FitShown();
            hint(btnFit, "Fit", "Zoom on the events that are shown now (all of them if none is shown).");
            strip.Controls.Add(btnFit);

            sy += 16;

            _chkBorders = MakeToggle("⬚", nextY());
            _chkBorders.Checked = true;
            _chkBorders.CheckedChanged += (s, e) => _view.SetDrawingsVisible("mission", _chkBorders.Checked);
            hint(_chkBorders, "Borders and drawings", "Drawings of the mission that was played (borders, zones, markers), read from its .miz file.");
            strip.Controls.Add(_chkBorders);

            _chkSam = MakeToggle("◎", nextY());
            _chkSam.Checked = true;
            _chkSam.CheckedChanged += (s, e) => _view.SetDrawingsVisible("threats", _chkSam.Checked);
            hint(_chkSam, "SAM threats", "Range circle of each surface-to-air site of the mission (blue or red = side of the site). One circle per group, around the launcher with the longest range. Ranges are the same as the mission map.");
            strip.Controls.Add(_chkSam);

            _chkAaa = MakeToggle("✹", nextY());
            _chkAaa.Checked = true;
            _chkAaa.CheckedChanged += (s, e) => _view.SetDrawingsVisible("aaa", _chkAaa.Checked);
            hint(_chkAaa, "AAA zones", "Zones AAA_ZONE_BLUE_* / AAA_ZONE_RED_* of the in-game script AAA_Barrage. Zones that overlap are drawn as ONE area to avoid, with a common outline. The colour is the side that DEFENDS the zone: it fires at the opposite side. A zone does nothing if the campaign has no AAA preset for its side.");
            strip.Controls.Add(_chkAaa);

            _chkRunways = MakeToggle("═", nextY());
            _chkRunways.Checked = true;
            _chkRunways.CheckedChanged += (s, e) => _view.ShowRunways = _chkRunways.Checked;
            hint(_chkRunways, "Runways", "Show or hide the runways of the airbases. Hidden: each base is a small dot with its name (the alias of Init\\various_table.lua if there is one).");
            strip.Controls.Add(_chkRunways);

            // Plans de vol : cachés à l'ouverture (RebuildPlans lit la case pour régler la vue)
            _chkPlans = MakeToggle("➤", nextY());
            _chkPlans.Checked = false;
            _chkPlans.CheckedChanged += (s, e) => _view.SetDrawingsVisible("ships", _chkPlans.Checked);
            hint(_chkPlans, "Flight plans", "Show or hide the flight plans in the background (faint). The flights of the filter (side, flight) are drawn stronger. Read from the mission file of this debriefing.");
            strip.Controls.Add(_chkPlans);

            _chkTracks = MakeToggle("∿", nextY());
            _chkTracks.Checked = true;
            _chkTracks.Enabled = _tracks.Count > 0;
            _chkTracks.CheckedChanged += (s, e) => _view.Invalidate();
            hint(_chkTracks, "Player tracks", "The real track flown by each player (a point every few seconds, from the file DebriefTracks <n>.txt written in game). Light blue = blue side, pink = red side. With a flight or an aircraft chosen, its track is drawn stronger with a mark every 5 minutes; the others are faint. Hover the line for time, altitude and speed. Greyed out = no track file for this mission.");
            strip.Controls.Add(_chkTracks);

            sy += 16;

            // Noms sur la carte : cachés à l'ouverture. La case est réglée avant son abonnement : la vue est donc réglée ici aussi.
            _chkLabels = MakeToggle("Tt", nextY());
            _chkLabels.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            _chkLabels.Checked = false;
            _view.ShowLabels = false;
            _chkLabels.CheckedChanged += (s, e) => _view.ShowLabels = _chkLabels.Checked;
            hint(_chkLabels, "Labels", "Show or hide ALL the names written on the map: bases, victory and track labels, ground killers, drawings. Untick for a clean map (the list on the right keeps the names).");
            strip.Controls.Add(_chkLabels);

            var chkUtm = MakeToggle("\U0001F310", nextY());
            chkUtm.CheckedChanged += (s, e) => _view.ShowUtm = chkUtm.Checked;
            hint(chkUtm, "UTM grid", "Show the UTM grid like the DCS mission editor: lines every 1, 10 or 100 km depending on the zoom, numbers in km, UTM zone and latitude band at the bottom left. The dashed blue line is the border between two UTM zones.");
            strip.Controls.Add(chkUtm);

            _chkSpread = MakeToggle("\u2735", nextY());
            _chkSpread.Checked = true;
            _chkSpread.CheckedChanged += (s, e) => _view.Invalidate();
            hint(_chkSpread, "Spread icons", "When icons are on top of each other, move them apart so none touches another. A dotted line goes from the real place of the event (small dot) to its icon. Zoomed out, only the pile of the event you clicked is spread; zoomed in, all piles are spread. Untick to see every icon exactly where it happened.");
            strip.Controls.Add(_chkSpread);

            var btnIconSmall = MakeToolButton("⇙", nextY());
            btnIconSmall.Click += (s, e) => ChangeIconSize(0.8f);
            hint(btnIconSmall, "Smaller icons", "Make all the icons of the events smaller (each click = 20 % less). They still grow a little when you zoom in.");
            strip.Controls.Add(btnIconSmall);

            var btnIconBig = MakeToolButton("⇗", nextY());
            btnIconBig.Click += (s, e) => ChangeIconSize(1.25f);
            hint(btnIconBig, "Bigger icons", "Make all the icons of the events bigger (each click = 25 % more).");
            strip.Controls.Add(btnIconBig);

            sy += 16;

            AddKindToggle(strip, hint, nextY(), "air", "✈", "Aircraft lost", "Planes and helicopters lost: silhouette with a cross, blue or red = side of the lost aircraft. A PALE icon is an approximate position (where the crew landed, or the start position of the aircraft). Aircraft with no position at all are in the list 'Position unknown'.");
            AddKindToggle(strip, hint, nextY(), "ground", "■", "Vehicles destroyed", "Ground vehicles destroyed: tank, truck, infantry, SAM, gun or radar icon (chosen from the unit type), with a cross.");
            AddKindToggle(strip, hint, nextY(), "ship", "⚓", "Ships destroyed", "Ships destroyed: ship icon with a cross.");
            AddKindToggle(strip, hint, nextY(), "static", "◆", "Static objects destroyed", "Static objects destroyed (parked aircraft, crates, barrels, sandbags, buildings, trucks...): the icon follows the object type, with a cross.");
            AddKindToggle(strip, hint, nextY(), "scenery", "⌂", "Scenery destroyed", "Scenery objects destroyed: building, bridge, railway station, ship, tree... chosen from the object name. Many objects close together are grouped in a circle with their number: click it to zoom in.");
            AddKindToggle(strip, hint, nextY(), "crew", "☂", "Crew", "Parachute = ejection point. Pilot standing (same icon as the briefing map, colour of his side) = pilot of this mission waiting for rescue (SAR / CSAR). Black head with a red cross = pilot killed.");
            AddKindToggle(strip, hint, nextY(), "rescue", "✚", "Rescues (SAR / CSAR)", "Green cross = a helicopter picked up a pilot. The icon is where the pilot was waiting. Click it to see the helicopter and the rescued pilot.");
            AddKindToggle(strip, hint, nextY(), "landing", "H", "Helicopter and transport landings", "A helicopter (or a Transport / airlift flight) landed somewhere that is NOT its own base: H in a square. One point per flight and per place. The details tell the place.");
            AddKindToggle(strip, hint, nextY(), "damage", "⚠", "Aircraft damaged", "Aircraft that were hit but NOT lost: aircraft icon with an orange warning sign, at the point where the worst hit happened. The details tell the life left and who hit it.");
            AddKindToggle(strip, hint, nextY(), "oldsar", "⟲", "Pilots from earlier missions", "Pilots still waiting for rescue from PREVIOUS missions (same standing pilot, paler). Their name tells the mission number.");
            AddKindToggle(strip, hint, nextY(), "bomb", "●", "Bomb impacts", "Bomb impacts (red crater). Many impacts close together are grouped in a circle with their number: click it to zoom in.");

            sy += 16;


            _chkTObj = MakeToggle("▣", nextY());
            _chkTObj.Checked = true;
            _chkTObj.Enabled = false;          // activé quand il y a des éléments de cibles (cibles des packages, bâtiments près des bombes)
            _chkTObj.CheckedChanged += (s, e) => _view.Invalidate();
            hint(_chkTObj, "Target objects", "Show or hide the elements of the targets: all the elements of the target of each package (from the Air Tasking Order of the briefing), and the buildings of the target list near the bomb impacts. Empty icon with a green check = intact. With Time on, an element is intact from the start of the mission and turns into the destroyed icon (orange disc and big cross) at the time it was destroyed. Grey = already destroyed before this mission. Small square when zoomed out.");
            strip.Controls.Add(_chkTObj);

            // La molette fait défiler la bande aussi quand la souris est sur un bouton
            MouseEventHandler wheel = (s, e) => strip.AutoScrollPosition = new Point(0, -strip.AutoScrollPosition.Y - e.Delta / 2);
            strip.MouseWheel += wheel;
            foreach (Control c in strip.Controls) c.MouseWheel += wheel;

            // --- Barre du haut : filtres ---
            Panel topBar = BuildTopBar(strip, right, hint);

            // --- Ligne d'état ---
            _lblStatus = new Label { Dock = DockStyle.Bottom, Height = 26, Padding = new Padding(8, 5, 8, 0) };

            // --- Barre de temps : lecteur, curseur sur la durée des traces, longueur de la traîne ---
            _timePanel = new Panel { Dock = DockStyle.Bottom, Height = 38, BackColor = Color.FromArgb(243, 243, 243) };
            _chkTime = new CheckBox { Text = "Time", Location = new Point(10, 10), AutoSize = true, Enabled = false };
            _chkTime.CheckedChanged += (s, e) =>
            {
                _barTime.Enabled = _chkTime.Checked; _barTrail.Enabled = _chkTime.Checked;
                if (!_chkTime.Checked) StopPlay();
                _view.Invalidate();
            };
            hint(_chkTime, "Time", "Off = the whole tracks and all the events. On = the map shows the situation at the time of the cursor: each track shows only its last part, and each icon appears at the time of its event. On the map, hold the left AND right mouse buttons and move left / right to change the time.");

            _btnSlow = new Button { Text = "\u25C0\u25C0", Location = new Point(70, 6), Size = new Size(34, 26), FlatStyle = FlatStyle.System };
            _btnPlay = new Button { Text = "\u25B6", Location = new Point(106, 6), Size = new Size(38, 26), FlatStyle = FlatStyle.System, Enabled = false };
            _btnFast = new Button { Text = "\u25B6\u25B6", Location = new Point(146, 6), Size = new Size(34, 26), FlatStyle = FlatStyle.System };
            _lblSpeed = new Label { Location = new Point(184, 11), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Text = "x2" };
            _btnSlow.Click += (s, e) => { if (_speedIdx > 0) _speedIdx--; _lblSpeed.Text = "x" + PlaySpeeds[_speedIdx]; };
            _btnFast.Click += (s, e) => { if (_speedIdx < PlaySpeeds.Length - 1) _speedIdx++; _lblSpeed.Text = "x" + PlaySpeeds[_speedIdx]; };
            _btnPlay.Click += (s, e) => { if (_playTimer.Enabled) StopPlay(); else StartPlay(); };
            hint(_btnSlow, "Slower", "Slow the time down (x500, x200 ... x1).");
            hint(_btnFast, "Faster", "Speed the time up (x1 ... x500).");
            hint(_btnPlay, "Play / pause", "Plays the mission time from the cursor. Starts again from the beginning when the cursor is at the end.");
            _playTimer = new Timer { Interval = 20 };
            _playTimer.Tick += (s, e) => PlayTick();

            _barTime = new FineTrackBar { Location = new Point(232, 3), Width = 360, Height = 32, TickStyle = TickStyle.None, Enabled = false, SmallChange = 2, LargeChange = 60 };      // glissé en vernier (voir FineTrackBar)
            _barTime.ValueChanged += (s, e) => { if (!_syncBar) SetTime(_barTime.Value); };
            hint(_barTime, "Time cursor", "Drag the cursor: slow near the point where you clicked (1 second per pixel), faster when you go further. Mouse wheel: 5 seconds (CTRL: 30 seconds). Arrow keys: 2 seconds. On the map: hold the left AND the right mouse buttons, then move left or right to go back or forward in time; the further you move, the faster it goes.");
            _lblTime = new Label { Location = new Point(600, 11), AutoSize = true, Font = new Font("Segoe UI", 9f, FontStyle.Bold), Text = "T+0:00" };
            var lblTrailCap = new Label { Text = "Trail:", Location = new Point(680, 11), AutoSize = true };
            _barTrail = new TrackBar { Location = new Point(720, 3), Width = 130, Height = 32, TickStyle = TickStyle.None, Enabled = false, Minimum = 1, Maximum = 41, Value = 10, SmallChange = 1, LargeChange = 4 };
            _lblTrail = new Label { Location = new Point(856, 11), AutoSize = true, Text = "5:00" };
            _chkFollow = new CheckBox { Text = "Follow", Location = new Point(905, 10), AutoSize = true };
            _chkFollow.CheckedChanged += (s, e) => { UpdatePlayCache(); if (_chkFollow.Checked) FollowSelected(); };
            hint(_chkFollow, "Follow", "The map follows the chosen aircraft (choose a flight or an aircraft first): the aircraft stays in the middle and the map moves. Uncheck it to move the map yourself.");
            _barTrail.ValueChanged += (s, e) =>
            {
                double sec = TrailSeconds();
                _lblTrail.Text = sec <= 0 ? "All" : FmtT(sec).Replace("T+", "");
                if (_chkTime.Checked) _view.Invalidate();
            };
            _barTrail.Value = 31;          // traîne aux 3/4 du curseur à l'ouverture (1 à 41) ; posée après l'abonnement : le texte de la durée suit
            hint(_barTrail, "Trail length", "How long the track stays visible behind the aircraft: from 30 seconds to 20 minutes, or All (the whole track before the cursor).");
            _timePanel.Controls.Add(_chkTime);
            _timePanel.Controls.Add(_btnSlow);
            _timePanel.Controls.Add(_btnPlay);
            _timePanel.Controls.Add(_btnFast);
            _timePanel.Controls.Add(_lblSpeed);
            _timePanel.Controls.Add(_barTime);
            _timePanel.Controls.Add(_lblTime);
            _timePanel.Controls.Add(lblTrailCap);
            _timePanel.Controls.Add(_barTrail);
            _timePanel.Controls.Add(_lblTrail);
            _timePanel.Controls.Add(_chkFollow);

            Controls.Add(_view);
            _splitRight = new Splitter { Dock = DockStyle.Right, Width = 6, MinSize = 250, MinExtra = 300 };
            Controls.Add(_splitRight);
            Controls.Add(right);
            Controls.Add(strip);

            // Ligne de bilan, sous la barre des filtres : ce que le vol / l'avion choisi a détruit, perdu, etc.
            _stats = new BufferedPanel { Dock = DockStyle.Top, Height = 56, BackColor = Color.FromArgb(252, 252, 253) };
            _stats.Paint += PaintStats;
            _stats.Resize += (s, e) => { if (_stats.ClientSize.Width != _statsLayoutW) LayoutStats(); };
            hint(_stats, "Summary", "What the chosen side / flight / aircraft did and suffered in this mission. A whole flight = the sum of all its aircraft; one aircraft chosen = that aircraft only. Grey = zero. Destroyed = what it shot down or destroyed (friendly fire is counted apart).");
            AttachStats();      // le bilan va dans la barre du haut
            Controls.Add(topBar);
            Controls.Add(_timePanel);
            Controls.Add(_lblStatus);

            BuildBriefing();

            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) _view.ClearRuler(); };
        }

        private void AddKindToggle(Panel strip, Action<Control, string, string> hint, int y, string group, string glyph, string title, string text)
        {
            CheckBox chk = MakeToggle(glyph, y);
            chk.Checked = true;
            chk.CheckedChanged += (s, e) => { _groupOn[group] = chk.Checked; ApplyFilters(); };
            hint(chk, title, text);
            strip.Controls.Add(chk);
        }

        private void ChangeIconSize(float factor)
        {
            _iconMul = Math.Max(0.4f, Math.Min(3f, _iconMul * factor));
            _lblStatus.Text = "Icon size: " + Math.Round(_iconMul * 100) + " %";
            _view.Invalidate();
        }

        // Les symboles de la police se posent un peu bas dans le bouton : on les dessine nous-mêmes, remontés de 2 pixels
        private static void DrawGlyph(Control c, PaintEventArgs e, string symbol)
        {
            var rect = new Rectangle(0, -2, c.Width, c.Height);
            Color color = c.Enabled ? c.ForeColor : SystemColors.GrayText;
            TextRenderer.DrawText(e.Graphics, symbol, c.Font, rect, color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.NoClipping | TextFormatFlags.SingleLine);
        }

        private static CheckBox MakeToggle(string symbol, int y)
        {
            var chk = new CheckBox
            {
                Text = "",
                Appearance = Appearance.Button,
                Font = new Font("Segoe UI Symbol", 15f),
                Location = new Point(3, y),
                Size = new Size(32, 32),
                FlatStyle = FlatStyle.Flat,
                TabStop = false
            };
            chk.Paint += (s, e) => DrawGlyph(chk, e, symbol);
            chk.FlatAppearance.BorderColor = Color.Silver;
            chk.FlatAppearance.CheckedBackColor = Color.Gold;
            return chk;
        }

        private static Button MakeToolButton(string symbol, int y)
        {
            var b = new Button
            {
                Text = "",
                Font = new Font("Segoe UI Symbol", 15f),
                Location = new Point(3, y),
                Size = new Size(32, 32),
                FlatStyle = FlatStyle.Flat,
                TabStop = false
            };
            b.Paint += (s, e) => DrawGlyph(b, e, symbol);
            b.FlatAppearance.BorderColor = Color.Silver;
            return b;
        }
    }
}
