// Fichier : Campaign_Edit_Grid_Sort.cs
// But : classer les colonnes des grilles OOB Blue / OOB Red (clic sur l'en-tête),
//       et afficher des noms d'avion lisibles (aussi utilisés par l'onglet Liveries, voir ucLiveries.cs).
//   - 1er clic : A -> Z (ou petit -> grand, ou cases cochées en premier), 2e clic : l'inverse
//   - colonne Type : toujours les avions d'abord, puis les hélicoptères (A -> Z, ou Z -> A au 2e clic)
//   - classement "naturel" : F-84 avant F-104 ; les préfixes de mod VSN_ et vwv_ sont ignorés
//   - colonne Type : "vwv_ra-5" est affiché RA-5 (le vrai nom est dans l'infobulle), et classé comme un A-5 :
//     pour les désignations américaines, seule la lettre juste avant le tiret compte (EA-6B -> A, OH-58D -> H),
//     sauf le V (décollage vertical ou court) où c'est la lettre de mission d'avant : AV-8B -> A, OV-10 -> O
//   - seul l'affichage change : ni le nom du type ni l'ordre dans oob_air ne sont modifiés
//   - étiquette collée à droite de la cellule : VWV ou VSN (préfixe du mod), sinon M pour les autres mods
//     (un mod = un aéronef présent dans Saved Games\Mods\aircraft)
//   - classement par Type dès l'ouverture (avions puis hélicoptères), tant que l'utilisateur n'a pas choisi autre chose
//   - aussi utilisé par : liste du type dans Edit Squad, Export Check, Downloads, Liveries
//   - la liste des hélicoptères est gardée dans aircraft_types.tsv (à côté du fichier des licences),
//     pour être connue avant l'ouverture d'une campagne
//
// Branchement (2 lignes) :
//   - Campaign_Edit_Grid_Right.LoadGridStatic, tout à la fin : Campaign_Edit_Grid_Sort.Attach(grid);
//   - CampaignLuaLoader.Load, après LiveryFinder.ReadFolderModName : Campaign_Edit_Grid_Sort.ReadHelicopters(lua);

using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;
using NLua;

namespace DCE_Manager
{
    internal static class Campaign_Edit_Grid_Sort
    {
        private const int ModeUp = 0;
        private const int ModeDown = 1;

        // Classement choisi, par grille (gardé jusqu'à la fermeture du programme)
        private static readonly Dictionary<DataGridView, (string Column, int Mode)> _state =
            new Dictionary<DataGridView, (string, int)>();

        // D'après les données de scriptsMod, lues à l'ouverture d'une campagne :
        private static readonly HashSet<string> _helicopters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // IsHelicopter
        private static readonly Dictionary<string, string> _folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);   // type -> folderModName
        private static bool _knownLoaded;

        // Noms trouvés dans Saved Games\Mods\aircraft
        private static readonly HashSet<string> _modNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // ----- Noms affichés -----

        // Les noms que les règles ci-dessous ne savent pas traiter : vrai nom -> nom affiché.
        // Ajouter ici une ligne pour un nouveau mod mal affiché.
        private static readonly Dictionary<string, string> SpecialNames =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { "vwv_crusader", "F-8 Crusader" },
                { "Bronco-OV-10A", "OV-10A Bronco" },
                { "Hercules", "C-130 Hercules" },
                { "CH-47Fbl1", "CH-47F" },
                { "KC135MPRS", "KC-135 MPRS" },
                { "A-10C_2", "A-10C II" },
                { "Ka-50_3", "Ka-50 III" },
                { "FA-18C_hornet", "F/A-18C Hornet" },
                { "F-16C_50", "F-16C Block 50" },
                { "F-15ESE", "F-15E" },
                { "AV8BNA", "AV-8B" },
            };

        // Lettres des désignations américaines. Les autres (SA342, AJS37, Su-27, L-39...) restent telles quelles.
        private static readonly HashSet<string> UsLetters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "A", "B", "C", "E", "F", "H", "O", "P", "T", "U", "V",
            "AC", "AH", "AV", "CH", "EA", "EC", "EF", "FA", "FB", "HC", "HH", "KA", "KC", "MC", "MH", "MQ",
            "OH", "OV", "RA", "RC", "RF", "RQ", "SH", "SR", "TA", "TF", "UH", "WC"
        };

        private static readonly Regex ModPrefix = new Regex(@"^(VSN|vwv)[_\- ]+", RegexOptions.IgnoreCase);

        // lettres, (séparateur), numéro, lettres de série, le reste
        private static readonly Regex Designation = new Regex(@"^([A-Za-z]{1,2})([_\- ]?)([0-9]+)([A-Za-z]*)(.*)$");

        // Nom lisible d'un type d'avion
        public static string DisplayName(string type)
        {
            if (string.IsNullOrEmpty(type))
                return type;

            if (SpecialNames.TryGetValue(type, out var special))
                return special;

            string name = ModPrefix.Replace(type, "");

            // "mig17f" (écrit tout en minuscules par un mod) -> "MiG-17F"
            Match mig = Regex.Match(name, @"^mig[_\- ]?([0-9]+)([a-z]*)$");
            if (mig.Success)
                return "MiG-" + mig.Groups[1].Value + mig.Groups[2].Value.ToUpper();

            Match m = MatchUs(name);
            if (m == null)
                return name.Replace('_', ' ');

            // le reste : "_skyraider" -> " Skyraider"
            string rest = Regex.Replace(m.Groups[5].Value.Replace('_', ' '), @"(?<= )[a-z]{3,}",
                w => char.ToUpper(w.Value[0]) + w.Value.Substring(1));

            return m.Groups[1].Value.ToUpper() + "-" + m.Groups[3].Value + m.Groups[4].Value.ToUpper() + rest;
        }

        // Texte servant au classement : "RA-5C" -> "A-5C", "OH-58D" -> "H-58D", "F/A-18C" -> "F-18C"
        public static string SortName(string type)
        {
            string name = DisplayName(type) ?? "";

            if (name.StartsWith("F/A-"))
                return "F-" + name.Substring(4);

            Match m = MatchUs(name);
            if (m == null)
                return name;

            string letters = m.Groups[1].Value;
            string mission = letters == "FA" ? "F" : letters.Substring(letters.Length - 1);

            // V = type de véhicule (décollage vertical ou court), la mission est la lettre d'avant
            if (mission == "V" && letters.Length == 2)
                mission = letters.Substring(0, 1);

            return mission + "-" + name.Substring(m.Groups[3].Index);
        }

        // La désignation américaine trouvée au début du nom, sinon null
        private static Match MatchUs(string name)
        {
            Match m = Designation.Match(name);
            if (!m.Success)
                return null;

            // "RA", ou "ra" comme l'écrivent certains mods ; "Ka-50" ou "Mi-24" ne sont pas américains
            string letters = m.Groups[1].Value;
            if (!UsLetters.Contains(letters) || (letters != letters.ToUpper() && letters != letters.ToLower()))
                return null;

            // sans séparateur, un chiffre après la série indique un autre système : A6M5, F4U-1D
            if (m.Groups[2].Value == "" && Regex.IsMatch(m.Groups[5].Value, @"^-?[0-9]"))
                return null;

            return m;
        }

        // Colonne Type : nom lisible à l'écran, vrai nom en infobulle. La donnée ne change pas.
        private static void Grid_CellFormatting(object sender, DataGridViewCellFormattingEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null || e.RowIndex < 0 || e.ColumnIndex < 0
                || grid.Columns[e.ColumnIndex].DataPropertyName != "Type")
                return;

            string type = (grid.Rows[e.RowIndex].DataBoundItem as Squad)?.Type;
            string shown = DisplayName(type);

            if (string.IsNullOrEmpty(shown))
                return;

            DataGridViewCell cell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
            string badge = Badge(type);
            cell.ToolTipText = badge != "" ? type + "  (mod)" : shown == type ? "" : type;
            e.Value = shown;
            e.FormattingApplied = true;
        }

        // Appelée par CampaignLuaLoader, tant que l'état Lua est ouvert
        public static void ReadHelicopters(Lua lua)
        {
            try
            {
                LuaTable table = lua["IsHelicopter"] as LuaTable;

                if (table == null)
                {
                    FormUtils.LogRegister("OOB sort | IsHelicopter table not found : helicopters are sorted with the planes");
                    return;
                }

                LoadKnownTypes();     // on complète ce qui est déjà connu (autres campagnes)

                foreach (object type in table.Keys)
                {
                    object value = table[type];
                    if (!(value is bool) || (bool)value)
                        _helicopters.Add(type.ToString());
                    else
                        _helicopters.Remove(type.ToString());
                }

                LuaTable dataDivers = lua["Data_divers"] as LuaTable;
                if (dataDivers != null)
                {
                    foreach (object type in dataDivers.Keys)
                    {
                        object folder = (dataDivers[type] as LuaTable)?["folderModName"];
                        if (folder != null && folder.ToString().Trim() != "")
                            _folders[type.ToString()] = folder.ToString().Trim();
                    }
                }

                SaveKnownTypes();
                FormUtils.LogRegister("OOB sort | " + _helicopters.Count + " helicopter type(s) known");
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OOB sort | ReadHelicopters : " + ex.Message);
            }
        }

        private static string KnownTypesFile
        {
            get { return Path.Combine(LiveryLicenses.FolderPath, "aircraft_types.tsv"); }
        }

        // Une ligne par type : type <tab> heli ou vide <tab> folderModName ou vide
        private static void LoadKnownTypes()
        {
            if (_knownLoaded)
                return;

            _knownLoaded = true;

            try
            {
                if (!File.Exists(KnownTypesFile))
                    return;

                foreach (string line in File.ReadAllLines(KnownTypesFile))
                {
                    string[] c = line.Split('\t');
                    if (c.Length < 3)
                        continue;

                    if (c[1] == "heli")
                        _helicopters.Add(c[0]);
                    if (c[2] != "")
                        _folders[c[0]] = c[2];
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OOB sort | aircraft_types.tsv not read : " + ex.Message);
            }
        }

        private static void SaveKnownTypes()
        {
            try
            {
                Directory.CreateDirectory(LiveryLicenses.FolderPath);

                var lines = _helicopters.Union(_folders.Keys, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                    .Select(t => t + "\t" + (_helicopters.Contains(t) ? "heli" : "") + "\t"
                        + (_folders.TryGetValue(t, out var folder) ? folder : ""));

                File.WriteAllLines(KnownTypesFile, lines);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OOB sort | aircraft_types.tsv not saved : " + ex.Message);
            }
        }

        // Noms trouves dans Saved Games\Mods\aircraft : le dossier de chaque mod, et les dossiers d'avion de ses Liveries.
        // Pour chaque nom, on garde le dossier du mod qui le contient.
        private static Dictionary<string, string> _modOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static string _modsRoot = "";
        private static bool _modsRead;

        // Etiquette deja calculee pour chaque nom (seulement les noms de mods)
        private static Dictionary<string, string> _badges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Debut du nom d'un dossier de mod : "[VWV] H-2", "vwv_ra5", "VSN_F4B"
        private static readonly Regex ModFolderTag = new Regex(@"^\[?(VSN|vwv)[\]_\- ]", RegexOptions.IgnoreCase);

        public static void ReadModFolders()
        {
            var modOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string root = "";

            try
            {
                string mods = Path.Combine((ParamConf.PATH_SavedGames_DCS ?? "").Trim(), "Mods", "aircraft");

                if (Directory.Exists(mods))
                {
                    root = mods;

                    foreach (string mod in Directory.GetDirectories(mods))
                    {
                        string folder = Path.GetFileName(mod);
                        Remember(modOf, folder, folder);

                        string liveries = Path.Combine(mod, "Liveries");
                        if (Directory.Exists(liveries))
                            foreach (string aircraft in Directory.GetDirectories(liveries))
                                Remember(modOf, Path.GetFileName(aircraft), folder);
                    }
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OOB sort | Mods\\aircraft not read : " + ex.Message);
            }

            _modOf = modOf;
            _modsRoot = root;
            _badges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _modsRead = true;
        }

        // Un meme nom dans deux mods : celui dont le dossier a une etiquette VWV / VSN l'emporte
        private static void Remember(Dictionary<string, string> modOf, string name, string folder)
        {
            string old;

            if (!modOf.TryGetValue(name, out old) || (!ModFolderTag.IsMatch(old) && ModFolderTag.IsMatch(folder)))
                modOf[name] = folder;
        }

        // "VWV", "VSN", "M" (autre mod) ou "" ; "name" = type ou dossier de livrées
        public static string Badge(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "";

            Match prefix = ModPrefix.Match(name);
            if (prefix.Success)
                return prefix.Groups[1].Value.ToUpper();

            LoadKnownTypes();

            if (!_modsRead)
                ReadModFolders();

            Dictionary<string, string> cache = _badges;

            lock (cache)
            {
                string badge;

                if (cache.TryGetValue(name, out badge))
                    return badge;

                badge = FindBadge(name);

                if (badge != "")
                    cache[name] = badge;      // seul le cas lent (lecture des fichiers du mod) est vraiment gagne

                return badge;
            }
        }

        private static string FindBadge(string name)
        {
            string folder;

            if (!_modOf.TryGetValue(name, out folder))
            {
                string typeFolder;

                if (!_folders.TryGetValue(name, out typeFolder) || !_modOf.TryGetValue(typeFolder, out folder))
                    return "";
            }

            // 1. le nom du dossier du mod commence par [VWV] ou [VSN] (ou vwv_ / VSN_)
            Match tag = ModFolderTag.Match(folder);
            if (tag.Success)
                return tag.Groups[1].Value.ToUpper();

            // 2. sinon, [VWV] ou [VSN] au debut du DisplayName du type dans les fichiers du mod
            string fromName = InstalledMods.TagOfType(Path.Combine(_modsRoot, folder), name);

            return fromName != "" ? fromName : "M";
        }


        public static Color BadgeColor(string badge)
        {
            return badge == "VWV" ? Color.FromArgb(46, 125, 50)
                 : badge == "VSN" ? Color.FromArgb(25, 90, 180)
                 : Color.FromArgb(110, 110, 110);
        }

        // Dessine une étiquette (fond de couleur, texte blanc) dont le bord droit est "right". Rend le bord gauche.
        public static int DrawBadge(Graphics g, Font baseFont, string badge, int right, int centerY)
        {
            using (var small = new Font(baseFont.FontFamily, baseFont.Size * 0.8f, FontStyle.Bold))
            {
                Size size = TextRenderer.MeasureText(g, badge, small, Size.Empty, TextFormatFlags.NoPadding);
                var box = new Rectangle(right - size.Width - 6, centerY - (size.Height + 2) / 2, size.Width + 6, size.Height + 2);

                using (var brush = new SolidBrush(BadgeColor(badge)))
                    g.FillRectangle(brush, box);

                TextRenderer.DrawText(g, badge, small, box, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

                return box.X;
            }
        }

        // Dessine la cellule normalement, puis l'étiquette collée à son bord droit
        // (la colonne doit avoir un espace libre à droite : DefaultCellStyle.Padding = TagPadding)
        public static readonly Padding TagPadding = new Padding(0, 0, 46, 0);

        public static void PaintBadge(DataGridViewCellPaintingEventArgs e, string badge)
        {
            e.Paint(e.CellBounds, DataGridViewPaintParts.All);
            e.Handled = true;

            DrawBadge(e.Graphics, e.CellStyle.Font, badge, e.CellBounds.Right - 4, e.CellBounds.Y + e.CellBounds.Height / 2);
        }

        // ----- Listes de types (Edit Squad, Export Check, Downloads) -----

        // Avions d'abord, puis hélicoptères, chacun dans l'ordre "naturel" des noms propres
        public static IOrderedEnumerable<T> OrderByAircraft<T>(IEnumerable<T> source, Func<T, string> type)
        {
            var natural = new NaturalComparer();
            return source.OrderBy(x => IsHelicopterName(type(x))).ThenBy(x => SortName(type(x)), natural);
        }

        public static List<string> SortTypes(IEnumerable<string> types)
        {
            return OrderByAircraft(types.Distinct(StringComparer.OrdinalIgnoreCase), t => t).ToList();
        }

        // Une ligne de liste déroulante (ComboBox en OwnerDrawFixed) : nom propre à gauche, étiquette à droite
        public static void DrawTypeItem(DrawItemEventArgs e, string type, Font font)
        {
            e.DrawBackground();

            if (e.Index >= 0 && type != null)
            {
                bool selected = (e.State & DrawItemState.Selected) != 0;
                Color color = selected ? SystemColors.HighlightText : e.ForeColor;
                string badge = Badge(type);
                int right = e.Bounds.Right - 4;

                if (badge != "")
                    right = DrawBadge(e.Graphics, font, badge, right, e.Bounds.Y + e.Bounds.Height / 2) - 4;

                var area = new Rectangle(e.Bounds.X + 2, e.Bounds.Y, Math.Max(10, right - e.Bounds.X - 2), e.Bounds.Height);
                TextRenderer.DrawText(e.Graphics, DisplayName(type), font, area, color,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }

            e.DrawFocusRectangle();
        }

        private static void Grid_CellPainting(object sender, DataGridViewCellPaintingEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null || e.RowIndex < 0 || e.ColumnIndex < 0
                || grid.Columns[e.ColumnIndex].DataPropertyName != "Type")
                return;

            string badge = Badge((grid.Rows[e.RowIndex].DataBoundItem as Squad)?.Type);

            if (badge != "")
                PaintBadge(e, badge);
        }

        // Appelée à la fin de LoadGridStatic : les colonnes viennent d'être recréées
        public static void Attach(DataGridView grid)
        {
            grid.CellFormatting -= Grid_CellFormatting;     // pour ne pas doubler
            grid.CellFormatting += Grid_CellFormatting;
            grid.CellPainting -= Grid_CellPainting;
            grid.CellPainting += Grid_CellPainting;

            LoadKnownTypes();
            ReadModFolders();

            foreach (DataGridViewColumn column in grid.Columns)
            {
                // les boutons Edit / Clone / Delete n'ont pas de donnée : pas de classement
                if (string.IsNullOrEmpty(column.DataPropertyName))
                    continue;

                column.SortMode = DataGridViewColumnSortMode.Programmatic;
                column.HeaderCell.ToolTipText = column.DataPropertyName == "Type"
                    ? "Click to sort: A-Z, then Z-A (planes first, helicopters after)"
                    : "Click to sort";

                // il faut un peu de place pour la petite flèche de classement
                if (column is DataGridViewCheckBoxColumn)
                    column.Width = 60;

                // les noms comme "C-130 Hercules" et leur étiquette sont un peu plus longs
                if (column.DataPropertyName == "Type")
                {
                    column.Width = 150;
                    column.DefaultCellStyle.Padding = TagPadding;     // la place de l'étiquette, à droite
                }
            }

            grid.ColumnHeaderMouseClick -= Grid_ColumnHeaderMouseClick;     // pour ne pas doubler
            grid.ColumnHeaderMouseClick += Grid_ColumnHeaderMouseClick;

            // Par défaut : classement par Type (avions puis hélicoptères), toujours, tant que l'utilisateur n'a rien choisi.
            // Une nouvelle ligne (squad créé ou cloné) arrive donc à sa place.
            if (!_state.ContainsKey(grid) && grid.Columns.Cast<DataGridViewColumn>().Any(c => c.DataPropertyName == "Type"))
                _state[grid] = ("Type", ModeUp);

            if (_state.ContainsKey(grid))
                Apply(grid);
        }

        private static void Grid_ColumnHeaderMouseClick(object sender, DataGridViewCellMouseEventArgs e)
        {
            var grid = sender as DataGridView;
            if (grid == null || e.Button != MouseButtons.Left || e.ColumnIndex < 0)
                return;

            string name = grid.Columns[e.ColumnIndex].DataPropertyName;
            if (string.IsNullOrEmpty(name))
                return;

            int mode = ModeUp;
            if (_state.TryGetValue(grid, out var previous) && previous.Column == name)
                mode = (previous.Mode + 1) % 2;

            _state[grid] = (name, mode);

            // on garde le squad sélectionné et la position horizontale
            object selected = grid.CurrentRow?.DataBoundItem;
            int currentColumn = grid.CurrentCell?.ColumnIndex ?? 0;
            int scroll = grid.HorizontalScrollingOffset;

            Apply(grid);

            DataGridViewRow row = grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(r => r.DataBoundItem == selected);
            if (row != null)
                grid.CurrentCell = row.Cells[currentColumn];

            grid.HorizontalScrollingOffset = scroll;
        }

        // Classe la liste affichée et la remet dans la grille
        private static void Apply(DataGridView grid)
        {
            var squads = grid.DataSource as List<Squad>;

            if (squads == null || !_state.TryGetValue(grid, out var state))
                return;

            // ReadOnly de chaque colonne : à remettre après le changement de source
            List<bool> readOnly = grid.Columns.Cast<DataGridViewColumn>().Select(c => c.ReadOnly).ToList();
            List<Squad> sorted = Sort(squads, state.Column, state.Mode);

            grid.DataSource = null;
            grid.DataSource = sorted;

            for (int i = 0; i < grid.Columns.Count; i++)
            {
                DataGridViewColumn column = grid.Columns[i];
                column.ReadOnly = readOnly[i];

                if (column.SortMode != DataGridViewColumnSortMode.Programmatic)
                    continue;

                bool current = column.DataPropertyName == state.Column;

                column.HeaderCell.SortGlyphDirection = !current ? SortOrder.None
                    : state.Mode == ModeDown ? SortOrder.Descending : SortOrder.Ascending;
            }
        }

        private static List<Squad> Sort(List<Squad> squads, string column, int mode)
        {
            var natural = new NaturalComparer();
            bool down = mode == ModeDown;
            IOrderedEnumerable<Squad> first;

            switch (column)
            {
                case "DisplayName":
                    first = down ? squads.OrderByDescending(s => s.DisplayName, natural)
                                 : squads.OrderBy(s => s.DisplayName, natural);
                    break;

                case "Type":
                    // les avions restent toujours devant les hélicoptères, dans les deux sens
                    var planesFirst = squads.OrderBy(s => IsHelicopter(s));
                    first = down ? planesFirst.ThenByDescending(s => SortName(s.Type), natural)
                                 : planesFirst.ThenBy(s => SortName(s.Type), natural);
                    break;

                case "Base":
                    first = down ? squads.OrderByDescending(s => s.Base, natural)
                                 : squads.OrderBy(s => s.Base, natural);
                    break;

                case "DisplayReady":
                    first = down ? squads.OrderByDescending(s => s.DisplayReady)
                                 : squads.OrderBy(s => s.DisplayReady);
                    break;

                // cases à cocher : au 1er clic, les cochées en haut
                case "Squad_Active":
                    first = down ? squads.OrderBy(s => s.Squad_Active)
                                 : squads.OrderByDescending(s => s.Squad_Active);
                    break;

                case "Player":
                    first = down ? squads.OrderBy(s => s.Player)
                                 : squads.OrderByDescending(s => s.Player);
                    break;

                default:
                    return squads;
            }

            // à égalité : par type, puis par nom
            return first.ThenBy(s => SortName(s.Type), natural).ThenBy(s => s.DisplayName, natural).ToList();
        }

        private static bool IsHelicopter(Squad s)
        {
            return IsHelicopterName(s.Type);
        }

        // "name" = type, ou dossier de livrées d'un type hélicoptère
        public static bool IsHelicopterName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            LoadKnownTypes();

            return _helicopters.Contains(name)
                || _folders.Any(f => _helicopters.Contains(f.Key) && string.Equals(f.Value, name, StringComparison.OrdinalIgnoreCase));
        }

        // Compare les textes morceau par morceau : lettres d'un côté, nombres de l'autre.
        // Les tirets, "_" et espaces ne comptent pas : F-84 < F-100D < F-104 < F111C
        public class NaturalComparer : IComparer<string>
        {
            private static readonly Regex Parts = new Regex(@"[0-9]+|[^0-9\-_ ]+");

            public int Compare(string a, string b)
            {
                MatchCollection left = Parts.Matches(ModPrefix.Replace(a ?? "", ""));
                MatchCollection right = Parts.Matches(ModPrefix.Replace(b ?? "", ""));

                for (int i = 0; i < left.Count && i < right.Count; i++)
                {
                    string x = left[i].Value;
                    string y = right[i].Value;
                    int result;

                    if (char.IsDigit(x[0]) && char.IsDigit(y[0]))
                    {
                        // deux nombres : le plus long (sans les zéros de tête) est le plus grand
                        x = x.TrimStart('0');
                        y = y.TrimStart('0');
                        result = x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
                    }
                    else
                        result = string.Compare(x, y, StringComparison.OrdinalIgnoreCase);

                    if (result != 0)
                        return result;
                }

                if (left.Count != right.Count)
                    return left.Count.CompareTo(right.Count);

                return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
