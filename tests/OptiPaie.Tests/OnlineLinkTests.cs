using System;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Online;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Data.Online;
using OptiPaie.Services;
using OptiPaie.Services.Online;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.54.0: the administrator's PC and two online users, through the real server logic (core.ts, run by node on
    /// memory tables). Skipped where node 24 is not installed.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed class OnlineLinkTests
    {
        private sealed class Plain : ILocalCipher
        {
            public string Protect(string s) => s;
            public string Unprotect(string s) => s;
        }

        private sealed class Log : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { }
            public void Warn(string m) => TestContext.Progress.WriteLine("  warn: " + m);
            public void Error(string m) { }
            public void Error(string m, Exception e) { }
        }

        private static readonly HttpClient Http = new HttpClient();
        private Process _node;
        private string _dir, _url;
        private SqliteConnectionFactory _admin;
        private UnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private long _company;
        private OnlineHost _host;
        private int _backups;
        private Func<string, string, bool> _answer = (n, p) => true;

        /// <summary>One online PC.</summary>
        private sealed class Pc : IDisposable
        {
            public string Dir; public SqliteConnectionFactory Db; public OnlineMember Link; public EmployeeService Employees; public bool Closed;
            public void Dispose() { Link.Dispose(); }
        }

        [SetUp]
        public async Task SetUp()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "backend", "scripts", "online-dev-server.ts"))) root = Path.GetDirectoryName(root);
            int port = 20000 + Process.GetCurrentProcess().Id % 9000 + TestContext.CurrentContext.Random.Next(900);
            if (root != null)
                try
                {
                    _node = Process.Start(new ProcessStartInfo("node", "\"" + Path.Combine(root, "backend", "scripts", "online-dev-server.ts") + "\" " + port)
                        { UseShellExecute = false, CreateNoWindow = true });
                }
                catch (System.ComponentModel.Win32Exception) { }
            _url = "http://127.0.0.1:" + port + "/functions/v1";
            for (int i = 0; _node != null && !_node.HasExited && i < 50; i++)
                try { await Control("{}"); break; } catch (HttpRequestException) { await Task.Delay(100); }
            if (_node == null || _node.HasExited) Assert.Ignore("node 24 is needed for the online server logic.");

            _dir = Path.Combine(Path.GetTempPath(), "optipaie-154l-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _admin = new SqliteConnectionFactory(Path.Combine(_dir, "admin.db"));
            using (SQLiteConnection c = _admin.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_admin);
            _company = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted).Create(new Company { NameFr = "ATLAS SECRETNAME", Nif = "1" }).Value;
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _employees.Create(Emp("BENALI"));
            _backups = 0;
            _answer = (n, p) => true;
            await Control("{\"subscription\":\"on\"}");
            _host = NewHost();
        }

        [TearDown]
        public void TearDown()
        {
            SectionGuard.BeforeWrite = null;
            _host?.Dispose();
            try { if (_node != null && !_node.HasExited) _node.Kill(); } catch (InvalidOperationException) { }
            SQLiteConnection.ClearAllPools();
            try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private OnlineHost NewHost() => new OnlineHost(new OnlineServer(_url + "/activate", "k"), _admin, _uow, _dir, new Plain(), new Log(),
            () => new { productKey = "payroll", licenseKey = "PAY-TEST-TEST-TEST", deviceId = "PC-ADMIN" })
        {
            Backup = () => { _backups++; return true; },
            AdminName = () => "Direction",
            Approve = (n, p) => Task.FromResult(_answer(n, p))
        };

        private async Task<JObject> Control(string json)
        {
            HttpResponseMessage r = await Http.PostAsync(_url + "/control", new StringContent(json, Encoding.UTF8, "application/json"));
            return JObject.Parse(await r.Content.ReadAsStringAsync());
        }

        private Employee Emp(string name) => new Employee
        {
            CompanyId = _company, LastNameFr = name, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = 50000m, IsActive = true
        };

        private long User(string name, UserRole role)
        {
            using (IUnitOfWork w = _uow.Create())
                return w.Users.Insert(new User { Username = name.ToLowerInvariant(), FullName = name, PasswordHash = "h", Salt = "s", Role = role, IsActive = true });
        }

        private async Task<Pc> Join(OnlineUser u, string pc, int seconds = 30)
        {
            string dir = Path.Combine(_dir, pc);
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
                await OnlineMember.Join(new OnlineServer(_url + "/activate", "k"), u.Code.ToLowerInvariant().Replace("-", " "), pc, pc, dir, new Plain(), null, limit.Token);
            return Open(pc);
        }

        private Pc Open(string pc)
        {
            var p = new Pc { Dir = Path.Combine(_dir, pc) };
            p.Db = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(p.Dir), "optipaie.db"));
            MemberFile f = OnlineFile.Read<MemberFile>(OnlineFile.Member(p.Dir), new Plain());
            p.Link = new OnlineMember(new OnlineServer(_url + "/activate", "k"), f, p.Dir, pc, p.Db, new Plain(), new Log());
            p.Link.Closed += () => p.Closed = true;
            p.Db.ReplicaGate = p.Link;
            p.Employees = new EmployeeService(new UnitOfWorkFactory(p.Db), new EmployeeValidator(), AccessContext.Unrestricted);
            p.Link.Start();
            return p;
        }

        private static async Task Until(Func<bool> ok, string what, int seconds = 20)
        {
            for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end;) { if (ok()) return; await Task.Delay(50); }
            Assert.Fail("Never happened: " + what);
        }

        private bool Sees(SqliteConnectionFactory f, string name)
        {
            using (IUnitOfWork w = new UnitOfWorkFactory(f).Create()) return w.Employees.GetByCompany(_company).Any(e => e.LastNameFr == name);
        }

        /// <summary>A save as the program makes it on that PC: its own section check, then the service.</summary>
        private static OptiPaie.Core.Primitives.Result<long> Save(Action<string> guard, EmployeeService s, Employee e)
        {
            SectionGuard.BeforeWrite = guard;
            try { return s.Create(e); } finally { SectionGuard.BeforeWrite = null; }
        }

        [Test]
        public async Task Two_people_see_the_same_data_and_only_one_at_a_time_saves_in_a_section()
        {
            OnlineUser a = await _host.TurnOn(User("Amine", UserRole.Hr)), b = await _host.TurnOn(User("Nadia", UserRole.Hr));
            Assert.That(_backups, Is.EqualTo(1), "one full backup, before the first upload");
            using (Pc pa = await Join(a, "PC-A"))
            using (Pc pb = await Join(b, "PC-B"))
            {
                Assert.That(Sees(pa.Db, "BENALI") && Sees(pb.Db, "BENALI"));
                await Until(() => pa.Link.Connected && pb.Link.Connected, "both connected");

                pa.Link.Enter("employees");
                await Until(() => { try { pb.Link.BeforeWrite("employees"); return false; } catch (SectionBusyException x) { return x.UserName == "Amine"; } }, "Nadia is told Amine is there");
                SectionBusyException mine = Assert.Throws<SectionBusyException>(() => Save(_host.BeforeWrite, _employees, Emp("REFUSED")));
                Assert.That(mine.UserName, Is.EqualTo("Amine"), "the administrator too");

                var sw = Stopwatch.StartNew();
                Assert.That(Save(pa.Link.BeforeWrite, pa.Employees, Emp("FROM-A")).IsSuccess);
                TestContext.WriteLine("save: " + sw.ElapsedMilliseconds + " ms");
                Assert.That(Sees(_admin, "FROM-A"), "accepted by the administrator's data before it is kept");
                await Until(() => Sees(pb.Db, "FROM-A"), "Nadia sees it");
                TestContext.WriteLine("seen by the other PC: " + sw.ElapsedMilliseconds + " ms");
                Assert.Throws<SectionBusyException>(() => Save(pb.Link.BeforeWrite, pb.Employees, Emp("FROM-B")));
                Assert.That(Sees(pb.Db, "FROM-B"), Is.False);

                pb.Link.Enter("employees");
                await Task.Delay(700);
                pa.Link.Enter("leave"); // he leaves: the lock is free by itself
                await Until(() => { try { return Save(pb.Link.BeforeWrite, pb.Employees, Emp("FROM-B")).IsSuccess; } catch (SectionBusyException) { return false; } }, "Nadia saves");
                Assert.That(Sees(_admin, "FROM-B"));
                await Until(() => Sees(pa.Db, "FROM-B"), "Amine sees it");

                // What the administrator writes arrives too.
                _employees.Create(Emp("FROM-ADMIN"));
                await Until(() => Sees(pa.Db, "FROM-ADMIN") && Sees(pb.Db, "FROM-ADMIN"), "both see the administrator's save");
                using (SQLiteConnection c = _admin.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
                { q.CommandText = "SELECT COUNT(*) - COUNT(DISTINCT LastNameFr) FROM Employees"; Assert.That(Convert.ToInt32(q.ExecuteScalar()), Is.Zero, "nothing twice"); }
            }
            Assert.That((bool)(await Control("{\"find\":\"SECRETNAME\"}"))["find"], Is.False);
            Assert.That((bool)(await Control("{\"find\":\"BENALI\"}"))["find"], Is.False);
        }

        [Test]
        public async Task Switched_off_nothing_is_written_and_nothing_is_sent()
        {
            int before = (int)(await Control("{}"))["calls"];
            _host.Start();
            _host.Enter("employees");
            Assert.That(_host.BeginMonthRun(), Is.Null);
            Assert.DoesNotThrow(() => _host.BeforeWrite("employees"));
            _employees.Create(Emp("KACI"));
            await Task.Delay(1500);
            Assert.That(_host.IsOn, Is.False);
            Assert.That(Directory.Exists(OnlineFile.Folder(_dir)), Is.False, "no file");
            Assert.That((int)(await Control("{}"))["calls"], Is.EqualTo(before), "no call");
        }

        [Test]
        public async Task When_the_administrator_closes_his_program_the_others_read_that_at_once()
        {
            _host.Enter("employees"); // already there when the option is switched on
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.IsBusy("employees"), "the administrator holds the section");
                _host.Dispose();
                await Until(() => !p.Link.Connected, "told at once", 3);
                Assert.That(Assert.Throws<SectionBusyException>(() => p.Link.BeforeWrite("employees")).Reason, Is.EqualTo(SectionBusyReason.NoConnection));
                (_host = NewHost()).Start();
                await Until(() => p.Link.Connected, "and back as soon as he opens it again");
            }
        }

        [Test]
        public async Task Waiting_for_the_allow_is_quiet()
        {
            var answer = new TaskCompletionSource<bool>();
            _host.Approve = (n, p) => answer.Task;
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            await Task.Delay(2500); // his copy is already on the server
            Task<Pc> joining = Join(u, "PC-A");
            await Task.Delay(1000);
            int before = (int)(await Control("{}"))["calls"];
            await Task.Delay(4000);
            Assert.That((int)(await Control("{}"))["calls"] - before, Is.LessThanOrEqualTo(3));
            answer.SetResult(true);
            (await joining).Dispose();
        }

        [Test]
        public async Task Nobody_joins_without_the_allow_and_a_code_opens_one_PC()
        {
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            string asked = null;
            _answer = (n, p) => { asked = n + "/" + p; return false; };
            OnlineRefusedException no = null;
            try { await Join(u, "PC-X"); } catch (OnlineRefusedException ex) { no = ex; }
            Assert.That(no?.Code, Is.EqualTo("refused"));
            Assert.That(asked, Is.EqualTo("Amine/PC-X"));

            _answer = (n, p) => true;
            using (Pc p1 = await Join(u, "PC-A")) // the same code, later: it is permanent
            {
                OnlineRefusedException other = null;
                try { await Join(u, "PC-B"); } catch (OnlineRefusedException ex) { other = ex; }
                Assert.That(other?.Code, Is.EqualTo("other_device"));

                await _host.ResetDevice(u.UserId);
                await Until(() => p1.Closed, "the old PC loses the data");
                using (Pc p2 = await Join(u, "PC-B"))
                {
                    await Until(() => p2.Link.Connected, "the new PC is in");
                    await _host.Remove(u.UserId);
                    await Until(() => p2.Closed, "revoked");
                }
            }
            Assert.That(_host.IsOn, Is.False);
            Assert.That(((JObject)(await Control("{}"))["rows"]).Properties().Sum(x => (int)x.Value), Is.Zero, "the cloud copy is deleted");
            Assert.That(Sees(_admin, "BENALI"));
        }

        [Test]
        public async Task Without_a_connection_he_reads_and_does_not_write_and_the_administrator_is_not_affected()
        {
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                p.Link.Enter("employees");
                await Until(() => { try { _host.BeforeWrite("employees"); return false; } catch (SectionBusyException) { return true; } }, "he holds the section");
                OnlineHost.AliveSeconds = 8;
                try
                {
                    await Control("{\"down\":true}");
                    await Until(() => { try { _host.BeforeWrite("employees"); return true; } catch (SectionBusyException) { return false; } }, "a lost connection frees the section");
                    Assert.That(Save(_host.BeforeWrite, _employees, Emp("OFFLINE-ADMIN")).IsSuccess);
                    Assert.That(Sees(p.Db, "BENALI"), "he still reads");
                    Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("OFFLINE-USER"))).Reason, Is.EqualTo(SectionBusyReason.NoConnection));
                    Assert.That(Sees(p.Db, "OFFLINE-USER"), Is.False);
                }
                finally { OnlineHost.AliveSeconds = 50; }
                await Control("{\"down\":false}");
                await Until(() => Sees(p.Db, "OFFLINE-ADMIN"), "what he missed arrives", 40);

                // The subscription ends: the online user reads, the administrator works as always.
                await Control("{\"subscription\":\"ended\"}");
                await Until(() => _host.Problem == "subscription_ended", "the administrator is informed", 60);
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("AFTER-END")).IsSuccess);
                Assert.That(Sees(p.Db, "BENALI"));
                Assert.That(p.Closed, Is.False);
            }
        }

        [Test]
        public async Task A_role_receives_only_what_it_may_open_and_read_only_changes_nothing()
        {
            OnlineUser u = await _host.TurnOn(User("Lina", UserRole.ReadOnly));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                using (IUnitOfWork w = new UnitOfWorkFactory(p.Db).Create())
                    Assert.That(w.Employees.GetByCompany(_company).Single().BaseSalary, Is.Zero, "no pay on his PC");
                // Even a tampered program that skips the permission check is refused by the administrator's PC.
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("X"))).Reason, Is.EqualTo(SectionBusyReason.Refused));
                Assert.That(Sees(_admin, "X"), Is.False);
            }
        }

        [Test]
        public async Task The_month_run_holds_attendance_leave_and_advances_a_moment_then_releases()
        {
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Payroll));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                using (_host.BeginMonthRun())
                {
                    await Until(() => p.Link.MonthRunning, "he is told");
                    Assert.That(Assert.Throws<SectionBusyException>(() => p.Link.BeforeWrite("attendance")).Reason, Is.EqualTo(SectionBusyReason.PayrollRunning));
                    Assert.DoesNotThrow(() => p.Link.BeforeWrite("contracts"));
                }
                await Until(() => !p.Link.MonthRunning, "released");

                // From the online PC: everything leaves in one piece, or nothing is kept.
                _employees.Create(Emp("BEFORE"));
                using (IMonthRunHold h = p.Link.BeginMonthRun())
                {
                    Assert.That(Sees(p.Db, "BEFORE"), "calculated on the data of this moment");
                    Assert.That(Assert.Throws<SectionBusyException>(() => _host.BeforeWrite("leave")).Reason, Is.EqualTo(SectionBusyReason.PayrollRunning));
                    Assert.That(Assert.Throws<SectionBusyException>(() => _host.BeginMonthRun()).Reason, Is.EqualTo(SectionBusyReason.PayrollRunning));
                    Loan(p.Db, "one"); Loan(p.Db, "two");
                    Assert.That(Loans(_admin), Is.Zero);
                    h.Complete();
                }
                Assert.That(Loans(_admin), Is.EqualTo(2));
                await Until(() => { try { _host.BeforeWrite("leave"); return true; } catch (SectionBusyException) { return false; } }, "released by itself");

                using (p.Link.BeginMonthRun()) Loan(p.Db, "interrupted");
                Assert.That(Loans(p.Db), Is.EqualTo(2), "as if it never started");
                Assert.That(Loans(_admin), Is.EqualTo(2));
            }
        }

        private void Loan(SqliteConnectionFactory f, string label)
        {
            using (IUnitOfWork w = new UnitOfWorkFactory(f).Create())
            {
                long e = w.Employees.GetByCompany(_company).First().Id;
                w.Loans.Insert(new Loan { EmployeeId = e, Type = LoanType.Advance, Status = LoanStatus.Active, Principal = 1000m, MonthlyInstallment = 500m, StartYear = 2026, StartMonth = 1, Notes = label });
            }
        }

        private static int Loans(SqliteConnectionFactory f)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
            { q.CommandText = "SELECT COUNT(*) FROM Loans"; return Convert.ToInt32(q.ExecuteScalar()); }
        }
    }
}
