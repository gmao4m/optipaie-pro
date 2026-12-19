using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Services.ImportExport;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.57.0 Part 3 — the USB / file route. ZKTeco exports are read with no mapping; any other table goes
    /// through the employee-import mapping; a file not fully understood imports NOTHING and says what.
    /// The sample files follow the real export layouts (attlog .dat, GLOG/AGL .TXT, CSV, Excel).
    /// </summary>
    [TestFixture]
    public class ClockFilesTests
    {
        private string _dir;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-clockfiles-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch (Exception) { }
        }

        private string Write(string name, string content, Encoding enc = null)
        {
            string p = Path.Combine(_dir, name);
            File.WriteAllText(p, content, enc ?? new UTF8Encoding(false));
            return p;
        }

        private static ImportTable ReadTable(string path) => EmployeeImportExportService.ReadFile(path, keepTime: true);

        [Test]
        public void ZkAttlog_IsReadWithNoMapping()
        {
            string p = Write("CKUH204560123_attlog.dat",
                "        1\t2026-11-02 07:58:12\t1\t0\t1\t0\r\n" +
                "        1\t2026-11-02 17:03:40\t1\t1\t1\t0\r\n" +
                "       12\t2026-11-02 08:21:05\t1\t0\t1\t0\r\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Kind, Is.EqualTo(ClockFiles.Kind.ZkAttlog));
            Assert.That(r.NeedsMapping, Is.False);
            Assert.That(r.NotUnderstood, Is.Empty);
            Assert.That(r.Reading.Punches.Count, Is.EqualTo(3));
            Assert.That(r.Reading.Punches[1].Time, Is.EqualTo(new DateTime(2026, 11, 2, 17, 3, 40)));
            Assert.That(r.Reading.Punches[2].UserNumber, Is.EqualTo("12"));
            Assert.That(r.Reading.SourceKey, Is.EqualTo("sn:CKUH204560123"), "the device serial in the file name: the SAME door as the network route (links are shared)");
        }

        [Test]
        public void ZkGlog_WithItsHeader_IsReadWithNoMapping_AndGivesNames()
        {
            string p = Write("GLG_001.TXT",
                "No\tMchn\tEnNo\t\tName\t\tMode\tIOMd\tDateTime\t\r\n" +
                "000001\t1\t000000101\t\tBENALI MOHAMED\t\t1\t0\t2026/11/02  07:59:01\r\n" +
                "000002\t1\t000000101\t\tBENALI MOHAMED\t\t1\t1\t2026/11/02  17:00:30\r\n" +
                "000003\t1\t000000102\t\tKARIM BENALI\t\t1\t0\t2026/11/02  08:15:00\r\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Kind, Is.EqualTo(ClockFiles.Kind.ZkGlog));
            Assert.That(r.NotUnderstood, Is.Empty, string.Join("\n", r.NotUnderstood));
            Assert.That(r.Reading.Punches.Count, Is.EqualTo(3));
            Assert.That(r.Reading.Users.Single(u => u.Number == "000000102").Name, Is.EqualTo("KARIM BENALI"));
        }

        [Test]
        public void AnyOtherCsv_GoesThroughTheMapping_AutoRecognised_ThenRemembered()
        {
            string p = Write("export-pointeuse.csv",
                "Matricule;Nom;Date;Heure\r\n" +
                "101;BENALI MOHAMED;02/11/2026;07:58\r\n" +
                "101;BENALI MOHAMED;02/11/2026;17:01\r\n" +
                "102;KARIM BENALI;02/11/2026;08:30\r\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Kind, Is.EqualTo(ClockFiles.Kind.Table), string.Join(" | ", r.NotUnderstood));
            Assert.That(r.NeedsMapping, Is.True, "nothing is read before the user confirms the columns");
            Assert.That(r.Reading.Punches, Is.Empty);
            Assert.That(r.Mapping[ClockFiles.Field.User], Is.EqualTo(0));
            Assert.That(r.Mapping[ClockFiles.Field.Name], Is.EqualTo(1));
            Assert.That(r.Mapping[ClockFiles.Field.Date], Is.EqualTo(2));
            Assert.That(r.Mapping[ClockFiles.Field.Time], Is.EqualTo(3));

            ClockFiles.ApplyMapping(r, r.Mapping);
            Assert.That(r.NotUnderstood, Is.Empty, string.Join("\n", r.NotUnderstood));
            Assert.That(r.Reading.Punches.Count, Is.EqualTo(3));
            Assert.That(r.Reading.Punches[0].Time, Is.EqualTo(new DateTime(2026, 11, 2, 7, 58, 0)), "day first (Algerian order)");
            Assert.That(r.Reading.Users.Count, Is.EqualTo(2));

            // A file with strange headers: the remembered mapping of last time is applied.
            string q = Write("autre.csv", "Col A;Col B;Col C\r\n101;BENALI;2026-11-03 08:00:00\r\n");
            var remembered = new Dictionary<string, string> { { ClockFiles.Field.User, "Col A" }, { ClockFiles.Field.DateTime, "Col C" } };
            ClockFiles.Result r2 = ClockFiles.Read(q, ReadTable, remembered);
            Assert.That(r2.Mapping[ClockFiles.Field.User], Is.EqualTo(0));
            Assert.That(r2.Mapping[ClockFiles.Field.DateTime], Is.EqualTo(2));
        }

        [Test]
        public void AShortMonthFirstExport_WhereEveryDayIsUpTo12_IsNotPutInTheWrongMonths()
        {
            // Audit 2026-12-09: an English-language export (month first) of the 1st-12th of November was read day
            // first: the 1st of November became the 11th of January, and every real day became an absence.
            var sb = new StringBuilder("ID,Name,Date,Time\r\n");
            for (int d = 1; d <= 12; d++)
            {
                sb.Append("13,BENALI KARIM,11/" + d.ToString("00") + "/2026,07:55\r\n");
                sb.Append("13,BENALI KARIM,11/" + d.ToString("00") + "/2026,17:04\r\n");
            }
            ClockFiles.Result us = ClockFiles.Read(Write("us-export.csv", sb.ToString()), ReadTable);
            ClockFiles.ApplyMapping(us, us.Mapping);
            Assert.That(us.NotUnderstood, Is.Empty, string.Join("\n", us.NotUnderstood));
            Assert.That(us.Reading.Punches.Select(x => x.Time.Date).Distinct().ToList(),
                Is.EqualTo(Enumerable.Range(1, 12).Select(d => new DateTime(2026, 11, d)).ToList()), "the 1st to the 12th of November");

            // The same days written day first stay day first.
            var sb2 = new StringBuilder("ID,Name,Date,Time\r\n");
            for (int d = 1; d <= 12; d++) sb2.Append("13,BENALI KARIM," + d.ToString("00") + "/11/2026,07:55\r\n");
            ClockFiles.Result dz = ClockFiles.Read(Write("dz-export.csv", sb2.ToString()), ReadTable);
            ClockFiles.ApplyMapping(dz, dz.Mapping);
            Assert.That(dz.Reading.Punches.Select(x => x.Time.Date).Distinct().Count(), Is.EqualTo(12));
            Assert.That(dz.Reading.Punches.All(x => x.Time.Month == 11), Is.True);
            Assert.That(us.Reading.Notice, Is.Null.Or.Empty, "the file itself settles it: nothing to ask");
            Assert.That(dz.Reading.Notice, Is.Null.Or.Empty);
        }

        [Test]
        public void AFileOfOneDay_ThatReadsTwoWays_SaysWhichDayWasRead()
        {
            // 1.64.4: one single day such as 03/12 can be the 3rd of December or the 12th of March. The nearest to
            // today is taken and SAID in full letters with the preview, before anything is saved.
            DateTime day = DateTime.Today.AddDays(-1);
            while (day.Day > 12 || day.Day == day.Month) day = day.AddDays(-1);
            string csv = "ID,Name,Date,Time\r\n13,BENALI KARIM," + day.ToString("dd'/'MM'/'yyyy") + ",07:55\r\n13,BENALI KARIM," + day.ToString("dd'/'MM'/'yyyy") + ",17:04\r\n";
            ClockFiles.Result r = ClockFiles.Read(Write("one-day.csv", csv), ReadTable);
            ClockFiles.ApplyMapping(r, r.Mapping);
            Assert.That(r.NotUnderstood, Is.Empty);
            DateTime read = r.Reading.Punches[0].Time.Date;
            Assert.That(r.Reading.Notice, Does.Contain(read.ToString("d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))));
        }

        [Test]
        public void ATextTable_WithAHeader_GoesThroughTheMapping()
        {
            string p = Write("pointages.txt", "AC-No.\tName\tTime\r\n101\tBENALI MOHAMED\t2026-11-02 07:58:00\r\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Kind, Is.EqualTo(ClockFiles.Kind.Table));
            Assert.That(r.Mapping[ClockFiles.Field.User], Is.EqualTo(0));
        }

        [Test]
        public void AnEncryptedExport_IsRefused_WithTheReason()
        {
            string p = Path.Combine(_dir, "1_attlog.dat");
            var rnd = new Random(4);
            var bytes = new byte[2048];
            rnd.NextBytes(bytes);
            File.WriteAllBytes(p, bytes);
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Reading.Punches, Is.Empty);
            Assert.That(r.NotUnderstood.Single(), Does.Contain("chiffré").And.Contain("مشفّر"));
        }

        [Test]
        public void ABrokenLine_ImportsNothing_AndSaysWhichLine()
        {
            string p = Write("X_attlog.dat",
                "1\t2026-11-02 07:58:12\t1\t0\t1\t0\n" +
                "1\t2026-11-02 17:03:40\t1\t1\t1\t0\n" +
                "1\t2026-13-45 99:99:99\t1\t1\t1\t0\n" +
                "2\t2026-11-02 08:00:00\t1\t0\t1\t0\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Reading.Punches, Is.Empty, "all or nothing");
            Assert.That(r.Reading.Problem, Does.Contain("Ligne 3").And.Contain("السطر 3"));
        }

        [Test]
        public void MixedDayMonthOrders_ImportNothing()
        {
            string p = Write("mix.csv", "Id;DateTime\r\n1;25/11/2026 08:00\r\n1;11/25/2026 17:00\r\n");
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            ClockFiles.ApplyMapping(r, r.Mapping);
            Assert.That(r.Reading.Punches, Is.Empty);
            Assert.That(r.NotUnderstood.First(), Does.Contain("jour/mois"));
        }

        [Test]
        public void AnEmptyFile_AndAMissingColumn_SayExactlyWhat()
        {
            ClockFiles.Result e = ClockFiles.Read(Write("vide.txt", "\r\n  \r\n"), ReadTable);
            Assert.That(e.NotUnderstood.Single(), Does.Contain("vide"));

            ClockFiles.Result r = ClockFiles.Read(Write("t.csv", "Nom;Remarque\r\nBENALI;x\r\n"), ReadTable);
            ClockFiles.ApplyMapping(r, r.Mapping);
            Assert.That(r.NotUnderstood.Count, Is.EqualTo(2));
            Assert.That(r.Reading.Punches, Is.Empty);
        }

        [Test]
        public void AnExcelWorkbook_IsReadThroughTheSameMapping()
        {
            string p = Path.Combine(_dir, "pointages.xlsx");
            using (var wb = new ClosedXML.Excel.XLWorkbook())
            {
                var ws = wb.AddWorksheet("Feuil1");
                ws.Cell(1, 1).Value = "No";
                ws.Cell(1, 2).Value = "Nom";
                ws.Cell(1, 3).Value = "Date/Heure";
                ws.Cell(2, 1).Value = 101;
                ws.Cell(2, 2).Value = "BENALI MOHAMED";
                ws.Cell(2, 3).Value = new DateTime(2026, 11, 2, 7, 58, 0);
                wb.SaveAs(p);
            }
            ClockFiles.Result r = ClockFiles.Read(p, ReadTable);
            Assert.That(r.Kind, Is.EqualTo(ClockFiles.Kind.Table));
            Assert.That(r.Mapping.ContainsKey(ClockFiles.Field.DateTime), Is.True);
            ClockFiles.ApplyMapping(r, r.Mapping);
            Assert.That(r.NotUnderstood, Is.Empty, string.Join("\n", r.NotUnderstood));
            Assert.That(r.Reading.Punches.Single().Time, Is.EqualTo(new DateTime(2026, 11, 2, 7, 58, 0)));
        }
    }
}
