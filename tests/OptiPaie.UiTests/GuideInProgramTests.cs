using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using GuideBook;
using NUnit.Framework;
using OptiPaie.Desktop.Guide;
using OptiPaie.Desktop.ViewModels.Guide;
using UglyToad.PdfPig;

namespace OptiPaie.UiTests
{
    /// <summary>1.73.0 — the user guide carried inside the program: both books read, every page has its words and
    /// its « si ça ne marche pas » line, every picture is inside the program, F1 knows a page for every section,
    /// and the whole guide saves as one PDF.</summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public class GuideInProgramTests
    {
        [OneTimeSetUp]
        public void Fonts()
        {
            // the same start as the other PDF tests: the document fonts load from the running program
            if (Application.Current == null)
            {
                var app = new OptiPaie.Desktop.App();
                typeof(OptiPaie.Desktop.App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            typeof(OptiPaie.Desktop.App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        }

        [TestCase("fr")]
        [TestCase("ar")]
        public void Book_IsComplete(string lang)
        {
            Book b = GuideStore.Load(lang);
            var pages = b.AllFeatures().ToList();
            Assert.That(pages.Count, Is.GreaterThanOrEqualTo(57), "pages");
            Assert.That(pages.Select(p => p.Id).Distinct().Count(), Is.EqualTo(pages.Count), "a page name used twice");
            foreach (Feature f in pages)
            {
                Assert.That(f.Title, Is.Not.Empty, f.Id);
                foreach (Block img in f.Blocks.Where(x => x.Kind == "img"))
                    Assert.That(GuideStore.Image(lang, img.Text), Is.Not.Null, f.Id + ": picture " + img.Text + " is not inside the program");
                // every how-to page says what to do when it does not work (the questions pages are answers already)
                if (f.Blocks.Any(x => x.Kind == "steps"))
                    Assert.That(f.Blocks.Any(x => x.Kind == "fix"), Is.True, f.Id + " has no « si ça ne marche pas » line");
            }
        }

        [Test]
        public void BothLanguages_HaveTheSamePages()
        {
            var fr = GuideStore.Load("fr").AllFeatures().Select(f => f.Id).ToList();
            var ar = GuideStore.Load("ar").AllFeatures().Select(f => f.Id).ToList();
            CollectionAssert.AreEquivalent(fr, ar);
        }

        [Test]
        public void F1_KnowsAPage_ForEverySection()
        {
            var ids = GuideStore.Load("fr").AllFeatures().Select(f => f.Id).ToHashSet();
            foreach (var kv in GuideViewModel.PageOfSection)
                Assert.That(ids, Does.Contain(kv.Value), "F1 on " + kv.Key + " points to a page that does not exist");
            foreach (string section in OptiPaie.Desktop.Shell.SectionLookKeys.All)
                Assert.That(GuideViewModel.PageOfSection.ContainsKey(section), Is.True, "F1 has no page for « " + section + " »");
        }

        [TestCase("fr")]
        [TestCase("ar")]
        public void WholeGuide_SavesAsOnePdf(string lang)
        {
            string dir = Path.Combine(TestContext.CurrentContext.WorkDirectory, "guide-pdf");
            Directory.CreateDirectory(dir);
            string pdf = Path.Combine(dir, "guide-" + lang + ".pdf");
            GuideStore.SavePdf(lang, pdf, "1.73.0");
            using (PdfDocument d = PdfDocument.Open(pdf))
            {
                TestContext.Progress.WriteLine($"{lang}: {d.NumberOfPages} pages, {new FileInfo(pdf).Length / 1024} KB");
                Assert.That(d.NumberOfPages, Is.GreaterThan(60));
            }
        }
    }
}
