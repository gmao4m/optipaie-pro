using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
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
    /// 1.52.0 « is the program connected? »: what was typed in one section must reach the payslip, the
    /// reports and the main screen. October 2026 (31 days), measured through the same services the
    /// screens call.
    /// </summary>
    [TestFixture]
    public sealed class Release152WiringTests
    {
        private const int Year = 2026, Month = 10;
        private string _dir;
        private UnitOfWorkFactory _uow;
        private long _companyId;
        private EmployeeService _employees;
        private ContractService _contracts;
        private AttendanceService _attendance;
        private LeaveService _leave;
        private LoanService _loans;
        private PayrollService _payroll;
        private BatchPayrollService _batch;
        private MonthCloseService _close;
        private DashboardService _dashboard;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-152-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "t.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);

            var companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _contracts = new ContractService(_uow, AccessContext.Unrestricted);
            _attendance = new AttendanceService(_uow, AccessContext.Unrestricted);
            _leave = new LeaveService(_uow, AccessContext.Unrestricted);
            _loans = new LoanService(_uow, AccessContext.Unrestricted);
            var archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            _payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), AccessContext.Unrestricted);
            var cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            var standing = new StandingPayService(_uow, _attendance, cal, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                _loans, _attendance, _payroll, _contracts, archive, _ => true, AccessContext.Unrestricted, cal, standing);
            _close = new MonthCloseService(_uow);
            _dashboard = new DashboardService(companies, _employees, _contracts, _leave, _loans, _attendance,
                new AtsService(_uow, new EmployeeValidator(), AccessContext.Unrestricted),
                new AssetService(_uow, AccessContext.Unrestricted), new TrainingService(_uow, AccessContext.Unrestricted))
            {
                MonthClose = _close,
                WorkCalendar = cal
            };

            _companyId = companies.Create(new Company { NameFr = "SARL Branchements", Nif = "000000000000152" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long Hire(string last, decimal salary, DateTime hire, ContractType type = ContractType.Cdi, DateTime? contractEnd = null)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = type, HireDate = hire, BaseSalary = salary, IsActive = true
            }).Value;
            long contract = _contracts.CreateDraftFromEmployee(id).Value;
            if (contractEnd.HasValue)
            {
                EmploymentContract c = _contracts.Get(contract);
                c.EndDate = contractEnd;
                Assert.That(_contracts.Save(c).IsSuccess);
            }
            Assert.That(_contracts.Activate(contract).IsSuccess);
            return id;
        }

        private PayrollResult Preview(long id) => _payroll.Preview(_batch.BuildRequest(_companyId, id, Year, Month));

        private static decimal BaseLine(PayrollResult r) =>
            r.Lines.Single(l => l.ElementId == null && l.DisplayOrder == 0 && l.ElementType == ElementType.Gain).Amount;

        // ================================================================ PART 2.2 - the absence line

        [Test]
        public void UnpaidAbsence_IsItsOwnLine_TheBaseKeepsTheFullBase_AndTheNetDoesNotMoveByOneDinar()
        {
            long absent = Hire("ABSENT", 40000m, new DateTime(2019, 1, 1));
            Assert.That(_attendance.SetDayStatus(absent, new DateTime(Year, Month, 6), AttendanceStatus.Absent).IsSuccess);

            PayrollResult r = Preview(absent);
            Assert.That(r.IsSuccess, Is.True);
            Assert.That(BaseLine(r), Is.EqualTo(40000m), "the base line keeps the full base");
            PayrollLineResult absence = r.Lines.Single(l => AbsenceLine.Is(l.ElementId, l.LabelFr, l.ElementType));
            Assert.That(absence.Quantity, Is.EqualTo(1m), "1 day");
            Assert.That(absence.Amount, Is.EqualTo(1290.32m), "40 000 / 31");

            // The 1.51.0 figures for the very same entry: base line 38 709,68, gross 38 709,68, net 33 125,45.
            Assert.That(r.Totals.SalaireBrut, Is.EqualTo(38709.68m));
            Assert.That(r.Totals.NetSalaire, Is.EqualTo(33125.45m), "the net is exactly the 1.51.0 net");

            // And the same as an employee whose base IS 38 709,68 with nothing typed.
            long same = Hire("TEMOIN", 38709.68m, new DateTime(2019, 1, 1));
            Assert.That(Preview(same).Totals.NetSalaire, Is.EqualTo(r.Totals.NetSalaire));
        }

        // ================================================================ PART 3 - a contract that ends

        [Test]
        public void Cdd_EndingOnThe24th_IsPaid24Of31_TheRunAsksToConfirm_AndConfirmingWritesTheExit()
        {
            long cdd = Hire("CDD", 32000m, new DateTime(2026, 1, 1), ContractType.Cdd, new DateTime(2026, 10, 24));

            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, cdd, Year, Month);
            Assert.That(req.WorkedDays, Is.EqualTo(24m));
            Assert.That(req.WorkableDays, Is.EqualTo(31m));
            PayrollResult r = _payroll.Preview(req);
            Assert.That(BaseLine(r), Is.EqualTo(24774.19m), "32 000 × 24 / 31 (1.51.0 paid 32 000)");

            BatchPayrollPlan plan = _batch.Plan(_companyId, Year, Month);
            BatchEmployeeCheck check = plan.ContractEndsToConfirm.Single();
            Assert.That(check.EmployeeId, Is.EqualTo(cdd));
            Assert.That(check.ContractEndDate, Is.EqualTo(new DateTime(2026, 10, 24)));
            Assert.That(check.ContractEndDaysText, Is.EqualTo("24 / 31"));

            decimal earnedAtEnd = _leave.GetBalanceAsOf(cdd, new DateTime(2026, 10, 31)).EarnedToDate;
            Assert.That(_batch.Run(_companyId, Year, Month).Succeeded, Is.EqualTo(1));
            Result done = _batch.ConfirmContractEnd(check.EndingContractId.Value, check.ContractEndDate.Value);
            Assert.That(done.IsSuccess, Is.True, done.Error);

            Employee after = _employees.Get(cdd);
            Assert.That(after.ExitDate, Is.EqualTo(new DateTime(2026, 10, 24)), "the employee gets an exit date");
            Assert.That(after.IsActive, Is.False);
            Assert.That(_leave.GetBalanceAsOf(cdd, new DateTime(2026, 12, 31)).EarnedToDate, Is.EqualTo(earnedAtEnd),
                "leave stops accruing on the contract end date");
            Assert.That(_batch.Plan(_companyId, Year, Month).ContractEndsToConfirm, Is.Empty, "confirmed once, never asked again");
        }

        [Test]
        public void ContractEndInMonth_IgnoresOpenEnded_Renewed_AndLastDayContracts()
        {
            var start = new DateTime(Year, Month, 1);
            var end = new DateTime(Year, Month, 31);
            var draft = (ContractStatus.Draft, new DateTime(2026, 1, 1), (DateTime?)new DateTime(2026, 10, 10));
            var ends24 = (ContractStatus.Active, new DateTime(2026, 1, 1), (DateTime?)new DateTime(2026, 10, 24));
            var renewal = (ContractStatus.Active, new DateTime(2026, 10, 25), (DateTime?)new DateTime(2027, 4, 24));
            var open = (ContractStatus.Active, new DateTime(2019, 1, 1), (DateTime?)null);
            var lastDay = (ContractStatus.Active, new DateTime(2026, 1, 1), (DateTime?)end);

            Assert.That(EmploymentWindow.ContractEndInMonth(new[] { ends24 }, start, end), Is.EqualTo(new DateTime(2026, 10, 24)));
            Assert.That(EmploymentWindow.ContractEndInMonth(new[] { ends24, renewal }, start, end), Is.Null, "a renewal follows");
            Assert.That(EmploymentWindow.ContractEndInMonth(new[] { open }, start, end), Is.Null);
            Assert.That(EmploymentWindow.ContractEndInMonth(new[] { lastDay }, start, end), Is.Null, "ends on the last day = a full month");
            Assert.That(EmploymentWindow.ContractEndInMonth(new[] { draft }, start, end), Is.Null, "a draft is not a contract in force");
        }

        // ================================================================ PART 2.1 - an untouched day is present

        [Test]
        public void UntouchedWorkingDays_CountAsPresent_OnlyBetweenHireAndExit()
        {
            long full = Hire("PLEIN", 40000m, new DateTime(2019, 1, 1));
            long hired8 = Hire("EMBAUCHE", 40000m, new DateTime(2026, 10, 8));
            long absent = Hire("ABSENT", 40000m, new DateTime(2019, 1, 1));
            Assert.That(_attendance.SetDayStatus(absent, new DateTime(Year, Month, 6), AttendanceStatus.Absent).IsSuccess);

            CompanyWorkCalendar calendar;
            using (var uow = _uow.Create()) calendar = uow.WorkCalendar.GetByCompany(_companyId) ?? new CompanyWorkCalendar();
            var holidays = new HashSet<DateTime>(EmploymentWindow.FixedHolidays(Year));
            int expectedFull = EmploymentWindow.ExpectedDays(_employees.Get(full), calendar, holidays,
                new DateTime(Year, Month, 1), new DateTime(Year, Month, 31)).Count;
            int expected8 = EmploymentWindow.ExpectedDays(_employees.Get(hired8), calendar, holidays,
                new DateTime(Year, Month, 1), new DateTime(Year, Month, 31)).Count;
            Assert.That(expected8, Is.LessThan(expectedFull), "nothing before the hire date");
            Assert.That(EmploymentWindow.ExpectedDays(_employees.Get(hired8), calendar, holidays,
                new DateTime(Year, Month, 1), new DateTime(Year, Month, 7)), Is.Empty);

            var summaries = _attendance.GetCompanyMonthlySummary(_companyId, Year, Month).ToDictionary(s => s.EmployeeId);
            Assert.That(summaries[full].PresentDays, Is.EqualTo((decimal)expectedFull), "the report no longer says 0 present");
            Assert.That(summaries[hired8].PresentDays, Is.EqualTo((decimal)expected8));
            Assert.That(summaries[absent].PresentDays, Is.EqualTo(expectedFull - 1m));
            Assert.That(summaries[absent].AbsentDays, Is.EqualTo(1m));

            // The run no longer warns about anybody whose days needed no entry.
            Assert.That(_batch.Plan(_companyId, Year, Month).Employees.All(c => c.Severity == BatchCheckSeverity.Ok), Is.True);
            Assert.That(_batch.BuildReview(_companyId, Year, Month).Any(r => r.NoAttendance), Is.False);
        }

        [Test]
        public void EmploymentWindow_NobodyBeforeHire_NobodyAfterExit()
        {
            var e = new Employee { HireDate = new DateTime(2026, 10, 8), ExitDate = new DateTime(2026, 10, 28), IsActive = false };
            Assert.That(EmploymentWindow.IsEmployedOn(e, new DateTime(2026, 10, 7)), Is.False);
            Assert.That(EmploymentWindow.IsEmployedOn(e, new DateTime(2026, 10, 8)), Is.True);
            Assert.That(EmploymentWindow.IsEmployedOn(e, new DateTime(2026, 10, 28)), Is.True);
            Assert.That(EmploymentWindow.IsEmployedOn(e, new DateTime(2026, 10, 29)), Is.False);
            Assert.That(EmploymentWindow.IsEmployedOn(e, new DateTime(2026, 10, 20), new DateTime(2026, 10, 15)), Is.False, "after the contract end");
            Assert.That(EmploymentWindow.IsEmployedDuring(e, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30)), Is.False);
            Assert.That(EmploymentWindow.IsEmployedDuring(e, new DateTime(2026, 10, 1), new DateTime(2026, 10, 31)), Is.True);
        }

        // ================================================================ PART 3 - month close warning

        [Test]
        public void MonthClose_WarnsWhenSomeoneLeftWithoutTheirEndOfServicePaper_UntilItIsProduced()
        {
            long leaver = Hire("PARTI", 40000m, new DateTime(2019, 1, 1));
            ContractSummary c = _contracts.GetByEmployee(leaver).Single();
            Assert.That(_contracts.Terminate(c.ContractId, new DateTime(2026, 10, 28), "Démission").IsSuccess);
            Assert.That(_batch.Run(_companyId, Year, Month).Succeeded, Is.EqualTo(1));

            PayrollJournal j = _close.BuildJournal(_companyId, Year, Month);
            Assert.That(j.Warnings.Count, Is.EqualTo(1));
            Assert.That(j.Warnings[0].Fr, Does.Contain("PARTI").And.Contain("28/10/2026"));
            Assert.That(j.Reconciled, Is.True, "a warning, never a refusal");

            new AuditService(_uow, OptiPaie.Common.Logging.NullLogger.Instance)
                .Record(MonthCloseService.ExitPaperEntity, leaver, AuditAction.Created, "Solde de tout compte établi");
            Assert.That(_close.BuildJournal(_companyId, Year, Month).Warnings, Is.Empty, "the paper was produced");
        }

        // ================================================================ PART 4 - the main-screen lines

        [Test]
        public void Pulse_SaysOnlyWhatHasSomethingToSay_MostUrgentFirst_SixAtMost()
        {
            Assert.That(_dashboard.BuildMonth(_companyId, null, null).Pulse, Is.Empty, "an empty company says nothing at all");

            DateTime today = DateTime.Today;
            long a = Hire("AVANCE", 40000m, new DateTime(2019, 1, 1));
            long b = Hire("CONGE", 40000m, new DateTime(2019, 1, 1));
            long end = Hire("FINCDD", 30000m, new DateTime(2026, 1, 1), ContractType.Cdd,
                new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month)));
            Assert.That(_loans.Save(new Loan
            {
                EmployeeId = a, Type = LoanType.Advance, Principal = 12000m, MonthlyInstallment = 6000m,
                StartYear = today.Year, StartMonth = today.Month, Reason = "test"
            }).IsSuccess);
            Assert.That(_leave.Save(new LeaveRequest
            {
                EmployeeId = b, Type = LeaveType.Annual, StartDate = today.AddDays(10), EndDate = today.AddDays(12), Reason = "test"
            }).IsSuccess);

            IReadOnlyList<PulseItem> pulse = _dashboard.BuildMonth(_companyId, null, null).Pulse;
            Assert.That(pulse.Count, Is.LessThanOrEqualTo(6));
            Assert.That(pulse.Select(p => p.Rank), Is.Ordered, "most urgent first");
            Assert.That(pulse.All(p => p.Count > 0), Is.True, "never a zero line");
            Assert.That(pulse.Any(p => p.Kind == PulseItem.ContractsEnding && p.Count == 1 && p.ModuleKey == "contracts"), Is.True);
            Assert.That(pulse.Any(p => p.Kind == PulseItem.PendingLeave && p.Count == 1 && p.ModuleKey == "leave"), Is.True);
            PulseItem adv = pulse.Single(p => p.Kind == PulseItem.Advances);
            Assert.That(adv.Count, Is.EqualTo(1));
            Assert.That(adv.Amount, Is.EqualTo(6000m), "this month's instalment");
            Assert.That(adv.ModuleKey, Is.EqualTo("loans"));
            Assert.That(pulse.Any(p => p.Kind == PulseItem.PayrollDone), Is.False, "no payroll yet - nothing to announce");
        }
    }
}
