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
    /// 1.59.0 « Semaine de travail par employé »: 30 employees, the company works Sunday-Thursday, 10 of them
    /// also work Saturday (given in ONE action). A full month (January 2026) through the real services on a
    /// temporary database: the 20 who do not work Saturday lose nothing, even when an « absent » lands on their
    /// Saturday; the report counts each against his own week; one of the 20 who came on a Saturday is paid it
    /// as rest-day work. The engine is never touched.
    /// </summary>
    [TestFixture]
    public sealed class WorkWeekPerEmployeeTests
    {
        private const int Year = 2026;
        private const int Month = 1; // Saturdays 3, 10, 17, 24, 31 - Fridays 2, 9, 16, 23, 30

        private static readonly int[] Saturdays = { 3, 10, 17, 24, 31 };

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private AttendanceService _attendance;
        private PayrollService _payroll;
        private ArchiveService _archive;
        private WorkCalendarService _cal;
        private BatchPayrollService _batch;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-week-" + Guid.NewGuid().ToString("N"));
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
            var standing = new StandingPayService(_uow, _attendance, _cal, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(_uow, AccessContext.Unrestricted), _attendance, _payroll,
                _contracts, _archive, _ => true, AccessContext.Unrestricted, _cal, standing);

            _companyId = companies.Create(new Company { NameFr = "SARL Semaine", Nif = "000000000000000" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long AddEmployee(string last, decimal salary)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            long contractId = _contracts.CreateDraftFromEmployee(id).Value;
            _contracts.Activate(contractId);
            return id;
        }

        /// <summary>Sunday-Thursday + Saturday (index = DayOfWeek, Sunday = 0).</summary>
        private static bool[] SundayToThursdayAndSaturday() => new[] { true, true, true, true, true, false, true };

        private decimal Net(long employeeId) => _payroll.Preview(_batch.BuildRequest(_companyId, employeeId, Year, Month)).Totals.NetSalaire;

        [Test]
        public void TenWorkSaturday_TwentyDoNot_TheTwentyLoseNothing_TheReportIsRight_AndASaturdayWorkedIsPaid()
        {
            var saturdayTen = new List<long>();
            var otherTwenty = new List<long>();
            for (int i = 0; i < 10; i++) saturdayTen.Add(AddEmployee("SAMEDI" + i.ToString("00"), 40000m));
            for (int i = 0; i < 20; i++) otherTwenty.Add(AddEmployee("SEMAINE" + i.ToString("00"), 40000m));

            // Nothing entered yet: everybody is paid his full month.
            decimal fullNet = Net(otherTwenty[0]);
            Assert.That(saturdayTen.Concat(otherTwenty).Select(Net).Distinct().Single(), Is.EqualTo(fullNet));

            // ONE action gives the ten their week.
            Assert.That(_employees.SetWorkWeek(_companyId, saturdayTen, SundayToThursdayAndSaturday()).IsSuccess);
            foreach (long id in saturdayTen)
            {
                Employee e = _employees.Get(id);
                Assert.That(e.UsesOwnSchedule, Is.True);
                Assert.That(e.SchedSat && !e.SchedFri && e.SchedSun, Is.True);
            }
            Assert.That(otherTwenty.All(id => !_employees.Get(id).UsesOwnSchedule), Is.True, "the twenty keep the company's week");

            // A time clock with no punch, or a hurried clerk, marks EVERY Saturday « absent » for everybody.
            foreach (long id in saturdayTen.Concat(otherTwenty))
                foreach (int d in Saturdays)
                    Assert.That(_attendance.SetDayStatus(id, new DateTime(Year, Month, d), AttendanceStatus.Absent).IsSuccess);

            // The twenty: Saturday is their rest day - no dinar lost, no absence counted.
            foreach (long id in otherTwenty)
            {
                AttendanceSummary s = _attendance.GetMonthlySummary(id, Year, Month);
                Assert.That(s.DeductibleAbsenceDays, Is.EqualTo(0m), "a rest-day « absent » is no absence");
                Assert.That(s.OffDayAbsencesIgnored, Is.EqualTo(5));
                Assert.That(Net(id), Is.EqualTo(fullNet), "the twenty lose nothing");
            }

            // The ten: Saturday is a working day for them - five real absences.
            foreach (long id in saturdayTen)
            {
                Assert.That(_attendance.GetMonthlySummary(id, Year, Month).DeductibleAbsenceDays, Is.EqualTo(5m));
                Assert.That(Net(id), Is.LessThan(fullNet), "an absence on HIS working day is deducted");
            }

            // Now the real month: the ten came every Saturday (the wrong marks are removed)...
            foreach (long id in saturdayTen)
                foreach (int d in Saturdays)
                    Assert.That(_attendance.SetDayStatus(id, new DateTime(Year, Month, d), AttendanceStatus.Present).IsSuccess);

            // ...one of the ten missed Saturday 17...
            long missed = saturdayTen[3];
            Assert.That(_attendance.SetDayStatus(missed, new DateTime(Year, Month, 17), AttendanceStatus.Absent).IsSuccess);

            // ...and one of the twenty came in on Saturday 24 for 8 hours (his rest day = rest-day work).
            long cameIn = otherTwenty[7];
            Assert.That(_attendance.SetDayHours(cameIn, new DateTime(Year, Month, 24), 8m, 0m, true).IsSuccess);
            PaidHours h = _attendance.GetPaidHours(cameIn, Year, Month, _cal.GetHolidayDates(_companyId, Year, Month));
            Assert.That(h.RestDayHours, Is.EqualTo(8m));

            // The full month run.
            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            Assert.That(run.Results.Count, Is.EqualTo(30));
            Assert.That(run.Results.All(r => r.Outcome == BatchOutcome.Succeeded), Is.True,
                string.Join(" | ", run.Results.Where(r => r.Outcome != BatchOutcome.Succeeded).Select(r => r.Message)));

            Dictionary<long, Payslip> slips = run.Results.ToDictionary(r => r.EmployeeId, r => _archive.GetPayslip(r.PayslipId));
            decimal restLine(Payslip p) => p.Details.Where(d => d.LabelFr.StartsWith("Jour de repos travaillé", StringComparison.Ordinal)).Sum(d => d.Amount);

            foreach (long id in otherTwenty.Where(x => x != cameIn))
            {
                Assert.That(slips[id].NetSalaire, Is.EqualTo(fullNet), "the twenty: full month, nothing lost");
                Assert.That(restLine(slips[id]), Is.EqualTo(0m));
            }
            foreach (long id in saturdayTen.Where(x => x != missed))
                Assert.That(slips[id].NetSalaire, Is.EqualTo(fullNet), "the ten who came every Saturday: full month");

            Assert.That(slips[missed].NetSalaire, Is.LessThan(fullNet), "one real absence on his Saturday");

            decimal unit = Math.Round(Math.Round(40000m / 173.33m, 2) * 2m, 2); // rest day +100 %
            Assert.That(restLine(slips[cameIn]), Is.EqualTo(8m * unit), "his Saturday is paid as rest-day work");
            Assert.That(slips[cameIn].NetSalaire, Is.GreaterThan(fullNet));

            // The report: each one against his own week.
            Dictionary<long, PayrollReviewRow> report = _batch.BuildReview(_companyId, Year, Month).ToDictionary(r => r.EmployeeId);
            foreach (long id in otherTwenty) Assert.That(report[id].Absent, Is.EqualTo(0m), "twenty: no absence");
            foreach (long id in saturdayTen.Where(x => x != missed)) Assert.That(report[id].Absent, Is.EqualTo(0m));
            Assert.That(report[missed].Absent, Is.EqualTo(1m), "the one Saturday he missed");
            Assert.That(report[missed].Deduction, Is.GreaterThan(0m));
            Assert.That(otherTwenty.Concat(saturdayTen).Where(x => x != missed).All(id => report[id].Deduction == 0m), Is.True);

            TestContext.WriteLine("full net {0} | missed one Saturday {1} | came in Saturday 24: {2} (rest line {3})",
                fullNet, slips[missed].NetSalaire, slips[cameIn].NetSalaire, restLine(slips[cameIn]));
        }

        [Test]
        public void TheWeek_EqualToTheCompanys_IsStoredAsLikeTheCompany_AndTheRefusalsAreInWords()
        {
            long a = AddEmployee("A", 40000m), b = AddEmployee("B", 40000m);
            Assert.That(_employees.SetWorkWeek(_companyId, new[] { a, b }, SundayToThursdayAndSaturday()).IsSuccess);
            Assert.That(_employees.Get(a).UsesOwnSchedule, Is.True);

            // The company's own week = back to « comme l'entreprise ».
            Assert.That(_employees.SetWorkWeek(_companyId, new[] { a }, new[] { true, true, true, true, true, false, false }).IsSuccess);
            Assert.That(_employees.Get(a).UsesOwnSchedule, Is.False);
            Assert.That(_employees.SetWorkWeek(_companyId, new[] { b }, null).IsSuccess);
            Assert.That(_employees.Get(b).UsesOwnSchedule, Is.False);

            OptiPaie.Core.Primitives.Result none = _employees.SetWorkWeek(_companyId, new long[0], SundayToThursdayAndSaturday());
            Assert.That(none.IsFailure && none.ErrorCode == "Employee_WeekNoneSelected", Is.True);
            OptiPaie.Core.Primitives.Result noDay = _employees.SetWorkWeek(_companyId, new[] { a }, new bool[7]);
            Assert.That(noDay.IsFailure && noDay.ErrorCode == "Employee_WeekNoDay", Is.True);
        }

        [Test]
        public void ALeaveOnARestDay_StillCountsAsBefore_OnlyPlainAbsencesAreIgnored()
        {
            long a = AddEmployee("CONGE", 40000m);
            // A plain absent on Friday 9 (company rest day) is ignored...
            _attendance.SetDayStatus(a, new DateTime(Year, Month, 9), AttendanceStatus.Absent);
            Assert.That(_attendance.GetMonthlySummary(a, Year, Month).DeductibleAbsenceDays, Is.EqualTo(0m));
            // ...an absent on Monday 5 (his working day) is not.
            _attendance.SetDayStatus(a, new DateTime(Year, Month, 5), AttendanceStatus.Absent);
            Assert.That(_attendance.GetMonthlySummary(a, Year, Month).DeductibleAbsenceDays, Is.EqualTo(1m));
        }
    }
}
