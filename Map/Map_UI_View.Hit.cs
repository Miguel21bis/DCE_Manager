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
    // Partie de Map_UI_View (voir Map_UI_View.cs) : ce qui est sous la souris : base, waypoint, vol, tronçon
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  Souris et clavier
        // ------------------------------------------------------------------

        // Base la plus proche du point écran (rayon 14 px), sinon null
        private Map_Base HitTest(Point p)
        {
            Map_Base best = null;
            float bestD = 14f * 14f;
            foreach (Map_Base b in _bases)
            {
                PointF s = ToScreen(b.X, b.Y);
                float dx = s.X - p.X, dy = s.Y - p.Y;
                float d = dx * dx + dy * dy;

                // La silhouette (2 squadrons ou plus) compte aussi : un clic dessus choisit la base
                if (ShowSilhouettes && b.Squads >= 2)
                {
                    float half = SilhouetteHalf(b.Aircraft);
                    float sx = s.X - 6f - 8f - half;
                    if (Math.Abs(p.X - sx) <= half + 2 && Math.Abs(p.Y - s.Y) <= half + 2)
                        d = Math.Min(d, 1f);
                }

                if (d <= bestD) { bestD = d; best = b; }
            }
            return best;
        }

        private static float DistToSegment(PointF p, PointF a, PointF b)
        {
            float dx = b.X - a.X, dy = b.Y - a.Y;
            float len2 = dx * dx + dy * dy;
            float t = len2 < 0.0001f ? 0f : ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2;
            t = Math.Max(0f, Math.Min(1f, t));
            float cx = a.X + t * dx - p.X, cy = a.Y + t * dy - p.Y;
            return (float)Math.Sqrt(cx * cx + cy * cy);
        }

        // Noms des vols dont un tronçon passe à moins de 6 px du clic, celui du dessus en premier
        // Marqueur de waypoint sous la souris (9 px). Un marqueur de terrain n'est pris que si son vol est déjà sélectionné
        // (sinon on ne pourrait plus cliquer sur la base qui est dessous). Calcul fait au clic seulement, pas au déplacement.
        // Rayon d'un marqueur de waypoint à l'écran : taille minimale en pixels, ou taille réelle (d.Radius en mètres) quand elle est plus grande
        private float MarkerPx(Map_Drawing d)
        {
            float r = d.Thickness > 0 ? 6.5f : 5.5f;
            if (d.Radius > 0) r = Math.Max(r, Math.Min(150f, (float)(d.Radius * _scale)));
            return r;
        }

        private Map_Drawing HitWaypoint(Point p)
        {
            List<Map_Drawing> list;
            if (!_shownGroups.Contains("plans") || !_drawingGroups.TryGetValue("plans", out list))
                return null;

            Map_Drawing best = null;
            float bestDist = float.MaxValue;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                Map_Drawing d = list[i];
                if (d.Kind != "Marker" || d.Points.Count == 0) continue;
                bool mine = _selSet.Contains(d.Name);
                if (d.Text == "airfield" && !mine) continue;

                PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                if (!Finite(q)) continue;
                float dx = q.X - p.X, dy = q.Y - p.Y;
                float dist = (float)Math.Sqrt(dx * dx + dy * dy) - (mine ? 3f : 0f);
                if (dist < Math.Max(9f, MarkerPx(d)) && dist < bestDist) { bestDist = dist; best = d; }
            }
            return best;
        }

        // Vols sous le clic : un tronçon, un cercle / hippodrome d'attente (orbite) ou un waypoint du vol à moins de 6 px.
        // Ordre = ce qu'on VOIT : les vols sélectionnés d'abord (ils sont dessinés par-dessus), puis du dessus au dessous.
        // Les cercles de menace, zones et autres dessins ne gênent jamais : ils ne sont pas testés.
        private List<string> HitFlights(Point p)
        {
            var found = new List<string>();
            List<Map_Drawing> list;
            if (!_shownGroups.Contains("plans") || !_drawingGroups.TryGetValue("plans", out list))
                return found;

            for (int i = list.Count - 1; i >= 0; i--)
            {
                Map_Drawing d = list[i];
                if (d.Name == "" || d.Points.Count == 0 || found.Contains(d.Name)) continue;

                bool hit = false;
                if (d.Kind == "Line" || d.Kind == "Polygon")
                    hit = HitOutline(d, p, d.Kind == "Line" ? 6f : 5f);
                else if (d.Kind == "Marker" && d.Text != "airfield")      // un terrain reste cliquable comme base : pas de vol choisi par lui
                {
                    PointF q = ToScreen(d.Points[0][0], d.Points[0][1]);
                    if (Finite(q))
                    {
                        float dx = q.X - p.X, dy = q.Y - p.Y;
                        hit = Math.Sqrt(dx * dx + dy * dy) <= Math.Max(9f, Math.Min(MarkerPx(d), 14f));
                    }
                }
                if (hit) found.Add(d.Name);
            }
            return found.Where(n => _selSet.Contains(n)).Concat(found.Where(n => !_selSet.Contains(n))).ToList();
        }

        // Le clic est-il à moins de tol pixels du contour (suite de segments, refermé si la forme l'est) ?
        private bool HitOutline(Map_Drawing d, Point p, float tol)
        {
            int n = d.Points.Count;
            if (n < 2) return false;
            PointF prev = ToScreen(d.Points[0][0], d.Points[0][1]);
            PointF first = prev;
            for (int i = 1; i <= n; i++)
            {
                PointF cur;
                if (i < n) cur = ToScreen(d.Points[i][0], d.Points[i][1]);
                else if (d.Closed) cur = first;
                else break;

                if (Finite(prev) && Finite(cur) && DistToSegment(p, prev, cur) <= tol) return true;
                prev = cur;
            }
            return false;
        }

        // CTRL + clic : le vol sous la souris entre dans la sélection, ou en sort
        private void ToggleFlightAt(Point p)
        {
            List<string> names = HitFlights(p);
            if (names.Count == 0) return;

            string n = names[0];
            if (!_selSet.Remove(n)) _selSet.Add(n);
            _selectedFlight = _selSet.Contains(n) ? n : (_selSet.Count > 0 ? _selSet.Last() : "");
            Invalidate();
            FlightsSelected?.Invoke(_selSet.ToList());
        }

        // Nom affiché au survol d'un élément éclaté (donné par la fenêtre : titre, joueur / package) ; sinon le nom du groupe
        public Func<string, string> FlightLabel;

        // Nom d'un waypoint (vol, numéro) pour le survol des éléments éclatés ; donné par la fenêtre
        public Func<string, int, string> WaypointLabel;

    }
}
