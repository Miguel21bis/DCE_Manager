using System;
using System.Collections.Generic;
using System.Drawing;

namespace DCE_Manager
{
    // Une forme dessinée par l'utilisateur sur la carte (écrite dans le .miz par Map_Drawings.SaveDrawItems, relue par LoadDrawItems).
    // Les points sont en coordonnées DCS : x = vers le NORD, y = vers l'EST.
    internal class Map_DrawItem
    {
        public string Tool = "line";        // line / polygon / circle / text / marker
        public string Camp = "blue";        // blue / red / common
        public Color Col = Color.White;
        public bool Dashed, Filled;
        public int Width = 4;
        public List<double[]> Points = new List<double[]>();
        public double Radius;               // cercle : mètres
        public string Text = "";            // texte, ou nom du marqueur
        public string Prefix = "";          // préfixe du nom dans le fichier (DCEM_ mission, DCEC_ campagne) ; vide = celui de la carte où on enregistre

        // Dessin natif de l'éditeur (frontière, zone...) : il garde son nom et son calque dans le fichier. Vide = une de nos formes. (Clone ne les copie pas : une copie est une forme neuve.)
        public string NativeId = "", NativeLayer = "", NativeName = "", NativeSig = "";
        public Dictionary<string, string> Keep;     // dessin natif de type texte : valeurs d'origine (police, taille, angle, bordure, fond) en texte Lua, réécrites telles quelles

        // Copie indépendante (copier / coller)
        public Map_DrawItem Clone()
        {
            var c = new Map_DrawItem { Tool = Tool, Camp = Camp, Col = Col, Dashed = Dashed, Filled = Filled, Width = Width, Radius = Radius, Text = Text, Prefix = "" };
            foreach (double[] p in Points) c.Points.Add(new[] { p[0], p[1] });
            return c;
        }

        // Segment d'une ligne / d'un polygone le plus proche du point (tolérance tol, en mètres) : numéro de son premier point, -1 si trop loin.
        // proj = le point du segment le plus proche (où on ajoute un point).
        public int NearestSegment(double x, double y, double tol, out double[] proj)
        {
            proj = null;
            if (Tool != "line" && Tool != "polygon") return -1;

            bool closed = Tool == "polygon" && Points.Count >= 3;
            int n = Points.Count, segs = closed ? n : n - 1, best = -1;
            double bd = tol;
            for (int i = 0; i < segs; i++)
            {
                double[] a = Points[i], b = Points[(i + 1) % n];
                double dx = b[0] - a[0], dy = b[1] - a[1], l2 = dx * dx + dy * dy;
                double t = l2 < 1e-9 ? 0 : ((x - a[0]) * dx + (y - a[1]) * dy) / l2;
                t = Math.Max(0, Math.Min(1, t));
                double px = a[0] + t * dx, py = a[1] + t * dy;
                double d = Math.Sqrt((px - x) * (px - x) + (py - y) * (py - y));
                if (d <= bd) { bd = d; best = i; proj = new[] { px, py }; }
            }
            return best;
        }

        // Peut-on retirer un point ? (une ligne en garde au moins 2, un polygone 3)
        public bool CanRemovePoint { get { return (Tool == "line" || Tool == "polygon") && Points.Count > (Tool == "polygon" ? 3 : 2); } }

        // Couleur par défaut d'un camp
        public static Color CampColor(string camp)
        {
            if (camp == "red") return Color.FromArgb(235, 70, 70);
            if (camp == "blue") return Color.FromArgb(70, 140, 255);
            return Color.FromArgb(240, 240, 240);
        }

        private Color FillColor { get { return Color.FromArgb(70, Col); } }

        // Ce que la carte doit dessiner pour cette forme.
        // preview = true : forme en cours, avec le point de la souris (mx, my) comme dernier point (ou comme bord du cercle).
        public List<Map_Drawing> ToDrawings(bool preview, double mx, double my)
        {
            var res = new List<Map_Drawing>();
            switch (Tool)
            {
                case "line":
                case "polygon":
                    {
                        var pts = new List<double[]>(Points);
                        if (preview) pts.Add(new[] { mx, my });
                        if (pts.Count < 2) break;

                        bool poly = Tool == "polygon" && pts.Count >= 3;
                        var d = new Map_Drawing
                        {
                            Name = "", Group = "draft", Label = "", Text = "",
                            Kind = poly ? "Polygon" : "Line", Closed = poly, Dashed = Dashed, Thickness = Width,
                            Line = Col, Fill = poly && Filled ? FillColor : Color.Transparent
                        };
                        d.Points.AddRange(pts);
                        res.Add(d);
                        break;
                    }
                case "circle":
                    {
                        if (Points.Count == 0) break;
                        double r = Radius;
                        if (preview)
                        {
                            double dx = mx - Points[0][0], dy = my - Points[0][1];
                            r = Math.Sqrt(dx * dx + dy * dy);
                        }
                        if (r < 1) break;

                        var d = new Map_Drawing
                        {
                            Name = "", Group = "draft", Label = "", Text = "",
                            Kind = "Circle", Radius = r, Dashed = Dashed, Thickness = Width,
                            Line = Col, Fill = Filled ? FillColor : Color.Transparent
                        };
                        d.Points.Add(new[] { Points[0][0], Points[0][1] });
                        res.Add(d);
                        break;
                    }
                case "text":
                    {
                        if (Points.Count == 0 || Text == "") break;
                        var d = new Map_Drawing { Name = "", Group = "draft", Label = "", Kind = "Text", Text = Text, Line = Col };
                        d.Points.Add(new[] { Points[0][0], Points[0][1] });
                        res.Add(d);
                        break;
                    }
                case "marker":
                    {
                        if (Points.Count == 0) break;
                        var m = new Map_Drawing { Name = "", Group = "draft", Label = "", Kind = "Marker", Text = "target", Line = Col, Thickness = 1 };
                        m.Points.Add(new[] { Points[0][0], Points[0][1] });
                        res.Add(m);
                        if (Text != "")
                        {
                            // Label = "mk" : la carte décale ce texte à côté de l'étoile
                            var t = new Map_Drawing { Name = "", Group = "draft", Label = "mk", Kind = "Text", Text = Text, Line = Col };
                            t.Points.Add(new[] { Points[0][0], Points[0][1] });
                            res.Add(t);
                        }
                        break;
                    }
            }
            return res;
        }

        // Poignée sous le point (x, y) : numéro du point d'une ligne / d'un polygone, -2 = poignée du rayon d'un cercle, -1 = aucune.
        // tol = tolérance en mètres.
        public int HitHandle(double x, double y, double tol)
        {
            if (Tool == "circle")
            {
                if (Points.Count > 0 && Dist(x, y, new[] { Points[0][0], Points[0][1] + Radius }) <= tol) return -2;
                return -1;
            }
            if (Tool != "line" && Tool != "polygon") return -1;

            int best = -1;
            double bd = tol;
            for (int i = 0; i < Points.Count; i++)
            {
                double d = Dist(x, y, Points[i]);
                if (d <= bd) { bd = d; best = i; }
            }
            return best;
        }

        // Déplace toute la forme
        public void MoveBy(double dx, double dy)
        {
            foreach (double[] p in Points) { p[0] += dx; p[1] += dy; }
        }

        // Ce qu'on ajoute à la carte pour montrer que la forme est choisie : un contour jaune dessous, des losanges jaunes sur les poignées.
        // (le contour est posé avant la forme, les losanges après : à ajouter à la liste dans cet ordre)
        public List<Map_Drawing> SelectionUnder()
        {
            var res = new List<Map_Drawing>();
            foreach (Map_Drawing d in ToDrawings(false, 0, 0))
            {
                if (d.Kind != "Line" && d.Kind != "Polygon" && d.Kind != "Circle") continue;
                var h = new Map_Drawing
                {
                    Name = "", Group = "draft", Label = "", Text = "", Kind = d.Kind, Closed = d.Closed, Radius = d.Radius,
                    Thickness = d.Thickness + 4, Line = Color.FromArgb(230, 255, 230, 0), Fill = Color.Transparent
                };
                h.Points.AddRange(d.Points);
                res.Add(h);
            }
            return res;
        }

        // selPoint = numéro du point choisi (losange rouge, les autres restent jaunes), -1 = aucun
        public List<Map_Drawing> SelectionOver(int selPoint)
        {
            var res = new List<Map_Drawing>();
            var spots = new List<double[]>();
            if (Tool == "circle") { if (Points.Count > 0) spots.Add(new[] { Points[0][0], Points[0][1] + Radius }); }
            else spots.AddRange(Points);

            for (int i = 0; i < spots.Count; i++)
            {
                bool sel = i == selPoint && Tool != "circle";
                var m = new Map_Drawing
                {
                    Name = "", Group = "draft", Label = "", Kind = "Marker", Text = "flow", Thickness = 0,
                    Line = sel ? Color.FromArgb(255, 255, 40, 40) : Color.FromArgb(255, 255, 230, 0)
                };
                m.Points.Add(new[] { spots[i][0], spots[i][1] });
                res.Add(m);
            }
            return res;
        }

        // Distance (mètres) entre un point et cette forme : sert à la gomme et au choix. 0 = on est dedans (forme remplie).
        public double Distance(double x, double y)
        {
            if (Points.Count == 0) return double.MaxValue;

            if (Tool == "text" || Tool == "marker")
                return Dist(x, y, Points[0]);

            if (Tool == "circle")
            {
                double d = Dist(x, y, Points[0]);
                return Filled && d <= Radius ? 0 : Math.Abs(d - Radius);
            }

            double best = double.MaxValue;
            bool closed = Tool == "polygon" && Points.Count >= 3;
            int n = Points.Count, segs = closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
                best = Math.Min(best, SegDist(x, y, Points[i], Points[(i + 1) % n]));

            if (closed && Filled && Inside(x, y)) return 0;
            return best;
        }

        private static double Dist(double x, double y, double[] p)
        {
            double dx = x - p[0], dy = y - p[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        private static double SegDist(double px, double py, double[] a, double[] b)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1], l2 = dx * dx + dy * dy;
            double t = l2 < 1e-9 ? 0 : ((px - a[0]) * dx + (py - a[1]) * dy) / l2;
            t = Math.Max(0, Math.Min(1, t));
            double cx = a[0] + t * dx - px, cy = a[1] + t * dy - py;
            return Math.Sqrt(cx * cx + cy * cy);
        }

        // Point dans le polygone (règle pair / impair)
        private bool Inside(double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = Points.Count - 1; i < Points.Count; j = i++)
            {
                double[] a = Points[i], b = Points[j];
                if ((a[1] > y) != (b[1] > y) && x < (b[0] - a[0]) * (y - a[1]) / (b[1] - a[1]) + a[0])
                    inside = !inside;
            }
            return inside;
        }
    }
}
