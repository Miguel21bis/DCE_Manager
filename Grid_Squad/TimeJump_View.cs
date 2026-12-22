using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Onglet "Time jump" : date actuelle de la campagne, dates attendues par les triggers (Return.DatePassed),
    // et un bouton ⏭ pour sauter à une date puis générer la mission suivante (SkipMission).
    // Le saut lui-même (avertissement, sauvegarde, conf_mod, SkipMission) est fait par ucCampaign (DoTimeJump) :
    // cette vue ne fait que montrer et prévenir (événement JumpRequested).
    //
    // Mécanisme du saut = la case "Apply this date to next mission" de la Config (onglet Date) :
    //   Init\conf_mod.lua, mission_ini.current_date = { day, month, year, setDateInNextMission = true }
    //   BAT_SkipMission.lua applique la date (l'heure ne change pas) et rejoue les triggers.
    //   ATTENTION : BAT_SkipMission ne remet setDateInNextMission à false QU'EN MÉMOIRE -> ClearDateFlag le fait sur le disque.

    // Un jalon : une date attendue par un ou plusieurs triggers
    public class TimeJump_Milestone
    {
        public DateTime Date;
        public List<string> Triggers = new List<string>();
        public bool OtherConditions;        // au moins un de ces triggers teste autre chose que la date (étoile * dans l'affichage)
    }

    // Lecture / écriture des données
    public static class TimeJump_Data
    {
        // "not Return.DatePassed(...)" veut dire "avant la date" : ce n'est pas un jalon à atteindre, on l'ignore
        private static readonly Regex RxDatePassed = new Regex(
            @"(?<!\bnot\s+)Return\.DatePassed\s*\(\s*(\d{4})\s*,\s*(\d{1,2})\s*,\s*(\d{1,2})\s*\)", RegexOptions.Compiled);

        private static readonly Regex RxWords = new Regex(@"\b(and|or|not)\b", RegexOptions.Compiled);

        // Date actuelle : Active\camp_status.lua (camp.date) si la campagne a déjà une mission, sinon la date de départ (Init\camp_init.lua)
        public static bool ReadCurrentDate(string campaign, out DateTime date)
        {
            date = DateTime.MinValue;

            string folder = DcemLua.CampaignPath(campaign);
            string[] files =
            {
                System.IO.Path.Combine(folder, "Active", "camp_status.lua"),
                System.IO.Path.Combine(folder, "Init", "camp_init.lua")
            };

            foreach (string f in files)
            {
                if (File.Exists(f) && TryReadCampDate(f, out date))
                    return true;
            }

            date = DateTime.MinValue;
            return false;
        }

        private static bool TryReadCampDate(string path, out DateTime date)
        {
            date = DateTime.MinValue;

            try
            {
                using (Lua lua = new Lua())
                {
                    lua.DoString("os = nil io = nil debug = nil dofile = nil loadfile = nil require = nil");
                    lua.DoFile(path);

                    LuaTable camp = lua["camp"] as LuaTable;
                    if (camp == null) return false;

                    LuaTable d = camp["date"] as LuaTable;
                    if (d == null) return false;

                    return TryDate((int)Num(d["year"]), (int)Num(d["month"]), (int)Num(d["day"]), out date);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("TimeJump | date unreadable in " + path + " : " + ex.Message);
                return false;
            }
        }

        private static double Num(object v)
        {
            if (v is double) return (double)v;
            if (v is long) return (long)v;
            if (v is int) return (int)v;
            return 0;
        }

        private static bool TryDate(int y, int m, int d, out DateTime date)
        {
            date = DateTime.MinValue;

            if (y < 1753 || y > 9998 || m < 1 || m > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
                return false;

            date = new DateTime(y, m, d);
            return true;
        }

        // Les jalons : toutes les dates de Return.DatePassed trouvées dans les conditions de camp_triggers_init.lua, triées, regroupées par date.
        // error reste null si tout va bien (pas de fichier de triggers = pas d'erreur, juste une liste vide).
        public static List<TimeJump_Milestone> ReadMilestones(string campaign, out string error)
        {
            error = null;

            var byDate = new SortedDictionary<DateTime, TimeJump_Milestone>();
            CampTriggersFile file = CampTriggersFile.Load(campaign);

            if (file.LoadError != null)
            {
                if (File.Exists(file.FilePath))
                    error = file.LoadError;

                return new List<TimeJump_Milestone>();
            }

            foreach (CampTrigger t in file.Triggers)
            {
                if (!t.HasCondition)
                    continue;

                string cond = t.Condition ?? "";
                MatchCollection found = RxDatePassed.Matches(cond);

                if (found.Count == 0)
                    continue;

                // Reste-t-il autre chose que la (les) date(s) dans la condition ? (on enlève les dates, les and / or / not, les parenthèses)
                string rest = RxWords.Replace(RxDatePassed.Replace(cond, ""), "");
                bool others = Regex.IsMatch(rest, @"[A-Za-z0-9_]");

                foreach (Match m in found)
                {
                    DateTime date;

                    if (!TryDate(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), out date))
                        continue;

                    TimeJump_Milestone ms;

                    if (!byDate.TryGetValue(date, out ms))
                    {
                        ms = new TimeJump_Milestone { Date = date };
                        byDate[date] = ms;
                    }

                    string label = t.Name + (others ? " *" : "");

                    if (!ms.Triggers.Contains(label))
                        ms.Triggers.Add(label);

                    if (others)
                        ms.OtherConditions = true;
                }
            }

            return new List<TimeJump_Milestone>(byDate.Values);
        }

        // Décoche "Apply this date to next mission" (setDateInNextMission = false) dans Init\conf_mod.lua.
        // Appelée après chaque saut, que la mission ait été générée ou non : BAT_SkipMission ne le fait qu'en mémoire,
        // et sans ça le Skip suivant ramènerait la campagne à la même date.
        public static void ClearDateFlag(string campaignFolder)
        {
            try
            {
                string path = System.IO.Path.Combine(campaignFolder, "Init", "conf_mod.lua");
                if (!File.Exists(path)) return;

                string text = File.ReadAllText(path);
                string newText = Regex.Replace(text, @"(\bsetDateInNextMission\s*=\s*)true\b", "${1}false");

                if (newText != text)
                {
                    File.WriteAllText(path, newText);
                    FormUtils.LogRegister("TimeJump | setDateInNextMission put back to false in " + path);
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("TimeJump | setDateInNextMission NOT put back to false : " + ex.Message);
            }
        }
    }

    // Le dessin : date actuelle et choix libre d'une date en haut, puis une ligne de temps verticale avec une carte par date.
    // Contrôle maison (comme TriggerGraphView) : seules les cartes visibles sont dessinées ; au survol, seul le bouton survolé change.
    public class TimeJump_View : Control
    {
        // Le bouton ⏭ d'une carte ou le bouton du choix libre : la date demandée. ucCampaign fait le reste.
        public event Action<DateTime> JumpRequested;

        private bool _hasCurrent;
        private DateTime _current;
        private bool _showMilestones;                   // false = joueur : seulement le choix libre (les dates des triggers révèlent le scénario)
        private List<TimeJump_Milestone> _items = new List<TimeJump_Milestone>();
        private string _message = "";
        private bool _anyOthers;
        private int _nextIndex = -1;                    // première date encore à venir (-1 = aucune)
        private int _hover = -1;                        // carte dont le bouton ⏭ est sous la souris (-1 = aucune)

        private int[] _tops = new int[0];               // haut de chaque carte, dans la zone qui défile
        private int[] _heights = new int[0];
        private int _contentH;

        private readonly VScrollBar _bar = new VScrollBar { Visible = false };
        private readonly DateTimePicker _picker = new DateTimePicker();
        private readonly Button _jumpButton = new Button();
        private readonly ToolTip _tip = new ToolTip { AutoPopDelay = 15000 };

        private readonly Font _fontCaption;
        private readonly Font _fontBig;
        private readonly Font _fontDate;
        private readonly Font _fontText;
        private readonly Font _fontSmall;
        private readonly Font _fontIcon;

        private const int MaxNames = 6;                 // au-delà : "+ N more"
        private const string SkipIcon = "⏭";       // ⏭ comme dans la grille des campagnes

        // Les couleurs sont toutes ici (couleurs système, jamais de blanc pur) : pratique le jour où il y aura des thèmes
        private static Color ColBack { get { return SystemColors.Control; } }
        private static Color ColCard { get { return Blend(SystemColors.Control, SystemColors.Window, 0.4f); } }
        private static Color ColCardPast { get { return Blend(SystemColors.Control, SystemColors.ControlDark, 0.12f); } }
        private static Color ColBorder { get { return Blend(SystemColors.Control, SystemColors.ControlDark, 0.55f); } }
        private static Color ColBorderPast { get { return Blend(SystemColors.Control, SystemColors.ControlDark, 0.3f); } }
        private static Color ColAccent { get { return SystemColors.Highlight; } }
        private static Color ColAccentHover { get { return Blend(SystemColors.Highlight, SystemColors.ControlText, 0.25f); } }
        private static Color ColOnAccent { get { return SystemColors.HighlightText; } }
        private static Color ColText { get { return SystemColors.ControlText; } }
        private static Color ColMuted { get { return SystemColors.GrayText; } }

        public TimeJump_View()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

            string family = SystemFonts.MessageBoxFont.FontFamily.Name;
            _fontCaption = new Font(family, 8f, FontStyle.Bold);
            _fontBig = new Font(family, 20f, FontStyle.Bold);
            _fontDate = new Font(family, 10.5f, FontStyle.Bold);
            _fontText = new Font(family, 9f);
            _fontSmall = new Font(family, 8f);
            _fontIcon = new Font("Segoe UI Symbol", 11f, FontStyle.Bold);

            // Choix libre d'une date (même sans trigger daté)
            _picker.Format = DateTimePickerFormat.Custom;
            _picker.CustomFormat = "dddd d MMMM yyyy";
            _picker.ValueChanged += (s, e) => UpdateJumpButton();

            _jumpButton.Text = SkipIcon + "  Jump";
            _jumpButton.Font = new Font("Segoe UI Symbol", 9f);
            _jumpButton.Click += (s, e) => RequestJump(_picker.Value.Date);

            _tip.SetToolTip(_picker, "Choose a later date. Earlier dates are closed: you cannot go back in time.");
            _tip.SetToolTip(_jumpButton, "Jump to the chosen date, then make the next mission (SkipMission).\nThe triggers are checked with the new date.");

            Controls.Add(_bar);
            Controls.Add(_picker);
            Controls.Add(_jumpButton);

            _bar.ValueChanged += (s, e) => Invalidate();
            MouseEnter += (s, e) => { if (!_picker.Focused) Focus(); };     // pour que la molette marche sans clic
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fontCaption.Dispose();
                _fontBig.Dispose();
                _fontDate.Dispose();
                _fontText.Dispose();
                _fontSmall.Dispose();
                _fontIcon.Dispose();
                _jumpButton.Font.Dispose();
                _tip.Dispose();
            }

            base.Dispose(disposing);
        }

        private void RequestJump(DateTime date)
        {
            if (JumpRequested != null)
                JumpRequested(date);
        }

        // ----------------------------------------------------------------------------------------
        //  Données
        // ----------------------------------------------------------------------------------------

        public void SetData(bool hasCurrent, DateTime current, bool showMilestones, List<TimeJump_Milestone> items, string error)
        {
            _hasCurrent = hasCurrent;
            _current = current.Date;
            _showMilestones = showMilestones;
            _items = showMilestones && items != null ? items : new List<TimeJump_Milestone>();
            _hover = -1;

            // Tout de suite après la liste : régler le calendrier (plus bas) provoque un dessin immédiat,
            // qui doit trouver une position (_tops) pour chaque date
            ComputeLayout();

            _anyOthers = false;
            _nextIndex = -1;

            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].OtherConditions)
                    _anyOthers = true;

                if (_nextIndex < 0 && hasCurrent && !IsPast(i))
                    _nextIndex = i;
            }

            if (!showMilestones)
                _message = "Choose a date above, then click Jump to move the campaign forward in time.";
            else if (error != null)
                _message = "The triggers could not be read: " + error;
            else if (_items.Count == 0)
                _message = "No trigger waits for a date in this campaign.\nYou can still jump with the date above.";
            else
                _message = "";

            // Le calendrier : il commence à la date actuelle (impossible de revenir en arrière)
            _picker.MinDate = DateTimePicker.MinimumDateTime;
            _picker.Value = hasCurrent ? _current : DateTime.Today;
            if (hasCurrent)
                _picker.MinDate = _current;

            _picker.Enabled = hasCurrent;
            UpdateJumpButton();

            PlaceControls();
            UpdateScroll();

            // On ouvre la liste sur la prochaine date (avec un peu de la précédente au-dessus)
            if (_bar.Visible && _nextIndex > 0)
            {
                int max = _bar.Maximum - _bar.LargeChange + 1;
                _bar.Value = Math.Max(0, Math.Min(max, _tops[_nextIndex] - S(60)));
            }

            Invalidate();
        }

        private void UpdateJumpButton()
        {
            _jumpButton.Enabled = _hasCurrent && _picker.Value.Date > _current;
        }

        private bool IsPast(int index)
        {
            return _hasCurrent && _items[index].Date.Date <= _current;
        }

        // ----------------------------------------------------------------------------------------
        //  Mise en page
        // ----------------------------------------------------------------------------------------

        private int S(int px)
        {
            return (int)Math.Round(px * DeviceDpi / 96.0);
        }

        private int HeaderH { get { return _showMilestones ? S(152) : S(128); } }
        private int FooterH { get { return _anyOthers ? S(24) : 0; } }

        private void ComputeLayout()
        {
            _tops = new int[_items.Count];
            _heights = new int[_items.Count];

            int y = S(10);

            for (int i = 0; i < _items.Count; i++)
            {
                int n = _items[i].Triggers.Count;
                int lines = Math.Min(n, MaxNames) + (n > MaxNames ? 1 : 0);

                _tops[i] = y;
                _heights[i] = Math.Max(S(58), S(10) + S(24) + lines * S(18) + S(10));
                y += _heights[i] + S(10);
            }

            _contentH = y;
        }

        // Le calendrier et son bouton, sous la date actuelle
        private void PlaceControls()
        {
            int top = S(94);

            _picker.Bounds = new Rectangle(S(16), top, S(230), _picker.PreferredSize.Height);
            _jumpButton.Bounds = new Rectangle(_picker.Right + S(8), top - 1, S(90), _picker.Height + 2);
        }

        private void UpdateScroll()
        {
            int view = ClientSize.Height - HeaderH - FooterH;
            int barW = SystemInformation.VerticalScrollBarWidth;

            if (view > 0 && _contentH > view)
            {
                _bar.Bounds = new Rectangle(ClientSize.Width - barW, HeaderH, barW, view);
                _bar.Minimum = 0;
                _bar.Maximum = _contentH;
                _bar.SmallChange = S(30);
                _bar.LargeChange = view;
                _bar.Visible = true;

                int max = _bar.Maximum - _bar.LargeChange + 1;
                if (_bar.Value > max)
                    _bar.Value = Math.Max(0, max);
            }
            else
            {
                _bar.Visible = false;
                _bar.Value = 0;
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ComputeLayout();
            PlaceControls();
            UpdateScroll();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (!_bar.Visible)
                return;

            int max = _bar.Maximum - _bar.LargeChange + 1;
            int v = _bar.Value - Math.Sign(e.Delta) * S(48);
            _bar.Value = Math.Max(0, Math.Min(max, v));
        }

        // ----------------------------------------------------------------------------------------
        //  Boutons ⏭ des cartes (dessinés) : survol et clic
        // ----------------------------------------------------------------------------------------

        private int ListWidth { get { return ClientSize.Width - (_bar.Visible ? _bar.Width : 0); } }

        private Rectangle ListRect
        {
            get { return new Rectangle(0, HeaderH, ListWidth, Math.Max(0, ClientSize.Height - HeaderH - FooterH)); }
        }

        private Rectangle CardRect(int i)
        {
            int scroll = _bar.Visible ? _bar.Value : 0;
            int left = S(46);
            int right = ListWidth - S(14);

            return new Rectangle(left, HeaderH + _tops[i] - scroll, Math.Max(S(40), right - left), _heights[i]);
        }

        private Rectangle ButtonRect(Rectangle card)
        {
            int size = S(34);
            return new Rectangle(card.Right - S(12) - size, card.Top + (card.Height - size) / 2, size, size);
        }

        // Index de la carte dont le bouton ⏭ est sous ce point (-1 = aucun). Les dates passées n'ont pas de bouton.
        private int HitButton(Point p)
        {
            if (!_hasCurrent || _tops.Length != _items.Count || !ListRect.Contains(p))
                return -1;

            for (int i = 0; i < _items.Count; i++)
            {
                if (!IsPast(i) && ButtonRect(CardRect(i)).Contains(p))
                    return i;
            }

            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            int hit = HitButton(e.Location);
            if (hit == _hover)
                return;

            _hover = hit;
            Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
            _tip.SetToolTip(this, hit >= 0 ? "Jump to " + _items[hit].Date.ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ", then make the next mission (SkipMission)." : "");
            Invalidate(ListRect);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);

            if (_hover >= 0)
            {
                _hover = -1;
                Cursor = Cursors.Default;
                Invalidate(ListRect);
            }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);

            if (e.Button != MouseButtons.Left)
                return;

            int hit = HitButton(e.Location);
            if (hit >= 0)
                RequestJump(_items[hit].Date);
        }

        // ----------------------------------------------------------------------------------------
        //  Dessin
        // ----------------------------------------------------------------------------------------

        // PreserveGraphicsClipping : sans lui TextRenderer écrit par-dessus le bas de la liste (la légende)
        private const TextFormatFlags Line = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis
            | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping;

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.Clear(ColBack);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int width = ListWidth;

            DrawHeader(g, width);

            Rectangle list = ListRect;

            if (_items.Count == 0 || _tops.Length != _items.Count)
            {
                TextRenderer.DrawText(g, _message, _fontText, new Rectangle(list.X + S(20), list.Y, list.Width - S(40), list.Height),
                    ColMuted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
            else
            {
                GraphicsState state = g.Save();
                g.SetClip(list);
                DrawTimeline(g, list, width);
                g.Restore(state);
            }

            if (_anyOthers)
            {
                TextRenderer.DrawText(g, "* this trigger also tests something else than the date", _fontSmall,
                    new Rectangle(S(16), ClientSize.Height - FooterH, width - S(32), FooterH), ColMuted, Line);
            }
        }

        private void DrawHeader(Graphics g, int width)
        {
            TextRenderer.DrawText(g, "CAMPAIGN DATE", _fontCaption, new Rectangle(S(16), S(12), width - S(32), S(16)), ColMuted, Line);

            string big = _hasCurrent ? _current.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture) : "Unknown";
            TextRenderer.DrawText(g, big, _fontBig, new Rectangle(S(16), S(28), width - S(32), S(36)), _hasCurrent ? ColText : ColMuted, Line);

            string jumpCaption = _hasCurrent ? "JUMP TO ANOTHER DATE" : "JUMP TO ANOTHER DATE  (the campaign date could not be read)";
            TextRenderer.DrawText(g, jumpCaption, _fontCaption, new Rectangle(S(16), S(74), width - S(32), S(16)), ColMuted, Line);

            if (_showMilestones)
                TextRenderer.DrawText(g, "DATES THAT TRIGGER SOMETHING", _fontCaption, new Rectangle(S(16), S(132), width - S(32), S(16)), ColMuted, Line);

            using (var pen = new Pen(ColBorderPast))
                g.DrawLine(pen, S(16), HeaderH - 1, width - S(16), HeaderH - 1);
        }

        private void DrawTimeline(Graphics g, Rectangle list, int width)
        {
            int lineX = S(26);

            // La ligne verticale, du premier au dernier point
            if (_items.Count > 1)
            {
                int firstDot = CardRect(0).Top + S(22);
                int lastDot = CardRect(_items.Count - 1).Top + S(22);

                using (var pen = new Pen(ColBorder, 2f))
                    g.DrawLine(pen, lineX, firstDot, lineX, lastDot);
            }

            for (int i = 0; i < _items.Count; i++)
            {
                Rectangle card = CardRect(i);

                if (card.Bottom < list.Top || card.Top > list.Bottom)
                    continue;

                bool past = IsPast(i);
                bool next = i == _nextIndex;
                TimeJump_Milestone ms = _items[i];
                int dotY = card.Top + S(22);

                // le point sur la ligne de temps
                int size = next ? S(16) : S(12);
                Rectangle dot = new Rectangle(lineX - size / 2, dotY - size / 2, size, size);

                if (past)
                {
                    using (var fill = new SolidBrush(ColBack))
                    using (var pen = new Pen(ColMuted, 2f))
                    {
                        g.FillEllipse(fill, dot);
                        g.DrawEllipse(pen, dot);
                    }
                }
                else
                {
                    using (var fill = new SolidBrush(ColAccent))
                        g.FillEllipse(fill, dot);

                    if (next)
                    {
                        Rectangle ring = Rectangle.Inflate(dot, S(4), S(4));
                        using (var pen = new Pen(Color.FromArgb(90, ColAccent), 2f))
                            g.DrawEllipse(pen, ring);
                    }
                }

                // la carte
                using (GraphicsPath path = Round(new Rectangle(card.X, card.Y, card.Width - 1, card.Height - 1), S(8)))
                {
                    using (var fill = new SolidBrush(past ? ColCardPast : ColCard))
                        g.FillPath(fill, path);

                    using (var pen = new Pen(next ? ColAccent : (past ? ColBorderPast : ColBorder), next ? 2f : 1f))
                        g.DrawPath(pen, path);
                }

                // le bouton ⏭ (dates à venir seulement) : il prend la place à droite de la carte
                int textRight = card.Right - S(14);

                if (!past && _hasCurrent)
                {
                    Rectangle b = ButtonRect(card);
                    bool hover = i == _hover;

                    using (var fill = new SolidBrush(hover ? ColAccentHover : ColAccent))
                        g.FillEllipse(fill, b);

                    TextRenderer.DrawText(g, SkipIcon, _fontIcon, b, ColOnAccent,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.PreserveGraphicsClipping);

                    textRight = b.Left - S(10);
                }

                Color textColor = past ? ColMuted : ColText;
                int inner = card.X + S(14);
                int innerW = Math.Max(S(20), textRight - inner);

                // date à gauche, "dans N jours" à droite
                string rel = Relative(ms.Date, next, past);
                int relW = TextRenderer.MeasureText(g, rel, _fontSmall, new Size(S(400), S(20)), Line).Width;

                TextRenderer.DrawText(g, ms.Date.ToString("dddd d MMMM yyyy", CultureInfo.InvariantCulture), _fontDate,
                    new Rectangle(inner, card.Top + S(10), Math.Max(S(20), innerW - relW - S(8)), S(24)), textColor, Line);

                TextRenderer.DrawText(g, rel, _fontSmall, new Rectangle(textRight - relW, card.Top + S(10), relW, S(24)),
                    next ? ColAccent : ColMuted, Line);

                // les triggers de cette date
                int y = card.Top + S(10) + S(24);
                int shown = Math.Min(ms.Triggers.Count, MaxNames);

                for (int k = 0; k < shown; k++)
                {
                    TextRenderer.DrawText(g, "•  " + ms.Triggers[k], _fontText, new Rectangle(inner, y, innerW, S(18)), textColor, Line);
                    y += S(18);
                }

                if (ms.Triggers.Count > shown)
                    TextRenderer.DrawText(g, "+ " + (ms.Triggers.Count - shown) + " more", _fontSmall, new Rectangle(inner, y, innerW, S(18)), ColMuted, Line);
            }
        }

        private string Relative(DateTime date, bool next, bool past)
        {
            if (!_hasCurrent)
                return "";

            if (past)
                return "passed";

            int days = (date.Date - _current).Days;
            string text = days == 1 ? "tomorrow" : "in " + days + " days";

            return next ? "NEXT  ·  " + text : text;
        }

        private static GraphicsPath Round(Rectangle r, int radius)
        {
            int d = radius * 2;
            var p = new GraphicsPath();

            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();

            return p;
        }

        private static Color Blend(Color a, Color b, float t)
        {
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }
}
