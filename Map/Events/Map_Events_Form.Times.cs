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
    // Carte des événements du debrief : heures des événements : destructions sans heure, éléments de cibles détruits, pilotes en attente
    internal partial class Map_Events_Form
    {
        // Un élément de la target list qui figure aussi parmi les détruits (même nom, ou même place à 10 m près) est détruit pendant CETTE mission :
        // on note l'heure de sa destruction (DeadAt). Avec le curseur de temps, il reste intact avant cette heure ; ensuite (et sans curseur) seule l'icône "détruit" reste.
        // (le fichier de debriefing peut le classer "encore debout" alors que le journal de mission l'a bien vu mourir)
        // log = true : chaque élément de cible de package est écrit dans le journal (comment il a été reconnu détruit, ou la destruction la plus proche)
        private void MarkDestroyedTargetObjects(bool log)
        {
            var byName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var dead = new List<Map_Event>();
            foreach (Map_Event e in _all)
            {
                if (e.Kind != "static_kill" && e.Kind != "ground_kill" && e.Kind != "scenery_kill" && e.Kind != "ship_kill") continue;
                AddDeadName(byName, e.Name, e.T);
                AddDeadName(byName, e.Element, e.T);
                if (e.HasPos) dead.Add(e);
            }
            var bombs = log ? _all.Where(b => b.Group == "bomb" && b.HasPos).ToList() : null;
            if (log) TLog("--- Destroyed or not (" + byName.Count + " destroyed names, " + dead.Count + " destructions with a position, " + bombs.Count + " bomb impacts)");

            foreach (Map_Event te in _targetObjs)
            {
                double t;
                string how = "";
                if (te.Name != "" && byName.TryGetValue(te.Name, out t)) { te.DeadAt = t; how = "same name"; }
                else
                {
                    double best = double.MaxValue;
                    Map_Event bestEv = null;
                    foreach (Map_Event d in dead)
                    {
                        double dx = d.X - te.X, dy = d.Y - te.Y, dd = dx * dx + dy * dy;
                        if (dd <= 100.0 && (te.DeadAt < 0 || d.T < te.DeadAt)) te.DeadAt = d.T;      // même place à 10 m près (décor détruit souvent sans nom)
                        if (dd < best) { best = dd; bestEv = d; }
                    }
                    if (te.DeadAt >= 0) how = "same place (10 m)";
                    else if (bestEv != null) how = "intact - nearest destruction " + Math.Sqrt(best).ToString("0", CultureInfo.InvariantCulture) + " m (" + bestEv.Kind + " " + DisplayName(bestEv) + " " + FmtT(bestEv.T) + ")";
                    else how = "intact - no destruction with a position in the file";
                }

                if (log && te.PkgFlights != null)
                {
                    string nb = "";
                    if (bombs.Count > 0)
                    {
                        double bd = bombs.Min(b => (b.X - te.X) * (b.X - te.X) + (b.Y - te.Y) * (b.Y - te.Y));
                        nb = "   nearest bomb " + Math.Sqrt(bd).ToString("0", CultureInfo.InvariantCulture) + " m";
                    }
                    TLog("  " + te.Name + " [" + te.Target + "] T=" + FmtT(te.T) + " DeadAt=" + (te.DeadAt >= 0 ? FmtT(te.DeadAt) : "-") + "  -> " + how + nb);
                }
            }
        }

        // Destructions sans heure dans le fichier debrief (décors de la carte : t = 0, et souvent sans nom) : sans ça, elles et les éléments
        // de cible qu'elles détruisent seraient "détruits" dès le début du replay. Leur heure devient celle de la première bombe tombée
        // à 150 m au plus, sinon celle de la bombe la plus proche à 500 m au plus. Sans bombe proche, l'heure reste inconnue (0).
        // A FAIRE plus tard : demander à l'agent scriptsMod d'écrire dans DebriefEvents l'heure (et le nom) des décors détruits.
        private void EstimateKillTimes()
        {
            var bombs = _all.Where(b => b.Group == "bomb" && b.HasPos && b.T > 0).ToList();
            int noTime = _all.Count(e => e.T <= 0 && (e.Kind == "scenery_kill" || e.Kind == "static_kill" || e.Kind == "ground_kill" || e.Kind == "ship_kill"));
            TLog("--- Kill times: " + noTime + " destructions with no time (t = 0), " + bombs.Count + " bomb impacts with a time");
            if (bombs.Count == 0) return;

            bool changed = false;
            int done = 0, logged = 0;
            foreach (Map_Event e in _all)
            {
                if (e.T > 0 || !e.HasPos) continue;
                if (e.Kind != "scenery_kill" && e.Kind != "static_kill" && e.Kind != "ground_kill" && e.Kind != "ship_kill") continue;

                double first = -1, nearT = -1, nearD = 500.0 * 500.0;
                foreach (Map_Event b in bombs)
                {
                    double dx = b.X - e.X, dy = b.Y - e.Y, d = dx * dx + dy * dy;
                    if (d <= 150.0 * 150.0 && (first < 0 || b.T < first)) first = b.T;
                    if (d < nearD) { nearD = d; nearT = b.T; }
                }
                double t = first > 0 ? first : nearT;
                if (t > 0) { e.T = t; e.TimeGuess = true; changed = true; done++; }
                if (logged < 60)
                {
                    TLog("  " + e.Kind + " " + DisplayName(e) + " (x " + e.X.ToString("0", CultureInfo.InvariantCulture) + ", y " + e.Y.ToString("0", CultureInfo.InvariantCulture) + ") -> "
                        + (t > 0 ? FmtT(t) + (first > 0 ? " (first bomb within 150 m)" : " (nearest bomb, " + Math.Sqrt(nearD).ToString("0", CultureInfo.InvariantCulture) + " m)") : "no bomb within 500 m: time stays 0"));
                    logged++;
                }
            }
            TLog("  " + done + " times estimated" + (logged >= 60 ? " (only the first 60 are listed)" : ""));

            if (changed)
                _all.Sort((a, b) => { int c = a.T.CompareTo(b.T); return c != 0 ? c : a.Id.CompareTo(b.Id); });
        }

        private static void AddDeadName(Dictionary<string, double> names, string name, double t)
        {
            if (string.IsNullOrEmpty(name)) return;
            double old;
            if (!names.TryGetValue(name, out old) || t < old) names[name] = t;
        }

        // Un élément intact n'apparaît qu'à l'heure de la première bombe tombée près de lui (distance : celle de l'impact le plus proche, au moins 500 m)
        // Appelée une fois, juste après la lecture du fichier : règle aussi l'heure des pilotes en attente de secours (voir SetSarPilotTimes)
        private void SetTargetObjectTimes()
        {
            var bombs = _all.Where(b => b.Group == "bomb" && b.HasPos).ToList();
            foreach (Map_Event te in _targetObjs)
            {
                double d;
                if (!double.TryParse(te.Info, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) d = 0;
                double r = Math.Max(500.0, d), r2 = r * r, first = double.MaxValue;
                foreach (Map_Event b in bombs)
                {
                    double dx = b.X - te.X, dy = b.Y - te.Y;
                    if (dx * dx + dy * dy <= r2 && b.T < first) first = b.T;
                }
                te.T = first == double.MaxValue ? 0 : first;
            }

            SetSarPilotTimes();
        }

        // Pilote en attente de secours (pilot_sar) de CETTE mission : le fichier debrief ne donne pas son heure (T = 0),
        // il apparaissait donc dès le début du replay. Son heure devient celle de l'éjection de son avion,
        // sinon celle de la perte de l'avion, sinon la fin de la mission (il attendait forcément à la fin).
        // Pilotes des missions précédentes : T = 0 gardé (ils étaient déjà au sol au début de la mission).
        // Une heure déjà donnée par le fichier (T > 0) est gardée telle quelle.
        // A FAIRE plus tard : demander au bon agent (DCE_InGame / scriptsMod) d'écrire l'heure de création du soldat SAR, et la lire ici en priorité.
        private void SetSarPilotTimes()
        {
            double last = 0;
            foreach (Map_Event e in _all)
                if (e.T > last) last = e.T;

            bool changed = false;
            foreach (Map_Event p in _all)
            {
                if (p.Kind != "pilot_sar" || !p.Current || p.T > 0) continue;

                double t = -1;
                if (p.Unit != "")
                {
                    // 1) l'éjection de son avion
                    foreach (Map_Event e in _all)
                        if (e.Kind == "eject" && e.Name == p.Unit && (t < 0 || e.T < t)) t = e.T;

                    // 2) sinon la perte de son avion
                    if (t < 0)
                        foreach (Map_Event e in _all)
                            if (e.Kind == "air_lost" && e.Name == p.Unit && (t < 0 || e.T < t)) t = e.T;
                }

                // 3) sinon la fin de la mission
                p.T = t >= 0 ? t : last;
                changed = true;
            }

            // Les heures ont changé : la liste reste triée par heure (colonne Time de droite)
            if (changed)
                _all.Sort((a, b) => { int c = a.T.CompareTo(b.T); return c != 0 ? c : a.Id.CompareTo(b.Id); });
        }
    }
}
