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
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Batch three (1.48) — the leave section calculates and pays: the balance computed from the hire
    /// date (art. 44 first month), reliquat carried, opening balances in one pass, southern days, the
    /// screen and the report on ONE number, leave lines frozen with the payslip (paid / unpaid / CNAS),
    /// recovery days never paid twice, and the printing fixes (advance label, DAS employer number,
    /// salary attestation with real pay).
    /// </summary>
    [TestFixture]
    public sealed class LeaveBatchThreeTests
    {
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private CompanyService _companies;
        private EmployeeService _employees;
        private ContractService _contracts;
        private AttendanceService _attendance;
        private PayrollService _payroll;
        private ArchiveService _archive;
        private WorkCalendarService _cal;
        private StandingPayService _standing;
        private BatchPayrollService _batch;
        private LeaveService _leave;
        private LoanService _loans;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-batch3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            _companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _contracts = new ContractService(_uow, AccessContext.Unrestricted);
            _attendance = new AttendanceService(_uow, AccessContext.Unrestricted);
            _archive = new ArchiveService(_uow);
            _payroll = new PayrollService(_uow, new ConfigurationService(_uow), new PayrollCalculationEngine(), AccessContext.Unrestricted);
            _cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            _standing = new StandingPayService(_uow, _attendance, _cal, AccessContext.Unrestricted);
            _loans = new LoanService(_uow, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                _loans, _attendance, _payroll, _contracts, _archive, _ => true, AccessContext.Unrestricted, _cal, _standing);
            _leave = new LeaveService(_uow, AccessContext.Unrestricted);

            _companyId = _companies.Create(new Company { NameFr = "SARL Congés Trois", Nif = "000000000000000", CnasEmployerNumber = "091-024-5789" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ------------------------------------------------------------------ helpers

        private long AddEmployee(string last, decimal salary, DateTime hire, long? companyId = null)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = companyId ?? _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = hire, BaseSalary = salary, IsActive = true
            }).Value;
            long contractId = _contracts.CreateDraftFromEmployee(id).Value;
            _contracts.Activate(contractId);
            return id;
        }

        private long TypeId(string code, long? companyId = null) =>
            _leave.GetTypes(companyId ?? _companyId).First(t => t.Code == code).Id;

        private LeaveType BaseOf(string code) => _leave.GetTypes(_companyId).First(t => t.Code == code).BaseType;

        private long Approved(long employeeId, string code, DateTime from, DateTime to)
        {
            Result<long> saved = _leave.Save(new LeaveRequest
            {
                EmployeeId = employeeId, Type = BaseOf(code), LeaveTypeId = TypeId(code), StartDate = from, EndDate = to, Reason = "Test"
            });
            Assert.That(saved.IsSuccess, saved.IsSuccess ? string.Empty : saved.Error);
            Result ok = _leave.Approve(saved.Value, null);
            Assert.That(ok.IsSuccess, ok.IsSuccess ? string.Empty : ok.Error);
            return saved.Value;
        }

        private Payslip Run(long employeeId, int year, int month)
        {
            BatchPayrollResult run = _batch.Run(_companyId, year, month);
            BatchEmployeeResult r = run.Results.Single(x => x.EmployeeId == employeeId);
            Assert.That(r.Outcome, Is.EqualTo(BatchOutcome.Succeeded), r.Message);
            return _archive.GetPayslip(r.PayslipId);
        }

        private static decimal BaseLine(Payslip p) =>
            p.Details.Single(d => d.ElementId == null && d.DisplayOrder == 0 && d.ElementType == ElementType.Gain).Amount;

        // ================================================================ A1 — computed from the hire date

        [Test]
        public void Proof1_HiredOn15March_EarnsTwentyTwoAndAHalfDays_On31December()
        {
            long id = AddEmployee("MARS", 50000m, new DateTime(2026, 3, 15));
            LeaveBalance b = _leave.GetBalanceAsOf(id, new DateTime(2026, 12, 31));

            // 15–31 March 2026 holds 13 working days (≤ 15): March earns nothing (loi 90-11 art. 44).
            // April → December = 9 months × 2,5 = 22,5 days.
            Assert.That(b.EarnedToDate, Is.EqualTo(22.5m));
            Assert.That(b.Entitlement, Is.EqualTo(22.5m));
            Assert.That(b.Available, Is.EqualTo(22.5m));

            // On 30 April only April is complete: 2,5 days earned so far.
            Assert.That(_leave.GetBalanceAsOf(id, new DateTime(2026, 4, 30)).EarnedToDate, Is.EqualTo(2.5m));
        }

        [Test]
        public void ACompanyCreatedBefore148_KeepsItsOwnFirstMonthRule()
        {
            long legacyCompany;
            using (IUnitOfWork u = _uow.Create()) legacyCompany = u.Companies.Insert(new Company { NameFr = "SARL Ancienne", Nif = "000000000000001" });
            long id = AddEmployee("ANCIEN", 50000m, new DateTime(2026, 3, 15), legacyCompany);
            Assert.That(_leave.GetBalanceAsOf(id, new DateTime(2026, 12, 31)).Entitlement, Is.EqualTo(25m),
                "an existing company keeps today's rule unless it ticks art. 44");
        }

        [Test]
        public void SouthernWilayas_AddTheirDays_ProRataOfTheMonths()
        {
            var s = _leave.GetSettings(_companyId);
            s.SouthExtraDays = 10m;
            Assert.That(_leave.SaveSettings(_companyId, s).IsSuccess);
            long full = AddEmployee("SUD", 50000m, new DateTime(2020, 1, 1));
            long march = AddEmployee("SUDMARS", 50000m, new DateTime(2026, 3, 15));

            Assert.That(_leave.GetBalanceAsOf(full, new DateTime(2026, 12, 31)).Entitlement, Is.EqualTo(40m));
            LeaveBalance m = _leave.GetBalanceAsOf(march, new DateTime(2026, 12, 31));
            Assert.That(m.SouthExtra, Is.EqualTo(7.5m), "9 months × 10 / 12");
            Assert.That(m.Entitlement, Is.EqualTo(30m));
        }

        // ================================================================ A3 — reliquat

        [Test]
        public void Proof2_TwelveUnusedDays_AreStillThereInJanuary()
        {
            long id = AddEmployee("RELIQUAT", 50000m, new DateTime(2020, 1, 1));
            Approved(id, "ANNUAL", new DateTime(2025, 7, 6), new DateTime(2025, 7, 29));   // 18 working days

            LeaveBalance dec = _leave.GetBalanceAsOf(id, new DateTime(2025, 12, 31));
            Assert.That(dec.Taken, Is.EqualTo(18m));
            Assert.That(dec.Available, Is.EqualTo(12m));

            LeaveBalance jan = _leave.GetBalanceAsOf(id, new DateTime(2026, 1, 15));
            Assert.That(jan.Carried, Is.EqualTo(12m), "the 12 unused days are carried into 2026");
            Assert.That(jan.Available, Is.EqualTo(42m), "12 carried + the 2026 right of 30");
        }

        [Test]
        public void Reliquat_IsCappedByTheCompanyLimit_AndAMultiYearRequestIsAccepted()
        {
            long id = AddEmployee("CAP", 50000m, new DateTime(2020, 1, 1));
            Approved(id, "ANNUAL", new DateTime(2024, 7, 7), new DateTime(2024, 7, 8));      // 2 days in 2024
            // 2024: 30 − 2 = 28 → 2025 starts with 28, takes 0 → 58 at year end → capped at 30 into 2026.
            Assert.That(_leave.GetBalanceAsOf(id, new DateTime(2026, 6, 1)).Carried, Is.EqualTo(30m));

            // The audit's refused case: 37 days in 2026 using reliquat + 2026 → now accepted.
            Result<long> big = _leave.Save(new LeaveRequest
            {
                EmployeeId = id, Type = LeaveType.Annual, LeaveTypeId = TypeId("ANNUAL"),
                StartDate = new DateTime(2026, 7, 1), EndDate = new DateTime(2026, 8, 20), Reason = "Test"
            });
            Assert.That(big.IsSuccess, big.IsSuccess ? string.Empty : big.Error);
        }

        [Test]
        public void ACompanyThatNeverRecordedLeave_CarriesNothing()
        {
            long id = AddEmployee("NEUF", 50000m, new DateTime(2015, 1, 1));
            LeaveBalance b = _leave.GetBalanceAsOf(id, new DateTime(2026, 11, 30));
            Assert.That(b.Carried, Is.EqualTo(0m), "years the program never saw are not invented as reliquat");
            Assert.That(b.Available, Is.EqualTo(30m));
        }

        // ================================================================ A2 — opening balances

        [Test]
        public void Proof6_OpeningBalancesForThirtyEmployees_InOnePass()
        {
            var ids = new List<long>();
            for (int i = 0; i < 30; i++) ids.Add(AddEmployee("OUV" + i.ToString("00"), 40000m, new DateTime(2018, 1, 1)));
            var asOf = new DateTime(2026, 6, 30);
            Result r = _leave.SaveOpeningBalances(_companyId, asOf,
                ids.Select((id, i) => new LeaveOpeningInput { EmployeeId = id, Days = 10m + i }).ToList());
            Assert.That(r.IsSuccess, r.IsSuccess ? string.Empty : r.Error);

            for (int i = 0; i < 30; i++)
            {
                LeaveBalance b = _leave.GetBalanceAsOf(ids[i], new DateTime(2026, 12, 31));
                Assert.That(b.Carried, Is.EqualTo(10m + i));
                Assert.That(b.FromOpening, Is.True);
                Assert.That(b.Entitlement, Is.EqualTo(15m), "July → December accrue on top: 6 × 2,5");
                Assert.That(b.Available, Is.EqualTo(25m + i));
            }
            Assert.That(_leave.GetOpeningBalances(_companyId).Count(x => x.Days.HasValue), Is.EqualTo(30));
        }

        [Test]
        public void OpeningBalance_RefusedRow_NamesTheEmployee_FrenchAndArabic_AndWritesNothing()
        {
            long a = AddEmployee("ALPHA", 40000m, new DateTime(2018, 1, 1));
            long b = AddEmployee("BRAVO", 40000m, new DateTime(2026, 9, 1));
            Result r = _leave.SaveOpeningBalances(_companyId, new DateTime(2026, 6, 30), new[]
            {
                new LeaveOpeningInput { EmployeeId = a, Days = 12m },
                new LeaveOpeningInput { EmployeeId = b, Days = 5m }
            });
            Assert.That(r.IsFailure);
            StringAssert.Contains("BRAVO", r.Error);
            StringAssert.Contains("تاريخ التوظيف", r.Error);
            Assert.That(_leave.GetOpeningBalances(_companyId).Count(x => x.Days.HasValue), Is.EqualTo(0));
        }

        // ================================================================ A4 — one number everywhere

        [Test]
        public void Proof7_ScreenAndReport_ShowTheSameNumber_ForAnEmployeeWhoNeverAskedForLeave()
        {
            long id = AddEmployee("JAMAIS", 45000m, new DateTime(2019, 3, 1));
            DateTime today = DateTime.Today;
            LeaveBalance screen = _leave.GetBalance(id, today.Year);
            LeaveBalance report = _leave.GetCompanyBalancesAsOf(_companyId, today).Single(x => x.EmployeeId == id);
            Assert.That(screen.Available, Is.EqualTo(30m));
            Assert.That(report.Available, Is.EqualTo(screen.Available));
            Assert.That(report.EarnedToDate, Is.EqualTo(screen.EarnedToDate));
        }

        // ================================================================ A5 — leave reaches the payslip

        [Test]
        public void Proof3_FourDaysOfPaidLeave_SameFigures_AndThePayslipShowsTheDays()
        {
            long withLeave = AddEmployee("CONGE", 50000m, new DateTime(2020, 1, 1));
            long reference = AddEmployee("REFERENCE", 50000m, new DateTime(2020, 1, 1));
            Approved(withLeave, "ANNUAL", new DateTime(2026, 10, 11), new DateTime(2026, 10, 14)); // Sun → Wed

            Payslip p = Run(withLeave, 2026, 10);
            Payslip refSlip = _archive.GetPayslip(_batch.Run(_companyId, 2026, 10).Results.Single(x => x.EmployeeId == reference).PayslipId)
                              ?? _archive.GetPayslipsByEmployee(reference).First();

            Assert.That(p.NetSalaire, Is.EqualTo(40915.00m));
            Assert.That(p.SalaireBrut, Is.EqualTo(50000m));
            PayslipLeaveDay line = p.LeaveDays.Single();
            Assert.That(line.Days, Is.EqualTo(4m));
            Assert.That(line.Category, Is.EqualTo((int)PaymentCategory.EmployerPaid));
            Assert.That(line.WithheldAmount, Is.Null);
        }

        [Test]
        public void Proof4_TheSameFourDaysUnpaid_AreDeducted_AndThePayslipSaysWhy()
        {
            long id = AddEmployee("SANSSOLDE", 50000m, new DateTime(2020, 1, 1));
            Approved(id, "UNPAID", new DateTime(2026, 10, 11), new DateTime(2026, 10, 14));

            Payslip p = Run(id, 2026, 10);
            Assert.That(p.WorkedDays, Is.EqualTo(27m));
            // 1.52.0: the base line keeps the full base; the unpaid days are their own line (days + amount).
            Assert.That(BaseLine(p), Is.EqualTo(50000m), "the base line shows the full base");
            PayrollDetail absence = p.Details.Single(d => AbsenceLine.Is(d.ElementId, d.LabelFr, d.ElementType));
            Assert.That(absence.Quantity, Is.EqualTo(4m));
            Assert.That(absence.Amount, Is.EqualTo(6451.61m), "50 000 × 4 / 31");
            Assert.That(BaseLine(p) - absence.Amount, Is.EqualTo(43548.39m), "50 000 × 27 / 31 - the same pay as before");
            PayslipLeaveDay line = p.LeaveDays.Single();
            Assert.That(line.Days, Is.EqualTo(4m));
            Assert.That(line.Category, Is.EqualTo((int)PaymentCategory.Unpaid));
            Assert.That(line.WithheldAmount, Is.EqualTo(6451.61m), "50 000 × 4 / 31");
            Assert.That(BaseLine(p) - absence.Amount + line.WithheldAmount.Value, Is.EqualTo(50000m));
        }

        [Test]
        public void Proof5_SickLeave_TheEmployerWithholdsTheDays_TheCnasCovers()
        {
            long id = AddEmployee("MALADE", 50000m, new DateTime(2020, 1, 1));
            Approved(id, "SICK", new DateTime(2026, 10, 15), new DateTime(2026, 10, 17)); // Thu → Sat certificate

            Payslip p = Run(id, 2026, 10);
            PayslipLeaveDay line = p.LeaveDays.Single();
            Assert.That(line.Days, Is.EqualTo(3m), "a sick certificate runs in calendar days");
            Assert.That(line.Category, Is.EqualTo((int)PaymentCategory.SocialSecurity));
            Assert.That(line.WithheldAmount, Is.EqualTo(4838.71m), "50 000 × 3 / 31");
            Assert.That(p.NetSalaire, Is.EqualTo(37702.47m));
        }

        [Test]
        public void SickLeave_InACompanyThatMaintainsTheSalary_IsShownAsMaintained()
        {
            var s = _leave.GetSettings(_companyId);
            s.StrictCnasTreatment = false;
            Assert.That(_leave.SaveSettings(_companyId, s).IsSuccess);
            long id = AddEmployee("MAINTENU", 50000m, new DateTime(2020, 1, 1));
            Approved(id, "SICK", new DateTime(2026, 10, 11), new DateTime(2026, 10, 13));

            Payslip p = Run(id, 2026, 10);
            Assert.That(p.NetSalaire, Is.EqualTo(40915.00m));
            Assert.That(p.LeaveDays.Single().WithheldAmount ?? 0m, Is.EqualTo(0m));
            // The employer kept paying: every label says so, never « CNAS ».
            Assert.That(p.LeaveDays.Single().Category, Is.EqualTo((int)PaymentCategory.EmployerPaid));
            Assert.That(_leave.GetEffectivePayers(_companyId, 2026).Values.Single(), Is.EqualTo(PaymentCategory.EmployerPaid));
            Assert.That(_leave.GetLeaveTaken(_companyId, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31)).Single().Category,
                Is.EqualTo(PaymentCategory.EmployerPaid));
        }

        [Test]
        public void AnExistingRecord_ShowsWhoActuallyPaid_EvenIfTheCompanyLaterSwitchesToTheCnasRule()
        {
            // An existing company (created before 1.48: no CNAS-rule setting) approves a sick leave: the
            // employer kept the salary. Switching the rule on later never relabels that record « CNAS ».
            long legacyCompany;
            using (IUnitOfWork u = _uow.Create()) legacyCompany = u.Companies.Insert(new Company { NameFr = "SARL Ancienne", Nif = "000000000000002" });
            long id = AddEmployee("ANCIEN", 50000m, new DateTime(2020, 1, 1), legacyCompany);
            Result<long> saved = _leave.Save(new LeaveRequest { EmployeeId = id, Type = LeaveType.Sick, LeaveTypeId = TypeId("SICK", legacyCompany),
                StartDate = new DateTime(2026, 6, 7), EndDate = new DateTime(2026, 6, 8), Reason = "Test" });
            Assert.That(_leave.Approve(saved.Value, null).IsSuccess);
            Assert.That(_leave.GetEffectivePayers(legacyCompany, 2026)[saved.Value], Is.EqualTo(PaymentCategory.EmployerPaid));

            var s = _leave.GetSettings(legacyCompany);
            s.StrictCnasTreatment = true;
            Assert.That(_leave.SaveSettings(legacyCompany, s).IsSuccess);
            Assert.That(_leave.GetEffectivePayers(legacyCompany, 2026)[saved.Value], Is.EqualTo(PaymentCategory.EmployerPaid),
                "the record keeps who actually paid it");

            // A request approved under the new rule shows the CNAS.
            Result<long> later = _leave.Save(new LeaveRequest { EmployeeId = id, Type = LeaveType.Sick, LeaveTypeId = TypeId("SICK", legacyCompany),
                StartDate = new DateTime(2026, 9, 6), EndDate = new DateTime(2026, 9, 7), Reason = "Test" });
            Assert.That(_leave.Approve(later.Value, null).IsSuccess);
            Assert.That(_leave.GetEffectivePayers(legacyCompany, 2026)[later.Value], Is.EqualTo(PaymentCategory.SocialSecurity));
        }

        [Test]
        public void AnOldSickRequest_WithoutACatalogueType_StaysPaidByTheEmployer()
        {
            long id = AddEmployee("VIEUX", 50000m, new DateTime(2020, 1, 1));
            Result<long> saved = _leave.Save(new LeaveRequest { EmployeeId = id, Type = LeaveType.Sick, LeaveTypeId = null,
                StartDate = new DateTime(2026, 6, 7), EndDate = new DateTime(2026, 6, 8), Reason = "Test" });
            Assert.That(_leave.Approve(saved.Value, null).IsSuccess);
            Assert.That(_leave.GetEffectivePayers(_companyId, 2026)[saved.Value], Is.EqualTo(PaymentCategory.EmployerPaid));
        }

        [Test]
        public void APayslipSavedBefore148_HasNoLeaveLines_AndIsNeverRewritten()
        {
            long id = AddEmployee("ANCIENNE", 50000m, new DateTime(2020, 1, 1));
            Payslip p = Run(id, 2026, 9);
            Assert.That(p.LeaveDays, Is.Empty);
            Approved(id, "UNPAID", new DateTime(2026, 9, 6), new DateTime(2026, 9, 7));
            Payslip again = _archive.GetPayslip(p.Id);
            Assert.That(again.NetSalaire, Is.EqualTo(p.NetSalaire));
            Assert.That(again.LeaveDays, Is.Empty);
        }

        // ================================================================ A5 — recovery, never both

        [Test]
        public void Recovery_InAPayingCompany_IsRefused_WithTheEmployeeAndTheReason()
        {
            long id = AddEmployee("RECUP", 50000m, new DateTime(2020, 1, 1));
            Result<long> r = _leave.Save(new LeaveRequest
            {
                EmployeeId = id, Type = BaseOf("RECOVERY"), LeaveTypeId = TypeId("RECOVERY"),
                StartDate = new DateTime(2026, 10, 11), EndDate = new DateTime(2026, 10, 12), Reason = "Test"
            });
            Assert.That(r.IsFailure);
            StringAssert.Contains("RECUP", r.Error);
            StringAssert.Contains("الاسترجاع", r.Error);
        }

        [Test]
        public void Recovery_RestDayWork_EarnsDays_AndIsNotPaid()
        {
            var s = _leave.GetSettings(_companyId);
            s.RestWorkAsRecovery = true;
            Assert.That(_leave.SaveSettings(_companyId, s).IsSuccess);
            long id = AddEmployee("GARDIEN", 40000m, new DateTime(2020, 1, 1));
            Assert.That(_attendance.SetDayHours(id, new DateTime(2026, 10, 16), 8m, 0m, true).IsSuccess); // Friday worked
            Assert.That(_attendance.SetDayHours(id, new DateTime(2026, 10, 23), 8m, 0m, true).IsSuccess); // Friday worked

            Payslip p = Run(id, 2026, 10);
            Assert.That(p.Details.Any(d => d.LabelFr.StartsWith("Jour de repos travaillé", StringComparison.Ordinal)), Is.False,
                "hours compensated by rest are not paid");
            Assert.That(p.LeaveDays.Single(d => d.Kind == PayslipLeaveDay.KindRecoveryEarned).Days, Is.EqualTo(2m));
            Assert.That(_leave.GetBalanceAsOf(id, new DateTime(2026, 11, 1)).RecoveryAvailable, Is.EqualTo(2m));

            Approved(id, "RECOVERY", new DateTime(2026, 11, 1), new DateTime(2026, 11, 2));  // Sun + Mon
            Result<long> third = _leave.Save(new LeaveRequest
            {
                EmployeeId = id, Type = BaseOf("RECOVERY"), LeaveTypeId = TypeId("RECOVERY"),
                StartDate = new DateTime(2026, 11, 3), EndDate = new DateTime(2026, 11, 3), Reason = "Test"
            });
            Assert.That(third.IsFailure, "a third day was never earned");
        }

        // ================================================================ B — printing defects

        [Test]
        public void B2_AnAdvance_PrintsAsAnAdvance_ALoanAsALoan()
        {
            long id = AddEmployee("AVANCE", 50000m, new DateTime(2020, 1, 1));
            Assert.That(_loans.Save(new Loan { EmployeeId = id, Type = LoanType.Advance, Status = LoanStatus.Active, Principal = 10000m,
                MonthlyInstallment = 10000m, StartYear = 2026, StartMonth = 10 }).IsSuccess);
            Assert.That(_loans.Save(new Loan { EmployeeId = id, Type = LoanType.Loan, Status = LoanStatus.Active, Principal = 45000m,
                MonthlyInstallment = 15000m, StartYear = 2026, StartMonth = 10 }).IsSuccess);

            Payslip p = Run(id, 2026, 10);
            Assert.That(p.Details.Single(d => d.LabelFr == LoanLines.AdvanceLabel).Amount, Is.EqualTo(10000m));
            Assert.That(p.Details.Single(d => d.LabelFr == LoanLines.LoanLabel).Amount, Is.EqualTo(15000m));
            Assert.That(_loans.GetMonthlyDeduction(id, 2026, 11), Is.EqualTo(15000m), "each line was credited to its own kind: the advance is repaid");
            Assert.That(_loans.GetMonthlyAdvanceDeduction(id, 2026, 11), Is.EqualTo(0m));
            Assert.That(_loans.GetMonthlyDeduction(id, 2026, 11), Is.EqualTo(15000m), "both recoveries were recorded on the loans");
        }

        [Test]
        public void B4_TheDasExport_AcceptsTheEmployerNumberTheReadinessAccepted()
        {
            long id = AddEmployee("DAS", 50000m, new DateTime(2020, 1, 1));
            using (IUnitOfWork u = _uow.Create())
            {
                Employee e = u.Employees.GetById(id);
                e.Nss = "123456789012";
                e.BirthDate = new DateTime(1990, 1, 1);
                u.Employees.Update(e);
            }
            Run(id, 2026, 10);
            var cnas = new CnasDeclarationService(_companies, _employees, _archive, new ConfigurationService(_uow));
            CnasDasReport das = cnas.BuildDas(_companyId, 2026);
            Assert.That(das.EmployerNumber, Is.EqualTo("0910245789"));
            DasExportValidation v = cnas.ValidateDasForExport(_companyId, 2026);
            Assert.That(v.Blockers.Any(b => b.Type == DasBlockerType.EmployerNumberMalformed || b.Type == DasBlockerType.EmployerNumberMissing), Is.False);
        }

        [Test]
        public void B3_TheSalaryAttestation_ShowsWhatTheEmployeeIsActuallyPaid()
        {
            long id = AddEmployee("ATTEST", 50000m, new DateTime(2020, 1, 1));
            Payslip p = Run(id, 2026, 10);
            var certs = new WorkCertificateService(_uow, AccessContext.Unrestricted);
            long cid = certs.Save(new WorkCertificate { EmployeeId = id, Type = CertificateType.SalaryCertificate, IssueDate = new DateTime(2026, 11, 15) }).Value;
            CertificateRenderModel m = certs.BuildRender(cid);
            Assert.That(m.PaidGross, Is.EqualTo(p.SalaireBrut));
            Assert.That(m.PaidNet, Is.EqualTo(p.NetSalaire));
            Assert.That(m.PaidMonth, Is.EqualTo(10));
        }

        [Test]
        public void B1_PayslipCodes_AreStablePerRubrique()
        {
            Assert.That(PayslipCodes.For(null, "Salaire de base", true, true), Is.EqualTo("1000"));
            Assert.That(PayslipCodes.For(12, "IEP", true, false), Is.EqualTo("1012"));
            Assert.That(PayslipCodes.For(7, "Retenue", false, false), Is.EqualTo("2007"));
            Assert.That(PayslipCodes.For(null, LoanLines.AdvanceLabel, false, false), Is.EqualTo("2901"));
        }
    }
}
