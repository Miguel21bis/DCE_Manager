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
    // Carte des événements du debrief : mise en avant d'un vol, victoires, sélection, clics et survol de la carte
    internal partial class Map_Events_Form
    {
        // L'événement fait partie de ce qui est mis en avant (vol, et avion si un avion est choisi) : ce qui lui est arrivé,
        // et - si "+ what it destroyed" est coché - ce qu'il a fait (bombe, tir...)
        private bool IsFocused(Map_Event e)
        {
            if (_focusNow == "") return true;
            if (e.PkgFlights != null && e.PkgFlights.Any(InFocus)) return true;      // élément de la cible du vol mis en avant
            bool unit = _selFlight != "" && _selUnit != "";
            if (InFocus(e.Flight) && (!unit || UnitNameOf(e) == _selUnit)) return true;
            return _chkKills.Checked && InFocus(e.KillerFlight) && (!unit || e.Killer == _selUnit);
        }

        // Vols / avions liés au vol mis en avant : celui qui l'a abattu, et ceux qu'il a abattus. Calculé quand la mise en avant change.
        private void UpdateRelated()
        {
            if (_chkKills == null) return;
            string key = _focusNow + "|" + _selUnit + "|" + (_selFlight != "") + "|" + _chkKills.Checked + "|" + ExtraKey;
            if (key == _relKey) return;
            _relKey = key;
            _related.Clear();
            _gndKillers.Clear();
            if (_focusNow == "") return;

            bool unitSel = _selFlight != "" && _selUnit != "";
            var seenGround = new HashSet<string>();
            foreach (Map_Event e in _all)
            {
                // ce qui lui est arrivé : qui l'a fait ?
                bool subj = InFocus(e.Flight) && (!unitSel || UnitNameOf(e) == _selUnit);
                if (subj && e.Killer != "")
                {
                    if (e.KillerFlight != "" && !e.GroundKiller)
                    {
                        if (!InFocus(e.KillerFlight)) AddRelated(e.KillerFlight, e.Killer);
                    }
                    else if (e.KillerGroup != "" && e.HasKillerPos && seenGround.Add(e.Killer)) _gndKillers.Add(e);
                }

                // le tireur au sol mis en avant : sa position est dessinée
                if (e.GroundKiller && InFocus(e.KillerFlight) && e.HasKillerPos && seenGround.Add(e.Killer)) _gndKillers.Add(e);

                // ce qu'il a fait : qui l'a subi ?
                if (_chkKills.Checked && InFocus(e.KillerFlight) && (!unitSel || e.Killer == _selUnit)
                    && e.Flight != "" && !InFocus(e.Flight))
                    AddRelated(e.Flight, UnitNameOf(e));
            }
        }

        private void AddRelated(string flight, string unit)
        {
            HashSet<string> set;
            if (!_related.TryGetValue(flight, out set)) { set = new HashSet<string>(); _related[flight] = set; }
            set.Add(unit ?? "");
        }

        private bool IsRelatedUnit(string flight, string unit)
        {
            HashSet<string> set;
            return flight != "" && _related.TryGetValue(flight, out set) && (set.Contains("") || set.Contains(unit));
        }

        // 2 = le vol / avion mis en avant, 1 = lié à lui (tueur, victimes), 0 = le reste (en filigrane)
        private int FocusRank(Map_Event e)
        {
            if (_focusNow == "" || IsFocused(e)) return 2;
            if (_related.Count > 0 && ((e.Flight != "" && IsRelatedUnit(e.Flight, UnitNameOf(e))) || (e.KillerFlight != "" && !e.GroundKiller && IsRelatedUnit(e.KillerFlight, e.Killer)))) return 1;
            return 0;
        }

        private bool TrackStrong(Map_Track tr, string focusFlight)
        {
            if (focusFlight == "" && _selUnit == "") return true;
            if (IsRelatedUnit(tr.Flight, tr.Unit)) return true;
            return (focusFlight == "" || string.Equals(tr.Flight, focusFlight, StringComparison.OrdinalIgnoreCase) || _extraFlights.Contains(tr.Flight)) && (_selUnit == "" || tr.Unit == _selUnit);
        }

        // Victoires du vol / avion mis en avant : une étoile sur sa trace à l'heure de la victoire
        private void DrawVictories(Graphics g)
        {
            if (_focusNow == "" || _chkKills == null || !_chkKills.Checked || _tracks.Count == 0) return;

            foreach (Map_Event e in _all)
            {
                if (e.Killer == "" || e.Group == "bomb" || !e.HasPos || !TimeOk(e)) continue;
                if (!InFocus(e.KillerFlight)) continue;
                if (_selFlight != "" && _selUnit != "" && e.Killer != _selUnit) continue;

                Map_Track tr = _tracks.FirstOrDefault(t => t.Unit == e.Killer && t.Pts.Count > 0);
                if (tr == null) continue;                       // pas de trace pour le tueur : pas de marque (la fiche du vol donne la victoire)

                double[] best = tr.Pts[0];
                foreach (double[] pt in tr.Pts)
                    if (Math.Abs(pt[0] - e.T) < Math.Abs(best[0] - e.T)) best = pt;

                PointF k = _view.ToScreen(best[1], best[2]);
                if (float.IsNaN(k.X) || float.IsNaN(k.Y) || Math.Abs(k.X) > 1e5f || Math.Abs(k.Y) > 1e5f) continue;

                var star = new PointF[10];
                for (int i = 0; i < 10; i++)
                {
                    double a = -Math.PI / 2 + i * Math.PI / 5;
                    float r = i % 2 == 0 ? 10f : 4.5f;
                    star[i] = new PointF(k.X + (float)Math.Cos(a) * r, k.Y + (float)Math.Sin(a) * r);
                }
                using (var fill = new SolidBrush(Color.Gold)) g.FillPolygon(fill, star);
                g.DrawPolygon(Pens.Black, star);

                string label = "Victory " + FmtT(e.T) + ": " + (TypeName(e.Type) != "" ? TypeName(e.Type) : e.Name);
                if (_view.ShowLabels)
                {
                    g.DrawString(label, _fontBold, Brushes.Black, k.X + 13, k.Y - 7);
                    g.DrawString(label, _fontBold, Brushes.Gold, k.X + 12, k.Y - 8);
                }
            }
        }

        // ------------------------------------------------------------------
        //  Sélection, clic, survol
        // ------------------------------------------------------------------

        private void SelectEvent(Map_Event e, bool center, bool fromList = false)
        {
            if (fromList && e != null)
            {
                // Centre la carte, montre la fiche et la grosse icône ; ne touche ni à la sélection du haut, ni au contenu des listes
                _selFromList = true;
                _selected = e;
                _details.Text = Describe(e);
                if (_iconBox != null) _iconBox.Invalidate();
                if (e.HasPos && center) _view.CenterOn(e.X, e.Y);
                _view.Invalidate();
                return;
            }
            _selFromList = false;
            _extraFlights.Clear();                 // un clic simple remplace la sélection multiple
            _selected = e;
            _focus = e == null ? "" : (e.Flight != "" ? e.Flight : e.KillerFlight);      // tout ce qui est lié à ce vol est mis en avant
            if (e != null && _focus != "")
                SyncCombos(_focus, e.Flight != "" ? UnitNameOf(e) : e.Killer);              // les listes Flight / Aircraft du haut suivent le clic
            _details.Text = e == null ? FlightSummary() : Describe(e);
            if (_iconBox != null) _iconBox.Invalidate();
            RefreshList();

            _syncSel = true;
            try
            {
                if (e != null)
                {
                    foreach (ListViewItem it in _list.Items)
                        if (ReferenceEquals(it.Tag, e)) { it.Selected = true; it.EnsureVisible(); break; }
                    if (e.HasPos) _listNoPos.SelectedItems.Clear();
                }
            }
            finally { _syncSel = false; }

            if (e != null && e.HasPos && center) _view.CenterOn(e.X, e.Y);
            RebuildPlans();
            _view.Invalidate();
        }

        // Règle les listes Flight / Aircraft du haut sur le vol (et l'avion) cliqués, comme si on les avait choisis à la main
        private void SyncCombos(string flight, string unit)
        {
            if (flight == "") return;
            if (string.Equals(_selFlight, flight, StringComparison.OrdinalIgnoreCase) && _selUnit == unit) { _comboFromClick = true; return; }      // déjà réglées

            int row = KindOf(flight);
            ComboBox cf = _fCombo[row], cu = _uCombo[row];
            int fi = -1;
            for (int i = 1; i < cf.Items.Count; i++)
            {
                FlightItem it = cf.Items[i] as FlightItem;
                if (it != null && string.Equals(it.Key, flight, StringComparison.OrdinalIgnoreCase)) { fi = i; break; }
            }
            if (fi < 0) return;                                  // vol absent de la liste (ex: autre camp filtré) : la mise en avant simple suffit

            _syncFilter = true;
            try
            {
                ResetOtherRows(row);
                cf.SelectedIndex = fi;
                _selFlight = ((FlightItem)cf.Items[fi]).Key;
                FillUnits();                                      // remet "All ..."
                if (unit != "")
                    for (int j = 1; j < cu.Items.Count; j++)
                    {
                        FlightItem u = cu.Items[j] as FlightItem;
                        if (u != null && u.Key == unit) { cu.SelectedIndex = j; _selUnit = unit; break; }
                    }
            }
            finally { _syncFilter = false; }

            _comboFromClick = true;
            _syncSel = true;                                      // la liste des événements peut être refaite : pas de nouvelle sélection par elle
            try
            {
                if (_chkHide.Checked) ApplyFilters();
                else { RebuildPlans(); UpdateStatus(); UpdateStats(); }
            }
            finally { _syncSel = false; }
        }

        // Un clic dans le vide : si les listes du haut avaient été réglées par un clic, retour sur "All flights"
        private void ClearComboFocus()
        {
            _extraFlights.Clear();
            if (!_comboFromClick) return;
            _comboFromClick = false;

            _syncFilter = true;
            try
            {
                _selFlight = "";
                ResetOtherRows(-1);
                FillUnits();
            }
            finally { _syncFilter = false; }
            ApplyFilters();
        }

        // CTRL + clic sur un tracé ou un plan de vol : on met CE vol en avant (seul), sans événement choisi
        private void SelectFlight(string flight, string unit)
        {
            _extraFlights.Clear();                 // un seul vol : la sélection multiple est remplacée
            _selected = null;
            _focus = flight;
            SyncCombos(flight, unit);
            RefreshList();
            _syncSel = true;
            try { _list.SelectedItems.Clear(); _listNoPos.SelectedItems.Clear(); }
            finally { _syncSel = false; }
            _details.Text = FlightSummary();
            if (_iconBox != null) _iconBox.Invalidate();
            RebuildPlans();
            _view.Invalidate();
        }

        private static float SegDist(PointF p, PointF a, PointF b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len2 = dx * dx + dy * dy;
            float t = len2 <= 0f ? 0f : Math.Max(0f, Math.Min(1f, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2));
            float qx = a.X + t * dx - p.X, qy = a.Y + t * dy - p.Y;
            return (float)Math.Sqrt(qx * qx + qy * qy);
        }

        // Nom du vol dont le plan passe à moins de 6 pixels du point, sinon null
        private string PlanHitAt(Point p)
        {
            if (_chkPlans == null || !_chkPlans.Checked) return null;
            string best = null;
            float bestD = 6f;
            foreach (KeyValuePair<string, List<Map_Drawing>> kv in _planLegs)
            {
                string side;
                if (_selSide != "" && _flightSide.TryGetValue(kv.Key, out side) && side != _selSide) continue;
                foreach (Map_Drawing leg in kv.Value)
                {
                    for (int i = 0; i + 1 < leg.Points.Count; i++)
                    {
                        PointF a = _view.ToScreen(leg.Points[i][0], leg.Points[i][1]), b = _view.ToScreen(leg.Points[i + 1][0], leg.Points[i + 1][1]);
                        if (float.IsNaN(a.X) || float.IsNaN(b.X) || Math.Abs(a.X) > 1e5f || Math.Abs(a.Y) > 1e5f || Math.Abs(b.X) > 1e5f || Math.Abs(b.Y) > 1e5f) continue;
                        float d = SegDist(p, a, b);
                        if (d < bestD) { bestD = d; best = kv.Key; }
                    }
                }
            }
            return best;
        }

        private Hit HitAt(Point p)
        {
            for (int i = _hits.Count - 1; i >= 0; i--)
            {
                Hit h = _hits[i];
                float dx = h.X - p.X, dy = h.Y - p.Y;
                if (dx * dx + dy * dy <= (h.R + 2f) * (h.R + 2f)) return h;
            }
            return null;
        }

        // Vol dont le tracé (ou à défaut le plan de vol) est sous la souris, "" sinon
        private string FlightAt(Point p)
        {
            Map_Track tr;
            int idx;
            if (TrackHitAt(p, out tr, out idx) && tr.Flight != "") return tr.Flight;
            string pf = PlanHitAt(p);
            return pf ?? "";
        }

        // SHIFT + clic : ce vol entre dans la sélection (ou en sort s'il y est déjà)
        private void ToggleFlight(string flight)
        {
            string prim = FocusFlight();
            if (prim == "") { SelectFlight(flight, ""); return; }
            if (string.Equals(prim, flight, StringComparison.OrdinalIgnoreCase) || _extraFlights.Contains(flight)) { RemoveFlight(flight); return; }
            _extraFlights.Add(flight);
            RefreshMulti();
            FitFlights(new[] { prim }.Concat(_extraFlights), "");          // la carte englobe tous les vols choisis
        }

        // Clic droit : ce vol sort de la sélection. Au départ rien n'est choisi, ce qui veut dire "tous les vols" : on garde alors tous les vols SAUF celui-ci.
        private void RemoveFlight(string flight)
        {
            string prim = FocusFlight();
            if (prim == "" && _extraFlights.Count == 0)
            {
                var others = new List<string>();
                ComboBox rc = _fCombo[KindOf(flight)];
                for (int i = 1; i < rc.Items.Count; i++)
                {
                    FlightItem it = rc.Items[i] as FlightItem;
                    if (it != null && !string.Equals(it.Key, flight, StringComparison.OrdinalIgnoreCase)) others.Add(it.Key);
                }
                if (others.Count == 0) return;
                SelectFlight(others[0], "");
                for (int i = 1; i < others.Count; i++) _extraFlights.Add(others[i]);
                RefreshMulti();
                return;
            }

            if (_extraFlights.Remove(flight)) { RefreshMulti(); return; }
            if (!string.Equals(prim, flight, StringComparison.OrdinalIgnoreCase)) return;        // ce vol n'est pas dans la sélection

            if (_extraFlights.Count > 0)
            {
                string next = _extraFlights.First();
                List<string> rest = _extraFlights.Where(x => !string.Equals(x, next, StringComparison.OrdinalIgnoreCase)).ToList();
                SelectFlight(next, "");                      // le suivant devient le vol principal (vide _extraFlights)
                foreach (string r in rest) _extraFlights.Add(r);
                RefreshMulti();
                return;
            }

            // c'était le seul : plus rien n'est mis en avant
            SelectEvent(null, false);
            _comboFromClick = true;
            ClearComboFocus();
        }

        // La sélection de vols a changé : tout se redessine (listes, plans, tracés, bilan). Un seul vol : les listes Aircraft reviennent.
        private void RefreshMulti()
        {
            _selected = null;
            _relKey = "\u0001";
            _listKey = "\u0001";
            _syncFilter = true;
            try
            {
                if (_extraFlights.Count == 0) FillUnits();
                else
                {
                    _selUnit = "";                           // un avion précis n'a pas de sens avec plusieurs vols
                    for (int k = 0; k < 3; k++)
                    {
                        _uCombo[k].Items.Clear();
                        _uCombo[k].Items.Add(new FlightItem("", RowAllUnits[k]));
                        _uCombo[k].SelectedIndex = 0;
                        _uCombo[k].Enabled = false;
                    }
                }
            }
            finally { _syncFilter = false; }

            _details.Text = FlightSummary();
            ApplyFilters();                          // listes, plans, tracés, bilan, barre d'état et icône
        }

        // Clics sur la carte :
        //   clic simple          : une icône (ou un tas) ; ailleurs, y compris sur un tracé ou un plan de vol, la sélection est effacée
        //   CTRL + clic          : le vol du tracé / plan sous la souris, SEUL (le vol déjà choisi est remplacé)
        //   SHIFT + clic         : le vol du tracé / plan sous la souris entre dans la sélection, ou en sort
        //   clic droit (BuildUi) : le vol du tracé / plan sort de la sélection
        private void MapClicked(Point p)
        {
            Keys mods = Control.ModifierKeys;

            if ((mods & Keys.Shift) == Keys.Shift)
            {
                string sf = FlightAt(p);
                if (sf != "") ToggleFlight(sf);
                return;
            }

            if ((mods & Keys.Control) == Keys.Control)
            {
                Map_Track tr;
                int idx;
                if (TrackHitAt(p, out tr, out idx) && tr.Flight != "") { SelectFlight(tr.Flight, tr.Unit); return; }
                string pf = PlanHitAt(p);
                if (pf != null) SelectFlight(pf, "");
                return;
            }

            Hit h = HitAt(p);
            if (h == null)
            {
                // Ni icône ni tas : on efface la sélection (un tracé ou un plan se choisit avec CTRL + clic)
                _list.SelectedItems.Clear();
                SelectEvent(null, false);
                ClearComboFocus();
                return;
            }
            if (h.Ev != null)
            {
                if (h.Ev.Kind == "killer_gnd") return;       // marqueur du tueur au sol : rien à sélectionner
                SelectEvent(h.Ev, false);
                return;
            }

            // Un tas : on zoome dessus
            _view.ZoomToBox(h.Items.Min(e => e.X), h.Items.Max(e => e.X), h.Items.Min(e => e.Y), h.Items.Max(e => e.Y));
        }

        private void HoverAt(Point p)
        {
            Hit h = HitAt(p);
            if (h == null)
            {
                Map_Track tr;
                int idx;
                if (TrackHitAt(p, out tr, out idx))
                {
                    string tkey = "t" + tr.Id + "_" + idx;
                    if (tkey != _hoverKey)
                    {
                        _hoverKey = tkey;
                        _hoverTip.Show(TrackText(tr, idx) + "\nCTRL + click: focus on this flight.  SHIFT + click: add / remove it.  Right-click: take it out.", _view, p.X + 16, p.Y + 16);
                    }
                    return;
                }
                string pf = PlanHitAt(p);
                if (pf != null)
                {
                    string pkey = "p" + pf;
                    if (pkey != _hoverKey)
                    {
                        _hoverKey = pkey;
                        _hoverTip.Show("Flight plan: " + pf + "\nCTRL + click: focus on this flight.\nSHIFT + click: add / remove it.  Right-click: take it out.", _view, p.X + 16, p.Y + 16);
                    }
                    return;
                }
                if (_hoverKey != "") { _hoverKey = ""; _hoverTip.Hide(_view); }
                return;
            }

            string key = h.Ev != null ? "e" + h.Ev.Id + h.Ev.Kind : "c" + h.Items.Count + "_" + h.Items[0].Id;
            if (key == _hoverKey) return;
            _hoverKey = key;

            string text;
            if (h.Ev != null) text = TipText(h.Ev);
            else
            {
                bool bomb = h.Items[0].Group == "bomb";
                bool tobj = h.Items[0].Group == "tobj";
                var sb = new StringBuilder();
                if (tobj) { sb.Append(h.Items.Count + " intact target objects"); goto tipDone; }        // éléments intacts : une seule ligne
                sb.AppendLine(h.Items.Count + (bomb ? " bomb impacts" : " scenery objects destroyed"));
                foreach (Map_Event e in h.Items.Take(12))
                    sb.AppendLine("  " + (tobj ? DisplayName(e) : FmtT(e.T) + "  " + (bomb ? (e.Weapon != "" ? e.Weapon : "bomb") : DisplayName(e))));
                if (h.Items.Count > 12) sb.AppendLine("  ... and " + (h.Items.Count - 12) + " more");
                sb.Append("Click to zoom in.");
            tipDone:
                text = sb.ToString();
            }
            _hoverTip.Show(text, _view, p.X + 16, p.Y + 16);
        }
    }
}
