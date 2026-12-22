using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Licensing;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// The central notification engine. Seeds an expiring contract, a pending leave and a
    /// training starting this week, then asserts the ranked alert list surfaces them with
    /// the right severity and navigation target — through the real services on real SQLite.
    /// </summary>
    [TestFixture]
    public sealed class NotificationServiceTests
    {
        private string _directory;
        private IUnitOfWorkFactory _uow;
        private INotificationService _notifications;

        private ICompanyService _companies;
        private IEmployeeService _employees;
        private IContractService _contracts;
        private ILeaveService _leave;
        private ITrainingService _training;

        private long _companyId;
        private long _employeeId;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-notif-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            _companies = new CompanyService(_uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _contracts = new ContractService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _leave = new LeaveService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _training = new TrainingService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _notifications = new NotificationService(_companies, _employees, _contracts, _leave, _training,
                new PerformanceService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted));

            _companyId = _companies.Create(new Company { NameFr = "SARL Test", Nif = "000000000000000" }).Value;
            _employeeId = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = "BENALI", FirstNameFr = "Karim",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdd, HireDate = new DateTime(2022, 1, 1), BaseSalary = 60000m, IsActive = true
            }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_directory, true); } catch (IOException) { }
        }

        [Test]
        public void GetNotifications_SurfacesUrgentContractExpiry()
        {
            long c = _contracts.Save(new EmploymentContract
            {
                EmployeeId = _employeeId, Type = ContractType.Cdd, BaseSalary = 60000m, Position = "X",
                StartDate = DateTime.Today.AddMonths(-6), EndDate = DateTime.Today.AddDays(3)
            }).Value;
            _contracts.Activate(c);

            var n = _notifications.GetNotifications(_companyId, 30);

            var contract = n.FirstOrDefault(x => x.Kind == "contract");
            Assert.That(contract, Is.Not.Null);
            Assert.That(contract.Severity, Is.EqualTo(NotificationSeverity.Urgent), "ending in 3 days is urgent");
            Assert.That(contract.ModuleKey, Is.EqualTo(ModuleKeys.Contracts));
            Assert.That(contract.Title, Does.Contain("BENALI"));
        }

        [Test]
        public void GetNotifications_SurfacesPendingLeaveAndUpcomingTraining()
        {
            DateTime start = NextSunday();
            _leave.Save(new LeaveRequest { EmployeeId = _employeeId, Type = LeaveType.Annual, StartDate = start, EndDate = start.AddDays(1) });
            _training.Save(new TrainingSession { CompanyId = _companyId, Title = "Sécurité", StartDate = DateTime.Today.AddDays(3) });

            var n = _notifications.GetNotifications(_companyId, 30);

            Assert.That(n.Any(x => x.Kind == "leave" && x.Severity == NotificationSeverity.Warning), Is.True);
            Assert.That(n.Any(x => x.Kind == "training" && x.ModuleKey == ModuleKeys.Training), Is.True);
        }

        [Test]
        public void On_28_December_a_leave_request_starting_in_January_rings_the_bell()
        {
            // Pinned date: from 1.38 to 1.67 the bell read only the current year, so between ~22 and 31 December a request
            // for early January was not shown. The date is fixed so this test holds whatever day it runs.
            ((NotificationService)_notifications).Today = () => new DateTime(2026, 12, 28);
            var r = _leave.Save(new LeaveRequest { EmployeeId = _employeeId, Type = LeaveType.Annual, StartDate = new DateTime(2027, 1, 3), EndDate = new DateTime(2027, 1, 4) });
            Assert.That(r.IsSuccess, r.Error);

            var n = _notifications.GetNotifications(_companyId, 30);

            Assert.That(n.Any(x => x.Kind == "leave"), Is.True, "the January request is in the bell on 28 December");
        }

        [Test]
        public void In_an_Arabic_program_the_bell_speaks_Arabic()
        {
            ((NotificationService)_notifications).IsArabic = () => true;
            long c = _contracts.Save(new EmploymentContract
            {
                EmployeeId = _employeeId, Type = ContractType.Cdd, BaseSalary = 60000m, Position = "X",
                StartDate = DateTime.Today.AddMonths(-6), EndDate = DateTime.Today.AddDays(3)
            }).Value;
            _contracts.Activate(c);
            DateTime start = NextSunday();
            _leave.Save(new LeaveRequest { EmployeeId = _employeeId, Type = LeaveType.Annual, StartDate = start, EndDate = start.AddDays(1) });
            _training.Save(new TrainingSession { CompanyId = _companyId, Title = "HSE", StartDate = DateTime.Today.AddDays(3) });

            var n = _notifications.GetNotifications(_companyId, 30);

            Assert.That(n.Select(x => x.Kind), Is.SupersetOf(new[] { "contract", "leave", "training" }));
            foreach (Notification x in n)
            {
                string words = (x.Title + " " + x.Detail).Replace("BENALI", "").Replace("Karim", "").Replace("HSE", "").Replace("CDD", "");
                Assert.That(System.Text.RegularExpressions.Regex.IsMatch(words, "[A-Za-zÀ-ÿ]{2,}"), Is.False, x.Title + " | " + x.Detail);
            }
        }

        [Test]
        public void GetNotifications_RanksUrgentFirst()
        {
            long c = _contracts.Save(new EmploymentContract
            {
                EmployeeId = _employeeId, Type = ContractType.Cdd, BaseSalary = 60000m, Position = "X",
                StartDate = DateTime.Today.AddMonths(-6), EndDate = DateTime.Today.AddDays(2)
            }).Value;
            _contracts.Activate(c);
            _training.Save(new TrainingSession { CompanyId = _companyId, Title = "Info", StartDate = DateTime.Today.AddDays(5) });

            var n = _notifications.GetNotifications(_companyId, 30);

            Assert.That(n.Count, Is.GreaterThanOrEqualTo(2));
            Assert.That(n[0].Severity, Is.EqualTo(NotificationSeverity.Urgent), "the most urgent alert is first");
        }

        [Test]
        public void GetNotifications_QuietWhenNothingIsDue()
        {
            Assert.That(_notifications.GetNotifications(_companyId, 30).Count, Is.EqualTo(0));
        }

        [Test]
        public void GetNotifications_WithoutACompany_Throws()
        {
            Assert.That(() => _notifications.GetNotifications(0), Throws.TypeOf<ArgumentOutOfRangeException>());
            Assert.That(() => _notifications.GetNotifications(-1), Throws.TypeOf<ArgumentOutOfRangeException>());
        }

        [Test]
        public void GetNotifications_ShowsOnlyTheActiveCompany_NeverAnother()
        {
            // Company A: an urgent expiring contract for BENALI.
            long ca = _contracts.Save(new EmploymentContract
            {
                EmployeeId = _employeeId, Type = ContractType.Cdd, BaseSalary = 60000m, Position = "X",
                StartDate = DateTime.Today.AddMonths(-6), EndDate = DateTime.Today.AddDays(3)
            }).Value;
            _contracts.Activate(ca);

            // Company B: its own employee HADDAD with an urgent expiring contract + pending leave.
            long companyB = _companies.Create(new Company { NameFr = "SARL Autre", Nif = "111111111111111" }).Value;
            long empB = _employees.Create(new Employee
            {
                CompanyId = companyB, LastNameFr = "HADDAD", FirstNameFr = "Nabil",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdd, HireDate = new DateTime(2021, 1, 1), BaseSalary = 55000m, IsActive = true
            }).Value;
            long cb = _contracts.Save(new EmploymentContract
            {
                EmployeeId = empB, Type = ContractType.Cdd, BaseSalary = 55000m, Position = "Y",
                StartDate = DateTime.Today.AddMonths(-6), EndDate = DateTime.Today.AddDays(3)
            }).Value;
            _contracts.Activate(cb);
            DateTime start = NextSunday();
            _leave.Save(new LeaveRequest { EmployeeId = empB, Type = LeaveType.Annual, StartDate = start, EndDate = start.AddDays(1) });

            var bellA = _notifications.GetNotifications(_companyId, 30);
            var bellB = _notifications.GetNotifications(companyB, 30);

            // Company A's bell shows BENALI only — never HADDAD (company B's employee).
            Assert.That(bellA.Any(n => n.Title.Contains("BENALI")), Is.True);
            Assert.That(bellA.Any(n => n.Title.Contains("HADDAD")), Is.False,
                "company B's employee must NEVER appear in company A's bell");

            // Company B's bell shows HADDAD only — never BENALI.
            Assert.That(bellB.Any(n => n.Title.Contains("HADDAD")), Is.True);
            Assert.That(bellB.Any(n => n.Title.Contains("BENALI")), Is.False,
                "company A's employee must NEVER appear in company B's bell");
        }

        private static DateTime NextSunday()
        {
            var d = DateTime.Today.AddDays(7);
            while (d.DayOfWeek != DayOfWeek.Sunday) d = d.AddDays(1);
            return d;
        }
    }
}
