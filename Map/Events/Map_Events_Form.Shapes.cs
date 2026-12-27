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
    // Carte des événements du debrief : dessin de chaque icône (événements et familles : avion, char, bâtiment, pont...)
    internal partial class Map_Events_Form
    {
        private void DrawEventIcon(Graphics g, Map_Event e, Color c, int alpha)
        {
            const float x = 0f, y = 0f;

            using (var fill = new SolidBrush(c))
            using (var edge = new Pen(Color.FromArgb(alpha, 0, 0, 0), 0.9f) { LineJoin = LineJoin.Round })
            {
                switch (e.Kind)
                {
                    case "air_lost":
                    case "ground_kill":
                    case "ship_kill":
                    case "static_kill":
                    case "scenery_kill":
                        {
                            // Détruit : disque orange-rouge derrière, icône un peu assombrie (la couleur du camp reste lisible), grosse croix blanche cernée de noir
                            bool air = e.Kind == "air_lost";
                            DrawDestroyedHalo(g, air ? 14f : 13f, alpha);
                            Color dark = Color.FromArgb(c.A, c.R * 3 / 4, c.G * 3 / 4, c.B * 3 / 4);
                            using (var dfill = new SolidBrush(dark))
                                DrawFamily(g, IconOf(e), dfill, edge, dark);
                            DrawDestroyedCross(g, air ? 8f : 7f, alpha);
                            break;
                        }

                    case "target_obj":
                        {
                            // Cible encore debout : icône VIDE (fond blanc, gros contour de la couleur du camp) + pastille verte avec une coche ; grise sans coche si détruite avant cette mission
                            bool oldDead = e.Status == "dead";
                            Color line = oldDead ? Color.FromArgb(alpha, 130, 130, 130) : c;
                            using (var tfill = new SolidBrush(Color.FromArgb(oldDead ? 110 : 235, 255, 255, 255)))
                            using (var tpen = new Pen(line, 2.4f) { LineJoin = LineJoin.Round })
                                DrawFamily(g, IconOf(e), tfill, tpen, line);
                            if (!oldDead)
                            {
                                using (var gb = new SolidBrush(Color.FromArgb(255, 40, 170, 70))) g.FillEllipse(gb, x + 3f, y - 14f, 11f, 11f);
                                g.DrawEllipse(Pens.White, x + 3f, y - 14f, 11f, 11f);
                                using (var ck = new Pen(Color.White, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                                    g.DrawLines(ck, new[] { new PointF(x + 5.4f, y - 8.4f), new PointF(x + 7.6f, y - 6f), new PointF(x + 11.6f, y - 11f) });
                            }
                            break;
                        }

                    case "eject":
                        {
                            // Parachute : voile (demi-disque), cordes, pilote
                            g.FillPie(fill, x - 8, y - 10, 16, 12, 180, 180);
                            g.DrawArc(edge, x - 8, y - 10, 16, 12, 180, 180);
                            g.DrawLine(edge, x - 8, y - 4, x, y + 6);
                            g.DrawLine(edge, x + 8, y - 4, x, y + 6);
                            g.FillEllipse(Brushes.White, x - 2, y + 4, 4, 4);
                            g.DrawEllipse(edge, x - 2, y + 4, 4, 4);
                            break;
                        }

                    case "pilot_dead":
                        {
                            // Pilote de profil (casque, visière, masque à oxygène), noir avec un fin liseré blanc ; croix rouge dessus = tué
                            using (var wl = new Pen(Color.FromArgb(alpha, 255, 255, 255), 1.0f) { LineJoin = LineJoin.Round })
                            {
                                var sh = new[] { new PointF(x - 10, y + 10), new PointF(x - 8, y + 5), new PointF(x - 2, y + 3.5f), new PointF(x + 4, y + 4.5f), new PointF(x + 10, y + 10) };
                                g.FillPolygon(Brushes.Black, sh);                                                   // épaules
                                g.DrawPolygon(wl, sh);
                                var mask = new[] { new PointF(x + 3, y - 1), new PointF(x + 9, y - 0.5f), new PointF(x + 9.5f, y + 3), new PointF(x + 5.5f, y + 6), new PointF(x + 1, y + 4.5f) };
                                g.FillPolygon(Brushes.Black, mask);                                                 // masque
                                g.DrawPolygon(wl, mask);
                                g.FillEllipse(Brushes.Black, x - 8.5f, y - 11, 16, 15);                             // casque
                                g.DrawEllipse(wl, x - 8.5f, y - 11, 16, 15);
                                var visor = new[] { new PointF(x + 0.5f, y - 6.5f), new PointF(x + 7.5f, y - 5), new PointF(x + 8.5f, y - 1.5f), new PointF(x + 2, y - 1.5f) };
                                g.FillPolygon(Brushes.Black, visor);                                                // visière
                                g.DrawPolygon(wl, visor);
                            }
                            using (var hi = new Pen(Color.White, 1.3f)) g.DrawArc(hi, x - 6, y - 9.5f, 10, 8, 200, 70);           // reflet du casque
                            using (var hose = new Pen(Color.FromArgb(200, 200, 200), 1.4f)) g.DrawCurve(hose, new[] { new PointF(x + 4, y + 5), new PointF(x + 2, y + 8), new PointF(x - 1, y + 10) });   // tuyau
                            using (var rb = new Pen(Color.Black, 4.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            using (var rr = new Pen(Color.FromArgb(255, 235, 30, 30), 2.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                            {
                                g.DrawLine(rb, x - 8, y - 9, x + 8, y + 9);
                                g.DrawLine(rb, x - 8, y + 9, x + 8, y - 9);
                                g.DrawLine(rr, x - 8, y - 9, x + 8, y + 9);
                                g.DrawLine(rr, x - 8, y + 9, x + 8, y - 9);
                            }
                            break;
                        }

                    case "pilot_sar":
                        {
                            // Pilote au sol en attente de SAR / CSAR : même silhouette que la carte de briefing (Map_PilotIcons, réglée par Map_UI_View.PilotIconStyle),
                            // couleur de son camp, plus pâle s'il date d'une mission précédente. Mode test du briefing (-1) : pilote debout.
                            Color pc = e.Current ? c : Color.FromArgb(c.A * 70 / 100, c);
                            int style = Map_UI_View.PilotIconStyle >= 0 ? Map_UI_View.PilotIconStyle % Map_PilotIcons.Count : 1;
                            Map_PilotIcons.Draw(g, style, x, y, 20f, pc);
                            break;
                        }

                    case "rescue":
                        // Disque vert, croix blanche
                        using (var gb = new SolidBrush(Color.FromArgb(alpha, 40, 170, 70))) g.FillEllipse(gb, x - 8, y - 8, 16, 16);
                        g.DrawEllipse(edge, x - 8, y - 8, 16, 16);
                        using (var wp = new Pen(Color.White, 3f))
                        {
                            g.DrawLine(wp, x - 4, y, x + 4, y);
                            g.DrawLine(wp, x, y - 4, x, y + 4);
                        }
                        break;

                    case "landing":
                        // Carré de la couleur du camp, un H blanc
                        g.FillRectangle(fill, x - 8, y - 8, 16, 16);
                        g.DrawRectangle(edge, x - 8, y - 8, 16, 16);
                        using (var hp = new Pen(Color.White, 2.2f))
                        {
                            g.DrawLine(hp, x - 3.5f, y - 4.5f, x - 3.5f, y + 4.5f);
                            g.DrawLine(hp, x + 3.5f, y - 4.5f, x + 3.5f, y + 4.5f);
                            g.DrawLine(hp, x - 3.5f, y, x + 3.5f, y);
                        }
                        break;

                    case "damage":
                        {
                            // Avion (ou hélico) du camp + triangle orange d'avertissement en haut à droite
                            DrawFamily(g, e.Category == "helicopter" ? "heli" : "plane", fill, edge, c);
                            var tri = new[] { new PointF(x + 8, y - 12), new PointF(x + 14, y - 1), new PointF(x + 2, y - 1) };
                            using (var ob = new SolidBrush(Color.FromArgb(255, 160, 20))) g.FillPolygon(ob, tri);
                            g.DrawPolygon(edge, tri);
                            g.DrawLine(Pens.Black, x + 8, y - 9, x + 8, y - 5);
                            g.FillEllipse(Brushes.Black, x + 7.2f, y - 3.6f, 1.6f, 1.6f);
                            break;
                        }

                    case "bomb":
                        {
                            // Cratère bien visible : bord rouge, creux plus sombre, centre noir (14 unités de large). Rouge cramoisi ou rouge pur : voir CraterPureRed.
                            Color rimC = CraterPureRed ? Color.FromArgb(alpha, 255, 0, 0) : Color.FromArgb(alpha, 220, 20, 60);
                            Color pitC = CraterPureRed ? Color.FromArgb(alpha, 160, 0, 0) : Color.FromArgb(alpha, 130, 10, 35);
                            using (var rim = new SolidBrush(rimC)) g.FillEllipse(rim, x - 7f, y - 7f, 14f, 14f);
                            using (var pit = new SolidBrush(pitC)) g.FillEllipse(pit, x - 4.8f, y - 4.8f, 9.6f, 9.6f);
                            using (var core = new SolidBrush(Color.FromArgb(alpha, 10, 0, 0))) g.FillEllipse(core, x - 2.4f, y - 2.4f, 4.8f, 4.8f);
                            g.DrawEllipse(edge, x - 7f, y - 7f, 14f, 14f);
                            break;
                        }

                    default:
                        g.FillEllipse(Brushes.Gainsboro, x - 3, y - 3, 6, 6);
                        break;
                }
            }
        }

        // Une famille d'icône, centrée en (0,0), environ 18 x 18 (avant agrandissement)
        private static void DrawFamily(Graphics g, string icon, SolidBrush fill, Pen edge, Color c)
        {
            switch (icon)
            {
                case "plane":
                    {
                        var pts = new PointF[JetShape.Length];
                        for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(JetShape[i].X * 11f, JetShape[i].Y * 11f);
                        g.FillPolygon(fill, pts);
                        g.DrawPolygon(edge, pts);
                        break;
                    }

                case "heli":
                    g.FillEllipse(fill, -4, -5, 8, 10);                    // cabine
                    g.DrawEllipse(edge, -4, -5, 8, 10);
                    g.DrawLine(edge, 0, 5, 0, 10);                        // poutre de queue
                    g.DrawLine(edge, -9, -2, 9, 2);                       // rotor
                    g.DrawLine(edge, -9, 2, 9, -2);
                    break;

                case "tank":
                    g.FillRectangle(fill, -8, -2, 16, 8);                 // caisse
                    g.DrawRectangle(edge, -8, -2, 16, 8);
                    g.FillEllipse(fill, -4, -6, 9, 9);                    // tourelle
                    g.DrawEllipse(edge, -4, -6, 9, 9);
                    g.DrawLine(edge, 4, -2, 11, -2);                      // canon
                    break;

                case "truck":
                    // Camion vu de dessus, cabine en haut (nord), 20 unités de long x 9 de large
                    g.FillRectangle(Brushes.Black, -5.2f, -8f, 1.6f, 3.4f);        // roues avant
                    g.FillRectangle(Brushes.Black, 3.6f, -8f, 1.6f, 3.4f);
                    g.FillRectangle(Brushes.Black, -5.2f, 3.5f, 1.6f, 3.4f);       // roues arrière
                    g.FillRectangle(Brushes.Black, 3.6f, 3.5f, 1.6f, 3.4f);
                    g.FillRectangle(fill, -3.6f, -1f, 7.2f, 11f);                  // benne
                    g.DrawRectangle(edge, -3.6f, -1f, 7.2f, 11f);
                    g.FillRectangle(fill, -3.6f, -10f, 7.2f, 8f);                  // cabine
                    g.DrawRectangle(edge, -3.6f, -10f, 7.2f, 8f);
                    g.FillRectangle(Brushes.DimGray, -2.6f, -8.6f, 5.2f, 2.4f);    // pare-brise
                    break;

                case "inf":
                    g.FillEllipse(fill, -3, -9, 6, 6);                    // tête
                    g.DrawEllipse(edge, -3, -9, 6, 6);
                    g.FillPolygon(fill, new[] { new PointF(-5, 7), new PointF(5, 7), new PointF(0, -3) });
                    g.DrawPolygon(edge, new[] { new PointF(-5, 7), new PointF(5, 7), new PointF(0, -3) });
                    g.DrawLine(edge, 3, 4, 9, -4);                        // fusil
                    break;

                case "sam":
                    g.FillPolygon(fill, new[] { new PointF(0, -9), new PointF(8, 7), new PointF(-8, 7) });
                    g.DrawPolygon(edge, new[] { new PointF(0, -9), new PointF(8, 7), new PointF(-8, 7) });
                    g.DrawLine(edge, -2.5f, 3, -2.5f, -3);                // deux missiles
                    g.DrawLine(edge, 2.5f, 3, 2.5f, -3);
                    break;

                case "aaa":
                    g.FillEllipse(fill, -5, -3, 10, 10);                  // affût
                    g.DrawEllipse(edge, -5, -3, 10, 10);
                    g.DrawLine(edge, -2, -2, -4, -10);                    // deux canons
                    g.DrawLine(edge, 2, -2, 4, -10);
                    break;

                case "radar":
                    g.FillPie(fill, -8, -8, 16, 16, 0, 180);              // antenne parabolique (bol)
                    g.DrawPie(edge, -8, -8, 16, 16, 0, 180);
                    g.DrawLine(edge, 0, 0, 4, -8);                        // pied du capteur
                    g.FillEllipse(Brushes.White, 3, -10, 3.5f, 3.5f);
                    g.DrawLine(edge, 0, 8, 0, 11);                        // mât
                    break;

                case "art":
                    g.FillEllipse(fill, -6, -2, 10, 10);                  // affût
                    g.DrawEllipse(edge, -6, -2, 10, 10);
                    using (var barrel = new Pen(Color.FromArgb(edge.Color.A, 0, 0, 0), 2.4f))
                        g.DrawLine(barrel, -1, 3, 9, -8);                 // long tube
                    break;

                case "ship":
                    {
                        var hull = new[] { new PointF(-10, -2), new PointF(5, -2), new PointF(11, 2), new PointF(5, 6), new PointF(-10, 6) };
                        g.FillPolygon(fill, hull);
                        g.DrawPolygon(edge, hull);
                        g.FillRectangle(fill, -3, -7, 6, 5);              // superstructure
                        g.DrawRectangle(edge, -3, -7, 6, 5);
                        break;
                    }

                case "building":
                    {
                        g.FillRectangle(fill, -6, -1, 12, 9);             // murs
                        g.DrawRectangle(edge, -6, -1, 12, 9);
                        var roof = new[] { new PointF(-9, -1), new PointF(0, -9), new PointF(9, -1) };
                        g.FillPolygon(fill, roof);
                        g.DrawPolygon(edge, roof);
                        break;
                    }

                case "bridge":
                    g.FillRectangle(fill, -10, -1, 20, 3);                // tablier
                    g.DrawRectangle(edge, -10, -1, 20, 3);
                    using (var arch = new Pen(Color.FromArgb(edge.Color.A, 0, 0, 0), 3f))
                        g.DrawArc(arch, -9, -9, 18, 16, 180, 180);
                    using (var arch2 = new Pen(c, 1.6f))
                        g.DrawArc(arch2, -9, -9, 18, 16, 180, 180);
                    g.DrawLine(edge, -9, 2, -9, 8);                       // piles
                    g.DrawLine(edge, 9, 2, 9, 8);
                    break;

                case "station":
                    {
                        g.FillRectangle(fill, -6, -9, 12, 13);            // face d'un train
                        g.DrawRectangle(edge, -6, -9, 12, 13);
                        g.FillRectangle(Brushes.White, -4, -7, 8, 5);     // pare-brise
                        g.DrawRectangle(edge, -4, -7, 8, 5);
                        g.FillEllipse(Brushes.Black, -4.5f, 0, 3, 3);     // feux
                        g.FillEllipse(Brushes.Black, 1.5f, 0, 3, 3);
                        g.DrawLine(edge, -9, 7, 9, 7);                    // rails
                        g.DrawLine(edge, -9, 10, 9, 10);
                        break;
                    }

                case "tree":
                    {
                        using (var green = new SolidBrush(Color.FromArgb(c.A, 70, 140, 70)))
                        {
                            var tri = new[] { new PointF(0, -8), new PointF(6, 3), new PointF(-6, 3) };
                            g.FillPolygon(green, tri);
                            g.DrawPolygon(edge, tri);
                        }
                        g.DrawLine(edge, 0, 3, 0, 8);
                        break;
                    }

                case "crate":
                    g.FillRectangle(fill, -5, -5, 10, 10);
                    g.DrawRectangle(edge, -5, -5, 10, 10);
                    g.DrawLine(edge, -5, -5, 5, 5);
                    g.DrawLine(edge, -5, 5, 5, -5);
                    break;

                default:
                    {
                        var dia = new[] { new PointF(0, -8), new PointF(8, 0), new PointF(0, 8), new PointF(-8, 0) };
                        g.FillPolygon(fill, dia);
                        g.DrawPolygon(edge, dia);
                        break;
                    }
            }
        }
    }
}
