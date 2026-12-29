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

    // Ajouts à la carte : glissé fluide (le fond devient une image, seul ce qui bouge est redessiné) et clic sur une base
    // pendant qu'un outil a la souris.
    internal partial class Map_UI_View
    {
        public void BeginLive()
        {
            DropDragCache();
            if (Width < 2 || Height < 2) return;
            _dragCache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_dragCache))
                PaintScene(g);
        }

        public void SetLive(List<Map_Drawing> list)
        {
            _drawingGroups["live"] = list;          // "live" n'est pas dans GroupOrder : dessiné seulement par DrawLive
            Invalidate();
            Update();                               // tout de suite : sinon les mouvements de souris passent avant (saccades)
        }

        public void EndLive()
        {
            DropDragCache();
            _drawingGroups.Remove("live");
            Invalidate();
        }

        // Appelé par OnPaint (Map_UI_View.Paint.cs) juste après l'image mémorisée
        private void DrawLive(Graphics g)
        {
            List<Map_Drawing> list;
            if (_drawingGroups.TryGetValue("live", out list)) DrawGroup(g, list);
        }

        // ---- Hachures des zones AAA de camp_zones (même trait que les AAA de base_mission) ----
        private List<Map_AaaZones.Hatch> _zoneHatch = new List<Map_AaaZones.Hatch>();

        public void SetZoneHatch(List<Map_AaaZones.Hatch> hatch)
        {
            _zoneHatch = hatch ?? new List<Map_AaaZones.Hatch>();
            Invalidate();
        }

        // Appelé par DrawDrawings (Map_UI_View.Paint.cs) avant le groupe "camp" : les contours et les noms restent au-dessus
        private void DrawZoneHatch(Graphics g)
        {
            foreach (Map_AaaZones.Hatch a in _zoneHatch)
            {
                PointF[] pts = a.Pts.Select(p => ToScreen(p[0], p[1])).ToArray();
                if (pts.Any(p => !(Math.Abs(p.X) <= 1e6f && Math.Abs(p.Y) <= 1e6f))) continue;
                PointF[] cl = ClipPolygon(pts, ClipArea);      // découpé à l'écran : pas de région GDI+, très lente
                if (cl.Length < 3) continue;

                GraphicsState st = g.Save();
                try
                {
                    g.SmoothingMode = SmoothingMode.None;
                    using (var hb = new HatchBrush(HatchStyle.DarkUpwardDiagonal, Color.FromArgb(210, a.Color), Color.Transparent))
                        g.FillPolygon(hb, cl);
                }
                finally { g.Restore(st); }
            }
        }

        // ---- Repère animé sur une zone choisie dans la liste : la carte est photographiée une fois, seul le repère bouge ----
        private const int FlashMs = 1200, FlashPulseMs = 400;
        private Bitmap _flashBmp;
        private Timer _flashTimer;
        private int _flashStart;
        private bool _flashLowRes;
        private float _flashScale, _flashOx, _flashOy;
        private List<List<double[]>> _flashShapes;

        // shapes = une liste de points (monde) par zone
        public void Flash(List<List<double[]>> shapes)
        {
            EndFlash();
            if (shapes == null || shapes.Count == 0 || Width < 100 || Height < 100 || _dragCache != null) return;

            BringIntoView(shapes.SelectMany(l => l).ToList());

            if (_flashTimer == null)
            {
                _flashTimer = new Timer { Interval = 30 };
                _flashTimer.Tick += FlashTick;
                MouseDown += (s, e) => EndFlash();
                Disposed += (s, e) => { EndFlash(); _flashTimer.Dispose(); };
            }
            _flashShapes = shapes;
            _flashStart = Environment.TickCount;
            TakeFlashPicture();
            _flashTimer.Start();
            Invalidate();
        }

        public void EndFlash()
        {
            if (_flashTimer != null) _flashTimer.Stop();
            if (_flashBmp == null) return;
            _flashBmp.Dispose();
            _flashBmp = null;
            Invalidate();
        }

        // Hors de l'écran : on centre (dézoom seulement si ça ne tient pas). Trop petite : on zoome. Sinon la carte ne bouge pas.
        private void BringIntoView(List<double[]> pts)
        {
            double minX = pts.Min(p => p[0]), maxX = pts.Max(p => p[0]), minY = pts.Min(p => p[1]), maxY = pts.Max(p => p[1]);
            float w = (float)(maxY - minY) * _scale, h = (float)(maxX - minX) * _scale;
            PointF c = ToScreen((minX + maxX) / 2, (minY + maxY) / 2);
            const float margin = 30f;
            bool visible = c.X - w / 2 >= margin && c.X + w / 2 <= Width - margin && c.Y - h / 2 >= margin && c.Y + h / 2 <= Height - margin;
            bool tooSmall = maxX - minX + maxY - minY > 1 && Math.Max(w, h) < 24         // un point seul n'est jamais "trop petit"
                && Math.Min(Width, Height) / Math.Max(Math.Max(maxX - minX, maxY - minY) * 1.2, 5000) > _scale * 1.2;

            if (tooSmall || (!visible && (w > Width - 2 * margin || h > Height - 2 * margin))) ZoomToBox(minX, maxX, minY, maxY);
            else if (!visible) CenterOn((minX + maxX) / 2, (minY + maxY) / 2);
        }

        private void TakeFlashPicture()
        {
            if (_flashBmp != null) _flashBmp.Dispose();
            _flashBmp = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(_flashBmp))
                PaintScene(g);
            _flashLowRes = _detailTimer.Enabled;          // la carte vient de bouger : fond en qualité réduite
            _flashScale = _scale; _flashOx = _ox; _flashOy = _oy;
        }

        private void FlashTick(object sender, EventArgs e)
        {
            if (_flashBmp == null || unchecked(Environment.TickCount - _flashStart) >= FlashMs) { EndFlash(); return; }
            if (_flashLowRes && !_detailTimer.Enabled) TakeFlashPicture();      // une seule fois : fond net
            Invalidate();
        }

        // Appelé au début d'OnPaint (Map_UI_View.Paint.cs) : true = tout est dessiné
        private bool DrawFlash(Graphics g)
        {
            if (_flashBmp == null) return false;
            if (_dragCache != null || _flashBmp.Width != Width || _flashBmp.Height != Height || _flashScale != _scale || _flashOx != _ox || _flashOy != _oy)
            {
                EndFlash();                               // l'utilisateur a zoomé, déplacé la carte...
                return false;
            }

            g.DrawImageUnscaled(_flashBmp, 0, 0);
            float t = (unchecked(Environment.TickCount - _flashStart) % FlashPulseMs) / (float)FlashPulseMs;
            float grow = 8 + 50 * (1 - t) * (1 - t);      // le repère se resserre sur la zone

            using (var back = new Pen(Color.FromArgb(190, 0, 0, 0), 6f))
            using (var front = new Pen(Color.Yellow, 3f))
                foreach (List<double[]> shape in _flashShapes)
                {
                    List<PointF> p = shape.Select(q => ToScreen(q[0], q[1])).ToList();
                    RectangleF r = RectangleF.FromLTRB(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X), p.Max(q => q.Y));
                    if (r.Width < 40 && r.Height < 40)        // petite zone ou point : un cercle
                    {
                        float rad = Math.Max(r.Width, r.Height) / 2 + grow + 6;
                        float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                        g.DrawEllipse(back, cx - rad, cy - rad, 2 * rad, 2 * rad);
                        g.DrawEllipse(front, cx - rad, cy - rad, 2 * rad, 2 * rad);
                    }
                    else
                    {
                        r.Inflate(grow, grow);
                        g.DrawRectangle(back, r.X, r.Y, r.Width, r.Height);
                        g.DrawRectangle(front, r.X, r.Y, r.Width, r.Height);
                    }
                }
            return true;
        }

        public void PickBaseAt(double x, double y)
        {
            Map_Base hit = HitTest(Point.Round(ToScreen(x, y)));
            if (hit == null) return;
            _selectedName = hit.Name;
            Invalidate();
            if (BaseSelected != null) BaseSelected(hit.Name);
        }
    }
}
