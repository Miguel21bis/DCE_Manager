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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : découpe des tracés (GDI+ refuse les coordonnées géantes) et tuiles
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Découpe des tracés : GDI+ refuse (ArgumentException) les coordonnées géantes,
        //  ce qui arrive dès qu'on zoome sur une frontière de 800 km. On ne dessine donc que ce qui touche l'écran.
        // ------------------------------------------------------------------

        internal RectangleF ClipArea
        {
            get { return new RectangleF(-60, -60, Width + 120, Height + 120); }
        }

        private static bool Finite(PointF p)
        {
            return !(float.IsNaN(p.X) || float.IsNaN(p.Y) || float.IsInfinity(p.X) || float.IsInfinity(p.Y));
        }

        // Liang-Barsky : garde la partie du segment qui est dans le rectangle
        private static bool ClipSegment(PointF a, PointF b, RectangleF r, out PointF ca, out PointF cb)
        {
            ca = a; cb = b;
            double dx = b.X - a.X, dy = b.Y - a.Y, t0 = 0, t1 = 1;
            double[] p = { -dx, dx, -dy, dy };
            double[] q = { a.X - r.Left, r.Right - a.X, a.Y - r.Top, r.Bottom - a.Y };

            for (int i = 0; i < 4; i++)
            {
                if (p[i] == 0)
                {
                    if (q[i] < 0) return false;
                    continue;
                }
                double t = q[i] / p[i];
                if (p[i] < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
                else { if (t < t0) return false; if (t < t1) t1 = t; }
            }
            ca = new PointF((float)(a.X + t0 * dx), (float)(a.Y + t0 * dy));
            cb = new PointF((float)(a.X + t1 * dx), (float)(a.Y + t1 * dy));
            return true;
        }

        internal void DrawClippedLines(Graphics g, Pen pen, PointF[] pts, bool closed)
        {
            RectangleF r = ClipArea;
            var run = new List<PointF>();
            int n = pts.Length;
            int segments = closed ? n : n - 1;

            for (int i = 0; i < segments; i++)
            {
                PointF a = pts[i], b = pts[(i + 1) % n];
                PointF ca, cb;

                if (!Finite(a) || !Finite(b) || !ClipSegment(a, b, r, out ca, out cb))
                {
                    FlushRun(g, pen, run);
                    continue;
                }

                if (ca == a && cb == b)
                {
                    if (run.Count == 0) run.Add(a);
                    run.Add(b);
                }
                else
                {
                    FlushRun(g, pen, run);
                    g.DrawLine(pen, ca, cb);
                }
            }
            FlushRun(g, pen, run);
        }

        private static void FlushRun(Graphics g, Pen pen, List<PointF> run)
        {
            if (run.Count >= 2) g.DrawLines(pen, run.ToArray());
            run.Clear();
        }

        // Sutherland-Hodgman : polygone découpé aux bords du rectangle (pour le remplissage)
        internal static PointF[] ClipPolygon(PointF[] poly, RectangleF r)
        {
            List<PointF> cur = new List<PointF>(poly);
            for (int edge = 0; edge < 4 && cur.Count > 0; edge++)
            {
                var next = new List<PointF>();
                for (int i = 0; i < cur.Count; i++)
                {
                    PointF a = cur[i], b = cur[(i + 1) % cur.Count];
                    bool ina = Inside(a, edge, r), inb = Inside(b, edge, r);
                    if (ina) next.Add(a);
                    if (ina != inb) next.Add(Cross(a, b, edge, r));
                }
                cur = next;
            }
            return cur.ToArray();
        }

        private static bool Inside(PointF p, int edge, RectangleF r)
        {
            switch (edge)
            {
                case 0: return p.X >= r.Left;
                case 1: return p.X <= r.Right;
                case 2: return p.Y >= r.Top;
                default: return p.Y <= r.Bottom;
            }
        }

        private static PointF Cross(PointF a, PointF b, int edge, RectangleF r)
        {
            float x = edge == 0 ? r.Left : r.Right;
            float y = edge == 2 ? r.Top : r.Bottom;
            if (edge <= 1)
            {
                float t = (x - a.X) / (b.X - a.X);
                return new PointF(x, a.Y + t * (b.Y - a.Y));
            }
            else
            {
                float t = (y - a.Y) / (b.Y - a.Y);
                return new PointF(a.X + t * (b.X - a.X), y);
            }
        }

        private void DrawTiles(Graphics g, List<Map_Tile> tiles)
        {
            foreach (Map_Tile t in tiles)
            {
                PointF tl = ToScreen(t.TlX, t.TlY);
                PointF tr = ToScreen(t.TrX, t.TrY);
                PointF bl = ToScreen(t.BlX, t.BlY);

                // Hors de l'écran : on ne dessine pas
                float minX = Math.Min(tl.X, Math.Min(tr.X, bl.X));
                float maxX = Math.Max(tl.X, Math.Max(tr.X, bl.X + (tr.X - tl.X)));
                float minY = Math.Min(tl.Y, Math.Min(tr.Y, bl.Y));
                float maxY = Math.Max(tl.Y, Math.Max(tr.Y, bl.Y + (tr.Y - tl.Y)));
                if (maxX < 0 || minX > Width || maxY < 0 || minY > Height)
                    continue;

                g.DrawImage(t.Image, new PointF[] { tl, tr, bl }, t.Src, GraphicsUnit.Pixel, _dim);
            }
        }

    }
}
