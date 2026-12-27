using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using DCE_Manager.Utils;

namespace DCE_Manager
{
    // Partie de Map_Drawings (voir Map_Drawings.cs) : les dessins et marqueurs faits avec la palette de la carte, écrits dans la table "drawings" d'un .miz.
    //
    // Règles :
    //  - Nos objets ont un nom qui commence par un préfixe : "DCEM_" (dessins de mission), "DCEC_" (dessins de campagne, dans base_mission.miz).
    //    Nom complet : <préfixe><code>_<camp>_<numéro>   code = LN ligne, PG polygone, CI cercle, TX texte, MK marqueur
    //  - A chaque enregistrement, TOUS les objets qui portent ce préfixe sont retirés puis réécrits depuis la liste : on peut enregistrer cent fois, rien ne s'empile.
    //  - Les objets de l'auteur de la mission (sans ce préfixe) ne sont jamais touchés, et le reste du fichier reste identique caractère pour caractère.
    //  - Calques : Blue = 2, Red = 1, Common = 4. Les marqueurs vont dans le calque Author (5) : ce sont des objets "porteurs" (invisibles en jeu),
    //    le marqueur F10 visible est posé en jeu par DCE_InGame d'après ces objets.
    //  - Copie de sécurité "<fichier>.wpt_backup" la première fois (même méthode que SaveWaypoints), puis relecture du texte avant d'écrire.
    internal static partial class Map_Drawings
    {
        public const string DrawPrefixMission = "DCEM_";
        public const string DrawPrefixCampaign = "DCEC_";

        private static string LayerKey(Map_DrawItem it)
        {
            if (it.Tool == "marker") return "5";
            return it.Camp == "red" ? "1" : (it.Camp == "blue" ? "2" : "4");
        }

        // Rayon (m) du cercle visible d'un marqueur
        private const double MarkerRadius = 500;

        private static string LayerName(string key)
        {
            switch (key)
            {
                case "1": return "Red";
                case "2": return "Blue";
                case "3": return "Neutral";
                case "4": return "Common";
                default: return "Author";
            }
        }

        private static string ToolCode(string tool)
        {
            switch (tool)
            {
                case "line": return "LN";
                case "polygon": return "PG";
                case "circle": return "CI";
                case "text": return "TX";
                default: return "MK";
            }
        }

        // ------------------------------------------------------------------
        //  Lecture
        // ------------------------------------------------------------------

        // Les dessins de base_mission.miz ; withoutPalette = sans ceux de la palette (carte Map : la palette les montre elle-même, et on peut les modifier)
        public static List<Map_Drawing> Load(string campaign, bool withoutPalette)
        {
            List<Map_Drawing> list = Load(campaign);
            if (withoutPalette) list.RemoveAll(d => d.Name != null && (d.Name.StartsWith(DrawPrefixCampaign, StringComparison.Ordinal) || d.Name.StartsWith(DrawPrefixZone, StringComparison.Ordinal)));
            return list;
        }

        // Les formes de la palette déjà écrites dans ce fichier (objets dont le nom commence par un des préfixes ; item.Prefix = celui trouvé)
        public static List<Map_DrawItem> LoadDrawItems(string file, string[] prefixes)
        {
            var res = new List<Map_DrawItem>();
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return res;
                Dictionary<string, object> layers = Sub(Sub(ReadMissionRoot(file), "drawings"), "layers");
                if (layers == null) return res;

                foreach (KeyValuePair<string, object> lk in layers.OrderBy(k => SortKey(k.Key)))
                {
                    var layer = lk.Value as Dictionary<string, object>;
                    Dictionary<string, object> objects = Sub(layer, "objects");
                    if (objects == null) continue;

                    foreach (KeyValuePair<string, object> ok in objects.OrderBy(k => SortKey(k.Key)))
                    {
                        var d = ok.Value as Dictionary<string, object>;
                        if (d == null) continue;
                        string pre = PrefixOf(Str(d, "name"), prefixes);
                        if (pre == "")
                        {
                            // Dessin de l'éditeur (frontière, zone...) : modifiable aussi, il garde son nom et son calque
                            Map_DrawItem nat = NativeItem(d, lk.Key, ok.Key);
                            if (nat != null) res.Add(nat);
                            continue;
                        }
                        Map_DrawItem it = ItemFromObject(d, lk.Key);
                        if (it != null) { it.Prefix = pre; res.Add(it); }
                    }
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | load draw items : " + ex.Message);
            }
            return res;
        }

        // Un dessin de l'éditeur qu'on sait relire et réécrire (ligne, polygone, cercle, texte visibles, calques Rouge / Bleu / Neutre / Commun) ; null sinon.
        // Les objets DCEM_ / DCEC_ ne sont jamais "natifs" (ce sont les nôtres, gérés par préfixe).
        private static Map_DrawItem NativeItem(Dictionary<string, object> d, string layerKey, string objKey)
        {
            string name = Str(d, "name");
            if (layerKey == "5" || name == "" || !IsVisible(d)) return null;
            if (name.StartsWith(DrawPrefixMission, StringComparison.Ordinal) || name.StartsWith(DrawPrefixCampaign, StringComparison.Ordinal) || name.StartsWith(DrawPrefixZone, StringComparison.Ordinal)) return null;
            Map_DrawItem it = ItemFromObject(d, layerKey);
            if (it == null) return null;
            it.NativeId = layerKey + ":" + objKey;
            it.NativeLayer = layerKey;
            it.NativeName = name;
            it.NativeSig = Signature(it);
            if (it.Tool == "text")
            {
                // Ce que la palette ne sait pas changer (police, taille, angle, bordure, fond) est gardé tel quel à la réécriture
                it.Keep = new Dictionary<string, string>();
                foreach (string k in new[] { "font", "fillColorString" })
                    if (d.ContainsKey(k)) it.Keep[k] = DrawStr(Str(d, k), "\n");
                foreach (string k in new[] { "fontSize", "angle", "borderThickness" })
                    if (d.ContainsKey(k)) it.Keep[k] = LuaN(Num(d, k));
            }
            return it;
        }

        // Empreinte d'une forme : sert à savoir si un dessin natif a été modifié (sinon on ne touche pas à son texte dans le fichier)
        internal static string Signature(Map_DrawItem it)
        {
            var sb = new StringBuilder();
            sb.Append(it.Tool).Append('|').Append(it.Camp).Append('|').Append(it.Col.ToArgb()).Append('|').Append(it.Dashed ? 1 : 0).Append(it.Filled ? 1 : 0)
              .Append('|').Append(it.Width).Append('|').Append(Math.Round(it.Radius, 2).ToString(CultureInfo.InvariantCulture)).Append('|').Append(it.Text);
            foreach (double[] p in it.Points)
                sb.Append('|').Append(Math.Round(p[0], 2).ToString(CultureInfo.InvariantCulture)).Append(',').Append(Math.Round(p[1], 2).ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        // Les dessins d'un .miz tels que le jeu les montre (tous les calques SAUF Author, qui n'est pas affiché en jeu) : pour la carte de debriefing, en lecture seule
        public static List<Map_Drawing> LoadFile(string file)
        {
            var list = new List<Map_Drawing>();
            try
            {
                if (string.IsNullOrEmpty(file) || !File.Exists(file)) return list;
                Dictionary<string, object> layers = Sub(Sub(ReadMissionRoot(file), "drawings"), "layers");
                if (layers == null) return list;

                foreach (KeyValuePair<string, object> lk in layers.OrderBy(k => SortKey(k.Key)))
                {
                    var layer = lk.Value as Dictionary<string, object>;
                    if (lk.Key == "5" || layer == null || !IsVisible(layer)) continue;
                    Dictionary<string, object> objects = Sub(layer, "objects");
                    if (objects == null) continue;
                    foreach (KeyValuePair<string, object> ok in objects.OrderBy(k => SortKey(k.Key)))
                    {
                        var d = ok.Value as Dictionary<string, object>;
                        if (d == null || !IsVisible(d)) continue;
                        Map_Drawing md = Convert(d);
                        if (md != null) list.Add(md);
                    }
                }
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | load file drawings : " + ex.Message);
            }
            return list;
        }

        // Le préfixe (de la liste) par lequel ce nom commence, "" sinon
        private static string PrefixOf(string name, string[] prefixes)
        {
            foreach (string p in prefixes)
                if (name.StartsWith(p, StringComparison.Ordinal)) return p;
            return "";
        }

        private static int SortKey(string k)
        {
            int n;
            return int.TryParse(k, out n) ? n : int.MaxValue;
        }

        private static Color OpaqueCol(string s)
        {
            Color c = Col(s, Color.White);
            return Color.FromArgb(255, c.R, c.G, c.B);
        }

        private static Map_DrawItem ItemFromObject(Dictionary<string, object> d, string layerKey)
        {
            // Le code (LN, MK...) et le camp ne se lisent que dans NOS noms (DCEM_LN_blue_3) : un dessin de l'éditeur nommé "Zone_MK_1" n'est pas un marqueur
            string fullName = Str(d, "name");
            bool ours = fullName.StartsWith(DrawPrefixMission, StringComparison.Ordinal) || fullName.StartsWith(DrawPrefixCampaign, StringComparison.Ordinal);
            string[] parts = fullName.Split('_');               // DCEM, code, camp, numéro
            string code = ours && parts.Length > 1 ? parts[1] : "";
            string camp = ours && parts.Length > 2 ? parts[2] : "";
            if (code == "MC" || code == "MT") return null;      // compagnons visibles d'un marqueur (cercle + texte) : regénérés à l'enregistrement
            if (camp != "blue" && camp != "red" && camp != "common") camp = layerKey == "1" ? "red" : (layerKey == "2" ? "blue" : "common");

            double mx = Num(d, "mapX"), my = Num(d, "mapY");
            string type = Str(d, "primitiveType");
            var it = new Map_DrawItem
            {
                Camp = camp,
                Col = OpaqueCol(Str(d, "colorString")),
                Width = (int)Math.Max(1, Math.Min(12, Math.Round(Num(d, "thickness") / 2))),
                Dashed = Str(d, "style") != "solid" && Str(d, "style") != "",
                Filled = Col(Str(d, "fillColorString"), Color.Transparent).A > 0
            };

            if (code == "MK" || layerKey == "5")
            {
                it.Tool = "marker";
                it.Text = Str(d, "text");
                it.Points.Add(new[] { mx, my });
                return it;
            }
            if (type == "TextBox")
            {
                it.Tool = "text";
                it.Text = Str(d, "text");
                it.Points.Add(new[] { mx, my });
                return it;
            }
            if (type == "Polygon" && Str(d, "polygonMode") == "circle")
            {
                it.Tool = "circle";
                it.Radius = Num(d, "radius");
                it.Points.Add(new[] { mx, my });
                return it.Radius >= 1 ? it : null;
            }
            if (type == "Line" || type == "Polygon")
            {
                // On ne relit que ce qu'on sait réécrire à l'identique : polygone "free" (pas flèche / rectangle / ovale), ligne non fermée
                if (type == "Polygon" && Str(d, "polygonMode") != "free") return null;
                if (type == "Line" && Str(d, "closed") == "true") return null;
                Dictionary<string, object> pts = Sub(d, "points");
                if (pts == null) return null;
                var keys = new List<int>();
                foreach (string k in pts.Keys) { int n; if (int.TryParse(k, out n)) keys.Add(n); }
                keys.Sort();
                foreach (int k in keys)
                {
                    var p = pts[k.ToString(CultureInfo.InvariantCulture)] as Dictionary<string, object>;
                    if (p != null) it.Points.Add(new[] { mx + Num(p, "x"), my + Num(p, "y") });
                }
                it.Tool = type == "Polygon" ? "polygon" : "line";
                // un polygone libre de DCS se ferme avec un dernier point = le premier (écrit par DrawObject) : on le retire, nos polygones se ferment tout seuls
                int pc = it.Points.Count;
                if (it.Tool == "polygon" && pc >= 4 && Math.Abs(it.Points[pc - 1][0] - it.Points[0][0]) < 0.01 && Math.Abs(it.Points[pc - 1][1] - it.Points[0][1]) < 0.01)
                    it.Points.RemoveAt(pc - 1);
                return it.Points.Count >= (it.Tool == "polygon" ? 3 : 2) ? it : null;
            }
            return null;
        }

        // ------------------------------------------------------------------
        //  Ecriture
        // ------------------------------------------------------------------

        // prefixes : tous ceux qu'on réécrit (le premier est celui des formes neuves)
        internal static bool SaveDrawItems(string file, string[] prefixes, List<Map_DrawItem> items, out string message)
        {
            message = "";
            try
            {
                bool isMiz = file.EndsWith(".miz", StringComparison.OrdinalIgnoreCase);
                string text;
                if (isMiz)
                {
                    using (ZipArchive zip = ZipFile.OpenRead(file))
                    {
                        ZipArchiveEntry entry = zip.GetEntry("mission");
                        if (entry == null) { message = "No 'mission' file inside the .miz."; return false; }
                        using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
                            text = sr.ReadToEnd();
                    }
                }
                else text = File.ReadAllText(file);

                var spans = new Dictionary<object, Dictionary<string, int[]>>();
                Dictionary<string, object> root = ParseMissionText(text, spans);
                if (root == null) { message = "The mission table was not found in the file."; return false; }

                string nl = text.Contains("\r\n") ? "\r\n" : "\n";
                string unit = text.Contains("\n\t") ? "\t" : "    ";

                // Les formes rangées par calque, avec leur nom
                var byLayer = new Dictionary<string, List<KeyValuePair<Map_DrawItem, string>>>();
                int n = 0, extra = 0, nativeItems = 0, nativeDeleted = 0;       // extra = objets en plus des formes (cercle + texte visibles des marqueurs)
                var keepNative = new HashSet<string>();         // dessins natifs non modifiés : leur texte n'est pas touché
                var rewriteNative = new HashSet<string>();      // dessins natifs modifiés : retirés puis réécrits (même nom, même calque)
                foreach (Map_DrawItem it in items)
                {
                    n++;
                    if (it.NativeId != "")
                    {
                        nativeItems++;
                        if (Signature(it) == it.NativeSig) { keepNative.Add(it.NativeId); continue; }
                        rewriteNative.Add(it.NativeId);
                        List<KeyValuePair<Map_DrawItem, string>> nlist;
                        if (!byLayer.TryGetValue(it.NativeLayer, out nlist)) { nlist = new List<KeyValuePair<Map_DrawItem, string>>(); byLayer[it.NativeLayer] = nlist; }
                        nlist.Add(new KeyValuePair<Map_DrawItem, string>(it, it.NativeName));
                        continue;
                    }

                    string lk = LayerKey(it);
                    List<KeyValuePair<Map_DrawItem, string>> list;
                    if (!byLayer.TryGetValue(lk, out list)) { list = new List<KeyValuePair<Map_DrawItem, string>>(); byLayer[lk] = list; }
                    string pre = it.Prefix != "" && PrefixOf(it.Prefix, prefixes) != "" ? it.Prefix : prefixes[0];
                    string num = "_" + it.Camp + "_" + n.ToString(CultureInfo.InvariantCulture);
                    list.Add(new KeyValuePair<Map_DrawItem, string>(it, pre + ToolCode(it.Tool) + num));

                    // Marqueur : le porteur (calque Author) est lu par DCE_InGame pour l'étiquette F10 ; DCS n'affiche pas ce calque.
                    // On ajoute donc un cercle + le texte dans le calque du camp : visibles par les joueurs sur la carte (natif DCS).
                    if (it.Tool == "marker" && it.Points.Count > 0)
                    {
                        extra++;
                        string ck = it.Camp == "red" ? "1" : (it.Camp == "blue" ? "2" : "4");
                        List<KeyValuePair<Map_DrawItem, string>> clist;
                        if (!byLayer.TryGetValue(ck, out clist)) { clist = new List<KeyValuePair<Map_DrawItem, string>>(); byLayer[ck] = clist; }
                        var ring = new Map_DrawItem { Tool = "circle", Camp = it.Camp, Col = it.Col, Width = 3, Filled = true, Radius = MarkerRadius };
                        ring.Points.Add(new[] { it.Points[0][0], it.Points[0][1] });
                        clist.Add(new KeyValuePair<Map_DrawItem, string>(ring, pre + "MC" + num));
                        if (!string.IsNullOrEmpty(it.Text))
                        {
                            extra++;
                            var label = new Map_DrawItem { Tool = "text", Camp = it.Camp, Col = it.Col, Text = it.Text };
                            label.Points.Add(new[] { it.Points[0][0] + MarkerRadius * 1.6, it.Points[0][1] });     // juste au nord du cercle
                            clist.Add(new KeyValuePair<Map_DrawItem, string>(label, pre + "MT" + num));
                        }
                    }
                }

                int mineBefore, othersBefore;
                CountDrawObjects(root, prefixes, out mineBefore, out othersBefore);

                var changes = new List<KeyValuePair<int[], string>>();
                Dictionary<string, object> drawings = Sub(root, "drawings");
                Dictionary<string, object> layers = Sub(drawings, "layers");

                if (drawings == null)
                {
                    // Pas de table "drawings" : on la crée en entier, au début de la table mission
                    int at = spans[root]["{"][0];
                    changes.Add(new KeyValuePair<int[], string>(new[] { at, at }, nl + unit + "[\"drawings\"] =" + nl + unit + DrawingsTable(byLayer, unit, unit, nl, true) + ","));
                }
                else if (layers == null)
                {
                    int at = spans[drawings]["{"][0];
                    string ind = LineIndent(text, at) + unit;
                    changes.Add(new KeyValuePair<int[], string>(new[] { at, at }, nl + ind + "[\"layers\"] =" + nl + ind + LayersTable(byLayer, ind, unit, nl) + ","));
                }
                else
                {
                    Dictionary<string, int[]> layersSpans = spans[layers];
                    string lind = LineIndent(text, layersSpans["{"][0]) + unit;

                    // Calques qu'il faut et qui n'existent pas : créés
                    foreach (KeyValuePair<string, List<KeyValuePair<Map_DrawItem, string>>> kv in byLayer)
                        if (!layers.ContainsKey(kv.Key))
                        {
                            int at = layersSpans["{"][0];
                            changes.Add(new KeyValuePair<int[], string>(new[] { at, at }, nl + lind + "[" + kv.Key + "] =" + nl + lind + LayerTable(kv.Key, kv.Value, lind, unit, nl) + ","));
                        }

                    foreach (KeyValuePair<string, object> lk in layers)
                    {
                        var layer = lk.Value as Dictionary<string, object>;
                        Dictionary<string, int[]> layerSpans;
                        if (layer == null || !spans.TryGetValue(layer, out layerSpans)) continue;

                        List<KeyValuePair<Map_DrawItem, string>> toAdd;
                        if (!byLayer.TryGetValue(lk.Key, out toAdd)) toAdd = new List<KeyValuePair<Map_DrawItem, string>>();

                        Dictionary<string, object> objects = Sub(layer, "objects");
                        Dictionary<string, int[]> objSpans;
                        if (objects == null || !spans.TryGetValue(objects, out objSpans))
                        {
                            if (toAdd.Count > 0)
                            {
                                int at = layerSpans["{"][0];
                                string ind = LineIndent(text, at) + unit;
                                changes.Add(new KeyValuePair<int[], string>(new[] { at, at }, nl + ind + "[\"objects\"] =" + nl + ind + ObjectsTable(toAdd, ind, unit, nl) + ","));
                            }
                            continue;
                        }

                        int maxKey = 0;
                        foreach (KeyValuePair<string, object> ok in objects)
                        {
                            int kn;
                            if (int.TryParse(ok.Key, out kn)) maxKey = Math.Max(maxKey, kn);
                            var od = ok.Value as Dictionary<string, object>;
                            int[] span;
                            if (od == null || !objSpans.TryGetValue(ok.Key, out span)) continue;
                            if (PrefixOf(Str(od, "name"), prefixes) == "")
                            {
                                // Dessin natif : retiré seulement s'il a été modifié (réécrit plus loin) ou supprimé ; sinon on n'y touche pas
                                string nid = lk.Key + ":" + ok.Key;
                                if (NativeItem(od, lk.Key, ok.Key) == null || keepNative.Contains(nid)) continue;
                                if (!rewriteNative.Contains(nid)) nativeDeleted++;
                            }
                            int[] cut = ObjectCut(text, span, objSpans["{"][0]);
                            if (cut != null) changes.Add(new KeyValuePair<int[], string>(cut, ""));
                        }

                        if (toAdd.Count > 0)
                        {
                            int[] tableSpan;
                            string tind = layerSpans.TryGetValue("objects", out tableSpan) ? LineIndent(text, tableSpan[0]) : LineIndent(text, objSpans["{"][0]);
                            string ind1 = tind + unit;
                            var sb = new StringBuilder();
                            foreach (KeyValuePair<Map_DrawItem, string> p in toAdd)
                            {
                                maxKey++;
                                sb.Append(nl).Append(ind1).Append("[").Append(maxKey).Append("] =").Append(nl);
                                sb.Append(ind1).Append(DrawObject(p.Key, p.Value, LayerName(lk.Key), ind1, unit, nl));
                                sb.Append(", -- end of [").Append(maxKey).Append("]");
                            }
                            int at = objSpans["{"][0];
                            changes.Add(new KeyValuePair<int[], string>(new[] { at, at }, sb.ToString()));
                        }
                    }
                }

                // De la fin vers le début (à début égal : d'abord ce qui est le plus long, donc un retrait avant une insertion au même endroit)
                changes.Sort((a, b) => a.Key[0] != b.Key[0] ? b.Key[0].CompareTo(a.Key[0]) : b.Key[1].CompareTo(a.Key[1]));
                var res = new StringBuilder(text);
                foreach (KeyValuePair<int[], string> c in changes)
                {
                    res.Remove(c.Key[0], c.Key[1] - c.Key[0]);
                    res.Insert(c.Key[0], c.Value);
                }
                string newText = res.ToString();

                // Relecture : le fichier doit se lire encore, avec nos formes (toutes) et les objets des autres (aucun de plus, aucun de moins)
                Dictionary<string, object> check = ParseMissionText(newText, null);
                int mineAfter, othersAfter;
                if (check == null || Sub(check, "coalition") == null) { message = "Check failed: the new text can not be read. Nothing was written."; return false; }
                CountDrawObjects(check, prefixes, out mineAfter, out othersAfter);
                if (mineAfter != items.Count - nativeItems + extra || othersAfter != othersBefore - nativeDeleted)
                {
                    FormUtils.LogRegister("Map_Drawings | save draw items check : mine " + mineAfter + "/" + (items.Count - nativeItems + extra) + ", others " + othersAfter + "/" + (othersBefore - nativeDeleted));
                    message = "Check failed: the drawings read back do not match. Nothing was written.";
                    return false;
                }

                string luaErr;
                if (!LuaSyntaxOk(newText, out luaErr))
                {
                    FormUtils.LogRegister("Map_Drawings | save draw items Lua syntax : " + luaErr);
                    message = "Check failed: the new mission text is not valid Lua (" + luaErr + "). Nothing was written.";
                    return false;
                }

                WriteMissionText(file, newText, isMiz);
                message = "Drawings saved: " + items.Count + " in " + Path.GetFileName(file) + (mineBefore > 0 ? " (" + mineBefore + " replaced)" : "") + ".";
                return true;
            }
            catch (Exception ex)
            {
                FormUtils.LogRegister("Map_Drawings | save draw items : " + ex);
                message = "Could not write the drawings: " + ex.Message;
                return false;
            }
        }

        // Combien d'objets de dessin portent le préfixe (mine), combien n'en portent pas (others), tous calques confondus
        private static void CountDrawObjects(Dictionary<string, object> root, string[] prefixes, out int mine, out int others)
        {
            mine = 0; others = 0;
            Dictionary<string, object> layers = Sub(Sub(root, "drawings"), "layers");
            if (layers == null) return;
            foreach (object lo in layers.Values)
            {
                Dictionary<string, object> objects = Sub(lo as Dictionary<string, object>, "objects");
                if (objects == null) continue;
                foreach (object oo in objects.Values)
                {
                    var od = oo as Dictionary<string, object>;
                    if (od == null) continue;
                    if (PrefixOf(Str(od, "name"), prefixes) != "") mine++; else others++;
                }
            }
        }

        // Le morceau de texte à retirer pour supprimer un objet de la table : de son "[n] =" jusqu'à la virgule et au commentaire "-- end of [n]",
        // et la ligne entière si elle ne contient que lui. span = début / fin de la valeur de l'objet, tableStart = place du { de la table.
        private static int[] ObjectCut(string text, int[] span, int tableStart)
        {
            int a = text.LastIndexOf('[', span[0]);
            if (a < tableStart) return null;

            int e = span[1];
            while (e < text.Length && (text[e] == ' ' || text[e] == '\t')) e++;
            if (e < text.Length && text[e] == ',') e++;
            while (e < text.Length && (text[e] == ' ' || text[e] == '\t')) e++;
            if (e + 1 < text.Length && text[e] == '-' && text[e + 1] == '-')
                while (e < text.Length && text[e] != '\r' && text[e] != '\n') e++;

            int ls = a;
            while (ls > 0 && (text[ls - 1] == ' ' || text[ls - 1] == '\t')) ls--;
            if (ls == 0 || text[ls - 1] == '\n')
            {
                int e2 = e;
                while (e2 < text.Length && (text[e2] == ' ' || text[e2] == '\t')) e2++;
                if (e2 < text.Length && text[e2] == '\r') e2++;
                if (e2 < text.Length && text[e2] == '\n') { a = ls; e = e2 + 1; }
            }
            return new[] { a, e };
        }

        // ---- Textes Lua ----

        private static string LuaN(double v)
        {
            return LuaNum(v + 0.0);        // "+ 0.0" : -0 devient 0
        }

        private static string LuaColor(Color c, int alpha)
        {
            return LuaText("0x" + c.R.ToString("x2") + c.G.ToString("x2") + c.B.ToString("x2") + alpha.ToString("x2"));
        }

        // Une table { ... } de nos objets (sans la clé), le { est en début de ligne : la première ligne est déjà indentée par l'appelant
        private static string ObjectsTable(List<KeyValuePair<Map_DrawItem, string>> list, string ind, string unit, string nl)
        {
            var sb = new StringBuilder();
            sb.Append("{");
            int k = 0;
            foreach (KeyValuePair<Map_DrawItem, string> p in list)
            {
                k++;
                sb.Append(nl).Append(ind + unit).Append("[").Append(k).Append("] =").Append(nl);
                sb.Append(ind + unit).Append(DrawObject(p.Key, p.Value, LayerName(LayerKey(p.Key)), ind + unit, unit, nl));
                sb.Append(", -- end of [").Append(k).Append("]");
            }
            sb.Append(nl).Append(ind).Append("}");
            return sb.ToString();
        }

        private static string LayerTable(string key, List<KeyValuePair<Map_DrawItem, string>> list, string ind, string unit, string nl)
        {
            string i1 = ind + unit;
            var sb = new StringBuilder();
            sb.Append("{").Append(nl);
            sb.Append(i1).Append("[\"name\"] = ").Append(LuaText(LayerName(key))).Append(",").Append(nl);
            sb.Append(i1).Append("[\"visible\"] = true,").Append(nl);
            sb.Append(i1).Append("[\"objects\"] =").Append(nl);
            sb.Append(i1).Append(ObjectsTable(list ?? new List<KeyValuePair<Map_DrawItem, string>>(), i1, unit, nl)).Append(",").Append(nl);
            sb.Append(ind).Append("}");
            return sb.ToString();
        }

        private static string LayersTable(Dictionary<string, List<KeyValuePair<Map_DrawItem, string>>> byLayer, string ind, string unit, string nl)
        {
            string i1 = ind + unit;
            var sb = new StringBuilder();
            sb.Append("{");
            foreach (string key in new[] { "1", "2", "3", "4", "5" })
            {
                List<KeyValuePair<Map_DrawItem, string>> list;
                byLayer.TryGetValue(key, out list);
                sb.Append(nl).Append(i1).Append("[").Append(key).Append("] =").Append(nl);
                sb.Append(i1).Append(LayerTable(key, list, i1, unit, nl)).Append(",");
            }
            sb.Append(nl).Append(ind).Append("}");
            return sb.ToString();
        }

        // Table "drawings" complète (fichier qui n'en avait pas)
        private static string DrawingsTable(Dictionary<string, List<KeyValuePair<Map_DrawItem, string>>> byLayer, string ind, string unit, string nl, bool withOptions)
        {
            string i1 = ind + unit;
            var sb = new StringBuilder();
            sb.Append("{").Append(nl);
            if (withOptions)
            {
                // Comme l'éditeur : rien de caché sur la carte F10, pour aucun rôle ni camp
                sb.Append(i1).Append("[\"options\"] =").Append(nl).Append(i1).Append("{").Append(nl);
                sb.Append(i1 + unit).Append("[\"hiddenOnF10Map\"] =").Append(nl).Append(i1 + unit).Append("{").Append(nl);
                foreach (string role in new[] { "Observer", "Instructor", "ForwardObserver", "ArtilleryCommander", "Spectrator", "Pilot" })
                    sb.Append(i1 + unit + unit).Append("[\"" + role + "\"] = { [\"Neutral\"] = false, [\"Blue\"] = false, [\"Red\"] = false, },").Append(nl);
                sb.Append(i1 + unit).Append("},").Append(nl).Append(i1).Append("},").Append(nl);
            }
            sb.Append(i1).Append("[\"layers\"] =").Append(nl);
            sb.Append(i1).Append(LayersTable(byLayer, i1, unit, nl)).Append(",").Append(nl);
            sb.Append(ind).Append("}");
            return sb.ToString();
        }

        // Texte Lua entre guillemets, comme l'écrit DCS : un retour à la ligne s'écrit "\" suivi du vrai retour (un retour nu dans les guillemets = Lua illisible)
        private static string DrawStr(string s, string nl)
        {
            s = (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
            s = s.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\\" + nl);
            return "\"" + s + "\"";
        }

        // Le texte est-il du Lua valide (le vrai analyseur, rien n'est exécuté) ? Notre petit lecteur est plus souple que Lua : il ne voit pas une erreur de syntaxe.
        private static bool LuaSyntaxOk(string text, out string error)
        {
            error = "";
            try
            {
                using (var lua = new NLua.Lua())
                    lua.LoadString(text, "mission");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        // Un objet de dessin : de "{" à "}" (sans la virgule finale). ind = indentation de l'accolade.
        private static string DrawObject(Map_DrawItem it, string name, string layerName, string ind, string unit, string nl)
        {
            string i1 = ind + unit;
            var sb = new StringBuilder();
            Action<string, string> put = (key, value) =>
            {
                string kept;
                if (it.Keep != null && it.Keep.TryGetValue(key, out kept)) value = kept;       // dessin natif : valeur d'origine
                sb.Append(i1).Append("[\"").Append(key).Append("\"] = ").Append(value).Append(",").Append(nl);
            };

            sb.Append("{").Append(nl);
            double mx = it.Points.Count > 0 ? it.Points[0][0] : 0, my = it.Points.Count > 0 ? it.Points[0][1] : 0;
            Color line = Color.FromArgb(255, it.Col);
            Color fillCol = it.Filled ? Color.FromArgb(70, it.Col) : Color.FromArgb(0, it.Col);

            switch (it.Tool)
            {
                case "line":
                case "polygon":
                    {
                        bool poly = it.Tool == "polygon";
                        put("primitiveType", LuaText(poly ? "Polygon" : "Line"));
                        if (poly) put("polygonMode", LuaText("free")); else { put("lineMode", LuaText("segments")); put("closed", "false"); }
                        sb.Append(i1).Append("[\"points\"] =").Append(nl).Append(i1).Append("{").Append(nl);
                        // polygone : DCS ne ferme pas la forme tout seul, le dernier point doit être le premier (sinon le dernier côté manque en jeu)
                        int total = it.Points.Count + (poly ? 1 : 0);
                        for (int k = 0; k < total; k++)
                        {
                            double[] pk = it.Points[k % it.Points.Count];
                            sb.Append(i1 + unit).Append("[").Append(k + 1).Append("] = { [\"x\"] = ").Append(LuaN(pk[0] - mx)).Append(", [\"y\"] = ").Append(LuaN(pk[1] - my)).Append(", },").Append(nl);
                        }
                        sb.Append(i1).Append("},").Append(nl);
                        put("thickness", (it.Width * 2).ToString(CultureInfo.InvariantCulture));
                        put("style", LuaText(it.Dashed ? "dash" : "solid"));
                        put("colorString", LuaColor(line, 255));
                        if (poly) put("fillColorString", LuaColor(fillCol, it.Filled ? 70 : 0));        // une ligne DCS n'a pas de remplissage
                        break;
                    }
                case "circle":
                    put("primitiveType", LuaText("Polygon"));
                    put("polygonMode", LuaText("circle"));
                    put("radius", LuaN(it.Radius));
                    put("thickness", (it.Width * 2).ToString(CultureInfo.InvariantCulture));
                    put("style", LuaText(it.Dashed ? "dash" : "solid"));
                    put("colorString", LuaColor(line, 255));
                    put("fillColorString", LuaColor(fillCol, it.Filled ? 70 : 0));
                    break;
                default:        // text et marker : un cadre de texte (le marqueur est un porteur dans le calque Author)
                    put("primitiveType", LuaText("TextBox"));
                    put("text", DrawStr(it.Text, nl));
                    put("font", LuaText("DejaVuLGCSansCondensed.ttf"));
                    put("fontSize", "24");
                    put("angle", "0");
                    put("borderThickness", "0");
                    put("colorString", LuaColor(line, 255));
                    put("fillColorString", LuaColor(line, 0));
                    break;
            }
            put("mapX", LuaN(mx));
            put("mapY", LuaN(my));
            put("layerName", LuaText(layerName));
            put("name", DrawStr(name, nl));
            put("visible", "true");
            sb.Append(ind).Append("}");
            return sb.ToString();
        }
    }
}
