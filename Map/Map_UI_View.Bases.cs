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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : dessin des bases : couleur, pistes, porte-avions, FARP, silhouettes
    internal partial class Map_UI_View
    {
        private static Color SideColor(Map_Base b)
        {
            // La zone wargame prime sur le camp inscrit dans db_airbases (base capturée = couleur du vainqueur, même inactive)
            string s = string.IsNullOrEmpty(b.ZoneSide) ? (b.Side ?? "").ToLowerInvariant() : b.ZoneSide;
            if (s == "blue") return ColBlue;
            if (s == "red") return ColRed;
            return ColOther;
        }

        private void DrawBase(Graphics g, Map_Base b, bool selected)
        {
            PointF p = ToScreen(b.X, b.Y);

            // Très gros zoom : le point de la base peut être hors écran alors que sa piste (très longue à l'écran) le traverse
            float extra = 0f;
            if (!b.IsFarp)
            {
                double maxLen = b.Runways.Count > 0 ? b.Runways.Max(q => q.Length) : 3000.0;
                extra = (float)Math.Min(1e6, (maxLen + 2500.0) * _scale / 2.0);
                if (extra < 0f) extra = 0f;
            }
            if (p.X < -150 - extra || p.Y < -30 - extra || p.X > Width + 150 + extra || p.Y > Height + 30 + extra)
                return;

            Color c = SideColor(b);
            float r = 11f;      // demi-taille de l'icône : sert aussi à décaler le texte

            List<RunwayDraw> strips = b.IsFarp ? null : BuildStrips(b, p);
            if (strips != null)
                foreach (RunwayDraw s in strips)
                    r = Math.Max(r, s.Len / 2f + (float)Math.Sqrt(s.Off.X * s.Off.X + s.Off.Y * s.Off.Y));
            r = Math.Min(r, strips != null && strips.Any(q => q.Real) ? 3000f : 45f);

            if (!_showRunways && !b.IsFarp) r = 11f;        // pistes cachées : le nom se pose près du petit rond

            // FARP : empreinte réelle (carré creux) et ses 4 pads, quand le zoom la rend plus grande que l'icône
            if (b.IsFarp)
            {
                float half = (float)(Map_Drawings.FarpHalfM * _scale);
                if (half > 10f)
                {
                    DrawFarpFootprint(g, b, c);
                    r = Math.Max(r, Math.Min(half, 400f));
                }
            }

            if (selected)
            {
                float ring = Math.Min(r, 18f);
                using (var pen = new Pen(Color.Gold, 2.5f))
                    g.DrawEllipse(pen, p.X - ring - 5, p.Y - ring - 5, 2 * (ring + 5), 2 * (ring + 5));
            }

            // FARP = plateforme d'hélico (carré avec un H) ; base = toutes ses pistes, tournées et allongées comme les vraies.
            // Base inactive = contour seul.
            if (b.IsFarp) DrawHelipad(g, p, c, b.Inactive);
            else if (_showRunways) DrawRunways(g, p, c, b.Inactive, strips, Width, Height);
            else
            {
                using (var br = new SolidBrush(b.Inactive ? Color.FromArgb(90, c) : c)) g.FillEllipse(br, p.X - 5, p.Y - 5, 10, 10);
                g.DrawEllipse(Pens.White, p.X - 5, p.Y - 5, 10, 10);
            }

            // Plusieurs squadrons : petite silhouette d'avion à gauche, d'autant plus grande qu'il y a d'avions
            if (ShowSilhouettes && b.Squads >= 2)
                DrawSilhouette(g, p.X - r - 8, p.Y, b.Aircraft, c);

            if (!_showLabels) return;       // bouton "labels" : plus de nom de base

            string counts = b.Squads > 0 ? "  [" + b.Squads + " sq / " + b.Aircraft + " ac]" : "";
            float tx = p.X + r + 5;
            var fmt = StringFormat.GenericTypographic;

            if (b.Alias != "")
            {
                // L'alias (nom affiché dans le jeu) est le titre : grand et blanc. Le vrai nom passe en petit, gris.
                float ty = p.Y - 11;
                tx += DrawText(g, b.Alias, _fontAlias, Brushes.White, tx, ty, fmt);
                tx += DrawText(g, "  (" + b.Name + ")", _fontLabel, Brushes.Silver, tx, ty + 3, fmt);
                if (counts != "") DrawText(g, counts, _fontBold, Brushes.White, tx, ty + 2, fmt);
            }
            else
            {
                Font f = b.Squads > 0 ? _fontBold : _fontLabel;
                Brush br = b.Squads > 0 ? Brushes.White : Brushes.Silver;
                DrawText(g, b.Name + counts, f, br, tx, p.Y - 8, fmt);
            }
        }

        // Empreinte du FARP à l'échelle de la carte : carré creux (+ léger remplissage) et les 4 pads aux coins
        private void DrawFarpFootprint(Graphics g, Map_Base b, Color c)
        {
            double h = Map_Drawings.FarpHalfM;
            PointF[] sq =
            {
                ToScreen(b.X + h, b.Y - h), ToScreen(b.X + h, b.Y + h), ToScreen(b.X - h, b.Y + h), ToScreen(b.X - h, b.Y - h)
            };
            foreach (PointF q in sq) if (!Finite(q)) return;

            using (var fill = new SolidBrush(Color.FromArgb(b.Inactive ? 15 : 35, c)))
            using (var pen = new Pen(Color.FromArgb(220, c), 2f))
            {
                g.FillPolygon(fill, sq);
                g.DrawPolygon(pen, sq);
            }

            float padR = (float)(7.0 * _scale);        // un pad = environ 14 m
            if (padR < 4f) return;
            double po = Map_Drawings.FarpPadM;
            using (var pen = new Pen(Color.FromArgb(200, c), 1.6f))
                foreach (double[] o in new[] { new[] { po, -po }, new[] { po, po }, new[] { -po, po }, new[] { -po, -po } })
                {
                    PointF q = ToScreen(b.X + o[0], b.Y + o[1]);
                    if (Finite(q)) g.DrawEllipse(pen, q.X - padR, q.Y - padR, 2 * padR, 2 * padR);
                }
        }

        // Une piste à dessiner : cap, longueur à l'écran, décalage du centre par rapport au point de la base
        private class RunwayDraw
        {
            public float Hdg, Len;
            public float Wid = 7f;  // largeur (px) : fixe pour une piste, à l'échelle pour un porte-avions
            public bool Real;       // vrai = longueur réelle à l'échelle de la carte (zoom avant)
            public PointF Off;
        }

        // Une piste (les deux sens d'une même piste comptent pour une seule), avant conversion à l'écran
        private class StripWorld
        {
            public double Hdg, Length, X, Y;
        }

        // Toutes les pistes de la base : deux sens d'une même piste = une seule bande ; pistes parallèles = bandes côte à côte.
        // Dézoomé : icône de 14.7 px (piste courte) à 29.3 px (3500 m et plus), soit un tiers de moins qu'avant.
        // Zoomé : dès que la piste réelle (mètres x échelle) dépasse l'icône, on la dessine à sa vraie longueur. La largeur ne change jamais.
        // Les porte-avions de la liste des bases : pas de vraie piste, on dessine le pont à l'échelle (longueur selon le type)
        // Porte-avions (ou LHA...) : pas de vraie piste, la règle de position des pistes ne s'applique pas
        internal static bool IsCarrier(Map_Base b)
        {
            return b != null && RxCarrierBase.IsMatch((b.Name ?? "") + " " + (b.Alias ?? ""));
        }

        private static readonly System.Text.RegularExpressions.Regex RxCarrierBase = new System.Text.RegularExpressions.Regex(
            @"^\s*(CVN|CVV|CVL|CV|LHA|LHD)[-_ ]?\d|KUZNETSOV|KUZNECOW|STENNIS|TARAWA|FORRESTAL|INVINCIBLE|VINSON|NIMITZ|TRUMAN|LINCOLN|ROOSEVELT|CARRIER",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // Cap (degrés) du porte-avions d'une base, repris du navire de la mission : même nom, sinon le porte-avions le plus proche (5 km max).
        // NaN = inconnu (carte sans éléments au sol). Mémorisé par base.
        private readonly Dictionary<string, double> _carrierHdg = new Dictionary<string, double>();

        private double CarrierHeading(Map_Base b)
        {
            double hdg;
            if (_carrierHdg.TryGetValue(b.Name, out hdg)) return hdg;

            hdg = double.NaN;
            Map_GroundUnit best = null;
            double bestD = 25e6;        // 5 km au carré
            string name = (b.Name ?? "").Trim();
            foreach (Map_GroundUnit u in _ground)
            {
                if (u.Kind != 'k' || double.IsNaN(u.Heading)) continue;
                if (name != "" && (u.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0
                    || (u.Group != null && u.Group.Name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0)))
                { best = u; break; }

                double dx = u.X - b.X, dy = u.Y - b.Y, d = dx * dx + dy * dy;
                if (d < bestD) { bestD = d; best = u; }
            }
            if (best != null) hdg = ((best.Heading * 180.0 / Math.PI) % 360 + 360) % 360;

            _carrierHdg[b.Name] = hdg;
            return hdg;
        }

        private List<RunwayDraw> BuildStrips(Map_Base b, PointF p)
        {
            var world = new List<StripWorld>();
            foreach (Map_Runway rw in b.Runways)
            {
                double h = ((rw.Hdg % 180) + 180) % 180;
                bool known = !(rw.X == 0 && rw.Y == 0);
                bool merged = false;

                foreach (StripWorld s in world)
                {
                    double dh = Math.Abs(s.Hdg - h);
                    if (dh > 90) dh = 180 - dh;
                    if (dh >= 8) continue;

                    double perp = 0;
                    if (known && !(s.X == 0 && s.Y == 0))
                    {
                        double a = s.Hdg * Math.PI / 180.0;
                        perp = Math.Abs(-Math.Sin(a) * (rw.X - s.X) + Math.Cos(a) * (rw.Y - s.Y));     // écart entre les deux axes (mètres)
                    }
                    if (perp < 60)
                    {
                        s.Length = Math.Max(s.Length, rw.Length);
                        merged = true;
                        break;
                    }
                }
                if (!merged && world.Count < 6)
                    world.Add(new StripWorld { Hdg = h, Length = rw.Length, X = rw.X, Y = rw.Y });
            }
            if (world.Count == 0) world.Add(new StripWorld());      // aucune piste connue : une piste nord-sud courte

            string shipText = (b.Name ?? "") + " " + (b.Alias ?? "");
            bool carrier = RxCarrierBase.IsMatch(shipText);
            double carrierLen = 0;
            if (carrier)
            {
                carrierLen = Map_GroundSize.LengthMeters('k', shipText);
                double h0 = world[0].Hdg;
                double ch = CarrierHeading(b);
                if (!double.IsNaN(ch)) h0 = ch;             // cap du navire dans la mission
                world.Clear();
                world.Add(new StripWorld { Hdg = h0, Length = carrierLen });         // un seul pont, à la longueur du bâtiment
            }

            var result = new List<RunwayDraw>();
            foreach (StripWorld s in world)
            {
                var d = new RunwayDraw { Hdg = (float)s.Hdg };
                float icon = (22f + 22f * (float)Math.Max(0.0, Math.Min(1.0, (s.Length - 1200.0) / 2300.0))) * 2f / 3f;
                float real = (float)(s.Length * _scale);
                d.Real = real > icon;          // plus de limite haute : DrawRunways ne dessine que la partie visible
                d.Len = d.Real ? real : icon;
                if (carrier && d.Real) d.Wid = Math.Max(7f, (float)(carrierLen * 0.22 * _scale));      // pont d'envol : environ 22 % de la longueur

                if (!(s.X == 0 && s.Y == 0))
                {
                    PointF q = ToScreen(s.X, s.Y);
                    float ox = q.X - p.X, oy = q.Y - p.Y;
                    float mag = (float)Math.Sqrt(ox * ox + oy * oy);
                    if (Finite(q) && !d.Real && mag > 40f) { ox *= 40f / mag; oy *= 40f / mag; }
                    if (Finite(q)) d.Off = new PointF(ox, oy);
                }
                result.Add(d);
            }

            // Pistes parallèles trop proches à l'écran : on les écarte (9 px minimum) pour qu'on voie qu'il y en a plusieurs
            for (int i = 0; i < result.Count; i++)
            {
                for (int j = i + 1; j < result.Count; j++)
                {
                    double dh = Math.Abs(result[i].Hdg - result[j].Hdg);
                    if (dh > 90) dh = 180 - dh;
                    if (dh >= 8) continue;

                    double a = result[i].Hdg * Math.PI / 180.0;
                    float px = (float)Math.Cos(a), py = (float)Math.Sin(a);         // perpendiculaire à la piste, à l'écran
                    float sp = (result[j].Off.X - result[i].Off.X) * px + (result[j].Off.Y - result[i].Off.Y) * py;
                    if (!result[i].Real && !result[j].Real && Math.Abs(sp) < 9f)
                    {
                        float push = (sp >= 0 ? 1f : -1f) * (9f - Math.Abs(sp));
                        result[j].Off = new PointF(result[j].Off.X + px * push, result[j].Off.Y + py * push);
                    }
                }
            }
            return result;
        }

        // Piste vue de dessus : bande de la couleur du camp, liseré blanc, ligne centrale en pointillés.
        // Portion de la droite o + d*t qui reste entre min et max (réduit t0 / t1) ; false = tout est dehors
        private static bool ClipAxis(double o, double d, double min, double max, ref double t0, ref double t1)
        {
            if (Math.Abs(d) < 1e-9) return o >= min && o <= max;
            double ta = (min - o) / d, tb = (max - o) / d;
            if (ta > tb) { double k = ta; ta = tb; tb = k; }
            t0 = Math.Max(t0, ta);
            t1 = Math.Min(t1, tb);
            return t0 < t1;
        }

        private static void DrawRunways(Graphics g, PointF p, Color c, bool inactive, List<RunwayDraw> strips, int vw, int vh)
        {
            foreach (RunwayDraw s in strips)
            {
                float cx = p.X + s.Off.X, cy = p.Y + s.Off.Y, len = s.Len;

                // Piste très longue à l'écran (gros zoom) : on ne dessine que le morceau qui passe dans la fenêtre (le GDI+ n'aime pas les millions de pixels)
                if (s.Real && len > 3000f)
                {
                    double a = s.Hdg * Math.PI / 180.0, ax = -Math.Sin(a), ay = Math.Cos(a);       // sens de la piste à l'écran (rotation GDI)
                    double m = s.Wid / 2.0 + 40.0, t0 = -len / 2.0, t1 = len / 2.0;
                    if (!ClipAxis(cx, ax, -m, vw + m, ref t0, ref t1) || !ClipAxis(cy, ay, -m, vh + m, ref t0, ref t1)) continue;
                    double mid = (t0 + t1) / 2.0;
                    cx += (float)(ax * mid);
                    cy += (float)(ay * mid);
                    len = (float)(t1 - t0);
                }

                GraphicsState st = g.Save();
                g.TranslateTransform(cx, cy);
                g.RotateTransform(s.Hdg);

                var rect = new RectangleF(-s.Wid / 2f, -len / 2f, s.Wid, len);
                using (var shadow = new Pen(Color.FromArgb(150, 0, 0, 0), 4f))
                    g.DrawRectangle(shadow, rect.X, rect.Y, rect.Width, rect.Height);

                if (inactive)
                {
                    using (var pen = new Pen(c, 2f)) g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                }
                else
                {
                    using (var br = new SolidBrush(c)) g.FillRectangle(br, rect);
                    using (var pen = new Pen(Color.White, 1.4f)) g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
                    using (var dash = new Pen(Color.White, 1f) { DashStyle = DashStyle.Dash })
                        g.DrawLine(dash, 0, -len / 2f + 3f, 0, len / 2f - 3f);
                }
                g.Restore(st);
            }
        }

        // FARP : carré avec un "H" (plateforme d'hélicoptère)
        private static void DrawHelipad(Graphics g, PointF p, Color c, bool inactive)
        {
            var rect = new RectangleF(p.X - 8f, p.Y - 8f, 16f, 16f);
            using (var shadow = new Pen(Color.FromArgb(150, 0, 0, 0), 4f))
                g.DrawRectangle(shadow, rect.X, rect.Y, rect.Width, rect.Height);

            if (inactive)
            {
                using (var pen = new Pen(c, 2f)) g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            }
            else
            {
                using (var br = new SolidBrush(c)) g.FillRectangle(br, rect);
                using (var pen = new Pen(Color.White, 1.4f)) g.DrawRectangle(pen, rect.X, rect.Y, rect.Width, rect.Height);
            }

            Color hc = inactive ? c : Color.White;
            using (var pen = new Pen(hc, 2f))
            {
                g.DrawLine(pen, p.X - 3.5f, p.Y - 4.5f, p.X - 3.5f, p.Y + 4.5f);
                g.DrawLine(pen, p.X + 3.5f, p.Y - 4.5f, p.X + 3.5f, p.Y + 4.5f);
                g.DrawLine(pen, p.X - 3.5f, p.Y, p.X + 3.5f, p.Y);
            }
        }

        // Contour d'un avion vu de dessus, nez en haut (coordonnées de -1 à +1)
        private static readonly PointF[] JetShape =
        {
            new PointF(0f, -1f), new PointF(0.12f, -0.55f), new PointF(0.12f, -0.15f), new PointF(0.95f, 0.35f),
            new PointF(0.95f, 0.5f), new PointF(0.12f, 0.3f), new PointF(0.1f, 0.7f), new PointF(0.4f, 0.9f),
            new PointF(0.4f, 1f), new PointF(0f, 0.92f), new PointF(-0.4f, 1f), new PointF(-0.4f, 0.9f),
            new PointF(-0.1f, 0.7f), new PointF(-0.12f, 0.3f), new PointF(-0.95f, 0.5f), new PointF(-0.95f, 0.35f),
            new PointF(-0.12f, -0.15f), new PointF(-0.12f, -0.55f)
        };

        // La taille grandit avec la racine du nombre d'avions : 4 avions = petit, 100 avions = grand
        // Texte avec ombre noire ; renvoie sa largeur
        private static float DrawText(Graphics g, string text, Font f, Brush brush, float x, float y, StringFormat fmt)
        {
            g.DrawString(text, f, Brushes.Black, x + 1, y + 1, fmt);
            g.DrawString(text, f, brush, x, y, fmt);
            return g.MeasureString(text, f, 2000, fmt).Width;
        }

        private static float SilhouetteHalf(int aircraft)
        {
            float size = 12f + 4.5f * (float)Math.Sqrt(Math.Max(0, aircraft));
            if (size > 60f) size = 60f;
            return size / 2f;
        }

        private static void DrawSilhouette(Graphics g, float cx, float cy, int aircraft, Color color)
        {
            float half = SilhouetteHalf(aircraft);

            var pts = new PointF[JetShape.Length];
            for (int i = 0; i < pts.Length; i++)
                pts[i] = new PointF(cx - half + JetShape[i].X * half, cy + JetShape[i].Y * half);

            using (var br = new SolidBrush(Color.FromArgb(215, color)))
                g.FillPolygon(br, pts);
            g.DrawPolygon(Pens.White, pts);
        }

    }
}
