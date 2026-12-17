using System;
using System.IO;
using System.Linq;
using System.Reflection;

namespace GuideBook
{
    public static class Program
    {
        /// <summary>
        /// GuideBook build [repoRoot] [outDir]  -> both books (French + Arabic) from docs/guide/
        /// GuideBook testpage out.pdf            -> the one-page Arabic check
        /// The version printed on the cover is this tool's own build version (Directory.Build.props),
        /// i.e. the program's version, so rebuilding after a release needs no edit.
        /// </summary>
        public static int Main(string[] args)
        {
            if (Environment.GetEnvironmentVariable("GUIDE_DEBUG") != null) QuestPDF.Settings.EnableDebugging = true;
            if (args.Length >= 2 && args[0] == "testpage") { TestPage.Write(args[1]); Console.WriteLine("test page -> " + args[1]); return 0; }
            if (args.Length >= 1 && args[0] == "build")
            {
                string root = args.Length > 1 ? args[1] : FindRoot();
                string outDir = args.Length > 2 ? args[2] : Path.Combine(root, "docs", "guide", "out");
                Directory.CreateDirectory(outDir);
                string version = Version();
                int bad = 0;
                foreach (string lang in new[] { "fr", "ar" })
                {
                    var book = Book.Load(Path.Combine(root, "docs", "guide", lang), lang);
                    bad += Check(book);
                    var doc = new BookDocument(book, Path.Combine(root, "docs", "guide", "images", lang), version,
                                               Path.Combine(root, "docs", "guide", "images", "logo.png"));
                    string pdf = Path.Combine(outDir, "OptiPaie-PRO-Guide-" + lang.ToUpperInvariant() + "-" + version + ".pdf");
                    try { doc.Write(pdf); } catch (Exception ex) { foreach (var pr in ex.GetType().GetProperties()) { try { Console.Error.WriteLine(pr.Name + " = " + pr.GetValue(ex)); } catch { } } throw; }
                    foreach (string m in doc.MissingImages) { Console.WriteLine("  MISSING PICTURE: " + lang + "/" + m); bad++; }
                    Console.WriteLine(lang + " -> " + pdf + "  (" + new FileInfo(pdf).Length / 1024 + " KB)");
                }
                return bad == 0 ? 0 : 2;
            }
            Console.WriteLine("usage: GuideBook build [repoRoot] [outDir] | GuideBook testpage <out.pdf>");
            return 1;
        }

        private static int Check(Book b)
        {
            int bad = 0;
            var ids = b.AllFeatures().Select(f => f.Id).ToList();
            foreach (var g in ids.GroupBy(x => x).Where(g => g.Count() > 1)) { Console.WriteLine("  DUPLICATE id " + b.Lang + ": " + g.Key); bad++; }
            foreach (var w in b.Wants) if (!ids.Contains(w.Value)) { Console.WriteLine("  'want' points to an unknown id " + b.Lang + ": " + w.Value); bad++; }
            return bad;
        }

        private static string Version()
        {
            var a = typeof(Program).Assembly;
            string v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version.ToString(3);
            int plus = v.IndexOf('+');
            return plus > 0 ? v.Substring(0, plus) : v;
        }

        private static string FindRoot()
        {
            string d = AppDomain.CurrentDomain.BaseDirectory;
            while (d != null && !File.Exists(Path.Combine(d, "Directory.Build.props"))) d = Path.GetDirectoryName(d.TrimEnd('\\'));
            return d ?? Environment.CurrentDirectory;
        }
    }
}
