// Fichier : LiveryLicenses.Analyze.cs
// But : analyser une livree (dossier ou .zip) : lire ses petits fichiers texte, decider le statut, et pour
//       chaque preuve noter le nom du fichier et la phrase exacte.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DCE_Manager
{
    internal static partial class LiveryLicenses
    {
        private const string ExportInfoFile = "DCE_Manager_info.txt";

        // ---------------------------------------------------------------
        //  Analyse d'une livree : lecture des petits fichiers texte
        // ---------------------------------------------------------------

        // Prohibitions de diffusion (anglais, francais, russe)
        private static readonly Regex[] ForbidRegex = MakeRegex(new[]
        {
            @"\bdo\s+not\s+(re-?\s?)?(upload|distribut\w*|share|publish|post|host|mirror|repost)",
            @"\bdon['’]?t\s+(re-?\s?)?(upload|distribut\w*|share|publish|post|host|repost)",
            @"\b(can|could|may|must|should|shall|will|is|are)\s*(not|n['’]?t)\s+(be\s+)?(re-?\s?)?(upload|distribut|shar|publish|post|host|repost)\w*",
            @"\bcan['’]t\s+(be\s+)?(re-?\s?)?(upload|distribut|shar|publish|post|host|repost)\w*",
            @"\bcannot\s+(be\s+)?(re-?\s?)?(upload|distribut|shar|publish|post|host|repost)\w*",
            @"\bno\s+(re-?\s?)?(upload\w*|distribution|hosting|sharing|posting|publishing)",
            @"\b(not|never)\s+(to\s+)?(be\s+)?(re-?\s?)?(uploaded|distributed|shared|published|posted|hosted|reposted)",
            @"\b(distribution|redistribution|upload\w*|sharing|publication|hosting)\s+(is\s+|are\s+)?(strictly\s+)?(prohibited|forbidden|not\s+allowed|not\s+permitted)",
            @"\b(prohibited|forbidden|not\s+allowed|not\s+permitted)\b",
            @"\b(personal|private)\s+use\s+only",
            @"\bwithout\s+(my\s+|the\s+author'?s?\s+|prior\s+|written\s+|explicit\s+|the\s+owner'?s?\s+)+(written\s+)?(permission|consent|authori[sz]ation)",
            @"\b(non|pas)\s+autoris\w*",
            @"\bne\s+pas\s+(re)?(distribuer|diffuser|partager|publier|uploader|mettre\s+en\s+ligne)",
            @"\binterdit\w*",
            @"\bsans\s+(l['’]\s?)?(autorisation|accord|permission)",
            @"запрещ\w*",
            @"без\s+разрешения"
        });

        // Autorisations
        private static readonly Regex[] PermitRegex = MakeRegex(new[]
        {
            @"\bfree\s+(to\s+)?(use|distribut\w*|share)",
            @"\bfeel\s+free\s+to\s+(use|share|distribut\w*|redistribut\w*|upload|modify|repaint)",
            @"\bfreeware\b",
            @"\bcreative\s+commons\b",
            @"\bcc[\s-]by\b",
            @"\bpublic\s+domain\b",
            @"\byou\s+(may|can)\s+(freely\s+)?(redistribut\w*|distribut\w*|share|modify)",
            @"(?<!non\s)(?<!pas\s)\b(redistribution|distribution|partage|diffusion)\s+(est\s+)?(libre|autoris\w+|permis\w*)",
            @"\bpartage\s+libre",
            @"\bpermission\s+(is\s+)?(hereby\s+)?granted",
            @"\bredistribution\s+(is\s+)?(allowed|permitted|authori[sz]ed)",
            @"\bopen[\s-]?source\b",
            @"\bmit\s+license\b"
        });

        // Simple mention de droits d'auteur / licence
        private static readonly Regex[] CopyrightRegex = MakeRegex(new[]
        {
            @"©",
            @"\(c\)\s*\d{4}",
            @"\bcopyright\b",
            @"\ball\s+rights\s+reserved\b",
            @"\blicen[sc]e\b",
            @"\bdroits\s+r[ée]serv[ée]s\b"
        });

        private static readonly Regex LinkRegex = new Regex(@"(https?://|www\.)[^\s""'<>\]\)]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly string[] IgnoredLinkParts = { "w3.org", "schemas.", "purl.org", "xmlns", "microsoft.com", "adobe.com" };

        // Auteur : "Author: X", "Skin by X", "Painted by X"... (le nom s'arrete a la fin de la ligne)
        private static readonly Regex AuthorRegex = new Regex(
            @"(?:\b(?:authors?|auteur|автор)[ \t]*[:=]|\b(?:skin|livery|repaint(?:ed)?|paint(?:ed)?|textures?|created|made)[ \t]+by\b[ \t]*[:=]?)[ \t]*([^\r\n]{2,80})",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        // Le premier nom trouve. Les fichiers de la livree passent avant ceux du dossier de l'avion.
        private static string FindAuthor(List<KeyValuePair<string, string>> texts)
        {
            var ordered = texts.OrderBy(t => t.Key.StartsWith("(aircraft folder)") ? 2 : IsInfoName(t.Key) ? 0 : 1);

            foreach (KeyValuePair<string, string> file in ordered)
            {
                foreach (Match m in AuthorRegex.Matches(file.Value))
                {
                    // "template by X", "based on the skin by X" : ce n'est pas l'auteur de cette livree
                    int lineStart = file.Value.LastIndexOf('\n', m.Index) + 1;
                    string before = file.Value.Substring(lineStart, m.Index - lineStart);

                    if (Regex.IsMatch(before, @"template|based|thank|original|credit", RegexOptions.IgnoreCase))
                        continue;

                    string name = CleanAuthor(m.Groups[1].Value);

                    if (name != "")
                        return name;
                }
            }

            return "";
        }

        private static string CleanAuthor(string text)
        {
            // on coupe avant ce qui suit le nom (lien, parenthese, suite de la phrase)
            string name = Regex.Split(text, @"https?:|www\.|\s-{1,2}\s|[,;(\[<\\|]|\.(\s|$)|\s(?:for|using|with|based|from|and the)\s", RegexOptions.IgnoreCase)[0];
            name = name.Trim(' ', '\t', '"', '\'', '*', '-', '=', ':', '.', '!', '}');

            // "made by the team", "made by hand" : pas un nom
            if (name.Length < 2 || name.Length > 40 || name.Split(' ').Length > 5
                || !name.Any(char.IsLetter)
                || Regex.IsMatch(name, @"^(the|a|an|me|my|hand|this|using|eagle dynamics)\b", RegexOptions.IgnoreCase))
                return "";

            return name;
        }

        private static Regex[] MakeRegex(string[] patterns)
        {
            return patterns
                .Select(p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled))
                .ToArray();
        }

        private static readonly string[] TextExtensions = { ".txt", ".md", ".rtf", ".html", ".htm", ".url", ".nfo", ".readme" };
        private static readonly string[] DocExtensions = { ".pdf", ".doc", ".docx", ".odt" };
        private static readonly string[] InfoNameParts = { "readme", "read me", "licen", "copyright", "credit", "author", "terms", "lisez", "leame", "eula", "notice", "about" };

        private static bool IsInfoName(string fileName)
        {
            string lower = fileName.ToLowerInvariant();
            return InfoNameParts.Any(p => lower.Contains(p));
        }

        private static bool IsTextFile(string name)
        {
            // notre propre fichier d'export cite les phrases d'origine : il ne doit pas etre relu
            if (name.EndsWith(ExportInfoFile, StringComparison.OrdinalIgnoreCase))
                return false;

            string ext = System.IO.Path.GetExtension(name).ToLowerInvariant();

            return TextExtensions.Contains(ext) || name.Equals("description.lua", StringComparison.OrdinalIgnoreCase)
                || (ext == "" && IsInfoName(name));
        }

        private static bool IsDocFile(string name)
        {
            return DocExtensions.Contains(System.IO.Path.GetExtension(name).ToLowerInvariant());
        }

        // Analyse la livree de "entry" (entry.Path) et remplit les champs "detecte"
        private static void AnalyzeInto(LiveryLicenseEntry entry, ConcurrentDictionary<string, List<string>> parentCache)
        {
            entry.LastScan = DateTime.Now.ToString("yyyy-MM-dd HH:mm");

            try
            {
                var texts = new List<KeyValuePair<string, string>>();   // Key = nom du fichier, Value = son contenu
                var docFiles = new List<string>();

                if (LiveryFinder.IsZipPath(entry.Path) && File.Exists(entry.Path))
                    ReadZip(entry.Path, texts, docFiles);
                else
                    ReadFolder(entry.Path, entry.Path, 0, texts, docFiles);

                // Un readme pose a cote des livrees (dans le dossier de l'avion) concerne souvent toutes les livrees
                string parent = System.IO.Path.GetDirectoryName(entry.Path);

                if (!string.IsNullOrEmpty(parent))
                {
                    foreach (string f in GetParentInfoFiles(parent, parentCache))
                    {
                        string name = System.IO.Path.GetFileName(f);

                        if (IsDocFile(name))
                            docFiles.Add("(aircraft folder) " + name);
                        else if (IsTextFile(name))
                            AddText(texts, "(aircraft folder) " + name, ReadTextFile(f));
                    }
                }

                var forbidEvidence = new List<string>();
                var permitEvidence = new List<string>();
                var copyEvidence = new List<string>();
                var links = new List<string>();
                bool anyForbid = false, anyPermit = false, anyCopyright = false;

                foreach (KeyValuePair<string, string> file in texts)
                {
                    CheckPatterns(ForbidRegex, file.Value, file.Key, forbidEvidence, ref anyForbid);
                    CheckPatterns(PermitRegex, file.Value, file.Key, permitEvidence, ref anyPermit);
                    CheckPatterns(CopyrightRegex, file.Value, file.Key, copyEvidence, ref anyCopyright);

                    foreach (Match m in LinkRegex.Matches(file.Value))
                    {
                        string link = m.Value.TrimEnd('.', ',', ';', ':', '!', '?');

                        if (IgnoredLinkParts.Any(p => link.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0))
                            continue;

                        if (!links.Contains(link, StringComparer.OrdinalIgnoreCase))
                            links.Add(link);
                    }
                }

                var evidence = new List<string>();

                if (anyForbid && !anyPermit)
                {
                    entry.DetectedStatus = StatusForbidden;
                    evidence.AddRange(forbidEvidence.Take(3));
                }
                else if (anyForbid && anyPermit)
                {
                    entry.DetectedStatus = StatusUnclear;
                    evidence.Add("Mixed: both a prohibition and a permission were found");
                    evidence.AddRange(forbidEvidence.Take(2));
                    evidence.AddRange(permitEvidence.Take(1));
                }
                else if (anyPermit)
                {
                    entry.DetectedStatus = StatusPermitted;
                    evidence.AddRange(permitEvidence.Take(2));
                }
                else if (anyCopyright)
                {
                    entry.DetectedStatus = StatusUnclear;
                    evidence.AddRange(copyEvidence.Take(2));
                }
                else if (docFiles.Count > 0)
                {
                    entry.DetectedStatus = StatusUnclear;
                    evidence.Add("Document present but not read: " + string.Join(", ", docFiles.Take(3)));
                }
                else
                {
                    entry.DetectedStatus = StatusNoInfo;
                    evidence.Add(texts.Count == 0 ? "No readme / license file" : texts.Count + " text file(s), nothing about rights");
                }

                if ((anyForbid || anyCopyright) && docFiles.Count > 0)
                    evidence.Add("(also a document not read: " + string.Join(", ", docFiles.Take(2)) + ")");

                entry.Evidence = string.Join("\n", evidence);
                entry.DetectedLinks = string.Join(" ; ", links.Take(5));
                entry.DetectedAuthor = FindAuthor(texts);
            }
            catch (Exception ex)
            {
                entry.DetectedStatus = StatusNoInfo;
                entry.Evidence = "Scan error: " + ex.Message;
                entry.DetectedLinks = "";
                entry.DetectedAuthor = "";
            }
        }

        // Fichiers "readme / licence / credits" poses dans le dossier de l'avion (listes une seule fois par dossier pendant un scan)
        private static List<string> GetParentInfoFiles(string parent, ConcurrentDictionary<string, List<string>> cache)
        {
            List<string> list;

            if (cache != null && cache.TryGetValue(parent, out list))
                return list;

            try
            {
                list = Directory.Exists(parent)
                    ? Directory.GetFiles(parent).Where(f => IsInfoName(System.IO.Path.GetFileName(f))
                        && !LiveryFinder.IsZipPath(f)).ToList()
                    : new List<string>();
            }
            catch
            {
                list = new List<string>();
            }

            if (cache != null)
                cache[parent] = list;

            return list;
        }

        // Fichiers texte / documents du dossier de la livree et de ses sous-dossiers directs
        private static void ReadFolder(string root, string dir, int depth,
            List<KeyValuePair<string, string>> texts, List<string> docFiles)
        {
            string[] files;

            try
            {
                files = Directory.GetFiles(dir);
            }
            catch
            {
                return;
            }

            foreach (string f in files)
            {
                string name = System.IO.Path.GetFileName(f);
                string label = f.Length > root.Length + 1 ? f.Substring(root.Length + 1) : name;   // ex. "Doc\readme.txt"

                if (IsTextFile(name))
                    AddText(texts, label, ReadTextFile(f));
                else if (IsDocFile(name))
                    docFiles.Add(label);
            }

            if (depth >= 1)
                return;

            try
            {
                foreach (string sub in Directory.GetDirectories(dir))
                    ReadFolder(root, sub, depth + 1, texts, docFiles);
            }
            catch
            {
                // sous-dossier illisible : on ignore
            }
        }

        // Meme chose dans un zip : on ne decompresse que les fichiers texte, en memoire (rien n'est ecrit sur le disque)
        private static void ReadZip(string zipPath, List<KeyValuePair<string, string>> texts, List<string> docFiles)
        {
            string zipName = System.IO.Path.GetFileName(zipPath);

            using (ZipArchive zip = ZipFile.OpenRead(zipPath))
            {
                foreach (ZipArchiveEntry item in zip.Entries)
                {
                    string full = item.FullName.Replace('\\', '/');
                    string name = full.Substring(full.LastIndexOf('/') + 1);

                    // dossier, ou fichier trop profond
                    if (name == "" || full.Count(ch => ch == '/') > 1)
                        continue;

                    string label = zipName + " > " + full;

                    if (IsDocFile(name))
                    {
                        docFiles.Add(label);
                        continue;
                    }

                    if (!IsTextFile(name))
                        continue;

                    using (var reader = new StreamReader(item.Open(), Encoding.UTF8, true))
                        AddText(texts, label, ReadLimited(reader));
                }
            }
        }

        private static void AddText(List<KeyValuePair<string, string>> texts, string label, string text)
        {
            if (text != null)
                texts.Add(new KeyValuePair<string, string>(label, text));
        }

        // Lit au plus 200 000 caracteres (null si illisible)
        private static string ReadTextFile(string file)
        {
            try
            {
                using (var reader = new StreamReader(file, Encoding.UTF8, true))
                    return ReadLimited(reader);
            }
            catch
            {
                return null;
            }
        }

        private static string ReadLimited(StreamReader reader)
        {
            var buffer = new char[200000];
            int n = reader.ReadBlock(buffer, 0, buffer.Length);
            return new string(buffer, 0, n);
        }

        // Cherche chaque motif : note le fichier et la phrase (max 3 preuves par categorie) et leve "any"
        private static void CheckPatterns(Regex[] patterns, string text, string label, List<string> evidence, ref bool any)
        {
            foreach (Regex rx in patterns)
            {
                Match m = rx.Match(text);

                if (!m.Success)
                    continue;

                any = true;

                if (evidence.Count >= 3)
                    continue;

                string line = "File: " + label + "  |  Sentence: \"" + SentenceAround(text, m.Index, m.Length) + "\"";

                // plusieurs motifs tombent souvent sur la meme phrase
                if (!evidence.Contains(line))
                    evidence.Add(line);
            }
        }

        // La phrase entiere autour du texte trouve (200 caracteres au plus de chaque cote)
        private static string SentenceAround(string text, int index, int length)
        {
            const int Max = 200;

            int start = index;
            while (start > 0 && index - start < Max && !EndsSentence(text, start - 1))
                start--;

            int end = index + length;
            while (end < text.Length && end - index - length < Max && !EndsSentence(text, end - 1))
                end++;

            string sentence = Regex.Replace(text.Substring(start, end - start), @"\s+", " ").Trim();

            if (index - start >= Max)
                sentence = "..." + sentence;

            if (end - index - length >= Max)
                sentence += "...";

            return sentence;
        }

        // Fin de phrase : . ! ? suivi d'un blanc, ligne vide, ou ligne suivante qui commence une liste
        private static bool EndsSentence(string text, int i)
        {
            char c = text[i];

            if (c == '.' || c == '!' || c == '?')
                return i + 1 >= text.Length || char.IsWhiteSpace(text[i + 1]);

            if (c != '\n')
                return false;

            int j = i + 1;
            while (j < text.Length && (text[j] == ' ' || text[j] == '\t' || text[j] == '\r'))
                j++;

            return j >= text.Length || text[j] == '\n' || text[j] == '-' || text[j] == '*' || text[j] == '•';
        }
    }
}
