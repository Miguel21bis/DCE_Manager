using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using DCE_Manager.Utils;
using DCE_Manager.Parameters;

namespace DCE_Manager.UserControls
{
    // Onglet "About" : un bandeau en haut (logo, version), un menu à gauche, et UNE rubrique à la fois sur toute la hauteur :
    //  - Changelog    : 2 boutons DCE_Manager / ScriptsMod, un seul changelog affiché, en pleine largeur
    //  - Contributors : les cartes des contributeurs (contributors.txt)
    //  - Credits      : les services web utilisés par les cartes + la barre Icons8 / Veronoy de Main_Form (posée par AddCredits)
    //
    // - contributors.txt et changelog_dcemanager.txt sont embarqués dans le projet
    //   (Data\About\, copiés dans le dossier de sortie) : ils décrivent DCE_Manager lui-même.
    // - le changelog ScriptsMod, lui, est lu directement depuis l'installation DCS du joueur
    //   (Mods\tech\DCE\ScriptsMod.NG\UTIL_Changelog.lua).
    // - la rubrique Credits liste les services web interrogés (tuiles de carte, relief, pistes) : crédits à garder
    //   en phase avec Map_Web.cs (styles de carte) et Wargame_Engine_Relief.cs.
    //
    // VERSION DE CE FICHIER : v2.0 (v1.1 = tout empilé sur une seule page)
    // Règle à retenir (bug de la v1.0) : toujours ajouter le Dock=Fill AVANT les Dock=Top/Bottom/Left/Right du même parent.
    public class ucAbout : UserControl
    {
        private const string FileVersion = "ucAbout.cs v2.0";

        // Couleurs du thème (les mêmes qu'avant : bleu DCE_Manager, violet ScriptsMod, vert des sources)
        private static readonly Color ColMenuBack = Color.White;
        private static readonly Color ColMenuHover = Color.FromArgb(240, 244, 252);
        private static readonly Color ColMenuSel = Color.FromArgb(228, 236, 252);

        private FlowLayoutPanel flowLayoutPanelContributors;
        private ChangelogPanel changelogPanelDceManager;
        private ChangelogPanel changelogPanelScriptsMod;
        private Button buttonLogDce, buttonLogScriptsMod;
        private Panel creditsHost;                      // contenu de la rubrique Credits (reçoit la barre Icons8 / Veronoy)

        private readonly List<Button> menuButtons = new List<Button>();
        private Button menuCurrent;
        private readonly Font fontMenu, fontMenuSel;
        private readonly ToolTip tip = new ToolTip { AutoPopDelay = 15000, InitialDelay = 300, ReshowDelay = 100 };

        private readonly string dataFolder;

        private class SectionParts
        {
            public Panel Outer;
            public Panel ContentHost;
        }

        public ucAbout()
        {
            //FormUtils.LogRegister("[ucAbout] ctor START - " + FileVersion + "\r\n");

            dataFolder = Path.Combine(Application.StartupPath, "Data", "About");
            fontMenu = new Font(this.Font.FontFamily, 9.75f, FontStyle.Regular);
            fontMenuSel = new Font(this.Font.FontFamily, 9.75f, FontStyle.Bold);

            this.Dock = DockStyle.Fill;

            // --- Bandeau du haut ---
            Panel header = BuildHeader();

            // --- Les 3 rubriques (une seule visible à la fois) ---
            var content = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            Panel pageChangelog = BuildChangelogPage();
            Panel pageContributors = BuildContributorsPage();
            Panel pageCredits = BuildCreditsPage();
            content.Controls.Add(pageChangelog);
            content.Controls.Add(pageContributors);
            content.Controls.Add(pageCredits);

            // --- Menu de gauche ---
            var menu = new Panel { Dock = DockStyle.Left, Width = 175, BackColor = ColMenuBack, Padding = new Padding(0, 8, 0, 0) };
            var menuLine = new Panel { Dock = DockStyle.Left, Width = 1, BackColor = Color.Silver };

            Button menuChangelog = MakeMenuButton("Changelog", "icons8-vue-de-gauche-48.png", Color.RoyalBlue, pageChangelog,
                "What changed in each version of DCE_Manager and ScriptsMod.");
            Button menuContributors = MakeMenuButton("Contributors", "icons8-conference-50.png", Color.RoyalBlue, pageContributors,
                "The people who make DCE possible.");
            Button menuCredits = MakeMenuButton("Credits", "", Color.SeaGreen, pageCredits,
                "Web services used by the maps and the wargame, icons and logo.");

            // Dock=Top : le dernier ajouté se place le plus haut -> on ajoute dans l'ordre inverse
            menu.Controls.Add(menuCredits);
            menu.Controls.Add(menuContributors);
            menu.Controls.Add(menuChangelog);

            // Ordre d'ajout : le Fill d'abord, puis les Left, puis le Top (le bandeau prend toute la largeur)
            this.Controls.Add(content);
            this.Controls.Add(menuLine);
            this.Controls.Add(menu);
            this.Controls.Add(header);

            LoadAllData();
            ShowPage(menuChangelog);        // le changelog est la rubrique la plus utile : ouverte au départ

            //FormUtils.LogRegister("[ucAbout] ctor END - " + FileVersion + "\r\n");
        }

        // Appelée par Main_Form : la barre "Icons by Icons8 | Logo by Veronoy" (Designer de Main_Form, avec ses liens) va en bas de la rubrique Credits
        public void AddCredits(Panel creditsBar)
        {
            if (creditsBar == null || creditsHost == null) return;
            creditsBar.Dock = DockStyle.Bottom;
            creditsHost.Controls.Add(creditsBar);       // ajouté après le texte (Fill) : se cale en bas

            // Les positions du Designer sont fixes (barre de 760 px) : on recentre les 2 blocs (Icons by / Logo by) sur la largeur réelle
            Action center = () =>
            {
                int w = creditsBar.ClientSize.Width;
                int half = w / 2;

                // bloc gauche : image + "Icons by" + lien, centré dans la moitié gauche
                Control[] left = new Control[] { creditsBar.Controls["pictureBox_Paysage"], creditsBar.Controls["label_icons_by"], creditsBar.Controls["linkLabel_Icons8"] };
                // bloc droit : QR + "Logo by" + lien, centré dans la moitié droite
                Control[] right = new Control[] { creditsBar.Controls["pic_qrCodeScan"], creditsBar.Controls["label_logo_by"], creditsBar.Controls["linkLabel_Logo"] };

                CenterBlock(left, 0, half);
                CenterBlock(right, half, w);

                Control sep = creditsBar.Controls["panel1"];
                if (sep != null) sep.Left = half - sep.Width / 2;
            };
            creditsBar.Resize += (s, e) => center();
            center();
        }

        // Décale un groupe de contrôles (même ligne) pour qu'il soit centré entre x1 et x2, sans changer l'espace entre eux
        private static void CenterBlock(Control[] items, int x1, int x2)
        {
            int min = int.MaxValue, max = int.MinValue;
            foreach (Control c in items)
            {
                if (c == null) return;
                if (c.Left < min) min = c.Left;
                if (c.Right > max) max = c.Right;
            }
            int shift = x1 + ((x2 - x1) - (max - min)) / 2 - min;
            foreach (Control c in items) c.Left += shift;
        }

        // ------------------------------------------------------------------
        //  Bandeau du haut : logo, nom, version
        // ------------------------------------------------------------------

        private Panel BuildHeader()
        {
            var header = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Color.White };

            var line = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Color.Silver };
            header.Controls.Add(line);

            var logo = new PictureBox { Left = 14, Top = 8, Width = 48, Height = 48, SizeMode = PictureBoxSizeMode.Zoom };
            try { logo.Image = global::DCE_Manager.Properties.Resources.DCE_logo; }
            catch { /* ressource absente : pas de logo, le reste s'affiche */ }
            header.Controls.Add(logo);

            var title = new Label
            {
                Text = "DCE_Manager",
                Font = new Font(this.Font.FontFamily, 14f, FontStyle.Bold),
                AutoSize = true,
                Left = 72,
                Top = 8
            };
            header.Controls.Add(title);

            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            var sub = new Label
            {
                Text = "Version " + v.Major + "." + v.Minor + "." + v.Build + "     -     Validated by GC-22",
                ForeColor = Color.DimGray,
                AutoSize = true,
                Left = 74,
                Top = 38
            };
            header.Controls.Add(sub);

            return header;
        }

        // ------------------------------------------------------------------
        //  Menu de gauche
        // ------------------------------------------------------------------

        private Button MakeMenuButton(string text, string iconFileName, Color accent, Panel page, string tooltip)
        {
            var b = new Button
            {
                Text = "  " + text,
                Dock = DockStyle.Top,
                Height = 42,
                FlatStyle = FlatStyle.Flat,
                BackColor = ColMenuBack,
                Font = fontMenu,
                TextAlign = ContentAlignment.MiddleLeft,
                ImageAlign = ContentAlignment.MiddleLeft,
                TextImageRelation = TextImageRelation.ImageBeforeText,
                Padding = new Padding(14, 0, 0, 0),
                Cursor = Cursors.Hand,
                TabStop = false,
                Tag = page
            };
            b.FlatAppearance.BorderSize = 0;
            b.FlatAppearance.MouseOverBackColor = ColMenuHover;
            b.FlatAppearance.MouseDownBackColor = ColMenuSel;

            Image icon = LoadIconOrFallback(iconFileName, accent);
            b.Image = new Bitmap(icon, 22, 22);

            // Rubrique ouverte : petite barre de couleur sur le bord gauche (comme les menus de réglages Windows)
            b.Paint += (s, e) =>
            {
                if (b != menuCurrent) return;
                using (var br = new SolidBrush(accent))
                    e.Graphics.FillRectangle(br, 0, 8, 4, b.Height - 16);
            };

            b.Click += (s, e) => ShowPage(b);
            tip.SetToolTip(b, tooltip);
            menuButtons.Add(b);
            return b;
        }

        private void ShowPage(Button selected)
        {
            menuCurrent = selected;
            foreach (Button m in menuButtons)
            {
                bool on = m == selected;
                m.BackColor = on ? ColMenuSel : ColMenuBack;
                m.Font = on ? fontMenuSel : fontMenu;
                ((Panel)m.Tag).Visible = on;
                m.Invalidate();
            }
        }

        // ------------------------------------------------------------------
        //  Les 3 rubriques
        // ------------------------------------------------------------------

        private Panel BuildChangelogPage()
        {
            SectionParts sec = CreateSection("icons8-vue-de-gauche-48.png", Color.RoyalBlue,
                "CHANGELOG", "What changed in each version. Choose the program below.");
            sec.Outer.Dock = DockStyle.Fill;

            // 2 boutons : un seul changelog affiché à la fois, en pleine largeur
            var switchBar = new Panel { Dock = DockStyle.Top, Height = 42 };
            buttonLogDce = MakeSwitchButton("DCE_Manager", 12);
            buttonLogScriptsMod = MakeSwitchButton("ScriptsMod", 192);
            buttonLogDce.Click += (s, e) => ShowChangelog(true);
            buttonLogScriptsMod.Click += (s, e) => ShowChangelog(false);
            tip.SetToolTip(buttonLogDce, "Changelog of DCE_Manager (this program).");
            tip.SetToolTip(buttonLogScriptsMod, "Changelog of ScriptsMod (the mission engine), read from your DCS Saved Games folder.");
            switchBar.Controls.Add(buttonLogDce);
            switchBar.Controls.Add(buttonLogScriptsMod);

            changelogPanelDceManager = new ChangelogPanel();
            changelogPanelDceManager.Dock = DockStyle.Fill;
            changelogPanelDceManager.AccentColor = Color.RoyalBlue;

            changelogPanelScriptsMod = new ChangelogPanel();
            changelogPanelScriptsMod.Dock = DockStyle.Fill;
            changelogPanelScriptsMod.AccentColor = Color.MediumPurple;

            // Fill d'abord, puis le Top
            sec.ContentHost.Controls.Add(changelogPanelDceManager);
            sec.ContentHost.Controls.Add(changelogPanelScriptsMod);
            sec.ContentHost.Controls.Add(switchBar);

            ShowChangelog(true);
            return sec.Outer;
        }

        private Button MakeSwitchButton(string text, int left)
        {
            var b = new Button
            {
                Text = text,
                Left = left,
                Top = 8,
                Width = 172,
                Height = 28,
                FlatStyle = FlatStyle.Flat,
                Cursor = Cursors.Hand,
                TabStop = false
            };
            b.FlatAppearance.BorderSize = 1;
            return b;
        }

        private void ShowChangelog(bool dceManager)
        {
            changelogPanelDceManager.Visible = dceManager;
            changelogPanelScriptsMod.Visible = !dceManager;
            PaintSwitch(buttonLogDce, Color.RoyalBlue, dceManager);
            PaintSwitch(buttonLogScriptsMod, Color.MediumPurple, !dceManager);
        }

        // Bouton choisi = plein (couleur du programme, texte blanc) ; l'autre = blanc, bord et texte de couleur
        private static void PaintSwitch(Button b, Color accent, bool on)
        {
            b.BackColor = on ? accent : Color.White;
            b.ForeColor = on ? Color.White : accent;
            b.FlatAppearance.BorderColor = accent;
            b.FlatAppearance.MouseOverBackColor = on ? accent : Color.FromArgb(245, 245, 250);
        }

        private Panel BuildContributorsPage()
        {
            SectionParts sec = CreateSection("icons8-conference-50.png", Color.RoyalBlue,
                "CONTRIBUTORS", "Thanks to all the contributors who make DCE possible.");
            sec.Outer.Dock = DockStyle.Fill;

            flowLayoutPanelContributors = new FlowLayoutPanel();
            flowLayoutPanelContributors.Dock = DockStyle.Fill;
            flowLayoutPanelContributors.AutoScroll = true;
            flowLayoutPanelContributors.WrapContents = true;
            flowLayoutPanelContributors.FlowDirection = FlowDirection.LeftToRight;
            flowLayoutPanelContributors.Padding = new Padding(6);
            sec.ContentHost.Controls.Add(flowLayoutPanelContributors);

            return sec.Outer;
        }

        private Panel BuildCreditsPage()
        {
            SectionParts sec = CreateSection("", Color.SeaGreen,
                "CREDITS", "Web services used by the maps and by the wargame, icons and logo.");
            sec.Outer.Dock = DockStyle.Fill;

            var lblDataSources = new Label();
            lblDataSources.Dock = DockStyle.Fill;
            lblDataSources.Padding = new Padding(12, 8, 12, 4);
            lblDataSources.Text =
                "Map tiles (Standard):  © OpenStreetMap contributors (ODbL) - openstreetmap.org/copyright\r\n\r\n" +
                "Map tiles (Streets, Topographic, Shaded relief, Satellite):  Tiles © Esri. Data from Esri's licensed suppliers: HERE, Garmin, Vantor (formerly Maxar), Earthstar Geographics, and OpenStreetMap contributors, and the GIS User Community. Tiles are downloaded by each user directly from Esri's servers, under Esri's terms of use, and are not redistributed with this program.\r\n\r\n" +
                "Map tiles (Relief and contour lines):  © OpenStreetMap contributors, SRTM | © OpenTopoMap (CC-BY-SA)\r\n\r\n" +
                "Elevation data (wargame water and slope checks):  Mapzen / Tilezen terrain tiles (SRTM, NASADEM, GMTED, ETOPO1 and others)\r\n\r\n" +
                "Airports and runways (map calibration, runway headings):  OurAirports (public domain) - ourairports.com\r\n\r\n\r\n" +
                "These data come from the real world: they are only used to place missions on the DCS map, never for real navigation.";
            sec.ContentHost.Controls.Add(lblDataSources);

            creditsHost = sec.ContentHost;      // AddCredits y pose la barre Icons8 / Veronoy, en bas
            return sec.Outer;
        }

        // ------------------------------------------------------------------
        //  Cadre commun d'une rubrique : icône + titre + sous-titre, puis le contenu
        // ------------------------------------------------------------------

        private SectionParts CreateSection(string iconFileName, Color accentColor, string title, string subtitle)
        {
            var outer = new Panel();
            outer.BorderStyle = BorderStyle.FixedSingle;
            outer.BackColor = SystemColors.Control;

            var header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 56;

            var iconBox = new PictureBox();
            iconBox.Width = 26;
            iconBox.Height = 26;
            iconBox.Left = 12;
            iconBox.Top = 14;
            iconBox.SizeMode = PictureBoxSizeMode.Zoom;
            iconBox.Image = LoadIconOrFallback(iconFileName, accentColor);
            header.Controls.Add(iconBox);

            var titleLabel = new Label();
            titleLabel.Text = title;
            titleLabel.Font = new Font(this.Font.FontFamily, 10f, FontStyle.Bold);
            titleLabel.AutoSize = true;
            titleLabel.Left = iconBox.Right + 8;
            titleLabel.Top = 10;
            header.Controls.Add(titleLabel);

            var subtitleLabel = new Label();
            subtitleLabel.Text = subtitle;
            subtitleLabel.ForeColor = Color.DimGray;
            subtitleLabel.AutoSize = true;
            subtitleLabel.Left = titleLabel.Left;
            subtitleLabel.Top = titleLabel.Bottom + 2;
            header.Controls.Add(subtitleLabel);

            // IMPORTANT : contentHost (Fill) doit être ajouté AVANT header (Top), sinon header ne reçoit jamais sa vraie largeur.
            var contentHost = new Panel();
            contentHost.Dock = DockStyle.Fill;
            outer.Controls.Add(contentHost);
            outer.Controls.Add(header);

            return new SectionParts { Outer = outer, ContentHost = contentHost };
        }

        private Image LoadIconOrFallback(string iconFileName, Color color)
        {
            string iconPath = Path.Combine(dataFolder, "Icons", iconFileName);

            if (iconFileName != "" && File.Exists(iconPath))
            {
                try { return Image.FromFile(iconPath); }
                catch { /* fichier illisible : on retombe sur le rond de couleur */ }
            }

            var bmp = new Bitmap(26, 26);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(color))
                    g.FillEllipse(brush, 1, 1, 24, 24);
            }
            return bmp;
        }

        // ------------------------------------------------------------------
        //  Données
        // ------------------------------------------------------------------

        public void LoadAllData()
        {
            LoadContributors();

            changelogPanelDceManager.LoadEntries(Path.Combine(dataFolder, "changelog_dcemanager.txt"));
            buttonLogDce.Text = "DCE_Manager   " + changelogPanelDceManager.LatestVersion;

            string scriptsModChangelogPath = Path.Combine(
                ParamConf.PATH_SavedGames_DCS, "Mods", "tech", "DCE", "ScriptsMod.NG", "UTIL_Changelog.lua");

            changelogPanelScriptsMod.LoadEntriesFromLuaFile(scriptsModChangelogPath, "ScriptsMod");
            buttonLogScriptsMod.Text = "ScriptsMod   " + changelogPanelScriptsMod.LatestVersion;

            //FormUtils.LogRegister("[ucAbout] LoadAllData OK - DCE_Manager=" + changelogPanelDceManager.LatestVersion
            //    + " ScriptsMod=" + changelogPanelScriptsMod.LatestVersion + "\r\n");
        }

        private void LoadContributors()
        {
            flowLayoutPanelContributors.Controls.Clear();

            string contributorsFile = Path.Combine(dataFolder, "contributors.txt");
            string iconsFolder = Path.Combine(dataFolder, "Icons");

            var list = ContributorEntry.LoadFromFile(contributorsFile);

            foreach (var entry in list)
            {
                var card = new ContributorCard(entry, iconsFolder);
                flowLayoutPanelContributors.Controls.Add(card);
            }
        }
    }
}
