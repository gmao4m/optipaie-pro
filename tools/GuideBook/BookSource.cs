using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace GuideBook
{
    /// <summary>
    /// Reads one language folder of the guide (docs/guide/fr or docs/guide/ar).
    /// 00-book.txt holds the book's own words (title, labels, the "I want to..." list);
    /// every other NN-*.txt file is one chapter. Line format (one idea per line):
    ///   @part Title | Subtitle          a part divider page
    ///   @chapter Title                  a chapter (new page; its title is the running header)
    ///   @feature id | Title             one feature (never split across two pages)
    ///   what: / why: / watch: / text:   the blocks of a feature
    ///   fix:                            1.73.0: what to do when it does not work
    ///   1. ... 2. ...                   the steps (numbers match the numbers on the picture)
    ///   img: name | caption             a picture from docs/guide/images/LANG/name.png
    ///   terms: a; b; c                  words for the index
    ///   q: / a:                         a question and its answer (part four)
    ///   | a | b | c |                   a table row (first row = header)
    /// </summary>
    public sealed class Book
    {
        public string Lang = "fr";
        public Dictionary<string, string> Words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public List<KeyValuePair<string, string>> Wants = new List<KeyValuePair<string, string>>();
        public List<Part> Parts = new List<Part>();
        public bool Rtl => Lang == "ar";
        public string W(string key) => Words.TryGetValue(key, out var v) ? v : key;

        public IEnumerable<Feature> AllFeatures() => Parts.SelectMany(p => p.Chapters).SelectMany(c => c.Features);

        public static Book Load(string folder, string lang) =>
            Load(ReadLines(Path.Combine(folder, "00-book.txt")),
                 Directory.GetFiles(folder, "*.txt").Where(f => !Path.GetFileName(f).StartsWith("00"))
                          .Select(f => new KeyValuePair<string, IEnumerable<string>>(Path.GetFileName(f), ReadLines(f))),
                 lang);

        /// <summary>1.73.0: the same reading from text already in memory (the program carries the guide inside it).
        /// <paramref name="chapters"/>: file name → its lines; read in file-name order, like the folder.</summary>
        public static Book Load(IEnumerable<string> bookLines, IEnumerable<KeyValuePair<string, IEnumerable<string>>> chapters, string lang)
        {
            var b = new Book { Lang = lang };
            foreach (string line in bookLines.Where(l => !l.TrimStart().StartsWith("#")))
            {
                int i = line.IndexOf(':');
                if (i <= 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                if (k == "want")
                {
                    int a = v.LastIndexOf("->", StringComparison.Ordinal);
                    b.Wants.Add(new KeyValuePair<string, string>(v.Substring(0, a).Trim(), v.Substring(a + 2).Trim()));
                }
                else b.Words[k] = v;
            }

            Part part = null; Chapter chap = null; Feature feat = null; Block table = null; Block qa = null;
            foreach (var file in chapters.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                int n = 0;
                foreach (string raw in file.Value.Where(l => !l.TrimStart().StartsWith("#")))
                {
                    n++;
                    string line = raw.TrimEnd();
                    if (line.Length == 0) { table = null; continue; }
                    string where = file.Key + ":" + n;
                    if (line.StartsWith("@part "))
                    {
                        var p = Split(line.Substring(6));
                        part = new Part { Title = p[0], Subtitle = p.Length > 1 ? p[1] : "" };
                        b.Parts.Add(part); chap = null; feat = null; table = null; continue;
                    }
                    if (line.StartsWith("@chapter "))
                    {
                        if (part == null) throw new InvalidDataException(where + ": @chapter before any @part");
                        chap = new Chapter { Title = line.Substring(9).Trim(), Id = "ch" + (b.Parts.Sum(x => x.Chapters.Count) + 1) };
                        part.Chapters.Add(chap); feat = null; table = null; continue;
                    }
                    if (line.StartsWith("@feature "))
                    {
                        if (chap == null) throw new InvalidDataException(where + ": @feature before any @chapter");
                        var p = Split(line.Substring(9));
                        feat = new Feature { Id = p[0], Title = p[1] };
                        chap.Features.Add(feat); table = null; continue;
                    }
                    if (feat == null) throw new InvalidDataException(where + ": text outside a @feature: " + line);
                    if (line.StartsWith("|"))
                    {
                        var cells = line.Trim('|').Split('|').Select(c => c.Trim()).ToList();
                        if (table == null) { table = new Block { Kind = "table" }; feat.Blocks.Add(table); }
                        table.Rows.Add(cells); continue;
                    }
                    table = null;
                    int colon = line.IndexOf(':');
                    string key = colon > 0 && colon < 8 ? line.Substring(0, colon) : "";
                    string val = colon > 0 && colon < 8 ? line.Substring(colon + 1).Trim() : line;
                    switch (key)
                    {
                        case "what": feat.What = val; break;
                        case "why": feat.Why = val; break;
                        case "terms": feat.Terms.AddRange(val.Split(';').Select(t => t.Trim()).Where(t => t.Length > 0)); break;
                        case "watch": feat.Blocks.Add(new Block { Kind = "watch", Text = val }); break;
                        case "fix": feat.Blocks.Add(new Block { Kind = "fix", Text = val }); break;
                        case "text": feat.Blocks.Add(new Block { Kind = "text", Text = val }); break;
                        case "img":
                            var ip = Split(val);
                            feat.Blocks.Add(new Block { Kind = "img", Text = ip[0], Caption = ip.Length > 1 ? ip[1] : "" }); break;
                        case "q": qa = new Block { Kind = "qa", Text = val }; feat.Blocks.Add(qa); break;
                        case "a":
                            if (qa == null) throw new InvalidDataException(where + ": a: without q:");
                            qa.Rows.Add(new List<string> { val }); break;
                        default:
                            int dot = line.IndexOf(". ", StringComparison.Ordinal);
                            if (dot > 0 && dot <= 2 && char.IsDigit(line[0]))
                            {
                                var last = feat.Blocks.LastOrDefault();
                                if (last == null || last.Kind != "steps") { last = new Block { Kind = "steps" }; feat.Blocks.Add(last); }
                                last.Rows.Add(new List<string> { line.Substring(0, dot), line.Substring(dot + 2).Trim() });
                            }
                            else throw new InvalidDataException(where + ": not understood: " + line);
                            break;
                    }
                }
            }
            return b;
        }

        private static string[] Split(string s) => s.Split('|').Select(x => x.Trim()).ToArray();

        private static IEnumerable<string> ReadLines(string path) =>
            File.ReadAllLines(path, new UTF8Encoding(false)).Where(l => !l.TrimStart().StartsWith("#"));
    }

    public sealed class Part { public string Title, Subtitle; public List<Chapter> Chapters = new List<Chapter>(); }
    public sealed class Chapter { public string Id, Title; public List<Feature> Features = new List<Feature>(); }
    public sealed class Feature
    {
        public string Id, Title, What, Why;
        public List<string> Terms = new List<string>();
        public List<Block> Blocks = new List<Block>();
    }
    public sealed class Block
    {
        public string Kind, Text, Caption;
        public List<List<string>> Rows = new List<List<string>>();
    }
}
