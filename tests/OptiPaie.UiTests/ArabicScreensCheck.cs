using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.0 — PERMANENT, release-failing: no French on an Arabic screen.
    ///
    /// Builds a small company (10 employees, a year of use - the same builder as the release speed check) in a
    /// temporary folder, opens every section of the menu and the main dialogs (employee card, new employee, whole
    /// month, month close, users, new leave, new advance, new contract, fingerprint device) in ARABIC at the size of a
    /// 1366 × 768 laptop, and reads every text on them. A Latin word that is not
    ///   • a brand or a legal acronym kept as-is (OptiPaie, CNAS, IRG, DAC, NSS, RIB, PDF, Excel…, see ScreenAudit.Kept),
    ///   • nor something the customer typed (names, posts, trainings, equipment… read from the company's own tables),
    /// is French left on an Arabic screen: the test fails and names the screen and the word.
    ///
    /// Runs in the release (release.yml, step « UI tests », which runs every OptiPaie.UiTests test that is not
    /// [Explicit] and not SpeedCheck): a version that puts French back on an Arabic screen cannot be published.
    /// Known, accepted words go in arabic-screens-known.txt (one « screen<TAB>word » per line) - empty at 1.64.0.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Category("ArabicScreens")]
    public sealed class ArabicScreensCheck
    {
        [Test]
        public void No_French_word_on_any_Arabic_screen()
        {
            string root = Path.Combine(Path.GetTempPath(), "optipaie-arabic-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Study3Companies.BuildCompany(root, 10);
                string db = Path.Combine(root, "db-10", "optipaie.db");
                Assert.That(File.Exists(db), Is.True, "the test company was built");

                List<ScreenAudit.Finding> findings = ScreenAudit.Walk(db, "ar", null, everyWindow: true);

                HashSet<string> known = Known();
                List<string> french = findings.Where(f => f.Kind == "FRENCH")
                    .Select(f => f.Screen + "\t" + f.Word)
                    .Where(k => !known.Contains(k))
                    .Distinct().ToList();
                List<string> errors = findings.Where(f => f.Kind == "ERROR").Select(f => f.ToString()).ToList();

                TestContext.Progress.WriteLine("Arabic screens read: " + ScreenAudit.ScreensRead + " - " + findings.Count(f => f.Kind == "FRENCH") + " French word(s), "
                    + known.Count + " known, " + errors.Count + " screen error(s)");
                Assert.That(errors, Is.Empty, "a screen could not be opened in Arabic:" + Environment.NewLine + string.Join(Environment.NewLine, errors));
                Assert.That(french, Is.Empty, "French left on an Arabic screen (screen<TAB>word):" + Environment.NewLine
                    + string.Join(Environment.NewLine, findings.Where(f => f.Kind == "FRENCH").Select(f => f.ToString())));
            }
            finally
            {
                try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); Directory.Delete(root, true); } catch { }
            }
        }

        /// <summary>The word filter itself: identifiers (device code, key, hash) are data; real French words still fail.</summary>
        [TestCase("معرّف الجهاز : DFCFE0C1ADC6D003B8BEA565E029CCB5", false)]
        [TestCase("المفتاح OPT-7F3A-22C1-9B0E", false)]
        [TestCase("رقم 2026", false)]
        [TestCase("حفظ Enregistrer", true)]
        [TestCase("Bulletins de paie", true)]
        [TestCase("Version 1.64.0", true)]
        public void Word_filter_keeps_identifiers_and_catches_french(string text, bool french)
        {
            Assert.That(ScreenAudit.HasFrench(text, new HashSet<string>(StringComparer.OrdinalIgnoreCase), out string word), Is.EqualTo(french), word);
        }

        private static HashSet<string> Known()
        {
            string file = Path.Combine(TestContext.CurrentContext.TestDirectory, "arabic-screens-known.txt");
            if (!File.Exists(file)) return new HashSet<string>();
            return new HashSet<string>(File.ReadAllLines(file).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#")));
        }
    }
}
