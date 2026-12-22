using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;
using DCE_Manager.Parameters;

namespace DCE_Manager
{
    // Datacard : des images de 768 x 1024 (format planche de genou) lisibles en VR.
    // Page 1 : package, chiffres clés, plan de vol. Page 2 : communications, radio-navigation, armement, cible, météo.
    // Rien n'est coupé : ce qui ne tient pas passe sur la page suivante (3e page).
    // Voir aussi Map_Datacard.Tools.cs (briefing, unités, tri des waypoints, silhouette, aperçu)
    // et Map_Datacard.Nav.cs (position TACAN / VOR des avions sans centrale à inertie).
    internal static partial class Map_Datacard
    {
        public const int W = 768, H = 1024;
        private const int M = 8, Full = W - 2 * M, BarH = 26, HeadH = 24, RowH = 26, PlanRowH = 28, LineH = 20;

        // Marques en tête d'une ligne de texte : horaire utile (gras) / hors période du vol (barré, gris)
        private const char MarkGood = '\u0002', MarkBad = '\u0001';

        private static readonly Color Bar = Color.FromArgb(185, 185, 185), Soft = Color.FromArgb(215, 215, 215),
            Zebra = Color.FromArgb(228, 228, 228), Grid = Color.FromArgb(35, 35, 35);

        // La carte en cours de dessin : les pages, la page courante et la hauteur atteinte
        private class Card : IDisposable
        {
            public readonly List<Bitmap> Pages = new List<Bitmap>();
            public Graphics G;
            public int Y, Top;                  // Top = hauteur du titre (début du contenu)

            // Tailles en pixels : le rendu ne dépend pas de la mise à l'échelle de Windows
            public readonly Font Title = new Font("Consolas", 24f, FontStyle.Bold, GraphicsUnit.Pixel);
            public readonly Font Sub = new Font("Consolas", 15f, FontStyle.Regular, GraphicsUnit.Pixel);
            public readonly Font Head = new Font("Consolas", 16f, FontStyle.Bold, GraphicsUnit.Pixel);
            public readonly Font Cell = new Font("Consolas", 17f, FontStyle.Regular, GraphicsUnit.Pixel);
            public readonly Font Bold = new Font("Consolas", 17f, FontStyle.Bold, GraphicsUnit.Pixel);
            public readonly Font Strike = new Font("Consolas", 17f, FontStyle.Strikeout, GraphicsUnit.Pixel);
            public readonly Brush Grey = new SolidBrush(Color.FromArgb(105, 105, 105));
            public readonly Pen GridPen = new Pen(Grid, 2f);
            public readonly Pen ThinPen = new Pen(Color.FromArgb(110, 110, 110), 1f);
            public readonly StringFormat Fmt = new StringFormat(StringFormat.GenericTypographic);

            private readonly Map_Flight _f;

            public Card(Map_Flight f)
            {
                _f = f;
                Fmt.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                NewPage();
            }

            public void NewPage()
            {
                if (G != null) G.Dispose();
                var bmp = new Bitmap(W, H);
                bmp.SetResolution(96, 96);
                Pages.Add(bmp);
                G = Graphics.FromImage(bmp);
                G.SmoothingMode = SmoothingMode.AntiAlias;
                G.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;     // pas de ClearType : franges colorées en VR
                G.Clear(Color.White);

                // Bandeau de titre, répété sur chaque page
                G.DrawRectangle(GridPen, M, M, Full, 56);
                using (var accent = new SolidBrush(_f.Color)) G.FillRectangle(accent, M + 2, M + 2, 10, 52);
                DrawFit(_f.Title, Title, new RectangleF(M + 16, M + 4, Full - 86, 30));
                string sub = (_f.Side ?? "").ToUpperInvariant() + "  -  " + _f.Units + " aircraft" + (_f.IsPlayer ? "  -  PLAYER" : "");
                Text(sub, Sub, new RectangleF(M, M + 34, Full, 18), true);
                Top = Y = M + 56;
            }

            // Passe à la page suivante s'il ne reste pas "height" pixels (jamais deux titres de suite)
            public void Need(int height)
            {
                if (Y + height > H - M && Y > Top) NewPage();
            }

            public float Measure(string s, Font f)
            {
                return G.MeasureString((s ?? "").Replace(MarkGood.ToString(), "").Replace(MarkBad.ToString(), ""), f, 4000, Fmt).Width;
            }

            public void Text(string s, Font f, RectangleF r, bool center, Brush brush = null)
            {
                float x = center ? r.X + Math.Max(0, (r.Width - Measure(s, f)) / 2f) : r.X;
                float y = r.Y + (r.Height - f.GetHeight(G)) / 2f + 1;
                G.DrawString(s ?? "", f, brush ?? Brushes.Black, x, y, Fmt);
            }

            // Titre trop long : la police rétrécit (jusqu'à 16 pixels)
            private void DrawFit(string s, Font f, RectangleF r)
            {
                float size = f.Size;
                while (size > 16f)
                {
                    using (var test = new Font(f.FontFamily, size, f.Style, GraphicsUnit.Pixel))
                        if (Measure(s, test) <= r.Width) { Text(s, test, r, true); return; }
                    size -= 1f;
                }
                using (var small = new Font(f.FontFamily, 16f, f.Style, GraphicsUnit.Pixel)) Text(s, small, r, true);
            }

            // Coupe un texte en lignes qui tiennent dans "width" (sur les espaces, sinon au caractère)
            public List<string> Wrap(string s, Font f, float width)
            {
                var lines = new List<string>();
                foreach (string part in (s ?? "").Replace("\t", "    ").Split('\n'))          // un \n force un retour à la ligne
                {
                    string t = part.TrimEnd();
                    string mark = "";
                    if (t.Length > 0 && (t[0] == MarkGood || t[0] == MarkBad)) { mark = t.Substring(0, 1); t = t.Substring(1); }   // la marque reste sur chaque ligne coupée
                    while (t.Length > 0 && Measure(t, f) > width)
                    {
                        int n = t.Length - 1;
                        while (n > 1 && Measure(t.Substring(0, n), f) > width) n--;
                        int space = t.LastIndexOf(' ', n);
                        if (space > n / 3) n = space;
                        lines.Add(mark + t.Substring(0, n).TrimEnd());
                        t = t.Substring(n).TrimStart();
                    }
                    lines.Add(mark + t);
                }
                return lines;
            }

            public void HeaderBar(string title)
            {
                Y += 6;
                using (var b = new SolidBrush(Bar)) G.FillRectangle(b, M, Y, Full, BarH);
                G.DrawRectangle(GridPen, M, Y, Full, BarH);
                Text(title, Head, new RectangleF(M, Y, Full, BarH), true);
                Y += BarH;
            }

            public void Dispose()
            {
                if (G != null) G.Dispose();
                Title.Dispose(); Sub.Dispose(); Head.Dispose(); Cell.Dispose(); Bold.Dispose(); Strike.Dispose(); Grey.Dispose();
                GridPen.Dispose(); ThinPen.Dispose(); Fmt.Dispose();
            }
        }

        // Description d'un tableau
        private class Tab
        {
            public string Title;                // bandeau gris au-dessus (null = aucun)
            public string[] Heads;              // en-têtes de colonnes (null = aucun)
            public List<string[]> Rows = new List<string[]>();
            public int Flex = 0;                // colonne rétrécie en premier si le tableau est trop large
            public int RowHeight = RowH;
            public int[] BoldCols = new int[0], CenterCols = new int[0];
        }

        // Largeur des colonnes d'après leur contenu
        private static float[] Widths(Card c, Tab t)
        {
            int n = t.Heads != null ? t.Heads.Length : t.Rows.Max(r => r.Length);
            var w = new float[n];
            for (int i = 0; i < n; i++)
            {
                w[i] = t.Heads != null ? c.Measure(t.Heads[i], c.Head) : 0;
                Font f = t.BoldCols.Contains(i) ? c.Bold : c.Cell;
                foreach (string[] r in t.Rows)
                    if (i < r.Length) w[i] = Math.Max(w[i], c.Measure(r[i], f));
                w[i] += 10;
            }

            float sum = w.Sum();
            if (sum <= Full)
            {
                for (int i = 0; i < n; i++) w[i] *= Full / sum;
                return w;
            }
            while (sum > Full)                  // puis toujours la colonne la plus large
            {
                int big = 0;
                for (int i = 1; i < n; i++) if (w[i] > w[big]) big = i;
                float step = Math.Min(1f, sum - Full);
                w[big] -= step;
                sum -= step;
            }
            return w;
        }

        // Tableau à grille. Un texte trop long passe à la ligne ; un tableau trop haut continue sur la page suivante.
        private static void Table(Card c, Tab t)
        {
            if (t.Rows.Count == 0) return;
            float[] w = Widths(c, t);
            var xs = new float[w.Length + 1];
            xs[0] = M;
            for (int i = 0; i < w.Length; i++) xs[i + 1] = xs[i] + w[i];

            // Cases découpées en lignes, et hauteur de chaque rangée
            var cells = new List<List<string>[]>();
            var heights = new List<int>();
            foreach (string[] r in t.Rows)
            {
                var row = new List<string>[w.Length];
                int lines = 1;
                for (int i = 0; i < w.Length; i++)
                {
                    row[i] = c.Wrap(i < r.Length ? r[i] : "", t.BoldCols.Contains(i) ? c.Bold : c.Cell, w[i] - 8);
                    lines = Math.Max(lines, row[i].Count);
                }
                cells.Add(row);
                heights.Add(Math.Max(t.RowHeight, lines * LineH + 6));
            }

            int headH = (t.Title != null ? BarH + 6 : 6) + (t.Heads != null ? HeadH : 0);
            int total = headH + heights.Sum();
            // Un petit tableau n'est pas coupé en deux : il passe en entier sur la page suivante
            c.Need(total <= 260 ? total : headH + heights[0]);

            int done = 0;
            while (done < cells.Count)
            {
                if (t.Title != null) c.HeaderBar(done == 0 ? t.Title : t.Title + "  (next)");
                else c.Y += 6;

                int top = c.Y;
                if (t.Heads != null)
                {
                    using (var b = new SolidBrush(Soft)) c.G.FillRectangle(b, M, c.Y, Full, HeadH);
                    for (int i = 0; i < w.Length; i++) c.Text(t.Heads[i], c.Head, new RectangleF(xs[i], c.Y, w[i], HeadH), true);
                    c.Y += HeadH;
                    c.G.DrawLine(c.GridPen, M, c.Y, W - M, c.Y);
                }

                int first = done;
                while (done < cells.Count && (done == first || c.Y + heights[done] <= H - M))
                {
                    if (done % 2 == 1)
                        using (var b = new SolidBrush(Zebra)) c.G.FillRectangle(b, M, c.Y, Full, heights[done]);
                    for (int i = 0; i < w.Length; i++)
                    {
                        List<string> lines = cells[done][i];
                        Font f = t.BoldCols.Contains(i) ? c.Bold : c.Cell;
                        float y = c.Y + (heights[done] - lines.Count * LineH) / 2f;
                        foreach (string l in lines)
                        {
                            Font lf = f;
                            Brush lb = null;
                            string txt = l;
                            if (l.Length > 0 && l[0] == MarkBad) { lf = c.Strike; lb = c.Grey; txt = l.Substring(1); }
                            else if (l.Length > 0 && l[0] == MarkGood) { lf = c.Bold; txt = l.Substring(1); }
                            c.Text(txt, lf, new RectangleF(xs[i] + 4, y, w[i] - 8, LineH), t.CenterCols.Contains(i), lb);
                            y += LineH;
                        }
                    }
                    c.Y += heights[done];
                    c.G.DrawLine(c.ThinPen, M, c.Y, W - M, c.Y);
                    done++;
                }

                for (int i = 1; i < w.Length; i++) c.G.DrawLine(c.ThinPen, xs[i], top, xs[i], c.Y);
                c.G.DrawRectangle(c.GridPen, M, top, Full, c.Y - top);
                if (done < cells.Count) c.NewPage();
            }
        }

        // ------------------------------------------------------------------
        //  Plan de vol
        // ------------------------------------------------------------------

        // Coordonnées au format DCS : N 34°52.1'  E 033°37.5'
        private static string LatLon(Map_Projection proj, Map_Waypoint w)
        {
            if (proj == null) return "-";
            try
            {
                double lat, lon;
                Map_Web.DcsToLatLon(proj, w.X, w.Y, out lat, out lon);
                return Dm(lat, 'N', 'S', 2) + "  " + Dm(lon, 'E', 'W', 3);
            }
            catch { return "-"; }
        }

        private static string Dm(double v, char pos, char neg, int degDigits)
        {
            char h = v >= 0 ? pos : neg;
            v = Math.Abs(v);
            int d = (int)v;
            double m = (v - d) * 60.0;
            if (m >= 59.95) { d++; m = 0; }
            return h + " " + d.ToString(new string('0', degDigits), CultureInfo.InvariantCulture) + "°" + m.ToString("00.0", CultureInfo.InvariantCulture) + "'";
        }

        // Valeurs affichées dans les unités de la carte (une seule par datacard)
        private static string Alt(double m, bool imperial)
        {
            // en pieds : arrondi à la dizaine (7315 m = 24000 ft et non 23999)
            double v = imperial ? Math.Round(m * Map_Units.FtPerM / 10.0) * 10.0 : m;
            return v.ToString("0", CultureInfo.InvariantCulture);
        }

        private static string Speed(double ms, bool imperial)
        {
            return (imperial ? ms * Map_Units.KtPerMs : ms * 3.6).ToString("0", CultureInfo.InvariantCulture);
        }

        private static string Dist(double m, bool imperial)
        {
            double v = m / (imperial ? Map_Units.MPerNm : 1000.0);
            return v.ToString(v < 10 ? "0.0" : "0", CultureInfo.InvariantCulture);
        }

        // nav = null : avion avec centrale, latitude / longitude et cap de la grille (comme avant)
        // nav : position par rapport aux balises (TACAN / VOR), cap magnétique si la déclinaison est connue
        private static List<string[]> PlanRows(Map_Flight f, double missionStart, Map_Projection proj, bool imperial, NavCtx nav)
        {
            var rows = new List<string[]>();
            int prev = -1;
            foreach (int i in ShownWaypoints(f))
            {
                Map_Waypoint w = f.Waypoints[i];
                string hdg = "-", dist = "-";
                if (prev >= 0)
                {
                    // Cap du premier tronçon qui quitte la ligne précédente ; distance cumulée, waypoints cachés compris
                    Map_Waypoint a = f.Waypoints[prev], b = w;
                    for (int k = prev + 1; k <= i; k++)
                        if (Apart(a, f.Waypoints[k])) { b = f.Waypoints[k]; break; }
                    if (nav != null) hdg = Deg(NavCourse(nav, a, b));
                    else
                    {
                        double h = (Math.Atan2(b.Y - a.Y, b.X - a.X) * 180.0 / Math.PI + 360.0) % 360.0;
                        hdg = h.ToString("000", CultureInfo.InvariantCulture);
                    }

                    double d = 0;
                    for (int k = prev + 1; k <= i; k++) d += f.LegM[k];
                    dist = Dist(d, imperial);
                }
                string name = w.ShortName;
                if (name == "") name = i == 0 ? "Departure" : (w.Role == "airfield" ? "Land" : "-");
                rows.Add(new[]
                {
                    i.ToString(CultureInfo.InvariantCulture), name, nav != null ? NavFix(nav, f, i, imperial) : LatLon(proj, w),
                    Alt(w.Alt, imperial), w.Speed > 0 ? Speed(w.Speed, imperial) : "-",
                    Map_Flights.Clock(missionStart, f.Times[i]), hdg, dist
                });
                prev = i;
            }
            return rows;
        }

        // ------------------------------------------------------------------
        //  Dessin des pages
        // ------------------------------------------------------------------

        // Essaie d'abord sans saut de page forcé ; si ça dépasse 2 pages : page 2 = communication, page 3 = loadout / target / météo
        public static List<Bitmap> Render(Map_Flight f, double missionStart, string part, Map_Projection proj)
        {
            return Render(f, missionStart, part, proj, null, null, null, DateTime.MinValue);
        }

        // "all" = tous les vols de la mission : sert à trouver où est le ravitailleur / l'AWACS d'un horaire de passage (peut être null)
        public static List<Bitmap> Render(Map_Flight f, double missionStart, string part, Map_Projection proj, IEnumerable<Map_Flight> all)
        {
            return Render(f, missionStart, part, proj, all, null, null, DateTime.MinValue);
        }

        // "bases" (db_airbases), "theatre" et "date" : position TACAN / VOR et caps magnétiques des avions sans centrale (peuvent être null)
        public static List<Bitmap> Render(Map_Flight f, double missionStart, string part, Map_Projection proj, IEnumerable<Map_Flight> all,
                                          Dictionary<string, AirbaseInfo> bases, string theatre, DateTime date)
        {
            NavCtx nav = null;
            try { nav = BuildNav(f, bases, proj, theatre, date); }
            catch (Exception ex) { DCE_Manager.Utils.FormUtils.LogRegister("Map_Datacard | nav : " + ex.Message); }      // en cas de souci : latitude / longitude

            List<Bitmap> pages = RenderPages(f, missionStart, part, proj, all, nav, false);
            if (pages.Count <= 2) return pages;
            foreach (Bitmap b in pages) b.Dispose();
            return RenderPages(f, missionStart, part, proj, all, nav, true);
        }

        private static List<Bitmap> RenderPages(Map_Flight f, double missionStart, string part, Map_Projection proj, IEnumerable<Map_Flight> all, NavCtx nav, bool forceBreaks)
        {
            f.Compute();
            Map_Loadout lo = Map_Loadout.Of(f);
            bool imperial = UseImperial(f.Type);

            using (var c = new Card(f))
            {
                // ---- Page 1 : package, vol, chiffres clés, plan de vol ----
                var pack = new Tab { Title = "PACKAGE", Heads = new[] { "Task", "Num", "Type", "Base", "Callsign" }, Rows = BriefRows(part, "Package:"), Flex = 3 };
                Table(c, pack);

                if (lo != null && lo.Name != "")
                    Table(c, new Tab { Rows = { new[] { "Loadout", lo.Name } }, Flex = 1, BoldCols = new[] { 1 } });

                // Plan de vol + une dernière ligne sans numéro : durée et distance totales
                List<string[]> plan = PlanRows(f, missionStart, proj, imperial, nav);
                int wpCount = f.Waypoints.Count;
                if (wpCount > 0)
                {
                    var ts = TimeSpan.FromSeconds(Math.Round(Math.Max(0, f.Times[wpCount - 1] - f.Times[0])));
                    plan.Add(new[] { "", "Total", "Duration " + (int)ts.TotalHours + " h " + ts.Minutes.ToString("00") + " min", "", "", "", "", Dist(f.DistanceM, imperial) });
                }
                List<NavLine> navLines = ParseNav(Lines(part, "Radio Navigation:", 40));

                string posHead = nav == null ? "Coordinates" : (nav.Kit == "VOR" ? "VOR fix" : "TACAN fix");
                string hdgHead = nav != null && nav.Magnetic ? "Hdg M" : "Hdg";
                Table(c, new Tab
                {
                    Title = "FLIGHT PLAN",
                    Heads = new[] { "#", "Name", posHead, imperial ? "Alt ft" : "Alt m", imperial ? "Spd kt" : "Spd km/h", "ETA", hdgHead, imperial ? "Dist nm" : "Dist km" },
                    Rows = plan,
                    Flex = 1,
                    RowHeight = PlanRowH,
                    BoldCols = new[] { 0, 1 },
                    CenterCols = new[] { 0, 2, 3, 4, 5, 6, 7 }
                });

                // ---- Page suivante : communications, radio-navigation, armement, cible, météo ----
                string radio;
                List<string[]> comm = CommRows(part, navLines, f, missionStart, all, out radio);
                string tasked = TaskedLine(part);
                var target = new List<string>();
                if (tasked != "") target.Add(tasked);
                target.AddRange(Lines(part, "Target:", 12));
                string[] meteo = MeteoLines(part);
                bool hasLoad = lo != null && lo.Pylons.Count > 0;

                if (comm.Count > 0 || navLines.Count > 0 || hasLoad || target.Count > 0 || meteo.Length > 0)
                {
                    Table(c, new Tab
                    {
                        Title = "RADIO NAVIGATION",
                        Heads = new[] { "Type", "Name", "TCN", "VOR", "NDB", "ILS / ICLS" },
                        Rows = navLines.Select(n => new[] { n.Role, n.Name, n.Tacan, n.Vor, n.Ndb, n.Ils }).ToList(),
                        Flex = 1
                    });
                    if (forceBreaks && comm.Count > 0 && c.Y > c.Top) c.NewPage();             // page 2 : toute la communication
                    Table(c, new Tab
                    {
                        Title = "COMMUNICATION" + (radio != "" ? "   -   " + radio : ""),
                        Heads = new[] { "MHz", "Ch", "Use", "Name", "TCN", "Notes" },
                        Rows = comm,
                        Flex = 3,
                        BoldCols = new[] { 0 }
                    });
                    if (forceBreaks && (hasLoad || target.Count > 0 || meteo.Length > 0) && c.Y > c.Top) c.NewPage();      // page 3 : loadout, target, meteo
                    if (hasLoad) DrawLoadout(c, lo);
                    Table(c, new Tab { Title = "TARGET", Rows = target.Select(l => new[] { l }).ToList() });
                    Table(c, new Tab { Title = "METEO", Rows = meteo.Select(l => new[] { l }).ToList() });
                }

                // Numéro des pages, une fois leur nombre connu
                for (int i = 0; i < c.Pages.Count; i++)
                    using (Graphics g = Graphics.FromImage(c.Pages[i]))
                    {
                        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                        g.DrawString((i + 1) + "/" + c.Pages.Count, c.Title, Brushes.Black, W - M - 52, M + 8);
                    }
                return c.Pages;
            }
        }
    }
}
