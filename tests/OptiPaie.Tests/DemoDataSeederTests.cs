using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Demo dataset — integration test against a real SQLite file. Runs the seeder through
    /// the real module services and asserts the whole interconnected dataset is coherent:
    /// one Algerian company, ~20 employees across 4 departments, contracts (incl. a
    /// near-expiry CDD and an active probation), a full month of attendance, leave in every
    /// state, a completed performance cycle with promotions/rewards, loans at different
    /// stages, assets incl. one under maintenance, training with certificates, and work
    /// certificates. Also proves it never overwrites an existing database.
    /// </summary>
    [TestFixture]
    public sealed class DemoDataSeederTests
    {
        private string _directory;
        private IUnitOfWorkFactory _uowf;

        private ICompanyService _companies;
        private IEmployeeService _employees;
        private IContractService _contracts;
        private IAttendanceService _attendance;
        private ILeaveService _leave;
        private ILoanService _loans;
        private IAssetService _assets;
        private ITrainingService _training;
        private IWorkCertificateService _certificates;
        private IPerformanceService _performance;

        private DemoDataSeeder _seeder;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-demo-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);

            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var connection = factory.CreateOpenConnection())
            {
                new MigrationRunner(connection).Run();
            }

            _uowf = new UnitOfWorkFactory(factory);
            _companies = new CompanyService(_uowf, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(_uowf, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _contracts = new ContractService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _attendance = new AttendanceService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _leave = new LeaveService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _loans = new LoanService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _assets = new AssetService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _training = new TrainingService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _certificates = new WorkCertificateService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _performance = new PerformanceService(_uowf, OptiPaie.Core.Security.AccessContext.Unrestricted);

            _seeder = new DemoDataSeeder(_companies, _employees, _contracts, _attendance, _leave,
                _loans, _assets, _training, _certificates, _performance);
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_directory, true); } catch (IOException) { /* WAL still held */ }
        }

        private long SeedOk()
        {
            Result<long> result = _seeder.Seed();
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(result.Value, Is.GreaterThan(0L));
            return result.Value;
        }

        [Test]
        public void Seed_CreatesTheAlgerianCompanyWithALogo()
        {
            long companyId = SeedOk();

            Company company = _companies.Get(companyId);
            Assert.That(company.NameFr, Is.EqualTo("SARL Atlas Industrie"));
            Assert.That(company.Nif, Is.Not.Empty);
            Assert.That(company.AddressFr, Does.Contain("Blida"));
            Assert.That(company.Logo, Is.Not.Null);
            Assert.That(company.Logo.Length, Is.GreaterThan(200), "a real PNG logo, not an empty box");
        }

        [Test]
        public void Seed_CreatesTwentyEmployeesAcrossFourDepartments()
        {
            long companyId = SeedOk();

            IReadOnlyList<Employee> employees = _employees.GetByCompany(companyId);
            Assert.That(employees.Count, Is.EqualTo(20));

            List<string> departments = employees.Select(e => e.Department).Distinct().OrderBy(d => d).ToList();
            Assert.That(departments, Is.EquivalentTo(new[] { "Administration", "Commercial", "Informatique", "Production" }));

            // Names look real (no placeholder junk).
            Assert.That(employees.Any(e => e.LastNameFr == "BENALI"), Is.True);
            Assert.That(employees.All(e => e.BaseSalary >= 38000m && e.BaseSalary <= 100000m), Is.True, "plausible salaries");
        }

        [Test]
        public void Seed_Contracts_IncludeANearExpiryCddAndAnActiveProbation()
        {
            long companyId = SeedOk();

            Assert.That(_contracts.GetByCompany(companyId).Count, Is.EqualTo(20), "one active contract per employee");

            IReadOnlyList<ContractSummary> expiring = _contracts.GetExpiring(companyId, 30);
            Assert.That(expiring.Count, Is.GreaterThanOrEqualTo(1), "the near-expiry CDD shows in the expiry alert");

            Employee rebai = _employees.GetByCompany(companyId).First(e => e.LastNameFr == "REBAI");
            IReadOnlyList<ContractSummary> rebaiContracts = _contracts.GetByEmployee(rebai.Id);
            Assert.That(rebaiContracts.Count, Is.GreaterThanOrEqualTo(1));
            EmploymentContract probation = _contracts.Get(rebaiContracts[0].ContractId);
            Assert.That(probation.TrialPeriodDays, Is.EqualTo(90), "an active période d'essai");
        }

        [Test]
        public void Seed_FillsAFullMonthOfAttendanceWithVariety()
        {
            long companyId = SeedOk();

            DateTime demoMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-1);
            IReadOnlyList<AttendanceRecord> records = _attendance.GetCompanyMonth(companyId, demoMonth.Year, demoMonth.Month);

            Assert.That(records.Count, Is.GreaterThan(200), "a populated grid, not an empty one");
            List<AttendanceStatus> statuses = records.Select(r => r.Status).Distinct().ToList();
            Assert.That(statuses, Does.Contain(AttendanceStatus.Present));
            Assert.That(statuses.Any(s => s == AttendanceStatus.Absent || s == AttendanceStatus.Late || s == AttendanceStatus.Mission), Is.True);
        }

        [Test]
        public void Seed_LeaveCoversApprovedPendingAndRejected()
        {
            long companyId = SeedOk();

            var all = new List<LeaveRequest>();
            all.AddRange(_leave.GetByCompanyYear(companyId, DateTime.Today.Year));
            all.AddRange(_leave.GetByCompanyYear(companyId, DateTime.Today.Year - 1));
            // the pending requests are dated today + 15 and + 30 days: from mid-December they fall in January
            all.AddRange(_leave.GetByCompanyYear(companyId, DateTime.Today.Year + 1));

            Assert.That(all.Any(r => r.Status == LeaveStatus.Approved), Is.True);
            Assert.That(all.Any(r => r.Status == LeaveStatus.Pending), Is.True);
            Assert.That(all.Any(r => r.Status == LeaveStatus.Rejected), Is.True);
        }

        [Test]
        public void Seed_HasTemplatesFinalisedPeriodsAndBehaviourLog()
        {
            long companyId = SeedOk();

            // department templates in both weighting modes
            var templates = _performance.GetTemplates(companyId);
            Assert.That(templates.Any(t => !t.IsBuiltIn), Is.True, "company department templates seeded");
            Assert.That(templates.Any(t => t.WeightingMode == WeightingMode.Weighted), Is.True);
            Assert.That(templates.Any(t => t.WeightingMode == WeightingMode.Simple), Is.True, "both weighting modes present");

            // finalised periods with every employee evaluated
            var periods = _performance.GetPeriods(companyId);
            Assert.That(periods.Count(p => p.Status == PeriodStatus.Closed), Is.GreaterThanOrEqualTo(2));
            PeriodSummary closed = periods.First(p => p.Status == PeriodStatus.Closed);
            Assert.That(closed.Done, Is.EqualTo(20), "every employee evaluated in a closed period");

            // general report reflects real, non-zero scores (regression guard vs 0/5 bug)
            GeneralReport report = _performance.GetGeneralReport(companyId);
            Assert.That(report.HasData, Is.True);
            Assert.That(report.EvaluatedCount, Is.EqualTo(20));
            Assert.That(report.CompanyAverage, Is.GreaterThan(40m), "seeded evaluations carry realistic scores, not 0");
            Assert.That(report.TopPerformers.Count, Is.GreaterThanOrEqualTo(1));
            Assert.That(report.BestEmployee, Is.Not.Null);

            // continuous behaviour log
            Assert.That(_performance.GetCompanyBehaviors(companyId).Count, Is.GreaterThan(5), "a populated behaviour log");
        }

        [Test]
        public void Seed_LoansAreAtDifferentRepaymentStages()
        {
            long companyId = SeedOk();

            IReadOnlyList<LoanSummary> loans = _loans.GetByCompany(companyId);
            Assert.That(loans.Count, Is.EqualTo(3));

            Employee bouzid = _employees.GetByCompany(companyId).First(e => e.LastNameFr == "BOUZID");
            decimal outstanding = _loans.GetOutstanding(bouzid.Id);
            Assert.That(outstanding, Is.LessThanOrEqualTo(20000m), "the 200 000 DA loan is nearly settled");
            Assert.That(outstanding, Is.GreaterThan(0m));
        }

        [Test]
        public void Seed_AssetsIncludeOneUnderMaintenance()
        {
            long companyId = SeedOk();

            IReadOnlyList<AssetSummary> assets = _assets.GetByCompany(companyId);
            Assert.That(assets.Count, Is.EqualTo(6));
            Assert.That(assets.Any(a => a.Status == AssetStatus.UnderRepair), Is.True, "one asset flagged for maintenance");
            Assert.That(assets.Count(a => a.Status == AssetStatus.Assigned), Is.GreaterThanOrEqualTo(4), "most assets are handed out");
        }

        [Test]
        public void Seed_TrainingAndWorkCertificatesExist()
        {
            long companyId = SeedOk();

            IReadOnlyList<TrainingSummary> sessions = _training.GetByCompany(companyId);
            Assert.That(sessions.Count, Is.EqualTo(3));
            Assert.That(sessions.Any(s => s.Status == TrainingStatus.Completed), Is.True);

            Employee amrani = _employees.GetByCompany(companyId).First(e => e.LastNameFr == "AMRANI");
            Assert.That(_certificates.GetByEmployee(amrani.Id).Count, Is.GreaterThanOrEqualTo(1), "a work certificate is on file");

            // The certificate assembles a real render model (the printable document).
            CertificateSummary cert = _certificates.GetByEmployee(amrani.Id).First();
            CertificateRenderModel render = _certificates.BuildRender(cert.CertificateId);
            Assert.That(render, Is.Not.Null, "the printed work certificate is generatable with real data");
        }

        [Test]
        public void Seed_IsIdempotent_NeverOverwritesAnExistingDatabase()
        {
            long first = SeedOk();

            Result<long> second = _seeder.Seed();
            Assert.That(second.IsSuccess, Is.True);
            Assert.That(second.Value, Is.EqualTo(0L), "a non-empty database is left untouched");
            Assert.That(_companies.GetAll().Count, Is.EqualTo(1), "no duplicate company");
            Assert.That(first, Is.GreaterThan(0L));
        }

        [Test]
        public void EnsureDemo_NeverDeletesRealDataEnteredDuringTrial()
        {
            // A prospect deleted/renamed the demo during the trial and entered THEIR OWN company and
            // employees to evaluate the product. On the next launch (still in trial) EnsureDemo runs
            // again — it must NEVER wipe that real data (it used to soft-delete every company/employee).
            long cid;
            using (IUnitOfWork uow = _uowf.Create())
            {
                uow.BeginTransaction();
                cid = uow.Companies.Insert(new Company { NameFr = "SARL Client Réel", Nif = "111111111111111" });
                uow.Employees.Insert(new Employee
                {
                    CompanyId = cid, LastNameFr = "CLIENT", FirstNameFr = "Réel", Gender = Gender.Male,
                    MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                    HireDate = new DateTime(2020, 1, 1), BaseSalary = 50000m, IsActive = true
                });
                uow.Commit();
            }

            Assert.That(_seeder.HasDemoCompany(), Is.False);

            Result<long> r = _seeder.EnsureDemo();
            Assert.That(r.IsSuccess, Is.True, r.Error);

            IReadOnlyList<Company> companies = _companies.GetAll();
            Assert.That(companies.Any(c => c.NameFr == "SARL Client Réel"), Is.True, "the prospect's real company must survive");
            Assert.That(companies.Any(c => c.NameFr == "SARL Atlas Industrie"), Is.False, "the demo is NOT seeded over real data");
            Assert.That(_employees.GetByCompany(cid, true).Count, Is.EqualTo(1), "the prospect's employee must survive");
        }
    }
}
