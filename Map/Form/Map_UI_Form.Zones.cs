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
    // Partie de Map_UI_Form (voir Map_UI_Form.cs) : carte Map du CampaignMaker.
    //  - 2e rangée en haut : vue All / Blue / Red et un bouton par catégorie (Drawings + les types de zone)
    //  - un seul encart "Map editing" : mêmes outils pour les dessins et les zones
    //  - Ctrl + clic = choisir ; glisser ce qui est choisi = le déplacer ; glisser ailleurs = déplacer la carte
    // Les zones sont dans Init\camp_zones.lua (Map_Zones), montrées dans le groupe "camp" de la carte.
    // Les dessins restent gérés par Map_UI_Form.Draw.cs (on réutilise ses réglages, posés sous les outils).
    // Ce fichier : types et réglages, fichiers (camp_zones.lua, base_mission), dessin des zones, import, vue joueur.
    // Aussi : Zones.Panel.cs (barre, encart, liste, fiche), Zones.Edit.cs (souris, clavier, formes), Map_UI_View.Zones.cs (carte).
    internal partial class Map_UI_Form : Form
    {
        // Types de zone : { type écrit dans le fichier, nom du bouton, début du nom d'une zone neuve }
        // Pour ajouter un type plus tard : une ligne ici.
        private static readonly string[][] ZoneTypes =
        {
            new[] { "routePackage", "Route Packages", "RP_" },
            new[] { "cap", "CAP", "CAP_" },
            new[] { "tanker", "Tanker", "TANKER_" },
            new[] { "aaa", "AAA", "AAA_" },
            new[] { "exclusion", "Exclusion", "NFZ_" },
            new[] { "recon", "Recon", "RECON_" },
            new[] { "awacs", "AWACS", "AWACS_" },
            new[] { "afac", "AFAC", "AFAC_" },
            new[] { "navalPatrol", "Naval", "NAVAL_" },
            new[] { "city", "City", "CITY_" }
        };

        private const string CatDraw = "";              // catégorie "Drawings" (dessins libres)
        private string _cat = "routePackage";           // catégorie en cours d'édition ; null = aucune
        private readonly HashSet<string> _shownCats = new HashSet<string> { CatDraw, "routePackage" };
        private readonly Dictionary<string, Button> _catButtons = new Dictionary<string, Button>();
        private readonly Dictionary<string, CheckBox> _editBtns = new Dictionary<string, CheckBox>();
        private string _zoneShape = "polygon";          // forme dessinée : polygon / line / circle / marker (= point)
        private bool _editSync;

        private Map_UI_Section _secZones;               // bandeau "Map editing"
        private Panel _toolPanel, _zonePanel;           // les outils / les champs des zones
        private ListBox _zoneList;
        private Panel _card;                            // fiche de l'élément choisi, à droite (à la place des squadrons)
        private Label _lblCardTitle, _lblCardShape, _lblCardInfo;
        private ComboBox _cmbCat;
        private TextBox _txtAxis, _txtLength, _txtRadius;
        private Control[] _rowAxis, _rowLength, _rowRadius;
        private Button _btnAllCats;
        private TextBox _txtZoneName;
        private RadioButton _radZBlue, _radZRed, _radZCommon;
        private CheckBox _chkZoneInGame;
        private Button _btnZoneDel, _btnZoneUndo, _btnZoneImport;
        private Label _lblZoneHelp;
        private Font _fontCat, _fontCatSel;
        private Dictionary<string, string> _zoneArmies = new Dictionary<string, string>();

        private List<Map_Zone> _campZones = new List<Map_Zone>();
        private readonly List<Map_Zone> _zoneSels = new List<Map_Zone>();    // zones choisies (Ctrl + clic)
        private Map_Zone _zoneSel { get { return _zoneSels.Count == 1 ? _zoneSels[0] : null; } }      // la zone choisie, s'il n'y en a qu'une
        private Map_Zone _zoneNew;                      // zone en cours de dessin
        private double _patternGrab;                    // bout de pattern tiré : écart entre la souris et la station
        private Map_Zone _zoneRedraw;                   // zone importée dont le prochain dessin remplace la forme
        // base_mission : ses trigger zones, affichées / modifiées à la demande (case "base_mission" de la barre du haut)
        private bool _showDce = true, _showMiz;
        private CheckBox _chkShowDce, _chkShowMiz;
        private List<Map_Zone> _mizZones = new List<Map_Zone>();
        private readonly Dictionary<string, string> _mizOriginal = new Dictionary<string, string>();    // clé -> empreinte à la lecture
        private string _mizDrawn;                       // zones visibles lors de la dernière écriture des dessins F10
        private DateTime _mizDrawnTime;                 // et date du .miz juste après
        private string _aaaSig = "";                    // zones AAA de base_mission remplacées par des zones importées
        private int _zoneSelPt = -1;
        private int _zoneMode;                          // 0 = la carte est normale, 1 = choisir / modifier, 2 = dessiner, 3 = gomme
        private bool _zonesDirty, _zoneSync;
        private string _zoneError = "";                 // fichier illisible : on ne modifie rien
        private double _zoneMx, _zoneMy, _zoneTol, _zoneDragX, _zoneDragY;
        private int _zoneDrag;                          // 0 rien, 1 déplacer la sélection, 2 tirer un point, 3 rayon
        private bool _zoneMoved;
        private bool _liveDrag;                         // pendant un glissé : le fond est une image, seul ce qui bouge est redessiné
        private readonly HashSet<Map_Zone> _zoneMoving = new HashSet<Map_Zone>();

        // Points liés = points au même endroit (moins d'1 m) dans plusieurs zones : rien de plus n'est écrit dans le fichier
        private readonly List<KeyValuePair<Map_Zone, int>> _zoneLinks = new List<KeyValuePair<Map_Zone, int>>();     // ceux qui suivent le point tiré

        // Ctrl+Z : copie de toutes les zones avant chaque changement (les 5 derniers). Vidé à l'enregistrement et à la relecture.
        private class ZoneStep
        {
            public List<Map_Zone> Zones, Miz;
            public List<string> Selected;
            public bool Dirty;
        }
        private const int MaxZoneUndo = 5;
        private readonly List<ZoneStep> _zoneUndo = new List<ZoneStep>();
        private readonly ContextMenuStrip _zoneMenu = new ContextMenuStrip();     // clic droit : choisir (superposés), points
        private Map_Zone _zoneHover;                                              // zone survolée dans ce menu

        // Vue d'un camp : "" = tout (modifiable), "blue" / "red" = seulement ce que les joueurs de ce camp verront
        private string _zoneView = "";

        private bool ZoneCanEdit { get { return ParamConf.UserLevel == UserLevel.CampaignMaker && _zoneError == "" && _zoneView == ""; } }

        private bool ZoneCat { get { return !string.IsNullOrEmpty(_cat); } }

        private string[] CurZoneType { get { return ZoneTypes.FirstOrDefault(t => t[0] == _cat) ?? ZoneTypes[0]; } }

        // Les zones affichées : celles de DCE_Manager et / ou les trigger zones de base_mission
        private IEnumerable<Map_Zone> AllZones()
        {
            IEnumerable<Map_Zone> dce = _showDce ? _campZones : Enumerable.Empty<Map_Zone>();
            return _showMiz ? dce.Concat(_mizZones) : dce;
        }

        private static string ZoneKeyOf(Map_Zone z)
        {
            return z.InMission ? "m:" + z.MizKey : "d:" + z.Name;
        }

        private bool ViewShows(Map_Zone z)
        {
            if (z.InMission) return _zoneView == "";
            return _zoneView == "" || (z.ShowInGame && (z.Side == _zoneView || z.Side == "common"));
        }

        // Appelé par DrawShown (Map_UI_Form.Draw.cs) : la vue Blue / Red filtre aussi les dessins
        private bool ViewAllows(Map_DrawItem it)
        {
            return _zoneView == "" || it.Camp == _zoneView || it.Camp == "common";
        }

        // Case "DCE zones" ou "base_mission" : on relit la mission quand on la coche
        private void SourceChanged()
        {
            CommitTyped();
            bool mizOn = _chkShowMiz.Checked && !_showMiz;
            _showDce = _chkShowDce.Checked;
            _showMiz = _chkShowMiz.Checked;
            if (mizOn && _mizOriginal.Count == 0) LoadMissionZones();       // déjà lue : on garde les changements en cours

            _zoneSels.RemoveAll(z => z.InMission ? !_showMiz : !_showDce);
            _zoneSelPt = -1;
            if (_zoneMode == 2 && !_showDce) StartZoneMode(1);

            // La première fois, on ouvre l'encart pour pouvoir choisir dans la mission
            if (mizOn && (!ZoneCat || !_secZones.Expanded))
            {
                StopEditing();
                if (!ZoneCat) _cat = "routePackage";
                _shownCats.Add(_cat);
                _secZones.Expanded = true;
                UpdateCategoryButtons();
                ActivateSelect();
                PlaceZonePanel();
            }
            RefreshZoneList();
            UpdateZoneUi();
            RefreshZones();
        }

        private void LoadMissionZones()
        {
            _mizZones = new List<Map_Zone>();
            _mizOriginal.Clear();
            Cursor old = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                string miz = DcemLua.CampaignInitFile(_campaign, "base_mission.miz");
                if (!File.Exists(miz)) { _lblStatus.Text = "Init\\base_mission.miz was not found."; return; }
                _mizZones = Map_Drawings.ReadMissionZones(miz).OrderBy(z => z.Name, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (Map_Zone z in _mizZones) _mizOriginal[z.MizKey] = Map_Drawings.MissionSignature(z);
                _lblStatus.Text = _mizZones.Count + " trigger zones in base_mission.";
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_UI_Form | mission zones : " + ex);
                MessageBox.Show(this, "base_mission.miz could not be read: " + ex.Message, "Zones");
            }
            finally { Cursor = old; }
        }

        private bool MissionZonesChanged()
        {
            return _mizZones.Count != _mizOriginal.Count || _mizZones.Any(z => _mizOriginal[z.MizKey] != Map_Drawings.MissionSignature(z));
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
            _zoneSels.Clear();
            _zoneArmies = Map_Zones.LoadArmies(_campaign);
            foreach (Map_Zone z in _campZones) SetZoneArmy(z);
            _mizZones = new List<Map_Zone>();
            _mizOriginal.Clear();
            if (_showMiz) LoadMissionZones();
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
                string file = Map_Zones.FilePath(_campaign);
                if (_campZones.Count > 0 || File.Exists(file)) Map_Zones.Save(file, _campZones);
                string message;
                if (MissionZonesChanged())
                {
                    if (!Map_Drawings.SaveMissionZones(DcemLua.CampaignInitFile(_campaign, "base_mission.miz"), _mizZones, _mizOriginal, out message))
                    {
                        MessageBox.Show(this, "base_mission.miz could not be updated:\n\n" + message, "Save");
                        return false;
                    }
                    _zoneSels.RemoveAll(z => z.InMission);
                    LoadMissionZones();             // les zones sont renumérotées : on les relit
                    _zoneUndo.Clear();
                    _aaaSig = "?";                  // les hachures AAA viennent de la mission : à relire
                    RefreshZoneList();
                    RefreshZones();
                }
                // les dessins F10 : réécrire la mission est lent, on ne le fait que si une zone visible a changé
                // ou si le .miz a été modifié depuis notre dernière écriture
                string miz = DcemLua.CampaignInitFile(_campaign, "base_mission.miz");
                string visible = VisibleZones(miz);
                if (visible != _mizDrawn || File.GetLastWriteTimeUtc(miz) != _mizDrawnTime)
                {
                    if (!Map_Drawings.SaveZoneDrawings(_campaign, _campZones, out message))
                    {
                        MessageBox.Show(this, "The zones are saved in camp_zones.lua, but base_mission.miz could not be updated:\n\n" + message + "\n\nClick Save again after fixing it.", "Save");
                        return false;
                    }
                    _mizDrawn = visible;
                    _mizDrawnTime = File.GetLastWriteTimeUtc(miz);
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

        // Tout ce qui se voit en jeu (dessin F10) : si ce texte ne change pas, la mission n'a pas à être réécrite
        private string VisibleZones(string miz)
        {
            var sb = new System.Text.StringBuilder(miz);
            foreach (Map_Zone z in _campZones.Where(q => q.ShowInGame && q.Geo.Points.Count > 0))
            {
                sb.Append('\n').Append(z.Name).Append('|').Append(z.Side).Append('|').Append(Map_Zones.ZoneColor(z).ToArgb())
                  .Append('|').Append(z.Shape).Append('|').Append(z.Geo.Radius).Append('|').Append(z.Radius2).Append('|').Append(z.Angle);
                foreach (double[] p in z.Geo.Points) sb.Append('|').Append(p[0]).Append(';').Append(p[1]);
            }
            return sb.ToString();
        }

        private void SaveZonesFromMap()
        {
            if (!_zonesDirty) return;
            if (SaveZones())
            {
                _lblStatus.Text = "Zones saved.";
                FormUtils.Toast(this, "Changes saved.");
            }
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
            CommitTyped();              // valeur tapée mais pas encore validée
            if (!_zonesDirty) return;
            DialogResult r = MessageBox.Show(this, "The zones are not saved.\n\nYes = Save them\nNo = Close and lose them\nCancel = stay on the map",
                "Zones", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
            if (r == DialogResult.Cancel || (r == DialogResult.Yes && !SaveZones())) e.Cancel = true;
        }

        // ------------------------------------------------------------------
        //  Dessin
        // ------------------------------------------------------------------

        private void RefreshZones()
        {
            _view.EndFlash();               // la carte change : l'image mémorisée du repère n'est plus bonne
            var list = new List<Map_Drawing>();

            // la mission d'abord (dessous), puis les zones DCE_Manager
            if (_showMiz)
                foreach (Map_Zone z in _mizZones)
                    if (ViewShows(z) && !(_liveDrag && _zoneMoving.Contains(z)))
                        AddZoneDrawings(list, z, _zoneSels.Contains(z));
            if (_showDce)
                foreach (Map_Zone z in _campZones)
                    if (_shownCats.Contains(z.Type) && ViewShows(z) && !(_liveDrag && _zoneMoving.Contains(z)))
                        AddZoneDrawings(list, z, _zoneSels.Contains(z));

            if (_zoneView == "" && _showDce)
                foreach (Map_Zone z in _campZones)
                    if (z.Type == _cat && _shownCats.Contains(z.Type))
                        AddOriginDrawings(list, z, _zoneSels.Contains(z) || z == _zoneRedraw);

            if (_zoneMode == 1 && _zoneSel != null && !_liveDrag) list.AddRange(_zoneSel.Geo.SelectionOver(_zoneSelPt));

            if (_zoneNew != null)
            {
                _zoneNew.Geo.Col = Color.Yellow;
                if (_zoneNew.Pattern) AddPatternDrawings(list, _zoneNew, Color.Yellow);
                else if (_zoneNew.Geo.Points.Count > 0) list.AddRange(_zoneNew.Geo.ToDrawings(true, _zoneMx, _zoneMy));
            }

            if (_zoneHover != null) AddHoverDrawing(list, _zoneHover, 10 * DrawMetersPerPixel());

            foreach (Map_Drawing d in list) d.Group = "camp";
            _view.SetZoneHatch(AaaHatches());
            _view.SetDrawings("camp", list);
            RefreshAaaHatch();
        }

        // Contour épais jaune de la zone survolée dans le menu (un petit cercle pour un point)
        private static void AddHoverDrawing(List<Map_Drawing> list, Map_Zone z, double pointRadius)
        {
            var d = new Map_Drawing { Kind = "Polygon", Line = Color.Yellow, Fill = Color.FromArgb(60, Color.Yellow), Thickness = 4 };
            Map_DrawItem g = z.Geo;
            if (g.Tool == "marker" || g.Tool == "text" || g.Tool == "circle")
            {
                d.Kind = "Circle";
                d.Radius = g.Tool == "circle" ? g.Radius : pointRadius;
                d.Points.Add(g.Points[0]);
            }
            else
            {
                d.Closed = g.Tool != "line" || z.Pattern;
                if (g.Tool == "line" && !z.Pattern) { d.Kind = "Line"; d.Fill = Color.Transparent; }
                d.Points.AddRange(z.Pattern ? Map_Zones.PatternOutline(z) : g.Tool == "oval" ? Map_Zones.OvalPoints(z) : g.Points);
            }
            list.Add(d);
        }

        // Points d'origine (trigger zones importées) : petits points blancs, avec leur nom si la zone est choisie
        private static void AddOriginDrawings(List<Map_Drawing> list, Map_Zone z, bool names)
        {
            foreach (Map_ZoneOrigin o in z.Origin)
            {
                // zone "point" restée à sa place : son propre marqueur suffit
                if (z.Geo.Tool == "marker" && SamePoint(z.Geo.Points[0], o.X, o.Y)) continue;
                var dot = new Map_Drawing { Kind = "Marker", Line = Color.White, Thickness = 0 };
                dot.Points.Add(new[] { o.X, o.Y });
                list.Add(dot);
                if (!names) continue;
                var label = new Map_Drawing { Kind = "Text", Label = "mk", Text = o.Name, Line = Color.White };
                label.Points.Add(new[] { o.X, o.Y });
                list.Add(label);
            }
        }

        // Une zone AAA importée et affichée remplace les hachures lues dans base_mission
        // (utilisé par LoadAaa, Map_UI_Form.Overlays.cs)
        // Hachures des zones AAA affichées de camp_zones (surfaces seulement ; celles qu'on tire n'en ont pas le temps du glissé)
        private List<Map_AaaZones.Hatch> AaaHatches()
        {
            var res = new List<Map_AaaZones.Hatch>();
            if (!_showDce || !_shownCats.Contains("aaa")) return res;
            foreach (Map_Zone z in _campZones)
            {
                if (z.Type != "aaa" || !ViewShows(z) || z.Geo.Points.Count == 0 || (_liveDrag && _zoneMoving.Contains(z))) continue;
                List<double[]> pts = null;
                if (z.Pattern) pts = Map_Zones.PatternOutline(z);
                else if (z.Geo.Tool == "oval") pts = Map_Zones.OvalPoints(z);
                else if (z.Geo.Tool == "polygon") pts = z.Geo.Points;
                else if (z.Geo.Tool == "circle")
                    pts = Enumerable.Range(0, 72).Select(i => new[] { z.Geo.Points[0][0] + z.Geo.Radius * Math.Cos(i * Math.PI / 36),
                        z.Geo.Points[0][1] + z.Geo.Radius * Math.Sin(i * Math.PI / 36) }).ToList();
                if (pts != null && pts.Count >= 3) res.Add(new Map_AaaZones.Hatch { Color = Map_Zones.ZoneColor(z), Pts = pts });
            }
            return res;
        }

        private bool AaaReplaced(string name)
        {
            return _showDce && _shownCats.Contains("aaa") && _campZones.Any(z => z.Type == "aaa" && ViewShows(z) && z.Origin.Any(o => o.Name == name));
        }

        private void RefreshAaaHatch()
        {
            if (_missionMode || _chkAaa == null) return;
            string sig = string.Join("|", _campZones.Where(z => z.Type == "aaa").SelectMany(z => z.Origin).Select(o => o.Name).Where(AaaReplaced).ToArray());
            if (sig == _aaaSig) return;          // on ne relit la mission que si la liste change
            _aaaSig = sig;
            LoadAaa(DcemLua.CampaignInitFile(_campaign, "base_mission.miz"));
        }

        // ------------------------------------------------------------------
        //  Import depuis base_mission : liste à cocher
        // ------------------------------------------------------------------

        private void ImportZones()
        {
            if (!ZoneCanEdit) return;
            StopZoneMode(true);
            List<Map_Zone> found;
            int already;
            Cursor old = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                string miz = DcemLua.CampaignInitFile(_campaign, "base_mission.miz");
                if (!File.Exists(miz))
                {
                    MessageBox.Show(this, "Init\\base_mission.miz was not found.", "Import");
                    return;
                }
                found = Map_Drawings.ReadImportZones(miz, DcemLua.CampaignInitFile(_campaign, "camp_triggers_init.lua"), _campZones, out already);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_UI_Form | import zones : " + ex);
                MessageBox.Show(this, "base_mission.miz could not be read: " + ex.Message, "Import");
                return;
            }
            finally { Cursor = old; }

            if (found.Count == 0)
                MessageBox.Show(this, already > 0 ? "All trigger zones are already imported." : "No trigger zone in base_mission.miz.", "Import");
            else
            {
                List<Map_Zone> chosen = ChooseImport(found, already);
                if (chosen != null && chosen.Count > 0) AddImported(chosen);
            }
            ActivateSelect();
        }

        // null = annulé
        private List<Map_Zone> ChooseImport(List<Map_Zone> found, int already)
        {
            using (var dlg = new Form { Text = "Import from base_mission", Size = new Size(900, 560), MinimumSize = new Size(700, 350), StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, MinimizeBox = false, Font = Font })
            {
                var grid = new DataGridView
                {
                    Dock = DockStyle.Fill, AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false, RowHeadersVisible = false,
                    AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, EditMode = DataGridViewEditMode.EditOnEnter, BackgroundColor = Color.White
                };
                var colOn = new DataGridViewCheckBoxColumn { HeaderText = "Import", FillWeight = 12 };
                var colName = new DataGridViewTextBoxColumn { HeaderText = "Name", FillWeight = 32, ReadOnly = true };
                var colType = new DataGridViewComboBoxColumn { HeaderText = "Category", FillWeight = 24, FlatStyle = FlatStyle.Flat };
                foreach (string[] t in ZoneTypes) colType.Items.Add(t[1]);
                var colSide = new DataGridViewComboBoxColumn { HeaderText = "Side", FillWeight = 14, FlatStyle = FlatStyle.Flat };
                colSide.Items.AddRange("blue", "red", "common");
                var colShape = new DataGridViewTextBoxColumn { HeaderText = "Shape", FillWeight = 13, ReadOnly = true };
                var colFrom = new DataGridViewTextBoxColumn { HeaderText = "Trigger zones", FillWeight = 55, ReadOnly = true };
                grid.Columns.AddRange(colOn, colName, colType, colSide, colShape, colFrom);

                // triées par catégorie, les noms non reconnus à la fin (décochés)
                List<Map_Zone> sorted = found.OrderBy(z => z.Type == "" ? 1 : 0).ThenBy(z => z.Type).ThenBy(z => z.Name, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (Map_Zone z in sorted)
                {
                    string[] type = ZoneTypes.FirstOrDefault(t => t[0] == z.Type) ?? CurZoneType;
                    string from = string.Join(", ", z.Origin.Select(o => o.Name).Distinct().ToArray());
                    int i = grid.Rows.Add(z.Type != "", z.Name, type[1], z.Side, z.Shape, from);
                    grid.Rows[i].Tag = z;
                }

                var bottom = new Panel { Dock = DockStyle.Bottom, Height = 46 };
                Func<string, int, Button> button = (t, x) =>
                {
                    var b = new Button { Text = t, Location = new Point(x, 9), Size = new Size(90, 28) };
                    bottom.Controls.Add(b);
                    return b;
                };
                button("Check all", 8).Click += (s, e) => { grid.EndEdit(); foreach (DataGridViewRow r in grid.Rows) r.Cells[0].Value = true; };
                button("Check none", 104).Click += (s, e) => { grid.EndEdit(); foreach (DataGridViewRow r in grid.Rows) r.Cells[0].Value = false; };
                button("Import", 200).DialogResult = DialogResult.OK;
                Button cancel = button("Cancel", 296);
                cancel.DialogResult = DialogResult.Cancel;
                dlg.CancelButton = cancel;
                bottom.Controls.Add(new Label
                {
                    Location = new Point(396, 6), Size = new Size(470, 36), TextAlign = ContentAlignment.MiddleLeft,
                    Text = (already > 0 ? already + " already imported, not listed. " : "") + "Nothing is written until you click Save."
                });
                dlg.Controls.Add(grid);
                dlg.Controls.Add(bottom);

                if (dlg.ShowDialog(this) != DialogResult.OK) return null;
                grid.EndEdit();

                var res = new List<Map_Zone>();
                foreach (DataGridViewRow r in grid.Rows)
                {
                    if (!Equals(r.Cells[0].Value, true)) continue;
                    var z = (Map_Zone)r.Tag;
                    z.Type = ZoneTypes.First(t => t[1] == (string)r.Cells[2].Value)[0];
                    z.Side = (string)r.Cells[3].Value;
                    res.Add(z);
                }
                return res;
            }
        }

        // Les zones importées entrent cachées des joueurs ; rien n'est écrit avant Save
        private void AddImported(List<Map_Zone> chosen)
        {
            PushZoneUndo();
            foreach (Map_Zone z in chosen)
            {
                SetZoneArmy(z);
                _campZones.Add(z);
                _shownCats.Add(z.Type);
            }
            if (!chosen.Any(z => z.Type == _cat)) _cat = chosen[0].Type;
            _zoneSels.Clear();
            UpdateCategoryButtons();
            RefreshZoneList();
            ZoneChanged();
            PlaceZonePanel();
            _lblStatus.Text = chosen.Count + " zones imported. Click Save to write them.";
        }

        // Pendant un glissé : seulement les zones qui bougent
        private void RefreshMovingZones()
        {
            var list = new List<Map_Drawing>();
            foreach (Map_Zone z in _zoneMoving) AddZoneDrawings(list, z, _zoneSels.Contains(z));
            if (_zoneSel != null) list.AddRange(_zoneSel.Geo.SelectionOver(_zoneSelPt));
            _view.SetLive(list);
        }

        // La forme d'une zone avec son nom
        private static void AddZoneDrawings(List<Map_Drawing> list, Map_Zone z, bool sel)
        {
            Map_DrawItem g = z.Geo;
            g.Col = Map_Zones.ZoneColor(z);
            g.Filled = !z.InMission;
            g.Dashed = z.InMission;
            g.Width = sel ? 4 : 2;
            g.Text = g.Tool == "marker" ? z.Name : "";

            if (sel) list.AddRange(g.SelectionUnder());

            if (z.Pattern)
            {
                AddPatternDrawings(list, z, g.Col);
                return;
            }

            List<Map_Drawing> shapes = g.Tool == "oval" ? new List<Map_Drawing> { OvalDrawing(z) } : g.ToDrawings(false, 0, 0);
            foreach (Map_Drawing d in shapes)
            {
                if (d.Kind == "Polygon" || d.Kind == "Circle")
                {
                    d.Label = z.Name;
                    d.Fill = Color.FromArgb(z.InMission ? 8 : 30, g.Col);
                }
                list.Add(d);
            }
        }

        // Hippodrome : le contour, une croix au centre, une flèche à la Station 1, le nom avec l'axe et la longueur
        private static void AddPatternDrawings(List<Map_Drawing> list, Map_Zone z, Color col)
        {
            if (Map_Zones.PatternLength(z) < 1) return;
            double[] c = z.Center(), a = z.Geo.Points[0];
            double axis = Map_Zones.PatternAxis(z) * Math.PI / 180, r = Map_Zones.PatternHalfWidth(z);

            var outline = new Map_Drawing { Kind = "Polygon", Closed = true, Line = col, Thickness = z.Geo.Width, Fill = Color.FromArgb(30, col) };
            outline.Points.AddRange(Map_Zones.PatternOutline(z));
            list.Add(outline);

            Action<double[], double[]> line = (from, to) =>
            {
                var d = new Map_Drawing { Kind = "Line", Line = col, Thickness = 2 };
                d.Points.Add(from);
                d.Points.Add(to);
                list.Add(d);
            };
            double s = r * 0.35;
            line(new[] { c[0] - s, c[1] - s }, new[] { c[0] + s, c[1] + s });
            line(new[] { c[0] - s, c[1] + s }, new[] { c[0] + s, c[1] - s });
            line(c, a);

            // pointe de la flèche, du centre vers la Station 1
            Func<double, double[]> wing = turn => new[] { a[0] + r * 0.8 * Math.Cos(axis + turn), a[1] + r * 0.8 * Math.Sin(axis + turn) };
            line(wing(Math.PI - 0.5), a);
            line(wing(Math.PI + 0.5), a);

            // le texte entre le centre et la Station 2 : au centre il passait sous le point blanc
            double[] b = z.Geo.Points[1];
            var text = new Map_Drawing { Kind = "Text", Text = (z.Name + "  " + PatternText(z)).Trim(), Line = col };
            text.Points.Add(new[] { c[0] + (b[0] - c[0]) * 0.45, c[1] + (b[1] - c[1]) * 0.45 });
            list.Add(text);
        }

        // ------------------------------------------------------------------
        //  Joueur (pas CampaignMaker) : lecture seule, sans encart
        // ------------------------------------------------------------------

        // Les zones "Players can see it" de son camp (celui de son squadron Player) et les zones Common.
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
