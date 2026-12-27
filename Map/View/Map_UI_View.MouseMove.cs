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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : position sous la souris (X / Y, lat / lon), mouvement de souris, molette, clavier
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Position sous la souris : X / Y de la mission DCS (x = nord, y = est) et latitude / longitude
        // ------------------------------------------------------------------

        private void UpdateCoord(Point p)
        {
            if (Width < 20) return;

            if (_lblCoord == null)
            {
                _lblCoord = new Label
                {
                    AutoSize = false, Size = new Size(330, 38), BackColor = Color.FromArgb(32, 32, 32), ForeColor = Color.Gainsboro,
                    Font = new Font("Consolas", 9f), TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(6, 0, 0, 0),
                    Cursor = Cursors.Hand, Visible = false
                };
                _lblCoord.Click += (s, e) => CopyCoord();
                Controls.Add(_lblCoord);
                _lblCoord.Location = new Point(250, Height - 48);
            }

            double x, y;
            ToWorld(p.X, p.Y, out x, out y);
            var inv = CultureInfo.InvariantCulture;
            string l1 = "X " + x.ToString("0", inv) + "   Y " + y.ToString("0", inv) + "   (DCS)";
            string l2;
            string copy = "x = " + x.ToString("0.##", inv) + ",\r\ny = " + y.ToString("0.##", inv) + ",";

            Map_Projection pr = _bg != null ? _bg.Proj : null;
            if (pr != null)
            {
                double lat, lon;
                Map_Web.DcsToLatLon(pr, x, y, out lat, out lon);
                l2 = "Lat " + lat.ToString("0.00000", inv) + "   Lon " + lon.ToString("0.00000", inv) + "   (click: copy)";
                copy += "\r\n-- lat " + lat.ToString("0.000000", inv) + "  lon " + lon.ToString("0.000000", inv);
            }
            else l2 = "(click: copy)";

            _coordText = copy;
            _lblCoord.Text = l1 + "\r\n" + l2;
            if (!_lblCoord.Visible)
            {
                _lblCoord.Visible = true;
                _lblCoord.BringToFront();
            }
        }

        private void CopyCoord()
        {
            if (_coordText == "" || _lblCoord == null) return;
            try { Clipboard.SetText(_coordText); }
            catch { return; }               // presse-papiers pris par une autre application : on ne bloque pas la carte

            _lblCoord.ForeColor = Color.LightGreen;
            if (_coordTimer == null)
            {
                _coordTimer = new Timer { Interval = 700 };
                _coordTimer.Tick += (s, e) => { _coordTimer.Stop(); _lblCoord.ForeColor = Color.Gainsboro; };
            }
            _coordTimer.Stop();
            _coordTimer.Start();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            _mouse = e.Location;
            UpdateCoord(e.Location);
            if (ScrubMouseMove(e)) return;          // glissé du temps (clic gauche + clic droit) : la carte ne bouge pas

            if (GroupMouseMove(e)) return;

            if (_spread != null && e.Button == MouseButtons.None)
            {
                UpdateSpreadHover(e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left && _parkDrag != null)
            {
                DragPark(e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left && _rwDrag != null)
            {
                DragRunway(e.Location);
                return;
            }

            if (e.Button == MouseButtons.Left && _drawGrab)
            {
                double gx, gy;
                ToWorld(e.X, e.Y, out gx, out gy);
                DrawDragMove?.Invoke(gx, gy);
                return;
            }

            if (e.Button == MouseButtons.Left && _dragFlight != "")
            {
                if (!_dragMoved && (Math.Abs(e.X - _downPoint.X) > 3 || Math.Abs(e.Y - _downPoint.Y) > 3))
                {
                    _dragMoved = true;
                    BuildDragCache();
                }

                if (_dragMoved)
                {
                    double wx, wy;
                    ToWorld(e.X, e.Y, out wx, out wy);
                    WaypointMoving?.Invoke(_dragFlight, _dragIndex, wx, wy);
                }
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (!_panning && (Math.Abs(e.X - _downPoint.X) > 4 || Math.Abs(e.Y - _downPoint.Y) > 4))
                {
                    _panning = true;
                    CloseSpread(true);
                }

                if (_panning)
                {
                    _ox += e.X - _lastMouse.X;
                    _oy += e.Y - _lastMouse.Y;
                    _userMoved = true;
                    Invalidate();
                }
                _lastMouse = e.Location;
                return;
            }

            if (_drawTool != "")
            {
                Cursor = Cursors.Cross;
                double dwx, dwy;
                ToWorld(e.X, e.Y, out dwx, out dwy);
                DrawMoved?.Invoke(dwx, dwy);
                return;
            }

            if (_rulerEnabled)
            {
                if (_hasA && !_hasB)
                    Invalidate();           // le trait suit la souris
            }
            else
            {
                Map_Runway hr; int hp;
                Map_ParkSpot hs; int hpart;
                if (_btnRect != Rectangle.Empty && _btnRect.Contains(e.Location)) Cursor = Cursors.Hand;       // bouton "Use OpenStreetMap" du message
                else if (_parkAdd) Cursor = Cursors.Cross;
                else if (_parkShow && HitPark(e.Location, out hs, out hpart)) Cursor = hpart == 1 ? Cursors.Cross : Cursors.SizeAll;
                else if (_runwayEdit && HitRunwayHandle(e.Location, out hr, out hp)) Cursor = Cursors.SizeAll;
                else Cursor = HitTest(e.Location) != null ? Cursors.Hand : Cursors.Default;
            }
        }


        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            CloseSpread(true);

            float factor = e.Delta > 0 ? 1.25f : 0.8f;
            float newScale = Math.Max(_fitScale * 0.4f, Math.Min(MaxPxPerM, _scale * factor));
            factor = newScale / _scale;

            // Le point sous la souris reste sous la souris
            _ox = e.X - (e.X - _ox) * factor;
            _oy = e.Y - (e.Y - _oy) * factor;
            _scale = newScale;
            _userMoved = true;
            Invalidate();
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (_drawTool != "" && DrawKey != null) DrawKey(e.KeyCode);
            if (e.KeyCode == Keys.Escape)
            {
                CloseSpread(true);
                ClearRuler();
                if (_parkAdd) ParkAddMode = false;
            }
            else if (e.KeyCode == Keys.Delete && _parkShow && _parkSel != null)
            {
                ParkDeleteRequested?.Invoke();
            }
        }

    }
}
