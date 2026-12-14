using System;
using System.Collections.Generic;
using System.IO;
using ClosedXML.Excel;
using NUnit.Framework;
using OptiPaie.Services.Documents;

namespace OptiPaie.Tests
{
    /// <summary>1.64.0 — the Archive's Excel export: the saved amounts as numbers, and a total line equal to their sum.</summary>
    [TestFixture]
    public class ArchiveMonthExportTests
    {
        private static List<ArchiveExportRow> Rows() => new List<ArchiveExportRow>
        {
            new ArchiveExportRow { EmployeeName = "A", Nss = "1", Period = "11/2026", Brut = 54000.00m, CnasEmployee = 4860.00m, Irg = 6115.53m, Net = 43024.47m },
            new ArchiveExportRow { EmployeeName = "B", Nss = "2", Period = "11/2026", Brut = 31250.50m, CnasEmployee = 2812.55m, Irg = 1170.10m, Net = 27267.85m },
            new ArchiveExportRow { EmployeeName = "C", Nss = "3", Period = "11/2026", Brut = 120000.01m, CnasEmployee = 10800.00m, Irg = 22314.70m, Net = 86885.31m },
        };

        [TestCase(false)]
        [TestCase(true)]
        public void TotalLine_IsTheSumOfTheLines_ToTheCent(bool arabic)
        {
            string path = Path.Combine(Path.GetTempPath(), "archive-export-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                List<ArchiveExportRow> rows = Rows();
                ArchiveMonthExport.ToXlsx("Société", "novembre 2026", rows, arabic, path);
                using (var wb = new XLWorkbook(path))
                {
                    IXLWorksheet ws = wb.Worksheet(1);
                    Assert.That(ws.RightToLeft, Is.EqualTo(arabic));
                    for (int i = 0; i < rows.Count; i++)
                    {
                        Assert.That(ws.Cell(5 + i, 7).GetValue<decimal>(), Is.EqualTo(rows[i].Net), "the net is the saved net");
                        Assert.That(ws.Cell(5 + i, 7).DataType, Is.EqualTo(XLDataType.Number), "a number, not text");
                    }
                    int total = 5 + rows.Count;
                    Assert.That(ws.Cell(total, 4).HasFormula, Is.True, "the total is a formula");
                    Assert.That(Math.Round(ws.Cell(total, 4).GetValue<decimal>(), 2), Is.EqualTo(205250.51m));
                    Assert.That(Math.Round(ws.Cell(total, 5).GetValue<decimal>(), 2), Is.EqualTo(18472.55m));
                    Assert.That(Math.Round(ws.Cell(total, 6).GetValue<decimal>(), 2), Is.EqualTo(29600.33m));
                    Assert.That(Math.Round(ws.Cell(total, 7).GetValue<decimal>(), 2), Is.EqualTo(157177.63m));
                }
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }

        [Test]
        public void NoPayslip_GivesAZeroTotal_NotAnError()
        {
            string path = Path.Combine(Path.GetTempPath(), "archive-export-" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                ArchiveMonthExport.ToXlsx("Société", "novembre 2026", new List<ArchiveExportRow>(), false, path);
                using (var wb = new XLWorkbook(path))
                    Assert.That(wb.Worksheet(1).Cell(5, 7).GetValue<decimal>(), Is.EqualTo(0m));
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }
}
