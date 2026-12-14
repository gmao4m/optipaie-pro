using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Desktop.Composition;

namespace OptiPaie.UiTests
{
    /// <summary>1.64.0 ([Explicit]): every report built on a COPY of a company database; the French words it shows
    /// (title, subtitle, columns, fixed cell words) listed once each, to translate them for the Arabic screen.</summary>
    [TestFixture, Explicit]
    public sealed class ReportTextsDump
    {
        [Test]
        public void Dump()
        {
            string db = Environment.GetEnvironmentVariable("SHOTS_DB");
            string outFile = Environment.GetEnvironmentVariable("REPORT_TEXTS_OUT");
            Assert.That(db, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-rptdump-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(db, Path.Combine(dir, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
            long cid = s.Companies.GetAll().First().Id;
            HashSet<string> data = ScreenAudit.DataWords(Path.Combine(dir, "optipaie.db"));
            var lines = new List<string>();
            foreach (ReportDescriptor r in s.Reports.GetReports(cid))
            {
                lines.Add("CATALOG\t" + r.Title);
                ReportTable t = s.Reports.Build(r.Key, cid, 2026, 11);
                lines.Add("TITLE\t" + t.Title);
                lines.Add("SUBTITLE\t" + t.Subtitle);
                foreach (string c in t.Columns) lines.Add("COLUMN\t" + c);
                foreach (IReadOnlyList<string> row in t.Rows)
                    foreach (string cell in row)
                        if (!string.IsNullOrWhiteSpace(cell) && Regex.IsMatch(cell, "[A-Za-zÀ-ÿ]{2}") && !data.Contains(cell.Trim()))
                            lines.Add("CELL\t" + cell);
            }
            File.WriteAllLines(outFile, lines.Distinct());
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
