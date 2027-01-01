using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using GuideBook;

namespace OptiPaie.Desktop.Guide
{
    /// <summary>
    /// 1.73.0 — the user guide carried inside the program (no Internet, no file next to the program): the chapter
    /// texts and pictures are resources of the program, read by the same reader as the printed book.
    /// </summary>
    public static class GuideStore
    {
        private const string Prefix = "Guide/";
        private static readonly ConcurrentDictionary<string, Book> Books = new ConcurrentDictionary<string, Book>();
        private static Assembly Asm => typeof(GuideStore).Assembly;

        public static Book Load(string lang) => Books.GetOrAdd(lang, l =>
        {
            string folder = Prefix + l + "/";
            var names = Asm.GetManifestResourceNames().Where(n => n.StartsWith(folder, StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.Ordinal)).ToList();
            var book = names.Single(n => n.EndsWith("/00-book.txt", StringComparison.Ordinal));
            var chapters = names.Where(n => n != book)
                .Select(n => new KeyValuePair<string, IEnumerable<string>>(n.Substring(folder.Length), Lines(n)));
            return Book.Load(Lines(book), chapters, l);
        });

        public static byte[] Image(string lang, string name)
        {
            using (Stream s = Asm.GetManifestResourceStream(Prefix + "images/" + lang + "/" + name + ".png"))
            {
                if (s == null) return null;
                var m = new MemoryStream(); s.CopyTo(m); return m.ToArray();
            }
        }

        /// <summary>The whole guide as one PDF (the printed book), written to <paramref name="path"/>.</summary>
        public static void SavePdf(string lang, string path, string version)
        {
            // the book builder reads pictures from a folder: a private temporary one, removed afterwards
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-guide-" + Guid.NewGuid().ToString("N"));
            string img = Path.Combine(dir, lang);
            Directory.CreateDirectory(img);
            try
            {
                foreach (string n in Asm.GetManifestResourceNames().Where(n => n.StartsWith(Prefix + "images/" + lang + "/", StringComparison.Ordinal)))
                    using (Stream s = Asm.GetManifestResourceStream(n))
                    using (FileStream f = File.Create(Path.Combine(img, n.Substring(n.LastIndexOf('/') + 1)))) s.CopyTo(f);
                string logo = Path.Combine(dir, "logo.png");
                using (Stream s = Asm.GetManifestResourceStream(Prefix + "images/logo.png"))
                using (FileStream f = File.Create(logo)) s.CopyTo(f);
                new BookDocument(Load(lang), img, version, logo).Write(path);
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        private static IEnumerable<string> Lines(string resource)
        {
            using (Stream s = Asm.GetManifestResourceStream(resource))
            using (var r = new StreamReader(s, new UTF8Encoding(false), true))
            {
                var list = new List<string>();
                string line;
                while ((line = r.ReadLine()) != null) list.Add(line);
                return list;
            }
        }
    }
}
