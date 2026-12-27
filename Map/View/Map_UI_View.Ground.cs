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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : éléments au sol (unités, groupes) : icônes et clic
    internal partial class Map_UI_View
    {
        // Éléments au sol (véhicules, statiques, navires) : dessinés d'un coup, seulement ceux de l'écran
        private List<Map_GroundUnit> _ground = new List<Map_GroundUnit>();
        private List<Map_GroundGroup> _groundGroups = new List<Map_GroundGroup>();
        private bool _gBlue, _gRed, _gNames;
        private Map_GroundUnit _selGround;
        public event Action<Map_GroundUnit> GroundClicked;
        public event Action GroundDismissed;        // clic gauche qui ne touche aucun élément au sol (la fenêtre de ses propriétés se ferme)
        private readonly SolidBrush _gBlueBrush = new SolidBrush(Color.FromArgb(70, 150, 255));
        private readonly SolidBrush _gRedBrush = new SolidBrush(Color.FromArgb(240, 70, 70));
        private readonly Pen _gBluePen = new Pen(Color.FromArgb(70, 150, 255), 1.6f);
        private readonly Pen _gRedPen = new Pen(Color.FromArgb(240, 70, 70), 1.6f);
        private readonly Pen _gPen = new Pen(Color.FromArgb(170, 0, 0, 0), 1f);
        private readonly SolidBrush _gBlueText = new SolidBrush(Color.FromArgb(180, 212, 255));
        private readonly SolidBrush _gRedText = new SolidBrush(Color.FromArgb(255, 180, 170));
        private readonly Font[] _fontsGround = { new Font("Segoe UI", 9f), new Font("Segoe UI", 10.5f), new Font("Segoe UI", 12f), new Font("Segoe UI", 14f) };   // la police grandit avec le zoom

        // Pilotes éjectés à récupérer : une zone de recherche + une icône posée au hasard dedans (jamais la vraie position).
        // Pas de bouton : ceux du camp du joueur sont toujours visibles (hors CampaignMaker, l'autre camp est filtré au chargement de la mission).
        // CampaignMaker : un camp est montré seulement si ses vols sont cochés (cases Blue flights / Red flights), voir SetPilotsShown.
        private List<Map_SarPilot> _pilots = new List<Map_SarPilot>();
        private bool _pilotBlue = true, _pilotRed = true;

        public void SetPilots(List<Map_SarPilot> pilots)
        {
            _pilots = pilots ?? new List<Map_SarPilot>();
            Invalidate();
        }

        // blue / red = camps dont les pilotes sont montrés
        public void SetPilotsShown(bool blue, bool red)
        {
            _pilotBlue = blue; _pilotRed = red;
            Invalidate();
        }

        public void SetGround(List<Map_GroundUnit> units, List<Map_GroundGroup> groups)
        {
            _ground = units ?? new List<Map_GroundUnit>();
            _groundGroups = groups ?? new List<Map_GroundGroup>();
            _carrierHdg.Clear();
            _selGround = null;
            Invalidate();
        }

        // blue / red = camps affichés ; names = noms de groupes
        public void SetGroundShown(bool blue, bool red, bool names)
        {
            _gBlue = blue; _gRed = red; _gNames = names;
            if (_selGround != null && (_selGround.Red ? !red : !blue)) _selGround = null;
            Invalidate();
        }

        // Demi-taille d'une icône : sa taille minimale en pixels, ou sa taille réelle (en mètres, selon le zoom) si elle est plus grande
        private float GroundIconHalf(Map_GroundUnit u, float minHalf)
        {
            if (u.HalfM <= 0) return minHalf;
            return Math.Max(minHalf, Math.Min(400f, u.HalfM * _scale));
        }

        private float GroundHalf()
        {
            return _scale > 0.08f ? 6f : (_scale > 0.02f ? 4.5f : (_scale > 0.006f ? 3.5f : 2.5f));
        }

        // Une icône par famille : voir Map_GroundUnit.Kind
        private void DrawGroundIcon(Graphics g, char kind, float sx, float sy, float h, bool red)
        {
            SolidBrush b = red ? _gRedBrush : _gBlueBrush;
            Pen pen = red ? _gRedPen : _gBluePen;
            switch (kind)
            {
                case 'a':   // blindé : rectangle couché
                    g.FillRectangle(b, sx - h * 1.4f, sy - h * 0.8f, h * 2.8f, h * 1.6f);
                    g.DrawRectangle(_gPen, sx - h * 1.4f, sy - h * 0.8f, h * 2.8f, h * 1.6f);
                    break;
                case 'm':   // défense sol-air : triangle pointe en haut
                    g.FillPolygon(b, new[] { new PointF(sx, sy - h * 1.2f), new PointF(sx + h * 1.1f, sy + h * 0.9f), new PointF(sx - h * 1.1f, sy + h * 0.9f) });
                    break;
                case 'r':   // radar : cercle creux avec un point
                    g.DrawEllipse(pen, sx - h, sy - h, 2 * h, 2 * h);
                    g.FillRectangle(b, sx - 1, sy - 1, 2, 2);
                    break;
                case 'g':   // artillerie : rond avec un tube
                    g.FillEllipse(b, sx - h * 0.8f, sy - h * 0.8f, h * 1.6f, h * 1.6f);
                    g.DrawLine(pen, sx, sy, sx + h * 1.4f, sy - h * 1.4f);
                    break;
                case 'i':   // infanterie : croix
                    g.DrawLine(pen, sx - h, sy - h, sx + h, sy + h);
                    g.DrawLine(pen, sx - h, sy + h, sx + h, sy - h);
                    break;
                case 'b':   // statique : losange
                    g.FillPolygon(b, new[] { new PointF(sx, sy - h * 1.2f), new PointF(sx + h * 1.2f, sy), new PointF(sx, sy + h * 1.2f), new PointF(sx - h * 1.2f, sy) });
                    break;
                case 'p':   // avion / hélico statique : triangle pointe en bas
                    g.FillPolygon(b, new[] { new PointF(sx, sy + h * 1.2f), new PointF(sx + h * 1.1f, sy - h * 0.9f), new PointF(sx - h * 1.1f, sy - h * 0.9f) });
                    break;
                case 'f':   // FARP : carré creux
                    g.DrawRectangle(pen, sx - h, sy - h, 2 * h, 2 * h);
                    break;
                case 'n':   // navire : coque pointue (vers la droite)
                    g.FillPolygon(b, new[] { new PointF(sx - h * 1.6f, sy - h * 0.7f), new PointF(sx + h * 0.8f, sy - h * 0.7f), new PointF(sx + h * 1.7f, sy),
                                             new PointF(sx + h * 0.8f, sy + h * 0.7f), new PointF(sx - h * 1.6f, sy + h * 0.7f) });
                    break;
                case 'k':   // porte-avions : grand rectangle avec une piste
                    g.FillRectangle(b, sx - h * 2.4f, sy - h * 0.9f, h * 4.8f, h * 1.8f);
                    g.DrawRectangle(_gPen, sx - h * 2.4f, sy - h * 0.9f, h * 4.8f, h * 1.8f);
                    g.DrawLine(Pens.White, sx - h * 1.8f, sy, sx + h * 1.8f, sy);
                    break;
                default:    // véhicule : carré
                    g.FillRectangle(b, sx - h, sy - h, 2 * h, 2 * h);
                    if (h >= 3f) g.DrawRectangle(_gPen, sx - h, sy - h, 2 * h, 2 * h);
                    break;
            }
        }

        // Pilotes éjectés : cercle de la zone de recherche (couleur du camp), puis le pilote (bonhomme les bras en l'air) posé dedans.
        // Taille de l'icône fixe en pixels : on la repère de loin comme de près.
        private void DrawPilots(Graphics g)
        {
            if (_pilots.Count == 0) return;

            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (Map_SarPilot p in _pilots)
            {
                if (p.Red ? !_pilotRed : !_pilotBlue) continue;         // camp masqué (case Red / Blue flights décochée)
                var c = new PointF(_ox + (float)p.CY * _scale, _oy - (float)p.CX * _scale);
                float rr = (float)p.R * _scale;
                if (!Finite(c) || float.IsNaN(rr) || float.IsInfinity(rr)) continue;
                if (c.X + rr < -20 || c.Y + rr < -20 || c.X - rr > Width + 20 || c.Y - rr > Height + 20) continue;     // zone entièrement hors de l'écran

                if (rr >= 3f && p.Zone != null) DrawBigCircle(g, c, rr, p.Zone);

                float ix = _ox + (float)p.IY * _scale, iy = _oy - (float)p.IX * _scale;
                DrawPilotSymbol(g, ix, iy, p.Red);

                if (_showLabels && rr >= 25f)
                {
                    float halfW = (PilotIconStyle >= 0 ? PilotIconSize : PilotIconStep * Map_PilotIcons.Count) / 2f;
                    g.DrawString("Pilot " + p.Label, _fontsGround[0], p.Red ? _gRedText : _gBlueText, ix + halfW + 4, iy - 8);
                }
            }
            g.SmoothingMode = old;
        }

        // Icône du pilote (voir Map_PilotIcons). A MODIFIER ICI :
        //  PilotIconStyle : -1 = TEST, les quatre icônes côte à côte ; 0 = médaillon + buste, 1 = pilote debout, 2 = pilote qui court, 3 = parachute en médaillon
        //  PilotIconSize  : taille à l'écran en pixels (plus grande dimension), fixe quel que soit le zoom
        //  PilotIconStep  : écart entre deux icônes en mode test
        internal static int PilotIconStyle = 1;
        private static float PilotIconSize = 38f, PilotIconStep = 46f;

        private static void DrawPilotSymbol(Graphics g, float sx, float sy, bool red)
        {
            Color col = red ? Color.FromArgb(240, 70, 70) : Color.FromArgb(70, 150, 255);
            if (PilotIconStyle >= 0)
            {
                Map_PilotIcons.Draw(g, PilotIconStyle % Map_PilotIcons.Count, sx, sy, PilotIconSize, col);
                return;
            }
            for (int i = 0; i < Map_PilotIcons.Count; i++)
                Map_PilotIcons.Draw(g, i, sx + (i - (Map_PilotIcons.Count - 1) / 2f) * PilotIconStep, sy, PilotIconSize, col);
        }

        private void DrawGround(Graphics g)
        {
            DrawPilots(g);          // zones de recherche des pilotes : sous les icônes du sol, et même si le bouton des éléments au sol est décoché

            bool showBlue = _gBlue, showRed = _gRed;
            if ((!showBlue && !showRed) || _ground.Count == 0) return;

            int w = Width, h = Height;
            float half = GroundHalf();
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.None;               // petites icônes : inutile de lisser, bien plus rapide

            float lastX = -999, lastY = -999;
            foreach (Map_GroundUnit u in _ground)
            {
                if (u.Red ? !showRed : !showBlue) continue;
                float sx = _ox + (float)u.Y * _scale, sy = _oy - (float)u.X * _scale;
                float hu = GroundIconHalf(u, half);         // taille minimale, ou taille réelle quand elle est plus grande
                float margin = Math.Max(20f, hu * 5f);
                if (sx < -margin || sy < -margin || sx > w + margin || sy > h + margin) continue;
                if (Math.Abs(sx - lastX) < 1f && Math.Abs(sy - lastY) < 1f) continue;      // même pixel que le précédent
                lastX = sx; lastY = sy;

                // Navire / porte-avions à sa taille réelle : tourné dans le sens de son cap
                if ((u.Kind == 'n' || u.Kind == 'k') && hu > half * 1.5f && !double.IsNaN(u.Heading))
                {
                    float deg = (float)(Math.Atan2(-Math.Cos(u.Heading), Math.Sin(u.Heading)) * 180.0 / Math.PI);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TranslateTransform(sx, sy);
                    g.RotateTransform(deg);
                    DrawGroundIcon(g, u.Kind, 0, 0, hu, u.Red);
                    g.ResetTransform();
                    g.SmoothingMode = SmoothingMode.None;
                }
                else
                    DrawGroundIcon(g, u.Kind, sx, sy, hu, u.Red);
            }

            // Unité choisie : cercle doré
            if (_selGround != null)
            {
                float sx = _ox + (float)_selGround.Y * _scale, sy = _oy - (float)_selGround.X * _scale;
                float rh = Math.Max(half, GroundIconHalf(_selGround, half) * 2.5f);      // les icônes longues (navires) ont besoin d'un anneau plus grand
                using (var ring = new Pen(Color.Gold, 2.5f))
                    g.DrawEllipse(ring, sx - rh - 6, sy - rh - 6, 2 * rh + 12, 2 * rh + 12);
            }
            g.SmoothingMode = old;

            // Noms de groupes : seulement assez zoomé, police plus grande quand on zoome, max 200, pas deux noms l'un sur l'autre
            if (_gNames && _showLabels && _scale >= 0.004f)
            {
                int fi = _scale > 0.08f ? 3 : (_scale > 0.03f ? 2 : (_scale > 0.01f ? 1 : 0));
                Font font = _fontsGround[fi];
                float cellW = 10f * font.Size, cellH = 1.9f * font.Size;
                var used = new HashSet<long>();
                int count = 0;
                foreach (Map_GroundGroup gr in _groundGroups)
                {
                    if (gr.Red ? !showRed : !showBlue) continue;
                    float sx = _ox + (float)gr.Y * _scale, sy = _oy - (float)gr.X * _scale;
                    if (sx < -80 || sy < -20 || sx > w + 80 || sy > h + 20) continue;
                    long cell = ((long)Math.Floor(sx / cellW) << 32) + (long)Math.Floor(sy / cellH);
                    if (!used.Add(cell)) continue;
                    g.DrawString(gr.Name, font, gr.Red ? _gRedText : _gBlueText, sx + half + 3, sy - font.Size);
                    if (++count >= 200) break;
                }
            }
        }

        // Clic : l'unité sol affichée la plus proche (à 8 pixels maximum). Seulement au clic, jamais au survol.
        private Map_GroundUnit HitGround(Point p)
        {
            if ((!_gBlue && !_gRed) || _ground.Count == 0) return null;
            Map_GroundUnit best = null;
            float bestD = 64f;
            foreach (Map_GroundUnit u in _ground)
            {
                if (u.Red ? !_gRed : !_gBlue) continue;
                float dx = _ox + (float)u.Y * _scale - p.X, dy = _oy - (float)u.X * _scale - p.Y;
                float d = dx * dx + dy * dy;
                if (d < bestD) { bestD = d; best = u; }
            }
            return best;
        }

    }
}
