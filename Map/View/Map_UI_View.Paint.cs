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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : dessin principal (OnPaint, PaintScene, fond, cercles, zones AAA, anneau du waypoint choisi)
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Dessin
        // ------------------------------------------------------------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (DrawFlash(g)) return;       // repère animé sur la zone choisie dans la liste

            // Déplacement de waypoint en cours : image mémorisée + vol déplacé seulement
            if (_dragCache != null && _dragCache.Width == Width && _dragCache.Height == Height)
            {
                g.DrawImageUnscaled(_dragCache, 0, 0);
                DrawLive(g);
                List<Map_Drawing> list;
                if (_shownGroups.Contains("plans") && _drawingGroups.TryGetValue("plans", out list))
                    DrawGroup(g, list.Where(x => x.Name == _dragFlight || InGroupDrag(x.Name)).ToList());      // vol tiré, ou vols du déplacement groupé (Map_UI_View.Group.cs)
                DrawWpGroup(g);
                DrawSelectionOverlay(g);
                return;
            }

            PaintScene(g);
        }

        // Lecture du debrief : le fond (tuiles, grille, bases) est mémorisé dans une image tant que la vue ne bouge pas ; seul ce qui est par-dessus est redessiné à chaque image
        private bool _playCache;
        private Bitmap _playBmp;
        private float _pbScale, _pbOx, _pbOy;
        private int _pbTick;
        private double _pbStep;
        private bool _pbBg;

        public bool PlayCache
        {
            get { return _playCache; }
            set { _playCache = value; DropPlayBmp(); }
        }

        private void DropPlayBmp()
        {
            if (_playBmp != null) { _playBmp.Dispose(); _playBmp = null; }
        }

        private void PaintScene(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // La vue a bougé (zoom, déplacement, taille) : on redemandera les tuiles fines dans un instant
            if (_scale != _seenScale || _ox != _seenOx || _oy != _seenOy || Width != _seenW || Height != _seenH)
            {
                _seenScale = _scale; _seenOx = _ox; _seenOy = _oy; _seenW = Width; _seenH = Height;
                _detailTimer.Stop();
                _detailTimer.Start();
            }

            double stepKm;
            bool bgDrawn;
            if (_playCache && Width > 0 && Height > 0)
            {
                int now = Environment.TickCount;
                if (_playBmp == null || _playBmp.Width != Width || _playBmp.Height != Height || _pbScale != _scale || _pbOx != _ox || _pbOy != _oy || unchecked(now - _pbTick) > 2000)
                {
                    DropPlayBmp();
                    _playBmp = new Bitmap(Width, Height);
                    using (Graphics bg = Graphics.FromImage(_playBmp))
                    {
                        bg.SmoothingMode = SmoothingMode.AntiAlias;
                        PaintBackdrop(bg, out _pbStep, out _pbBg);
                    }
                    _pbScale = _scale; _pbOx = _ox; _pbOy = _oy; _pbTick = now;        // refait au plus tard toutes les 2 secondes (tuiles qui arrivent)
                }
                g.DrawImageUnscaled(_playBmp, 0, 0);
                stepKm = _pbStep;
                bgDrawn = _pbBg;
            }
            else
                PaintBackdrop(g, out stepKm, out bgDrawn);

            // Dessin externe (carte des événements du debrief) : par-dessus tout, sous la règle
            if (OverlayPaint != null)
            {
                try { OverlayPaint(g); }
                catch (Exception ex) { DCE_Manager.Utils.FormUtils.LogRegister("Map_UI_View | overlay : " + ex.Message); }
            }

            DrawRuler(g);
            DrawWpGroup(g);
            DrawScaleBar(g, stepKm);
            DrawAreaInfo(g);
            DrawTileProblem(g);         // message du serveur de tuiles qui refuse (Map_UI_View.Background.cs)
            DrawBrand(g);
            DrawSpread(g);

            if (bgDrawn)
            {
                string attr = (_bg != null && _bg.Attribution != "" ? _bg.Attribution : "© OpenStreetMap contributors") + "  |  Airports and runways: OurAirports";
                SizeF sz = g.MeasureString(attr, _fontLabel);
                g.DrawString(attr, _fontLabel, Brushes.Gainsboro, Width - sz.Width - 6, Height - 20);
            }

            if (_bases.Count == 0)
                g.DrawString("No airbase with a position found for this campaign.", _fontBold, Brushes.Gainsboro, 20, 40);
        }

        // Tuiles du fond : chaque tuile est un petit parallélogramme (ses 3 coins sont déjà en coordonnées DCS)
        private bool DrawBackground(Graphics g)
        {
            if (!_showBg || _bg == null || (_bg.Mosaic == null && _bg.Tiles.Count == 0))
                return false;

            // Pendant un déplacement / zoom, on dessine en qualité réduite : bien plus fluide
            bool moving = _detailTimer.Enabled;
            g.InterpolationMode = moving ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;

            if (_bg.Detail != null) DrawTiles(g, _bg.Detail.AreaDrawList);      // zone demandée (dessous : le fond de la zone de combat passe par-dessus)

            if (_bg.Mosaic != null) DrawMosaic(g);
            else DrawTiles(g, _bg.Tiles);

            if (_bg.Detail != null) DrawTiles(g, _bg.Detail.DrawList);

            g.FillRectangle(_dimBrush, ClientRectangle);        // assombrit le fond pour garder les noms lisibles
            return true;
        }

        // La mosaïque est alignée sur le nord : seule la partie visible est dessinée, en une seule opération
        private void DrawMosaic(Graphics g)
        {
            Map_Background bg = _bg;
            double pix = bg.MosaicPix;
            int w = bg.Mosaic.Width, h = bg.Mosaic.Height;

            // Partie visible de l'écran, en pixels de la mosaïque
            double left = ((0 - _ox) / _scale - bg.MosaicMinY) / pix;
            double right = ((Width - _ox) / _scale - bg.MosaicMinY) / pix;
            double top = (bg.MosaicMaxX - (_oy - 0) / _scale) / pix;
            double bottom = (bg.MosaicMaxX - (_oy - Height) / _scale) / pix;

            left = Math.Max(0, Math.Floor(left)); top = Math.Max(0, Math.Floor(top));
            right = Math.Min(w, Math.Ceiling(right)); bottom = Math.Min(h, Math.Ceiling(bottom));
            if (right <= left || bottom <= top) return;

            // Où ce morceau tombe à l'écran
            float dl = _ox + (float)((bg.MosaicMinY + left * pix) * _scale);
            float dt = _oy - (float)((bg.MosaicMaxX - top * pix) * _scale);
            float dw = (float)((right - left) * pix * _scale);
            float dh = (float)((bottom - top) * pix * _scale);

            g.DrawImage(bg.Mosaic, new PointF[] { new PointF(dl, dt), new PointF(dl + dw, dt), new PointF(dl, dt + dh) },
                new RectangleF((float)left, (float)top, (float)(right - left), (float)(bottom - top)), GraphicsUnit.Pixel, _dim);
        }

        // Frontières et zones dessinées dans l'éditeur de mission
        private void DrawDrawings(Graphics g)
        {
            DrawGround(g);
            foreach (string group in GroupOrder)
            {
                List<Map_Drawing> list;
                if (_shownGroups.Contains(group) && _drawingGroups.TryGetValue(group, out list))
                {
                    if (group == "camp") DrawZoneHatch(g);
                    DrawGroup(g, list);
                    if (group == "aaa") DrawAaaHatch(g);
                }
            }

            if (_cacheSkip == "") DrawSelectionOverlay(g);
        }

        // Tout ce qui est sous le dessin externe : fond, grille, tracés, bases, parkings
        private void PaintBackdrop(Graphics g, out double stepKm, out bool bgDrawn)
        {
            g.Clear(BackColor);
            bgDrawn = DrawBackground(g);
            stepKm = DrawGrid(g);
            try { DrawDrawings(g); }
            catch (Exception ex) { DCE_Manager.Utils.FormUtils.LogRegister("Map_UI_View | tracés : " + ex.Message); }

            // La base choisie est dessinée en dernier, pour rester visible
            Map_Base selected = null;
            foreach (Map_Base b in _bases)
            {
                if (string.Equals(b.Name, _selectedName, StringComparison.OrdinalIgnoreCase))
                {
                    selected = b;
                    continue;
                }
                DrawBase(g, b, false);
            }
            if (selected != null)
                DrawBase(g, selected, true);

            if (_parkShow) DrawParks(g, selected);

            if (_runwayEdit)
            {
                if (selected != null && !selected.IsFarp) DrawRunwayEdit(g, selected);
                else g.DrawString("Runway editing: click a base, then drag the round handles at the ends of its runway.", _fontBold, Brushes.Gold, 20, 44);
            }
        }

        // Vrai pendant un zoom / déplacement (la vue redemande ses tuiles fines dans un instant) : les dessins externes peuvent se simplifier
        internal bool IsMoving { get { return _detailTimer.Enabled; } }

        // Grand cercle (zoom fort : un rayon de plusieurs milliers de pixels) : GDI+ est très lent sur une telle ellipse, surtout en pointillés.
        // On le dessine donc comme un polygone découpé aux bords de l'écran.
        private void DrawBigCircle(Graphics g, PointF c, float rr, Map_Drawing d)
        {
            int n = rr > 6000f ? 360 : 180;
            var poly = new PointF[n];
            for (int i = 0; i < n; i++)
            {
                double a = 2 * Math.PI * i / n;
                poly[i] = new PointF(c.X + (float)Math.Cos(a) * rr, c.Y + (float)Math.Sin(a) * rr);
            }
            if (d.Fill.A > 0)
            {
                PointF[] cl = ClipPolygon(poly, ClipArea);
                if (cl.Length >= 3)
                    using (var fb = new SolidBrush(d.Fill)) g.FillPolygon(fb, cl);
            }
            using (var cp = new Pen(d.Line, d.Thickness))
            {
                if (d.Dashed) cp.DashStyle = DashStyle.Dash;
                DrawClippedLines(g, cp, poly, true);
            }
        }

        // Hachures denses sur les zones AAA à éviter (surface de chaque zone, découpée au polygone)
        private void DrawAaaHatch(Graphics g)
        {
            if (_aaaHatch.Count == 0) return;
            var view = new RectangleF(-50, -50, Width + 100, Height + 100);
            foreach (Map_AaaZones.Hatch a in _aaaHatch)
            {
                var pts = new PointF[a.Pts.Count];
                bool ok = pts.Length >= 3;
                for (int i = 0; ok && i < pts.Length; i++)
                {
                    pts[i] = ToScreen(a.Pts[i][0], a.Pts[i][1]);
                    if (!Finite(pts[i]) || Math.Abs(pts[i].X) > 1e6f || Math.Abs(pts[i].Y) > 1e6f) ok = false;
                }
                if (!ok) continue;
                float minX = pts.Min(q => q.X), maxX = pts.Max(q => q.X), minY = pts.Min(q => q.Y), maxY = pts.Max(q => q.Y);
                if (!view.IntersectsWith(new RectangleF(minX, minY, maxX - minX, maxY - minY))) continue;

                // Polygone découpé aux bords de l'écran puis rempli en hachures : pas de région GDI+ (très lente quand la zone dépasse l'écran de loin)
                PointF[] cl = ClipPolygon(pts, ClipArea);
                if (cl.Length < 3) continue;

                GraphicsState st = g.Save();
                try
                {
                    g.SmoothingMode = SmoothingMode.None;      // hachures plus nettes, et plus rapides
                    using (var hb = new HatchBrush(HatchStyle.DarkUpwardDiagonal, Color.FromArgb(210, a.Color), Color.Transparent))
                        g.FillPolygon(hb, cl);
                }
                finally { g.Restore(st); }
            }
        }

        // Anneau doré du waypoint choisi + petite bulle d'info pendant le déplacement
        private void DrawSelectionOverlay(Graphics g)
        {
            if (_selWpFlight != "" && _shownGroups.Contains("plans"))
            {
                PointF sp = ToScreen(_selWpX, _selWpY);
                if (Finite(sp))
                    using (var ring = new Pen(Color.Gold, 2.5f))
                        g.DrawEllipse(ring, sp.X - 11, sp.Y - 11, 22, 22);
            }

            if (_dragInfo != "")
            {
                SizeF sz = g.MeasureString(_dragInfo, _fontBold);
                float bx = _mouse.X + 18, by = _mouse.Y + 18;
                if (bx + sz.Width + 10 > Width) bx = _mouse.X - sz.Width - 24;
                if (by + sz.Height + 8 > Height) by = _mouse.Y - sz.Height - 24;
                using (var back = new SolidBrush(Color.FromArgb(230, 20, 20, 20)))
                    g.FillRectangle(back, bx, by, sz.Width + 10, sz.Height + 6);
                g.DrawString(_dragInfo, _fontBold, Brushes.White, bx + 5, by + 3);
            }
        }

        // Cadenas fermé de 10 x 15 px (x, y = coin haut gauche) : anse noire, corps jaune
        private static void DrawPadlock(Graphics g, float x, float y)
        {
            using (var pen = new Pen(Color.Black, 3.2f))
                g.DrawArc(pen, x + 1.5f, y, 7f, 10f, 180, 180);
            using (var pen = new Pen(Color.FromArgb(235, 235, 235), 1.4f))
                g.DrawArc(pen, x + 1.5f, y, 7f, 10f, 180, 180);
            var body = new RectangleF(x, y + 5.5f, 10f, 8f);
            using (var br = new SolidBrush(Color.FromArgb(255, 205, 40))) g.FillRectangle(br, body);
            g.DrawRectangle(Pens.Black, body.X, body.Y, body.Width, body.Height);
            g.FillEllipse(Brushes.Black, x + 3.8f, y + 8f, 2.4f, 2.4f);
        }

    }
}
