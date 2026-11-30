using System;
using System.IO;
using NUnit.Framework;
using OptiPaie.Common.Constants;
using OptiPaie.Desktop.Composition;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// Upgrades a COPY of a database exactly as the program does at start-up (bootstrapper: pre-migration
    /// backup, then the pending migrations) and leaves the upgraded copy in UPGRADE_COPY_DIR for an
    /// external before/after comparison. The source (UPGRADE_SOURCE_DB) is only read. [Explicit].
    /// </summary>
    [TestFixture, Explicit]
    public sealed class UpgradeCopyHarness
    {
        [Test]
        public void Upgrade_A_Copy()
        {
            string source = Environment.GetEnvironmentVariable("UPGRADE_SOURCE_DB");
            string dir = Environment.GetEnvironmentVariable("UPGRADE_COPY_DIR");
            Assert.That(File.Exists(source), Is.True, "UPGRADE_SOURCE_DB not found");
            Assert.That(string.IsNullOrWhiteSpace(dir), Is.False, "UPGRADE_COPY_DIR missing");
            Assert.That(dir.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase), Is.LessThan(0), "never the live folder");

            Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, AppConstants.DatabaseFileName);
            File.Copy(source, copy, true);

            AppServices services = CompositionRoot.Build(new OptiPaie.Common.Configuration.AppConfiguration(dir, "fr"));
            Assert.That(services, Is.Not.Null);
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            TestContext.Out.WriteLine("upgraded copy: " + copy);
        }
    }
}
