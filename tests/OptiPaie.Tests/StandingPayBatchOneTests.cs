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
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Batch one (1.46): primes that come back every month, a partial month paid its real days, and
    /// overtime / rest-day / holiday hours that reach the payslip — all through the real services on a
    /// temporary database, the way the month run drives them. The engine is never touched.
    /// </summary>
    [TestFixture]
    public sealed class StandingPayBatchOneTests
    {
        internal const int Year = 2026;
        internal const int Month = 1; // January 2026: 31 days, civil holidays Thu 1 and Mon 12

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private AttendanceService _attendance;
        private PayrollService _payroll;
        private ArchiveService _archive;
        private WorkCalendarService _cal;
        private StandingPayService _standing;
        private BatchPayrollService _batch;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-batch1-" + Guid.NewGuid().ToString("N"));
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
            _payroll = new PayrollService(_uow, new ConfigurationService(_uow), new PayrollCalculationEngine(), AccessContext.Unrestricted);
            _cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            _standing = new StandingPayService(_uow, _attendance, _cal, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(_uow, AccessContext.Unrestricted), _attendance, _payroll,
                _contracts, _archive, _ => true, AccessContext.Unrestricted, _cal, _standing);

            _companyId = companies.Create(new Company { NameFr = "SARL Batch Un", Nif = "000000000000000" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ------------------------------------------------------------------ helpers

        private long AddEmployee(string last, decimal salary, DateTime? hire = null)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = hire ?? new DateTime(2020, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            long contractId = _contracts.CreateDraftFromEmployee(id).Value;
            _contracts.Activate(contractId);
            return id;
        }

        private long ContractOf(long employeeId) => _contracts.GetByEmployee(employeeId).First().ContractId;

        private PayrollElement Catalog(string code)
        {
            using (IUnitOfWork u = _uow.Create())
                return u.PayrollElements.GetAll(true).First(e => e.InternalCode == code);
        }

        private StandingValue Value(string text)
        {
            Assert.That(_standing.TryParseValue(text, out StandingValue v), Is.True, text);
            return v;
        }

        private Payslip RunAndGet(long employeeId)
        {
            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            BatchEmployeeResult r = run.Results.Single(x => x.EmployeeId == employeeId);
            Assert.That(r.Outcome, Is.EqualTo(BatchOutcome.Succeeded), r.Message);
            return _archive.GetPayslip(r.PayslipId);
        }

        private static decimal Line(Payslip p, string labelStart) =>
            p.Details.Where(d => d.LabelFr.StartsWith(labelStart, StringComparison.Ordinal)).Sum(d => d.Amount);

        // ================================================================ 1 — PRIMES THAT COME BACK

        [Test]
        public void ThreePrimes_OnThirtyEmployees_TheMonthRunCarriesThemAll_NothingTyped()
        {
            var ids = new List<long>();
            for (int i = 0; i < 30; i++) ids.Add(AddEmployee("EMP" + i.ToString("00"), 40000m + i * 1000m));

            PayrollElement resp = Catalog("PRIME_RESP");
            PayrollElement transport = Catalog("PRIME_TRANSPORT");
            PayrollElement iep = Catalog("IEP");

            // Three mass actions: one prime to the 30 each time.
            Assert.That(_standing.Assign(resp.Id, ids, Value("5000"), null, null).IsSuccess);
            Assert.That(_standing.Assign(transport.Id, ids, Value("3000"), null, null).IsSuccess);
            Assert.That(_standing.Assign(iep.Id, ids, Value("15%"), null, null).IsSuccess);

            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            Assert.That(run.Results.Count(r => r.Outcome == BatchOutcome.Succeeded), Is.EqualTo(30));

            foreach (BatchEmployeeResult r in run.Results)
            {
                Payslip p = _archive.GetPayslip(r.PayslipId);
                decimal baseSalary = _employees.Get(r.EmployeeId).BaseSalary;
                Assert.That(Line(p, resp.NameFr), Is.EqualTo(5000m), r.EmployeeName + " responsabilité");
                Assert.That(Line(p, transport.NameFr), Is.EqualTo(3000m), r.EmployeeName + " transport");
                Assert.That(Line(p, iep.NameFr), Is.EqualTo(Math.Round(baseSalary * 0.15m, 2)), r.EmployeeName + " IEP 15 %");
                Assert.That(p.WorkableDays, Is.EqualTo(31m), "the divisor is stored so the payslip prints 31 / 31");
            }
        }

        [Test]
        public void APrimeWithEndMonth_StopsAfterIt_AndOneWithStartMonth_BeginsThen()
        {
            long a = AddEmployee("FENETRE", 40000m);
            PayrollElement resp = Catalog("PRIME_RESP");
            PayrollElement risk = Catalog("PRIME_RISQUE");
            _standing.Assign(resp.Id, new[] { a }, Value("5000"), null, new DateTime(2025, 12, 1));   // ended in December
            _standing.Assign(risk.Id, new[] { a }, Value("2000"), new DateTime(2026, 1, 1), null);    // starts in January

            Payslip p = RunAndGet(a);
            Assert.That(Line(p, resp.NameFr), Is.EqualTo(0m), "ended before January");
            Assert.That(Line(p, risk.NameFr), Is.EqualTo(2000m), "starts in January");
        }

        [Test]
        public void APrimeOutsideItsMonths_AndNothingElse_GivesTheBaseOnly_NeverTheStoredRateRaw()
        {
            // The request then carries NO element: the payroll service must not fall back to reading the
            // standing percentage (stored as 15) as a raw rate, nor apply it outside its months.
            long a = AddEmployee("SEUL", 40000m);
            PayrollElement iep = Catalog("IEP");
            _standing.Assign(iep.Id, new[] { a }, Value("15%"), new DateTime(2026, 3, 1), null);

            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, a, Year, Month);
            Assert.That(req.Elements, Is.Empty);
            PayrollResult r = _payroll.Preview(req);
            Assert.That(r.Totals.SalaireBrut, Is.EqualTo(40000m));
        }

        [Test]
        public void ADisabledPrime_IsNeverDroppedInSilence_TheRunNamesTheEmployeeAndTheReason()
        {
            long a = AddEmployee("KHELIL", 40000m);
            PayrollElement risk = Catalog("PRIME_RISQUE");
            _standing.Assign(risk.Id, new[] { a }, Value("2000"), null, null);
            using (IUnitOfWork u = _uow.Create())
            {
                PayrollElement el = u.PayrollElements.GetById(risk.Id);
                el.IsEnabled = false;
                u.PayrollElements.Update(el);
            }

            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            BatchEmployeeResult r = run.Results.Single();
            Assert.That(r.Outcome, Is.EqualTo(BatchOutcome.Succeeded));
            Assert.That(r.Message, Does.Contain("KHELIL").And.Contain(risk.NameFr).And.Contain("désactivée"));
            Assert.That(r.Message, Does.Contain("لم تُصرف"), "the reason is also given in Arabic");
        }

        [Test]
        public void Unassign_StopsThePrime_ButKeepsTheRow_AndSavedPayslipsDoNotMove()
        {
            long a = AddEmployee("STOP", 40000m);
            PayrollElement resp = Catalog("PRIME_RESP");
            _standing.Assign(resp.Id, new[] { a }, Value("5000"), null, null);
            Payslip saved = RunAndGet(a);
            decimal netBefore = saved.NetSalaire;

            Assert.That(_standing.Unassign(resp.Id, new[] { a }).IsSuccess);
            using (IUnitOfWork u = _uow.Create())
            {
                EmployeeElement row = u.EmployeeElements.GetByEmployeeAndElement(a, resp.Id);
                Assert.That(row, Is.Not.Null, "the assignment row is kept (history), not deleted");
                Assert.That(row.IsActive, Is.False);
            }

            Assert.That(_archive.GetPayslip(saved.Id).NetSalaire, Is.EqualTo(netBefore), "a saved payslip is never recalculated");
            PayrollGenerationRequest next = _batch.BuildRequest(_companyId, a, Year, Month);
            Assert.That(next.Elements.Any(e => e.ElementId == resp.Id), Is.False, "the next run no longer pays it");
        }

        [Test]
        public void AnAssignmentWrittenBefore146_IsPaidExactlyAsBefore_FixedAndNeverProrated()
        {
            // A row as an older version wrote it: Mode NULL, a fixed amount — even for a hire on the 8th.
            long a = AddEmployee("ANCIEN", 40000m, new DateTime(Year, Month, 8));
            PayrollElement resp = Catalog("PRIME_RESP");
            using (IUnitOfWork u = _uow.Create())
            {
                u.EmployeeElements.Insert(new EmployeeElement { EmployeeId = a, ElementId = resp.Id, Amount = 5000m, IsActive = true });
            }

            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, a, Year, Month);
            PayrollElementEntry e = req.Elements.Single(x => x.ElementId == resp.Id);
            Assert.That(e.LineAmount, Is.EqualTo(5000m));
            Assert.That(e.MethodOverride, Is.Null);
            Assert.That(e.Quantity, Is.Null);
            Assert.That(Line(RunAndGet(a), resp.NameFr), Is.EqualTo(5000m));
        }

        [TestCase("5000", StandingValueMode.Amount, 5000)]
        [TestCase("5 000,50", StandingValueMode.Amount, 5000.50)]
        [TestCase("15%", StandingValueMode.PercentOfBase, 15)]
        [TestCase("12,5 %", StandingValueMode.PercentOfBase, 12.5)]
        public void TypedValues_AreRead_AsAmountOrPercent(string text, StandingValueMode mode, double value)
        {
            Assert.That(_standing.TryParseValue(text, out StandingValue v), Is.True);
            Assert.That(v.Mode, Is.EqualTo(mode));
            Assert.That(v.Value, Is.EqualTo((decimal)value));
        }

        [TestCase("")]
        [TestCase("abc")]
        [TestCase("-10")]
        [TestCase("0")]
        [TestCase("150%")]
        public void InvalidValues_AreRefused(string text)
        {
            Assert.That(_standing.TryParseValue(text, out _), Is.False);
        }

        // ================================================================ 2 — THE DAYS ACTUALLY WORKED

        [Test]
        public void HireOnThe8th_CdDEndingThe24th_ResignationThe28th_ArePaidTheirRealDays()
        {
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));
            long cdd = AddEmployee("HADJ", 32000m, new DateTime(2025, 7, 25));
            long quit = AddEmployee("SAIDI", 52000m, new DateTime(2021, 2, 1));
            Assert.That(_contracts.Terminate(ContractOf(cdd), new DateTime(Year, Month, 24), "Fin de CDD").IsSuccess);
            Assert.That(_contracts.Terminate(ContractOf(quit), new DateTime(Year, Month, 28), "Démission").IsSuccess);

            Payslip pHire = RunAndGet(hire);

            BuildAndCheck(hire, 24m, 31m, Math.Round(40000m * 24m / 31m, 2));
            BuildAndCheck(cdd, 24m, 31m, Math.Round(32000m * 24m / 31m, 2));
            BuildAndCheck(quit, 28m, 31m, Math.Round(52000m * 28m / 31m, 2));
            Assert.That(pHire.WorkedDays, Is.EqualTo(24m));
            Assert.That(pHire.WorkableDays, Is.EqualTo(31m));
        }

        private void BuildAndCheck(long employeeId, decimal worked, decimal workable, decimal expectedBase)
        {
            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, employeeId, Year, Month);
            Assert.That(req.WorkedDays, Is.EqualTo(worked), "worked days");
            Assert.That(req.WorkableDays, Is.EqualTo(workable), "month days");
            PayrollResult r = _payroll.Preview(req);
            Assert.That(r.IsSuccess, Is.True);
            Assert.That(r.Lines.First(l => l.ElementId == null).Amount, Is.EqualTo(expectedBase), "base salary for the real days");
        }

        [Test]
        public void APartialMonth_ProratesAFixedPrimeThatFollowsTheDays_ButNotOneSetToNever()
        {
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));
            PayrollElement transport = Catalog("PRIME_TRANSPORT");
            PayrollElement resp = Catalog("PRIME_RESP");
            _standing.Assign(transport.Id, new[] { hire }, Value("3100"), null, null);
            _standing.Assign(resp.Id, new[] { hire }, Value("5000"), null, null);
            Assert.That(_standing.SetProration(resp.Id, false).IsSuccess, "responsabilité: paid in full");

            Payslip p = RunAndGet(hire);
            Assert.That(Line(p, transport.NameFr), Is.EqualTo(24m * 100m), "transport: 24 days × 100,00 (3 100 / 31)");
            PayrollDetail t = p.Details.First(d => d.LabelFr.StartsWith(transport.NameFr, StringComparison.Ordinal));
            Assert.That(t.Quantity, Is.EqualTo(24m), "the payslip shows the days");
            Assert.That(t.UnitPrice, Is.EqualTo(100m), "and the daily rate");
            Assert.That(Line(p, resp.NameFr), Is.EqualTo(5000m), "set to never prorate: in full");
        }

        [Test]
        public void APercentagePrime_FollowsTheProratedBase()
        {
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));
            PayrollElement iep = Catalog("IEP");
            _standing.Assign(iep.Id, new[] { hire }, Value("10%"), null, null);
            Payslip p = RunAndGet(hire);
            decimal proratedBase = Math.Round(40000m * 24m / 31m, 2);
            Assert.That(Line(p, iep.NameFr), Is.EqualTo(Math.Round(proratedBase * 0.10m, 2)));
        }

        [Test]
        public void AFullMonth_IsUnchanged()
        {
            long a = AddEmployee("PLEIN", 40000m);
            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, a, Year, Month);
            Assert.That(req.WorkedDays, Is.EqualTo(31m));
            Assert.That(req.WorkableDays, Is.EqualTo(31m));
            Assert.That(req.Elements, Is.Empty, "no prime, no hours → nothing added");
        }

        [Test]
        public void WithoutTheAttendanceModule_AHireMidMonth_IsStillPaidHisRealDays()
        {
            var batchNoAttendance = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(_uow, AccessContext.Unrestricted), _attendance, _payroll,
                _contracts, _archive, key => key != OptiPaie.Core.Licensing.ModuleKeys.Attendance, AccessContext.Unrestricted, _cal, _standing);
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));
            long full = AddEmployee("PLEIN", 40000m);

            PayrollGenerationRequest h = batchNoAttendance.BuildRequest(_companyId, hire, Year, Month);
            Assert.That(h.WorkedDays, Is.EqualTo(24m));
            Assert.That(h.WorkableDays, Is.EqualTo(31m));
            PayrollGenerationRequest f = batchNoAttendance.BuildRequest(_companyId, full, Year, Month);
            Assert.That(f.WorkedDays, Is.EqualTo(31m));
            Assert.That(f.WorkableDays, Is.EqualTo(31m));
        }

        [Test]
        public void ThirtiethsAndWorkingDays_UseTheSameRule_UnderTheirOwnBasis()
        {
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));

            _cal.SaveSettings(new CompanyWorkCalendar { CompanyId = _companyId, ProrationBasis = ProrationBasis.FixedThirtieths });
            ProrationResult thirty = _cal.ResolveForPayroll(_companyId, hire, Year, Month, null, true);
            Assert.That(thirty.WorkedDays, Is.EqualTo(23m), "30 − 7 days not employed");
            Assert.That(thirty.WorkableDays, Is.EqualTo(30m));

            _cal.SaveSettings(new CompanyWorkCalendar { CompanyId = _companyId, ProrationBasis = ProrationBasis.WorkingDays });
            ProrationResult working = _cal.ResolveForPayroll(_companyId, hire, Year, Month, null, true);
            Assert.That(working.WorkableDays, Is.GreaterThan(working.WorkedDays), "the divisor is the whole month's working days");
            Assert.That(working.IsPartialMonth, Is.True);
        }

        // ================================================================ 3 — HOURS THAT ARE PAID

        [Test]
        public void TheGuard_FridayAndTwoHolidays_AreNowPaid_AtTheRestAndHolidayRates()
        {
            long guard = AddEmployee("ZEROUAL", 40000m);
            decimal netWithout = _payroll.Preview(_batch.BuildRequest(_companyId, guard, Year, Month)).Totals.NetSalaire;

            // Thu 1 Jan (holiday), Mon 12 Jan (holiday), Fri 16 Jan (rest day): 8 h each.
            Assert.That(_attendance.SetDayHours(guard, new DateTime(Year, 1, 1), 8m, 0m, true).IsSuccess);
            Assert.That(_attendance.SetDayHours(guard, new DateTime(Year, 1, 12), 8m, 0m, true).IsSuccess);
            Assert.That(_attendance.SetDayHours(guard, new DateTime(Year, 1, 16), 8m, 0m, true).IsSuccess);

            PayrollGenerationRequest req = _batch.BuildRequest(_companyId, guard, Year, Month);
            PayrollResult with = _payroll.Preview(req);

            decimal hourly = Math.Round(40000m / 173.33m, 2);            // 230,77
            decimal unit = Math.Round(hourly * 2m, 2);                   // +100 % → 461,54
            decimal rest = 8m * unit, holiday = 16m * unit;

            PayrollLineResult restLine = with.Lines.Single(l => l.LabelFr.StartsWith("Jour de repos travaillé", StringComparison.Ordinal));
            PayrollLineResult holLine = with.Lines.Single(l => l.LabelFr.StartsWith("Jour férié travaillé", StringComparison.Ordinal));
            Assert.That(restLine.Amount, Is.EqualTo(rest));
            Assert.That(restLine.Quantity, Is.EqualTo(8m));
            Assert.That(restLine.UnitPrice, Is.EqualTo(unit));
            Assert.That(holLine.Amount, Is.EqualTo(holiday));
            Assert.That(holLine.Quantity, Is.EqualTo(16m));
            Assert.That(with.Totals.SalaireBrut, Is.EqualTo(40000m + rest + holiday));
            Assert.That(with.Totals.NetSalaire, Is.GreaterThan(netWithout), "the two nets differ");
        }

        [Test]
        public void OvertimeOnANormalDay_SplitsDayAndNight_AtTheirRates()
        {
            long a = AddEmployee("NUIT", 40000m);
            Assert.That(_attendance.SetDayHours(a, new DateTime(Year, 1, 5), 3m, 2m, false).IsSuccess); // Mon 5: 3 h, 2 of them at night
            PaidHours h = _attendance.GetPaidHours(a, Year, Month, _cal.GetHolidayDates(_companyId, Year, Month));
            Assert.That(h.OvertimeHours, Is.EqualTo(1m));
            Assert.That(h.NightOvertimeHours, Is.EqualTo(2m));

            PayrollResult r = _payroll.Preview(_batch.BuildRequest(_companyId, a, Year, Month));
            decimal hourly = Math.Round(40000m / 173.33m, 2);
            Assert.That(r.Lines.Single(l => l.LabelFr.StartsWith("Heures supplémentaires", StringComparison.Ordinal)).Amount,
                Is.EqualTo(1m * Math.Round(hourly * 1.5m, 2)));
            Assert.That(r.Lines.Single(l => l.LabelFr.StartsWith("Heures sup. de nuit", StringComparison.Ordinal)).Amount,
                Is.EqualTo(2m * Math.Round(hourly * 1.75m, 2)));
        }

        [Test]
        public void TheRates_AreTheCompanysOwn_WhenChanged()
        {
            long a = AddEmployee("TAUX", 40000m);
            _cal.SaveSettings(new CompanyWorkCalendar { CompanyId = _companyId, RestDayPercent = 50m, MonthlyHours = 160m });
            _attendance.SetDayHours(a, new DateTime(Year, 1, 16), 8m, 0m, true);
            PayrollResult r = _payroll.Preview(_batch.BuildRequest(_companyId, a, Year, Month));
            decimal unit = Math.Round(Math.Round(40000m / 160m, 2) * 1.5m, 2);
            Assert.That(r.Lines.Single(l => l.LabelFr.StartsWith("Jour de repos travaillé", StringComparison.Ordinal)).Amount, Is.EqualTo(8m * unit));
        }

        [Test]
        public void ARestDayMarkedWorkedInTheMonthGrid_WithoutHours_CountsAsOneStandardDay()
        {
            long a = AddEmployee("GRILLE", 40000m);
            _attendance.SetDayStatus(a, new DateTime(Year, 1, 16), AttendanceStatus.RestWorked);
            PaidHours h = _attendance.GetPaidHours(a, Year, Month, _cal.GetHolidayDates(_companyId, Year, Month));
            Assert.That(h.RestDayHours, Is.EqualTo(8m));
        }

        [Test]
        public void Hours_InvalidOrOnALeaveDay_AreRefusedPlainly_AndZeroRemovesThem()
        {
            long a = AddEmployee("HEURES", 40000m);
            OptiPaie.Core.Primitives.Result bad = _attendance.SetDayHours(a, new DateTime(Year, 1, 16), 30m, 0m, true);
            Assert.That(bad.IsFailure, Is.True);
            Assert.That(bad.Error, Does.Contain("0 à 24").And.Contain("من 0 إلى 24"));

            _attendance.SetDayStatus(a, new DateTime(Year, 1, 6), AttendanceStatus.Absent);
            Assert.That(_attendance.SetDayHours(a, new DateTime(Year, 1, 6), 2m, 0m, false).IsFailure, "no overtime on an absent day");

            _attendance.SetDayHours(a, new DateTime(Year, 1, 16), 8m, 0m, true);
            _attendance.SetDayHours(a, new DateTime(Year, 1, 16), 0m, 0m, true);
            Assert.That(_attendance.GetPaidHours(a, Year, Month, new HashSet<DateTime>()).IsEmpty, Is.True, "0 removes the hours");
        }

        /// <summary>
        /// Found on the real screen: « Traiter tout le mois » built its OWN month run without the standing
        /// primes, silently falling back to fixed amounts (a 15 % IEP printed 0). Every construction in the
        /// product must hand it the standing-pay service.
        /// </summary>
        [Test]
        public void EveryMonthRunInTheProduct_IsGivenTheStandingPrimes()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OptiPaie.sln"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "repository root");

            int found = 0;
            foreach (string file in Directory.GetFiles(Path.Combine(dir.FullName, "src"), "*.cs", SearchOption.AllDirectories))
            {
                if (file.Contains("\\obj\\") || file.Contains("\\bin\\")) continue;
                string text = File.ReadAllText(file);
                int at = 0;
                while ((at = text.IndexOf("new BatchPayrollService(", at, StringComparison.Ordinal)) >= 0)
                {
                    int end = text.IndexOf(");", at, StringComparison.Ordinal);
                    string call = text.Substring(at, end - at);
                    Assert.That(call, Does.Contain("StandingPay"), Path.GetFileName(file) + " builds a month run without the standing primes");
                    found++;
                    at = end;
                }
            }
            Assert.That(found, Is.GreaterThanOrEqualTo(2), "the composition root and the month-run screen");
        }

        [Test]
        public void HoursEntriesAlone_NeverAddTheReviewStep_ButARealAbsenceStillDoes()
        {
            long guard = AddEmployee("GARDE", 40000m);
            long other = AddEmployee("AUTRE", 40000m);
            _attendance.SetDayHours(guard, new DateTime(Year, 1, 16), 8m, 0m, true);
            _attendance.SetDayHours(guard, new DateTime(Year, 1, 13), 2m, 0m, false);

            IReadOnlyList<PayrollReviewRow> rows = _batch.BuildReview(_companyId, Year, Month);
            Assert.That(rows.Single(r => r.EmployeeId == guard).HoursOnly, Is.True);
            Assert.That(OptiPaie.Core.Payroll.PayrollReviewPolicy.NeedsReview(rows), Is.False,
                "a guard's hours do not stop the month run (no new step)");

            _attendance.SetDayStatus(other, new DateTime(Year, 1, 14), AttendanceStatus.Absent);
            Assert.That(OptiPaie.Core.Payroll.PayrollReviewPolicy.NeedsReview(_batch.BuildReview(_companyId, Year, Month)), Is.True,
                "an unjustified absence still opens the review, as before");
        }

        [Test]
        public void TheMonthRun_AndTheReviewRow_AgreeOnAPartialMonth()
        {
            long hire = AddEmployee("TOUMI", 40000m, new DateTime(Year, Month, 8));
            PayrollReviewRow row = _batch.BuildReviewRow(_companyId, hire, Year, Month);
            Assert.That(row.DaysDue, Is.EqualTo(31m));
            Assert.That(row.Worked, Is.EqualTo(24m));
        }
    }
}
