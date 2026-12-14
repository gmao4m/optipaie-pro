using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Payroll;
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
    /// 1.64.0 — the month close with UNPAID ABSENCES. From 1.52 to 1.63 the « Absence non rémunérée » line
    /// (a deduction already inside the gross) was counted a second time by the month-close check, so every
    /// month with one absent day was refused: « Les totaux ne correspondent pas aux bulletins ». The pay was
    /// right; the check was wrong. This guards it for good: several employees, several unpaid days, the month
    /// closes, every paper prints in French and Arabic, and every printed total equals the payslips to the dinar.
    /// </summary>
    [TestFixture]
    public sealed class MonthCloseAbsenceTests
    {
        private const int Year = 2026;
        private const int Month = 3;

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ArchiveService _archive;
        private MonthCloseService _close;
        private long _companyId;
        private readonly Dictionary<string, long> _ids = new Dictionary<string, long>();

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-close-absence-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            var companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            var contracts = new ContractService(_uow, AccessContext.Unrestricted);
            var attendance = new AttendanceService(_uow, AccessContext.Unrestricted);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            var payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), AccessContext.Unrestricted);
            var cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            var standing = new StandingPayService(_uow, attendance, cal, AccessContext.Unrestricted);
            var batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(_uow, AccessContext.Unrestricted), attendance, payroll,
                contracts, _archive, _ => true, AccessContext.Unrestricted, cal, standing);
            var cnas = new CnasDeclarationService(companies, _employees, _archive, config, AccessContext.Unrestricted);
            _close = new MonthCloseService(_uow, cnas);

            _companyId = companies.Create(new Company
            {
                NameFr = "SARL Absences Test", NameAr = "شركة اختبار الغياب", Nif = "000916025478932",
                AddressFr = "Rue des Frères, Blida", AddressAr = "شارع الإخوة، البليدة",
                CnasEmployerNumber = "0910245790", BankAccount = "00100123012345678913", Bank = "BNA Blida"
            }).Value;

            Hire("AMRANI", 110000m, contracts, PaymentMode.BankTransfer, "00100123012345678914");
            Hire("HADDAD", 52000m, contracts, PaymentMode.BankTransfer, "00799999001234567843");
            Hire("BENALI", 38000m, contracts, PaymentMode.Cash, null);
            Hire("SAIDI", 45000m, contracts, PaymentMode.Cheque, null);
            Hire("PRESENT", 60000m, contracts, PaymentMode.BankTransfer, "00100123012345678915");

            // Several unpaid absences: 1 day, 3 days, 2 days, 5 days; PRESENT has none.
            Absent(attendance, "AMRANI", 9);
            Absent(attendance, "HADDAD", 10, 11, 12);
            Absent(attendance, "BENALI", 16, 17);
            Absent(attendance, "SAIDI", 23, 24, 25, 26, 29);

            BatchPayrollResult r = batch.Run(_companyId, Year, Month);
            Assert.That(r.Succeeded, Is.EqualTo(5), string.Join(" | ", r.Results.Select(x => x.Message)));
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private void Hire(string last, decimal salary, ContractService contracts, PaymentMode mode, string rib)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Married, PaymentMode = mode, Rib = rib,
                Nss = "019850000" + _ids.Count.ToString("000"),
                ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            long contract = contracts.CreateDraftFromEmployee(id).Value;
            contracts.Activate(contract);
            _ids[last] = id;
        }

        private void Absent(AttendanceService attendance, string who, params int[] days)
        {
            foreach (int d in days)
                Assert.That(attendance.SetDayStatus(_ids[who], new DateTime(Year, Month, d), AttendanceStatus.Absent).IsSuccess, who + " " + d);
        }

        private List<(Payslip Slip, List<PayrollDetail> Lines)> Saved()
        {
            var list = new List<(Payslip, List<PayrollDetail>)>();
            var runs = new HashSet<long>(_archive.SearchRuns(_companyId, Year, Month).Select(x => x.Id));
            using (IUnitOfWork u = _uow.Create())
            {
                foreach (long id in _ids.Values)
                    foreach (Payslip p in _archive.GetPayslipsByEmployee(id).Where(p => p.Status == PayslipStatus.Active && runs.Contains(p.RunId)))
                        list.Add((p, u.PayrollDetails.GetByPayslip(p.Id).ToList()));
            }
            return list;
        }

        [Test]
        public void TheMonthHasRealAbsenceLines_OnFourPayslips()
        {
            List<(Payslip Slip, List<PayrollDetail> Lines)> saved = Saved();
            Assert.That(saved.Count, Is.EqualTo(5));
            int withAbsence = saved.Count(s => s.Lines.Any(l => AbsenceLine.Is(l.ElementId, l.LabelFr, l.ElementType) && l.Amount > 0m));
            Assert.That(withAbsence, Is.EqualTo(4), "the set-up must really produce unpaid-absence lines");
        }

        [Test]
        public void AMonthWithUnpaidAbsences_Closes_AndEveryTotalEqualsThePayslips_ToTheDinar()
        {
            List<(Payslip Slip, List<PayrollDetail> Lines)> saved = Saved();
            PayrollJournal j = _close.BuildJournal(_companyId, Year, Month);
            Assert.That(j.Reconciled, Is.True, "refused: " + string.Join(" | ", j.Problems.Select(p => p.Fr)));

            Assert.That(j.Totals.Payslips, Is.EqualTo(5));
            Assert.That(j.Totals.Brut, Is.EqualTo(saved.Sum(s => s.Slip.SalaireBrut)));
            Assert.That(j.Totals.Cotisable, Is.EqualTo(saved.Sum(s => s.Slip.BaseCotisable)));
            Assert.That(j.Totals.CnasEmployee, Is.EqualTo(saved.Sum(s => s.Slip.CnasEmployee)));
            Assert.That(j.Totals.CnasEmployer, Is.EqualTo(saved.Sum(s => s.Slip.CnasEmployer)));
            Assert.That(j.Totals.Imposable, Is.EqualTo(saved.Sum(s => s.Slip.BaseImposable)));
            Assert.That(j.Totals.Irg, Is.EqualTo(saved.Sum(s => s.Slip.Irg)));
            Assert.That(j.Totals.Net, Is.EqualTo(saved.Sum(s => s.Slip.NetSalaire)));

            // Each printed row adds up the way the payslip does: brut − CNAS − IRG − other deductions = net,
            // and the absence is NOT among the "other deductions" (it is already out of the gross).
            foreach (JournalRow row in j.Rows)
            {
                Assert.That(row.Brut - row.CnasEmployee - row.Irg - row.OtherDeductions, Is.EqualTo(row.Net), row.Name);
                (Payslip slip, List<PayrollDetail> lines) = saved.Single(s => s.Slip.EmployeeId == row.EmployeeId);
                decimal otherDeductions = lines.Where(l => l.ElementType == ElementType.Deduction && !AbsenceLine.Is(l.ElementId, l.LabelFr, l.ElementType)).Sum(l => l.Amount);
                Assert.That(row.OtherDeductions, Is.EqualTo(otherDeductions), row.Name);
            }

            TaxTotals t = _close.BuildTaxTotals(_companyId, Year, Month);
            Assert.That(t.Reconciled, Is.True, "refused: " + string.Join(" | ", t.Problems.Select(p => p.Fr)));
            Assert.That(t.Totals.Brut, Is.EqualTo(saved.Sum(s => s.Slip.SalaireBrut)));
            Assert.That(t.Totals.Irg, Is.EqualTo(saved.Sum(s => s.Slip.Irg)));
            Assert.That(t.Totals.CnasEmployee, Is.EqualTo(saved.Sum(s => s.Slip.CnasEmployee)));
            Assert.That(t.Totals.CnasEmployer, Is.EqualTo(saved.Sum(s => s.Slip.CnasEmployer)));

            PaymentLists pay = _close.BuildPaymentLists(_companyId, Year, Month);
            Assert.That(pay.Problems, Is.Empty, string.Join(" | ", pay.Problems.Select(p => p.Fr)));
            Assert.That(pay.Lists.Values.Sum(l => l.Total) + pay.UnassignedNet, Is.EqualTo(saved.Sum(s => s.Slip.NetSalaire)));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EveryMonthEndPaper_Prints_WithAbsences(bool arabic)
        {
            var docs = new List<QuestPDF.Infrastructure.IDocument>
            {
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, Month), arabic),
                new PayrollJournalDocument(_close.BuildJournal(_companyId, Year, null), arabic),
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, Month), arabic),
                new TaxTotalsDocument(_close.BuildTaxTotals(_companyId, Year, null), arabic)
            };
            PaymentLists l = _close.BuildPaymentLists(_companyId, Year, Month);
            foreach (PaymentChannel c in new[] { PaymentChannel.Bank, PaymentChannel.Ccp, PaymentChannel.Cash, PaymentChannel.Cheque })
                docs.Add(new PaymentListDocument(l, c, arabic));
            foreach (QuestPDF.Infrastructure.IDocument d in docs)
                Assert.That(d.GeneratePdf().Length, Is.GreaterThan(1000), d.GetType().Name);

            Assert.DoesNotThrow(() => _close.ExportJournalXlsx(_close.BuildJournal(_companyId, Year, Month), Path.Combine(_dir, "livre-" + arabic + ".xlsx"), arabic));
            Assert.DoesNotThrow(() => _close.ExportTaxXlsx(_close.BuildTaxTotals(_companyId, Year, Month), Path.Combine(_dir, "irg-" + arabic + ".xlsx"), arabic));
        }

        [Test]
        public void APayslipThatReallyDoesNotAddUp_IsStillRefused()
        {
            // The fix must not blind the check: change one absent employee's stored net by 1 DA.
            Payslip haddad = Saved().Single(s => s.Slip.EmployeeId == _ids["HADDAD"]).Slip;
            // raw SQL on the TEMP database: no service ever writes this
            using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + Path.Combine(_dir, "test.db") + ";Version=3;"))
            {
                c.Open();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "UPDATE Payslips SET NetSalaire = '" + (haddad.NetSalaire + 1m).ToString(System.Globalization.CultureInfo.InvariantCulture) + "' WHERE Id = " + haddad.Id + ";";
                    cmd.ExecuteNonQuery();
                }
            }
            PayrollJournal j = _close.BuildJournal(_companyId, Year, Month);
            Assert.That(j.Reconciled, Is.False);
            Assert.That(j.Problems.Any(p => p.Fr.Contains("HADDAD")), Is.True, string.Join(" | ", j.Problems.Select(p => p.Fr)));
        }
    }
}
