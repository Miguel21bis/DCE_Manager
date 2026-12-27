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
    // Une fenêtre qui sait passer sur la carte OpenStreetMap : le bouton "Use OpenStreetMap" du message de la carte
    // (le serveur de tuiles a refusé) la prévient avec SwitchToOsm
    internal interface IMapStyleSwitcher
    {
        void SwitchToOsm();
    }

    // Partie de Map_UI_View (voir Map_UI_View.cs) : API publique : fond de carte (tuiles / mosaïque), zone visible, niveau de détail
    internal partial class Map_UI_View
    {
        // ------------------------------------------------------------------
        //  API publique
        // ------------------------------------------------------------------

        public string SelectedName
        {
            get { return _selectedName; }
            set { _selectedName = value ?? ""; Invalidate(); }
        }

        // Le fond appartient à la fenêtre (c'est elle qui le libère)
        public void SetBackground(Map_Background bg)
        {
            if (_hookedDetail != null) _hookedDetail.Changed -= OnDetailChanged;
            _bg = bg;
            _forceZoom = 0;
            if (bg != null) _forceBanner = false;       // un fond est arrivé : le message du premier téléchargement n'a plus lieu d'être
            _hookedDetail = bg != null ? bg.Detail : null;
            if (_hookedDetail != null) _hookedDetail.Changed += OnDetailChanged;

            _seenW = -1;            // force une nouvelle demande de tuiles
            Invalidate();

            if (bg != null && bg.Mosaic == null)
                StartMosaic(bg);
        }

        // Construit la mosaïque en arrière-plan ; en attendant, les tuiles sont dessinées une à une (plus lent)
        private void StartMosaic(Map_Background bg)
        {
            Task.Run(() =>
            {
                try
                {
                    double minX, maxX, minY, maxY, pix;
                    Bitmap mosaic = Map_Web.BuildMosaic(bg, out minX, out maxX, out minY, out maxY, out pix);

                    if (IsDisposed || !IsHandleCreated || bg.Disposed)
                    {
                        mosaic.Dispose();
                        return;
                    }
                    BeginInvoke(new Action(() =>
                    {
                        bg.AttachMosaic(mosaic, minX, maxX, minY, maxY, pix);
                        Invalidate();
                    }));
                }
                catch (Exception ex)
                {
                    DCE_Manager.Utils.FormUtils.LogRegister("Map_UI_View | mosaïque : " + ex.Message);
                }
            });
        }

        // Bouton "charger la zone visible" : on garde la zone, tuiles grossières si elle est trop grande,
        // puis les tuiles fines arrivent toutes seules quand on zoome dans cette zone
        private string _areaMsg = "";
        private readonly Timer _areaMsgTimer = new Timer { Interval = 7000 };

        // Points de l'écran (coins, milieux des bords, centre) en coordonnées DCS
        private List<double[]> ScreenWorldPoints()
        {
            var pts = new List<double[]>();
            foreach (float fx in new[] { 0f, Width / 2f, Width })
            {
                foreach (float fy in new[] { 0f, Height / 2f, Height })
                {
                    double x, y;
                    ToWorld(fx, fy, out x, out y);
                    pts.Add(new double[] { x, y });
                }
            }
            return pts;
        }

        public void LoadVisibleArea()
        {
            if (_bg == null || _bg.Detail == null || !_showBg)
            {
                ShowAreaMessage("Turn the web map on first.");
                return;
            }
            Map_Web.ClearTileProblem();         // clic de l'utilisateur = on réessaie une fois (si le serveur refuse encore, le message revient)

            bool coarse;
            int n = _bg.Detail.RequestArea(_scale, ScreenWorldPoints(), out coarse);

            string msg = coarse
                ? "Too many tiles for this zoom: " + n + " coarse tiles. Zoom in on this area to get more detail."
                : n + " tiles at full detail for this view.";
            if (!Main_WebAccess.Enabled) msg += " (Web access is OFF: only the tiles already on disk are shown.)";
            ShowAreaMessage(msg);

            _detailTimer.Stop();
            _detailTimer.Start();       // dans un instant : tuiles fines si besoin
            Invalidate();
        }

        private void ShowAreaMessage(string text)
        {
            _areaMsg = text;
            _areaMsgTimer.Stop();
            _areaMsgTimer.Start();
            Invalidate();
        }

        private void DrawAreaInfo(Graphics g)
        {
            if (_bg == null || _bg.Detail == null) return;

            string text = _areaMsg;
            int loaded, total;
            _bg.Detail.AreaProgress(out loaded, out total);
            if (total > 0 && loaded < total)
                text = "Loading area: " + loaded + " / " + total + " tiles" + (_areaMsg != "" ? "\n" + _areaMsg : "");
            if (text == "") return;

            SizeF sz = g.MeasureString(text, _fontBold);
            float bx = (Width - sz.Width) / 2f - 6, by = 8;
            using (var back = new SolidBrush(Color.FromArgb(215, 20, 20, 20)))
                g.FillRectangle(back, bx, by, sz.Width + 12, sz.Height + 6);
            g.DrawString(text, _fontBold, Brushes.White, bx + 6, by + 3);
        }

        // ------------------------------------------------------------------
        //  Le serveur de tuiles refuse (403 / 429) : message au milieu de la carte, avec un bouton pour passer sur OpenStreetMap
        // ------------------------------------------------------------------

        private Timer _problemTimer;                                              // pendant la pause d'un 429 : remet le message à jour, puis relance les tuiles (créé au premier besoin)
        private bool _forceBanner;                                                // vrai = le message s'affiche même si le fond n'est pas encore là (premier téléchargement refusé)
        private Rectangle _btnRect = Rectangle.Empty;                             // place du bouton à l'écran (vide = pas de message)

        private Timer ProblemTimer()
        {
            if (_problemTimer == null)
            {
                _problemTimer = new Timer { Interval = 5000 };
                _problemTimer.Tick += ProblemTick;
                Disposed += (s, e) => { _problemTimer.Stop(); _problemTimer.Dispose(); };
            }
            return _problemTimer;
        }

        // Le premier téléchargement du fond a été refusé (403 / 429) : la fenêtre demande d'afficher le message (il n'y a pas encore de fond)
        public void ShowTileProblem()
        {
            _forceBanner = true;
            Invalidate();
        }

        // Pendant la pause d'un 429 : le message se remet à jour ; à la fin de la pause on redemande les tuiles toutes seules
        private void ProblemTick(object sender, EventArgs e)
        {
            Map_TileProblem p = Map_Web.CurrentProblem();
            if (p != null && p.Until != DateTime.MaxValue)
            {
                Invalidate();                   // encore en pause : on met à jour les minutes restantes
                return;
            }

            ProblemTimer().Stop();
            Invalidate();
            if (p == null) DetailTick(null, EventArgs.Empty);       // pause finie (ou refus effacé) : nouvel essai
        }

        // Le message au milieu de la carte, à la place des tuiles qui n'arrivent pas
        private void DrawTileProblem(Graphics g)
        {
            _btnRect = Rectangle.Empty;

            Map_TileProblem p = Map_Web.CurrentProblem();
            if (p == null || p.StyleId != Map_Web.CurrentStyle.Id || !(_showBg || _forceBanner)) return;

            if (p.Until != DateTime.MaxValue && !ProblemTimer().Enabled) ProblemTimer().Start();

            string line1 = p.Name + " did not give the map tiles.";
            string line2;
            if (p.Code == 429)
            {
                int min = (int)Math.Ceiling((p.Until - DateTime.Now).TotalMinutes);
                line2 = "Too many requests (error 429). New try in about " + Math.Max(1, min) + " min.";
            }
            else line2 = "Access refused (error " + p.Code + ").";
            string line3 = "You can wait, or use another map.";
            string line4 = p.StyleId.StartsWith("esri", StringComparison.OrdinalIgnoreCase) ? "A way to use your own Esri key will come later." : "";

            bool canSwitch = Map_Web.CurrentStyle.Id != "osm";
            const int boxW = 440, pad = 14, btnH = 28;
            float lineH = g.MeasureString("Ag", _fontLabel).Height + 2;
            float titleH = g.MeasureString("Ag", _fontBold).Height + 4;
            float h = pad + titleH + lineH * 2 + (line4 != "" ? lineH : 0) + (canSwitch ? 10 + btnH : 0) + pad;

            float bx = (Width - boxW) / 2f, by = Math.Max(BrandHeight + 10, Height / 3f - h / 2f);
            using (var back = new SolidBrush(Color.FromArgb(235, 25, 25, 25)))
                g.FillRectangle(back, bx, by, boxW, h);
            using (var pen = new Pen(Color.FromArgb(255, 190, 40), 2f))
                g.DrawRectangle(pen, bx, by, boxW, h);

            float y = by + pad;
            g.DrawString(line1, _fontBold, Brushes.Gold, bx + pad, y);
            y += titleH;
            g.DrawString(line2, _fontLabel, Brushes.White, bx + pad, y);
            y += lineH;
            g.DrawString(line3, _fontLabel, Brushes.White, bx + pad, y);
            y += lineH;
            if (line4 != "")
            {
                g.DrawString(line4, _fontLabel, Brushes.Silver, bx + pad, y);
                y += lineH;
            }

            if (canSwitch)
            {
                _btnRect = new Rectangle((int)(bx + pad), (int)(y + 10), 190, btnH);
                using (var fill = new SolidBrush(Color.FromArgb(60, 110, 190)))
                    g.FillRectangle(fill, _btnRect);
                g.DrawRectangle(Pens.White, _btnRect);
                const string text = "Use OpenStreetMap";
                SizeF sz = g.MeasureString(text, _fontBold);
                g.DrawString(text, _fontBold, Brushes.White, _btnRect.X + (_btnRect.Width - sz.Width) / 2f, _btnRect.Y + (_btnRect.Height - sz.Height) / 2f);
            }
        }

        // Une tuile fine vient d'arriver (thread de téléchargement) : on redessine
        private void OnDetailChanged()
        {
            try
            {
                if (IsHandleCreated && !IsDisposed)
                    BeginInvoke(new Action(() => { if (!_tilePaintTimer.Enabled) _tilePaintTimer.Start(); }));
            }
            catch { }
        }

        // Bouton "Detail now" : on veut les tuiles du niveau de zoom où l'on est, sans attendre un niveau "automatique".
        // Le choix dure tant que le niveau de zoom ne change pas (on peut se déplacer : les tuiles voisines suivent).
        public void ForceDetailHere()
        {
            if (_bg == null || _bg.Detail == null || !_showBg)
            {
                ShowAreaMessage("Turn the web map on first.");
                return;
            }
            Map_Web.ClearTileProblem();         // clic de l'utilisateur = on réessaie une fois (si le serveur refuse encore, le message revient)

            int zd = _bg.Detail.ZoomFor(_scale);
            if (zd <= 0)
            {
                _forceZoom = 0;
                ShowAreaMessage("Nothing finer to load here: the base map is already the right level.");
                return;
            }

            _forceZoom = zd;
            string msg = "Detail tiles at zoom " + zd + " (finest of this style: " + _bg.Detail.MaxLevel + "). Kept until you change the zoom level.";
            if (!Main_WebAccess.Enabled) msg += " (Web access is OFF: only the tiles already on disk are shown.)";
            ShowAreaMessage(msg);
            DetailTick(null, EventArgs.Empty);
        }

        private void DetailTick(object sender, EventArgs e)
        {
            _detailTimer.Stop();
            DCE_Manager.Utils.FormUtils.LogRegister("DIAG DetailTick | fenetre=" + (FindForm() == null ? "-" : FindForm().GetType().Name) + " showBg=" + _showBg + " bg=" + (_bg != null) + " detail=" + (_bg != null && _bg.Detail != null) + " webOn=" + Main_WebAccess.Enabled + " scale=" + _scale);
            if (!_showBg || _bg == null || _bg.Detail == null) return;

            // Niveau demandé : tous les niveaux n'est pas utile (chaque niveau = 4 fois plus de tuiles). Automatique = un niveau sur "AutoStep",
            // sauf le plus fin du style (toujours chargé). "Detail now" force le niveau exact tant que le zoom ne change pas.
            int zd = _bg.Detail.ZoomFor(_scale);
            if (_forceZoom != 0 && zd != _forceZoom) _forceZoom = 0;
            int want = _forceZoom != 0 ? zd : _bg.Detail.AutoZoom(zd);
            _bg.Detail.Update(want, ToScreen, ClientRectangle);

            // Zone demandée avec le bouton : tuiles fines si on est dedans
            double cwx, cwy;
            ToWorld(Width / 2f, Height / 2f, out cwx, out cwy);
            _bg.Detail.UpdateArea(_scale, ScreenWorldPoints(), cwx, cwy, ToScreen, ClientRectangle);
            Invalidate();
        }

    }
}
