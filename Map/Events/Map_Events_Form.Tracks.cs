using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    // Carte des événements du debrief : traces de vol des joueurs (DebriefTracks), curseur de temps et lecture (replay)
    internal partial class Map_Events_Form
    {
        // ------------------------------------------------------------------
        //  Traces de vol des joueurs (DebriefTracks <n>.txt)
        //    H;1                                   version
        //    U;<id>;<unité>;<joueur>;<type>;<camp>  une fois par avion
        //    T;<t>;<id>;<x>;<y>;<z>                 un point (t en secondes de mission, x nord, y est, z altitude en m)
        //    F;<t>                                  dernière ligne = fichier complet (absente = crash)
        //  Les ids peuvent avoir des trous. Une dernière ligne coupée est ignorée.
        // ------------------------------------------------------------------

        private void LoadTracks()
        {
            try
            {
                string name = Path.GetFileName(_file);
                string trackFile = Path.Combine(Path.GetDirectoryName(_file), Regex.Replace(name, @"^DebriefEvents ", "DebriefTracks ", RegexOptions.IgnoreCase).Replace(".lua", ".txt"));
                if (!File.Exists(trackFile)) return;

                string all;
                using (var fs = new FileStream(trackFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8))
                    all = sr.ReadToEnd();

                // Après le dernier saut de ligne, il ne reste qu'une ligne peut-être coupée : on la lit seulement si c'est la ligne F
                string[] lines = all.Split('\n');
                var byId = new Dictionary<int, Map_Track>();
                for (int i = 0; i < lines.Length; i++)
                {
                    string line = lines[i].TrimEnd('\r');
                    bool lastPiece = i == lines.Length - 1;
                    if (line.Length < 2 || (lastPiece && !line.StartsWith("F;", StringComparison.Ordinal))) continue;

                    string[] f = line.Split(';');
                    int id;
                    double t, x, y, z;
                    switch (f[0])
                    {
                        case "U":
                            if (f.Length >= 6 && int.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out id))
                            {
                                var tr = new Map_Track { Id = id, Unit = f[2], Player = f[3] == "nil" ? "" : f[3], Type = f[4], Side = f[5].Trim().ToLowerInvariant() };
                                tr.Flight = FlightOfUnit(tr.Unit);
                                byId[id] = tr;
                                _tracks.Add(tr);
                            }
                            break;
                        case "T":
                            Map_Track target;
                            if (f.Length >= 6
                                && int.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out id)
                                && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out t)
                                && double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                                && double.TryParse(f[4], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                                && double.TryParse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture, out z)
                                && byId.TryGetValue(id, out target))
                                target.Pts.Add(new double[] { t, x, y, z });
                            break;
                        case "F":
                            _tracksComplete = true;
                            break;
                    }
                }

                // Les joueurs des traces complètent ceux du fichier debrief (utile pour les anciens fichiers)
                foreach (Map_Track tr in _tracks)
                {
                    if (tr.Type != "" && !_unitType.ContainsKey(tr.Unit)) _unitType[tr.Unit] = tr.Type;      // le type exact vient aussi du fichier de traces
                    if (tr.Player == "") continue;
                    if (!_unitPlayer.ContainsKey(tr.Unit)) _unitPlayer[tr.Unit] = tr.Player;
                    AddPlayer(tr.Flight, tr.Player);
                    if (tr.Side != "" && !_flightSide.ContainsKey(tr.Flight)) _flightSide[tr.Flight] = tr.Side;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Events_Form | traces : " + ex.Message);
            }
            if (_chkTracks != null) _chkTracks.Enabled = _tracks.Count > 0;
        }

        private static Color TrackColor(string side)
        {
            if (side == "blue") return Color.FromArgb(0, 200, 255);
            if (side == "red") return Color.FromArgb(255, 80, 200);
            return Color.FromArgb(150, 220, 60);
        }

        // Vol mis en avant : le vol choisi, sinon celui de l'événement sélectionné
        private string TrackFocusFlight()
        {
            return FocusFlight();
        }

        // Vol mis en avant : celui choisi dans la liste, sinon celui sur lequel on a cliqué
        private string FocusFlight()
        {
            return _selFlight != "" ? _selFlight : _focus;
        }

        // Curseur de temps : de la première à la dernière trace
        private void SetupTimeBar()
        {
            double t0 = double.MaxValue, t1 = double.MinValue;
            foreach (Map_Track tr in _tracks)
                if (tr.Pts.Count > 1) { t0 = Math.Min(t0, tr.Pts[0][0]); t1 = Math.Max(t1, tr.Pts[tr.Pts.Count - 1][0]); }
            if (t1 <= t0) return;           // pas de traces : le curseur reste désactivé
            _syncBar = true;            // la barre change de bornes : pas de réaction pendant ce temps
            try
            {
                _barTime.Maximum = (int)Math.Ceiling(t1);
                _barTime.Minimum = (int)Math.Floor(t0);
            }
            finally { _syncBar = false; }
            SetTime(StartTime());
            _chkTime.Enabled = true;
            _btnPlay.Enabled = true;
        }

        // Change l'heure du curseur (barre, étiquette, carte)
        private void SetTime(double t)
        {
            t = Math.Max(_barTime.Minimum, Math.Min(_barTime.Maximum, t));
            _tNow = t;
            _syncBar = true;
            try { _barTime.Value = (int)Math.Round(t); }
            finally { _syncBar = false; }
            _lblTime.Text = FmtT(t);
            if (_chkTime.Checked)
            {
                FollowSelected();
                _view.Invalidate();
            }
        }

        // Fond mémorisé seulement pendant la lecture (ou le glissé du temps sur la carte), et pas quand la carte suit l'avion (elle bouge à chaque image)
        private void UpdatePlayCache()
        {
            if (_view != null) _view.PlayCache = ((_playTimer != null && _playTimer.Enabled) || _scrubbing) && !(_chkFollow != null && _chkFollow.Checked);
        }

        // Heure de départ : 20 % de la durée des traces
        private double StartTime()
        {
            return _barTime.Minimum + 0.2 * (_barTime.Maximum - _barTime.Minimum);
        }

        // La carte se centre sur l'avion choisi (position lissée de sa tête) : l'avion reste fixe, c'est la carte qui bouge
        private void FollowSelected()
        {
            if (_chkFollow == null || !_chkFollow.Checked || !TimeOn()) return;
            if (FocusFlight() == "" && _selUnit == "") return;          // aucun avion choisi : rien à suivre

            string focus = TrackFocusFlight();
            Map_Track best = null;
            foreach (Map_Track tr in _tracks)
            {
                if (tr.Pts.Count < 2 || !TrackStrong(tr, focus)) continue;
                if (tr.Pts[0][0] > _tNow || tr.Pts[tr.Pts.Count - 1][0] < _tNow) continue;       // pas de trace à cette heure
                if (best == null || (_selUnit != "" && tr.Unit == _selUnit)) best = tr;
            }
            if (best == null) return;

            double vx, vy;
            List<double[]> w = TrackWindow(best, out vx, out vy);
            if (w.Count == 0) return;
            double[] head = w[w.Count - 1];
            _view.CenterOn(head[1], head[2]);
        }

        private void StartPlay()
        {
            if (!_chkTime.Enabled) return;
            if (!_chkTime.Checked) _chkTime.Checked = true;
            if (_tNow >= _barTime.Maximum - 0.5) SetTime(StartTime());
            _lastTick = Environment.TickCount;
            _playTimer.Start();
            UpdatePlayCache();
            _btnPlay.Text = "\u275A\u275A";
        }

        private void StopPlay()
        {
            if (_playTimer != null) _playTimer.Stop();
            UpdatePlayCache();
            if (_btnPlay != null) _btnPlay.Text = "\u25B6";
        }

        private void PlayTick()
        {
            int now = Environment.TickCount;
            double dt = Math.Min(0.25, Math.Max(0, (now - _lastTick) / 1000.0));
            _lastTick = now;
            SetTime(_tNow + dt * PlaySpeeds[_speedIdx]);
            if (_tNow >= _barTime.Maximum) StopPlay();
        }

        // ------------------------------------------------------------------
        //  Glissé du temps sur la carte : clic gauche + clic droit maintenus, puis la souris à gauche / à droite.
        //  Comme un joystick : l'écart avec le point de départ donne une VITESSE (pas une position).
        //  Zone morte de 8 pixels ; puis x1 à 40 px, x10 à 150 px, x60 à 300 px, x300 à 600 px et plus. Revenir au point de départ = arrêt.
        //  Les événements viennent de Map_UI_View (TimeScrub, ScrubStart / ScrubMove / ScrubEnd).
        // ------------------------------------------------------------------

        private static readonly double[] ScrubPx = { 8, 40, 150, 300, 600 };       // écart en pixels ...
        private static readonly double[] ScrubSpeed = { 0, 1, 10, 60, 300 };       // ... et la vitesse correspondante (secondes de mission par seconde)
        private Timer _scrubTimer;
        private bool _scrubbing;
        private int _scrubX0, _scrubX;

        private void OnScrubStart(Point p)
        {
            if (_chkTime == null || !_chkTime.Enabled) return;          // pas de traces : pas de temps à faire défiler
            StopPlay();
            if (!_chkTime.Checked) _chkTime.Checked = true;
            _scrubX0 = p.X;
            _scrubX = p.X;
            _scrubbing = true;
            _lastTick = Environment.TickCount;
            if (_scrubTimer == null)
            {
                _scrubTimer = new Timer { Interval = 20 };
                _scrubTimer.Tick += (s, e) => ScrubTick();
            }
            _scrubTimer.Start();
            UpdatePlayCache();
            _lblStatus.Text = "Time drag: move the mouse left or right";
        }

        private void OnScrubMove(Point p)
        {
            if (_scrubbing) _scrubX = p.X;
        }

        private void OnScrubEnd()
        {
            if (!_scrubbing) return;
            _scrubbing = false;
            if (_scrubTimer != null) _scrubTimer.Stop();
            UpdatePlayCache();
            UpdateStatus();
            _view.Invalidate();
        }

        // Vitesse (secondes de mission par seconde) pour un écart horizontal dx (pixels) : négative = le temps recule
        private static double ScrubRate(int dx)
        {
            int d = Math.Abs(dx);
            if (d <= ScrubPx[0]) return 0;
            double v = ScrubSpeed[ScrubSpeed.Length - 1];
            for (int i = 1; i < ScrubPx.Length; i++)
            {
                if (d > ScrubPx[i]) continue;
                double f = (d - ScrubPx[i - 1]) / (ScrubPx[i] - ScrubPx[i - 1]);
                v = ScrubSpeed[i - 1] + f * (ScrubSpeed[i] - ScrubSpeed[i - 1]);
                break;
            }
            return dx < 0 ? -v : v;
        }

        private void ScrubTick()
        {
            if (IsDisposed || !_scrubbing) { if (_scrubTimer != null) _scrubTimer.Stop(); return; }
            int now = Environment.TickCount;
            double dt = Math.Min(0.25, Math.Max(0, (now - _lastTick) / 1000.0));
            _lastTick = now;
            double rate = ScrubRate(_scrubX - _scrubX0);
            _lblStatus.Text = rate == 0 ? "Time drag: move the mouse left or right"
                : "Time drag: " + (rate < 0 ? "\u25C0 x" : "\u25B6 x") + Math.Abs(rate).ToString("0.#", CultureInfo.InvariantCulture);
            if (rate != 0) SetTime(_tNow + rate * dt);
        }

        // ------------------------------------------------------------------
        //  Curseur de temps en "vernier" : près du point où l'on a cliqué, 1 seconde par pixel ; plus loin, la vitesse remonte
        //  peu à peu jusqu'à la vitesse normale du curseur. Un clic à côté du curseur le pose d'abord à cet endroit.
        //  Molette : 5 s par cran (CTRL : 30 s). Les touches flèches restent celles de Windows (SmallChange).
        // ------------------------------------------------------------------
        private class FineTrackBar : TrackBar
        {
            public double FinePx = 40;              // largeur de la zone fine, de chaque côté du point de départ
            public double FineSecPerPx = 1;         // secondes par pixel dans la zone fine
            public double RampPx = 60;              // pixels pour passer de la vitesse fine à la vitesse normale

            private bool _drag;
            private int _x0, _v0;

            [StructLayout(LayoutKind.Sequential)]
            private struct RECT { public int Left, Top, Right, Bottom; }

            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref RECT lParam);

            private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203;
            private const int WM_MOUSEWHEEL = 0x020A, WM_CAPTURECHANGED = 0x0215;
            private const int TBM_GETTHUMBRECT = 0x0400 + 25, TBM_GETCHANNELRECT = 0x0400 + 26;

            private RECT Rect(int msg)
            {
                var r = new RECT();
                if (IsHandleCreated) SendMessage(Handle, msg, IntPtr.Zero, ref r);
                return r;
            }

            private int Clamp(double v)
            {
                return (int)Math.Round(Math.Max(Minimum, Math.Min(Maximum, v)));
            }

            // Largeur utile du rail (là où le centre du curseur peut aller)
            private double Usable()
            {
                RECT ch = Rect(TBM_GETCHANNELRECT), th = Rect(TBM_GETTHUMBRECT);
                return (ch.Right - ch.Left) - (th.Right - th.Left);
            }

            // Valeur sous la position x (clic à côté du curseur)
            private int ValueAt(int x)
            {
                RECT ch = Rect(TBM_GETCHANNELRECT), th = Rect(TBM_GETTHUMBRECT);
                double tw = th.Right - th.Left, usable = (ch.Right - ch.Left) - tw;
                if (usable <= 0) return Value;
                double f = Math.Max(0, Math.Min(1, (x - ch.Left - tw / 2.0) / usable));
                return Clamp(Minimum + f * (Maximum - Minimum));
            }

            // Décalage (secondes) pour un glissé de dx pixels depuis le point de départ
            private double Offset(int dx)
            {
                double usable = Usable();
                double normal = usable > 0 ? (Maximum - Minimum) / usable : FineSecPerPx;
                normal = Math.Max(FineSecPerPx, normal);
                int d = Math.Abs(dx);
                double s = 0;
                for (int i = 0; i < d; i++)
                {
                    if (i < FinePx) s += FineSecPerPx;
                    else if (i < FinePx + RampPx) s += FineSecPerPx + (normal - FineSecPerPx) * (i - FinePx) / RampPx;
                    else s += normal;
                }
                return dx < 0 ? -s : s;
            }

            protected override void WndProc(ref Message m)
            {
                if (Enabled)
                {
                    switch (m.Msg)
                    {
                        case WM_LBUTTONDOWN:
                        case WM_LBUTTONDBLCLK:
                            {
                                int x = (short)(m.LParam.ToInt64() & 0xFFFF);
                                Focus();
                                RECT th = Rect(TBM_GETTHUMBRECT);
                                if (x < th.Left || x > th.Right) Value = ValueAt(x);       // clic à côté : le curseur vient sous la souris
                                _x0 = x;
                                _v0 = Value;
                                _drag = true;
                                Capture = true;
                                return;
                            }
                        case WM_MOUSEMOVE:
                            if (_drag)
                            {
                                int x = (short)(m.LParam.ToInt64() & 0xFFFF);
                                Value = Clamp(_v0 + Offset(x - _x0));
                                return;
                            }
                            break;
                        case WM_LBUTTONUP:
                            if (_drag)
                            {
                                _drag = false;
                                Capture = false;
                                return;
                            }
                            break;
                        case WM_CAPTURECHANGED:
                            _drag = false;
                            break;
                        case WM_MOUSEWHEEL:
                            {
                                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                                int step = (ModifierKeys & Keys.Control) == Keys.Control ? 30 : 5;
                                if (delta != 0) Value = Clamp(Value + (delta > 0 ? step : -step));
                                return;
                            }
                    }
                }
                base.WndProc(ref m);
            }
        }

        // Curseur de temps actif ? Alors une icône n'existe qu'à partir de l'heure de son événement.
        private bool TimeOn() { return _chkTime != null && _chkTime.Checked; }
        private bool TimeOk(Map_Event e) { return !TimeOn() || e.T <= _tNow; }

        // Longueur de la traîne en secondes (0 = toute la trace avant le curseur) : 30 s par cran, le dernier cran = All
        private double TrailSeconds()
        {
            return _barTrail.Value >= _barTrail.Maximum ? 0 : _barTrail.Value * 30.0;
        }

        // Les points de la trace entre (curseur - traîne) et le curseur.
        // Le dernier point (la tête) est calculé entre deux points enregistrés par une courbe lisse (Hermite : la vitesse est continue d'un segment à l'autre),
        // et sa vitesse (m/s, nord et est) sert à tourner la silhouette. Peu de calcul : un seul segment par trace et par image.
        private List<double[]> TrackWindow(Map_Track tr, out double vx, out double vy)
        {
            vx = 0; vy = 0;
            double t1 = _tNow, t0 = TrailSeconds() > 0 ? t1 - TrailSeconds() : double.MinValue;
            var res = new List<double[]>();
            int iLast = -1, iNext = -1;
            for (int i = 0; i < tr.Pts.Count; i++)
            {
                double[] pt = tr.Pts[i];
                if (pt[0] > t1) { iNext = i; break; }
                iLast = i;
                if (pt[0] >= t0) res.Add(pt);
            }

            if (iLast >= 0 && iNext > iLast && res.Count > 0 && res[res.Count - 1] == tr.Pts[iLast] && tr.Pts[iNext][0] - tr.Pts[iLast][0] < 120)
            {
                double[] p0 = tr.Pts[iLast], p1 = tr.Pts[iNext];
                double[] pm = iLast > 0 ? tr.Pts[iLast - 1] : p0;                           // point avant
                double[] pp = iNext + 1 < tr.Pts.Count ? tr.Pts[iNext + 1] : p1;            // point après
                double h = p1[0] - p0[0];
                double dm = p1[0] - pm[0], dp = pp[0] - p0[0];
                double[] m0 = new double[3], m1 = new double[3];                          // vitesses aux deux bouts (x, y, z)
                for (int c = 0; c < 3; c++)
                {
                    m0[c] = dm > 0 ? (p1[c + 1] - pm[c + 1]) / dm : (p1[c + 1] - p0[c + 1]) / h;
                    m1[c] = dp > 0 ? (pp[c + 1] - p0[c + 1]) / dp : (p1[c + 1] - p0[c + 1]) / h;
                }
                double uEnd = (t1 - p0[0]) / h;
                // quelques points intermédiaires pour que la traîne suive la courbe, puis la tête
                for (int k = 1; k <= 6; k++)
                {
                    double u = uEnd * k / 6.0, u2 = u * u, u3 = u2 * u;
                    double h00 = 2 * u3 - 3 * u2 + 1, h10 = u3 - 2 * u2 + u, h01 = -2 * u3 + 3 * u2, h11 = u3 - u2;
                    var q = new double[4];
                    q[0] = p0[0] + u * h;
                    for (int c = 0; c < 3; c++) q[c + 1] = h00 * p0[c + 1] + h10 * h * m0[c] + h01 * p1[c + 1] + h11 * h * m1[c];
                    res.Add(q);
                }
                double e2 = uEnd * uEnd;
                double d00 = 6 * e2 - 6 * uEnd, d10 = 3 * e2 - 4 * uEnd + 1, d01 = -6 * e2 + 6 * uEnd, d11 = 3 * e2 - 2 * uEnd;
                vx = (d00 * p0[1] + d10 * h * m0[0] + d01 * p1[1] + d11 * h * m1[0]) / h;
                vy = (d00 * p0[2] + d10 * h * m0[1] + d01 * p1[2] + d11 * h * m1[1]) / h;
            }
            else if (res.Count >= 2)
            {
                double[] a = res[res.Count - 2], b = res[res.Count - 1];
                double dt = b[0] - a[0];
                if (dt > 0) { vx = (b[1] - a[1]) / dt; vy = (b[2] - a[2]) / dt; }
            }
            return res;
        }

        // Têtes de trace (silhouettes) : calculées pendant le dessin des traces, dessinées en dernier, au-dessus de toutes les icônes
        private class TrackHead
        {
            public PointF P;
            public float Ang;
            public Color Col;
            public bool Heli;
            public string Label = "";
        }
        private readonly List<TrackHead> _heads = new List<TrackHead>();

        private void DrawTrackHeads(Graphics g)
        {
            if (_heads.Count == 0) return;
            SmoothingMode old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            foreach (TrackHead hd in _heads)
            {
                GraphicsState hs = g.Save();
                g.TranslateTransform(hd.P.X, hd.P.Y);
                g.RotateTransform(hd.Ang);
                g.ScaleTransform(0.95f, 0.95f);
                using (var hf = new SolidBrush(hd.Col))
                using (var he = new Pen(Color.Black, 1.1f) { LineJoin = LineJoin.Round })
                    DrawFamily(g, hd.Heli ? "heli" : "plane", hf, he, hd.Col);
                g.Restore(hs);
                if (_view.ShowLabels && hd.Label != "")
                {
                    g.DrawString(hd.Label, _fontBold, Brushes.Black, hd.P.X + 11f, hd.P.Y - 7f);
                    using (var tb = new SolidBrush(hd.Col)) g.DrawString(hd.Label, _fontBold, tb, hd.P.X + 10f, hd.P.Y - 8f);
                }
            }
            g.SmoothingMode = old;
        }

        private void DrawTracks(Graphics g)
        {
            _heads.Clear();
            if (_chkTracks == null || !_chkTracks.Checked || _tracks.Count == 0) return;

            string focusFlight = TrackFocusFlight();
            bool focus = focusFlight != "" || _selUnit != "";
            bool moving = _view.IsMoving;       // pendant un zoom / déplacement : pas de lissage, pas de traces pâles (bien plus fluide)
            SmoothingMode oldMode = g.SmoothingMode;
            g.SmoothingMode = moving ? SmoothingMode.HighSpeed : SmoothingMode.AntiAlias;

            foreach (Map_Track tr in _tracks)
            {
                if (tr.Pts.Count < 2 || (_selSide != "" && tr.Side != _selSide)) continue;
                bool strong = TrackStrong(tr, focusFlight);
                if (moving && !strong) continue;
                Color col = TrackColor(tr.Side);
                double hvx = 0, hvy = 0;
                List<double[]> pts = (_chkTime != null && _chkTime.Checked) ? TrackWindow(tr, out hvx, out hvy) : tr.Pts;
                if (pts.Count < 2) continue;

                // La trace en points d'écran (on saute ceux à moins de 2 pixels du précédent) ; la découpe aux bords de l'écran est faite au dessin
                var run = new List<PointF>();
                var pix = new PointF[pts.Count];
                for (int i = 0; i < pts.Count; i++)
                {
                    PointF p = _view.ToScreen(pts[i][1], pts[i][2]);
                    pix[i] = p;
                    if (float.IsNaN(p.X) || float.IsInfinity(p.X) || float.IsNaN(p.Y) || float.IsInfinity(p.Y)) continue;
                    if (run.Count > 0 && i < pts.Count - 1)
                    {
                        PointF q = run[run.Count - 1];
                        if (Math.Abs(p.X - q.X) < 2f && Math.Abs(p.Y - q.Y) < 2f) continue;
                    }
                    run.Add(p);
                }
                if (run.Count < 2) continue;
                PointF[] line = run.ToArray();

                bool timeOn = TimeOn();
                if (strong && timeOn)
                {
                    // Curseur de temps : traîne qui s'efface vers l'arrière (transparente derrière, pleine devant)
                    const int Steps = 12;
                    for (int k = 0; k < Steps; k++)
                    {
                        int i0 = (int)((long)(line.Length - 1) * k / Steps), i1 = (int)((long)(line.Length - 1) * (k + 1) / Steps);
                        if (i1 <= i0) continue;
                        var seg = new PointF[i1 - i0 + 1];
                        Array.Copy(line, i0, seg, 0, seg.Length);
                        using (var pen = new Pen(Color.FromArgb(25 + 230 * (k + 1) / Steps, col), 3f) { LineJoin = LineJoin.Round })
                            _view.DrawClippedLines(g, pen, seg, false);
                    }
                }
                else if (strong)
                {
                    if (!moving)
                        using (var halo = new Pen(Color.FromArgb(140, 0, 0, 0), 5f) { LineJoin = LineJoin.Round })
                            _view.DrawClippedLines(g, halo, line, false);
                    using (var pen = new Pen(col, 2.6f) { LineJoin = LineJoin.Round })
                        _view.DrawClippedLines(g, pen, line, false);
                }
                else
                {
                    using (var pen = new Pen(Color.FromArgb(70, col), 1.2f))
                        _view.DrawClippedLines(g, pen, line, false);
                    continue;
                }

                // Départ : rond blanc ; arrivée : carré ; nom du joueur à côté
                PointF a0 = pix[0], a1 = pix[pix.Length - 1];
                if (!timeOn && Math.Abs(a0.X) < 30000f && Math.Abs(a0.Y) < 30000f)
                {
                    g.FillEllipse(Brushes.White, a0.X - 4.5f, a0.Y - 4.5f, 9f, 9f);
                    using (var edge = new Pen(col, 2f)) g.DrawEllipse(edge, a0.X - 4.5f, a0.Y - 4.5f, 9f, 9f);
                }
                if (Math.Abs(a1.X) < 30000f && Math.Abs(a1.Y) < 30000f)
                {
                    // Avant de la trace : une silhouette (avion ou hélico) tournée dans le sens de la marche ; elle est dessinée plus tard, au-dessus des icônes
                    float ang = 0f;
                    if (TimeOn() && (hvx != 0 || hvy != 0))
                    {
                        // sens de la vitesse lissée de la tête (sur l'écran : le nord n'est pas forcément en haut)
                        PointF ahead = _view.ToScreen(pts[pts.Count - 1][1] + hvx, pts[pts.Count - 1][2] + hvy);
                        ang = (float)(Math.Atan2(ahead.X - a1.X, -(ahead.Y - a1.Y)) * 180.0 / Math.PI);
                    }
                    else
                        for (int j = run.Count - 2; j >= 0; j--)
                        {
                            float ddx = run[run.Count - 1].X - run[j].X, ddy = run[run.Count - 1].Y - run[j].Y;
                            if (ddx * ddx + ddy * ddy >= 64f || j == 0) { ang = (float)(Math.Atan2(ddx, -ddy) * 180.0 / Math.PI); break; }
                        }
                    _heads.Add(new TrackHead { P = a1, Ang = ang, Col = col, Heli = RxStaticHeli.IsMatch(tr.Type ?? ""), Label = tr.Player != "" ? tr.Player : tr.Unit });
                }

                // Une marque toutes les 5 minutes (seulement quand un vol ou un avion est choisi)
                if (focus)
                {
                    for (int i = 1; i < pts.Count; i++)
                    {
                        long k = (long)Math.Floor(pts[i][0] / 300.0);
                        if (k == (long)Math.Floor(pts[i - 1][0] / 300.0)) continue;
                        PointF m = pix[i];
                        if (Math.Abs(m.X) > 30000f || Math.Abs(m.Y) > 30000f) continue;
                        g.FillEllipse(Brushes.White, m.X - 3f, m.Y - 3f, 6f, 6f);
                        g.DrawEllipse(Pens.Black, m.X - 3f, m.Y - 3f, 6f, 6f);
                        string tt = FmtT(k * 300);
                        if (_view.ShowLabels)
                        {
                            g.DrawString(tt, Font, Brushes.Black, m.X + 6f, m.Y - 5f);
                            g.DrawString(tt, Font, Brushes.White, m.X + 5f, m.Y - 6f);
                        }
                    }
                }
            }
            g.SmoothingMode = oldMode;
        }

        // Point de trace le plus proche de la souris (à 7 pixels maximum), parmi les traces affichées
        private bool TrackHitAt(Point p, out Map_Track found, out int index)
        {
            found = null;
            index = -1;
            if (_chkTracks == null || !_chkTracks.Checked) return false;

            // Le tracé est une suite de segments : on mesure la distance au SEGMENT (et pas seulement aux points échantillonnés),
            // puis on garde le point le plus proche du clic sur ce segment pour l'info-bulle
            float best = 7f;
            foreach (Map_Track tr in _tracks)
            {
                if (_selSide != "" && tr.Side != _selSide) continue;
                PointF prev = new PointF(float.NaN, float.NaN);
                for (int i = 0; i < tr.Pts.Count; i++)
                {
                    PointF q = _view.ToScreen(tr.Pts[i][1], tr.Pts[i][2]);
                    bool ok = !float.IsNaN(q.X) && Math.Abs(q.X) < 1e5f && Math.Abs(q.Y) < 1e5f;
                    if (ok && !float.IsNaN(prev.X))
                    {
                        float d = SegDist(p, prev, q);
                        if (d < best)
                        {
                            best = d; found = tr;
                            float dp = (prev.X - p.X) * (prev.X - p.X) + (prev.Y - p.Y) * (prev.Y - p.Y);
                            float dq = (q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y);
                            index = dp <= dq ? i - 1 : i;
                        }
                    }
                    else if (ok && tr.Pts.Count == 1)
                    {
                        float d = (float)Math.Sqrt((q.X - p.X) * (q.X - p.X) + (q.Y - p.Y) * (q.Y - p.Y));
                        if (d < best) { best = d; found = tr; index = i; }
                    }
                    prev = ok ? q : new PointF(float.NaN, float.NaN);
                }
            }
            return found != null;
        }

        private static string TrackText(Map_Track tr, int i)
        {
            double[] pt = tr.Pts[i];
            var sb = new StringBuilder();
            sb.AppendLine((tr.Player != "" ? tr.Player : "Player") + (tr.Type != "" ? "   [" + tr.Type + "]" : ""));
            sb.AppendLine(tr.Unit);
            string line = FmtT(pt[0]) + "    alt " + Math.Round(pt[3]).ToString("0", CultureInfo.InvariantCulture) + " m (" + Math.Round(pt[3] * 3.28084).ToString("0", CultureInfo.InvariantCulture) + " ft)";

            // Vitesse sol entre ce point et le précédent
            if (i > 0)
            {
                double[] pr = tr.Pts[i - 1];
                double dt = pt[0] - pr[0];
                if (dt > 0.5)
                {
                    double dx = pt[1] - pr[1], dy = pt[2] - pr[2];
                    double ms = Math.Sqrt(dx * dx + dy * dy) / dt;
                    line += "    speed " + Math.Round(ms * 1.94384).ToString("0", CultureInfo.InvariantCulture) + " kt (" + Math.Round(ms * 3.6).ToString("0", CultureInfo.InvariantCulture) + " km/h)";
                }
            }
            sb.Append(line);
            return sb.ToString();
        }
    }
}
