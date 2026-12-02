using System;
using System.IO;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.Documents;
using OptiPaie.Services.Validation;
using QuestPDF.Fluent;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.50.0 — « Préavis (jours) »: one field on the contract, empty by default, never computed; the
    /// termination keeps the notice of that exit; the end-of-service paper prints it only when filled.
    /// </summary>
    [TestFixture]
    public sealed class NoticePeriodTests
    {
        private string _directory;
        private IContractService _contracts;
        private IEmployeeService _employees;
        private long _employeeId;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-notice-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            IUnitOfWorkFactory uow = new UnitOfWorkFactory(factory);
            var companies = new CompanyService(uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _contracts = new ContractService(uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            long companyId = companies.Create(new Company { NameFr = "SARL Préavis", Nif = "000000000000009" }).Value;
            _employeeId = _employees.Create(new Employee
            {
                CompanyId = companyId, LastNameFr = "SLIMANI", FirstNameFr = "Ryad", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 68000m, IsActive = true
            }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_directory, true); } catch { }
        }

        [Test]
        public void Notice_IsEmptyByDefault_StoredWhenTyped_KeptOnAContractInForce()
        {
            long id = _contracts.CreateDraftFromEmployee(_employeeId).Value;
            Assert.That(_contracts.Get(id).NoticeDays, Is.Null, "no default value");

            EmploymentContract c = _contracts.Get(id);
            c.NoticeDays = 30;
            Assert.That(_contracts.Save(c).IsSuccess, Is.True);
            Assert.That(_contracts.Get(id).NoticeDays, Is.EqualTo(30));

            Assert.That(_contracts.Activate(id).IsSuccess, Is.True);
            EmploymentContract inForce = _contracts.Get(id);
            inForce.NoticeDays = 15;
            Assert.That(_contracts.Save(inForce).IsSuccess, Is.True, "information, not a term: editable on a contract in force");
            Assert.That(_contracts.Get(id).NoticeDays, Is.EqualTo(15));

            inForce = _contracts.Get(id);
            inForce.NoticeDays = -1;
            Assert.That(_contracts.Save(inForce).IsFailure, Is.True, "only a number of days");
        }

        [Test]
        public void Termination_KeepsTheNoticeOfThatExit_OrTheContractsWhenNotGiven()
        {
            long id = _contracts.CreateDraftFromEmployee(_employeeId).Value;
            EmploymentContract c = _contracts.Get(id);
            c.NoticeDays = 30;
            _contracts.Save(c);
            _contracts.Activate(id);

            Assert.That(_contracts.Terminate(id, new DateTime(2026, 10, 31), "Démission", 45).IsSuccess, Is.True);
            Assert.That(_contracts.Get(id).NoticeDays, Is.EqualTo(45), "edited for this one exit");
            Assert.That(_contracts.Get(id).Status, Is.EqualTo(ContractStatus.Terminated));
        }

        [Test]
        public void Termination_WithAnEmptyNotice_LeavesItEmpty()
        {
            long id = _contracts.CreateDraftFromEmployee(_employeeId).Value;
            _contracts.Activate(id);
            Assert.That(_contracts.Terminate(id, new DateTime(2026, 10, 31), "Démission", null).IsSuccess, Is.True);
            Assert.That(_contracts.Get(id).NoticeDays, Is.Null);
        }

        [Test]
        public void Paper_WithAndWithoutNotice_FrenchAndArabic_Generate()
        {
            var s = new FinalSettlement
            {
                EmployeeName = "SLIMANI Ryad", ExitDate = new DateTime(2026, 10, 31), Acquired = 25m, Taken = 0m,
                RemainingDays = 25m, MonthlySalary = 68000m, DailyRate = 68000m / 30m, Amount = 56666.67m
            };
            foreach (bool arabic in new[] { false, true })
            {
                foreach (int? notice in new int?[] { 30, null })
                {
                    string path = Path.Combine(_directory, "paper-" + arabic + "-" + (notice.HasValue ? "30" : "none") + ".pdf");
                    var doc = new LeaveSettlementDocument(s, "SARL Atlas Industrie", null, arabic, notice);
                    Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
                    Assert.That(new FileInfo(path).Length, Is.GreaterThan(500));
                }
            }
        }
    }
}
