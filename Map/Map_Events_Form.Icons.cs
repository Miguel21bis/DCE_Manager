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
    // Carte des événements du debrief : choix et taille des icônes, tueurs au sol, icônes pâles, interrupteurs CraterPureRed / GroupIcons
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Icônes : la famille (char, camion, bâtiment, pont, gare...) est déduite du type et du nom de l'objet
        // ------------------------------------------------------------------

        private class IconRule
        {
            public Regex Rx;
            public string Icon;
            public IconRule(string pattern, string icon) { Rx = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); Icon = icon; }
        }

        // Véhicules (du plus précis au plus général)
        private static readonly IconRule[] VehicleRules =
        {
            new IconRule(@"\bsa-?\d|\bs-?(75|125|200|300|400)\b|patriot|\bhawk\b|roland|rapier|\btor\b|\bosa\b|strela|tunguska|2s6|\bsam\b|nasams|avenger|chaparral|igla|stinger|manpad|\bbuk\b|\bkub\b|9k\d|sa-?\d+", "sam"),
            new IconRule(@"zu-?23|zsu|flak|vulcan|gepard|\baaa\b|ks-?19|\d+ ?mm|bofors|m163|\bm42\b|s-?60\b|zpu|shilka|\bzu\b", "aaa"),
            new IconRule(@"radar|\bewr\b|\bsnr\b|p-?19|1l13|55g6|early warning|dog ear|flat face|spoon rest|squat eye|tin shield|stonehenge|search", "radar"),
            new IconRule(@"howitzer|m-?109|2s[13]\b|grad|bm-?21|mlrs|smerch|uragan|mortar|artillery|\bgun\b|cannon|d-?30|m-?198|m-?777|paladin|msta|akatsiya", "art"),
            new IconRule(@"\bt-?(55|62|64|72|80|90)|\bm-?1a?\d?\b|abrams|leopard|challenger|merkava|bmp|btr|bmd|m-?113|m-?2a|bradley|marder|\btank\b|armor|armour|\bapc\b|\bifv\b|\bmbt\b|pt-?76|scimitar|warrior|lav-?25|amx|\bm60\b|\bm48\b|type ?59", "tank"),
            new IconRule(@"infantry|soldier|rifle|\bak\b|rpg|sniper|trooper|militia|\binf\b|\bins\b|paratroop|mortar team|\bmg\b", "inf"),
            new IconRule(@"truck|ural|(?<![a-z])(?:zil|zis|gaz)|kamaz|kraz|hmmwv|humvee|hummer|jeep|land ?rover|tigr|m ?818|m ?939|hemtt|supply|fuel|\batz\b|ambulance|\bbus\b|\bcar\b|vehicle|trailer|lorry|\bm35\b|\bm54\b", "truck"),
        };

        // Bâtiments et décors
        private static readonly IconRule[] StructureRules =
        {
            new IconRule(@"bridge|\bpont\b|viaduct", "bridge"),
            new IconRule(@"rail|train|station|\bgare\b|locomotive|wagon|tram\b", "station"),
            new IconRule(@"\bship\b|boat|vessel|ferry|barge", "ship"),
            new IconRule(@"ammo_box|barrel|crate|pallet|container|sandbag|camouflage|fuel_tank|\bbox\b|drum", "crate"),
            new IconRule(@"blackgum|aspen|\bfir\b|\btree|pine|\boak|palm|bush|forest|spruce|birch|cedar|cypress|\belm\b|maple|umoe", "tree"),
            new IconRule(@"crane|warehouse|shelter|hangar|tower|house|\bhut\b|barrack|building|bunker|depot|storage|factory|plant|refiner|terminal|office|shed|church|school|hospital|mosque|silo|tank farm|ammo supply|command|garage|complex|villa|apartment|market|tent|aiplane|airplane", "building"),
        };

        private static readonly Regex RxStaticPlane = new Regex(@"^(F-?\d|A-?\d|AV-|MiG|Su-|Tu-|Il-|An-|B-\d|C-\d|E-\d|KC-|P-3|Yak|JF-|Mirage|F/A|vwv_|L-39)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxDecorStatic = new Regex(@"camouflage|sandbag|(^|[^a-z])bag([^a-z]|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex RxStaticHeli = new Regex(@"^(UH-|AH-|CH-|Mi-|Ka-|SA342|OH-|MH-|HH-)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static string FirstMatch(IconRule[] rules, string text)
        {
            if (text == "") return null;
            foreach (IconRule r in rules)
                if (r.Rx.IsMatch(text)) return r.Icon;
            return null;
        }

        // Famille d'icône d'un événement : le type d'abord, puis le nom
        private static string IconOf(Map_Event e)
        {
            string typ = ((e.Type ?? "") + " " + (e.Element ?? "")).Trim();
            string nam = e.Name ?? "";

            switch (e.Kind)
            {
                case "air_lost": return e.Category == "helicopter" ? "heli" : "plane";
                case "ship_kill": return "ship";
                case "ground_kill":
                    return FirstMatch(VehicleRules, typ) ?? FirstMatch(VehicleRules, nam) ?? "truck";

                // Objets au sol (posés par la mission, décors de la carte, éléments de la target list) : UNE seule règle, donc le même type donne la même icône
                case "static_kill":
                case "scenery_kill":
                case "target_obj":
                    if (e.Kind == "target_obj" && e.Category == "ship") return "ship";        // navire d'une cible de package
                    if (RxStaticHeli.IsMatch(typ)) return "heli";
                    if (RxStaticPlane.IsMatch(typ)) return "plane";
                    return FirstMatch(VehicleRules, typ) ?? FirstMatch(StructureRules, typ)
                        ?? FirstMatch(StructureRules, nam) ?? "building";
            }
            return "";
        }

        // Couleur et transparence de l'icône d'un événement (la même sur la carte et dans la grosse icône du panneau)
        private static Color EventColor(Map_Event e, out int alpha)
        {
            // Position approximative : icône plus pâle
            alpha = (e.PosSrc == "sar_approx" || e.PosSrc == "oob_start") ? 130 : 255;
            Color c = Color.FromArgb(alpha, SideColor(e.Side));

            // Décor dont le camp est inconnu : beige (sinon la couleur du camp, comme tout le reste)
            if (e.Kind == "scenery_kill" && SideColor(e.Side) == SideColor("")) c = Color.FromArgb(220, 190, 150, 90);
            return c;
        }

        // Taille des icônes : normale de loin, de plus en plus grosse quand on s'approche du zoom maximum
        private float ComputeIconScale()
        {
            PointF a = _view.ToScreen(0, 0), b = _view.ToScreen(0, 1000);      // 1 km vers l'est
            float pxKm = Math.Abs(b.X - a.X);
            if (float.IsNaN(pxKm) || float.IsInfinity(pxKm) || pxKm <= 0f) { _pxPerM = 0f; return IconScaleMin * _iconMul; }
            _pxPerM = pxKm / 1000f;

            double t = (Math.Log10(pxKm) - Math.Log10(ZoomStartPxKm)) / (Math.Log10(ZoomFullPxKm) - Math.Log10(ZoomStartPxKm));
            t = Math.Max(0.0, Math.Min(1.0, t));
            return (IconScaleMin + (float)t * (IconScaleMax - IconScaleMin)) * _iconMul;
        }

        // Taille réelle au sol (en mètres) de ce que représente chaque famille d'icône
        private static float RealMeters(string fam)
        {
            switch (fam)
            {
                case "plane": return 15f;
                case "heli": return 12f;
                case "tank": return 8f;
                case "truck": return 7f;
                case "inf": return 3f;
                case "sam": return 12f;
                case "aaa": return 6f;
                case "radar": return 8f;
                case "art": return 7f;
                case "ship": return 90f;
                case "building": return 12f;
                case "bridge": return 40f;
                case "crate": return 5f;
                default: return 8f;
            }
        }

        // Échelle d'une icône. Taille à l'écran = taille réelle (mètres x pixels par mètre), avec un minimum lisible :
        // de loin toutes les icônes ont donc le même petit format, et au zoom maximum elles ont leur vraie taille au sol.
        // Le bouton "icônes plus petites / plus grandes" change le minimum. Jamais plus grosse que la taille automatique.
        private float ScaleOf(Map_Event e)
        {
            if (_pxPerM <= 0f) return _iconScale;

            if (e.Kind == "bomb")
            {
                float m = e.Mass > 0 ? 1.3f * (float)Math.Pow(e.Mass, 1.0 / 3.0) : CraterDefaultM;       // 87 kg -> environ 6 m
                float px = Math.Max(CraterMinPx * _iconMul, m * _pxPerM);
                return Math.Min(px, 14f * _iconScale) / 14f;                                            // l'icône du cratère fait 14 unités
            }

            if (e.Kind == "air_lost") return _iconScale;        // même logique que le parachute : taille automatique du zoom

            if (e.Kind == "ground_kill" || e.Kind == "ship_kill" || e.Kind == "static_kill"
                || e.Kind == "scenery_kill" || e.Kind == "target_obj")
            {
                string fam = IconOf(e);
                float units = fam == "truck" ? 20f : 18f;                                               // longueur de l'icône dans son dessin
                float px = Math.Max(FamilyMinPx * _iconMul, RealMeters(fam) * _pxPerM);
                return Math.Min(px, units * _iconScale) / units;
            }
            return _iconScale;
        }

        // Tueur au sol : tout son groupe (petits carrés), le tueur lui-même en gros, et un trait pointillé vers l'avion touché
        private void DrawGroundKillers(Graphics g)
        {
            if (_gndKillers.Count == 0) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float s = Math.Max(1f, _iconScale);

            foreach (Map_Event ev in _gndKillers)
            {
                if (!TimeOk(ev)) continue;
                Color col = SideColor(ev.KillerSide);
                PointF k = _view.ToScreen(ev.KX, ev.KY);
                if (float.IsNaN(k.X) || Math.Abs(k.X) > 1e5f || Math.Abs(k.Y) > 1e5f) continue;

                if (ev.HasPos)
                {
                    PointF v = _view.ToScreen(ev.X, ev.Y);
                    // Cause du kill : trait ROUGE épais en pointillés (sur un liseré sombre pour qu'il se voie sur tous les fonds)
                    if (Math.Abs(v.X) < 1e5f && Math.Abs(v.Y) < 1e5f)
                    {
                        using (var dark = new Pen(Color.FromArgb(150, 0, 0, 0), 6f))
                            g.DrawLine(dark, k, v);
                        using (var pen = new Pen(Color.FromArgb(245, 255, 40, 30), 3.6f) { DashStyle = DashStyle.Custom, DashPattern = new float[] { 2.2f, 1.6f } })
                            g.DrawLine(pen, k, v);
                    }
                }

                GroundGroup gg;
                if (_groundGroups.TryGetValue(ev.KillerGroup, out gg))
                    foreach (GroundMember m in gg.Units)
                    {
                        if (m.Name == ev.Killer) continue;
                        PointF q = _view.ToScreen(m.X, m.Y);
                        float h = 3.2f * s;
                        using (var br = new SolidBrush(Color.FromArgb(170, col)))
                            g.FillRectangle(br, q.X - h, q.Y - h, 2 * h, 2 * h);
                        g.DrawRectangle(Pens.Black, q.X - h, q.Y - h, 2 * h, 2 * h);
                    }

                float r = 6f * s;
                using (var gold = new Pen(Color.Gold, 2.4f))
                    g.DrawEllipse(gold, k.X - r * 1.7f, k.Y - r * 1.7f, r * 3.4f, r * 3.4f);
                using (var br = new SolidBrush(col))
                    g.FillEllipse(br, k.X - r, k.Y - r, 2 * r, 2 * r);
                g.DrawEllipse(Pens.Black, k.X - r, k.Y - r, 2 * r, 2 * r);
                using (var white = new Pen(Color.White, 1.6f))
                {
                    g.DrawLine(white, k.X - r * 0.6f, k.Y, k.X + r * 0.6f, k.Y);
                    g.DrawLine(white, k.X, k.Y - r * 0.6f, k.X, k.Y + r * 0.6f);
                }
                string label = ev.KillerType != "" ? ev.KillerType : ev.Killer;
                if (_view.ShowLabels)
                {
                    g.DrawString(label, _fontBold, Brushes.Black, k.X + r * 1.8f + 1f, k.Y - 7f);
                    using (var tb = new SolidBrush(col)) g.DrawString(label, _fontBold, tb, k.X + r * 1.8f, k.Y - 8f);
                }

                var info = new Map_Event { Id = -(2000 + (ev.Killer.GetHashCode() & 0xFFFFF)), Kind = "killer_gnd", Name = ev.Killer, Type = ev.KillerType, Side = ev.KillerSide, Target = ev.KillerGroup, HasPos = true, X = ev.KX, Y = ev.KY, Info = ev.Name };
                _hits.Add(new Hit { X = k.X, Y = k.Y, R = r * 1.7f, Ev = info });
            }
            g.SmoothingMode = old;
        }

        // Icône hors du vol mis en avant : dessinée dans une image réutilisée, puis recopiée à 28 % d'opacité
        private void DrawGhost(Graphics g, Map_Event e, float x0, float y0)
        {
            int size = (int)Math.Ceiling(36f * _iconScale) + 8;
            if (_ghost == null || _ghost.Width != size)
            {
                if (_ghost != null) _ghost.Dispose();
                _ghost = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            }
            if (_ghostAttr == null)
            {
                var m = new ColorMatrix();
                m.Matrix33 = 0.28f;
                _ghostAttr = new ImageAttributes();
                _ghostAttr.SetColorMatrix(m, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
            }

            using (Graphics gg = Graphics.FromImage(_ghost))
            {
                gg.Clear(Color.Transparent);
                gg.SmoothingMode = SmoothingMode.AntiAlias;
                int alpha;
                Color c = EventColor(e, out alpha);
                gg.TranslateTransform(size / 2f, size / 2f);
                gg.ScaleTransform(_iconScale, _iconScale);
                DrawEventIcon(gg, e, c, alpha);
            }

            var dest = new Rectangle((int)Math.Round(x0 - size / 2f), (int)Math.Round(y0 - size / 2f), size, size);
            g.DrawImage(_ghost, dest, 0, 0, size, size, GraphicsUnit.Pixel, _ghostAttr);
        }

        private void DrawEvent(Graphics g, Map_Event e, float x0, float y0)
        {
            float keepScale = _iconScale;
            _iconScale = ScaleOf(e);              // taille propre à cet événement (camion, cratère) ; remise en place à la fin
            try { DrawEventAt(g, e, x0, y0); }
            finally { _iconScale = keepScale; }
        }

        private void DrawEventAt(Graphics g, Map_Event e, float x0, float y0)
        {
            if (_focusNow != "" && FocusRank(e) == 0)
            {
                if (_view.IsMoving)         // pendant un zoom : un simple point pâle (l'image pâle de l'icône est refaite à chaque icône)
                {
                    int ga;
                    Color gc = EventColor(e, out ga);
                    using (var gb = new SolidBrush(Color.FromArgb(80, gc))) g.FillEllipse(gb, x0 - 5f, y0 - 5f, 10f, 10f);
                    return;
                }
                DrawGhost(g, e, x0, y0);
                return;
            }

            int alpha;
            Color c = EventColor(e, out alpha);

            // Les icônes sont dessinées autour de (0,0) à la taille d'origine, puis agrandies par _iconScale
            GraphicsState st = g.Save();
            g.TranslateTransform(x0, y0);
            g.ScaleTransform(_iconScale, _iconScale);
            try { DrawEventIcon(g, e, c, alpha); }
            finally { g.Restore(st); }
        }

        // Couleur des cratères de bombes : false = rouge cramoisi (centre noir), true = rouge pur. Une seule ligne à changer pour comparer.
        private static readonly bool CraterPureRed = false;

        // Regroupement des icônes proches (cratères, décors détruits, éléments de cibles) dans une pastille avec un nombre :
        // false = aucun regroupement, chaque icône à sa place ; true = l'ancien affichage regroupé. Une seule ligne à changer.
        private static readonly bool GroupIcons = false;

        // Marque "détruit" bien visible, partie 1 : disque orange-rouge derrière l'icône (dessiné AVANT l'icône)
        private static void DrawDestroyedHalo(Graphics g, float r, int alpha)
        {
            using (var glow = new SolidBrush(Color.FromArgb(alpha * 200 / 255, 255, 80, 10)))
                g.FillEllipse(glow, -r, -r, 2 * r, 2 * r);
            using (var rim = new Pen(Color.FromArgb(alpha, 130, 0, 0), 1.8f))
                g.DrawEllipse(rim, -r, -r, 2 * r, 2 * r);
        }

        // Marque "détruit" bien visible, partie 2 : grosse croix blanche cernée de noir, par-dessus l'icône (dessinée APRÈS l'icône)
        private static void DrawDestroyedCross(Graphics g, float r, int alpha)
        {
            using (var black = new Pen(Color.FromArgb(alpha, 0, 0, 0), 4.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(black, -r, -r, r, r);
                g.DrawLine(black, -r, r, r, -r);
            }
            using (var white = new Pen(Color.FromArgb(alpha, 255, 255, 255), 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                g.DrawLine(white, -r, -r, r, r);
                g.DrawLine(white, -r, r, r, -r);
            }
        }
    }
}
