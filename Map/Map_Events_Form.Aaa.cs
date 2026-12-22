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
    // Carte des événements du debrief : zones AAA, menaces SAM et frontières, plans de vol
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Zones AAA : les cercles qui se chevauchent (même camp) forment UNE zone à éviter, avec un contour commun
        // ------------------------------------------------------------------

        private List<Map_Drawing> BuildAaaAreas()
        {
            var result = new List<Map_Drawing>();
            _aaaHatch.Clear();
            foreach (string owner in new[] { "blue", "red" })
            {
                List<AaaZone> zs = _aaaZones.Where(z => z.Owner == owner).ToList();
                if (zs.Count == 0) continue;
                Color c = owner == "red" ? Color.FromArgb(255, 80, 70) : Color.FromArgb(60, 140, 255);

                // Groupes de cercles qui se touchent
                int[] grp = new int[zs.Count];
                for (int i = 0; i < grp.Length; i++) grp[i] = -1;
                int nGrp = 0;
                for (int i = 0; i < zs.Count; i++)
                {
                    if (grp[i] >= 0) continue;
                    var stack = new Stack<int>();
                    stack.Push(i);
                    grp[i] = nGrp;
                    while (stack.Count > 0)
                    {
                        int a = stack.Pop();
                        for (int b = 0; b < zs.Count; b++)
                        {
                            if (grp[b] >= 0) continue;
                            double dx = zs[a].X - zs[b].X, dy = zs[a].Y - zs[b].Y;
                            if (Math.Sqrt(dx * dx + dy * dy) < zs[a].R + zs[b].R) { grp[b] = nGrp; stack.Push(b); }
                        }
                    }
                    nGrp++;
                }

                for (int g = 0; g < nGrp; g++)
                {
                    List<AaaZone> members = new List<AaaZone>();
                    for (int i = 0; i < zs.Count; i++) if (grp[i] == g) members.Add(zs[i]);

                    if (members.Count == 1)
                    {
                        // Zone seule : un cercle, même style que les zones jointes
                        AaaZone z = members[0];
                        var circle = new Map_Drawing
                        {
                            Name = z.Name, Group = "aaa", Kind = "Circle", Radius = z.R, RangeM = z.R, Label = "AAA " + owner + " : " + z.Name,
                            Line = Color.FromArgb(235, c), Fill = Color.FromArgb(22, c), Thickness = 2.5f
                        };
                        circle.Points.Add(new double[] { z.X, z.Y });
                        result.Add(circle);
                        _aaaHatch.Add(new AaaHatch { Color = c, Pts = CirclePoints(z.X, z.Y, z.R, 72) });
                        continue;
                    }

                    string names = string.Join(", ", members.Select(m => m.Name));
                    List<List<double[]>> loops;
                    if (AaaOval)
                    {
                        // Un ovale : enveloppe convexe de tous les cercles du groupe
                        var cloud = new List<double[]>();
                        foreach (AaaZone m in members) cloud.AddRange(CirclePoints(m.X, m.Y, m.R, 72));
                        loops = new List<List<double[]>> { ConvexHull(cloud) };
                    }
                    else loops = UnionOutline(members);

                    foreach (List<double[]> loop in loops)
                    {
                        if (loop.Count < 3) continue;
                        bool outer = SignedArea(loop) > 0;            // sens inverse = trou au milieu des cercles : contour seul
                        var poly = new Map_Drawing
                        {
                            Name = names, Group = "aaa", Kind = "Polygon", Closed = true,
                            Label = outer ? "AAA " + owner + " : " + members.Count + " zones" : "",
                            Line = Color.FromArgb(235, c), Fill = Color.FromArgb(outer ? 22 : 0, c), Thickness = 2.5f
                        };
                        poly.Points.AddRange(loop);
                        result.Add(poly);
                        if (outer) _aaaHatch.Add(new AaaHatch { Color = c, Pts = loop });
                    }
                }
            }
            return result;
        }

        private static List<double[]> CirclePoints(double x, double y, double r, int n)
        {
            var l = new List<double[]>();
            for (int i = 0; i < n; i++)
            {
                double a = Math.PI * 2 * i / n;
                l.Add(new double[] { x + r * Math.Cos(a), y + r * Math.Sin(a) });
            }
            return l;
        }

        // Enveloppe convexe (Andrew), résultat dans le sens anti-horaire
        private static List<double[]> ConvexHull(List<double[]> pts)
        {
            List<double[]> p = pts.OrderBy(a => a[0]).ThenBy(a => a[1]).ToList();
            if (p.Count < 3) return p;
            var h = new List<double[]>();
            for (int pass = 0; pass < 2; pass++)
            {
                int start = h.Count;
                for (int i = 0; i < p.Count; i++)
                {
                    while (h.Count >= start + 2 && Cross2(h[h.Count - 2], h[h.Count - 1], p[i]) <= 0) h.RemoveAt(h.Count - 1);
                    h.Add(p[i]);
                }
                h.RemoveAt(h.Count - 1);
                p.Reverse();
            }
            return h;
        }

        private static double Cross2(double[] o, double[] a, double[] b)
        {
            return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }

        private static double SignedArea(List<double[]> p)
        {
            double sum = 0;
            for (int i = 0; i < p.Count; i++)
            {
                double[] a = p[i], b = p[(i + 1) % p.Count];
                sum += a[0] * b[1] - b[0] * a[1];
            }
            return sum / 2.0;
        }

        // Contour de la réunion de plusieurs cercles : pour chaque cercle, on garde les arcs qui ne sont dans aucun autre, puis on les relie bout à bout.
        // Résultat : une ou plusieurs boucles (sens anti-horaire = bord extérieur, sens horaire = trou).
        private static List<List<double[]>> UnionOutline(List<AaaZone> zs)
        {
            const double TwoPi = Math.PI * 2;
            var arcs = new List<List<double[]>>();

            for (int i = 0; i < zs.Count; i++)
            {
                AaaZone a = zs[i];
                var cov = new List<double[]>();         // angles couverts par les autres cercles
                bool inside = false;

                for (int j = 0; j < zs.Count && !inside; j++)
                {
                    if (j == i) continue;
                    AaaZone b = zs[j];
                    double dx = b.X - a.X, dy = b.Y - a.Y, d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= a.R + b.R) continue;
                    if (d <= Math.Abs(a.R - b.R))
                    {
                        if (b.R > a.R || (b.R == a.R && j < i)) inside = true;      // a est entièrement dans b
                        continue;
                    }
                    double ang = Math.Atan2(dy, dx);
                    double cosH = (a.R * a.R + d * d - b.R * b.R) / (2 * a.R * d);
                    double half = Math.Acos(Math.Max(-1.0, Math.Min(1.0, cosH)));
                    double lo = ((ang - half) % TwoPi + TwoPi) % TwoPi;
                    double hi = lo + 2 * half;
                    if (hi > TwoPi) { cov.Add(new[] { lo, TwoPi }); cov.Add(new[] { 0.0, hi - TwoPi }); }
                    else cov.Add(new[] { lo, hi });
                }
                if (inside) continue;

                // Arcs libres = ce qui reste du cercle une fois les angles couverts retirés
                cov.Sort((p, q) => p[0].CompareTo(q[0]));
                var free = new List<double[]>();
                double pos = 0;
                foreach (double[] iv in cov)
                {
                    if (iv[0] > pos + 1e-9) free.Add(new[] { pos, iv[0] });
                    pos = Math.Max(pos, iv[1]);
                }
                if (pos < TwoPi - 1e-9) free.Add(new[] { pos, TwoPi });
                if (free.Count == 0) continue;
                if (free.Count > 1 && free[0][0] <= 1e-9 && free[free.Count - 1][1] >= TwoPi - 1e-9)
                {
                    // l'arc libre passe par l'angle 0 : on recolle les deux bouts
                    double[] last = free[free.Count - 1], first = free[0];
                    free.RemoveAt(free.Count - 1);
                    free[0] = new[] { last[0], first[1] + TwoPi };
                }

                foreach (double[] f in free)
                {
                    int n = Math.Max(2, (int)Math.Ceiling((f[1] - f[0]) / (Math.PI / 60)));      // un point tous les 3 degrés
                    var pts = new List<double[]>();
                    for (int k = 0; k <= n; k++)
                    {
                        double t = f[0] + (f[1] - f[0]) * k / n;
                        pts.Add(new double[] { a.X + a.R * Math.Cos(t), a.Y + a.R * Math.Sin(t) });
                    }
                    arcs.Add(pts);
                }
            }

            // Relie les arcs : la fin de l'un est le début du suivant (ils se rejoignent aux points d'intersection des cercles)
            var loops = new List<List<double[]>>();
            var used = new bool[arcs.Count];
            for (int s0 = 0; s0 < arcs.Count; s0++)
            {
                if (used[s0]) continue;
                used[s0] = true;
                var loop = new List<double[]>(arcs[s0]);

                for (int guard = 0; guard <= arcs.Count; guard++)
                {
                    double[] end = loop[loop.Count - 1], start = loop[0];
                    if (loop.Count > 2 && PtDist(end, start) < 2.0) break;      // boucle fermée

                    int best = -1;
                    double bestD = 5.0;
                    for (int k = 0; k < arcs.Count; k++)
                    {
                        if (used[k]) continue;
                        double d = PtDist(end, arcs[k][0]);
                        if (d < bestD) { bestD = d; best = k; }
                    }
                    if (best < 0) break;
                    used[best] = true;
                    loop.AddRange(arcs[best].Skip(1));
                }
                loops.Add(loop);
            }
            return loops;
        }

        private static double PtDist(double[] a, double[] b)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // Frontières (fichier de base de la campagne), menaces SAM et zones AAA : envoyées à la carte
        private void ApplyOverlays()
        {
            try
            {
                string played = Map_Drawings.FindMissionSource(_campaign, _justGenerated);      // le .miz de la mission jouée (first / ongoing)
                _view.SetDrawings("mission", string.IsNullOrEmpty(played) ? Map_Drawings.Load(_campaign) : Map_Drawings.LoadFile(played));
            }
            catch (Exception ex) { FormUtils.LogRegister("Map_Events_Form | frontières : " + ex.Message); }
            _view.SetDrawings("threats", _samDraw);
            _aaaDraw = BuildAaaAreas();
            _view.SetDrawings("aaa", _aaaDraw);
            _view.SetDrawingsVisible("mission", _chkBorders.Checked);
            _view.SetDrawingsVisible("threats", _chkSam.Checked);
            _view.SetDrawingsVisible("aaa", _chkAaa.Checked);
            _chkAaa.Enabled = _aaaDraw.Count > 0;
            _chkTObj.Enabled = _targetObjs.Count > 0;
            _chkSam.Enabled = _samDraw.Count > 0;
        }

        private void LoadPlans()
        {
            // Fichier récent : les vols de la mission jouée sont déjà dans le fichier debrief (le .miz actuel est celui d'une AUTRE mission)
            if (_flightsInFile)
            {
                // Fichier de la version précédente : plans dans le fichier, mais pas les SAM -> SAM du .miz actuel
                if (!_samInFile)
                {
                    try { _samDraw = Map_Drawings.LoadMission(_campaign, _justGenerated).Threats; }
                    catch (Exception ex) { FormUtils.LogRegister("Map_Events_Form | SAM : " + ex.Message); }
                }
                RebuildPlans(); UpdateStatus(); return;
            }

            Cursor = Cursors.WaitCursor;
            try
            {
                Map_MissionData data = Map_Drawings.LoadMission(_campaign, _justGenerated);
                if (data.Error != "") _planInfo = "Flight plans: " + data.Error;
                if (!_samInFile) _samDraw = data.Threats;       // ancien fichier : SAM du .miz actuel (peut être une autre mission)

                foreach (Map_Flight f in data.Flights)
                    if (!string.IsNullOrEmpty(f.Name) && !_flightSide.ContainsKey(f.Name)) _flightSide[f.Name] = f.Side ?? "";

                _planLegs.Clear();
                foreach (Map_Drawing d in data.Plans)
                {
                    if (d.Kind != "Line" || d.Points.Count < 2) continue;
                    List<Map_Drawing> legs;
                    if (!_planLegs.TryGetValue(d.Name, out legs)) { legs = new List<Map_Drawing>(); _planLegs[d.Name] = legs; }
                    legs.Add(d);
                }
                // Vols sans plan dessiné (avions IA) : le plan vient des waypoints du vol. On relève aussi les avions de chaque vol (même sans événement).
                foreach (Map_Flight f in data.Flights)
                {
                    if (string.IsNullOrEmpty(f.Name)) continue;
                    if (!_planLegs.ContainsKey(f.Name) && f.Waypoints.Count >= 2)
                    {
                        var leg = new Map_Drawing { Name = f.Name, Kind = "Line" };
                        foreach (Map_Waypoint w in f.Waypoints) leg.Points.Add(new double[] { w.X, w.Y });
                        _planLegs[f.Name] = new List<Map_Drawing> { leg };
                    }
                    ReadFlightUnits(f);
                }
                if (_planLegs.Count == 0 && _planInfo == "") _planInfo = "Flight plans: none found in the mission file.";
            }
            catch (Exception ex)
            {
                _planInfo = "Flight plans not available: " + ex.Message;
                FormUtils.LogRegister("Map_Events_Form | plans de vol : " + ex);
            }
            finally { Cursor = Cursors.Default; }

            FillFlights();      // la liste des vols s'enrichit de ceux du fichier mission
            RebuildPlans();
            UpdateStatus();
        }
    }
}
