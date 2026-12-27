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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : réglage des pistes d'une base à la souris (Map)
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Réglage des pistes à la souris (base choisie) : un bout se tire (l'autre reste en place), le carré du milieu déplace la piste
        // ------------------------------------------------------------------

        // Envoyé au lâcher : la base dont les pistes ont changé (ses Runways sont déjà à jour)
        public event Action<string> RunwaysEdited;

        private bool _runwayEdit;
        private Map_Base _rwPrepared;           // base dont la liste de pistes a été préparée (doublons regroupés)
        private Map_Runway _rwVirtual;          // base sans piste : une piste de départ proposée, ajoutée à la base au premier déplacement
        private Map_Runway _rwDrag;
        private int _rwPart;                    // 0 = bout du côté du cap, 1 = l'autre bout, 2 = milieu
        private double _rwFixX, _rwFixY;        // bout qui ne bouge pas
        private double _rwGrabX, _rwGrabY;      // milieu : écart entre la souris et le centre de la piste
        private bool _rwMoved;

        public bool RunwayEdit
        {
            get { return _runwayEdit; }
            set { _runwayEdit = value; _rwPrepared = null; _rwDrag = null; Invalidate(); }
        }

        public Map_Base GetBase(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (Map_Base b in _bases)
                if (string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)) return b;
            return null;
        }

        private Map_Base EditBase()
        {
            Map_Base b = GetBase(_selectedName);
            return (b == null || b.IsFarp || IsCarrier(b)) ? null : b;
        }

        private List<Map_Runway> EditList(Map_Base b)
        {
            if (!ReferenceEquals(_rwPrepared, b))
            {
                b.Runways = Map_RunwayData.Merged(b);       // une piste = une ligne, avec sa position absolue
                _rwPrepared = b;
                _rwVirtual = null;
            }
            if (b.Runways.Count > 0) return b.Runways;

            if (_rwVirtual == null) _rwVirtual = new Map_Runway { Hdg = 0, Length = 2500, X = b.X, Y = b.Y };
            return new List<Map_Runway> { _rwVirtual };
        }

        // Les deux bouts d'une piste (A = côté du cap) en coordonnées DCS
        private static void RunwayEnds(Map_Runway r, out double ax, out double ay, out double bx, out double by)
        {
            double a = r.Hdg * Math.PI / 180.0, half = r.Length / 2;
            double ux = Math.Cos(a), uy = Math.Sin(a);
            ax = r.X + half * ux; ay = r.Y + half * uy;
            bx = r.X - half * ux; by = r.Y - half * uy;
        }

        private static float Dist2(PointF p, Point m)
        {
            return (p.X - m.X) * (p.X - m.X) + (p.Y - m.Y) * (p.Y - m.Y);
        }

        // Poignée sous la souris : les bouts d'abord, puis le milieu
        private bool HitRunwayHandle(Point mouse, out Map_Runway rw, out int part)
        {
            rw = null; part = -1;
            Map_Base b = EditBase();
            if (b == null) return false;

            float best = 11f * 11f;
            foreach (Map_Runway r in EditList(b))
            {
                double ax, ay, bx, by;
                RunwayEnds(r, out ax, out ay, out bx, out by);
                PointF pa = ToScreen(ax, ay), pb = ToScreen(bx, by);
                if (!Finite(pa) || !Finite(pb)) continue;

                float da = Dist2(pa, mouse), db = Dist2(pb, mouse);
                if (da < best) { best = da; rw = r; part = 0; }
                if (db < best) { best = db; rw = r; part = 1; }
            }
            if (rw != null) return true;

            best = 9f * 9f;
            foreach (Map_Runway r in EditList(b))
            {
                double ax, ay, bx, by;
                RunwayEnds(r, out ax, out ay, out bx, out by);
                PointF pa = ToScreen(ax, ay), pb = ToScreen(bx, by), pc = ToScreen(r.X, r.Y);
                if (!Finite(pa) || !Finite(pb) || !Finite(pc)) continue;
                if (Dist2(pa, new Point((int)pb.X, (int)pb.Y)) < 30f * 30f) continue;      // piste trop petite à l'écran : pas de poignée au milieu

                float dc = Dist2(pc, mouse);
                if (dc < best) { best = dc; rw = r; part = 2; }
            }
            return rw != null;
        }

        private void DragRunway(Point p)
        {
            if (!_rwMoved)
            {
                if (Math.Abs(p.X - _downPoint.X) <= 3 && Math.Abs(p.Y - _downPoint.Y) <= 3) return;
                _rwMoved = true;
                Map_Base eb = EditBase();
                if (eb != null && eb.Runways.Count == 0 && ReferenceEquals(_rwDrag, _rwVirtual)) eb.Runways.Add(_rwVirtual);
            }

            double wx, wy;
            ToWorld(p.X, p.Y, out wx, out wy);

            if (_rwPart == 2)
            {
                _rwDrag.X = wx - _rwGrabX;
                _rwDrag.Y = wy - _rwGrabY;
            }
            else
            {
                double dn = wx - _rwFixX, de = wy - _rwFixY;        // du bout fixe vers la souris (nord, est)
                double len = Math.Sqrt(dn * dn + de * de);
                if (len < 1) return;

                double hdg = Math.Atan2(de, dn) * 180.0 / Math.PI;
                if (_rwPart == 1) hdg += 180;                        // le bout tiré est du côté opposé au cap
                hdg = Math.Round(((hdg % 360) + 360) % 360);
                len = Math.Max(100, Math.Round(len / 10.0) * 10);

                double a = hdg * Math.PI / 180.0, ux = Math.Cos(a), uy = Math.Sin(a);
                double sign = _rwPart == 0 ? 1 : -1;                 // bout A : centre = bout fixe + moitié vers le cap ; bout B : l'inverse
                _rwDrag.Hdg = hdg;
                _rwDrag.Length = len;
                _rwDrag.X = _rwFixX + sign * (len / 2) * ux;
                _rwDrag.Y = _rwFixY + sign * (len / 2) * uy;
            }
            Invalidate();
        }

        private void DrawRunwayEdit(Graphics g, Map_Base b)
        {
            PointF bp = ToScreen(b.X, b.Y);
            if (Finite(bp))
            {
                // Le point de la base : petite croix
                using (var pen = new Pen(Color.White, 3.5f)) { g.DrawLine(pen, bp.X - 7, bp.Y, bp.X + 7, bp.Y); g.DrawLine(pen, bp.X, bp.Y - 7, bp.X, bp.Y + 7); }
                using (var pen = new Pen(Color.Black, 1.5f)) { g.DrawLine(pen, bp.X - 7, bp.Y, bp.X + 7, bp.Y); g.DrawLine(pen, bp.X, bp.Y - 7, bp.X, bp.Y + 7); }
            }

            foreach (Map_Runway r in EditList(b))
            {
                double ax, ay, bx, by;
                RunwayEnds(r, out ax, out ay, out bx, out by);
                PointF pa = ToScreen(ax, ay), pb = ToScreen(bx, by), pc = ToScreen(r.X, r.Y);
                if (!Finite(pa) || !Finite(pb) || Math.Abs(pa.X) > 1e6f || Math.Abs(pa.Y) > 1e6f || Math.Abs(pb.X) > 1e6f || Math.Abs(pb.Y) > 1e6f) continue;

                using (var pen = new Pen(Color.FromArgb(220, 255, 255, 255), 7f)) g.DrawLine(pen, pa, pb);
                using (var pen = new Pen(Color.FromArgb(240, 230, 60, 40), 3f)) g.DrawLine(pen, pa, pb);

                foreach (PointF h in new[] { pa, pb })
                {
                    g.FillEllipse(Brushes.White, h.X - 6, h.Y - 6, 12, 12);
                    using (var pen = new Pen(Color.FromArgb(230, 60, 40), 2.5f)) g.DrawEllipse(pen, h.X - 6, h.Y - 6, 12, 12);
                }
                if (Dist2(pa, new Point((int)pb.X, (int)pb.Y)) >= 30f * 30f)
                {
                    g.FillRectangle(Brushes.White, pc.X - 5, pc.Y - 5, 10, 10);
                    using (var pen = new Pen(Color.FromArgb(230, 60, 40), 2.5f)) g.DrawRectangle(pen, pc.X - 5, pc.Y - 5, 10, 10);
                }

                // Valeurs de la piste, à côté du milieu
                double h1 = ((r.Hdg % 180) + 180) % 180;
                string txt = h1.ToString("000") + "° / " + (h1 + 180).ToString("000") + "°   " + Map_Units.Alt(r.Length);
                SizeF sz = g.MeasureString(txt, _fontBold);
                float tx = pc.X + 12, ty = pc.Y + 10;
                using (var back = new SolidBrush(Color.FromArgb(200, 20, 20, 20)))
                    g.FillRectangle(back, tx - 3, ty - 1, sz.Width + 6, sz.Height + 2);
                g.DrawString(txt, _fontBold, Brushes.White, tx, ty);
            }
        }

    }
}
