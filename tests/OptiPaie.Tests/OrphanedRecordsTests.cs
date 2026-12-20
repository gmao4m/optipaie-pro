using System;
using System.IO;
using System.Linq;
using Dapper;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.50.0 — no record is ever left behind by a deletion. An employee with any history cannot be
    /// deleted (exit date instead); migration 0050 retires what older versions left behind, without
    /// touching payslips.
    /// </summary>
    [TestFixture]
    public sealed class OrphanedRecordsTests
    {
        private string _directory;
        private SqliteConnectionFactory _factory;
        private IEmployeeService _employees;
        private IContractService _contracts;
        private LoanService _loans;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-orphans-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            SqliteTypeHandlers.Register();
            _factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var c = _factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            IUnitOfWorkFactory uow = new UnitOfWorkFactory(_factory);
            var companies = new CompanyService(uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _contracts = new ContractService(uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _loans = new LoanService(uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _companyId = companies.Create(new Company { NameFr = "SARL Orphelins", Nif = "000000000000008" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_directory, true); } catch { }
        }

        private long Hire(string name)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = name, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 40000m, IsActive = true
            }).Value;
            _contracts.CreateDraftFromEmployee(id);
            return id;
        }

        [Test]
        public void EmployeeWithOnlyAnAdvance_IsDeleted_TheAdvanceIsNeverLeftBehind()
        {
            long id = Hire("MOHAMED");
            Assert.That(_loans.Save(new Loan { EmployeeId = id, Type = LoanType.Advance, Principal = 1000m, MonthlyInstallment = 1000m, StartYear = 2026, StartMonth = 7 }).IsSuccess);

            var r = _employees.Delete(id);
            Assert.That(r.IsSuccess, Is.True, "1.67.0: a delete always deletes");
            Assert.That(_employees.Get(id), Is.Null);
            Assert.That(_loans.GetByCompany(_companyId), Is.Empty);
            using (var c = _factory.CreateOpenConnection())
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Loans"), Is.EqualTo(0));
        }

        [Test]
        public void EmployeeCreatedByMistake_IsDeleted_WithItsDraftContract()
        {
            long id = Hire("ERREUR");
            Assert.That(_employees.Delete(id).IsSuccess, Is.True);
            using (var c = _factory.CreateOpenConnection())
            {
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM EmploymentContracts WHERE EmployeeId = @id AND IsDeleted = 0", new { id }), Is.EqualTo(0),
                    "the draft made with the employee does not stay behind");
            }
        }

        [Test]
        public void Migration0050_RetiresWhatADeletionLeftBehind_ButNeverAPayslip()
        {
            long id = Hire("MOHAMED");
            long keep = Hire("BENALI");
            _loans.Save(new Loan { EmployeeId = id, Type = LoanType.Loan, Principal = 1000m, MonthlyInstallment = 1000m, StartYear = 2026, StartMonth = 7 });
            _loans.Save(new Loan { EmployeeId = keep, Type = LoanType.Loan, Principal = 5000m, MonthlyInstallment = 1000m, StartYear = 2026, StartMonth = 7 });
            using (var c = _factory.CreateOpenConnection())
            {
                // The old path (before 1.33.0): the employee row alone was marked deleted.
                c.Execute("INSERT INTO LeaveRequests (EmployeeId, Type, StartDate, EndDate, Days, Status, Reason, CreatedAtUtc, IsDeleted) " +
                          "SELECT @id, 1, '2026-07-01', '2026-07-02', 2, 1, 'x', '2026-07-01', 0", new { id });
                c.Execute("UPDATE Employees SET IsDeleted = 1 WHERE Id = @id", new { id });
                long payslipsBefore = c.ExecuteScalar<long>("SELECT COUNT(*) FROM Payslips");

                string sql = File.ReadAllText(Path.Combine(RepoRoot(), "src", "OptiPaie.Data", "Sql", "Migrations", "0050_RetireOrphanedRows.sql"));
                c.Execute(sql);

                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Loans WHERE EmployeeId = @id AND IsDeleted = 0", new { id }), Is.EqualTo(0));
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM LeaveRequests WHERE EmployeeId = @id AND IsDeleted = 0", new { id }), Is.EqualTo(0));
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Loans WHERE EmployeeId = @keep AND IsDeleted = 0", new { keep }), Is.EqualTo(1), "a live employee is not touched");
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM AuditLog WHERE EntityType = 'Loan' AND Summary LIKE '%employé supprimé%'"), Is.EqualTo(1), "each retired loan is written down");
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Payslips"), Is.EqualTo(payslipsBefore));
            }

            Assert.That(_loans.GetByCompany(_companyId).Sum(l => l.Outstanding), Is.EqualTo(5000m));
        }

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "OptiPaie.sln"))) d = d.Parent;
            return d.FullName;
        }
    }
}
