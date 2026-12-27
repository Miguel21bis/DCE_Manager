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
    // Une base à dessiner sur la carte (données déjà prêtes, pas de lecture de fichier ici)
    internal class Map_Base
    {
        public string Name;
        public double X;        // coordonnée DCS x = vers le NORD
        public double Y;        // coordonnée DCS y = vers l'EST
        public string Side;     // "blue" / "red" / autre
        public bool Inactive;
        public bool IsFarp;
        public int Squads;      // nombre de squadrons basés ici
        public int Aircraft;    // nombre d'avions : donne la taille de la silhouette
        public string Alias = "";   // nom de remplacement (various_table.lua), vide si aucun
        public string ZoneSide = "";    // camp qui tient la zone wargame où se trouve la base ("blue" / "red" / "other"), vide = pas de zone : alors on prend Side
        public List<Map_Runway> Runways = new List<Map_Runway>();   // pistes : l'icône de la base reprend leur nombre, cap et longueur
        public List<Map_ParkSpot> Parks = new List<Map_ParkSpot>();  // places "parkAlertSAR" de db_airbases (hélicoptères d'alerte / SAR)
    }

    // Une place d'hélicoptère de db_airbases (parkAlertSAR) : position DCS et cap en RADIANS (comme "heading" dans le fichier mission : 0 = nord, sens horaire)
    internal class Map_ParkSpot
    {
        public string Base = "";
        public double X, Y;             // x = vers le NORD, y = vers l'EST
        public double Hdg;              // radians
        public bool HasHdg;             // false = aucun cap dans le fichier : on l'affiche cap au nord
        public List<KeyValuePair<string, string>> Extra = new List<KeyValuePair<string, string>>();     // autres champs du fichier (reservedAR...), recopiés tels quels à l'écriture

        // La place telle qu'elle est dans le fichier : sert à retrouver les hélicoptères du .miz posés dessus quand elle bouge (carte de mission)
        public bool IsNew = true;               // true = ajoutée sur la carte, pas encore dans le fichier
        public double OrigX, OrigY, OrigHdg;
        public bool OrigHasHdg;

        public void Remember()
        {
            IsNew = false;
            OrigX = X; OrigY = Y; OrigHdg = Hdg; OrigHasHdg = HasHdg;
        }

        // Déplacée ou tournée depuis la lecture du fichier
        public bool Changed
        {
            get
            {
                if (IsNew) return false;
                if (Math.Abs(X - OrigX) > 0.01 || Math.Abs(Y - OrigY) > 0.01) return true;
                return HasHdg && Math.Abs(Hdg - (OrigHasHdg ? OrigHdg : 0.0)) > 1e-4;
            }
        }
    }

    // Une piste d'une base (cap en degrés, longueur en mètres, position DCS du centre si connue)
    internal class Map_Runway
    {
        public double Hdg, Length, X, Y;
    }

    // Le code de la carte est rangé en plusieurs fichiers (partial) : Map_UI_View.<partie>.cs
    //   Runways, Parks, Background, Ground, Zoom, Paint, Plans, Clip, Grid, Bases, Hit, Spread, Mouse, MouseMove, MouseUp, Group
    // Ici : événements, sélection, champs communs, constructeur, Dispose.
    // Carte "vectorielle" de toute la map DCS : un point par base, sans image de fond.
    // Les positions viennent de db_airbases.lua, donc aucun décalage possible.
    // Molette = zoom, glisser = déplacer, clic = choisir une base.
    internal partial class Map_UI_View : UserControl
    {
        // Envoyé quand on clique sur une base (nom de la base)
        public event Action<string> BaseSelected;

        // Silhouette d'avion à côté des bases à plusieurs squadrons : seulement sur la carte de la campagne
        // (sur la carte de mission elle se confond avec les plans de vol voisins)
        public bool ShowSilhouettes = true;

        // Pistes des bases : false = chaque base n'est plus qu'un petit rond (le nom reste affiché)
        private bool _showRunways = true;
        public bool ShowRunways
        {
            get { return _showRunways; }
            set { _showRunways = value; Invalidate(); }
        }

        // Noms écrits sur la carte (bases, groupes au sol, zones, textes du fichier mission) : false = tous cachés
        // (les numéros des waypoints des plans de vol restent)
        private bool _showLabels = true;
        public bool ShowLabels
        {
            get { return _showLabels; }
            set { _showLabels = value; Invalidate(); }
        }

        // Zones AAA hachurées (groupe "aaa") : les cercles sont dans _drawingGroups["aaa"], les hachures sont dessinées par DrawAaaHatch
        private readonly List<Map_AaaZones.Hatch> _aaaHatch = new List<Map_AaaZones.Hatch>();

        public void SetAaaZones(List<AaaZone> zones)
        {
            SetDrawings("aaa", Map_AaaZones.Build(zones ?? new List<AaaZone>(), true, _aaaHatch));
        }

        // Dessin par-dessus la carte (juste avant la règle) : utilisé par la carte des événements du debrief
        public event Action<Graphics> OverlayPaint;

        // Envoyé quand on clique sur un vol (nom du groupe), ou "" pour désélectionner (carte de mission seulement)
        // (CTRL + clic : plusieurs vols ; la liste envoyée = tous les vols sélectionnés, vide = plus aucun)
        public event Action<List<string>> FlightsSelected;

        // Vol en surbrillance : les autres plans de vol sont estompés
        private string _selectedFlight = "";
        public string SelectedFlight
        {
            get { return _selectedFlight; }
            set
            {
                _selectedFlight = value ?? "";
                _selSet.Clear();
                if (_selectedFlight != "") _selSet.Add(_selectedFlight);
                Invalidate();
            }
        }

        // Tous les vols en surbrillance (sélection multiple) ; _selectedFlight = le dernier choisi
        private readonly HashSet<string> _selSet = new HashSet<string>();

        public void SetSelectedFlights(IEnumerable<string> names)
        {
            _selSet.Clear();
            foreach (string n in names) _selSet.Add(n);
            _selectedFlight = _selSet.Count > 0 ? _selSet.Last() : "";
            Invalidate();
        }

        // Clic sur un waypoint : (nom du vol, numéro du waypoint). Carte de mission seulement.
        public event Action<string, int> WaypointSelected;

        // Déplacement d'un waypoint à la souris (simulation) : pendant (vol, numéro, x, y) et au lâcher (vol, numéro)
        public event Action<string, int, double, double> WaypointMoving;
        public event Action<string, int> WaypointDropped;

        // Clic droit (mode crayon) : ajouter un waypoint sur un tronçon (vol, place du nouveau waypoint, x, y) / supprimer un waypoint (vol, numéro)
        public event Action<string, int, double, double> WaypointInsertRequested;
        public event Action<string, int> WaypointDeleteRequested;

        private bool _moveEnabled;
        private string _dragFlight = "";
        private int _dragIndex;
        private bool _dragMoved;
        private string _dragInfo = "";

        // Autorise à tirer les waypoints du vol sélectionné
        public bool AllowMove
        {
            get { return _moveEnabled; }
            set { _moveEnabled = value; Cursor = Cursors.Default; }
        }

        public void SetDragInfo(string text)
        {
            _dragInfo = text ?? "";
            Invalidate();
        }


        // Remplace les tracés d'un seul vol (déplacement en direct : pas besoin de tout reconstruire)
        public void ReplaceFlightDrawings(string name, List<Map_Drawing> fresh)
        {
            List<Map_Drawing> list;
            if (!_drawingGroups.TryGetValue("plans", out list)) return;

            var merged = new List<Map_Drawing>(list.Count + fresh.Count);
            foreach (Map_Drawing d in list)
                if (d.Name != name) merged.Add(d);
            merged.AddRange(fresh);

            _drawingGroups["plans"] = merged;
            Invalidate();
        }

        // Pendant un déplacement : la scène (fond, bases, autres vols) est dessinée une seule fois dans une image,
        // seul le vol déplacé est redessiné à chaque mouvement de souris -> fluide
        private Bitmap _dragCache;
        private string _cacheSkip = "";

        private void BuildDragCache()
        {
            DropDragCache();
            if (Width < 2 || Height < 2) return;

            _dragCache = new Bitmap(Width, Height, PixelFormat.Format32bppPArgb);
            _cacheSkip = _dragFlight;
            try
            {
                using (Graphics g2 = Graphics.FromImage(_dragCache))
                    PaintScene(g2);
            }
            finally { _cacheSkip = ""; }
        }

        private void DropDragCache()
        {
            if (_dragCache != null) { _dragCache.Dispose(); _dragCache = null; }
        }

        // Waypoint entouré d'un anneau doré (le vol choisi dans la liste ou cliqué sur la carte)
        private string _selWpFlight = "";
        private int _selWpIndex = -1;
        private double _selWpX, _selWpY;

        public void SetSelectedWaypoint(string flight, int index)
        {
            _selWpFlight = flight ?? "";
            _selWpIndex = index;
            List<Map_Drawing> list;
            if (_selWpFlight != "" && index >= 0 && _drawingGroups.TryGetValue("plans", out list))
            {
                Map_Drawing m = list.FirstOrDefault(d => d.Kind == "Marker" && d.Name == _selWpFlight && d.Index == index);
                if (m != null) { _selWpX = m.Points[0][0]; _selWpY = m.Points[0][1]; }
                else { _selWpFlight = ""; _selWpIndex = -1; }
            }
            Invalidate();
        }

        // La carte se centre sur le waypoint choisi (liste de droite). Le zoom reste, sauf si la carte est trop dézoomée pour voir quelque chose.
        public void CenterOnSelectedWaypoint()
        {
            if (_selWpFlight == "" || _selWpIndex < 0 || Width < 20 || Height < 20) return;

            _scale = Math.Max(_scale, 0.01f);
            _ox = Width / 2f - (float)(_selWpY * _scale);
            _oy = Height / 2f + (float)(_selWpX * _scale);
            _userMoved = true;
            CloseSpread(true);
            Invalidate();
        }

        // Vols superposés : des clics successifs au même endroit passent de l'un à l'autre
        private string _cycleKey = "";
        private int _cycleIndex;
        private Point _cycleAt;

        private List<Map_Base> _bases = new List<Map_Base>();
        private string _selectedName = "";

        // Transformation monde -> écran :  sx = _ox + y * _scale   et   sy = _oy - x * _scale
        // (DCS : x = nord, y = est ; à l'écran le nord est en haut)
        private float _scale = 0.002f;
        private float _fitScale = 0.002f;
        private float _ox, _oy;
        private bool _userMoved;        // vrai dès qu'on zoome ou déplace : on ne recadre plus tout seul

        // Déplacement à la souris
        private Point _lastMouse;
        private Point _downPoint;
        private bool _panning;

        // Règle (comme la carte F10 de DCS)
        private bool _rulerEnabled;
        private bool _hasA, _hasB;
        private double _ax, _ay, _bx, _by;
        private Point _mouse = Point.Empty;

        // Position sous la souris (X Y DCS + latitude / longitude) : petit contrôle posé sur la carte, un clic ou Alt+clic la copie
        private Label _lblCoord;
        private string _coordText = "";
        private Timer _coordTimer;
        private bool _altCopy;

        // Fond de carte pris sur le web (tuiles OpenStreetMap), assombri pour garder les noms lisibles
        private Map_Background _bg;
        private bool _showBg;
        private readonly Dictionary<string, List<Map_Drawing>> _drawingGroups = new Dictionary<string, List<Map_Drawing>>();
        private readonly HashSet<string> _shownGroups = new HashSet<string>();
        private static readonly string[] GroupOrder = { "spawn", "zones", "mission", "camp", "aaa", "radars", "threats", "ships", "plans", "draft" };      // du dessous au dessus

        // Tuiles plus fines : on attend que la vue ne bouge plus avant de les demander
        private readonly Timer _detailTimer = new Timer { Interval = 300 };
        private readonly Timer _tilePaintTimer = new Timer { Interval = 150 };     // une tuile qui arrive ne redessine pas tout : au plus une fois toutes les 150 ms
        private int _forceZoom;                                                    // 0 = niveaux automatiques ; sinon le niveau de zoom forcé (jusqu'à ce que le zoom change)
        private float _seenScale, _seenOx, _seenOy;
        private int _seenW, _seenH;
        private Map_Detail _hookedDetail;
        private ImageAttributes _dim;                                       // juste le mode de bord (pas de lignes entre les tuiles)
        private readonly SolidBrush _dimBrush = new SolidBrush(Color.FromArgb(115, 0, 0, 0));      // voile qui assombrit le fond

        private readonly Font _fontLabel = new Font("Segoe UI", 8.5f);
        private readonly Font _fontAlias = new Font("Segoe UI", 12f, FontStyle.Bold);
        private readonly Font _fontBold = new Font("Segoe UI", 9f, FontStyle.Bold);

        private static readonly Color ColBlue = Color.FromArgb(70, 140, 255);
        private static readonly Color ColRed = Color.FromArgb(235, 70, 70);
        private static readonly Color ColOther = Color.FromArgb(170, 170, 170);

        public Map_UI_View()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                   | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Color.FromArgb(26, 34, 46);

            _detailTimer.Tick += DetailTick;
            _tilePaintTimer.Tick += (s, e) => { _tilePaintTimer.Stop(); Invalidate(); };
            _spreadTimer.Tick += SpreadTick;
            _areaMsgTimer.Tick += (s, e) => { _areaMsgTimer.Stop(); _areaMsg = ""; Invalidate(); };
            _dim = new ImageAttributes();
            _dim.SetWrapMode(WrapMode.TileFlipXY);      // évite les fines lignes entre les tuiles
        }


        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                DropPlayBmp();
                _detailTimer.Stop();
                _detailTimer.Dispose();
                _tilePaintTimer.Stop();
                _tilePaintTimer.Dispose();
                _spreadTimer.Stop();
                _spreadTimer.Dispose();
                _areaMsgTimer.Stop();
                _areaMsgTimer.Dispose();
                if (_coordTimer != null) { _coordTimer.Stop(); _coordTimer.Dispose(); }
                DropDragCache();
                _dim.Dispose();
                _dimBrush.Dispose();
                _fontLabel.Dispose();
                _fontBold.Dispose();
                _fontBrand.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
