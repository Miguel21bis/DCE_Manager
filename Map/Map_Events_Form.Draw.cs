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
    // Carte des événements du debrief : dessin des événements sur la carte (couches, écartement des icônes, hachures AAA, éléments de cibles)
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Dessin des icônes (appelé par la carte, après les bases et les plans)
        // ------------------------------------------------------------------

        private static Color SideColor(string side)
        {
            if (side == "blue") return Color.FromArgb(70, 140, 255);
            if (side == "red") return Color.FromArgb(235, 70, 70);
            return Color.FromArgb(180, 180, 180);
        }

        private void PaintEvents(Graphics g)
        {
            _hits.Clear();
            _iconScale = ComputeIconScale();
            _focusNow = FocusFlight();
            UpdateRelated();
            DrawAaaHatch(g);
            DrawTracks(g);
            DrawVictories(g);
            DrawGroundKillers(g);
            if (_shown.Count == 0) { DrawTargetObjects(g); DrawTrackHeads(g); return; }

            int w = _view.Width, h = _view.Height;
            var bombs = new Dictionary<long, Cluster>();
            var scenery = new Dictionary<long, Cluster>();
            var ownBombs = new List<Map_Event>();       // bombes / décors du vol mis en avant : jamais regroupés

            // 1) Bombes et décors : regroupés par case de 40 pixels (sinon 600 icônes l'une sur l'autre)
            foreach (Map_Event e in _shown)
            {
                if (e.Group != "bomb" && e.Group != "scenery") continue;
                if (!TimeOk(e)) continue;
                PointF p = _view.ToScreen(e.X, e.Y);
                if (p.X < -40 || p.Y < -40 || p.X > w + 40 || p.Y > h + 40) continue;

                if (!GroupIcons || (_focusNow != "" && FocusRank(e) > 0)) { ownBombs.Add(e); continue; }      // pas de regroupement : chaque icône à sa place

                var dict = e.Group == "bomb" ? bombs : scenery;
                long key = (long)(Math.Floor(p.X / CellPx) + 1000) * 100000L + (long)(Math.Floor(p.Y / CellPx) + 1000);
                Cluster c;
                if (!dict.TryGetValue(key, out c)) { c = new Cluster(); dict[key] = c; }
                c.Items.Add(e);
                c.SX += p.X;
                c.SY += p.Y;
            }
            DrawClusters(g, bombs, CraterPureRed ? Color.FromArgb(255, 0, 0) : Color.FromArgb(220, 20, 60));      // même couleur que les cratères
            DrawClusters(g, scenery, Color.FromArgb(200, 170, 110));

            foreach (Map_Event e in ownBombs)
            {
                PointF p = _view.ToScreen(e.X, e.Y);
                DrawEvent(g, e, p.X, p.Y);
                _hits.Add(new Hit { X = p.X, Y = p.Y, R = Math.Max(6f, 8f * ScaleOf(e)), Ev = e });
            }

            // Éléments de cibles encore intacts : au-dessus des cratères et des décors détruits, sous les autres événements
            DrawTargetObjects(g);

            // 2) Les autres événements, couche par couche. Avec un vol mis en avant : d'abord les autres (pâles), puis ceux liés (halo blanc), puis ceux du vol (dessus, halo or)
            var main = new List<Map_Event>();
            foreach (Map_Event e in _shown)
            {
                if (e.Group == "bomb" || e.Group == "scenery") continue;
                if (!TimeOk(e)) continue;
                PointF p0 = _view.ToScreen(e.X, e.Y);
                if (p0.X < -40 || p0.Y < -40 || p0.X > w + 40 || p0.Y > h + 40) continue;
                main.Add(e);
            }

            // Positions où les icônes sont dessinées : le vrai lieu, ou un lieu voisin libre quand les icônes se touchent
            Dictionary<Map_Event, PointF> disp = SpreadIcons(main);
            DrawLeaders(g, main, disp);

            for (int pass = 0; pass < 3; pass++)
            {
                foreach (Map_Event e in main)
                {
                    int rank = FocusRank(e);
                    if (rank != pass) continue;

                    PointF p = disp[e];
                    DrawEvent(g, e, p.X, p.Y);
                    _hits.Add(new Hit { X = p.X, Y = p.Y, R = Math.Max(7f, 10f * ScaleOf(e)), Ev = e });
                }
            }

            DrawTrackHeads(g);          // les silhouettes des avions passent au-dessus de toutes les icônes
        }

        // Icônes qui se touchent : chacune garde son vrai lieu si la place est libre, sinon elle est posée sur le cercle libre le plus proche.
        // Les icônes du vol mis en avant sont placées en premier (elles restent à leur vrai lieu). Distance minimum = taille de l'icône : elle suit le zoom.
        private Dictionary<Map_Event, PointF> SpreadIcons(List<Map_Event> list)
        {
            var res = new Dictionary<Map_Event, PointF>();
            var truth = new Dictionary<Map_Event, PointF>();
            foreach (Map_Event e in list) truth[e] = _view.ToScreen(e.X, e.Y);

            bool spread = _chkSpread != null && _chkSpread.Checked && list.Count > 1 && list.Count <= 250 && !_view.IsMoving;
            float minD = 14f * _iconScale + 2f;              // chevauchement permis jusqu'à la moitié d'une icône (une icône fait 28 unités de large, halo compris)

            // Dézoomé : on n'écarte rien (ce serait un nuage de traits), sauf le tas dont fait partie l'événement cliqué.
            // Zoomé : on écarte tous les tas.
            HashSet<Map_Event> only = null;
            if (spread && !ZoomedIn())
            {
                if (_selected != null && truth.ContainsKey(_selected)) only = TouchingCluster(list, truth, _selected, minD);
                else spread = false;
            }

            if (!spread)
            {
                foreach (Map_Event e in list) res[e] = truth[e];
                return res;
            }

            // Ordre fixe (peu importe qui est cliqué) : la disposition ne saute pas quand on clique un autre icône du même tas
            var order = list.Select((e, i) => new { e, i, r = FocusRank(e), mv = only == null || only.Contains(e) })
                .OrderBy(x => x.mv ? 1 : 0).ThenByDescending(x => x.r).ThenBy(x => x.i).ToList();
            var placed = new List<PointF>();
            var placedR = new List<float>();
            const int Angles = 12, MaxRings = 6;

            foreach (var item in order)
            {
                PointF p = truth[item.e];
                PointF best = p;
                float rq = 14f * ScaleOf(item.e);
                bool found = !item.mv || IsFree(p, rq, placed, placedR);
                for (int k = 1; !found && k <= MaxRings; k++)
                {
                    float bestD = float.MaxValue;
                    for (int a = 0; a < Angles; a++)
                    {
                        double ang = (a + (k % 2) * 0.5) * 2 * Math.PI / Angles;
                        var q = new PointF(p.X + (float)Math.Cos(ang) * minD * k, p.Y + (float)Math.Sin(ang) * minD * k);
                        if (!IsFree(q, rq, placed, placedR)) continue;
                        float d = (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y);
                        if (d < bestD) { bestD = d; best = q; found = true; }
                    }
                }
                placed.Add(best);
                placedR.Add(rq);
                res[item.e] = best;
            }
            return res;
        }

        // Assez zoomé pour écarter tous les tas : à mi-chemin (échelle logarithmique) entre le début et la fin du grossissement des icônes
        private bool ZoomedIn()
        {
            PointF a = _view.ToScreen(0, 0), b = _view.ToScreen(0, 1000);
            float pxKm = Math.Abs(b.X - a.X);
            return !(float.IsNaN(pxKm) || float.IsInfinity(pxKm)) && pxKm >= Math.Sqrt((double)ZoomStartPxKm * ZoomFullPxKm);
        }

        // L'événement et tous ceux qui le touchent (de proche en proche)
        private static HashSet<Map_Event> TouchingCluster(List<Map_Event> list, Dictionary<Map_Event, PointF> truth, Map_Event seed, float minD)
        {
            var set = new HashSet<Map_Event> { seed };
            var todo = new Queue<Map_Event>();
            todo.Enqueue(seed);
            float m2 = minD * minD;
            while (todo.Count > 0)
            {
                PointF c = truth[todo.Dequeue()];
                foreach (Map_Event e in list)
                {
                    if (set.Contains(e)) continue;
                    float dx = truth[e].X - c.X, dy = truth[e].Y - c.Y;
                    if (dx * dx + dy * dy >= m2) continue;
                    set.Add(e);
                    todo.Enqueue(e);
                }
            }
            return set;
        }

        // Libre si le centre est à au moins la moitié des deux rayons des icônes déjà posées (donc elles se recouvrent d'une demi-icône au plus)
        private static bool IsFree(PointF q, float rq, List<PointF> placed, List<float> placedR)
        {
            for (int i = 0; i < placed.Count; i++)
            {
                float need = (placedR[i] + rq) * 0.5f + 1.5f;
                float dx = placed[i].X - q.X, dy = placed[i].Y - q.Y;
                if (dx * dx + dy * dy < need * need) return false;
            }
            return true;
        }

        // Trait pointillé entre le vrai lieu de l'événement (petit point) et son icône écartée, dessiné sous toutes les icônes
        private void DrawLeaders(Graphics g, List<Map_Event> list, Dictionary<Map_Event, PointF> disp)
        {
            foreach (Map_Event e in list)
            {
                PointF t = _view.ToScreen(e.X, e.Y), d = disp[e];
                if ((t.X - d.X) * (t.X - d.X) + (t.Y - d.Y) * (t.Y - d.Y) < 9f) continue;      // à sa place : pas de trait

                int a = (_focusNow != "" && FocusRank(e) == 0) ? 90 : 255;
                using (var dark = new Pen(Color.FromArgb(a, 0, 0, 0), 3.2f))
                    g.DrawLine(dark, t, d);
                using (var line = new Pen(Color.FromArgb(a, 255, 255, 255), 1.6f) { DashStyle = DashStyle.Dot })
                    g.DrawLine(line, t, d);
                using (var br = new SolidBrush(Color.FromArgb(a, 255, 255, 255)))
                using (var pen = new Pen(Color.FromArgb(a, 0, 0, 0), 1.4f))
                {
                    g.FillEllipse(br, t.X - 3.5f, t.Y - 3.5f, 7f, 7f);
                    g.DrawEllipse(pen, t.X - 3.5f, t.Y - 3.5f, 7f, 7f);
                }
            }
        }

        // Hachures denses sur les zones AAA à éviter
        private void DrawAaaHatch(Graphics g)
        {
            if (_chkAaa == null || !_chkAaa.Checked || _aaaHatch.Count == 0) return;
            RectangleF view = new RectangleF(-50, -50, _view.Width + 100, _view.Height + 100);
            GraphicsState st = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.None;      // hachures plus nettes, et plus rapides
                foreach (AaaHatch a in _aaaHatch)
                {
                    var pts = new PointF[a.Pts.Count];
                    bool ok = pts.Length >= 3;
                    for (int i = 0; ok && i < pts.Length; i++)
                    {
                        pts[i] = _view.ToScreen(a.Pts[i][0], a.Pts[i][1]);
                        if (float.IsNaN(pts[i].X) || float.IsNaN(pts[i].Y) || Math.Abs(pts[i].X) > 1e6f || Math.Abs(pts[i].Y) > 1e6f) ok = false;
                    }
                    if (!ok) continue;
                    float minX = pts.Min(q => q.X), maxX = pts.Max(q => q.X), minY = pts.Min(q => q.Y), maxY = pts.Max(q => q.Y);
                    if (!view.IntersectsWith(new RectangleF(minX, minY, maxX - minX, maxY - minY))) continue;

                    // Polygone découpé aux bords de l'écran puis rempli : pas de région GDI+ (très lente quand la zone dépasse l'écran de loin)
                    PointF[] cl = Map_UI_View.ClipPolygon(pts, _view.ClipArea);
                    if (cl.Length < 3) continue;
                    using (var hb = new HatchBrush(HatchStyle.DarkUpwardDiagonal, Color.FromArgb(210, a.Color), Color.Transparent))
                        g.FillPolygon(hb, cl);
                }
            }
            finally { g.Restore(st); }
        }

        // Éléments de cibles encore intacts (cibles des packages ; anciens debriefings : bâtiments près des bombes).
        // GroupIcons = true : icônes deux fois plus petites, petit carré quand on dézoome, regroupées par case de 40 px (et par camp).
        // GroupIcons = false : chaque élément a son icône entière, à sa place, quel que soit le zoom.
        private void DrawTargetObjects(Graphics g)
        {
            int w = _view.Width, h = _view.Height;
            TLogPaint(w, h);
            if (_chkTObj == null || !_chkTObj.Checked || _targetObjs.Count == 0) return;
            bool near = ZoomedIn();

            var groups = new Dictionary<string, Cluster>();
            foreach (Map_Event e in _targetObjs)
            {
                if (!TimeOk(e)) continue;               // pas avant la bombe qui le touche (cible de package : dès le début)
                if (e.DeadAt >= 0 && (!TimeOn() || _tNow >= e.DeadAt)) continue;       // détruit dans cette mission : l'icône "détruit" prend le relais
                PointF p = _view.ToScreen(e.X, e.Y);
                if (p.X < -40 || p.Y < -40 || p.X > w + 40 || p.Y > h + 40) continue;

                if (!GroupIcons)
                {
                    DrawEvent(g, e, p.X, p.Y);
                    _hits.Add(new Hit { X = p.X, Y = p.Y, R = Math.Max(7f, 10f * ScaleOf(e)), Ev = e });
                    continue;
                }

                if (!near)
                {
                    // Dézoomé : un tout petit carré vide (pas de pastille ni de nombre), pour ne voir surtout que les détruits
                    Color tc = e.Status == "dead" ? Color.FromArgb(130, 130, 130) : SideColor(e.Side);
                    using (var tb = new SolidBrush(Color.FromArgb(235, 255, 255, 255))) g.FillRectangle(tb, p.X - 3f, p.Y - 3f, 6f, 6f);
                    using (var tp = new Pen(tc, 1.6f)) g.DrawRectangle(tp, p.X - 3f, p.Y - 3f, 6f, 6f);
                    _hits.Add(new Hit { X = p.X, Y = p.Y, R = 5f, Ev = e });
                    continue;
                }

                string key = e.Side + "|" + Math.Floor(p.X / CellPx) + "|" + Math.Floor(p.Y / CellPx);
                Cluster c;
                if (!groups.TryGetValue(key, out c)) { c = new Cluster(); groups[key] = c; }
                c.Items.Add(e);
                c.SX += p.X;
                c.SY += p.Y;
            }

            float keep = _iconScale;
            foreach (Cluster c in groups.Values)
            {
                float cx = c.SX / c.Items.Count, cy = c.SY / c.Items.Count;
                if (c.Items.Count == 1)
                {
                    _iconScale = keep * 0.5f;
                    DrawEvent(g, c.Items[0], cx, cy);
                    _iconScale = keep;
                    _hits.Add(new Hit { X = cx, Y = cy, R = 9f * keep * 0.5f, Ev = c.Items[0] });
                    continue;
                }

                // Un tas : pastille blanche cerclée de la couleur du camp, avec le nombre
                float r = 9f + (float)Math.Min(8.0, Math.Sqrt(c.Items.Count));
                bool faint = _focusNow != "";
                Color line = Color.FromArgb(faint ? 80 : 255, SideColor(c.Items[0].Side));
                using (var br = new SolidBrush(Color.FromArgb(faint ? 70 : 215, 255, 255, 255)))
                    g.FillEllipse(br, cx - r, cy - r, 2 * r, 2 * r);
                using (var pen = new Pen(line, 1.8f) { DashStyle = DashStyle.Dash })
                    g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                using (var tb = new SolidBrush(Color.FromArgb(faint ? 90 : 255, 0, 0, 0)))
                    g.DrawString(c.Items.Count.ToString(CultureInfo.InvariantCulture), _fontBold, tb, new RectangleF(cx - r, cy - r, 2 * r, 2 * r), _sfCenter);
                _hits.Add(new Hit { X = cx, Y = cy, R = r, Items = c.Items });
            }
            _iconScale = keep;
        }

        private void DrawClusters(Graphics g, Dictionary<long, Cluster> dict, Color color)
        {
            foreach (Cluster c in dict.Values)
            {
                float cx = c.SX / c.Items.Count, cy = c.SY / c.Items.Count;
                if (c.Items.Count == 1)
                {
                    DrawEvent(g, c.Items[0], cx, cy);
                    _hits.Add(new Hit { X = cx, Y = cy, R = Math.Max(6f, 8f * ScaleOf(c.Items[0])), Ev = c.Items[0] });
                    continue;
                }

                float r = 14f + (float)Math.Min(12.0, Math.Sqrt(c.Items.Count));
                bool faint = _focusNow != "";
                using (var br = new SolidBrush(Color.FromArgb(faint ? 60 : 205, color)))
                    g.FillEllipse(br, cx - r, cy - r, 2 * r, 2 * r);
                using (var pen = new Pen(Color.FromArgb(faint ? 70 : 230, 30, 30, 30), 1.4f))
                    g.DrawEllipse(pen, cx - r, cy - r, 2 * r, 2 * r);
                using (var tb = new SolidBrush(Color.FromArgb(faint ? 90 : 255, 0, 0, 0)))
                    g.DrawString(c.Items.Count.ToString(CultureInfo.InvariantCulture), _fontBold, tb, new RectangleF(cx - r, cy - r, 2 * r, 2 * r), _sfCenter);
                _hits.Add(new Hit { X = cx, Y = cy, R = r, Items = c.Items });
            }
        }
    }
}
