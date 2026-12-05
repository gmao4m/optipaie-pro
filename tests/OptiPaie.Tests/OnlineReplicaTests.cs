using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Online;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Data.Online;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>1.54.0: an online user's save reaches the administrator's data once, whole, or not at all.</summary>
    [TestFixture]
    public sealed class OnlineReplicaTests
    {
        private string _dir;
        private SqliteConnectionFactory _admin, _online;
        private EmployeeService _adminEmployees, _onlineEmployees;
        private long _company, _employee;
        private Gate _gate;

        private sealed class Gate : IReplicaGate
        {
            public SqliteConnectionFactory Admin; public bool Refuse; public int Calls; public byte[] Last;
            public void Submit(byte[] changes)
            {
                Calls++; Last = changes;
                if (Refuse) throw new SectionBusyException(SectionBusyReason.OtherUser, "Karim");
                using (SQLiteConnection c = Admin.CreateOpenConnection())
                    if (!ReplicaChanges.Apply(c, changes)) throw new SectionBusyException(SectionBusyReason.DataRefreshed);
            }
        }

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-154-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _admin = Open("admin.db");
            _online = Open("online.db");
            var uow = new UnitOfWorkFactory(_admin);
            _company = new CompanyService(uow, new CompanyValidator(), AccessContext.Unrestricted).Create(new Company { NameFr = "ATLAS", Nif = "1" }).Value;
            _adminEmployees = new EmployeeService(uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _employee = _adminEmployees.Create(Emp("BENALI", 50000m)).Value;
            Refresh(UserRole.Admin);
            _gate = new Gate { Admin = _admin };
            _online.ReplicaGate = _gate;
            _onlineEmployees = new EmployeeService(new UnitOfWorkFactory(_online), new EmployeeValidator(), AccessContext.Unrestricted);
        }

        [TearDown]
        public void TearDown() { SQLiteConnection.ClearAllPools(); try { Directory.Delete(_dir, true); } catch { } }

        private SqliteConnectionFactory Open(string name)
        {
            var f = new SqliteConnectionFactory(Path.Combine(_dir, name));
            using (SQLiteConnection c = f.CreateOpenConnection()) new MigrationRunner(c).Run();
            return f;
        }

        private string Refresh(UserRole role)
        {
            string p = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".db");
            ReplicaCopy.Create(_admin, p, role, true);
            ReplicaCopy.Install(p, _online);
            return p;
        }

        private sealed class Silent : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { } public void Warn(string m) { }
            public void Error(string m) { } public void Error(string m, Exception e) { }
        }

        private Employee Emp(string name, decimal salary) => new Employee
        {
            CompanyId = _company, LastNameFr = name, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = salary, IsActive = true
        };

        private static object Scalar(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return q.ExecuteScalar(); }
        }

        [Test]
        public void A_save_on_the_online_pc_is_the_same_on_the_admin_pc()
        {
            long id = _onlineEmployees.Create(Emp("NOUVEAU", 40000m)).Value;
            Assert.That(_gate.Calls, Is.GreaterThan(0));
            Assert.That(_adminEmployees.Get(id).LastNameFr, Is.EqualTo("NOUVEAU"));
            Employee e = _onlineEmployees.Get(_employee);
            e.BaseSalary = 55000m;
            Assert.That(_onlineEmployees.Update(e).IsSuccess, Is.True);
            Assert.That(_adminEmployees.Get(_employee).BaseSalary, Is.EqualTo(55000m));
        }

        [Test]
        public void A_refused_save_writes_nothing_anywhere()
        {
            _gate.Refuse = true;
            Assert.Throws<SectionBusyException>(() => _onlineEmployees.Create(Emp("REFUSE", 1m)));
            Assert.That(_adminEmployees.GetByCompany(_company).Count, Is.EqualTo(1));
            Assert.That(_onlineEmployees.GetByCompany(_company).Count, Is.EqualTo(1));
        }

        [Test]
        public void The_same_save_sent_twice_is_applied_once()
        {
            _onlineEmployees.Create(Emp("UNE FOIS", 1m));
            using (SQLiteConnection c = _admin.CreateOpenConnection()) Assert.That(ReplicaChanges.Apply(c, _gate.Last), Is.False);
            Assert.That(_adminEmployees.GetByCompany(_company).Count, Is.EqualTo(2));
        }

        [Test]
        public void A_save_made_from_old_data_is_refused()
        {
            Employee a = _adminEmployees.Get(_employee);
            a.BaseSalary = 60000m;
            _adminEmployees.Update(a);
            Employee e = _onlineEmployees.Get(_employee);
            e.BaseSalary = 70000m;
            Assert.Throws<SectionBusyException>(() => _onlineEmployees.Update(e));
            Assert.That(_adminEmployees.Get(_employee).BaseSalary, Is.EqualTo(60000m));
        }

        [Test]
        public void Only_the_changed_rows_travel_afterwards()
        {
            string before = Refresh(UserRole.Admin);
            _adminEmployees.Create(Emp("ENSUITE", 2m));
            string after = Path.Combine(_dir, "after.db");
            ReplicaCopy.Create(_admin, after, UserRole.Admin, false);
            byte[] d = ReplicaCopy.Difference(before, after);
            Assert.That(d.Length, Is.LessThan(5000));
            ReplicaCopy.ApplyDifference(_online, d);
            Assert.That(_onlineEmployees.GetByCompany(_company).Count, Is.EqualTo(2));
            Assert.That(ReplicaCopy.Difference(after, after), Is.Null);
        }

        [Test]
        public void What_a_role_may_not_open_never_leaves_the_admin_pc()
        {
            string p = Refresh(UserRole.ReadOnly);
            Assert.That(_onlineEmployees.Get(_employee).BaseSalary, Is.EqualTo(0m));
            Assert.That(File.ReadAllText(p), Does.Not.Contain("50000"));
            Assert.That(Scalar(_online, "SELECT COUNT(*) FROM LicenseState"), Is.EqualTo(0L));
            Assert.That(_adminEmployees.Get(_employee).BaseSalary, Is.EqualTo(50000m));
        }

        [Test]
        public void Audit_lines_never_block_a_save()
        {
            var audit = new AuditService(new UnitOfWorkFactory(_online), new Silent());
            new AuditService(new UnitOfWorkFactory(_admin), new Silent()).Record("Employee", _employee, OptiPaie.Core.Auditing.AuditAction.Updated, "admin line", null, null);
            audit.Record("Employee", _employee, OptiPaie.Core.Auditing.AuditAction.Updated, "online line", null, null);
            Assert.That(Scalar(_admin, "SELECT COUNT(*) FROM AuditLog WHERE Summary IN ('admin line','online line')"), Is.EqualTo(2L));
        }
    }
}
