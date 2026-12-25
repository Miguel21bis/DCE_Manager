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
    // Un événement du debrief = une entrée de "DebriefEvents <n>.lua" (écrit par DEBRIEF_ExportMap.lua)
    internal class Map_Event
    {
        public int Id;
        public double T;                    // secondes depuis le début de la mission
        public string Kind = "";            // air_lost, ground_kill, ship_kill, static_kill, scenery_kill, eject, pilot_dead, pilot_sar, bomb
        public string Name = "", Flight = "", Side = "", Category = "", Type = "", Pilot = "";
        public bool HasPos;
        public double X, Y, Z;              // x = vers le NORD, y = vers l'EST (comme la carte de mission)
        public string PosSrc = "";          // eject, sar_approx, oob_start, scen, sar, impact : d'où vient la position
        public string Killer = "", KillerFlight = "", KillerSide = "", KillerType = "", KillerCategory = "";
        public bool Friendly;
        public string Target = "", Element = "", Status = "", Weapon = "", Cause = "", Info = "", Unit = "";
        public double Mass;
        public string KillerGroup = "";     // tueur au sol : son groupe (voir _groundGroups) et sa position de départ
        public bool HasKillerPos;
        public bool GroundKiller;           // le tueur est un groupe au sol : KillerFlight contient alors le nom de son groupe (sert de "vol" pour la sélection)
        public double KX, KY;
        public double Health = -1;          // avion endommagé (kind damage) : vie restante en %, -1 = inconnue
        public int MissionNo;
        public bool Current = true;         // faux = pilote resté d'une mission précédente
        public string Group = "";           // couche d'affichage (voir Map_Events_Form.GroupOf)
        public double DeadAt = -1;          // élément de cible : heure où il est détruit dans CETTE mission (-1 = pas détruit)
        public string Pkg = "";             // élément d'une cible de package : "Pack 22 (Road Bridge Vihn-5)"
        public List<string> PkgFlights;     // élément d'une cible de package : les vols qui l'avaient en task (null = pas une cible de package)
        public bool TimeGuess;              // destruction sans heure dans le fichier : heure estimée d'après la bombe la plus proche
    }

    // Panneau sans scintillement (pour la grosse icône et la ligne de bilan)
    internal class BufferedPanel : Panel
    {
        public BufferedPanel() { DoubleBuffered = true; ResizeRedraw = true; }
    }

    // Une pastille du bilan : symbole, libellé, nombre
    // Trace de vol d'un joueur (fichier DebriefTracks <n>.txt, écrit en jeu par DCE_InGame)
    internal class Map_Track
    {
        public int Id;
        public string Unit = "", Player = "", Type = "", Side = "", Flight = "";
        public List<double[]> Pts = new List<double[]>();       // { t (s), x (nord), y (est), z (altitude m) }
    }

    internal class AaaZone
    {
        public string Name = "", Owner = "";
        public double X, Y, R;
    }

    internal class StatChip
    {
        public string Glyph = "", Label = "";
        public int Value;
        public Color Color = Color.Gray;
        public Rectangle Box;
        public int GlyphW, LabelW, ValueW;
    }

    internal class StatGroup
    {
        public string Title = "";
        public Point TitlePos;
        public int TitleW;
        public List<StatChip> Chips = new List<StatChip>();
    }
}
