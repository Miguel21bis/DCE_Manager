using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;

namespace DCE_Manager
{
    // Partie de Map_UI_Form (voir Map_UI_Form.cs) : déplacement groupé de waypoints (carte de mission) et Ctrl+Z des déplacements.
    //  La carte (Map_UI_View.Group.cs) dit quels waypoints bougent et de combien. Ici chaque waypoint est déplacé dans son vol,
    //  comme un déplacement simple (heures gardées, vitesses recalculées). Rien n'est écrit avant "Save modification".
    //  Ctrl+Z : les 5 derniers déplacements (groupés ou d'un seul waypoint), du plus récent au plus ancien.
    //  Les suppressions de vols (Map_UI_Form.Units.cs) et les déplacements se défont dans l'ordre où ils ont été faits.
    internal partial class Map_UI_Form
    {
        // Un waypoint déplacé : son vol, le waypoint lui-même (pas son numéro : un ajout / une suppression le décale), position avant / après
        private class GrpMove
        {
            public string Flight = "";
            public Map_Waypoint Wp;
            public double X0, Y0, X1, Y1;
        }

        // Un déplacement (groupé ou non) gardé pour Ctrl+Z
        private class GrpStep
        {
            public List<GrpMove> Moves = new List<GrpMove>();
            public int RemoveCount;             // nombre de suppressions de vols défaisables à ce moment (pour garder l'ordre avec elles)
        }

        private const int MaxMoveUndo = 5;
        private readonly List<GrpStep> _grpUndo = new List<GrpStep>();
        private List<GrpMove> _grpMoves;        // déplacement groupé en cours
        private GrpMove _grpSingle;             // déplacement d'un seul waypoint en cours

        // Appelé une fois, à la construction de la carte (Map_UI_Form.cs, juste après _view.PackageOf)
        private void HookGroupMove()
        {
            _view.GroupMoveStarted += GrpStarted;
            _view.GroupMoving += GrpMoving;
            _view.GroupMoveDropped += GrpDropped;
            _view.WaypointDragStarting += GrpSingleStarting;
            _view.WaypointDropped += (name, index) => GrpSingleDropped();
        }

        private Map_Flight GrpFlight(string name)
        {
            return _missionData == null ? null : _missionData.Flights.FirstOrDefault(q => q.Name == name);
        }

        // ---- Déplacement groupé ----

        private void GrpStarted(List<Map_UI_View.WpPick> picks)
        {
            _grpMoves = new List<GrpMove>();
            foreach (Map_UI_View.WpPick p in picks)
            {
                Map_Flight f = GrpFlight(p.Flight);
                if (f == null || p.Index < 0 || p.Index >= f.Waypoints.Count) continue;
                Map_Waypoint w = f.Waypoints[p.Index];
                if (w.Role == "airfield") continue;         // jamais un terrain (décollage / atterrissage)
                _grpMoves.Add(new GrpMove { Flight = f.Name, Wp = w, X0 = w.X, Y0 = w.Y, X1 = w.X, Y1 = w.Y });
            }
        }

        // dx, dy : décalage en mètres depuis le début du glissé (x = nord, y = est)
        private void GrpMoving(double dx, double dy)
        {
            if (_grpMoves == null || _grpMoves.Count == 0) return;

            var touched = new List<Map_Flight>();
            foreach (GrpMove m in _grpMoves)
            {
                Map_Flight f = GrpFlight(m.Flight);
                int i = f == null ? -1 : f.Waypoints.IndexOf(m.Wp);
                if (i < 0) continue;
                m.X1 = m.X0 + dx;
                m.Y1 = m.Y0 + dy;
                f.MoveWaypoint(i, m.X1, m.Y1);
                if (!touched.Contains(f)) touched.Add(f);
            }

            foreach (Map_Flight f in touched)
                _view.ReplaceFlightDrawings(f.Name, Map_Flights.BuildPlans(new[] { f }));
            _view.SetDragInfo(GrpDragText(touched, dx, dy));
        }

        // Petit texte près de la souris : combien, de combien, et les vols dont un tronçon devient tendu / impossible
        private string GrpDragText(List<Map_Flight> flights, double dx, double dy)
        {
            double dist = Math.Sqrt(dx * dx + dy * dy);
            double hdg = (Math.Atan2(dy, dx) * 180.0 / Math.PI + 360.0) % 360.0;      // cap vrai (0 = nord)
            string txt = _grpMoves.Count + " waypoints - " + flights.Count + " flight(s)\nmoved " + Map_Units.Dist(dist) + "  heading " + hdg.ToString("000") + "°";

            foreach (Map_Flight f in flights)
            {
                int worst = f.LegStatus.Length == 0 ? 0 : f.LegStatus.Max();
                if (worst > 0) txt += "\n" + f.Title + ": " + (worst == 2 ? "IMPOSSIBLE" : "stretched");
            }
            return txt;
        }

        private void GrpDropped()
        {
            _view.SetDragInfo("");
            if (_grpMoves == null) return;
            List<GrpMove> moves = _grpMoves.Where(m => Math.Abs(m.X1 - m.X0) > 0.01 || Math.Abs(m.Y1 - m.Y0) > 0.01).ToList();
            _grpMoves = null;
            if (moves.Count == 0) return;

            GrpPush(moves);
            GrpAfterMoves(moves, "after group move");
            _lblStatus.Text = moves.Count + " waypoints moved (not written yet). Press Save modification to write them in the mission. Ctrl+Z = undo.";
        }

        // Après un déplacement (ou son annulation) : fiche du vol affiché (ou du dernier vol touché), radars, bouton Save
        private void GrpAfterMoves(List<GrpMove> moves, string why)
        {
            Map_Flight show = null;
            int index = -1;
            var flights = new List<Map_Flight>();
            foreach (GrpMove m in moves)
            {
                Map_Flight f = GrpFlight(m.Flight);
                int i = f == null ? -1 : f.Waypoints.IndexOf(m.Wp);
                if (i < 0) continue;
                if (!flights.Contains(f)) flights.Add(f);
                if (show == null || f == _shownFlight) { show = f; index = i; }
            }

            foreach (Map_Flight f in flights)
                if (f != show) f.WriteDebug(_missionData.StartTime, why);

            if (show != null) OnWaypointDropped(show.Name, index);      // fiche, liste des waypoints, radars, bouton Save
            else UpdateSaveWpt();
        }

        // ---- Déplacement d'un seul waypoint (le glisser normal) : gardé pour Ctrl+Z ----

        private void GrpSingleStarting(string name, int index)
        {
            _grpSingle = null;
            Map_Flight f = GrpFlight(name);
            if (f == null || index < 0 || index >= f.Waypoints.Count) return;
            Map_Waypoint w = f.Waypoints[index];
            _grpSingle = new GrpMove { Flight = f.Name, Wp = w, X0 = w.X, Y0 = w.Y };
        }

        // WaypointDropped n'est envoyé que si le waypoint a vraiment bougé
        private void GrpSingleDropped()
        {
            GrpMove m = _grpSingle;
            _grpSingle = null;
            if (m == null) return;
            m.X1 = m.Wp.X;
            m.Y1 = m.Wp.Y;
            if (Math.Abs(m.X1 - m.X0) > 0.01 || Math.Abs(m.Y1 - m.Y0) > 0.01) GrpPush(new List<GrpMove> { m });
        }

        // ---- Ctrl+Z ----

        private void GrpPush(List<GrpMove> moves)
        {
            _grpUndo.Add(new GrpStep { Moves = moves, RemoveCount = _removeUndo.Count });
            if (_grpUndo.Count > MaxMoveUndo) _grpUndo.RemoveAt(0);
        }

        // Appelé par ProcessCmdKey (Map_UI_Form.Draw.cs), avant CtrlZUndoRemove. Dans une case de texte modifiable, Ctrl+Z garde son rôle normal.
        private bool CtrlZUndoMove(Keys keyData)
        {
            if (keyData != (Keys.Control | Keys.Z) || !_missionMode || _grpUndo.Count == 0 || _missionData == null) return false;

            Control ac = ActiveControl;
            while (ac is ContainerControl && ((ContainerControl)ac).ActiveControl != null) ac = ((ContainerControl)ac).ActiveControl;
            if (ac is TextBoxBase && !((TextBoxBase)ac).ReadOnly) return false;
            if (ac is ComboBox || ac is UpDownBase) return false;

            GrpStep step = _grpUndo[_grpUndo.Count - 1];
            if (step.RemoveCount < _removeUndo.Count) return false;        // un vol a été supprimé APRÈS ce déplacement : Ctrl+Z le ramène d'abord

            // Les waypoints doivent être encore là où ce déplacement les a laissés. Sinon (Save modification, Undo all moves,
            // nouvelle position tapée...) il n'y a plus rien de sûr à défaire : on vide la liste.
            foreach (GrpMove m in step.Moves)
            {
                Map_Flight f = GrpFlight(m.Flight);
                bool here = f != null && f.Waypoints.Contains(m.Wp) && Math.Abs(m.Wp.X - m.X1) < 1 && Math.Abs(m.Wp.Y - m.Y1) < 1;
                if (!here)
                {
                    _grpUndo.Clear();
                    return false;
                }
            }

            _grpUndo.RemoveAt(_grpUndo.Count - 1);
            var touched = new List<Map_Flight>();
            foreach (GrpMove m in step.Moves)
            {
                Map_Flight f = GrpFlight(m.Flight);
                f.MoveWaypoint(f.Waypoints.IndexOf(m.Wp), m.X0, m.Y0);
                if (!touched.Contains(f)) touched.Add(f);
            }
            foreach (Map_Flight f in touched)
                _view.ReplaceFlightDrawings(f.Name, Map_Flights.BuildPlans(new[] { f }));

            GrpAfterMoves(step.Moves, "after Ctrl+Z (move)");
            _lblStatus.Text = "Undo: " + step.Moves.Count + " waypoint" + (step.Moves.Count > 1 ? "s are" : " is") + " back where " + (step.Moves.Count > 1 ? "they were." : "it was.")
                + (_grpUndo.Count > 0 ? " Ctrl+Z again: " + _grpUndo.Count + " more move" + (_grpUndo.Count > 1 ? "s" : "") + "." : "");
            return true;
        }
    }
}
