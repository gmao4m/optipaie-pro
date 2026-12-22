using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Threading;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Data.Online;
using OptiPaie.Data.Sync;
using OptiPaie.Services;
using OptiPaie.Services.Online.Sync;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.68.0: an office and its online users, each with its own database file, linked only by the relay (in memory, with
    /// the server's rules). Everything goes through the program's real save path: services → unit of work → change log.
    /// </summary>
    public sealed class SyncRig : IDisposable
    {
        public sealed class Silent : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { } public void Warn(string m) { }
            public void Error(string m) { } public void Error(string m, Exception e) { }
        }

        private static readonly Func<byte[], byte[]> Same = b => b;

        public sealed class MemberGate : IChangeLogGate
        {
            public MemberSync Sync;
            public string Author = "clerk";
            public void Submit(byte[] changes) => throw new InvalidOperationException("never asked: the log takes it");
            /// <summary>The power goes out while the log is being written: the save's transaction never commits.</summary>
            public bool PowerCut;
            public void Record(SQLiteConnection c, SQLiteTransaction tx, byte[] changes)
            {
                Sync.Record(c, tx, changes, "test", Author);
                if (PowerCut) throw new System.IO.IOException("power cut while the log was written");
            }
        }

        public sealed class Member
        {
            public string Id;
            public long UserId;
            /// <summary>Set = this PC runs another version of the program (its database number).</summary>
            public int? Schema;
            public UserRole Role;
            public SqliteConnectionFactory Db;
            public MemberSync Sync;
            public MemberGate Gate;
            public ISyncRelay Relay;
            public EmployeeService Employees;
            public AttendanceService Attendance;
            public LoanService Loans;
            public Func<Core.Online.SectionBusyException> NewEntry = () => null;
            public Func<DateTime> Clock = () => DateTime.UtcNow;
            public MonthLeases Leases;
            public BatchPayrollService Payroll;

            /// <summary>The program closes and opens again: nothing of the sync is kept in memory.</summary>
            public void Restart(SyncRig rig)
            {
                SQLiteConnection.ClearAllPools();
                Leases = new MonthLeases(Db, Relay, Id) { Clock = () => Clock() };
                Sync = new MemberSync(Db, Relay, Same, Same, Id, Schema ?? rig.Schema, new Silent())
                {
                    Month = (c, y, m) => Leases.Check(c, y, m), NewEntry = () => NewEntry(), Clock = () => Clock()
                };
                Gate.Sync = Sync;
            }

            public void Run() => Sync.Run(CancellationToken.None).GetAwaiter().GetResult();
        }

        public readonly string Dir;
        public readonly SqliteConnectionFactory Office;
        public readonly MemoryRelay Relay = new MemoryRelay();
        public OfficeSync OfficeSync;
        public readonly OfficeChain Chain;
        public readonly OfficeGate OfficeGate = new OfficeGate { Author = () => "admin" };
        public readonly Dictionary<string, Member> Members = new Dictionary<string, Member>();
        public int Schema; // settable: a test « updates » the office
        public readonly long Company;
        public readonly List<long> Staff = new List<long>();
        public readonly EmployeeService OfficeEmployees;
        public readonly AttendanceService OfficeAttendance;
        public readonly LoanService OfficeLoans;
        public readonly BatchPayrollService OfficePayroll;
        public readonly MonthLeases OfficeLeases;

        public static BatchPayrollService PayrollOn(UnitOfWorkFactory uow)
        {
            var employees = new EmployeeService(uow, new EmployeeValidator(), AccessContext.Unrestricted);
            var config = new ConfigurationService(uow);
            var payroll = new PayrollService(uow, config, new OptiPaie.PayrollEngine.PayrollCalculationEngine(), AccessContext.Unrestricted);
            return new BatchPayrollService(employees, new PayrollElementService(uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                new LoanService(uow, AccessContext.Unrestricted), new AttendanceService(uow, AccessContext.Unrestricted), payroll,
                new ContractService(uow, AccessContext.Unrestricted), new ArchiveService(uow), _ => true, AccessContext.Unrestricted);
        }
        private long _rev = 1000;

        public SyncRig(int employees = 5)
        {
            Dir = Path.Combine(Path.GetTempPath(), "optipaie-168-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            SqliteTypeHandlers.Register();
            Office = Open(Path.Combine(Dir, "office.db"));
            Schema = ReplicaCopy.SchemaVersion(Office);
            var uow = new UnitOfWorkFactory(Office);
            Company = new CompanyService(uow, new CompanyValidator(), AccessContext.Unrestricted).Create(new Company { NameFr = "ATLAS", Nif = "1" }).Value;
            OfficeEmployees = new EmployeeService(uow, new EmployeeValidator(), AccessContext.Unrestricted);
            var contracts = new ContractService(uow, AccessContext.Unrestricted);
            for (int i = 0; i < employees; i++)
            {
                long id = OfficeEmployees.Create(Emp("EMP" + i.ToString("000"), 40000m + i)).Value;
                Staff.Add(id);
                contracts.Activate(contracts.CreateDraftFromEmployee(id).Value); // an active contract: the payroll pays him
            }
            Office.ReplicaGate = OfficeGate; // the option is on from here: the office's own saves are noted
            OfficeAttendance = new AttendanceService(uow, AccessContext.Unrestricted);
            OfficeLoans = new LoanService(uow, AccessContext.Unrestricted);
            OfficePayroll = PayrollOn(uow);
            OfficeLeases = new MonthLeases(Office, Relay.For("office"), MonthLeases.Office);
            OfficeGate.Month = (c, y, m) => OfficeLeases.Check(c, y, m);
            OfficePayroll.MonthCheck = (c, y, m) => OfficeLeases.Check(c, y, m);
            Chain = new OfficeChain(Office, Path.Combine(Dir, "chain"));
            NewOfficeSync();
        }

        /// <summary>The office's program closes and opens again.</summary>
        public void NewOfficeSync()
        {
            OfficeSync = new OfficeSync(Office, Relay.For("office"), Schema, Path.Combine(Dir, "copies"), new Silent())
            {
                SealFor = m => Members.ContainsKey(m) ? Same : null,
                OpenFor = m => Members.ContainsKey(m) ? Same : null,
                RulesFor = m => Members.ContainsKey(m) ? new OfficeRules
                {
                    Schema = Schema,
                    EraseEmployee = (c, tx, id, who) => OptiPaie.Data.Repositories.EmployeeEraser.Erase(c, tx, id, who, DateTime.UtcNow, true),
                    Hidden = (t, f) => !AccessPolicy.CanSeeSalary(Members[m].Role) && ((t == "Employees" || t == "EmploymentContracts") && f == "BaseSalary"),
                    Lease = MonthLeases.Refusal
                } : null
            };
        }

        public static SqliteConnectionFactory Open(string path)
        {
            var f = new SqliteConnectionFactory(path);
            using (SQLiteConnection c = f.CreateOpenConnection()) new MigrationRunner(c).Run();
            return f;
        }

        public Employee Emp(string name, decimal salary) => new Employee
        {
            CompanyId = Company, LastNameFr = name, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = salary, IsActive = true
        };

        /// <summary>An online user joins: a whole copy of his role, taken at the head of the chain.</summary>
        public Member Join(string id, long userId, UserRole role = UserRole.Admin)
        {
            Publish(role);
            if (!Chain.Has(role)) Chain.Next(role, ++_rev);
            string path = Path.Combine(Dir, id + ".db");
            File.Copy(Chain.HeadPath(role), path, true);
            var db = new SqliteConnectionFactory(path);
            using (SQLiteConnection c = db.CreateOpenConnection())
            {
                ChangeLog.State.Set(c, null, "OfficeRev", Chain.Rev(role).ToString());
                TempIds.Prepare(c, userId);
            }
            var m = new Member { Id = id, UserId = userId, Role = role, Db = db, Gate = new MemberGate(), Relay = Relay.For(id) };
            db.ReplicaGate = m.Gate;
            m.Restart(this);
            var uow = new UnitOfWorkFactory(db);
            m.Employees = new EmployeeService(uow, new EmployeeValidator(), AccessContext.Unrestricted);
            m.Attendance = new AttendanceService(uow, AccessContext.Unrestricted);
            m.Loans = new LoanService(uow, AccessContext.Unrestricted);
            m.Payroll = PayrollOn(uow);
            m.Payroll.MonthCheck = (c, y, mo) => m.Leases.Check(c, y, mo);
            Members[id] = m;
            return m;
        }

        /// <summary>What the office changed, as one link per role in use, queued for every online user of that role.</summary>
        public int Publish(UserRole? only = null)
        {
            int n = 0;
            foreach (IGrouping<UserRole, Member> role in Members.Values.GroupBy(x => x.Role))
            {
                if (only.HasValue && role.Key != only.Value) continue;
                Newtonsoft.Json.Linq.JObject link = Chain.Next(role.Key, ++_rev);
                if (link == null) continue;
                using (SQLiteConnection c = Office.CreateOpenConnection())
                    foreach (Member m in role)
                        OfficeSync.Enqueue(c, null, "o:" + (int)role.Key + ":" + (long)link["from"] + ":" + (long)link["to"], m.Id, link);
                n++;
            }
            if (only.HasValue && !Members.Values.Any(x => x.Role == only.Value) && !Chain.Has(only.Value)) Chain.Next(only.Value, ++_rev);
            return n;
        }

        public OfficeSync.Round OfficeRun() => OfficeSync.Run(CancellationToken.None).GetAwaiter().GetResult();

        /// <summary>Everyone online, until nothing moves: the members send, the office applies and answers, all receive.</summary>
        public void Settle(int rounds = 6)
        {
            for (int i = 0; i < rounds; i++)
            {
                foreach (Member m in Members.Values) m.Run();
                OfficeRun();
                Publish();
                OfficeRun();
                foreach (Member m in Members.Values) m.Run();
            }
        }

        public static long Count(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return Convert.ToInt64(q.ExecuteScalar()); }
        }

        public static object Scalar(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return q.ExecuteScalar(); }
        }

        /// <summary>The fingerprint of the shared tables of a database.</summary>
        public static string Print(SqliteConnectionFactory f)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) return SyncFingerprint.Text(SyncFingerprint.Of(c));
        }

        /// <summary>The records that differ between two databases (for the message of a failed check).</summary>
        public static string Diff(SqliteConnectionFactory x, SqliteConnectionFactory y)
        {
            using (SQLiteConnection a = x.CreateOpenConnection())
            using (SQLiteConnection b = y.CreateOpenConnection())
            {
                var found = SyncFingerprint.Differences(a, b, SyncFingerprint.Present(a)).Take(10).ToList();
                var lines = new List<string>(found);
                foreach (string t in SyncFingerprint.Present(a))
                    foreach (string line in found.Where(l => l.StartsWith(t + " ")).Take(2))
                    {
                        string key = line.Substring(t.Length + 1).Split(' ')[0].TrimEnd('|');
                        string id = key.Split('=').Last();
                        lines.Add("  A " + Row(a, t, id) + "\n  B " + Row(b, t, id));
                    }
                return string.Join("\n", lines);
            }
        }

        private static string Row(SQLiteConnection c, string t, string id)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT * FROM " + t + " WHERE rowid=" + (long.TryParse(id, out long n) ? n : -1);
                using (var r = q.ExecuteReader())
                {
                    if (!r.Read()) return "(none)";
                    return string.Join(",", Enumerable.Range(0, r.FieldCount).Select(i => r.GetName(i) + "=" + r.GetValue(i)));
                }
            }
        }

        public void Dispose()
        {
            SQLiteConnection.ClearAllPools();
            try { Directory.Delete(Dir, true); } catch { }
        }
    }
}
