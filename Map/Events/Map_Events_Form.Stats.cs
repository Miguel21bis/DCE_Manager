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
    // Carte des événements du debrief : grosse icône de l'événement choisi, ligne de bilan, barre d'état, plans de vol mis en avant
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Grosse icône de l'événement choisi
        // ------------------------------------------------------------------

        private void PaintSelectedIcon(object sender, PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int w = _iconBox.Width;

            if (_selected == null)
            {
                g.DrawString("Click an event\nto see its icon\nhere", Font, Brushes.Gray, new RectangleF(4, 0, w - 8, _iconBox.Height), _sfCenter);
                return;
            }

            int alpha;
            Color c = EventColor(_selected, out alpha);
            GraphicsState st = g.Save();
            g.TranslateTransform(w / 2f, 62f);
            g.ScaleTransform(3.6f, 3.6f);
            try { DrawEventIcon(g, _selected, c, alpha); }
            finally { g.Restore(st); }

            var cap = new RectangleF(2, 112, w - 4, _iconBox.Height - 114);
            g.DrawString(KindLabel(_selected) + (_selected.Kind == "target_obj" ? "" : "\n" + FmtT(_selected.T)), _fontBold, Brushes.Black, cap, _sfCenter);
        }

        // ------------------------------------------------------------------
        //  Ligne de bilan : sommes pour le camp / vol / avion choisi
        // ------------------------------------------------------------------

        private static readonly Regex RxPilotUnit = new Regex(@"^Mis\d+_Pilot_(.*)_Nb\d+$", RegexOptions.CultureInvariant);

        private void UpdateStats()
        {
            if (_stats == null) return;
            bool hasSide = _selSide != "", hasFlight = _selFlight != "", hasUnit = _selUnit != "";
            int airK = 0, gndK = 0, stK = 0, shipK = 0, scenK = 0, bombs = 0, friendly = 0;
            int shot = 0, crashed = 0, damaged = 0, ejected = 0, dead = 0, mia = 0, rescued = 0, rescues = 0, landings = 0;

            foreach (Map_Event e in _all)
            {
                // Ce que le camp / vol / avion a détruit
                bool doer = e.Killer != "" && (!hasSide || e.KillerSide == _selSide) && (!hasFlight || InSelFlight(e.KillerFlight)) && (!hasUnit || e.Killer == _selUnit);
                if (doer)
                {
                    if (e.Friendly) { if (e.Kind != "bomb") friendly++; }
                    else
                    {
                        switch (e.Kind)
                        {
                            case "air_lost": airK++; break;
                            case "ground_kill": gndK++; break;
                            case "static_kill": stK++; break;
                            case "ship_kill": shipK++; break;
                            case "scenery_kill": scenK++; break;
                            case "bomb": bombs++; break;
                        }
                    }
                }

                // Ce qui lui est arrivé
                bool subj = (!hasSide || e.Side == _selSide) && (!hasFlight || InSelFlight(e.Flight)) && (!hasUnit || UnitNameOf(e) == _selUnit);
                if (subj)
                {
                    switch (e.Kind)
                    {
                        case "air_lost": if (e.Cause == "kill") shot++; else crashed++; break;
                        case "damage": damaged++; break;
                        case "eject": ejected++; break;
                        case "pilot_dead": dead++; break;
                        case "pilot_sar": if (e.Current && e.Status == "MIA") mia++; break;
                        case "rescue": rescues++; break;          // l'hélico sauveteur est le sujet
                        case "landing": landings++; break;
                    }
                }

                // Pilote sauvé : le sujet est l'avion du pilote (nom du pilote dans "info")
                if (e.Kind == "rescue" && e.Info != "")
                {
                    var m = RxPilotUnit.Match(e.Info);
                    string pu = m.Success ? m.Groups[1].Value : "";
                    if (pu != "" && (!hasSide || e.Side == _selSide) && (!hasFlight || InSelFlight(FlightOfUnit(pu))) && (!hasUnit || pu == _selUnit))
                        rescued++;
                }
            }

            // Titre : qui est résumé
            string title;
            string sideTxt = hasSide ? (_selSide == "blue" ? "Blue" : "Red") : "";
            if (hasUnit) title = "Aircraft: " + UnitLabel(_selUnit) + "     (this aircraft only)";
            else if (hasFlight && _extraFlights.Count > 0)
            {
                var names = new List<string> { _selFlight };
                names.AddRange(_extraFlights.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                title = "Flights: " + names.Count + " flights chosen     (sum of all their aircraft)     " + string.Join(", ", names.Take(3).ToArray()) + (names.Count > 3 ? ", ..." : "");
            }
            else if (hasFlight)
            {
                int n = UnitsOfFlight(_selFlight).Count;
                List<string> pl = PlayersOf(_selFlight);
                string ftypes = TypesOfFlight(_selFlight);
                bool gnd = KindOf(_selFlight) == 2;
                title = (gnd ? "Ground shooter: " : "Flight: ") + _selFlight + (ftypes != "" ? "  (" + ftypes + ")" : "") + "     (sum of " + (n > 0 ? n + (gnd ? " units" : " aircraft") : (gnd ? "the whole group" : "the whole flight")) + ")" + (pl.Count > 0 ? "     Players: " + string.Join(", ", pl) : "");
            }
            else title = hasSide ? "Side: " + sideTxt + "     (whole side)" : "Whole mission     (all sides)";
            _statsTitle = title;

            Color green = Color.FromArgb(40, 150, 70), red = Color.FromArgb(200, 55, 45), orange = Color.FromArgb(230, 130, 20),
                  blue = Color.FromArgb(50, 110, 200), purple = Color.FromArgb(130, 70, 170), brown = Color.FromArgb(150, 110, 50);

            _statGroups.Clear();
                        var gd = new StatGroup { Title = "DESTROYED" };
            gd.Chips.Add(MakeChip("✈", "Aircraft", airK, green));
            gd.Chips.Add(MakeChip("■", "Vehicles", gndK, green));
            gd.Chips.Add(MakeChip("◆", "Statics", stK, green));
            gd.Chips.Add(MakeChip("⚓", "Ships", shipK, green));
            gd.Chips.Add(MakeChip("⌂", "Structures", scenK, green));
            gd.Chips.Add(MakeChip("●", "Bomb impacts", bombs, brown));
            gd.Chips.Add(MakeChip("✖", "Friendly fire", friendly, red));
            _statGroups.Add(gd);

            var gl = new StatGroup { Title = "LOSSES" };
            gl.Chips.Add(MakeChip("✈", "Shot down", shot, red));
            gl.Chips.Add(MakeChip("✈", "Crashed", crashed, red));
            gl.Chips.Add(MakeChip("⚠", "Damaged", damaged, orange));
            _statGroups.Add(gl);

            var gc = new StatGroup { Title = "CREW" };
            gc.Chips.Add(MakeChip("☂", "Ejected", ejected, blue));
            gc.Chips.Add(MakeChip("✝", "Dead", dead, red));
            gc.Chips.Add(MakeChip("?", "MIA", mia, purple));
            gc.Chips.Add(MakeChip("✚", "Rescued", rescued, green));
            _statGroups.Add(gc);

            var gm = new StatGroup { Title = "HELICOPTERS" };
            gm.Chips.Add(MakeChip("✚", "Rescues made", rescues, green));
            gm.Chips.Add(MakeChip("H", "Landings", landings, blue));
            _statGroups.Add(gm);

            _statsLayoutW = -1;
            LayoutStats();
        }

        private static StatChip MakeChip(string glyph, string label, int value, Color color)
        {
            return new StatChip { Glyph = glyph, Label = label, Value = value, Color = color };
        }

        // Place les pastilles (retour à la ligne si la fenêtre est étroite) et règle la hauteur de la ligne
        private void LayoutStats()
        {
            int w = _stats.ClientSize.Width;
            if (w < 60) return;
            _statsLayoutW = w;

            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
            int x = 10, y = 26, rowH = 26, gap = 6;

            foreach (StatGroup grp in _statGroups)
            {
                grp.TitleW = TextRenderer.MeasureText(grp.Title, _statCap, Size.Empty, fl).Width;
                if (x > 10 && (grp.Title == "LOSSES" || grp.Title == "HELICOPTERS" || x + grp.TitleW + 100 > w - 10)) { x = 10; y += rowH; }
                grp.TitlePos = new Point(x, y + 6);
                x += grp.TitleW + 6;

                foreach (StatChip c in grp.Chips)
                {
                    c.GlyphW = TextRenderer.MeasureText(c.Glyph, _statGlyph, Size.Empty, fl).Width;
                    c.LabelW = TextRenderer.MeasureText(c.Label, _statFont, Size.Empty, fl).Width;
                    c.ValueW = TextRenderer.MeasureText(c.Value.ToString(CultureInfo.InvariantCulture), _statBold, Size.Empty, fl).Width;
                    int cw = 8 + c.GlyphW + 4 + c.LabelW + 6 + c.ValueW + 8;
                    if (x + cw > w - 6 && x > 10) { x = 10; y += rowH; }
                    c.Box = new Rectangle(x, y, cw, rowH - 4);
                    x += cw + gap;
                }
                x += 10;
            }

            int wanted = y + rowH + 4;
            if (_stats.Height != wanted) _stats.Height = wanted;
            _stats.Invalidate();
        }

        private void PaintStats(object sender, PaintEventArgs pe)
        {
            Graphics g = pe.Graphics;
            const TextFormatFlags fl = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;

            TextRenderer.DrawText(g, _statsTitle, _statBold, new Rectangle(10, 3, _stats.Width - 20, 20), Color.FromArgb(40, 40, 40),
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);
            using (var line = new Pen(Color.FromArgb(225, 225, 230)))
                g.DrawLine(line, 0, _stats.Height - 1, _stats.Width, _stats.Height - 1);

            foreach (StatGroup grp in _statGroups)
            {
                TextRenderer.DrawText(g, grp.Title, _statCap, new Rectangle(grp.TitlePos.X, grp.TitlePos.Y - 6, grp.TitleW, 22), Color.FromArgb(130, 130, 140), fl);
                foreach (StatChip c in grp.Chips)
                {
                    bool zero = c.Value == 0;
                    Color col = zero ? Color.FromArgb(175, 175, 180) : c.Color;
                    using (var back = new SolidBrush(zero ? Color.FromArgb(247, 247, 249) : Color.FromArgb(Math.Min(255, 238 + c.Color.R / 20), Math.Min(255, 238 + c.Color.G / 20), Math.Min(255, 238 + c.Color.B / 20))))
                        g.FillRectangle(back, c.Box);
                    using (var edge = new Pen(zero ? Color.FromArgb(225, 225, 230) : Color.FromArgb(120, c.Color)))
                        g.DrawRectangle(edge, c.Box.X, c.Box.Y, c.Box.Width - 1, c.Box.Height - 1);

                    int x = c.Box.X + 8;
                    TextRenderer.DrawText(g, c.Glyph, _statGlyph, new Rectangle(x, c.Box.Y - 1, c.GlyphW + 2, c.Box.Height), col, fl);
                    x += c.GlyphW + 4;
                    TextRenderer.DrawText(g, c.Label, _statFont, new Rectangle(x, c.Box.Y, c.LabelW + 2, c.Box.Height), zero ? Color.FromArgb(150, 150, 155) : Color.FromArgb(50, 50, 55), fl);
                    x += c.LabelW + 6;
                    TextRenderer.DrawText(g, c.Value.ToString(CultureInfo.InvariantCulture), _statBold, new Rectangle(x, c.Box.Y, c.ValueW + 2, c.Box.Height), col, fl);
                }
            }
        }

        private void UpdateStatus()
        {
            if (_loadError != "") { _lblStatus.Text = _loadError; return; }

            int placed = _all.Count(e => e.HasPos);
            string s = _title + "   |   " + _shown.Count + " shown of " + placed + " placed events (" + (_all.Count - placed) + " with no position)";
            if (_unmatched > 0) s += "   |   " + _unmatched + " log lines not matched";
            if (_planInfo != "") s += "   |   " + _planInfo;
            if (_pkgInfo != "") s += "   |   " + _pkgInfo;
            if (_tracks.Count > 0) s += "   |   Tracks: " + _tracks.Count + " player aircraft" + (_tracksComplete ? "" : " (INCOMPLETE file: DCS stopped before the end of the mission)");
            if (_background == null) s += _building ? "   |   Web map: building..." : "   |   No web map.";
            _lblStatus.Text = s;
        }

        // Plans de vol : tous en filigrane ; ceux du filtre (camp, vol) plus marqués, dessinés en dernier (donc dessus)
        private void RebuildPlans()
        {
            // Vol dont le plan est mis en avant : le vol choisi, sinon celui de l'événement sélectionné
            string focus = FocusFlight();
            UpdateBriefing();
            _focusNow = focus;
            UpdateRelated();

            bool anySel = _selSide != "" || focus != "";
            var faint = new List<Map_Drawing>();
            var strong = new List<Map_Drawing>();

            foreach (KeyValuePair<string, List<Map_Drawing>> kv in _planLegs)
            {
                string side;
                if (!_flightSide.TryGetValue(kv.Key, out side)) side = "";

                bool isStrong = focus != "" ? (InFocus(kv.Key) || _related.ContainsKey(kv.Key)) : (_selSide != "" && side == _selSide);
                Color col = isStrong ? SideColor(side) : (anySel ? Color.FromArgb(35, 190, 190, 190) : Color.FromArgb(90, SideColor(side)));
                float width = isStrong ? 4.5f : (anySel ? 1f : 1.3f);

                foreach (Map_Drawing leg in kv.Value)
                {
                    // Le groupe "ships" de la vue sert ici : il n'a aucun effet de sélection (contrairement à "plans")
                    if (isStrong)
                    {
                        // Plan mis en avant : un liseré sombre dessous, le trait plein et épais dessus, et le numéro de chaque waypoint
                        var halo = new Map_Drawing { Name = kv.Key, Group = "ships", Kind = "Line", Thickness = width + 4f, Dashed = false, Line = Color.FromArgb(170, 0, 0, 0) };
                        halo.Points = leg.Points;
                        strong.Add(halo);
                        var line = new Map_Drawing { Name = kv.Key, Group = "ships", Kind = "Line", Thickness = width, Dashed = false, Line = Color.FromArgb(255, col) };
                        line.Points = leg.Points;
                        strong.Add(line);
                        for (int i = 0; i < leg.Points.Count; i++)
                        {
                            var num = new Map_Drawing { Name = kv.Key, Group = "ships", Kind = "Text", Line = Color.White, Text = "\u25CF" + i };
                            num.Points.Add(leg.Points[i]);
                            strong.Add(num);
                        }
                    }
                    else
                    {
                        var d = new Map_Drawing { Name = kv.Key, Group = "ships", Kind = "Line", Thickness = width, Dashed = true, Line = col };
                        d.Points = leg.Points;
                        faint.Add(d);
                    }
                }
            }
            faint.AddRange(strong);
            _view.SetDrawings("ships", faint);
            _view.SetDrawingsVisible("ships", _chkPlans.Checked);
        }
    }
}
