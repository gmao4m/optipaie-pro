using System;
using System.IO;
using QuestPDF.Drawing;

namespace GuideBook
{
    /// <summary>Registers the program's own embedded document font (IBM Plex Sans Arabic: Latin + Arabic).</summary>
    public static class Fonts
    {
        public const string Family = "IBM Plex Sans Arabic";
        private static bool _done;
        public static void Register()
        {
            if (_done) return;
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fonts");
            foreach (string f in Directory.GetFiles(dir, "*.ttf"))
                using (var s = File.OpenRead(f)) FontManager.RegisterFont(s);
            _done = true;
        }
    }
}
