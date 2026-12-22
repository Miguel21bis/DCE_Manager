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
    // Carte des événements du debrief : filtres (camp, vol, avion), listes de droite, cadrage
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Filtres
        // ------------------------------------------------------------------

        // Clé de tri naturelle : "Pack 2" avant "Pack 10"
        private static string NatKey(string s)
        {
            return Regex.Replace(s ?? "", @"\d+", m => m.Value.PadLeft(6, '0'));
        }

        // Une ligne de la liste des vols : Key = nom du vol (sert au filtre), Text = ce qui s'affiche (avec les joueurs)
        private class FlightItem
        {
            public readonly string Key, Text;
            public FlightItem(string key, string text) { Key = key; Text = text; }
            public override string ToString() { return Text; }
        }

        // Ligne de choix d'un vol : 2 = tireur au sol, 1 = hélicoptère, 0 = avion
        private int KindOf(string flight)
        {
            if (string.IsNullOrEmpty(flight)) return 0;
            if (_gndSide.ContainsKey(flight)) return 2;
            return _heliFlights.Contains(flight) ? 1 : 0;
        }

        // Vols d'hélicoptères : événement "air_lost" d'un hélico, ou type d'avion de la famille des hélicos
        private void ComputeKinds()
        {
            foreach (Map_Event e in _all)
                if (e.Kind == "air_lost" && e.Category == "helicopter" && e.Flight != "") _heliFlights.Add(e.Flight);
            foreach (KeyValuePair<string, string> kv in _unitType)
                if (RxStaticHeli.IsMatch(kv.Value ?? "")) _heliFlights.Add(FlightOfUnit(kv.Key));
        }

        private void FillFlights()
        {
            _syncFilter = true;
            ComputeKinds();
            for (int k = 0; k < 3; k++)
            {
                FillFlightCombo(k);
                _fCombo[k].SelectedIndex = 0;
            }
            _selFlight = "";
            _extraFlights.Clear();
            FillUnits();
            _syncFilter = false;
        }

        // Une seule ligne active : les listes de vols des 2 autres lignes reviennent sur "All"
        private void ResetOtherRows(int keep)
        {
            for (int k = 0; k < 3; k++)
                if (k != keep && _fCombo[k] != null && _fCombo[k].Items.Count > 0) _fCombo[k].SelectedIndex = 0;
        }

        // Montre / cache les lignes Helicopters et Ground ; la ligne "Map style" remonte
        private void SetSelRows(bool open)
        {
            if (!open && KindOf(_selFlight) != 0)
            {
                _selFlight = ""; _selUnit = ""; _focus = "";
                ResetOtherRows(-1);
                FillUnits();
                ApplyFilters();
            }
            _selRowsOpen = open;
            LayoutSelRows();
        }


        private static string UnitNameOf(Map_Event e)
        {
            return (e.Kind == "pilot_sar" || e.Kind == "rescue" || (e.Kind == "pilot_dead" && e.Unit != "")) ? e.Unit : e.Name;
        }

        private static string FlightOfUnit(string unit)
        {
            return Regex.Replace(unit ?? "", @"-\d+$", "");
        }

        private void AddPlayer(string flight, string who)
        {
            if (string.IsNullOrEmpty(flight) || string.IsNullOrEmpty(who) || who == "nil") return;
            List<string> list;
            if (!_flightPlayers.TryGetValue(flight, out list)) { list = new List<string>(); _flightPlayers[flight] = list; }
            if (!list.Contains(who)) list.Add(who);
        }

        private List<string> PlayersOf(string flight)
        {
            List<string> list;
            return _flightPlayers.TryGetValue(flight ?? "", out list) ? list : new List<string>();
        }

        // Avions et slots clients d'un vol, lus dans le fichier mission
        private void ReadFlightUnits(Map_Flight f)
        {
            object o;
            var units = (f.Source != null && f.Source.TryGetValue("units", out o)) ? o as Dictionary<string, object> : null;
            if (units == null) return;

            var names = new List<string>();
            foreach (object uo in units.Values)
            {
                var u = uo as Dictionary<string, object>;
                if (u == null) continue;
                object n, sk;
                string name = u.TryGetValue("name", out n) ? Convert.ToString(n, CultureInfo.InvariantCulture) : "";
                if (name == "") continue;
                names.Add(name);
                object ty;
                if (u.TryGetValue("type", out ty) && Convert.ToString(ty, CultureInfo.InvariantCulture) != "") _unitType[name] = Convert.ToString(ty, CultureInfo.InvariantCulture);
                string skill = u.TryGetValue("skill", out sk) ? Convert.ToString(sk, CultureInfo.InvariantCulture) : "";
                if (skill.Equals("Client", StringComparison.OrdinalIgnoreCase) || skill.Equals("Player", StringComparison.OrdinalIgnoreCase)) _clientUnits.Add(name);
            }
            if (names.Count > 0) _flightUnits[f.Name] = names;
        }

        // Tous les avions du vol : ceux du fichier mission + ceux qui ont un événement (même sans événement, un avion est listé)
        private List<string> UnitsOfFlight(string flight)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            List<string> fromMission;
            if (_flightUnits.TryGetValue(flight, out fromMission)) foreach (string n in fromMission) names.Add(n);
            foreach (Map_Event e in _all)
            {
                if (e.Flight == flight && UnitNameOf(e) != "") names.Add(UnitNameOf(e));
                if (e.KillerFlight == flight && e.Killer != "") names.Add(e.Killer);
            }
            return names.OrderBy(NatKey, StringComparer.Ordinal).ToList();
        }

        // "Pack 1 - 469th TFS - Escort 1-1   [Rayak_89 - Bobois]" ; "[client]" = slot joueur dont le nom n'est pas connu
        private string UnitLabel(string unit)
        {
            string who, ty = TypeOfUnit(unit);
            string head = ty != "" ? unit + "   (" + ty + ")" : unit;
            if (_unitPlayer.TryGetValue(unit, out who)) return head + "   [" + who + "]";
            return _clientUnits.Contains(unit) ? head + "   [client]" : head;
        }

        // Fiche du vol choisi (affichée dans les détails quand aucun événement n'est sélectionné)
        private string FlightSummary()
        {
            string flight = FocusFlight();
            if (flight == "") return "";
            var sb = new StringBuilder();
            if (_extraFlights.Count > 0)
            {
                var all = new List<string> { flight };
                all.AddRange(_extraFlights.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                sb.AppendLine(all.Count + " flights chosen (SHIFT + click adds one, right-click takes one out):");
                foreach (string f in all)
                {
                    string ft2 = TypesOfFlight(f);
                    List<string> pl2 = PlayersOf(f);
                    sb.AppendLine("  " + f + (ft2 != "" ? "   (" + ft2 + ")" : "") + (pl2.Count > 0 ? "   [" + string.Join(", ", pl2.ToArray()) + "]" : ""));
                }
                return sb.ToString().TrimEnd();
            }
            sb.AppendLine(flight);
            string side;
            if (_flightSide.TryGetValue(flight, out side) && side != "") sb.AppendLine("Side:     " + side);
            List<string> pl = PlayersOf(flight);
            if (pl.Count > 0) sb.AppendLine("Players:  " + string.Join(", ", pl));
            string ft = TypesOfFlight(flight);
            if (ft != "") sb.AppendLine("Type:     " + ft);
            sb.AppendLine(KindOf(flight) == 2 ? "Units that destroyed something:" : "Aircraft:");
            foreach (string n in UnitsOfFlight(flight)) sb.AppendLine("  " + UnitLabel(n));

            // Victoires : ce que ce vol (ou l'avion choisi) a abattu / détruit
            var wins = new List<string>();
            foreach (Map_Event e in _all)
            {
                if (e.Killer == "" || e.Group == "bomb" || !string.Equals(e.KillerFlight, flight, StringComparison.OrdinalIgnoreCase)) continue;
                if (_selFlight != "" && _selUnit != "" && e.Killer != _selUnit) continue;
                string what = TypeName(e.Type) != "" ? TypeName(e.Type) : e.Name;
                wins.Add("  " + FmtT(e.T) + "  " + what + (e.Name != "" && e.Name != what ? " (" + e.Name + ")" : "") + "   by " + e.Killer);
            }
            if (wins.Count > 0)
            {
                sb.AppendLine("Victories (" + wins.Count + "):");
                foreach (string w in wins) sb.AppendLine(w);
            }
            return sb.ToString().TrimEnd();
        }

        private void FillUnits()
        {
            _selUnit = "";
            int row = KindOf(_selFlight);
            for (int k = 0; k < 3; k++)
            {
                _uCombo[k].Items.Clear();
                _uCombo[k].Items.Add(new FlightItem("", RowAllUnits[k]));
                if (_selFlight != "" && k == row)
                    foreach (string n in UnitsOfFlight(_selFlight)) _uCombo[k].Items.Add(new FlightItem(n, UnitLabel(n)));
                _uCombo[k].SelectedIndex = 0;
                _uCombo[k].Enabled = _selFlight != "" && k == row;
            }
        }

        private bool Match(Map_Event e)
        {
            if (e.Group != "" && !_groupOn[e.Group]) return false;

            bool hide = _chkHide != null && _chkHide.Checked;       // sinon le vol / avion choisi ne filtre pas : il met en avant (voir IsFocused)
            bool hasSide = _selSide != "", hasFlight = hide && _selFlight != "", hasUnit = hide && _selUnit != "";
            if (!hasSide && !hasFlight && !hasUnit) return true;

            // ce qui est arrivé au camp / vol / avion choisi
            if ((!hasSide || e.Side == _selSide) && (!hasFlight || InSelFlight(e.Flight)) && (!hasUnit || UnitNameOf(e) == _selUnit)) return true;

            // ce qu'il a détruit (quand un vol ou un avion est choisi, même si "Hide the rest" est décoché :
            // les victimes sont de l'autre camp, le filtre de camp les aurait sinon toutes masquées)
            bool flightSel = _selFlight != "", unitSel = _selFlight != "" && _selUnit != "";
            if (_chkKills.Checked && (flightSel || unitSel))
                return (!hasSide || e.KillerSide == _selSide) && (!flightSel || InSelFlight(e.KillerFlight)) && (!unitSel || e.Killer == _selUnit);

            return false;
        }

        private static int LayerOf(Map_Event e)
        {
            int i = Array.IndexOf(Layers, e.Group);
            return i < 0 ? 0 : i;
        }

        // ------------------------------------------------------------------
        //  Listes de droite : seulement ce qui touche l'avion / le vol / l'unité sol choisi ; rien de choisi = tout
        // ------------------------------------------------------------------

        private string _listKey = "";

        // Unité sol / navire / statique : l'événement choisi n'a aucun avion derrière lui
        private bool GroundSelected()
        {
            return !_selFromList && _selected != null && _selected.Flight == "" && (_selected.KillerFlight == "" || _selected.GroundKiller)
                && (_selected.Group == "ground" || _selected.Group == "ship" || _selected.Group == "static");
        }

        private bool InListFocus(Map_Event e)
        {
            if (ReferenceEquals(e, _selected)) return true;

            string fl = FocusFlight();
            if (fl != "")
                return IsFocused(e);            // seulement le vol / avion choisi : ce qu'il a subi et (si coché) ce qu'il a détruit

            if (GroundSelected())
            {
                Map_Event s = _selected;
                if (e.Id == s.Id) return true;
                if (s.Name != "" && e.Killer == s.Name) return true;                        // ce que cette unité a détruit
                if (s.Killer != "" && (e.Killer == s.Killer || e.Name == s.Killer)) return true;   // son tueur et ses autres victimes
            }
            return true;
        }

        private bool ListFiltered()
        {
            return FocusFlight() != "" || GroundSelected();
        }

        // Reconstruit les deux listes si la mise en avant a changé (garde le défilement sinon)
        private void RefreshList()
        {
            if (_syncFilter) return;
            _focusNow = FocusFlight();
            UpdateRelated();
            string key = _focusNow + "|" + _selUnit + "|" + (_chkKills != null && _chkKills.Checked) + "|" + (GroundSelected() ? _selected.Id.ToString() : "") + "|" + ExtraKey;
            if (key == _listKey) return;
            BuildLists(_all.Where(Match).ToList());
        }

        private void BuildLists(List<Map_Event> match)
        {
            _focusNow = FocusFlight();
            UpdateRelated();
            _listKey = _focusNow + "|" + _selUnit + "|" + (_chkKills != null && _chkKills.Checked) + "|" + (GroundSelected() ? _selected.Id.ToString() : "") + "|" + ExtraKey;

            if (ListFiltered())
                match = match.Where(e => InListFocus(e)).ToList();
            List<Map_Event> noPos = match.Where(e => !e.HasPos).ToList();

            // Liste des événements placés
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (Map_Event e in match.Where(x => x.HasPos))
            {
                var it = new ListViewItem(FmtT(e.T)) { Tag = e };
                it.SubItems.Add(KindLabel(e));
                it.SubItems.Add(DisplayName(e));
                it.SubItems.Add(e.Kind == "bomb" ? "" : TypeName(e.Type));
                it.ForeColor = e.Side == "blue" ? Color.RoyalBlue : (e.Side == "red" ? Color.Firebrick : Color.Black);
                _list.Items.Add(it);
            }
            _list.EndUpdate();

            // Liste des pertes sans position
            _listNoPos.BeginUpdate();
            _listNoPos.Items.Clear();
            foreach (Map_Event e in noPos)
            {
                var it = new ListViewItem(FmtT(e.T)) { Tag = e };
                it.SubItems.Add(DisplayName(e));
                it.SubItems.Add(e.Killer != "" ? "shot down by " + (e.KillerType != "" ? TypeName(e.KillerType) : e.Killer) : (e.Cause != "" ? e.Cause : "no killer in the log"));
                it.ForeColor = e.Side == "blue" ? Color.RoyalBlue : (e.Side == "red" ? Color.Firebrick : Color.Black);
                _listNoPos.Items.Add(it);
            }
            _listNoPos.EndUpdate();
            _lblNoPos.Text = "Position unknown (" + noPos.Count + ")";
            _lblList.Text = "Events on the map (" + _list.Items.Count + ")";
        }

        private void ApplyFilters()
        {
            if (_syncFilter) return;

            List<Map_Event> match = _all.Where(Match).ToList();                 // dans l'ordre du temps
            _shown = match.Where(e => e.HasPos).OrderBy(LayerOf).ToList();      // dans l'ordre de dessin
            List<Map_Event> noPos = match.Where(e => !e.HasPos).ToList();

            _listKey = "";
            BuildLists(match);

            if (_selected != null && _selected.Group != "tobj" && !match.Contains(_selected)) { _selected = null; _details.Text = ""; }

            RebuildPlans();
            UpdateStatus();
            UpdateStats();
            if (_iconBox != null) _iconBox.Invalidate();
            _view.Invalidate();
        }

        // ------------------------------------------------------------------
        //  Cadrage
        // ------------------------------------------------------------------

        private void FitAll()
        {
            FitList(_all.Where(e => e.HasPos).ToList());
        }

        private void FitShown()
        {
            if (_shown.Count > 0) FitList(_shown);
            else FitAll();
        }

        private void FitList(List<Map_Event> list)
        {
            if (list.Count == 0) return;
            _view.ZoomToBox(list.Min(e => e.X), list.Max(e => e.X), list.Min(e => e.Y), list.Max(e => e.Y));
        }

        // Cadre la carte sur un ou plusieurs vols : plan de vol + trace (de l'avion choisi s'il y en a un) + leurs événements
        private void FitFlights(IEnumerable<string> flights, string unit)
        {
            var set = new HashSet<string>(flights.Where(f => !string.IsNullOrEmpty(f)), StringComparer.OrdinalIgnoreCase);
            if (set.Count == 0) return;

            double xmin = double.MaxValue, xmax = double.MinValue, ymin = double.MaxValue, ymax = double.MinValue;
            int n = 0;
            Action<double, double> add = (x, y) =>
            {
                if (double.IsNaN(x) || double.IsNaN(y)) return;
                if (x < xmin) xmin = x; if (x > xmax) xmax = x;
                if (y < ymin) ymin = y; if (y > ymax) ymax = y;
                n++;
            };

            foreach (string f in set)
            {
                List<Map_Drawing> legs;
                if (_planLegs.TryGetValue(f, out legs))
                    foreach (Map_Drawing leg in legs)
                        foreach (double[] pt in leg.Points) add(pt[0], pt[1]);
            }

            foreach (Map_Track tr in _tracks)
            {
                if (!set.Contains(tr.Flight ?? "")) continue;
                if (unit != "" && tr.Unit != unit) continue;
                foreach (double[] pt in tr.Pts) add(pt[1], pt[2]);
            }

            foreach (Map_Event e in _all)
            {
                if (!e.HasPos) continue;
                bool mine = set.Contains(e.Flight ?? "") && (unit == "" || UnitNameOf(e) == unit);
                bool kill = _chkKills != null && _chkKills.Checked && set.Contains(e.KillerFlight ?? "") && (unit == "" || e.Killer == unit);
                if (mine || kill) add(e.X, e.Y);
            }

            if (n == 0) return;                                  // rien de connu pour ce vol : on ne bouge pas

            // marge de 10 % et cadre minimum de 5 km
            double cx = (xmin + xmax) / 2, cy = (ymin + ymax) / 2;
            double hx = Math.Max((xmax - xmin) * 0.55, 2500), hy = Math.Max((ymax - ymin) * 0.55, 2500);
            _view.ZoomToBox(cx - hx, cx + hx, cy - hy, cy + hy);
        }
    }
}
