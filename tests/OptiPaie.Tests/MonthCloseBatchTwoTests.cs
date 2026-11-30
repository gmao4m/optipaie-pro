using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Documents;
using OptiPaie.Services.Validation;
using QuestPDF.Fluent;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Batch two (1.47): the month-end papers built from the SAVED payslips — livre de paie (month and year),
    /// IRG / CNAS totals reconciled with the CNAS declaration, and the bank / CCP / cash / cheque lists —
    /// on a temporary database, through the real services. Read-only: nothing is recalculated.
    /// </summary>
    [TestFixture]
    public sealed class MonthCloseBatchTwoTests
    {
        private const int Year = 2026;

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private BatchPayrollService _batch;
        private StandingPayService _standing;
        private AttendanceService _attendance;
        private ArchiveService _archive;
        private MonthCloseService _close;
        private long _companyId;
        private readonly Dictionary<string, long> _ids = new Dictionary<string, long>();

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-batch2-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            var companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _contracts = new ContractService(_uow, AccessContext.Unrestricted);
            _attendance = new AttendanceService(_uow, AccessContext.Unrestricted);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            var payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), AccessContext.Unrestricted);
            var cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            _standing = new StandingPayService(_uow, _attendance, cal, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(_uow, AccessContext.Unrestricted), _attendance, payroll,
                _contracts, _archive, _ => true, AccessContext.Unrestricted, cal, _standing);
            var cnas = new CnasDeclarationService(companies, _employees, _archive, config, AccessContext.Unrestricted);
            _close = new MonthCloseService(_uow, cnas);

            _companyId = companies.Create(new Company
            {
                NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس للصناعة", Nif = "000916025478931",
                AddressFr = "Zone industrielle, Lot 24, Boufarik", AddressAr = "المنطقة الصناعية، القطعة 24، بوفاريك",
                CnasEmployerNumber = "0910245789", BankAccount = "00100123012345678912", Bank = "BNA Boufarik"
            }).Value;

            Hire("BANQUE", 52000m, PaymentMode.BankTransfer, "001 00123 0123456789 12");
            Hire("POSTE", 41000m, PaymentMode.BankTransfer, "00799999001234567842");
            Hire("ESPECES", 38000m, PaymentMode.Cash, null);
            Hire("CHEQUE", 45000m, PaymentMode.Cheque, null);
            Hire("SANSRIB", 40000m, PaymentMode.BankTransfer, null);
            Hire("RIBCOURT", 43000m, PaymentMode.BankTransfer, "0010012301234");

            // Primes (one with a very long Arabic label), and a guard's rest-day hours.
            long longAr;
            using (IUnitOfWork u = _uow.Create())
            {
                longAr = u.PayrollElements.Insert(new PayrollElement
                {
                    NameFr = "Indemnité de nuisance et de travail posté en zone industrielle",
                    NameAr = string.Concat(Enumerable.Repeat("منحة الأضرار والعمل بالتناوب في المنطقة الصناعية ", 6)).Trim(),
                    ElementType = ElementType.Gain, CalculationMethod = CalculationMethod.FixedAmount,
                    Periodicity = ElementPeriodicity.Monthly, IsCnasApplicable = true, IsIrgApplicable = true,
                    IsIncludedInGross = true, IsEditable = true, IsEnabled = true, IsPrintable = true, DisplayOrder = 95
                });
            }
            _standing.TryParseValue("5000", out StandingValue v5000);
            _standing.TryParseValue("10%", out StandingValue v10);
            Assert.That(_standing.Assign(longAr, _ids.Values, v5000, null, null).IsSuccess);
            long iep;
            using (IUnitOfWork u = _uow.Create()) iep = u.PayrollElements.GetAll(true).First(e => e.InternalCode == "IEP").Id;
            Assert.That(_standing.Assign(iep, _ids.Values, v10, null, null).IsSuccess);
            Assert.That(_attendance.SetDayHours(_ids["ESPECES"], new DateTime(Year, 1, 16), 8m, 0m, true).IsSuccess);

            Run(1);
            Run(2);
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private void Hire(string last, decimal salary, PaymentMode mode, string rib)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Married, PaymentMode = mode, Rib = rib,
                Nss = "019840000" + _ids.Count.ToString("000"),
                ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            long contract = _contracts.CreateDraftFromEmployee(id).Value;
            _contracts.Activate(contract);
            _ids[last] = id;
        }

        private void Run(int month)
        {
            BatchPayrollResult r = _batch.Run(_companyId, Year, month);
            Assert.That(r.Succeeded, Is.EqualTo(6), string.Join(" | ", r.Results.Select(x => x.Message)));
        }

        private List<Payslip> Saved(int? month) =>
            _archive.SearchRuns(_companyId, Year, month)
                .SelectMany(run => _employees.GetByCompany(_companyId, true).Select(e => e.Id)
                    .SelectMany(eid => _archive.GetPayslipsByEmployee(eid)).Where(p => p.RunId == run.Id))
                .Where(p => p.Status == PayslipStatus.Active)
                .GroupBy(p => p.Id).Select(g => g.First()).ToList();

        // ============================================================== 1. livre de paie

        [Test]
        public void TheMonthJournal_ReconcilesExactly_WithTheSavedPayslips()
        {
            PayrollJournal j = _close.BuildJournal(_companyId, Year, 1);
            List<Payslip> saved = Saved(1);

            Assert.That(j.Reconciled, Is.True, string.Join(" | ", j.Problems.Select(p => p.Fr)));
            Assert.That(j.Rows.Count, Is.EqualTo(6));
            Assert.That(j.Totals.Payslips, Is.EqualTo(saved.Count));
            Assert.That(j.Totals.Brut, Is.EqualTo(saved.Sum(p => p.SalaireBrut)));
            Assert.That(j.Totals.CnasEmployee, Is.EqualTo(saved.Sum(p => p.CnasEmployee)));
            Assert.That(j.Totals.CnasEmployer, Is.EqualTo(saved.Sum(p => p.CnasEmployer)));
            Assert.That(j.Totals.Irg, Is.EqualTo(saved.Sum(p => p.Irg)));
            Assert.That(j.Totals.Net, Is.EqualTo(saved.Sum(p => p.NetSalaire)));
            Assert.That(j.ElementTotals.Where(e => e.ElementType == ElementType.Gain).Sum(e => e.Amount), Is.EqualTo(j.Totals.Brut),
                "the rubrique totals add up to the brut");
            Assert.That(j.Rows.All(r => r.Lines.Count >= 3), Is.True, "every employee, every element");
            Assert.That(j.ElementTotals.Any(e => e.LabelFr.StartsWith("Jour de repos", StringComparison.Ordinal)), Is.True, "the hours appear");
        }

        [Test]
        public void TheYearJournal_SumsItsMonths()
        {
            PayrollJournal y = _close.BuildJournal(_companyId, Year, null);
            PayrollJournal jan = _close.BuildJournal(_companyId, Year, 1);
            PayrollJournal feb = _close.BuildJournal(_companyId, Year, 2);
            Assert.That(y.Reconciled, Is.True);
            Assert.That(y.MonthTotals.Select(m => m.Month), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(y.Totals.Net, Is.EqualTo(jan.Totals.Net + feb.Totals.Net));
            Assert.That(y.Totals.Irg, Is.EqualTo(jan.Totals.Irg + feb.Totals.Irg));
            Assert.That(y.Rows.Single(r => r.Name.StartsWith("BANQUE")).Payslips, Is.EqualTo(2));
        }

        [Test]
        public void APayslipThatDoesNotAddUp_IsNamed_AndThePagesAreRefused()
        {
            Payslip p = Saved(1).First(x => x.EmployeeId == _ids["POSTE"]);
            long detailId;
            using (IUnitOfWork u = _uow.Create()) detailId = u.PayrollDetails.GetByPayslip(p.Id).First().Id;
            // simulate a damaged stored line (raw SQL on the TEMP database: no service ever writes this)
            using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + Path.Combine(_dir, "test.db") + ";Version=3;"))
            {
                c.Open();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "UPDATE PayrollDetails SET Amount = '1' WHERE Id = " + detailId + ";";
                    cmd.ExecuteNonQuery();
                }
            }

            PayrollJournal j = _close.BuildJournal(_companyId, Year, 1);
            Assert.That(j.Reconciled, Is.False);
            Assert.That(j.Problems.First().Fr, Does.Contain("POSTE"));
            Assert.That(j.Problems.First().Ar, Does.Contain("POSTE"));
            Assert.Throws<InvalidOperationException>(() => new PayrollJournalDocument(j, false));
            Assert.Throws<InvalidOperationException>(() => _close.ExportJournalXlsx(j, Path.Combine(_dir, "x.xlsx"), false));
            Assert.That(_close.BuildTaxTotals(_companyId, Year, 1).Reconciled, Is.False, "the tax page is refused too");
        }

        // ============================================================== 2. IRG and CNAS

        [Test]
        public void TheTaxTotals_EqualThePayslips_AndTheCnasDeclaration()
        {
            TaxTotals t = _close.BuildTaxTotals(_companyId, Year, 1);
            List<Payslip> saved = Saved(1);
            Assert.That(t.Reconciled, Is.True, string.Join(" | ", t.Problems.Select(p => p.Fr)));
            Assert.That(t.Totals.Irg, Is.EqualTo(saved.Sum(p => p.Irg)));
            Assert.That(t.Totals.Imposable, Is.EqualTo(saved.Sum(p => p.BaseImposable)));
            Assert.That(t.DacChecked, Is.True);
            Assert.That(t.DacAssiette, Is.EqualTo(t.Totals.Cotisable));
            Assert.That(t.DacCnasEmployee, Is.EqualTo(t.Totals.CnasEmployee));
            Assert.That(t.DacCnasEmployer, Is.EqualTo(t.Totals.CnasEmployer));
            Assert.That(t.Rows.Count, Is.EqualTo(6));

            TaxTotals year = _close.BuildTaxTotals(_companyId, Year, null);
            Assert.That(year.Totals.Irg, Is.EqualTo(t.Totals.Irg + _close.BuildTaxTotals(_companyId, Year, 2).Totals.Irg));
        }

        // ============================================================== 3. payment lists

        [Test]
        public void PaymentLists_SplitBankCcpCashCheque_AndNameEveryoneLeftOut()
        {
            PaymentLists l = _close.BuildPaymentLists(_companyId, Year, 1);
            Assert.That(l.Get(PaymentChannel.Bank).Rows.Single().Name, Does.StartWith("BANQUE"));
            Assert.That(l.Get(PaymentChannel.Bank).Rows.Single().Account, Is.EqualTo("00100123012345678912"));
            Assert.That(l.Get(PaymentChannel.Ccp).Rows.Single().Name, Does.StartWith("POSTE"));
            Assert.That(l.Get(PaymentChannel.Cash).Rows.Single().Name, Does.StartWith("ESPECES"));
            Assert.That(l.Get(PaymentChannel.Cheque).Rows.Single().Name, Does.StartWith("CHEQUE"));

            Assert.That(l.Problems.Count, Is.EqualTo(2));
            Assert.That(l.Problems.Any(p => p.Fr.Contains("SANSRIB") && p.Fr.Contains("pas de RIB") && p.Ar.Contains("SANSRIB")), Is.True);
            Assert.That(l.Problems.Any(p => p.Fr.Contains("RIBCOURT") && p.Fr.Contains("13 chiffres")), Is.True);

            decimal lists = l.Lists.Values.Sum(x => x.Total);
            Assert.That(lists + l.UnassignedNet, Is.EqualTo(l.PayslipsNet), "nobody is dropped: lists + named = every net");
            Assert.That(l.PayslipsNet, Is.EqualTo(Saved(1).Sum(p => p.NetSalaire)));
        }

        [Test]
        public void Exports_KeepTheRibAsText_AndTheCsvIsPlain()
        {
            PaymentLists l = _close.BuildPaymentLists(_companyId, Year, 1);
            string csv = Path.Combine(_dir, "virement.csv");
            _close.ExportPaymentsCsv(l, PaymentChannel.Bank, csv);
            string[] lines = File.ReadAllLines(csv);
            Assert.That(lines[0], Is.EqualTo("N°;Nom et prénom;RIB;Montant"));
            Assert.That(lines[1], Does.Contain(";00100123012345678912;"));

            string xlsx = Path.Combine(_dir, "virement.xlsx");
            _close.ExportPaymentsXlsx(l, PaymentChannel.Bank, xlsx, false);
            using (var wb = new ClosedXML.Excel.XLWorkbook(xlsx))
            {
                Assert.That(wb.Worksheet(1).Cell(6, 4).GetString(), Is.EqualTo("00100123012345678912"), "leading zeros kept");
            }

            _close.ExportJournalXlsx(_close.BuildJournal(_companyId, Year, 1), Path.Combine(_dir, "livre.xlsx"), true);
            _close.ExportJournalXlsx(_close.BuildJournal(_companyId, Year, null), Path.Combine(_dir, "livre-annee.xlsx"), false);
            _close.ExportTaxXlsx(_close.BuildTaxTotals(_companyId, Year, 1), Path.Combine(_dir, "irg.xlsx"), true);
            Assert.That(File.Exists(Path.Combine(_dir, "livre.xlsx")), Is.True);
        }

        // ============================================================== documents, French and Arabic

        [TestCase(false)]
        [TestCase(true)]
        public void EveryDocument_Renders_InBothLanguages_EvenWithAVeryLongArabicLabel(bool arabic)
        {
            var docs = new List<QuestPDF.Infrastructure.IDocument>
            {
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, 1), arabic),
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, null), arabic),
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, 1), arabic),
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, null), arabic)
            };
            PaymentLists l = _close.BuildPaymentLists(_companyId, Year, 1);
            foreach (PaymentChannel c in new[] { PaymentChannel.Bank, PaymentChannel.Ccp, PaymentChannel.Cash, PaymentChannel.Cheque })
                docs.Add(new PaymentListDocument(l, c, arabic));

            foreach (QuestPDF.Infrastructure.IDocument d in docs)
            {
                byte[] pdf = d.GeneratePdf();
                Assert.That(pdf.Length, Is.GreaterThan(1000), d.GetType().Name);
            }
        }

        /// <summary>[Explicit] proof generator: every month-end document, French and Arabic, as PDF in docs/batch2/.</summary>
        [Test, Explicit]
        public void Render_Every_Document_To_Docs()
        {
            var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "OptiPaie.sln"))) d = d.Parent;
            string outDir = Path.Combine(d.FullName, "docs", "batch2", "pdf");
            Directory.CreateDirectory(outDir);
            PaymentLists l = _close.BuildPaymentLists(_companyId, Year, 1);
            foreach (bool ar in new[] { false, true })
            {
                string lang = ar ? "ar" : "fr";
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, 1), ar).GeneratePdf(Path.Combine(outDir, "livre-de-paie-mois-" + lang + ".pdf"));
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, null), ar).GeneratePdf(Path.Combine(outDir, "livre-de-paie-annee-" + lang + ".pdf"));
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, 1), ar).GeneratePdf(Path.Combine(outDir, "irg-cnas-mois-" + lang + ".pdf"));
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, null), ar).GeneratePdf(Path.Combine(outDir, "irg-cnas-annee-" + lang + ".pdf"));
                new PaymentListDocument(l, PaymentChannel.Bank, ar).GeneratePdf(Path.Combine(outDir, "virement-banque-" + lang + ".pdf"));
                new PaymentListDocument(l, PaymentChannel.Ccp, ar).GeneratePdf(Path.Combine(outDir, "virement-ccp-" + lang + ".pdf"));
                new PaymentListDocument(l, PaymentChannel.Cash, ar).GeneratePdf(Path.Combine(outDir, "especes-" + lang + ".pdf"));
                new PaymentListDocument(l, PaymentChannel.Cheque, ar).GeneratePdf(Path.Combine(outDir, "cheque-" + lang + ".pdf"));
            }
            TestContext.Out.WriteLine(outDir);
        }

        [Test]
        public void ClosedMonths_ListOnlyMonthsWithPayslips_MostRecentFirst()
        {
            Assert.That(_close.GetClosedMonths(_companyId), Is.EqualTo(new[] { (Year, 2), (Year, 1) }));
        }
    }
}
