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
    // Carte des événements du debrief : même fond et même projection que la carte de mission,
    // avec une icône par type d'événement et les plans de vol en filigrane.
    // Filtres : camp -> vol -> avion, plus un bouton par famille d'icônes.
    // Ce fichier : champs, constructeur, fermeture. Le reste est réparti dans les fichiers Map_Events_Form.*.cs
    internal partial class Map_Events_Form : Form
    {
        private readonly string _campaign;
        private readonly string _file;
        private readonly bool _justGenerated;

        private Map_UI_View _view;
        private Map_Background _background;

        // Données
        private readonly List<Map_Event> _all = new List<Map_Event>();      // tout le fichier, trié par heure
        private List<Map_Event> _shown = new List<Map_Event>();             // ceux qui ont une position et passent les filtres, triés par couche (dessin)
        private Map_Event _selected;
        private string _title = "";
        private int _unmatched;
        private string _loadError = "";

        // Plans de vol (filigrane) : tronçons par vol, et camp de chaque vol
        private readonly Dictionary<string, List<Map_Drawing>> _planLegs = new Dictionary<string, List<Map_Drawing>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _flightSide = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private string _planInfo = "";

        // Joueurs (clients) de chaque vol, lus dans la table "players" du fichier (écrite par DEBRIEF_ExportMap.lua)
        private readonly Dictionary<string, List<string>> _flightPlayers = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _unitPlayer = new Dictionary<string, string>(StringComparer.Ordinal);                  // avion -> joueur (fichier debrief)
        private readonly Dictionary<string, List<string>> _flightUnits = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);  // vol -> ses avions (fichier mission, même sans événement)
        // Noms de remplacement (Init\various_table.lua de la campagne) : TypeAlias (types d'avion) et BaseNameAlias (bases)
        private readonly Dictionary<string, string> _typeAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _baseAlias = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _unitType = new Dictionary<string, string>(StringComparer.Ordinal);       // avion -> type DCS exact (fichier mission ou événements)
        private CheckBox _chkRunways;
        private bool _samInFile;           // le fichier debrief contient les sites SAM de SA mission (table "samSites")
        private List<Map_Drawing> _samDraw = new List<Map_Drawing>();     // cercles des menaces SAM
        private class AaaHatch { public Color Color; public List<double[]> Pts = new List<double[]>(); }
        private readonly List<AaaHatch> _aaaHatch = new List<AaaHatch>();     // surfaces hachurées (dessinées par PaintEvents, comme les cartes de la guerre du Vietnam)
        private const bool AaaOval = true;                                    // true : zones jointes = un ovale (enveloppe des cercles) ; false : simple fusion des cercles
        private List<Map_Drawing> _aaaDraw = new List<Map_Drawing>();     // zones AAA à éviter (script AAA_Barrage) : cercles seuls, ou contour commun des cercles qui se chevauchent
        private readonly List<AaaZone> _aaaZones = new List<AaaZone>();   // les zones AAA telles que lues dans le fichier
        private CheckBox _chkBorders, _chkSam, _chkAaa, _chkTracks, _chkTObj;
        private readonly List<Map_Event> _targetObjs = new List<Map_Event>();   // éléments de la target list : ceux des cibles des packages (intacts au début) + ceux proches d'un bombardement ; hors liste d'événements
        private string _pkgInfo = "";                                            // résumé des cibles des packages (barre d'état)
        private int _pkgId = -100000;                                            // ids des éléments des cibles des packages (négatifs, loin de ceux du fichier)
        private readonly StringBuilder _tlog = new StringBuilder();             // journal des cibles des packages (voir TLog)
        private string _tlogFile = "";
        private int _tlogPaints;                                                 // bilans de dessin déjà écrits dans le journal (limité)
        private string _tlogPaintKey = "";
        private readonly List<Map_Track> _tracks = new List<Map_Track>();    // traces des joueurs (fichier DebriefTracks)
        private bool _tracksComplete;                                        // la ligne F de fin est là ; sinon DCS a planté ou la mission s'est arrêtée net
        private bool _flightsInFile;       // le fichier debrief contient les vols de SA mission (table "flights") : plans et avions viennent de là
        private readonly HashSet<string> _clientUnits = new HashSet<string>(StringComparer.Ordinal);                                      // avions en slot Client/Player dans le fichier mission

        // Filtres
        private string _selSide = "", _selFlight = "", _selUnit = "";
        private bool _syncFilter, _syncSel;
        private readonly Dictionary<string, bool> _groupOn = new Dictionary<string, bool>();

        // Contrôles
        private ComboBox _cmbFlight, _cmbUnit;
        // 3 lignes de choix : 0 = avions, 1 = hélicoptères, 2 = tireurs au sol. Une seule est active à la fois.
        private readonly ComboBox[] _fCombo = new ComboBox[3], _uCombo = new ComboBox[3];
        private static readonly string[] RowTitle = { "Aircraft:", "Helicopters:", "Ground:" };
        private static readonly string[] RowAllFlights = { "All flights", "All helicopter flights", "All ground shooters" };
        private static readonly string[] RowAllUnits = { "All aircraft", "All choppers", "All units" };
        private readonly List<Control> _rowCtrls = new List<Control>();         // lignes 2 et 3 (cachées par le bouton)
        private readonly List<Control> _mapRowCtrls = new List<Control>();      // ligne "Map style" : remonte quand les lignes 2 et 3 sont cachées
        private Button _btnSelRows;
        private bool _selRowsOpen = true;
        private Panel _topBarOuter;
        private readonly HashSet<string> _heliFlights = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _gndSide = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);    // groupe au sol qui a détruit quelque chose -> son camp
        private bool _selFromList;             // le dernier événement choisi l'a été dans la liste de droite : il ne change ni la sélection du haut ni la liste
        private CheckBox _chkKills, _chkPlans, _chkBg, _chkRuler;
        private CheckBox _chkTime;                  // curseur de temps : les traces ne montrent que la période [T - longueur, T]
        private TrackBar _barTime;
        private TrackBar _barTrail;                // longueur de la traîne : de 30 s à 20 min, puis "All"
        private Label _lblTime, _lblTrail, _lblSpeed;
        private Button _btnPlay, _btnSlow, _btnFast;
        private CheckBox _chkFollow;               // la carte suit l'avion choisi
        private Panel _timePanel;
        private Timer _playTimer;
        private double _tNow;                       // heure du curseur (secondes), avec les décimales de la lecture
        private bool _syncBar;                      // vrai quand c'est le programme qui bouge la barre (pas l'utilisateur)
        private int _lastTick;
        private static readonly double[] PlaySpeeds = { 1, 2, 5, 10, 20, 50, 100, 200, 500 };
        private int _speedIdx = 1;                  // x2 au départ
        private ListView _list, _listNoPos;
        private TextBox _details;
        private BufferedPanel _iconBox;        // grosse icône de l'événement choisi (panneau de droite)
        private BufferedPanel _stats;          // ligne de bilan sous la barre des filtres
        private string _statsTitle = "";
        private readonly List<StatGroup> _statGroups = new List<StatGroup>();
        private int _statsLayoutW = -1;
        private readonly Font _statFont = new Font("Segoe UI", 9f);
        private readonly Font _statBold = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private readonly Font _statCap = new Font("Segoe UI", 7.5f, FontStyle.Bold);
        private readonly Font _statGlyph = new Font("Segoe UI Symbol", 10f);
        private Label _lblStatus, _lblNoPos, _lblList;
        private ToolTip _tip, _hoverTip;

        // Dessin
        private const float CellPx = 40f;          // les bombes et les décors se regroupent par case de 40 pixels (icônes deux fois plus grandes)
        private float _pxPerM = 0f;                // pixels par mètre au zoom actuel (sert à la taille réelle des camions et des cratères)
        private const float FamilyMinPx = 14f;                      // longueur mini à l'écran d'une icône (camion, char, bâtiment, avion au sol...)
        private const float CraterMinPx = 8f, CraterDefaultM = 6f;  // cratère : diamètre mini à l'écran, diamètre réel d'une bombe de 87 kg
        private float _iconScale = 2f;             // taille des icônes sur la carte : 2 = deux fois la taille d'origine, jusqu'à 4,5 quand on zoome fort
        private const float IconScaleMin = 2f, IconScaleMax = 3f;
        private float _iconMul = 1f;                // réglage des boutons "icônes plus petites / plus grandes" : multiplie la taille automatique (0,4 à 3)
        private Splitter _splitRight;
        private ComboBox _cmbStyle;
        private CheckBox _chkRight;                 // montre / cache la partie droite (listes et détails)
        private CheckBox _chkLeft;                  // montre / cache la colonne d'outils de gauche
        private CheckBox _chkLabels, _chkSpread;       // _chkSpread : icônes superposées écartées les unes des autres (trait pointillé vers le vrai lieu)
        private const float ZoomStartPxKm = 20f, ZoomFullPxKm = 2000f;   // en dessous de 20 pixels par km : taille normale ; à 2000 pixels par km (zoom maximum de la carte) : taille maximale
        private static readonly string[] Layers = { "bomb", "scenery", "static", "ground", "ship", "landing", "oldsar", "crew", "damage", "rescue", "air" };    // du dessous au dessus
        private readonly Font _fontBold = new Font("Segoe UI", 9f, FontStyle.Bold);
        private readonly StringFormat _sfCenter = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        private readonly List<Hit> _hits = new List<Hit>();
        private string _hoverKey = "";
        private class GroundMember { public string Name = "", Type = ""; public double X, Y; }
        private class GroundGroup { public string Side = ""; public List<GroundMember> Units = new List<GroundMember>(); }
        private readonly Dictionary<string, GroundGroup> _groundGroups = new Dictionary<string, GroundGroup>(StringComparer.OrdinalIgnoreCase);

        // Éléments liés au vol mis en avant, en second plan : l'avion qui l'a abattu, ceux qu'il a abattus (vol -> avions ; "" = tout le vol)
        private readonly Dictionary<string, HashSet<string>> _related = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Map_Event> _gndKillers = new List<Map_Event>();      // événements du vol mis en avant causés par un tueur au sol
        private string _relKey = "\u0001";
        private CheckBox _chkHide;                 // coché : les événements hors du vol / avion choisi sont cachés ; sinon ils restent en filigrane
        private bool _comboFromClick;               // les listes du haut ont été réglées par un clic sur la carte (un clic dans le vide les remet sur "All")
        private string _focus = "";                 // vol mis en avant par un clic (icône, tracé, plan de vol) ; "" = aucun
        private string _focusNow = "";              // idem, figé au début de chaque dessin (le filtre "Flight" passe avant)
        // Vols AJOUTÉS à la mise en avant par CTRL + clic (le vol principal reste dans _selFlight / _focus). Vide = un seul vol, comme avant.
        private readonly HashSet<string> _extraFlights = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private string ExtraKey { get { return string.Join(",", _extraFlights.OrderBy(x => x, StringComparer.Ordinal).ToArray()); } }
        private bool InFocus(string flight) { return !string.IsNullOrEmpty(flight) && (string.Equals(flight, _focusNow, StringComparison.OrdinalIgnoreCase) || _extraFlights.Contains(flight)); }
        private bool InSelFlight(string flight) { return flight == _selFlight || (!string.IsNullOrEmpty(flight) && _extraFlights.Contains(flight)); }
        private Bitmap _ghost;                      // icône d'un événement hors du vol mis en avant : dessinée ici puis recopiée très pâle
        private ImageAttributes _ghostAttr;
        private Point _downPt;

        private class Hit
        {
            public float X, Y, R;
            public Map_Event Ev;                // un seul événement ...
            public List<Map_Event> Items;       // ... ou un tas (bombes, décors)
        }

        private class Cluster
        {
            public readonly List<Map_Event> Items = new List<Map_Event>();
            public float SX, SY;
        }

        // Contour d'un avion vu de dessus, nez en haut (de -1 à +1), le même que sur la carte des bases
        private static readonly PointF[] JetShape =
        {
            new PointF(0f, -1f), new PointF(0.12f, -0.55f), new PointF(0.12f, -0.15f), new PointF(0.95f, 0.35f),
            new PointF(0.95f, 0.5f), new PointF(0.12f, 0.3f), new PointF(0.1f, 0.7f), new PointF(0.4f, 0.9f),
            new PointF(0.4f, 1f), new PointF(0f, 0.92f), new PointF(-0.4f, 1f), new PointF(-0.4f, 0.9f),
            new PointF(-0.1f, 0.7f), new PointF(-0.12f, 0.3f), new PointF(-0.95f, 0.5f), new PointF(-0.95f, 0.35f),
            new PointF(-0.12f, -0.15f), new PointF(-0.12f, -0.55f)
        };

        // eventsFile : chemin complet de "DebriefEvents <n>.lua" ; justGenerated : même sens que pour la carte de mission (lecture du .miz pour les plans de vol)
        public Map_Events_Form(string campaignName, string eventsFile, bool justGenerated = false)
        {
            _campaign = campaignName ?? "";
            _file = eventsFile ?? "";
            _justGenerated = justGenerated;
            Map_Web.UseCampaign(_campaign);         // le style de tuiles est propre à chaque campagne

            foreach (string g in Layers) _groupOn[g] = true;

            BuildUi();
            Map_MagVar.Setup(_view, _campaign);
            LoadEvents();
            TLogStart();
            EstimateKillTimes();
            MarkDestroyedTargetObjects(false);
            SetTargetObjectTimes();
            LoadTracks();
            SetupTimeBar();
            if (_chkTime.Enabled) _chkTime.Checked = true;          // Time coché à l'ouverture (si la mission a des traces)
            LoadAliases();
            FillFlights();

            Map_Background cached = null;
            try { cached = Map_Web.TryLoadCached(_campaign); }
            catch (Exception ex) { FormUtils.LogRegister("Map_Events_Form | fond web : " + ex.Message); }
            if (cached != null) UseBackground(cached);
            LoadBases();

            ApplyFilters();

            Shown += (s, e) =>
            {
                LoadPlans();
                ApplyOverlays();
                LoadPackageTargets();       // éléments des cibles des packages (ATO du briefing + targetlist + .miz joué)
                FitAll();
                if (_background == null) BuildBackgroundAsync();        // pas de fond en cache : on le construit (comme les autres cartes)
            };
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (_playTimer != null) { _playTimer.Stop(); _playTimer.Dispose(); }
            _view.PlayCache = false;
            _view.OverlayPaint -= PaintEvents;
            _hoverTip.Dispose();
            if (_ghost != null) _ghost.Dispose();
            if (_ghostAttr != null) _ghostAttr.Dispose();
            _tip.Dispose();
            _fontBold.Dispose();
            _statFont.Dispose();
            _statBold.Dispose();
            _statCap.Dispose();
            _statGlyph.Dispose();
            _sfCenter.Dispose();
            if (_background != null) _background.Dispose();
            base.OnFormClosed(e);
        }
    }
}
