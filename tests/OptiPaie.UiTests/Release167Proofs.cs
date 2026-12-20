using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.67.0 ([Explicit]): on a COPY of a company database that pays from the 15th to the 14th, the whole
    /// company is paid over the passage and the first full periods; the figures go to PROOF_OUT\switch.txt and
    /// the papers (payslip, attendance sheet FR/AR, end-of-service paper) to PROOF_OUT as pictures.
    ///   PROOF_DB  = the company database to copy (never the live folder)
    ///   PROOF_OUT = where the results go
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release167Proofs
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static string N(decimal v) => v.ToString("N2", Fr).Replace('\u202f', ' ').Replace('\u00a0', ' ');

        [Test]
        public void The_switch_and_the_papers()
        {
            string db = Environment.GetEnvironmentVariable("PROOF_DB"), outDir = Environment.GetEnvironmentVariable("PROOF_OUT");
            Assert.That(db, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            Assert.That(outDir, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            Directory.CreateDirectory(outDir);
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-proof167-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(db, Path.Combine(dir, "optipaie.db"));

            if (System.Windows.Application.Current == null) { var app = new App(); typeof(App).GetMethod("InitializeComponent")?.Invoke(app, null); }
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
            try { s.Trial.StartTrial(); } catch { }
            OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage("fr");
            long cid = s.Companies.GetAll().First().Id;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services").SetValue(null, s);
            var log = new List<string>();
            void Say(string t) { log.Add(t); File.WriteAllLines(Path.Combine(outDir, "switch.txt"), log); }

            // One employee with two absences, one evening of overtime and an advance inside the January period.
            Employee who = s.Employees.GetByCompany(cid, true).First(e => e.LastNameFr == "AMRANI");
            PayWindow jan = s.PayPeriods.GetWindow(cid, 2027, 1);
            Assert.That(jan.IsCalendarMonth, Is.False);
            foreach (var d in new[] { new DateTime(2026, 12, 16), new DateTime(2026, 12, 17) })
                Assert.That(s.Attendance.SetDayStatus(who.Id, d, AttendanceStatus.Absent).IsSuccess);
            Assert.That(s.Attendance.SetDayHours(who.Id, new DateTime(2026, 12, 15), 4m, 0m, false).IsSuccess);
            Assert.That(s.Loans.Save(new Loan { EmployeeId = who.Id, Type = LoanType.Advance, Principal = 5000m, MonthlyInstallment = 5000m, StartYear = 2027, StartMonth = 1 }).IsSuccess);

            var months = new[] { (2026, 11), (2026, 12), (2027, 1) };
            DateTime? last = null;
            var fiche = new FicheService();
            foreach ((int y, int m) in months)
            {
                PayWindow w = s.PayPeriods.GetWindow(cid, y, m);
                if (last != null) Assert.That(w.From, Is.EqualTo(last.Value.AddDays(1)), "no day twice, none lost");
                last = w.To;
                if (m != 11)
                {
                    BatchPayrollResult r = s.Batch.Run(cid, y, m);
                    foreach (BatchEmployeeResult x in r.Results.Where(x => x.Outcome != BatchOutcome.Succeeded)) Say("   pas payé : " + x.EmployeeName + " — " + x.Message.Replace("\n", " "));
                    Assert.That(r.Failed, Is.Zero);
                }
                PayrollJournal j = s.MonthClose.BuildJournal(cid, y, m);
                TaxTotals t = s.MonthClose.BuildTaxTotals(cid, y, m);
                Assert.That(t, Is.Not.Null);
                Say($"déclaré en {m:00}/{y} : période {w.From:dd/MM/yyyy} – {w.To:dd/MM/yyyy} = {w.Days} jours ; bulletins {j.Rows.Count} ; brut {N(j.Totals.Brut)} ; CNAS {N(j.Totals.CnasEmployee)} ; IRG {N(j.Totals.Irg)} ; net {N(j.Totals.Net)} ; livre de paie : {(j.Problems.Count == 0 ? "tombe juste" : j.Problems.Count + " écart(s)")}");
                JournalRow mine = j.Rows.First(x => x.EmployeeId == who.Id);
                Say($"   {mine.Name} : jours {mine.WorkedDays:0.##}/{mine.WorkableDays:0.##} ; brut {N(mine.Brut)} ; CNAS {N(mine.CnasEmployee)} ; IRG {N(mine.Irg)} ; autres retenues {N(mine.OtherDeductions)} ; net {N(mine.Net)}");
                foreach (JournalLine l in mine.Lines) Say("      " + l.LabelFr + " : " + N(l.Amount));
                if (m != 11) Assert.That(j.Problems, Is.Empty);
                if (m == 1)
                    Document.Create(new FichePaieDocument(fiche.FromPayslip(s.CompanyContext.Active, who, s.Archive.GetPayslip(mine.PayslipId), false, y, m, null)).Compose)
                        .GenerateImages(i => Path.Combine(outDir, "bulletin-janvier-" + i + ".png"));
            }

            // The end of a real employee's contract, with his end-of-service paper.
            ContractSummary active = s.Contracts.GetByCompany(cid).First(c => c.Status == ContractStatus.Active && s.Loans.GetOutstanding(c.EmployeeId) > 0m);
            Assert.That(s.Contracts.Terminate(active.ContractId, new DateTime(2027, 1, 14), "Démission", 30).IsSuccess);
            Employee left = s.Employees.Get(active.EmployeeId);
            Assert.That(left.ExitDate?.Date, Is.EqualTo((DateTime?)new DateTime(2027, 1, 14)));
            decimal owed = s.Loans.GetOutstanding(left.Id);
            FinalSettlement f = s.Leave.ComputeFinalSettlement(left.Id, left.ExitDate.Value);
            ExitLoanSettlement loans = s.Loans.SettleForExit(left.Id, left.ExitDate.Value, f.Amount);
            var paper = new LeaveSettlementDocument(f, s.CompanyContext.Active.NameFr, loans, false, ExitSettlementPrinter.NoticeOfExit(s, left.Id));
            Document.Create(paper.Compose).GenerateImages(i => Path.Combine(outDir, "solde-" + i + ".png"));
            Say($"fin de contrat de {left.LastNameFr} {left.FirstNameFr} : départ {left.ExitDate:dd/MM/yyyy} ; congés {N(f.Amount)} ; devait {N(owed)} ; doit encore {N(s.Loans.GetOutstanding(left.Id))}");
            LoanLedgerCheck check = s.Loans.CheckCompany(cid);
            Say("prêts et avances : " + string.Join(" ; ", typeof(LoanLedgerCheck).GetProperties().Select(p => p.Name + "=" + p.GetValue(check, null))));

            foreach (string lang in new[] { "fr", "ar" })
            {
                s.Localization.SetLanguage(lang);
                var reports = new AttendanceReportsViewModel(s, 2027, 1);
                Document.Create(new AttendanceSheetDocument(reports.BuildSheetModel(), lang == "ar").Compose)
                    .GenerateImages(i => Path.Combine(outDir, "feuille-" + lang + "-" + i + ".png"));
            }

            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
