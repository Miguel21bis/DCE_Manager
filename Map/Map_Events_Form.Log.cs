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
    // Carte des événements du debrief : journal de la récupération des cibles : <campagne>\Debug\debrief_map_targets_log.txt
    internal partial class Map_Events_Form
    {
        // ---- Journal : <campagne>\Debug\debrief_map_targets_log.txt, refait à chaque ouverture de la carte ----

        private void TLog(string line)
        {
            _tlog.AppendLine(line);
        }

        // En-tête du journal : le fichier ouvert et ce qu'il contient
        private void TLogStart()
        {
            _tlog.Clear();
            TLog("Events map - target log - " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            TLog("Campaign: " + _campaign);
            TLog("Debrief file: " + _file);
            TLog("Events: " + _all.Count + (_loadError != "" ? "   LOAD ERROR: " + _loadError : ""));
            foreach (var g in _all.GroupBy(e => e.Kind).OrderBy(g => g.Key))
                TLog("  " + g.Key + ": " + g.Count() + "  (with a position: " + g.Count(e => e.HasPos) + ", with a name: " + g.Count(e => DisplayName(e) != "" && DisplayName(e) != "scenery object") + ", time 0: " + g.Count(e => e.T <= 0) + ")");
            TLog("Target objects from the file (near bombs): " + _targetObjs.Count);
        }

        private void TLogSave()
        {
            try
            {
                string dir = Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns", _campaign, "Debug");
                Directory.CreateDirectory(dir);
                _tlogFile = Path.Combine(dir, "debrief_map_targets_log.txt");
                File.WriteAllText(_tlogFile, _tlog.ToString(), Encoding.UTF8);
                FormUtils.LogRegister("Map_Events_Form | journal des cibles : " + _tlogFile);
            }
            catch (Exception ex)
            {
                _tlogFile = "";
                FormUtils.LogRegister("Map_Events_Form | journal des cibles non écrit : " + ex.Message);
            }
        }

        // Bilan d'un dessin des éléments de cibles, ajouté au journal quand il change (8 fois au plus) : combien sont dessinés, cachés, et pourquoi
        private void TLogPaint(int w, int h)
        {
            if (_tlogFile == "" || _tlogPaints >= 8) return;
            int pkg = 0, notYet = 0, dead = 0, off = 0, drawn = 0;
            foreach (Map_Event e in _targetObjs)
            {
                if (e.PkgFlights == null) continue;
                pkg++;
                if (!TimeOk(e)) { notYet++; continue; }
                if (e.DeadAt >= 0 && (!TimeOn() || _tNow >= e.DeadAt)) { dead++; continue; }
                PointF p = _view.ToScreen(e.X, e.Y);
                if (float.IsNaN(p.X) || p.X < -40 || p.Y < -40 || p.X > w + 40 || p.Y > h + 40) { off++; continue; }
                drawn++;
            }
            bool ticked = _chkTObj != null && _chkTObj.Checked;
            string key = ticked + "|" + TimeOn() + "|" + pkg + "|" + notYet + "|" + dead + "|" + drawn + "|" + _focusNow;
            if (key == _tlogPaintKey) return;
            _tlogPaintKey = key;
            _tlogPaints++;
            TLogAppend("PAINT " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture)
                + "  button " + (ticked ? "ticked" : "NOT ticked") + ", time " + (TimeOn() ? "on at " + FmtT(_tNow) : "off") + ", focus " + (_focusNow == "" ? "-" : _focusNow)
                + "  | package elements " + pkg + ": drawn " + drawn + ", not yet (time) " + notYet + ", destroyed (hidden) " + dead + ", out of the screen " + off
                + "  | other target objects " + (_targetObjs.Count - pkg) + "  | GroupIcons " + GroupIcons);
        }

        // Ajout au journal déjà écrit (bilans de dessin)
        private void TLogAppend(string line)
        {
            if (_tlogFile == "") return;
            try { File.AppendAllText(_tlogFile, line + Environment.NewLine, Encoding.UTF8); }
            catch { }
        }
    }
}
