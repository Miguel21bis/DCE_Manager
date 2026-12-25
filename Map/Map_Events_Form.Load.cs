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
    // Carte des événements du debrief : lecture du fichier DebriefEvents, des alias, des bases, style de la carte web
    // IMapStyleSwitcher : le bouton "Use OpenStreetMap" du message de la carte (refus du serveur de tuiles) appelle SwitchToOsm
    internal partial class Map_Events_Form : IMapStyleSwitcher
    {
        // ------------------------------------------------------------------
        //  Lecture des données
        // ------------------------------------------------------------------

        private static string Str(LuaTable t, string key)
        {
            object v = t[key];
            return v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
        }

        private static bool Num(LuaTable t, string key, out double d)
        {
            d = 0;
            object v = t[key];
            if (v == null || v is bool || v is string) return false;
            try { d = Convert.ToDouble(v, CultureInfo.InvariantCulture); return true; }
            catch { return false; }
        }

        private static string GroupOf(Map_Event e)
        {
            switch (e.Kind)
            {
                case "air_lost": return "air";
                case "ground_kill": return "ground";
                case "ship_kill": return "ship";
                case "static_kill": return "static";
                case "scenery_kill": return "scenery";
                case "eject":
                case "pilot_dead": return "crew";
                case "pilot_sar": return e.Current ? "crew" : "oldsar";
                case "rescue": return "rescue";
                case "landing": return "landing";
                case "damage": return "damage";
                case "bomb": return "bomb";
                case "target_obj": return "tobj";
                default: return "";
            }
        }

        private void LoadEvents()
        {
            try
            {
                if (!File.Exists(_file)) { _loadError = "File not found: " + _file; return; }

                using (Lua lua = new Lua())
                {
                    lua.DoFile(_file);
                    LuaTable root = lua["debriefEvents"] as LuaTable;
                    LuaTable inc = root == null ? null : root["incidents"] as LuaTable;
                    if (inc == null) { _loadError = "No 'incidents' table in " + Path.GetFileName(_file); return; }

                    string mission = Str(root, "mission");
                    _title = "Mission " + mission + (Str(root, "campaign") != "" ? " - " + Str(root, "campaign") : "");
                    double un;
                    if (Num(root, "unmatched", out un)) _unmatched = (int)un;

                    // Joueurs : "unitPlayers" (avion -> joueur) et "players" (vol -> joueurs). Absents des anciens fichiers : la liste s'affiche alors sans noms.
                    LuaTable up = root["unitPlayers"] as LuaTable;
                    if (up != null)
                    {
                        foreach (object uk in up.Keys)
                        {
                            string unit = Convert.ToString(uk, CultureInfo.InvariantCulture);
                            string who = Convert.ToString(up[uk], CultureInfo.InvariantCulture);
                            if (string.IsNullOrEmpty(unit) || string.IsNullOrEmpty(who)) continue;
                            _unitPlayer[unit] = who;
                            AddPlayer(FlightOfUnit(unit), who);
                        }
                    }
                    LuaTable pl = root["players"] as LuaTable;
                    if (pl != null)
                    {
                        foreach (object fk in pl.Keys)
                        {
                            LuaTable names = pl[fk] as LuaTable;
                            if (names == null) continue;
                            foreach (object nk in names.Keys)
                                AddPlayer(Convert.ToString(fk, CultureInfo.InvariantCulture), Convert.ToString(names[nk], CultureInfo.InvariantCulture));
                        }
                    }

                    // Menaces SAM et zones AAA de la mission jouée (absentes des anciens fichiers : les SAM viennent alors du .miz actuel)
                    LuaTable sams = root["samSites"] as LuaTable;
                    if (sams != null)
                    {
                        _samInFile = true;
                        foreach (object sk in sams.Keys)
                        {
                            LuaTable sm = sams[sk] as LuaTable;
                            double sx, sy, sr;
                            if (sm == null || !Num(sm, "x", out sx) || !Num(sm, "y", out sy) || !Num(sm, "range", out sr) || sr <= 0) continue;
                            _samDraw.Add(MakeCircle(Str(sm, "name"), Str(sm, "label") + (sm["hidden"] is bool && (bool)sm["hidden"] ? " (hidden)" : ""), "threats", sx, sy, sr, Str(sm, "side") == "red", false));
                        }
                    }
                    // Éléments de la target list (bâtiments ajoutés = static, bâtiments de la carte = MapObject) proches d'un bombardement et encore debout
                    LuaTable tobjs = root["targetObjects"] as LuaTable;
                    if (tobjs != null)
                    {
                        int nTo = 0;
                        foreach (object tk in tobjs.Keys)
                        {
                            LuaTable to = tobjs[tk] as LuaTable;
                            double tx, ty, td;
                            if (to == null || !Num(to, "x", out tx) || !Num(to, "y", out ty)) continue;
                            var te = new Map_Event
                            {
                                Id = --nTo, Kind = "target_obj", Name = Str(to, "name"), Target = Str(to, "target"), Side = Str(to, "side"),
                                Category = Str(to, "class"), Type = Str(to, "type"), Status = Str(to, "state"),
                                HasPos = true, X = tx, Y = ty, PosSrc = "scen"
                            };
                            if (Num(to, "dist", out td)) te.Info = td.ToString("0", CultureInfo.InvariantCulture);
                            te.Group = "tobj";
                            _targetObjs.Add(te);
                        }
                    }

                    // Groupes au sol qui ont tué quelque chose : tous leurs éléments (position de départ). Absent des anciens fichiers.
                    LuaTable ggs = root["groundGroups"] as LuaTable;
                    if (ggs != null)
                    {
                        foreach (object gk in ggs.Keys)
                        {
                            LuaTable gt = ggs[gk] as LuaTable;
                            if (gt == null) continue;
                            var gg = new GroundGroup { Side = Str(gt, "side") };
                            LuaTable us = gt["units"] as LuaTable;
                            if (us != null)
                                foreach (object uk in us.Keys)
                                {
                                    LuaTable ut = us[uk] as LuaTable;
                                    double ux, uy;
                                    if (ut == null || !Num(ut, "x", out ux) || !Num(ut, "y", out uy)) continue;
                                    gg.Units.Add(new GroundMember { Name = Str(ut, "name"), Type = Str(ut, "type"), X = ux, Y = uy });
                                }
                            _groundGroups[gk.ToString()] = gg;
                        }
                    }

                    LuaTable aaas = root["aaaZones"] as LuaTable;
                    if (aaas != null)
                    {
                        foreach (object ak in aaas.Keys)
                        {
                            LuaTable az = aaas[ak] as LuaTable;
                            double ax, ay, ar;
                            if (az == null || !Num(az, "x", out ax) || !Num(az, "y", out ay) || !Num(az, "radius", out ar) || ar <= 0) continue;
                            _aaaZones.Add(new AaaZone { Name = Str(az, "name").Replace("AAA_ZONE_", ""), Owner = Str(az, "owner") == "red" ? "red" : "blue", X = ax, Y = ay, R = ar });
                        }
                    }

                    // Vols de la mission jouée : camp, plan (waypoints), avions et slots clients. Absent des anciens fichiers.
                    LuaTable fl = root["flights"] as LuaTable;
                    if (fl != null)
                    {
                        foreach (object fk in fl.Keys)
                        {
                            LuaTable f = fl[fk] as LuaTable;
                            string fname = Convert.ToString(fk, CultureInfo.InvariantCulture);
                            if (f == null || fname == "") continue;
                            _flightsInFile = true;
                            _flightSide[fname] = Str(f, "side");

                            LuaTable pts = f["points"] as LuaTable;
                            if (pts != null)
                            {
                                var leg = new Map_Drawing { Name = fname, Kind = "Line" };
                                var order = new List<KeyValuePair<double, object>>();
                                foreach (object pk in pts.Keys)
                                {
                                    try { order.Add(new KeyValuePair<double, object>(Convert.ToDouble(pk, CultureInfo.InvariantCulture), pk)); } catch { }
                                }
                                order.Sort((x, y) => x.Key.CompareTo(y.Key));
                                foreach (KeyValuePair<double, object> kv in order)
                                {
                                    LuaTable pt = pts[kv.Value] as LuaTable;
                                    double px, py;
                                    if (pt != null && Num(pt, "x", out px) && Num(pt, "y", out py)) leg.Points.Add(new double[] { px, py });
                                }
                                if (leg.Points.Count >= 2) _planLegs[fname] = new List<Map_Drawing> { leg };
                            }

                            LuaTable us = f["units"] as LuaTable;
                            if (us != null)
                            {
                                var names = new List<string>();
                                foreach (object uk in us.Keys)
                                {
                                    LuaTable u = us[uk] as LuaTable;
                                    string uname = u == null ? "" : Str(u, "name");
                                    if (uname == "") continue;
                                    names.Add(uname);
                                    if (Str(u, "client") == "True" || Str(u, "client") == "true") _clientUnits.Add(uname);
                                }
                                if (names.Count > 0) _flightUnits[fname] = names;
                            }
                        }
                        if (_flightsInFile) _planInfo = "Flight plans: from this debriefing.";
                    }

                    foreach (object key in inc.Keys)
                    {
                        LuaTable t = inc[key] as LuaTable;
                        if (t == null) continue;

                        var e = new Map_Event();
                        double d;
                        if (Num(t, "id", out d)) e.Id = (int)d;
                        if (Num(t, "t", out d)) e.T = d;
                        e.Kind = Str(t, "kind");
                        e.Name = Str(t, "name"); e.Flight = Str(t, "flight"); e.Side = Str(t, "side");
                        e.Category = Str(t, "category"); e.Type = Str(t, "type"); e.Pilot = Str(t, "pilot");
                        double x, y;
                        if (Num(t, "x", out x) && Num(t, "y", out y)) { e.HasPos = true; e.X = x; e.Y = y; }
                        if (Num(t, "z", out d)) e.Z = d;
                        e.PosSrc = Str(t, "posSrc");
                        e.Killer = Str(t, "killer"); e.KillerFlight = Str(t, "killerFlight"); e.KillerSide = Str(t, "killerSide");
                        e.KillerType = Str(t, "killerType"); e.KillerCategory = Str(t, "killerCategory");
                        e.KillerGroup = Str(t, "killerGroup");
                        double kx, ky;
                        if (Num(t, "killerX", out kx) && Num(t, "killerY", out ky)) { e.HasKillerPos = true; e.KX = kx; e.KY = ky; }
                        e.Friendly = t["friendly"] is bool && (bool)t["friendly"];
                        e.Target = Str(t, "target"); e.Element = Str(t, "element"); e.Status = Str(t, "status");
                        e.Weapon = Str(t, "weapon"); e.Cause = Str(t, "cause"); e.Info = Str(t, "info"); e.Unit = Str(t, "unit");
                        if (Num(t, "mass", out d)) e.Mass = d;
                        if (Num(t, "health", out d)) e.Health = d;
                        if (Num(t, "missionNo", out d)) e.MissionNo = (int)d;
                        object cur = t["current"];
                        e.Current = !(cur is bool) || (bool)cur;
                        e.Group = GroupOf(e);
                        if (e.Kind == "static_kill" && RxDecorStatic.IsMatch((e.Type ?? "") + " " + (e.Name ?? ""))) continue;        // sacs de sable, filets de camouflage : ni comptés ni affichés (anciens fichiers)
                        _all.Add(e);
                    }
                }

                _all.Sort((a, b) => { int c = a.T.CompareTo(b.T); return c != 0 ? c : a.Id.CompareTo(b.Id); });

                // Camp de chaque vol : lu dans les événements (victime ou tueur)
                foreach (Map_Event e in _all)
                {
                    if (e.Kind == "air_lost" && e.Name != "" && e.Type != "" && !_unitType.ContainsKey(e.Name)) _unitType[e.Name] = e.Type;
                    if (e.Killer != "" && e.KillerFlight != "" && e.KillerType != "" && !_unitType.ContainsKey(e.Killer)) _unitType[e.Killer] = e.KillerType;
                    if (e.Flight != "" && e.Side != "" && !_flightSide.ContainsKey(e.Flight)) _flightSide[e.Flight] = e.Side;
                    if (e.KillerFlight != "" && e.KillerSide != "" && !_flightSide.ContainsKey(e.KillerFlight)) _flightSide[e.KillerFlight] = e.KillerSide;
                }

                // Tireurs au sol qui ont détruit quelque chose : leur groupe sert de "vol" pour la 3e ligne de choix
                foreach (Map_Event e in _all)
                {
                    if (e.Killer == "" || e.KillerFlight != "" || e.KillerGroup == "" || e.Killer == e.Name) continue;     // un statique qui saute seul n'est pas un tireur
                    e.KillerFlight = e.KillerGroup;
                    e.GroundKiller = true;
                    if (!_gndSide.ContainsKey(e.KillerGroup)) _gndSide[e.KillerGroup] = e.KillerSide;
                    if (e.KillerType != "" && !_unitType.ContainsKey(e.Killer)) _unitType[e.Killer] = e.KillerType;
                }
            }
            catch (Exception ex)
            {
                _loadError = "The events file could not be read: " + ex.Message;
                FormUtils.LogRegister("Map_Events_Form | lecture : " + ex);
            }
        }

        // Init\various_table.lua : blocs BaseNameAlias et TypeAlias, lignes ["nom"] = "alias"
        private void LoadAliases()
        {
            _typeAlias.Clear();
            _baseAlias.Clear();
            try
            {
                string file = Path.Combine(ParamConf.PATH_SavedGames_DCS, @"Mods\tech\DCE\Missions\Campaigns", _campaign, "Init", "various_table.lua");
                if (!File.Exists(file)) return;

                string block = "";
                foreach (string raw in File.ReadAllLines(file))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("--")) continue;
                    if (line.StartsWith("BaseNameAlias")) { block = "base"; continue; }
                    if (line.StartsWith("TypeAlias")) { block = "type"; continue; }
                    if (block == "") continue;
                    if (line.StartsWith("}")) { block = ""; continue; }

                    Match m = Regex.Match(line, "^\\[\"(.+?)\"\\]\\s*=\\s*\"(.*?)\"");
                    if (!m.Success) continue;
                    if (block == "base") _baseAlias[m.Groups[1].Value] = m.Groups[2].Value;
                    else _typeAlias[m.Groups[1].Value] = m.Groups[2].Value;
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Events_Form | various_table : " + ex.Message);
            }
        }

        // Type d'avion tel qu'on l'affiche : l'alias s'il existe, sinon le type DCS exact
        private string TypeName(string type)
        {
            if (string.IsNullOrEmpty(type)) return "";
            string a;
            return _typeAlias.TryGetValue(type, out a) && a != "" ? a : type;
        }

        private string TypeOfUnit(string unit)
        {
            string t;
            return _unitType.TryGetValue(unit ?? "", out t) ? TypeName(t) : "";
        }

        // Types différents des avions d'un vol : "F-105D" ou "F-4E, F-105D"
        private string TypesOfFlight(string flight)
        {
            var list = new List<string>();
            foreach (string n in UnitsOfFlight(flight))
            {
                string t = TypeOfUnit(n);
                if (t != "" && !list.Contains(t)) list.Add(t);
            }
            return string.Join(", ", list);
        }

        // Bases de la campagne (repères) : mêmes données que la carte de mission
        private void LoadBases()
        {
            var markers = new List<Map_Base>();
            try
            {
                var loaded = new Parser_db_airbases().Load_db_airbases(_campaign);
                foreach (KeyValuePair<string, AirbaseInfo> kv in loaded)
                {
                    AirbaseInfo a = kv.Value;
                    bool placed = !(a.X == 0 && a.Y == 0) && Math.Abs(a.X) < 1e7 && Math.Abs(a.Y) < 1e7;
                    if (!placed) continue;

                    markers.Add(new Map_Base
                    {
                        Name = kv.Key,
                        X = a.X,
                        Y = a.Y,
                        Side = a.Side,
                        Inactive = a.Inactive,
                        Alias = BaseAlias(kv.Key, a.AliasName),
                        IsFarp = kv.Key.IndexOf("FARP", StringComparison.OrdinalIgnoreCase) >= 0,
                        Runways = a.Runways == null ? new List<Map_Runway>()
                            : a.Runways.Select(rw => new Map_Runway { Hdg = rw.Hdg, Length = rw.Length, X = rw.X, Y = rw.Y }).ToList()
                    });
                }
                Map_RunwayData.Fill(_campaign, markers, _background != null ? _background.Proj : null);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Events_Form | bases : " + ex.Message);
            }
            _view.SetBases(markers);
        }

        private string BaseAlias(string name, string fromDb)
        {
            string a;
            if (_baseAlias.TryGetValue(name, out a) && a != "") return a;
            return string.IsNullOrWhiteSpace(fromDb) ? "" : fromDb;
        }

        // Nouveau style de tuiles : même calage que les autres cartes, on recharge le fond de ce style (ou on le construit s'il n'est pas en cache)
        private void StyleChanged()
        {
            if (_building)
            {
                _cmbStyle.SelectedIndex = Math.Max(0, Map_Web.Styles.FindIndex(x => x.Id == Map_Web.CurrentStyle.Id));
                return;
            }

            Map_Web.UseCampaign(_campaign);
            Map_Web.CurrentStyle = Map_Web.Styles[_cmbStyle.SelectedIndex];

            if (_background != null)
            {
                _view.SetBackground(null);
                _background.Dispose();
                _background = null;
            }

            Map_Background cached = null;
            try { cached = Map_Web.TryLoadCached(_campaign); }
            catch (Exception ex) { FormUtils.LogRegister("Map_Events_Form | style : " + ex.Message); }

            if (cached != null) UseBackground(cached);
            else
            {
                _view.ShowBackground = false;
                BuildBackgroundAsync();         // pas en cache : même construction que la carte de campagne
            }
        }

        // Bouton "Use OpenStreetMap" du message de la carte : même chose que choisir le style OpenStreetMap dans la liste
        public void SwitchToOsm()
        {
            if (_building) return;

            int i = Map_Web.Styles.FindIndex(x => x.Id == "osm");
            if (i < 0) return;

            _cmbStyle.SelectedIndex = i;
            StyleChanged();
        }

        private void UseBackground(Map_Background bg)
        {
            _background = bg;
            _view.SetBackground(bg);
            try { Map_RunwayData.SetMeasured(Map_RunwayData.TheatreOf(_campaign), bg.AnchorRule); }
            catch (Exception ex) { FormUtils.LogRegister("Map_Events_Form | règle des pistes : " + ex.Message); }
            _view.ShowBackground = true;
            _chkBg.Checked = true;
        }

        private bool _building;         // construction du fond en cours (réseau)

        // Pas de fond en cache : on le construit comme la carte de campagne (calage sur les bases + téléchargement des tuiles).
        // Fait une seule fois par style : tout reste en cache ensuite, pour les trois cartes.
        private async System.Threading.Tasks.Task BuildBackgroundAsync()
        {
            if (_building || IsDisposed) return;

            // Interrupteur "Web data" de la fenêtre principale : OFF = aucun téléchargement
            if (!Main_WebAccess.Enabled)
            {
                _lblStatus.Text = "Web map: web access is OFF (switch \"Web data\" in the main window), nothing was downloaded.";
                return;
            }

            // Mêmes bases que Map_UI_Form : toutes celles posées choisissent la zone à télécharger ; celles qui ne sont ni FARP ni "airstart" servent au calage
            var inputs = new List<Map_Match>();
            var allPoints = new List<double[]>();
            try
            {
                foreach (KeyValuePair<string, AirbaseInfo> kv in new Parser_db_airbases().Load_db_airbases(_campaign))
                {
                    AirbaseInfo a = kv.Value;
                    if (a.BaseAirStart) continue;       // base "airstart" loin de la zone de conflit
                    bool placed = !(a.X == 0 && a.Y == 0) && Math.Abs(a.X) < 1e7 && Math.Abs(a.Y) < 1e7;
                    if (!placed) continue;
                    allPoints.Add(new double[] { a.X, a.Y });

                    if (kv.Key.IndexOf("FARP", StringComparison.OrdinalIgnoreCase) >= 0) continue;     // un FARP n'existe pas dans la réalité

                    string icao = null;
                    if (a.Code == null || !a.Code.TryGetValue("ICAO", out icao) || icao == null) icao = "";
                    inputs.Add(new Map_Match
                    {
                        Name = kv.Key,
                        Icao = icao.Trim(),
                        X = a.X,
                        Y = a.Y,
                        DbRunways = a.Runways == null ? null : a.Runways.Select(rw => new Map_Runway { Hdg = rw.Hdg, Length = rw.Length, X = rw.X, Y = rw.Y }).ToList()
                    });
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Events_Form | bases pour le fond web : " + ex.Message);
            }

            if (allPoints.Count == 0)
            {
                _lblStatus.Text = "Web map: no airbase with a position on the map.";
                return;
            }

            _building = true;
            _lblStatus.Text = "Web map: building the map (first time only)...";
            try
            {
                var progress = new Progress<string>(msg => { if (!IsDisposed) _lblStatus.Text = msg; });
                var tilesProgress = new Progress<int[]>(p => { if (!IsDisposed) _lblStatus.Text = "Web map: downloading tiles " + p[0] + " / " + p[1]; });
                Map_Background bg = await System.Threading.Tasks.Task.Run(() => Map_Web.BuildBackground(_campaign, inputs, allPoints, progress, tilesProgress));

                if (IsDisposed)
                {
                    bg.Dispose();
                    return;
                }
                UseBackground(bg);
                LoadBases();            // pistes replacées avec la projection de cette carte
                UpdateStatus();
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Events_Form | web map : " + ex.Message);
                if (!IsDisposed)
                {
                    _lblStatus.Text = "Web map not available: " + ex.Message;
                    if (ex is Map_TileRefusedException) _view.ShowTileProblem();       // 403 / 429 : message sur la carte, avec "Use OpenStreetMap"
                }
            }
            finally
            {
                _building = false;
            }
        }

        // Plans de vol de la mission en filigrane (lus dans le .miz, comme la carte de mission)
        // Un cercle (menace SAM ou zone AAA) : même style que la carte de mission, les zones AAA en pointillés
        private static Map_Drawing MakeCircle(string name, string label, string group, double x, double y, double radius, bool red, bool dashed)
        {
            Color c = red ? Color.FromArgb(255, 90, 80) : Color.FromArgb(70, 150, 255);
            var d = new Map_Drawing
            {
                Name = name, Label = label, Group = group, Kind = "Circle", Radius = radius, RangeM = radius,
                Dashed = dashed, Line = Color.FromArgb(dashed ? 230 : 220, c), Fill = Color.FromArgb(dashed ? 40 : 28, c), Thickness = dashed ? 2f : 1.5f
            };
            d.Points.Add(new double[] { x, y });
            return d;
        }
    }
}
