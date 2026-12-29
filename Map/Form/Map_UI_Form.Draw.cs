using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_UI_Form (voir Map_UI_Form.cs) : outils de dessin de la carte de mission.
    // Les formes sont gardées dans _drawItems et envoyées à la carte dans le groupe "draft". La carte (Map_UI_View) ne fait que transmettre les clics.
    // Enregistrement : au clic sur "Save modification" (voir SaveMovedWaypoints), dans le .miz de la mission (Map_Drawings.SaveDrawItems).
    // Au chargement de la mission (LoadDrawings) les formes déjà écrites sont relues (LoadDrawItems).
    // Carte "Map" (campagne, CampaignMaker seulement) : même panneau, posé par PlaceDrawCampaign ; les formes vont dans Init\base_mission.miz (préfixe DCEC_)
    // avec le bouton Save de la carte (SaveCurrentMode -> SaveDrawingsFromMap).
    // Carte de mission : les formes de la campagne (DCEC_) copiées dans le .miz à la génération sont reprises aussi (choisir, déplacer, supprimer) ;
    // le changement ne vaut que pour ce .miz (à la prochaine génération elles reviennent de base_mission).
    // Select : clic sur un point = le choisir (losange rouge), Ctrl + clic sur un bord = ajouter un point, clic droit = menu (retirer ce point, ajouter un point ici, copier, supprimer...).
// Une forme qui vient d'être dessinée est choisie tout de suite. Ctrl+C / Ctrl+X / Ctrl+V : copier, couper, coller (même d'une carte à l'autre), Suppr : supprime le point choisi, sinon la forme.
    // Outil "Select" : un clic choisit une forme, on la tire pour la déplacer, on tire une poignée (losange jaune) pour changer un point ou le rayon.
    internal partial class Map_UI_Form : Form
    {
        private Map_UI_Section _secDraw;            // bandeau "Drawing tools" (colonne de gauche, replié au départ)
        private Panel _drawPanel;
        private readonly Dictionary<string, CheckBox> _drawToolBtns = new Dictionary<string, CheckBox>();
        private ComboBox _cmbDrawCamp, _cmbDrawColor;
        private NumericUpDown _numDrawWidth;
        private CheckBox _chkDrawDash, _chkDrawFill;
        private Label _lblDrawHelp, _lblDrawInfo;
        private Button _btnDrawText, _btnDrawDel;
        private readonly ToolTip _drawTip = new ToolTip { InitialDelay = 400, AutoPopDelay = 8000 };

        private readonly List<Map_DrawItem> _drawItems = new List<Map_DrawItem>();     // formes terminées
        private Map_DrawItem _drawCur;                                                  // forme en cours (ligne, polygone, cercle)
        private string _drawTool = "";
        private double _drawMx, _drawMy;
        private bool _drawHasMouse, _drawSync, _drawCampInit;

        private Map_DrawItem _drawSel;                  // forme choisie
        private int _drawSelPt = -1;                    // point choisi dans cette forme (-1 = la forme entière)
        private readonly ContextMenuStrip _drawMenu = new ContextMenuStrip();
        private bool _drawDirty;                        // des formes ont changé depuis le dernier enregistrement
        private readonly HashSet<string> _drawNative = new HashSet<string>();     // noms des dessins de l'éditeur devenus modifiables (ils ne sont plus montrés par le calque "mission")
        private string _drawFile = "";                  // le .miz d'où viennent les formes
        private int _dragMode, _dragIdx;                // 0 rien, 1 déplacer la forme, 2 tirer un point, 3 changer le rayon
        private double _dragX, _dragY, _dragTol;
        private bool _dragMoved;
        private static Map_DrawItem _drawClip;          // copier / coller (commun à toutes les cartes ouvertes)

        private static readonly string[] DrawCamps = { "blue", "red", "common" };
        private static readonly string[] DrawColorNames = { "Side color", "Red", "Blue", "Green", "Yellow", "Orange", "White", "Black" };
        private static readonly Color[] DrawColors =
        {
            Color.Empty, Color.FromArgb(235, 70, 70), Color.FromArgb(70, 140, 255), Color.FromArgb(60, 200, 90),
            Color.FromArgb(250, 220, 40), Color.FromArgb(255, 150, 0), Color.White, Color.Black
        };

        private void BuildDrawPanel()
        {
            _secDraw = new Map_UI_Section { Title = "Drawing tools", Size = new Size(410, 24), Expanded = false };
            _secDraw.Toggled += (s, e) => { SectionToggled(_secDraw); PlaceDrawCampaign(); };
            _view.Controls.Add(_secDraw);
            _secDraw.BringToFront();

            _drawPanel = new Panel { Size = new Size(410, 218), Visible = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            _view.Controls.Add(_drawPanel);
            _drawPanel.BringToFront();

            // Les outils : un seul actif à la fois, un clic sur l'outil actif l'arrête
            string[,] tools =
            {
                { "select", "Select", "Click a drawing to choose it. Drag it to move it. Click a yellow diamond to choose one point, drag it to move it (or change the radius of a circle). Right-click = menu. Delete key = delete the point, or the drawing. Then you can change its side, color, width... below." },
                { "line", "Line", "Draw a line with several points." },
                { "polygon", "Polygon", "Draw a closed shape with several points." },
                { "circle", "Circle", "Click the center, then click a second point to set the size." },
                { "text", "Text", "Put a text on the map." },
                { "marker", "Marker", "An F10 marker. Players of the chosen side will see it in the game." },
                { "erase", "Erase", "Click a drawing to delete it." }
            };
            for (int i = 0; i < tools.GetLength(0); i++)
            {
                string key = tools[i, 0];
                var b = new CheckBox
                {
                    Appearance = Appearance.Button, Text = tools[i, 1], TextAlign = ContentAlignment.MiddleCenter,
                    Location = new Point(8 + i * 57, 8), Size = new Size(55, 28)
                };
                b.CheckedChanged += (s, e) => { if (!_drawSync) SetDrawTool(((CheckBox)s).Checked ? key : ""); };
                _drawTip.SetToolTip(b, tools[i, 2]);
                _drawToolBtns[key] = b;
                _drawPanel.Controls.Add(b);
            }

            Func<string, int, int, int, Label> lab = (t, x, y, w) => new Label { Text = t, Location = new Point(x, y), Size = new Size(w, 22), TextAlign = ContentAlignment.MiddleLeft };

            _drawPanel.Controls.Add(lab("Side:", 8, 44, 38));
            _cmbDrawCamp = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(48, 44), Size = new Size(90, 22) };
            _cmbDrawCamp.Items.AddRange(new object[] { "Blue", "Red", "Common" });
            _cmbDrawCamp.SelectedIndex = 0;
            _cmbDrawCamp.SelectedIndexChanged += (s, e) => DrawPropChanged("camp");
            _drawTip.SetToolTip(_cmbDrawCamp, "Who sees it. Blue and Red: only that side. Common: everybody.");
            _drawPanel.Controls.Add(_cmbDrawCamp);

            _drawPanel.Controls.Add(lab("Color:", 156, 44, 42));
            _cmbDrawColor = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(200, 44), Size = new Size(110, 22) };
            _cmbDrawColor.Items.AddRange(DrawColorNames);
            _cmbDrawColor.SelectedIndex = 0;
            _cmbDrawColor.SelectedIndexChanged += (s, e) => DrawPropChanged("color");
            _drawTip.SetToolTip(_cmbDrawColor, "\"Side color\" = blue, red or white, like the side.");
            _drawPanel.Controls.Add(_cmbDrawColor);

            _drawPanel.Controls.Add(lab("Width:", 8, 76, 42));
            _numDrawWidth = new NumericUpDown { Minimum = 1, Maximum = 12, Value = 4, Location = new Point(52, 76), Size = new Size(50, 22) };
            _numDrawWidth.ValueChanged += (s, e) => DrawPropChanged("width");
            _drawPanel.Controls.Add(_numDrawWidth);

            _chkDrawDash = new CheckBox { Text = "Dashed", Location = new Point(122, 76), Size = new Size(70, 22) };
            _chkDrawDash.CheckedChanged += (s, e) => DrawPropChanged("dash");
            _drawTip.SetToolTip(_chkDrawDash, "Dashed line (line, polygon, circle).");
            _drawPanel.Controls.Add(_chkDrawDash);

            _chkDrawFill = new CheckBox { Text = "Filled", Location = new Point(200, 76), Size = new Size(64, 22) };
            _chkDrawFill.CheckedChanged += (s, e) => DrawPropChanged("fill");
            _drawTip.SetToolTip(_chkDrawFill, "Fill the inside (polygon, circle).");
            _drawPanel.Controls.Add(_chkDrawFill);

            _lblDrawHelp = new Label { Location = new Point(8, 106), Size = new Size(392, 44), ForeColor = Color.FromArgb(60, 60, 60) };
            _drawPanel.Controls.Add(_lblDrawHelp);

            var undo = new Button { Text = "Undo last", Location = new Point(8, 154), Size = new Size(80, 26) };
            undo.Click += (s, e) => UndoDraw();
            _drawTip.SetToolTip(undo, "Remove the last point, or the last drawing.");
            _drawPanel.Controls.Add(undo);

            var clear = new Button { Text = "Clear all", Location = new Point(92, 154), Size = new Size(80, 26) };
            clear.Click += (s, e) => ClearDraw();
            _drawPanel.Controls.Add(clear);

            _btnDrawDel = new Button { Text = "Delete", Location = new Point(176, 154), Size = new Size(70, 26), Enabled = false };
            _btnDrawDel.Click += (s, e) => DeleteSelectedDraw();
            _drawTip.SetToolTip(_btnDrawDel, "Delete the chosen drawing (Select tool). Same as the Delete key.");
            _drawPanel.Controls.Add(_btnDrawDel);

            _btnDrawText = new Button { Text = "Edit text", Location = new Point(250, 154), Size = new Size(80, 26), Enabled = false };
            _btnDrawText.Click += (s, e) => EditSelectedText();
            _drawTip.SetToolTip(_btnDrawText, "Change the text of the chosen text or marker.");
            _drawPanel.Controls.Add(_btnDrawText);

            _lblDrawInfo = new Label { Location = new Point(8, 186), Size = new Size(392, 24), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Color.FromArgb(60, 60, 60) };
            _drawPanel.Controls.Add(_lblDrawInfo);

            _view.SetDrawingsVisible("draft", true);
            _view.DrawClicked += OnDrawClicked;
            _view.DrawMoved += OnDrawMoved;
            _view.DrawRightClicked += OnDrawRightClick;
            _view.DrawKey += OnDrawKey;
            _view.DrawDragStart += OnDrawDragStart;
            _view.DrawDragMove += OnDrawDragMove;
            _view.DrawDragEnd += OnDrawDragEnd;

            // Si des formes ne sont pas enregistrées : on demande avant de fermer la carte
            FormClosing += (s, e) =>
            {
                if (!_drawDirty || !DrawCanSave) return;
                DialogResult r = MessageBox.Show(this, "The drawings are not saved.\n\nYes = Save them\nNo = Close and lose them\nCancel = stay on the map", "Drawing tools", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning);
                if (r == DialogResult.Cancel) e.Cancel = true;
                else if (r == DialogResult.Yes)
                {
                    string m;
                    if (!SaveDrawItemsNow(out m)) { MessageBox.Show(this, m, "Drawing tools", MessageBoxButtons.OK, MessageBoxIcon.Warning); e.Cancel = true; }
                }
            };

            if (!_missionMode)
            {
                _view.Resize += (s, e) => PlaceDrawCampaign();
                if (_tglLeft != null) _tglLeft.CheckedChanged += (s, e) => PlaceDrawCampaign();
                PlaceDrawCampaign();
                LoadDrawItems(false);
            }

            UpdateDrawHelp();
            UpdateDrawInfo();
        }

        // Carte Map : le panneau est posé en haut à gauche de la carte (sur la carte de mission, c'est PlaceOverlays)
        private void PlaceDrawCampaign()
        {
            if (_missionMode || _secDraw == null) return;
            bool on = _tglLeft == null || _tglLeft.Checked;
            _secDraw.Visible = on;
            _drawPanel.Visible = on && _secDraw.Expanded;
            _secDraw.Location = new Point(10, 10 + Map_UI_View.BrandHeight);
            _drawPanel.Location = new Point(10, 10 + Map_UI_View.BrandHeight + _secDraw.Height + 2);
            _secDraw.BringToFront();
            _drawPanel.BringToFront();
        }

        // ---- Choix de l'outil ----

        private void SetDrawTool(string tool)
        {
            _drawCur = null;
            _drawTool = tool;
            _dragMode = 0;
            if (tool != "select" && tool != "") SelectDraw(null);        // la forme choisie reste choisie quand on passe à Select ou qu'on arrête l'outil

            _drawSync = true;
            foreach (KeyValuePair<string, CheckBox> kv in _drawToolBtns) kv.Value.Checked = kv.Key == tool;
            _drawSync = false;

            if (tool != "")
            {
                if (_chkMove != null && _chkMove.Checked) _chkMove.Checked = false;      // le crayon des waypoints et les outils de dessin ne vont pas ensemble
                if (!_drawCampInit)
                {
                    _drawCampInit = true;
                    _drawSync = true;
                    _cmbDrawCamp.SelectedIndex = DrawDefaultCamp();
                    _drawSync = false;
                }
            }

            _view.DrawTool = tool;
            RefreshDraft();
            UpdateDrawHelp();
        }

        // Par défaut : le camp du joueur (rouge si le premier vol joueur est rouge), sinon bleu
        private int DrawDefaultCamp()
        {
            if (!_missionMode) return 2;        // carte Map : par défaut "Common" (tout le monde voit les frontières et zones de la campagne)
            return DrawPlayerCamp() == "red" ? 1 : 0;
        }

        private string DrawPlayerCamp()
        {
            Map_Flight pf = _missionData == null ? null : _missionData.Flights.FirstOrDefault(f => f.IsPlayer);
            return pf != null && pf.Side == "red" ? "red" : "blue";
        }

        // Hors CampaignMaker, seules les formes du camp du joueur et les formes communes sont montrées (comme pour les éléments au sol)
        private bool DrawShown(Map_DrawItem it)
        {
            if (!ViewAllows(it)) return false;      // ligne à ajouter
            return !_missionMode || ParamConf.UserLevel == UserLevel.CampaignMaker || it.Camp == "common" || it.Camp == DrawPlayerCamp();
        }

        private bool DrawCanSave { get { return _missionMode || ParamConf.UserLevel == UserLevel.CampaignMaker; } }

        // Le .miz des formes : la mission affichée, ou (carte Map) base_mission.miz de la campagne
        private string DrawFile()
        {
            if (_missionMode) return _missionFile;
            return System.IO.Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns", _campaign, "Init", "base_mission.miz");
        }

        // Préfixe des formes neuves
        private string DrawPrefix()
        {
            return _missionMode ? Map_Drawings.DrawPrefixMission : Map_Drawings.DrawPrefixCampaign;
        }

        // Tous les préfixes qu'on lit et réécrit : la mission reprend aussi les formes de la campagne (copiées dans son .miz)
        private string[] DrawPrefixes()
        {
            return _missionMode ? new[] { Map_Drawings.DrawPrefixMission, Map_Drawings.DrawPrefixCampaign } : new[] { Map_Drawings.DrawPrefixCampaign };
        }

        private void UpdateDrawHelp()
        {
            string t;
            switch (_drawTool)
            {
                case "select":
                    t = _drawSel != null && _drawSel.NativeId != ""
                        ? "Editor drawing (border, zone...): you can move it, edit its points or delete it like any other. Only the drawings you change are rewritten in the file."
                        : _drawSel != null && _missionMode && _drawSel.Prefix == Map_Drawings.DrawPrefixCampaign
                        ? "Campaign drawing: a change here is for this mission file only. To change it for good, edit it on the Map."
                        : "Drag a drawing to move it. Click a yellow diamond = choose that point (red), drag it to move it, Delete = remove it. Ctrl + click on an edge = add a point. Right-click = menu. Ctrl+C / Ctrl+V = copy / paste.";
                    break;
                case "line":
                case "polygon":
                    t = "Click to add points. Right-click or Enter to finish. Backspace removes the last point. Esc cancels.";
                    break;
                case "circle": t = "Click the center, then click a second point to set the radius. Esc cancels."; break;
                case "text": t = "Click where the text goes, then type it."; break;
                case "marker": t = "Click where the marker goes. The Side above decides who sees it in the game."; break;
                case "erase": t = "Click a drawing to delete it."; break;
                default:
                    t = !_missionMode ? "Pick a tool. The drawings are written in Init\\base_mission.miz when you press Save (bottom of the map)."
                      : DrawCanSave ? "Pick a tool. The drawings are written in the mission file when you press Save modification."
                                    : "Pick a tool. The drawings stay until you close the map (they are not written in the mission file).";
                    break;
            }
            _lblDrawHelp.Text = t;
        }

        private void UpdateDrawInfo()
        {
            int n = _drawItems.Count;
            string count = n + (n == 1 ? " drawing" : " drawings");
            string state = _drawDirty ? (DrawCanSave ? " - not saved yet" : " - not written in the file") : "";
            _lblDrawInfo.Text = count + state;
            _lblDrawInfo.ForeColor = _drawDirty ? Color.Firebrick : Color.FromArgb(60, 60, 60);
            _secDraw.Summary = n > 0 ? count + (_drawDirty ? " *" : "") : "";
            _btnDrawDel.Enabled = _drawSel != null;
            if (_lblDrawHelp != null && _drawTool == "select") UpdateDrawHelp();
            _btnDrawText.Enabled = _drawSel != null && (_drawSel.Tool == "text" || _drawSel.Tool == "marker");
        }

        // ---- Chargement / enregistrement ----

        // Les formes déjà écrites dans le .miz de la mission (appelé par LoadDrawings). Des formes pas encore enregistrées du même fichier sont gardées, sauf si force.
        private void LoadDrawItems(bool force)
        {
            string file = DrawFile();
            if (_secDraw == null || string.IsNullOrEmpty(file)) return;
            if (_drawDirty && !force && _drawFile == file) return;

            _drawItems.Clear();
            _drawItems.AddRange(Map_Drawings.LoadDrawItems(file, DrawPrefixes()));
            foreach (Map_DrawItem di in _drawItems) if (di.NativeName != "") _drawNative.Add(di.NativeName);
            HideEditableNatives();
            _drawFile = file;
            _drawDirty = false;
            _drawCur = null;
            _dragMode = 0;
            SelectDraw(null);
            RefreshDraft();
            UpdateDrawInfo();
        }

        // Les dessins de l'éditeur sont maintenant des formes modifiables : le calque "mission" ne les montre plus (sinon ils seraient en double, et un dessin supprimé resterait affiché)
        private void HideEditableNatives()
        {
            try
            {
                var rest = new List<Map_Drawing>();
                foreach (Map_Drawing d in Map_Drawings.Load(_campaign, true))
                    if (d.Name == null || !_drawNative.Contains(d.Name)) rest.Add(d);
                _view.SetDrawings("mission", rest);
            }
            catch (Exception ex) { FormUtils.LogRegister("Map_UI_Form | dessins natifs : " + ex.Message); }
        }

        // Bouton "retour" : les formes reprennent l'état du fichier
        private void DiscardDrawChanges()
        {
            if (_drawDirty) LoadDrawItems(true);
        }

        // Appelé par SaveMovedWaypoints
        private bool SaveDrawItemsNow(out string message)
        {
            message = "";
            if (!_drawDirty) return true;
            if (!Map_Drawings.SaveDrawItems(DrawFile(), DrawPrefixes(), new List<Map_DrawItem>(_drawItems), out message)) return false;

            _drawDirty = false;
            _drawFile = DrawFile();
            LoadDrawItems(true);        // on relit le fichier : les dessins natifs réécrits ont de nouveaux numéros
            if (!_missionMode) UpdateTitle();
            return true;
        }

        // Carte Map : appelé par le bouton Save de la carte (SaveCurrentMode)
        private void SaveDrawingsFromMap()
        {
            if (_missionMode || !_drawDirty || !DrawCanSave) return;
            string message;
            if (SaveDrawItemsNow(out message)) _lblStatus.Text = message;
            else MessageBox.Show(this, message, "Drawing tools", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        // Une forme a changé : on réaffiche, et le bouton Save modification s'allume
        private void DrawChanged()
        {
            _drawDirty = true;
            RefreshDraft();
            UpdateDrawInfo();
            if (_missionMode)
            {
                UpdateSaveWpt();
                // sécurité : le bouton Save modification s'allume même si UpdateSaveWpt ne connaît pas encore _drawDirty
                if (_btnSaveWpt != null && DrawCanSave && !string.IsNullOrEmpty(_missionFile)) _btnSaveWpt.Enabled = true;
            }
            else UpdateTitle();
        }

        // ---- Réception des clics de la carte ----

        private Map_DrawItem NewDrawItem(string tool)
        {
            string camp = DrawCamps[Math.Max(0, _cmbDrawCamp.SelectedIndex)];
            int ci = _cmbDrawColor.SelectedIndex;
            return new Map_DrawItem
            {
                Tool = tool, Camp = camp, Prefix = DrawPrefix(),
                Col = ci <= 0 ? Map_DrawItem.CampColor(camp) : DrawColors[ci],
                Dashed = _chkDrawDash.Checked, Filled = _chkDrawFill.Checked, Width = (int)_numDrawWidth.Value
            };
        }

        private void OnDrawClicked(double x, double y, double metersPerPixel)
        {
            switch (_drawTool)
            {
                case "select":
                    break;          // le choix se fait au bouton enfoncé (OnDrawDragStart)

                case "erase":
                    EraseDrawAt(x, y, metersPerPixel);
                    break;

                case "line":
                case "polygon":
                    if (_drawCur == null) { SelectDraw(null); _drawCur = NewDrawItem(_drawTool); }
                    _drawCur.Points.Add(new[] { x, y });
                    RefreshDraft();
                    break;

                case "circle":
                    if (_drawCur == null)
                    {
                        SelectDraw(null);
                        _drawCur = NewDrawItem("circle");
                        _drawCur.Points.Add(new[] { x, y });
                        RefreshDraft();
                    }
                    else
                    {
                        double dx = x - _drawCur.Points[0][0], dy = y - _drawCur.Points[0][1];
                        double r = Math.Sqrt(dx * dx + dy * dy);
                        if (r < 1) return;
                        _drawCur.Radius = Math.Round(r);
                        CommitDraw(_drawCur);
                    }
                    break;

                case "text":
                    {
                        string txt;
                        if (!AskText("Text", "Text to show on the map:", "", out txt) || txt == "") return;
                        Map_DrawItem it = NewDrawItem("text");
                        it.Points.Add(new[] { x, y });
                        it.Text = txt;
                        CommitDraw(it);
                        break;
                    }

                case "marker":
                    {
                        string txt;
                        if (!AskText("Marker", "Marker name (can be empty):", "", out txt)) return;
                        Map_DrawItem it = NewDrawItem("marker");
                        it.Points.Add(new[] { x, y });
                        it.Text = txt;
                        CommitDraw(it);
                        break;
                    }
            }
        }

        private void OnDrawMoved(double x, double y)
        {
            _drawMx = x; _drawMy = y; _drawHasMouse = true;
            if (_drawCur != null) RefreshDraft();           // le trait suit la souris
            if (_drawTool == "select") UpdateSelectCursor(x, y);
        }

        // Mètres par pixel de la carte
        private double DrawMetersPerPixel()
        {
            double x0, y0, x1, y1;
            _view.ToWorld(0, 0, out x0, out y0);
            _view.ToWorld(1, 0, out x1, out y1);
            double d = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
            return d > 1e-9 ? d : 1;
        }

        // Outil Select : la souris change de forme selon ce qu'elle touche
        //   flèche = rien, croix à 4 flèches = une forme (la tirer), main = un point ou la poignée du rayon (le tirer), croix = Ctrl + bord (ajouter un point)
        private void UpdateSelectCursor(double x, double y)
        {
            double tol = 10 * DrawMetersPerPixel();
            Cursor c = Cursors.Arrow;
            bool ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;

            if (_drawSel != null && DrawShown(_drawSel))
            {
                int h = _drawSel.HitHandle(x, y, tol);
                double[] pr;
                if (h == -2) c = Cursors.SizeWE;
                else if (h >= 0) c = Cursors.Hand;
                else if (ctrl && _drawSel.NearestSegment(x, y, tol, out pr) >= 0) c = Cursors.Cross;
                else if (PickDraw(x, y, tol) != null) c = Cursors.SizeAll;
            }
            else if (PickDraw(x, y, tol) != null) c = Cursors.SizeAll;

            if (_view.Cursor != c) _view.Cursor = c;
        }

        // Clic droit : outil Select = menu de ce qui est sous la souris ; autres outils = termine la forme en cours
        private void OnDrawRightClick()
        {
            if (_drawTool != "select") { FinishDrawCur(); return; }
            if (!_drawHasMouse) return;

            double tol = 10 * DrawMetersPerPixel();
            double x = _drawMx, y = _drawMy;

            // 1) un point de la forme choisie : on choisit CE point seulement
            if (_drawSel != null && DrawShown(_drawSel))
            {
                int h = _drawSel.HitHandle(x, y, tol);
                if (h >= 0)
                {
                    _drawSelPt = h;
                    RefreshDraft();
                    ShowDrawMenu(x, y, h, -1);
                    return;
                }
                // 2) un bord de la forme choisie : on peut y ajouter un point
                double[] pr;
                int seg = _drawSel.NearestSegment(x, y, tol, out pr);
                if (seg >= 0)
                {
                    ShowDrawMenu(x, y, -1, seg);
                    return;
                }
            }

            // 3) une forme : on la choisit
            Map_DrawItem hit = PickDraw(x, y, tol);
            if (hit != null && !ReferenceEquals(hit, _drawSel))
            {
                SelectDraw(hit);
                RefreshDraft();
            }
            ShowDrawMenu(x, y, -1, -1);
        }

        // Le menu du clic droit. point >= 0 : sur un point ; seg >= 0 : sur un bord ; sinon sur une forme ou sur le vide.
        private void ShowDrawMenu(double x, double y, int point, int seg)
        {
            _drawMenu.Items.Clear();

            if (point >= 0)
            {
                var del = new ToolStripMenuItem("Delete this point") { Enabled = _drawSel.CanRemovePoint };
                if (!_drawSel.CanRemovePoint) del.ToolTipText = "A line needs at least 2 points, a polygon at least 3.";
                del.Click += (s, e) => DeleteSelectedPoint();
                _drawMenu.Items.Add(del);
                _drawMenu.Items.Add(new ToolStripSeparator());
            }
            else if (seg >= 0)
            {
                var add = new ToolStripMenuItem("Add a point here");
                add.Click += (s, e) =>
                {
                    double[] pr;
                    int sg = _drawSel == null ? -1 : _drawSel.NearestSegment(x, y, 1e9, out pr);
                    if (sg < 0) return;
                    _drawSel.Points.Insert(sg + 1, new[] { x, y });
                    _drawSelPt = sg + 1;
                    DrawChanged();
                };
                _drawMenu.Items.Add(add);
                _drawMenu.Items.Add(new ToolStripSeparator());
            }

            if (_drawSel != null)
            {
                var cut = new ToolStripMenuItem("Cut");
                cut.Click += (s, e) => { CopyDraw(); DeleteSelectedDraw(); };
                var copy = new ToolStripMenuItem("Copy");
                copy.Click += (s, e) => CopyDraw();
                _drawMenu.Items.Add(cut);
                _drawMenu.Items.Add(copy);
            }
            var paste = new ToolStripMenuItem("Paste here") { Enabled = _drawClip != null };
            paste.Click += (s, e) => PasteDraw();
            _drawMenu.Items.Add(paste);

            if (_drawSel != null)
            {
                _drawMenu.Items.Add(new ToolStripSeparator());
                var delAll = new ToolStripMenuItem("Delete this drawing");
                delAll.Click += (s, e) => DeleteSelectedDraw();
                _drawMenu.Items.Add(delAll);
            }

            _drawMenu.Show(Cursor.Position);
        }

        // Retire le point choisi (outil Select : clic sur un point, puis Suppr ou clic droit)
        private void DeleteSelectedPoint()
        {
            if (_drawSel == null || _drawSelPt < 0 || _drawSelPt >= _drawSel.Points.Count) return;
            if (!_drawSel.CanRemovePoint)
            {
                _lblStatus.Text = "A line needs at least 2 points, a polygon at least 3. Delete the whole drawing instead.";
                return;
            }
            _drawSel.Points.RemoveAt(_drawSelPt);
            _drawSelPt = -1;
            DrawChanged();
        }

        // Clic droit ou Entrée : la ligne / le polygone en cours est terminé (assez de points), sinon abandonné
        private void FinishDrawCur()
        {
            if (_drawCur == null) return;
            int need = _drawCur.Tool == "polygon" ? 3 : 2;
            if ((_drawCur.Tool == "line" || _drawCur.Tool == "polygon") && _drawCur.Points.Count >= need)
                CommitDraw(_drawCur);
            else
            {
                _drawCur = null;
                RefreshDraft();
            }
        }

        private void OnDrawKey(Keys key)
        {
            bool ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
            if (ctrl && key == Keys.C) { CopyDraw(); return; }
            if (ctrl && key == Keys.X) { CopyDraw(); DeleteSelectedDraw(); return; }
            if (ctrl && key == Keys.V) { PasteDraw(); return; }

            if (key == Keys.Escape)
            {
                if (_drawCur != null) { _drawCur = null; RefreshDraft(); }
                else if (_drawSelPt >= 0) { _drawSelPt = -1; RefreshDraft(); }
                else if (_drawSel != null) { SelectDraw(null); RefreshDraft(); }
                else SetDrawTool("");
            }
            else if (key == Keys.Enter) FinishDrawCur();
            else if (key == Keys.Delete && _drawCur == null) { if (_drawSelPt >= 0) DeleteSelectedPoint(); else DeleteSelectedDraw(); }
            else if (key == Keys.Back && _drawTool != "select") UndoDraw();
        }

        private void CommitDraw(Map_DrawItem it)
        {
            _drawItems.Add(it);
            _drawCur = null;
            SelectDraw(it);         // la forme qui vient d'être faite est choisie : on peut la copier, la changer, la supprimer
            DrawChanged();
        }

        // ---- Copier / coller (Ctrl+C, Ctrl+X, Ctrl+V : la copie reste dans le programme, pas dans le presse-papiers de Windows) ----

        private void CopyDraw()
        {
            if (_drawSel == null) return;
            _drawClip = _drawSel.Clone();
            _lblStatus.Text = "Drawing copied. Ctrl+V pastes it where the mouse is (even on another map).";
        }

        private void PasteDraw()
        {
            if (_drawClip == null) return;
            Map_DrawItem it = _drawClip.Clone();
            it.Prefix = DrawPrefix();

            // posée sous la souris (sinon un peu décalée)
            double[] anchor = it.Points.Count > 0 ? it.Points[0] : new double[] { 0, 0 };
            if (_drawHasMouse) it.MoveBy(_drawMx - anchor[0], _drawMy - anchor[1]);
            else it.MoveBy(30 * DrawMetersPerPixel(), 30 * DrawMetersPerPixel());

            if (_drawTool != "select") SetDrawTool("select");
            _drawItems.Add(it);
            SelectDraw(it);
            DrawChanged();
            _lblStatus.Text = "Drawing pasted.";
        }

        // Les touches Ctrl+C / Ctrl+X / Ctrl+V / Suppr marchent même si le focus est sur un bouton du panneau (et pas sur la carte)
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (CtrlZUndoMove(keyData)) return true;          // Ctrl+Z : déplacements de waypoints (Map_UI_Form.Group.cs)

            if (CtrlZUndoRemove(keyData)) return true;          // Ctrl+Z : suppressions / désactivations de vols (carte de mission)

            if (_drawTool != "" && _drawCur == null)
            {
                Control ac = ActiveControl;
                if (ac == null || ac == _view || ac is ButtonBase)
                {
                    if (keyData == (Keys.Control | Keys.C) && _drawSel != null) { CopyDraw(); return true; }
                    if (keyData == (Keys.Control | Keys.X) && _drawSel != null) { CopyDraw(); DeleteSelectedDraw(); return true; }
                    if (keyData == (Keys.Control | Keys.V) && _drawClip != null) { PasteDraw(); return true; }
                    if (keyData == Keys.Delete && _drawSel != null) { if (_drawSelPt >= 0) DeleteSelectedPoint(); else DeleteSelectedDraw(); return true; }
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---- Outil Select : choisir, déplacer, changer ----

        // La forme montrée la plus proche du point, si elle est assez près
        private Map_DrawItem PickDraw(double x, double y, double tol)
        {
            double best = double.MaxValue;
            Map_DrawItem hit = null;
            for (int i = _drawItems.Count - 1; i >= 0; i--)         // la dernière dessinée (dessus) d'abord
            {
                if (!DrawShown(_drawItems[i])) continue;
                double d = _drawItems[i].Distance(x, y);
                if (d < best) { best = d; hit = _drawItems[i]; }
            }
            return hit != null && best <= tol ? hit : null;
        }

        // Choisit une forme (null = aucune) : les réglages du panneau prennent ses valeurs
        private void SelectDraw(Map_DrawItem it)
        {
            if (!ReferenceEquals(it, _drawSel)) _drawSelPt = -1;
            _drawSel = it;
            if (it != null)
            {
                _drawSync = true;
                _cmbDrawCamp.SelectedIndex = Math.Max(0, Array.IndexOf(DrawCamps, it.Camp));
                int ci = 0;
                if (it.Col.ToArgb() != Map_DrawItem.CampColor(it.Camp).ToArgb())
                {
                    ci = -1;
                    for (int i = 1; i < DrawColors.Length; i++)
                        if (DrawColors[i].ToArgb() == it.Col.ToArgb()) ci = i;
                }
                _cmbDrawColor.SelectedIndex = ci;       // -1 : couleur qui n'est pas dans la liste (on ne la change pas tant qu'on ne touche pas à la liste)
                _numDrawWidth.Value = Math.Max(1, Math.Min(12, it.Width));
                _chkDrawDash.Checked = it.Dashed;
                _chkDrawFill.Checked = it.Filled;
                _drawSync = false;
            }
            UpdateDrawInfo();
        }

        private bool OnDrawDragStart(double x, double y, double metersPerPixel)
        {
            if (_drawTool != "select") return false;
            double tol = 10 * metersPerPixel;
            _dragMode = 0;
            _dragMoved = false;

            // 1) une poignée de la forme déjà choisie
            if (_drawSel != null && DrawShown(_drawSel))
            {
                int h = _drawSel.HitHandle(x, y, tol);
                if (h == -2) _dragMode = 3;
                else if (h >= 0) { _dragMode = 2; _dragIdx = h; _drawSelPt = h; RefreshDraft(); }       // clic sur un point : il est choisi (rouge), on peut le tirer
            }

            // 1b) Ctrl + clic sur un bord de la forme choisie : un point est ajouté là, et on le tire
            if (_dragMode == 0 && _drawSel != null && DrawShown(_drawSel) && (Control.ModifierKeys & Keys.Control) == Keys.Control)
            {
                double[] pr;
                int seg = _drawSel.NearestSegment(x, y, tol, out pr);
                if (seg >= 0)
                {
                    _drawSel.Points.Insert(seg + 1, pr);
                    _dragMode = 2;
                    _dragIdx = seg + 1;
                    _drawSelPt = seg + 1;
                    DrawChanged();
                }
            }

            // 2) sinon la forme sous la souris : elle est choisie, et on peut la tirer
            if (_dragMode == 0)
            {
                Map_DrawItem hit = PickDraw(x, y, tol);
                SelectDraw(hit);
                _drawSelPt = -1;
                RefreshDraft();
                if (hit == null) return false;
                _dragMode = 1;
            }

            _dragX = x; _dragY = y;
            _dragTol = 3 * metersPerPixel;      // en dessous de 3 pixels, c'est un clic, pas un déplacement
            return true;
        }

        private void OnDrawDragMove(double x, double y)
        {
            if (_drawSel == null || _dragMode == 0) return;
            if (!_dragMoved)
            {
                double sx = x - _dragX, sy = y - _dragY;
                if (Math.Sqrt(sx * sx + sy * sy) < _dragTol) return;
            }

            if (_dragMode == 1) _drawSel.MoveBy(x - _dragX, y - _dragY);
            else if (_dragMode == 2) { _drawSel.Points[_dragIdx][0] = x; _drawSel.Points[_dragIdx][1] = y; }
            else if (_dragMode == 3)
            {
                double dx = x - _drawSel.Points[0][0], dy = y - _drawSel.Points[0][1];
                _drawSel.Radius = Math.Max(1, Math.Round(Math.Sqrt(dx * dx + dy * dy)));
            }
            _dragX = x; _dragY = y;
            _dragMoved = true;
            RefreshDraft();
        }

        private void OnDrawDragEnd()
        {
            bool moved = _dragMoved;
            _dragMode = 0;
            _dragMoved = false;
            if (moved) DrawChanged();
        }

        // Un réglage du panneau a changé : si une forme est choisie, elle le suit
        private void DrawPropChanged(string what)
        {
            if (_drawSync || _drawSel == null) return;
            Map_DrawItem it = _drawSel;

            switch (what)
            {
                case "camp":
                    {
                        bool sideColor = it.Col.ToArgb() == Map_DrawItem.CampColor(it.Camp).ToArgb();
                        it.Camp = DrawCamps[Math.Max(0, _cmbDrawCamp.SelectedIndex)];
                        if (sideColor) it.Col = Map_DrawItem.CampColor(it.Camp);
                        break;
                    }
                case "color":
                    {
                        int ci = _cmbDrawColor.SelectedIndex;
                        if (ci < 0) return;
                        it.Col = ci == 0 ? Map_DrawItem.CampColor(it.Camp) : DrawColors[ci];
                        break;
                    }
                case "width": it.Width = (int)_numDrawWidth.Value; break;
                case "dash": it.Dashed = _chkDrawDash.Checked; break;
                case "fill": it.Filled = _chkDrawFill.Checked; break;
            }
            DrawChanged();
        }

        private void DeleteSelectedDraw()
        {
            if (_drawSel == null) return;
            _drawItems.Remove(_drawSel);
            SelectDraw(null);
            DrawChanged();
        }

        private void EditSelectedText()
        {
            if (_drawSel == null || (_drawSel.Tool != "text" && _drawSel.Tool != "marker")) return;
            string txt;
            if (!AskText(_drawSel.Tool == "text" ? "Text" : "Marker", "Text:", _drawSel.Text, out txt)) return;
            if (_drawSel.Tool == "text" && txt == "") return;
            _drawSel.Text = txt;
            DrawChanged();
        }

        // ---- Gomme, annuler, tout effacer ----

        private void EraseDrawAt(double x, double y, double metersPerPixel)
        {
            Map_DrawItem hit = PickDraw(x, y, 10 * metersPerPixel);
            if (hit == null) return;

            _drawItems.Remove(hit);
            if (ReferenceEquals(hit, _drawSel)) SelectDraw(null);
            DrawChanged();
        }

        private void UndoDraw()
        {
            if (_drawCur != null && _drawCur.Points.Count > 0)
            {
                if (_drawCur.Tool == "circle") _drawCur = null;
                else
                {
                    _drawCur.Points.RemoveAt(_drawCur.Points.Count - 1);
                    if (_drawCur.Points.Count == 0) _drawCur = null;
                }
                RefreshDraft();
                return;
            }
            if (_drawItems.Count == 0) return;

            if (ReferenceEquals(_drawItems[_drawItems.Count - 1], _drawSel)) SelectDraw(null);
            _drawItems.RemoveAt(_drawItems.Count - 1);
            DrawChanged();
        }

        private void ClearDraw()
        {
            if (_drawItems.Count == 0 && _drawCur == null) return;
            if (MessageBox.Show(this, "Delete all " + _drawItems.Count + " drawings?", "Drawing tools", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

            _drawItems.Clear();
            _drawCur = null;
            SelectDraw(null);
            DrawChanged();
        }

        // ---- Envoi à la carte ----

        private void RefreshDraft()
        {
            var list = new List<Map_Drawing>();
            foreach (Map_DrawItem it in _drawItems)
            {
                if (!DrawShown(it)) continue;
                if (ReferenceEquals(it, _drawSel)) list.AddRange(it.SelectionUnder());
                list.AddRange(it.ToDrawings(false, 0, 0));
            }
            if (_drawSel != null && DrawShown(_drawSel)) list.AddRange(_drawSel.SelectionOver(_drawSelPt));
            if (_drawCur != null && _drawHasMouse) list.AddRange(_drawCur.ToDrawings(true, _drawMx, _drawMy));
            _view.SetDrawings("draft", list);
        }

        // Petite fenêtre : une ligne de texte. false = annulé.
        private bool AskText(string title, string label, string initial, out string text)
        {
            text = "";
            using (var dlg = new Form())
            {
                dlg.Text = title;
                dlg.StartPosition = FormStartPosition.CenterParent;
                dlg.FormBorderStyle = FormBorderStyle.FixedDialog;
                dlg.MinimizeBox = false;
                dlg.MaximizeBox = false;
                dlg.ShowInTaskbar = false;
                dlg.ClientSize = new Size(360, 100);

                var lbl = new Label { Text = label, Location = new Point(10, 10), AutoSize = true };
                var box = new TextBox { Location = new Point(10, 34), Width = 340, Text = initial };
                var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(194, 64), Size = new Size(75, 26) };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(275, 64), Size = new Size(75, 26) };
                dlg.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
                dlg.AcceptButton = ok;
                dlg.CancelButton = cancel;

                if (dlg.ShowDialog(this) != DialogResult.OK) return false;
                text = box.Text.Trim();
                return true;
            }
        }
    }
}
