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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : dessin des groupes de tracés (plans de vol, zones...), marqueurs de waypoints, hélicos, flèches
    internal partial class Map_UI_View
    {
        private void DrawGroup(Graphics g, List<Map_Drawing> list)
        {
            // Un vol est sélectionné : il passe en dernier (donc au-dessus), les autres sont estompés
            bool plans = _selSet.Count > 0 && list.Count > 0 && list[0].Group == "plans";
            if (plans)
                list = list.Where(x => !_selSet.Contains(x.Name)).Concat(list.Where(x => _selSet.Contains(x.Name))).ToList();

            foreach (Map_Drawing d in list)
            {
                if (d.Points.Count == 0) continue;
                if (_cacheSkip != "" && d.Group == "plans" && d.Name == _cacheSkip) continue;      // dessiné par-dessus l'image mémorisée

                bool dim = plans && !_selSet.Contains(d.Name);
                bool selected = plans && !dim;
                if (dim && (d.Kind == "Text" || d.Kind == "Arrow" || d.Kind == "Lock" || d.Kind == "Heli")) continue;   // pas de numéros ni de flèches pour les vols estompés

                if (d.Kind == "Heli")
                {
                    PointF hp = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (Finite(hp) && hp.X > -200 && hp.Y > -200 && hp.X < Width + 200 && hp.Y < Height + 200) DrawHeli(g, hp, d);
                    continue;
                }

                if (d.Kind == "Marker")
                {
                    // Marqueur de waypoint : la forme est dans d.Text, d.Thickness > 0 = gros marqueur (vol joueur)
                    PointF mp = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (Finite(mp) && mp.X > -20 && mp.Y > -20 && mp.X < Width + 20 && mp.Y < Height + 20)
                        DrawMarker(g, mp, d.Text, d.Line, MarkerPx(d), dim ? 90 : 255);
                    continue;
                }

                if (d.Kind == "Text")
                {
                    if (!_showLabels && d.Group != "plans") continue;       // textes du fichier mission : cachés avec les noms (les numéros de waypoints restent)
                    // Numéros des waypoints des vols non joueurs : seulement quand le vol est sélectionné
                    if (d.Label == "onsel" && !selected) continue;

                    PointF tp = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (d.Group == "plans" || d.Label == "mk") { tp.X += 8; tp.Y -= 8; }       // à côté du marqueur
                    g.DrawString(d.Text, _fontBold, Brushes.Black, tp.X + 1, tp.Y + 1);
                    using (var tb = new SolidBrush(Color.FromArgb(255, d.Line)))
                        g.DrawString(d.Text, _fontBold, tb, tp.X, tp.Y);
                    continue;
                }

                if (d.Kind == "Lock")
                {
                    // Heure verrouillée : petit cadenas fermé à gauche et au-dessus du marqueur
                    if (d.Label == "onsel" && !selected) continue;
                    PointF lp = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (Finite(lp)) DrawPadlock(g, lp.X - 17, lp.Y - 21);
                    continue;
                }

                if (d.Kind == "Arrow")
                {
                    if (d.Points.Count >= 2)
                        DrawArrowHead(g, ToScreen(d.Points[0][0], d.Points[0][1]), ToScreen(d.Points[1][0], d.Points[1][1]), d.Line);
                    continue;
                }

                if (d.Kind == "Circle")
                {
                    PointF c = ToScreen(d.Points[0][0], d.Points[0][1]);
                    float rr = (float)(d.Radius * _scale);
                    if (rr < 1f || rr > 20000f || !Finite(c) || Math.Abs(c.X) > 1e6f || Math.Abs(c.Y) > 1e6f) continue;
                    if (rr > 1200f) DrawBigCircle(g, c, rr, d);
                    else
                    {
                        if (d.Fill.A > 0)
                            using (var fb = new SolidBrush(d.Fill))
                                g.FillEllipse(fb, c.X - rr, c.Y - rr, rr * 2, rr * 2);
                        using (var cp = new Pen(d.Line, d.Thickness))
                        {
                            if (d.Dashed) cp.DashStyle = DashStyle.Dash;
                            g.DrawEllipse(cp, c.X - rr, c.Y - rr, rr * 2, rr * 2);
                        }
                    }
                    if (d.Label != "" && rr > 25 && _showLabels)
                    {
                        string ctext = d.LabelText;
                        SizeF csz = g.MeasureString(ctext, _fontBold);
                        g.DrawString(ctext, _fontBold, Brushes.Black, c.X - csz.Width / 2 + 1, c.Y - csz.Height / 2 + 1);
                        g.DrawString(ctext, _fontBold, Brushes.White, c.X - csz.Width / 2, c.Y - csz.Height / 2);
                    }
                    continue;
                }

                var pts = new PointF[d.Points.Count];
                for (int i = 0; i < pts.Length; i++)
                    pts[i] = ToScreen(d.Points[i][0], d.Points[i][1]);

                if (d.Closed && d.Fill.A > 0 && pts.Length >= 3 && pts.All(Finite))
                {
                    PointF[] clipped = ClipPolygon(pts, ClipArea);
                    if (clipped.Length >= 3)
                        using (var fb = new SolidBrush(dim ? Color.FromArgb(d.Fill.A / 3, d.Fill) : d.Fill))
                            g.FillPolygon(fb, clipped);
                }

                Color penColor = dim ? Color.FromArgb(55, d.Line) : d.Line;
                float penWidth = selected ? d.Thickness + 2f : d.Thickness;
                if (d.Alert == 1) { penColor = Color.FromArgb(255, 150, 0); penWidth = Math.Max(penWidth, 3f); }                                         // vitesse tendue : orange

                if (d.Alert == 2)
                {
                    // Impossible : jaune rayé de noir, comme la signalisation de danger au sol
                    float hw = Math.Max(penWidth, 3.5f) + 2.5f;
                    using (var black = new Pen(Color.Black, hw))
                        DrawClippedLines(g, black, pts, false);
                    using (var yellow = new Pen(Color.FromArgb(255, 215, 0), hw))
                    {
                        yellow.DashStyle = DashStyle.Custom;
                        yellow.DashPattern = new float[] { 1.2f, 1.2f };
                        DrawClippedLines(g, yellow, pts, false);
                    }
                }
                else
                    using (var pen = new Pen(penColor, penWidth))
                    {
                        if (d.Dashed) pen.DashStyle = DashStyle.Dash;
                        DrawClippedLines(g, pen, pts, d.Closed && pts.Length >= 3);
                    }

                // Nom de la zone au milieu (seulement si elle est assez grande à l'écran)
                if (d.Label != "" && !dim && _showLabels && pts.Length >= 3 && pts.All(Finite))
                {
                    float minX = pts.Min(q => q.X), maxX = pts.Max(q => q.X);
                    if (maxX - minX > 50)
                    {
                        PointF mid = new PointF(pts.Average(q => q.X), pts.Average(q => q.Y));
                        string ltext = d.LabelText;
                        SizeF sz = g.MeasureString(ltext, _fontBold);
                        float lx = mid.X - sz.Width / 2, ly = mid.Y - sz.Height / 2;
                        g.DrawString(ltext, _fontBold, Brushes.Black, lx + 1, ly + 1);
                        g.DrawString(ltext, _fontBold, Brushes.White, lx, ly);
                    }
                }
            }
        }


        // Marqueur de waypoint centré sur p : rond = standard, carré = IP / station, étoile = cible,
        // triangle = terrain (décollage / atterrissage), losange = point de passage du package (split, egress...)
        internal static void DrawMarker(Graphics g, PointF p, string shape, Color color, float r, int alpha)
        {
            PointF[] poly = null;
            switch (shape)
            {
                case "target":
                    {
                        float big = r * 1.5f, small = r * 0.65f;
                        poly = new PointF[10];
                        for (int i = 0; i < 10; i++)
                        {
                            double ang = -Math.PI / 2 + i * Math.PI / 5;
                            float rad = i % 2 == 0 ? big : small;
                            poly[i] = new PointF(p.X + (float)Math.Cos(ang) * rad, p.Y + (float)Math.Sin(ang) * rad);
                        }
                        break;
                    }
                case "airfield":
                    poly = new PointF[] { new PointF(p.X, p.Y - r * 1.2f), new PointF(p.X + r * 1.1f, p.Y + r * 0.85f), new PointF(p.X - r * 1.1f, p.Y + r * 0.85f) };
                    break;
                case "flow":
                    poly = new PointF[] { new PointF(p.X, p.Y - r * 1.25f), new PointF(p.X + r * 1.25f, p.Y), new PointF(p.X, p.Y + r * 1.25f), new PointF(p.X - r * 1.25f, p.Y) };
                    break;
            }

            using (var fill = new SolidBrush(Color.FromArgb(alpha, color)))
            using (var pen = new Pen(Color.FromArgb(alpha, 0, 0, 0), 1.4f) { LineJoin = LineJoin.Round })
            {
                if (poly != null) { g.FillPolygon(fill, poly); g.DrawPolygon(pen, poly); }
                else if (shape == "station") { g.FillRectangle(fill, p.X - r, p.Y - r, 2 * r, 2 * r); g.DrawRectangle(pen, p.X - r, p.Y - r, 2 * r, 2 * r); }
                else { g.FillEllipse(fill, p.X - r, p.Y - r, 2 * r, 2 * r); g.DrawEllipse(pen, p.X - r, p.Y - r, 2 * r, 2 * r); }
            }
        }

        // Silhouette d'hélicoptère vue de dessus (genre UH-1H), nez dans le sens du cap de l'avion.
        // Taille réelle (17 m) quand le zoom le permet, jamais plus petite que 26 pixels. u = vers le nez, v = vers la droite, en longueurs de fuselage.
        private static readonly float[][] HeliRight =
        {
            new[] { 0.46f, 0f }, new[] { 0.41f, 0.07f }, new[] { 0.28f, 0.105f }, new[] { 0.08f, 0.105f },
            new[] { -0.06f, 0.07f }, new[] { -0.14f, 0.028f }, new[] { -0.42f, 0.025f }, new[] { -0.50f, 0.05f }
        };

        private void DrawHeli(Graphics g, PointF p, Map_Drawing d)
        {
            double h = d.Radius;
            PointF q = ToScreen(d.Points[0][0] + Math.Cos(h) * 10, d.Points[0][1] + Math.Sin(h) * 10);
            if (!Finite(q)) return;
            float ang = (float)Math.Atan2(q.Y - p.Y, q.X - p.X);          // sens du nez à l'écran
            float fx = (float)Math.Cos(ang), fy = (float)Math.Sin(ang);    // vers le nez
            float rx = -fy, ry = fx;                                       // vers la droite
            float len = (float)Math.Min(400.0, Math.Max(26.0, 17.4 * _scale));

            Func<float, float, PointF> pt = (u, v) => new PointF(p.X + len * (u * fx + v * rx), p.Y + len * (u * fy + v * ry));

            // Rotor (disque transparent + deux pales)
            PointF hub = pt(0.02f, 0f);
            float rr = len * 0.42f;
            using (var disc = new SolidBrush(Color.FromArgb(40, 255, 255, 255)))
            using (var rim = new Pen(Color.FromArgb(150, 255, 255, 255), 1.2f))
            {
                g.FillEllipse(disc, hub.X - rr, hub.Y - rr, 2 * rr, 2 * rr);
                g.DrawEllipse(rim, hub.X - rr, hub.Y - rr, 2 * rr, 2 * rr);
            }

            // Patins
            using (var skid = new Pen(Color.FromArgb(230, 20, 20, 20), Math.Max(1.2f, len * 0.025f)))
            {
                foreach (float v in new[] { -0.15f, 0.15f }) g.DrawLine(skid, pt(0.25f, v), pt(-0.12f, v));
                g.DrawLine(skid, pt(0.12f, -0.15f), pt(0.12f, 0.15f));
                g.DrawLine(skid, pt(-0.05f, -0.15f), pt(-0.05f, 0.15f));
            }

            // Fuselage + poutre de queue, puis stabilisateur
            var body = new List<PointF>();
            foreach (float[] r in HeliRight) body.Add(pt(r[0], r[1]));
            for (int i = HeliRight.Length - 1; i >= 0; i--) body.Add(pt(HeliRight[i][0], -HeliRight[i][1]));
            PointF[] stab = { pt(-0.38f, -0.10f), pt(-0.38f, 0.10f), pt(-0.43f, 0.10f), pt(-0.43f, -0.10f) };

            using (var fill = new SolidBrush(Color.FromArgb(235, d.Line)))
            using (var pen = new Pen(Color.FromArgb(255, 0, 0, 0), 1.3f) { LineJoin = LineJoin.Round })
            {
                g.FillPolygon(fill, body.ToArray());
                g.DrawPolygon(pen, body.ToArray());
                g.FillPolygon(fill, stab);
                g.DrawPolygon(pen, stab);
            }

            // Pales (par-dessus) et moyeu
            using (var blade = new Pen(Color.FromArgb(200, 30, 30, 30), 1.6f))
            {
                double a1 = ang + 0.6, a2 = ang + 0.6 + Math.PI / 2;
                g.DrawLine(blade, hub.X - rr * (float)Math.Cos(a1), hub.Y - rr * (float)Math.Sin(a1), hub.X + rr * (float)Math.Cos(a1), hub.Y + rr * (float)Math.Sin(a1));
                g.DrawLine(blade, hub.X - rr * (float)Math.Cos(a2), hub.Y - rr * (float)Math.Sin(a2), hub.X + rr * (float)Math.Cos(a2), hub.Y + rr * (float)Math.Sin(a2));
            }
            g.FillEllipse(Brushes.Black, hub.X - 2.5f, hub.Y - 2.5f, 5f, 5f);

            // Numéro de l'avion dans le vol
            string num = d.Index.ToString();
            g.DrawString(num, _fontBold, Brushes.Black, p.X + len * 0.30f + 1, p.Y + len * 0.30f + 1);
            g.DrawString(num, _fontBold, Brushes.White, p.X + len * 0.30f, p.Y + len * 0.30f);
        }

        // Petite flèche pleine au milieu d'un tronçon a -> b (sens du vol). Rien si le tronçon est trop court à l'écran.
        private void DrawArrowHead(Graphics g, PointF a, PointF b, Color color)
        {
            if (!Finite(a) || !Finite(b)) return;

            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 40f) return;

            PointF mid = new PointF((a.X + b.X) / 2f, (a.Y + b.Y) / 2f);
            if (!ClipArea.Contains(mid)) return;

            float ux = dx / len, uy = dy / len;     // direction
            float px = -uy, py = ux;                // perpendiculaire
            const float size = 8f;

            PointF[] tri =
            {
                new PointF(mid.X + ux * size, mid.Y + uy * size),
                new PointF(mid.X - ux * size + px * size * 0.6f, mid.Y - uy * size + py * size * 0.6f),
                new PointF(mid.X - ux * size - px * size * 0.6f, mid.Y - uy * size - py * size * 0.6f)
            };

            using (var fb = new SolidBrush(color))
            using (var op = new Pen(Color.Black, 1f))
            {
                g.FillPolygon(fb, tri);
                g.DrawPolygon(op, tri);
            }
        }

    }
}
