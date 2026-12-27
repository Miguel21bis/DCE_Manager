using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Partie de Map_UI_View (voir Map_UI_View.cs) : bouton relâché (OnMouseUp) : fin des glissés, choix d'un vol / waypoint / base / unité
    internal partial class Map_UI_View
    {
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (_altCopy)
            {
                _altCopy = false;
                UpdateCoord(e.Location);
                CopyCoord();
                return;
            }

            if (ScrubMouseUp(e)) return;            // fin du glissé du temps : ni clic, ni sélection

            base.OnMouseUp(e);

            if (GroupMouseUp(e)) return;

            if (e.Button == MouseButtons.Left && _drawGrab)
            {
                _drawGrab = false;
                DrawDragEnd?.Invoke();
                return;
            }

            if (e.Button == MouseButtons.Left && _parkDrag != null)
            {
                Map_ParkSpot ps = _parkDrag;
                bool changed = _parkMoved;
                _parkDrag = null;
                _parkMoved = false;
                Invalidate();
                if (changed) ParksEdited?.Invoke(ps.Base);
                return;
            }

            if (e.Button == MouseButtons.Left && _rwDrag != null)
            {
                bool changed = _rwMoved;
                _rwDrag = null;
                _rwMoved = false;
                Invalidate();
                if (changed && _rwPrepared != null) RunwaysEdited?.Invoke(_rwPrepared.Name);
                return;
            }

            if (e.Button == MouseButtons.Left && _dragFlight != "")
            {
                bool moved = _dragMoved;
                string fl = _dragFlight;
                int ix = _dragIndex;
                _dragFlight = "";
                _dragMoved = false;
                _dragInfo = "";
                DropDragCache();
                if (moved)
                {
                    WaypointDropped?.Invoke(fl, ix);
                    Invalidate();
                    return;
                }
            }

            if (e.Button == MouseButtons.Right && _drawTool != "")
            {
                DrawRightClicked?.Invoke();
                return;
            }

            // Clic droit sur un plan de vol (carte de mission, hors règle et hors mode crayon) : le vol sort de la sélection
            if (e.Button == MouseButtons.Right && !_rulerEnabled && !_moveEnabled && _spread == null && _drawingGroups.ContainsKey("plans"))
            {
                DeselectFlightAt(e.Location);
                return;
            }

            if (e.Button != MouseButtons.Left || _panning)
                return;

            // Bouton "Use OpenStreetMap" du message (le serveur de tuiles refuse) : la fenêtre change de style
            if (_btnRect != Rectangle.Empty && _btnRect.Contains(e.Location))
            {
                IMapStyleSwitcher sw = FindForm() as IMapStyleSwitcher;
                if (sw != null) sw.SwitchToOsm();
                return;
            }

            // Outil de dessin actif : le clic est transmis à la fenêtre (avant la règle et le choix des vols / bases)
            if (_drawTool != "")
            {
                double dwx, dwy;
                ToWorld(e.X, e.Y, out dwx, out dwy);
                DrawClicked?.Invoke(dwx, dwy, 1.0 / _scale);
                return;
            }

            // Après "Add" : ce clic place la nouvelle place d'hélicoptère
            if (_parkAdd)
            {
                double px, py;
                ToWorld(e.X, e.Y, out px, out py);
                ParkAddMode = false;
                ParkAddClicked?.Invoke(px, py);
                return;
            }
            if (_parkSel != null) { _parkSel = null; ParkSelected?.Invoke(null); Invalidate(); }

            if (_rulerEnabled)
            {
                double x, y;
                ToWorld(e.X, e.Y, out x, out y);
                if (!_hasA || _hasB)
                {
                    _ax = x; _ay = y;
                    _hasA = true; _hasB = false;
                }
                else
                {
                    _bx = x; _by = y;
                    _hasB = true;
                }
                Invalidate();
                return;
            }

            // Un tas est déjà éclaté : un clic sur une icône la choisit, ailleurs il se referme
            if (_spread != null)
            {
                int si = SpreadHit(e.Location);
                if (si >= 0) SpreadChoose(_spread[si]); else CloseSpread(true);
                return;
            }

            // Carte de mission, CTRL + clic : le vol sous la souris entre dans la sélection ou en sort, AVANT tout le reste
            // (éclatement des icônes, waypoint, unité au sol, base : avant, ils volaient le clic et la sélection se perdait)
            if (_drawingGroups.ContainsKey("plans") && (ModifierKeys & Keys.Control) == Keys.Control)
            {
                ToggleFlightAt(e.Location);
                return;
            }

            // Carte de mission : plusieurs icônes superposées sous le clic (waypoints de plusieurs vols, base) -> elles s'écartent
            if (_drawingGroups.ContainsKey("plans") && TryPickSpread(e.Location))
                return;

            // Carte de mission : un waypoint sous le clic passe avant le reste
            if (_drawingGroups.ContainsKey("plans"))
            {
                Map_Drawing wp = HitWaypoint(e.Location);
                if (wp != null)
                {
                    _selectedFlight = wp.Name;
                    _selSet.Clear();
                    _selSet.Add(wp.Name);
                    SetSelectedWaypoint(wp.Name, wp.Index);
                    WaypointSelected?.Invoke(wp.Name, wp.Index);
                    return;
                }
            }

            // Unité au sol sous le clic (si elles sont affichées)
            Map_GroundUnit gu = HitGround(e.Location);
            if (gu != null && HitTest(e.Location) == null)
            {
                _selGround = gu;
                Invalidate();
                GroundClicked?.Invoke(gu);
                return;
            }
            if (_selGround != null) { _selGround = null; Invalidate(); }
            GroundDismissed?.Invoke();

            Map_Base hit = HitTest(e.Location);
            if (hit != null)
            {
                _selectedName = hit.Name;
                Invalidate();
                BaseSelected?.Invoke(hit.Name);
                return;
            }

            // Carte de mission : sinon on cherche un plan de vol sous le clic (clics répétés = vol suivant)
            if (_drawingGroups.ContainsKey("plans"))
            {
                List<string> names = HitFlights(e.Location);
                string chosen = "";

                if (names.Count > 0)
                {
                    string key = string.Join("|", names);
                    bool same = key == _cycleKey && Math.Abs(e.X - _cycleAt.X) <= 8 && Math.Abs(e.Y - _cycleAt.Y) <= 8;
                    _cycleIndex = same ? (_cycleIndex + 1) % names.Count : 0;
                    _cycleKey = key;
                    _cycleAt = e.Location;
                    chosen = names[_cycleIndex];
                }
                else
                {
                    _cycleKey = "";
                }

                if (chosen != _selectedFlight || chosen != "")
                {
                    if (chosen != _selWpFlight) { _selWpFlight = ""; _selWpIndex = -1; }
                    _selectedFlight = chosen;
                    _selSet.Clear();
                    if (chosen != "") _selSet.Add(chosen);
                    Invalidate();
                    FlightsSelected?.Invoke(_selSet.ToList());
                }
            }
        }

    }
}
