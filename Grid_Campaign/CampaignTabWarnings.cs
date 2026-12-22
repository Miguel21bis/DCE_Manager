// Fichier : CampaignTabWarnings.cs
// But : un petit triangle d'avertissement a gauche du nom des onglets "Get Mods" et "Get Liveries" de la campagne
//   quand il manque quelque chose, avec une infobulle qui dit quoi. Calcule en tache de fond des que la campagne
//   est choisie (pas besoin d'ouvrir l'onglet).
//   - Get Mods     : triangle ROUGE si un mod manque pour un type d'aeronef utilise maintenant, ou active plus tard par
//                    un trigger. Un mod qui n'est pas un aeronef (template, bateau, vehicule...) compte toujours.
//   - Get Liveries : triangle JAUNE si une skin manque pour un escadron actif ; triangle PALE (peu visible) si elle
//                    manque seulement pour un escadron que seul un trigger activera plus tard.
//   - "Maintenant" = escadron non inactif dans l'OOB en cours : Init\oob_air_init.lua tant qu'aucune mission n'a ete
//     jouee, sinon Active\oob_air.lua.
//   - "Plus tard"  = escadron inactif, mais un trigger (encore actif) contient Action.AirUnitActive("nom", true)
//     ou Action.ActivateBaseAndItsUnits("base", true) qui le concerne. Les triggers sont lus dans le meme dossier
//     que l'OOB (Init\camp_triggers_init.lua, ou Active\camp_triggers.lua apres la 1re mission).
//   - Si l'OOB est illisible : on prefere trop avertir que pas assez (tout compte comme "maintenant").
//   Branchement : BuildTabWarnings() est appelee par BuildExportTab (ucExportCheck.cs) ; ucDownloadMods.cs et
//   ucDownloads.cs appellent CampaignTabWarnings.Request() apres chaque lecture (Refresh, installation d'une skin...).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using DCE_Manager.Parameters;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Quels escadrons / types d'aeronef servent maintenant, et lesquels serviront plus tard (a cause d'un trigger)
    internal class OobTiming
    {
        public bool Known;                  // false : OOB illisible, tout compte comme "maintenant"
        public string Source = "";          // "Init" ou "Active"

        public HashSet<string> NowTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LaterTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> NowSquads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> LaterSquads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 2 = maintenant, 1 = plus tard (trigger), 0 = jamais (ou plus dans l'OOB)
        public int LevelOfType(string type)
        {
            if (!Known) return 2;
            if (NowTypes.Contains((type ?? "").Trim())) return 2;
            return LaterTypes.Contains((type ?? "").Trim()) ? 1 : 0;
        }

        public int LevelOfSquad(string squad)
        {
            if (!Known) return 2;
            if (NowSquads.Contains((squad ?? "").Trim())) return 2;
            return LaterSquads.Contains((squad ?? "").Trim()) ? 1 : 0;
        }

        // ------------------------------------------------------------------
        //  Lecture
        // ------------------------------------------------------------------
        private class Blk
        {
            public int Open;
            public int Close = -1;
            public int Depth;               // nombre de tables ouvertes avant elle
            public Blk Parent;
        }

        private class SquadInfo
        {
            public string Name = "";
            public string Type = "";
            public string Base = "";
            public bool Inactive;
        }

        private static readonly Regex KeyBefore = new Regex("(?:\\[\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*\\]|([A-Za-z_]\\w*))\\s*=\\s*$", RegexOptions.Compiled);

        // Action.AirUnitActive("VF-162", true)  ou  Action.AirUnitActive(\"VF-162\", true) (texte serialise par le moteur)
        private static readonly Regex UnitRx = new Regex(@"Action\.AirUnitActive\s*\(\s*(?:\\?""([^""\\]+)\\?""|\\?'([^'\\]+)\\?')\s*,\s*true\s*\)", RegexOptions.Compiled);
        private static readonly Regex BaseRx = new Regex(@"Action\.ActivateBaseAndItsUnits\s*\(\s*(?:\\?""([^""\\]+)\\?""|\\?'([^'\\]+)\\?')\s*,\s*true\s*\)", RegexOptions.Compiled);

        internal static OobTiming Read(string campaignsRoot, string nameCamp)
        {
            var timing = new OobTiming();

            try
            {
                string camp = Path.Combine(campaignsRoot, nameCamp);
                string activeOob = Path.Combine(camp, "Active", "oob_air.lua");
                string activeTrig = Path.Combine(camp, "Active", "camp_triggers.lua");

                // aucune mission jouee : Init ; sinon Active (la partie en cours)
                bool useActive = MissionsPlayed(camp) > 0 && File.Exists(activeOob);

                string oobPath = useActive ? activeOob : Path.Combine(camp, "Init", "oob_air_init.lua");
                string trigPath = useActive && File.Exists(activeTrig) ? activeTrig : Path.Combine(camp, "Init", "camp_triggers_init.lua");
                timing.Source = useActive ? "Active" : "Init";

                if (!File.Exists(oobPath))
                    return timing;

                List<SquadInfo> squads = ReadSquads(File.ReadAllText(oobPath, Encoding.UTF8));

                if (squads.Count == 0)
                    return timing;

                var units = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var bases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ReadActivations(trigPath, units, bases);

                foreach (SquadInfo sq in squads)
                {
                    if (!sq.Inactive)
                    {
                        timing.NowSquads.Add(sq.Name);
                        timing.NowTypes.Add(sq.Type);
                    }
                    else if (units.Contains(sq.Name) || (sq.Base != "" && bases.Contains(sq.Base)))
                    {
                        timing.LaterSquads.Add(sq.Name);
                        timing.LaterTypes.Add(sq.Type);
                    }
                }

                timing.Known = true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("OobTiming | " + nameCamp + " : " + ex.Message);
                timing.Known = false;
            }

            return timing;
        }

        // Nombre de missions deja jouees : camp.mission - 1 dans Active\camp_status.lua (0 si le fichier manque)
        private static int MissionsPlayed(string campaignPath)
        {
            try
            {
                string path = Path.Combine(campaignPath, "Active", "camp_status.lua");

                if (!File.Exists(path))
                    return 0;

                Match m = Regex.Match(File.ReadAllText(path), "\\[\\s*[\"']mission[\"']\\s*\\]\\s*=\\s*(\\d+)");
                return m.Success ? Math.Max(0, int.Parse(m.Groups[1].Value) - 1) : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        // Les escadrons : camp = table de niveau 1 (["blue"] / ["red"]), escadron = table de niveau 2
        private static List<SquadInfo> ReadSquads(string raw)
        {
            string text = InstalledMods.StripComments(raw);
            List<Blk> blocks = Scan(text);
            Dictionary<Blk, List<Blk>> kids = Children(blocks);
            var list = new List<SquadInfo>();

            foreach (Blk side in blocks.Where(b => b.Depth == 1 && b.Close > b.Open))
            {
                string key = KeyOf(text, side.Open);

                if (!Same(key, "blue") && !Same(key, "red"))
                    continue;

                List<Blk> squads;

                if (!kids.TryGetValue(side, out squads))
                    continue;

                foreach (Blk sq in squads.Where(b => b.Close > b.Open))
                {
                    string inner = DirectText(text, kids, sq);
                    string type = Field(inner, "type");

                    if (type == "")
                        continue;

                    list.Add(new SquadInfo
                    {
                        Name = Field(inner, "name"),
                        Type = type,
                        Base = Field(inner, "base"),
                        Inactive = BoolField(inner, "inactive") == true
                    });
                }
            }

            return list;
        }

        // Les escadrons et les bases que les triggers encore actifs peuvent activer
        private static void ReadActivations(string path, HashSet<string> units, HashSet<string> bases)
        {
            if (!File.Exists(path))
                return;

            string text = InstalledMods.StripComments(File.ReadAllText(path, Encoding.UTF8));
            List<Blk> blocks = Scan(text);
            Dictionary<Blk, List<Blk>> kids = Children(blocks);

            // un trigger = table de niveau 1
            foreach (Blk trigger in blocks.Where(b => b.Depth == 1 && b.Close > b.Open))
            {
                if (BoolField(DirectText(text, kids, trigger), "active") == false)
                    continue;       // trigger arrete (ou deja joue : le moteur l'ecrit active = false)

                string whole = text.Substring(trigger.Open, trigger.Close - trigger.Open + 1);

                foreach (Match m in UnitRx.Matches(whole))
                    units.Add((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim());

                foreach (Match m in BaseRx.Matches(whole))
                    bases.Add((m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim());
            }
        }

        // Toutes les tables { } du texte (les textes entre guillemets sont sautes)
        private static List<Blk> Scan(string text)
        {
            var blocks = new List<Blk>();
            var stack = new Stack<Blk>();

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];

                if (c == '"' || c == '\'')
                {
                    int j = i + 1;

                    while (j < text.Length && text[j] != c && text[j] != '\n')
                        j += text[j] == '\\' ? 2 : 1;

                    i = Math.Min(j, text.Length - 1);
                    continue;
                }

                if (c == '{')
                {
                    var b = new Blk { Open = i, Depth = stack.Count, Parent = stack.Count > 0 ? stack.Peek() : null };
                    blocks.Add(b);
                    stack.Push(b);
                }
                else if (c == '}' && stack.Count > 0)
                {
                    stack.Pop().Close = i;
                }
            }

            return blocks;
        }

        private static Dictionary<Blk, List<Blk>> Children(List<Blk> blocks)
        {
            var kids = new Dictionary<Blk, List<Blk>>();

            foreach (Blk b in blocks)
            {
                if (b.Parent == null)
                    continue;

                List<Blk> list;

                if (!kids.TryGetValue(b.Parent, out list))
                    kids[b.Parent] = list = new List<Blk>();

                list.Add(b);
            }

            return kids;
        }

        // Le niveau direct d'une table : ses tables imbriquees (tasks, liveries, action...) sont effacees
        private static string DirectText(string text, Dictionary<Blk, List<Blk>> kids, Blk b)
        {
            var direct = new StringBuilder(text.Substring(b.Open + 1, Math.Max(0, b.Close - b.Open - 1)));
            List<Blk> children;

            if (kids.TryGetValue(b, out children))
            {
                foreach (Blk child in children.Where(c => c.Close > c.Open))
                    for (int k = child.Open; k <= child.Close; k++)
                        direct[k - b.Open - 1] = ' ';
            }

            return direct.ToString();
        }

        private static string KeyOf(string text, int open)
        {
            int start = Math.Max(0, open - 200);
            Match m = KeyBefore.Match(text.Substring(start, open - start));

            if (!m.Success)
                return "";

            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }

        // ["name"] = "x"   ou   name = "x"
        private static string Field(string inner, string name)
        {
            Match m = Regex.Match(inner, "(?:\\[\\s*\"" + name + "\"\\s*\\]|(?<![A-Za-z0-9_.\"])" + name + ")\\s*=\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            return m.Success ? m.Groups[1].Value.Replace("\\\"", "\"").Replace("\\\\", "\\").Trim() : "";
        }

        // ["inactive"] = true   ou   inactive = true  (null si le champ n'existe pas)
        private static bool? BoolField(string inner, string name)
        {
            Match m = Regex.Match(inner, "(?:\\[\\s*\"" + name + "\"\\s*\\]|(?<![A-Za-z0-9_.\"])" + name + ")\\s*=\\s*(true|false)\\b");

            if (!m.Success)
                return null;

            return m.Groups[1].Value == "true";
        }

        private static bool Same(string a, string b)
        {
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}

namespace DCE_Manager.UserControls
{
    // Ce que le calcul rend a l'onglet : un niveau (2 = maintenant, 1 = plus tard, 0 = rien) et l'infobulle
    internal class TabWarningResult
    {
        public int ModsLevel;
        public string ModsTip = "";
        public int LiveryLevel;
        public string LiveryTip = "";
    }

    internal static class CampaignTabWarnings
    {
        // Le calcul se fait dans un thread a part : un seul a la fois avec les lectures des onglets eux-memes
        // (LiveryFinder garde des listes en memoire qui ne supportent pas deux lecteurs en meme temps)
        private static readonly object Gate = new object();

        private const int MaxNames = 8;

        // Les onglets disent ici qu'ils viennent de relire la campagne (Refresh, skin installee...)
        public static event Action Requested;

        public static void Request()
        {
            Action handler = Requested;

            if (handler != null)
                handler();
        }

        public static RequiredModsInfo BuildMods(string root, string name, string savedGames)
        {
            lock (Gate)
                return RequiredMods.Build(root, name, savedGames);
        }

        public static List<MissingLivery> FindMissingLiveries(string root, string name)
        {
            lock (Gate)
                return LiveryDownloads.FindMissing(root, name);
        }

        public static string CampaignsRoot
        {
            get { return ParamConf.PATH_SavedGames_DCS + @"\Mods\tech\DCE\Missions\Campaigns"; }
        }

        // Fichiers dont un changement peut changer le resultat (date de derniere ecriture)
        private static readonly string[] StampFiles =
        {
            @"Init\oob_air_init.lua", @"Active\oob_air.lua", @"Active\camp_status.lua",
            @"Init\camp_triggers_init.lua", @"Active\camp_triggers.lua"
        };

        // Change des que la campagne choisie ou un de ces fichiers change ("" = pas de campagne)
        public static string StampOf(string campaign)
        {
            if (string.IsNullOrEmpty(campaign))
                return "";

            try
            {
                string path = Path.Combine(CampaignsRoot, campaign);
                var sb = new StringBuilder(campaign);

                foreach (string file in StampFiles)
                    sb.Append('|').Append(File.GetLastWriteTimeUtc(Path.Combine(path, file)).Ticks);

                return sb.ToString();
            }
            catch (Exception)
            {
                return campaign;
            }
        }

        // 2 = manque et sert maintenant, 1 = manque et servira plus tard, 0 = rien a signaler
        internal static int ModLevel(RequiredModLine l, OobTiming timing)
        {
            // une ligne ajoutee a la main n'est pas verifiee : pas d'avertissement
            if (!l.Required || l.Installed)
                return 0;

            // demande aussi par la mission de base ou un template : on ne regarde pas les triggers
            bool outsideOob = l.Sources.Any(s => !s.EndsWith(".lua", StringComparison.OrdinalIgnoreCase));

            if (outsideOob || l.Types.Count == 0)
                return 2;

            int best = 0;

            foreach (string type in l.Types)
                best = Math.Max(best, timing.LevelOfType(type));

            return best;
        }

        internal static int LiveryLevel(MissingLivery m, OobTiming timing)
        {
            if (!timing.Known || m.Squads.Count == 0)
                return 2;

            int best = 0;

            foreach (string squad in m.Squads)
                best = Math.Max(best, timing.LevelOfSquad(squad));

            return best;
        }

        // Le calcul complet (a lancer dans un thread a part). Ne leve jamais d'erreur.
        public static TabWarningResult Compute(string root, string name, string savedGames)
        {
            var result = new TabWarningResult();
            OobTiming timing = OobTiming.Read(root, name);

            try
            {
                RequiredModsInfo info = BuildMods(root, name, savedGames);
                var now = new List<string>();
                var later = new List<string>();

                foreach (RequiredModLine line in info.Lines)
                {
                    int level = ModLevel(line, timing);

                    if (level == 2 && !now.Contains(line.Module))
                        now.Add(line.Module);
                    else if (level == 1 && !later.Contains(line.Module))
                        later.Add(line.Module);
                }

                result.ModsLevel = now.Count > 0 ? 2 : later.Count > 0 ? 1 : 0;
                result.ModsTip = ModsTip(now, later);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignTabWarnings | mods " + name + " : " + ex.Message);
            }

            try
            {
                List<MissingLivery> missing = FindMissingLiveries(root, name);
                var now = new List<string>();
                var later = new List<string>();

                foreach (MissingLivery m in missing)
                {
                    int level = LiveryLevel(m, timing);
                    string text = m.Name + " (" + m.Type + ")";

                    if (level == 2)
                        now.Add(text);
                    else if (level == 1)
                        later.Add(text);
                }

                result.LiveryLevel = now.Count > 0 ? 2 : later.Count > 0 ? 1 : 0;
                result.LiveryTip = LiveriesTip(now, later);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignTabWarnings | liveries " + name + " : " + ex.Message);
            }

            return result;
        }

        private static string ModsTip(List<string> now, List<string> later)
        {
            if (now.Count == 0 && later.Count == 0)
                return "";

            var lines = new List<string> { "Mod(s) missing for this campaign" };

            if (now.Count > 0)
                lines.Add("Needed now (" + now.Count + "): " + NameList(now));

            if (later.Count > 0)
                lines.Add("Needed later, a trigger will use them (" + later.Count + "): " + NameList(later));

            return string.Join("\r\n", lines.ToArray());
        }

        private static string LiveriesTip(List<string> now, List<string> later)
        {
            if (now.Count == 0 && later.Count == 0)
                return "";

            var lines = new List<string> { "Livery(ies) missing for this campaign" };

            if (now.Count > 0)
                lines.Add("For aircraft in use (" + now.Count + "): " + NameList(now));

            if (later.Count > 0)
                lines.Add("For aircraft a trigger will use later (" + later.Count + "): " + NameList(later));

            return string.Join("\r\n", lines.ToArray());
        }

        private static string NameList(List<string> names)
        {
            string text = string.Join(", ", names.Take(MaxNames).ToArray());
            return names.Count > MaxNames ? text + " (+" + (names.Count - MaxNames) + " more)" : text;
        }
    }

    // ---- Branchement sur le panneau de droite de la campagne ----
    public partial class ucCampaign
    {
        private ImageList _warnIcons;                       // 0 rouge, 1 jaune, 2 pale
        private System.Windows.Forms.Timer _warnTimer;
        private int _warnRequest;                           // numero de la derniere demande : un resultat plus ancien est jete
        private string _warnStamp = "\u0001";               // impossible : force un premier calcul
        private string _warnCampaign = "";

        // Appelee par BuildExportTab (ucExportCheck.cs)
        private void BuildTabWarnings()
        {
            _warnIcons = new ImageList { ColorDepth = ColorDepth.Depth32Bit, ImageSize = new Size(14, 14) };
            AddWarnIcon(Color.FromArgb(210, 35, 35), Color.FromArgb(140, 0, 0), Color.White);                          // rouge
            AddWarnIcon(Color.FromArgb(255, 205, 0), Color.FromArgb(150, 110, 0), Color.FromArgb(60, 40, 0));         // jaune
            AddWarnIcon(Color.FromArgb(242, 234, 205), Color.FromArgb(205, 192, 145), Color.FromArgb(195, 182, 135)); // pale, peu visible
            CampaignTab.ImageList = _warnIcons;

            CampaignTabWarnings.Requested += RequestTabWarnings;

            // la campagne choisie, l'OOB ou les triggers ont change : on recalcule
            _warnTimer = new System.Windows.Forms.Timer { Interval = 500 };
            _warnTimer.Tick += (s, e) => CheckTabWarningStamp();
            _warnTimer.Start();

            Disposed += (s, e) =>
            {
                CampaignTabWarnings.Requested -= RequestTabWarnings;
                _warnTimer.Dispose();
                _warnIcons.Dispose();
            };
        }

        private void AddWarnIcon(Color fill, Color edge, Color mark)
        {
            // le Bitmap n'est PAS libere ici : l'ImageList garde une reference tant que son handle n'est pas cree
            var bmp = new Bitmap(14, 14, PixelFormat.Format32bppArgb);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;

                PointF[] triangle = { new PointF(7f, 0.8f), new PointF(13.2f, 12.8f), new PointF(0.8f, 12.8f) };

                using (var brush = new SolidBrush(fill))
                    g.FillPolygon(brush, triangle);

                using (var pen = new Pen(edge, 1f) { LineJoin = LineJoin.Round })
                    g.DrawPolygon(pen, triangle);

                using (var brush = new SolidBrush(mark))
                {
                    g.FillRectangle(brush, 6.2f, 4.6f, 1.6f, 4.2f);     // le trait du "!"
                    g.FillRectangle(brush, 6.2f, 9.6f, 1.6f, 1.6f);     // le point
                }
            }

            _warnIcons.Images.Add(bmp);
        }

        private void CheckTabWarningStamp()
        {
            if (IsDisposed || !IsHandleCreated || !Visible)
                return;

            string campaign = _downloadsCampaign ?? "";
            string stamp = CampaignTabWarnings.StampOf(campaign);

            if (stamp == _warnStamp)
                return;

            _warnStamp = stamp;

            // autre campagne : l'ancien triangle ne la concerne pas
            if (campaign != _warnCampaign)
            {
                _warnCampaign = campaign;
                ApplyTabWarnings(null);
            }

            RequestTabWarnings();
        }

        private async void RequestTabWarnings()
        {
            int request = ++_warnRequest;
            string name = _downloadsCampaign ?? "";

            try
            {
                if (name == "")
                {
                    ApplyTabWarnings(null);
                    return;
                }

                await Task.Delay(300);      // plusieurs demandes d'affilee : un seul calcul

                if (IsDisposed || request != _warnRequest)
                    return;

                string root = CampaignTabWarnings.CampaignsRoot;
                string saved = ParamConf.PATH_SavedGames_DCS;
                TabWarningResult result = await Task.Run(() => CampaignTabWarnings.Compute(root, name, saved));

                if (IsDisposed || request != _warnRequest)
                    return;

                ApplyTabWarnings(result);
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("CampaignTabWarnings | " + name + " : " + ex);
            }
        }

        // null = pas de campagne : plus aucun triangle
        private void ApplyTabWarnings(TabWarningResult r)
        {
            int liveryIcon = r == null || r.LiveryLevel == 0 ? -1 : r.LiveryLevel == 2 ? 1 : 2;

            SetTabWarning(_getModsTab, r == null || r.ModsLevel == 0 ? -1 : 0, r == null ? "" : r.ModsTip);
            SetTabWarning(_downloadsTab, liveryIcon, r == null ? "" : r.LiveryTip);
        }

        private static void SetTabWarning(TabPage page, int icon, string tip)
        {
            if (page == null)
                return;

            if (page.ImageIndex != icon)
                page.ImageIndex = icon;

            if (page.ToolTipText != tip)
                page.ToolTipText = tip;
        }
    }
}
