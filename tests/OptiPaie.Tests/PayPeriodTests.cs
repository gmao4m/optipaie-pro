using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Dapper;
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
    /// 1.67.0 « Période de paie »: which days a pay month covers, the change from one period to another (every day paid
    /// exactly once), the payslip of a 15-to-14 month line by line, and the declarations that stay by calendar month.
    /// </summary>
    [TestFixture]
    public sealed class PayPeriodTests
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static string D(DateTime d) => d.ToString("dd/MM/yyyy", Fr);

        private string _dir;
        private SqliteConnectionFactory _factory;
        private IUnitOfWorkFactory _uow;
        private CompanyService _companies;
        private EmployeeService _employees;
        private ContractService _contracts;
        private LoanService _loans;
        private AttendanceService _attendance;
        private WorkCalendarService _cal;
        private BatchPayrollService _batch;
        private MonthCloseService _close;
        private CnasDeclarationService _cnas;
        private ArchiveService _archive;
        private PayPeriodService _periods;
        private long _company;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-period-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = _factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_factory);
            IAccessContext all = AccessContext.Unrestricted;
            _companies = new CompanyService(_uow, new CompanyValidator(), all);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), all);
            _contracts = new ContractService(_uow, all);
            _loans = new LoanService(_uow, all);
            _attendance = new AttendanceService(_uow, all);
            _periods = new PayPeriodService(_uow, all);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            var payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), all) { LoanRecorder = _loans };
            _cal = new WorkCalendarService(_uow, new HolidayService(_uow, all), all);
            _batch = new BatchPayrollService(_employees, new PayrollElementService(_uow, new PayrollElementValidator(), all),
                _loans, _attendance, payroll, _contracts, _archive, _ => true, all, _cal,
                new StandingPayService(_uow, _attendance, _cal, all)) { PayWindowOf = _periods.GetWindow };
            _cnas = new CnasDeclarationService(_companies, _employees, _archive, config, all);
            _close = new MonthCloseService(_uow, _cnas);
            _company = _companies.Create(new Company { NameFr = "SARL Période", Nif = "000000000000009" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long Hire(string last, decimal salary, DateTime? hired = null)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _company, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent", Gender = Gender.Male, Nss = "99000000000" + salary.ToString("0", CultureInfo.InvariantCulture).Substring(0, 1),
                MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                HireDate = hired ?? new DateTime(2020, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            _contracts.Activate(_contracts.CreateDraftFromEmployee(id).Value);
            return id;
        }

        private static PayPeriodRule Rule(int y, int m, int day, bool inStart = false) => new PayPeriodRule { FromYear = y, FromMonth = m, StartDay = day, InStartMonth = inStart };

        private Payslip Pay(long id, int year, int month)
        {
            BatchPayrollResult r = _batch.Run(_company, year, month);
            BatchEmployeeResult mine = r.Results.Single(x => x.EmployeeId == id);
            Assert.That(mine.Outcome, Is.EqualTo(BatchOutcome.Succeeded), mine.Message);
            return _archive.GetPayslip(mine.PayslipId);
        }

        // ------------------------------------------------------------------ the windows

        [Test]
        public void NoRule_IsTheCalendarMonth()
        {
            foreach (int m in Enumerable.Range(1, 12))
            {
                PayWindow w = PayWindow.Of(null, 2028, m);
                Assert.That(w.IsCalendarMonth);
                Assert.That(w.From, Is.EqualTo(new DateTime(2028, m, 1)));
                Assert.That(w.To, Is.EqualTo(new DateTime(2028, m, DateTime.DaysInMonth(2028, m))));
                Assert.That(w.FullDays, Is.EqualTo(w.Days));
            }
        }

        [Test]
        public void FifteenToFourteen_BelongsToTheMonthItEndsIn_OrStartsIn()
        {
            PayWindow end = PayWindow.Of(new[] { Rule(2000, 1, 15) }, 2026, 12);
            Assert.That((end.From, end.To), Is.EqualTo((new DateTime(2026, 11, 15), new DateTime(2026, 12, 14))));
            PayWindow start = PayWindow.Of(new[] { Rule(2000, 1, 15, true) }, 2026, 12);
            Assert.That((start.From, start.To), Is.EqualTo((new DateTime(2026, 12, 15), new DateTime(2027, 1, 14))));
            Assert.That(end.IsShort || end.IsLong || end.IsCalendarMonth, Is.False);
        }

        /// <summary>Any day, any attribution, any sequence of allowed changes: over six years no day is in two periods or in none.</summary>
        [Test]
        public void EveryDay_IsInExactlyOnePeriod_WhateverTheChanges()
        {
            var random = new Random(167);
            int changes = 0, days = 0;
            for (int run = 0; run < 400; run++)
            {
                var rules = new List<PayPeriodRule>();
                for (var m = new DateTime(2024, 1 + random.Next(12), 1); m.Year < 2029; m = m.AddMonths(1 + random.Next(14)))
                {
                    PayPeriodRule last = rules.LastOrDefault();
                    int day = random.Next(4) == 0 ? 1 : 2 + random.Next(27);
                    bool inStart = day > 1 && (last != null && last.StartDay > 1 ? last.InStartMonth : random.Next(2) == 0);
                    rules.Add(Rule(m.Year, m.Month, day, inStart));
                    changes++;
                }

                DateTime expected = new DateTime(2023, 10, 1);
                for (var m = expected; m.Year < 2030; m = m.AddMonths(1))
                {
                    PayWindow w = PayWindow.Of(rules, m.Year, m.Month);
                    Assert.That(w.From, Is.EqualTo(expected), "each period starts the day after the previous one");
                    Assert.That(w.Days, Is.GreaterThan(0));
                    Assert.That(w.Days - w.ExtraDays + (w.IsShort ? w.FullDays - w.Days : 0), Is.EqualTo(w.FullDays));
                    days += w.Days;
                    expected = w.To.AddDays(1);
                }
                var any = new DateTime(2024, 1, 1).AddDays(random.Next(1500));
                Assert.That(PayWindow.OfDay(rules, any).Contains(any));
            }
            TestContext.WriteLine(changes + " changements, " + days + " jours contrôlés, aucun en double, aucun oublié");
        }

        // ------------------------------------------------------------------ the change

        [Test]
        public void TheChange_IsShownDayByDay_AndRefusedInsideAPaidMonth()
        {
            long id = Hire("BENALI", 60000m);
            Pay(id, 2026, 1); Pay(id, 2026, 2);

            IReadOnlyList<PayPeriodStart> starts = _periods.GetStarts(_company);
            Assert.That((starts[0].Month, starts[0].AlreadyPaid), Is.EqualTo((2, true)));
            Assert.That((starts[1].Month, starts[1].AlreadyPaid), Is.EqualTo((3, false)));

            foreach (int month in new[] { 1, 2 })
            {
                Result refused = _periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = month });
                Assert.That(refused.IsFailure);
                TestContext.WriteLine(refused.Error);
                Assert.That(refused.Error, Does.Contain("février 2026").And.Contain("mars 2026").And.Contain("فيفري"));
            }
            Assert.That(_periods.GetChoice(_company).IsCalendar);

            PayPeriodSwitch s = _periods.Preview(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 3 });
            Assert.That(s.Refusal, Is.Null);
            foreach (PayWindow w in new[] { s.Last, s.First, s.Next }) TestContext.WriteLine(w.Month + "/" + w.Year + " : " + D(w.From) + " – " + D(w.To) + " = " + w.Days + " jours");
            Assert.That((s.Last.From, s.Last.To), Is.EqualTo((new DateTime(2026, 2, 1), new DateTime(2026, 2, 28))));
            Assert.That((s.First.From, s.First.To), Is.EqualTo((new DateTime(2026, 3, 1), new DateTime(2026, 3, 14))));
            Assert.That((s.Next.From, s.Next.To), Is.EqualTo((new DateTime(2026, 3, 15), new DateTime(2026, 4, 14))));
            Assert.That(s.DaysCounted, Is.EqualTo(28 + 14 + 31));
            Assert.That(s.DaysTwice + s.DaysMissing, Is.EqualTo(0));

            // A later month: March stays on the old period and is named as still to be paid.
            PayPeriodSwitch later = _periods.Preview(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 4 });
            Assert.That(later.StillToPay.Single().IsCalendarMonth);
            Assert.That(later.StillToPay.Single().Month, Is.EqualTo(3));

            // Changed his mind before paying: back to the calendar month, nothing is left of it.
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 3 }).IsSuccess);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 1, FromYear = 2026, FromMonth = 3 }).IsSuccess);
            using (var c = _factory.CreateOpenConnection()) Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM PayPeriodRules"), Is.EqualTo(0));
        }

        [Test]
        public void TheMonthOfDeclaration_CannotFlipDirectly()
        {
            long id = Hire("BENALI", 60000m);
            Pay(id, 2026, 1);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 2 }).IsSuccess);
            Pay(id, 2026, 2);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, InStartMonth = true, FromYear = 2026, FromMonth = 3 }).IsFailure);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 1, FromYear = 2026, FromMonth = 3 }).IsSuccess);
        }

        /// <summary>The proof of the switch in dinars: 60 000 a month, calendar, change, 15-to-14, and back.</summary>
        [TestCase(ProrationBasis.MonthDays)]
        [TestCase(ProrationBasis.FixedThirtieths)]
        [TestCase(ProrationBasis.WorkingDays)]
        public void AcrossTheSwitch_EveryDayIsPaidExactlyOnce(ProrationBasis basis)
        {
            CompanyWorkCalendar week = _cal.GetSettings(_company);
            week.ProrationBasis = basis;
            Assert.That(_cal.SaveSettings(week).IsSuccess);
            long id = Hire("BENALI", 60000m);

            var slips = new List<(Payslip Slip, PayWindow W)>();
            void Do(int y, int m) { Payslip p = Pay(id, y, m); slips.Add((p, _periods.GetWindow(_company, y, m))); }
            Do(2026, 1); Do(2026, 2);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 3 }).IsSuccess);
            Do(2026, 3); Do(2026, 4); Do(2026, 5);
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 1, FromYear = 2026, FromMonth = 6 }).IsSuccess);
            Do(2026, 6); Do(2026, 7);

            DateTime expected = new DateTime(2026, 1, 1);
            foreach ((Payslip p, PayWindow w) in slips)
            {
                DateTime from = p.CoversFrom ?? w.From, to = p.CoversTo ?? w.To;
                Assert.That(p.CoversFrom.HasValue, Is.EqualTo(!w.IsCalendarMonth), "written only when it is not a calendar month");
                Assert.That(from, Is.EqualTo(expected), "no day twice, no day lost");
                expected = to.AddDays(1);

                decimal extra = p.Details.Where(d => d.LabelFr == StandingPayService.ExtraDaysFr).Sum(d => d.Amount);
                decimal extraDays = p.Details.Where(d => d.LabelFr == StandingPayService.ExtraDaysFr).Sum(d => d.Quantity ?? 0m);
                decimal perDay = Math.Round(60000m / p.WorkableDays.Value, 2, MidpointRounding.AwayFromZero);
                TestContext.WriteLine("Déclaré " + w.Month.ToString("00") + "/" + w.Year + "  " + D(from) + " – " + D(to) + "  " + w.Days + " jours  payé " +
                    p.WorkedDays.ToString("0.##", Fr) + " / " + p.WorkableDays.Value.ToString("0.##", Fr) + (extraDays > 0 ? " + " + extraDays.ToString("0.##", Fr) + " j" : "") +
                    "  brut " + p.SalaireBrut.ToString("N2", Fr) + "  net " + p.NetSalaire.ToString("N2", Fr));

                decimal expectedGross = Math.Round(60000m * p.WorkedDays / p.WorkableDays.Value, 2, MidpointRounding.AwayFromZero) + extraDays * perDay;
                Assert.That(p.SalaireBrut, Is.EqualTo(expectedGross).Within(0.01m));
                if (basis == ProrationBasis.MonthDays)
                {
                    Assert.That(p.WorkedDays + extraDays, Is.EqualTo((decimal)w.Days), "as many days paid as the period has");
                    Assert.That(p.WorkableDays.Value, Is.EqualTo((decimal)w.FullDays));
                }
                Assert.That(extra > 0m, Is.EqualTo(w.IsLong));
            }
            Assert.That(expected, Is.EqualTo(new DateTime(2026, 8, 1)));
            if (basis == ProrationBasis.MonthDays)
                Assert.That(slips.Sum(s => s.Slip.WorkedDays + s.Slip.Details.Where(d => d.LabelFr == StandingPayService.ExtraDaysFr).Sum(d => d.Quantity ?? 0m)),
                    Is.EqualTo((decimal)(expected - new DateTime(2026, 1, 1)).Days));
        }

        // ------------------------------------------------------------------ one full 15-to-14 period

        [Test]
        public void AFullPeriod_CountsItsOwnDays_AndIsDeclaredInOneCalendarMonth()
        {
            Assert.That(_periods.GetStarts(_company).Single().FromTheStart, "no payslip yet: no month in between");
            PayPeriodStart now = _periods.GetStarts(_company).Single();
            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = now.Year, FromMonth = now.Month }).IsSuccess);

            long id = Hire("KACI", 60000m);
            long full = Hire("PLEIN", 60000m);
            // The period declared in March 2026: 15/02 - 14/03 = 28 days. Absences on both sides of the 1st; one before, one after the period.
            foreach (var d in new[] { new DateTime(2026, 2, 12), new DateTime(2026, 2, 16), new DateTime(2026, 3, 9), new DateTime(2026, 3, 16) })
                Assert.That(_attendance.SetDayStatus(id, d, AttendanceStatus.Absent).IsSuccess);
            Assert.That(_attendance.SetDayHours(id, new DateTime(2026, 2, 18), 4m, 0m, false).IsSuccess);
            Assert.That(_attendance.SetDayHours(id, new DateTime(2026, 3, 17), 9m, 0m, false).IsSuccess, "belongs to the next period");
            Assert.That(_loans.Save(new Loan { EmployeeId = id, Type = LoanType.Advance, Principal = 5000m, MonthlyInstallment = 5000m, StartYear = 2026, StartMonth = 3 }).IsSuccess);

            AttendanceSummary a = _attendance.GetMonthlySummary(id, 2026, 3);
            Assert.That(a.AbsentDays, Is.EqualTo(2m));
            Assert.That(a.OvertimeHours, Is.EqualTo(4m));
            Assert.That(a.PaidDays, Is.EqualTo(26m));

            Payslip p = Pay(id, 2026, 3);
            foreach (PayrollDetail d in p.Details.OrderBy(x => x.DisplayOrder)) TestContext.WriteLine(d.LabelFr.PadRight(40) + d.Amount.ToString("N2", Fr).PadLeft(14));
            TestContext.WriteLine("Période " + D(p.CoversFrom.Value) + " – " + D(p.CoversTo.Value) + "  jours " + p.WorkedDays + "/" + p.WorkableDays + "  brut " + p.SalaireBrut.ToString("N2", Fr) + "  CNAS " + p.CnasEmployee.ToString("N2", Fr) + "  IRG " + p.Irg.ToString("N2", Fr) + "  net " + p.NetSalaire.ToString("N2", Fr));
            Assert.That((p.CoversFrom, p.CoversTo), Is.EqualTo(((DateTime?)new DateTime(2026, 2, 15), (DateTime?)new DateTime(2026, 3, 14))));
            Assert.That((p.WorkedDays, p.WorkableDays), Is.EqualTo((26m, (decimal?)28m)));
            decimal overtime = p.Details.Where(d => d.LabelFr.StartsWith("Heures supp", StringComparison.Ordinal)).Sum(d => d.Amount);
            Assert.That(overtime, Is.GreaterThan(0m));
            Assert.That(p.SalaireBrut, Is.EqualTo(Math.Round(60000m * 26m / 28m, 2, MidpointRounding.AwayFromZero) + overtime).Within(0.01m));
            Assert.That(p.Details.Where(d => d.LabelFr.StartsWith("Avance", StringComparison.Ordinal) || LoanLines.IsAdvance(d.LabelFr)).Sum(d => d.Amount), Is.EqualTo(5000m));

            // Declared in March 2026, whole, and only there.
            PayrollJournal march = _close.BuildJournal(_company, 2026, 3);
            Assert.That(march.Problems, Is.Empty);
            Assert.That(march.Rows.Count, Is.EqualTo(2));
            Payslip other = _archive.GetPayslip(march.Rows.Single(r => r.EmployeeId == full).PayslipId);
            Assert.That(march.Totals.Net, Is.EqualTo(p.NetSalaire + other.NetSalaire));
            Assert.That(march.Totals.Cotisable, Is.EqualTo(p.BaseCotisable + other.BaseCotisable));
            TaxTotals tax = _close.BuildTaxTotals(_company, 2026, 3);
            TestContext.WriteLine("Déclaré en mars 2026 : base " + march.Totals.Cotisable.ToString("N2", Fr) + "  CNAS salariés " + march.Totals.CnasEmployee.ToString("N2", Fr) + "  IRG " + march.Totals.Irg.ToString("N2", Fr) + "  net " + march.Totals.Net.ToString("N2", Fr));
            Assert.That(march.Totals.Irg, Is.EqualTo(p.Irg + other.Irg));
            Assert.That(_close.BuildJournal(_company, 2026, 2).IsEmpty && _close.BuildJournal(_company, 2026, 4).IsEmpty);
            Assert.That(tax, Is.Not.Null);

            // The next period takes the 16th and the hours of the 17th - once.
            AttendanceSummary next = _attendance.GetMonthlySummary(id, 2026, 4);
            Assert.That((next.AbsentDays, next.OvertimeHours), Is.EqualTo((1m, 9m)));
        }

        [Test]
        public void HiredInsideAPeriod_IsPaidHisOwnDays()
        {
            _periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2000, FromMonth = 1 });
            long id = Hire("NOUVEAU", 60000m, new DateTime(2026, 3, 1));
            ProrationResult r = _cal.ResolveForPayroll(_company, id, 2026, 3, _attendance.GetMonthlySummary(id, 2026, 3), true);
            Assert.That((r.WorkedDays, r.WorkableDays, r.ExtraDays), Is.EqualTo((14m, 28m, 0m)), "01/03 - 14/03 of 15/02 - 14/03");
        }

        // ------------------------------------------------------------------ the one who changes nothing

        [Test]
        public void APayslipOfTheOldPeriod_IsNotBroughtBackIntoTheNewOne()
        {
            long id = Hire("KACI", 60000m);
            Payslip january = Pay(id, 2026, 1);
            var config = new ConfigurationService(_uow);
            var revision = new PayslipRevisionService(_uow, new PayrollService(_uow, config, new PayrollCalculationEngine(), AccessContext.Unrestricted) { LoanRecorder = _loans }, config, _loans, AccessContext.Unrestricted);
            Assert.That(revision.Cancel(january.Id, "essai").IsSuccess);
            Assert.That(revision.Restore(january.Id).IsSuccess, "same period: comes back as before");
            Assert.That(revision.Cancel(january.Id, "essai").IsSuccess);

            Assert.That(_periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2026, FromMonth = 1 }).IsSuccess);
            Result back = revision.Restore(january.Id);
            Assert.That(back.IsFailure);
            Assert.That(back.ErrorCode, Is.EqualTo("Payslip_Restore_PeriodChanged"));
        }

        [Test]
        public void ACompanyThatNeverTouchesIt_WritesNothingNew()
        {
            long id = Hire("CALME", 60000m);
            Payslip p = Pay(id, 2026, 3);
            Assert.That(p.CoversFrom, Is.Null);
            Assert.That(p.CoversTo, Is.Null);
            Assert.That((p.WorkedDays, p.WorkableDays), Is.EqualTo((31m, (decimal?)31m)));
            using (var c = _factory.CreateOpenConnection()) Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM PayPeriodRules"), Is.EqualTo(0));
        }
    }
}
