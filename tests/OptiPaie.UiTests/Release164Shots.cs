using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.0 ([Explicit]): every section and the main dialogs on a COPY of a company database, at the size of a
    /// 1366 × 768 laptop, French then Arabic - a picture of each (SHOTS_OUT\{fr,ar}\) and the findings
    /// (menu fit, cut texts, French on Arabic screens) in SHOTS_OUT\findings-{fr,ar}.tsv.
    ///   SHOTS_DB  = the company database to copy (never the live folder)
    ///   SHOTS_OUT = where the pictures go
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release164Shots
    {
        [Test]
        public void Every_section_fr_and_ar_at_1366x768()
        {
            string db = Environment.GetEnvironmentVariable("SHOTS_DB");
            string outDir = Environment.GetEnvironmentVariable("SHOTS_OUT");
            Assert.That(db, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            Assert.That(outDir, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            foreach (string lang in (Environment.GetEnvironmentVariable("SHOTS_LANGS") ?? "fr,ar").Split(','))
            {
                string shots = Path.Combine(outDir, lang);
                Directory.CreateDirectory(shots);
                string menu = null;
                List<ScreenAudit.Finding> findings = ScreenAudit.Walk(db, lang, (name, w) =>
                {
                    if (menu == null && w is OptiPaie.Desktop.Shell.MainWindow) menu = ScreenAudit.MenuLine(w);
                    ScreenAudit.Save(w, Path.Combine(shots, name + ".png"));
                }, Environment.GetEnvironmentVariable("SHOTS_ALL") == "1");
                File.WriteAllLines(Path.Combine(outDir, "findings-" + lang + ".tsv"), new[] { menu ?? "menu: ?" }.Concat(findings.Select(f => f.ToString())));
                TestContext.Progress.WriteLine(lang + ": " + menu + " · " + string.Join(" · ", findings.GroupBy(f => f.Kind).Select(g => g.Key + " " + g.Count())));
            }
        }
    }
}
