using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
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
using OptiPaie.Services.Online.Sync;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.69.0, proofs T1–T8 on TWO computers: the office on this PC (<see cref="Office169"/>), the online user on another
    /// Windows machine on another network (<see cref="Person169"/>, a GitHub machine started by a private workflow).
    /// They share nothing but the server: each step waits for what the other did to show in its OWN data. The signals
    /// are employees named SIG-O-n (from the office) and SIG-P-n (from him), carried by the change log like any save.
    /// ONLINE_URL points both at another server (the local test server: the same run as two processes on one PC).
    /// </summary>
    [TestFixture, Explicit("Two machines: ONLINE_REAL or ONLINE_URL on the office, ONLINE_PERSON_CODE on the other one."), NonParallelizable]
    public sealed class OnlineTwoMachines169
    {
        private static readonly string Url = Environment.GetEnvironmentVariable("ONLINE_URL") ?? "https://bajiomgtkpdqyvgpigsc.supabase.co/functions/v1";
        private static volatile string _otherEnded; // two processes on one PC: the other one stopped, nothing more will come
        private static bool Tracing => Environment.GetEnvironmentVariable("TWO_TRACE") != null; // every message of both sides, in the log
        private static bool Local => Environment.GetEnvironmentVariable("ONLINE_URL") != null;
        private const string Repo = "gmao4m/optipaie-online-proof";
        private static readonly string[] Names = { "BENALI", "KACI", "SAIDI", "AMRANI", "ZERROUK" };
        private static readonly DateTime D0 = new DateTime(2026, 11, 2); // a Monday, a closed past month: nothing is calculated there
        private static readonly DateTime Sunday = new DateTime(2027, 1, 3);

        private sealed class Plain : ILocalCipher { public string Protect(string s) => s; public string Unprotect(string s) => s; }

        private sealed class Log : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { if (Tracing) Say("  info: " + m); }
            public void Warn(string m) => Say("  warn: " + m);
            public void Error(string m) => Say("  error: " + m);
            public void Error(string m, Exception e) => Say("  error: " + m + " " + e.Message);
        }

        /// <summary>The server, counted, and unpluggable: the cable of THIS machine (every link made through it).</summary>
        private sealed class Counted : IOnlineServer
        {
            public static int Calls;
            public static volatile bool Down;
            private readonly IOnlineServer _in;
            private static readonly List<OnlineLine> Lines = new List<OnlineLine>();
            public Counted(string key) { _in = new OnlineServer(Url + "/activate", key); }

            public Task<JObject> Call(string op, object body, CancellationToken ct)
            {
                if (Down) throw new HttpRequestException("unplugged");
                Interlocked.Increment(ref Calls);
                return _in.Call(op, body, ct);
            }

            public OnlineLine Line()
            {
                OnlineLine l = _in.Line();
                l.Unplugged = Down;
                lock (Lines) Lines.Add(l);
                return l;
            }

            public static void Unplug(bool down)
            {
                Down = down;
                lock (Lines) foreach (OnlineLine l in Lines) l.Unplugged = down;
            }
        }

        private static void Say(string s) =>
            TestContext.Progress.WriteLine(DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z " + s);

        private static async Task Until(Func<bool> ok, string what, int seconds)
        {
            var sw = Stopwatch.StartNew();
            for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end;)
            {
                bool done;
                try { done = ok(); } catch (SQLiteException) { done = false; }
                if (done) { Say("   ok: " + what + " (" + sw.ElapsedMilliseconds + " ms)"); return; }
                if (_otherEnded != null) { Say("   NEVER: " + what + " — " + _otherEnded); Assert.Fail(_otherEnded + " while waiting for: " + what); }
                await Task.Delay(200);
            }
            Say("   NEVER: " + what);
            Assert.Fail("Never happened: " + what);
        }

        private static T With<T>(Action<string> guard, Func<T> save)
        {
            SectionGuard.BeforeWrite = guard;
            try { return save(); } finally { SectionGuard.BeforeWrite = null; }
        }

        private static void Ok(OptiPaie.Core.Primitives.Result r, string what) => Assert.That(r.IsSuccess, Is.True, what + ": " + r.Error);

        private static long N(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
            { q.CommandText = sql; object v = q.ExecuteScalar(); return v == null || v is DBNull ? 0 : Convert.ToInt64(v); }
        }

        private static string S(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
            { q.CommandText = sql; object v = q.ExecuteScalar(); return v == null || v is DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture); }
        }

        private static long Emp(SqliteConnectionFactory f, string name) => N(f, "SELECT Id FROM Employees WHERE LastNameFr='" + name + "'");

        private static Employee NewEmp(long company, string name) => new Employee
        {
            CompanyId = company, LastNameFr = name, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = 50000m, IsActive = true
        };

        private static Loan Advance(long e, decimal amount, LoanType type = LoanType.Advance) => new Loan
        { EmployeeId = e, Type = type, Principal = amount, MonthlyInstallment = type == LoanType.Advance ? amount : amount / 10m, StartYear = 2027, StartMonth = 1 };

        private static AttendanceRecord Day(long e, DateTime d, string inAt = "08:00", string outAt = "16:00") =>
            new AttendanceRecord { EmployeeId = e, WorkDate = d, Status = AttendanceStatus.Present, CheckIn = inAt, CheckOut = outAt, WorkedHours = inAt == null ? 0m : 8m };

        // Everything of his applied, except what waits for the administrator's decision (T4 stays undecided until the end).
        private const string Undone = "SELECT COUNT(*) FROM SyncInbox WHERE State NOT IN ('done','decision')";
        private const string Money = "SELECT IFNULL(SUM(CAST(Principal AS REAL)),0) FROM Loans";
        private const string Dupes = "SELECT COUNT(*) FROM (SELECT EmployeeId, substr(WorkDate,1,10) FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)";

        private static string Line(SqliteConnectionFactory f) =>
            "employees " + N(f, "SELECT COUNT(*) FROM Employees") + " (T1 " + N(f, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'T1-%'")
            + ", T2 " + N(f, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'T2-%'") + ", changed " + N(f, "SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Modifié%'")
            + "), attendance " + N(f, "SELECT COUNT(*) FROM AttendanceRecords") + " (duplicates " + N(f, Dupes) + "), leave " + N(f, "SELECT COUNT(*) FROM LeaveRequests")
            + ", loans " + N(f, "SELECT COUNT(*) FROM Loans") + " = " + N(f, Money).ToString("N0", CultureInfo.InvariantCulture) + " DA"
            + ", contracts " + N(f, "SELECT COUNT(*) FROM EmploymentContracts") + ", assets " + N(f, "SELECT COUNT(*) FROM Assets") + ", training " + N(f, "SELECT COUNT(*) FROM TrainingSessions");

        // ================================================================== the online user, on the other machine

        [Test]
        public async Task Person169()
        {
            if (Tracing) OnlineLine.Trace = s => Say("P line " + s);
            string code = Environment.GetEnvironmentVariable("ONLINE_PERSON_CODE"), key = Environment.GetEnvironmentVariable("ONLINE_PERSON_KEY") ?? "local";
            Assert.That(code, Is.Not.Null.And.Not.Empty, "ONLINE_PERSON_CODE");
            SqliteTypeHandlers.Register();
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-person169-" + Guid.NewGuid().ToString("N"));
            Say("P machine " + Environment.MachineName + ", " + Environment.OSVersion + ", server " + (Local ? "local" : "real"));
            var sw = Stopwatch.StartNew();
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                await OnlineMember.Join(new Counted(key), code, "PC-OTHER", "PC-OTHER", dir, new Plain(), s => Say("P join: " + s), limit.Token);
            Say("P joined in " + sw.ElapsedMilliseconds + " ms");

            var db = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(dir), "optipaie.db"));
            OnlineMember link = null;
            void Open()
            {
                link = new OnlineMember(new Counted(key), OnlineFile.Read<MemberFile>(OnlineFile.Member(dir), new Plain()), dir, "PC-OTHER", db, new Plain(), new Log());
                db.ReplicaGate = link;
                link.Start();
            }
            void Restart(string why) { link.Dispose(); Open(); Say("P program closed and opened again (" + why + ")"); }
            Open();
            var uow = new UnitOfWorkFactory(db);
            var employees = new EmployeeService(uow, new EmployeeValidator(), AccessContext.Unrestricted);
            var days = new AttendanceService(uow, AccessContext.Unrestricted);
            var leave = new LeaveService(uow, AccessContext.Unrestricted);
            var loans = new LoanService(uow, AccessContext.Unrestricted);
            var contracts = new ContractService(uow, AccessContext.Unrestricted);
            var assets = new AssetService(uow, AccessContext.Unrestricted);
            var training = new TrainingService(uow, AccessContext.Unrestricted);
            long company = 0;
            await Until(() => (company = N(db, "SELECT Id FROM Companies LIMIT 1")) > 0 && Names.All(n => Emp(db, n) > 0), "P has the office's employees", 300);
            long Id(string n) => Emp(db, n);
            int sent = 0;
            T Save<T>(Func<T> s) where T : OptiPaie.Core.Primitives.Result { T r = With(link.BeforeWrite, s); Ok(r, "save " + (sent + 1)); sent++; return r; }
            void Mark(int n) { Save(() => employees.Create(NewEmp(company, "SIG-P-" + n))); Say("P signal SIG-P-" + n); }
            bool Seen(int n) => Emp(db, "SIG-O-" + n) > 0;
            Func<SyncStatus> St = () => link.Sync.Status();
            bool OnServer() { SyncStatus s = St(); return s.Waiting == s.OnServer; }

            link.Enter("employees");
            Mark(1);

            // ---------------------------------------------------------------- T1 + T8: the office's PC is OFF
            await Until(() => Seen(1), "P sees SIG-O-1 (the office is about to close)", 600);
            await Until(() => !link.Connected, "P: the office's program is closed", 300);
            sw.Restart();
            var t1 = new List<long>();
            for (int i = 1; i <= 50; i++) t1.Add(Save(() => employees.Create(NewEmp(company, "T1-" + i.ToString("00", CultureInfo.InvariantCulture)))).Value);
            for (int i = 0; i < 30; i++)
            {
                Employee e = employees.Get(t1[i]); e.Poste = "Modifié " + i; e.Address = "Rue " + i;
                Save(() => employees.Update(e));
            }
            Save(() => employees.Delete(t1.Skip(40).Take(10).ToList())); // ten employees deleted, as a human deletes them (one save)
            Employee b = employees.Get(Id("BENALI")); b.Poste = "Chef d'équipe"; Save(() => employees.Update(b)); // a record the owner created
            for (int i = 0; i < 30; i++) Save(() => days.Save(Day(t1[i], D0.AddDays(i % 5))));
            for (int i = 0; i < 10; i++) Save(() => leave.Save(new LeaveRequest { EmployeeId = Id(Names[i % 5]), Type = LeaveType.Annual, StartDate = Sunday.AddDays(7 * (i / 5)), EndDate = Sunday.AddDays(7 * (i / 5) + 1) }));
            for (int i = 0; i < 10; i++) Save(() => loans.Save(Advance(i < 5 ? t1[i] : Id(Names[i - 5]), 1000m + i)));
            Save(() => loans.Save(Advance(Id("AMRANI"), 20000m, LoanType.Loan)));
            Save(() => contracts.CreateFromEmployee(t1[0], null, false));
            Save(() => assets.Save(new Asset { CompanyId = company, Name = "PC portable T8", Category = AssetCategory.Laptop, Status = AssetStatus.Available, PurchaseValue = 0m }));
            Save(() => training.Save(new TrainingSession { CompanyId = company, Title = "Sécurité T8", Status = TrainingStatus.Planned, StartDate = Sunday }));
            Mark(2);
            Say("P T1+T8: " + sent + " saves typed with the office closed in " + sw.ElapsedMilliseconds + " ms, none refused. On this PC: " + Line(db));
            await Until(OnServer, "P: every save is on the server (office still closed)", 600);
            Say("P T1 waiting for the office: " + St().Waiting + " (all on the server: " + St().OnServer + ")");
            await Until(() => link.Connected && St().Waiting == 0, "P T1: the office opened and took everything", 1200);
            Say("P T1 after: " + Line(db) + ", money " + N(db, Money));

            // ---------------------------------------------------------------- T2: no internet on THIS machine, three restarts
            await Until(() => Seen(2), "P sees SIG-O-2 (T2 may start)", 600);
            Counted.Unplug(true);
            sw.Restart();
            int before2 = sent;
            for (int round = 1; round <= 3; round++)
            {
                for (int i = 1; i <= 4; i++) Save(() => employees.Create(NewEmp(company, "T2-" + round + i)));
                long mine = Emp(db, "T2-" + round + "1");
                Employee e = employees.Get(mine); e.Poste = "Modifié T2-" + round; Save(() => employees.Update(e)); // changes what he created offline
                Employee old = employees.Get(Id("T1-" + (31 + round).ToString("00", CultureInfo.InvariantCulture))); /* by name: the office gave his T1 employees their final numbers */ old.Poste = "Modifié hors ligne " + round; Save(() => employees.Update(old)); // and what existed
                Save(() => employees.Delete(new[] { Emp(db, "T2-" + round + "4") }));                  // deletes one he created offline
                Save(() => days.Save(Day(mine, D0.AddDays(round))));
                Save(() => loans.Save(Advance(mine, 500m)));
                Restart("T2 round " + round + ", still without internet");
                Assert.That(St().Waiting, Is.EqualTo(sent - before2), "kept across the restart");
            }
            Say("P T2: " + (sent - before2) + " saves typed without internet over 3 restarts in " + sw.ElapsedMilliseconds + " ms, waiting " + St().Waiting);
            Mark(3);
            Counted.Unplug(false);
            link.KickSync();
            await Until(() => St().Waiting == 0, "P T2: everything delivered", 900);
            Say("P T2 after: " + Line(db));

            // ---------------------------------------------------------------- T3 / T4 / T5: BOTH offline
            await Until(() => Seen(3) && Emp(db, "SAIDI") > 0 && N(db, "SELECT COUNT(*) FROM Loans WHERE CAST(Principal AS REAL)=10000") == 1, "P sees SIG-O-3 and the office's 10 000 advance", 600);
            long shared = N(db, "SELECT Id FROM Loans WHERE CAST(Principal AS REAL)=10000");
            Mark(4);
            await Until(() => St().Waiting == 0, "P: SIG-P-4 delivered before going offline", 300);
            Counted.Unplug(true);
            Say("P T3: offline (the office goes offline too)");
            for (int day = 0; day < 3; day++)
            {
                Save(() => days.Save(Day(Id("BENALI"), D0.AddDays(14 + day))));
                Save(() => days.Save(Day(Id("KACI"), D0.AddDays(14 + day))));
            }
            Employee bm = employees.Get(Id("BENALI")); bm.Department = "Atelier"; Save(() => employees.Update(bm));      // a field the office does not touch
            Employee km = employees.Get(Id("KACI")); km.Poste = "Chef (en ligne)"; Save(() => employees.Update(km));    // the field the office touches too
            Loan lm = loans.Get(shared); lm.Principal = 13000m; lm.MonthlyInstallment = 13000m; Save(() => loans.Save(lm)); // T4: money, both sides
            Save(() => days.Save(Day(Id("SAIDI"), D0.AddDays(21), "08:00", null)));                                        // T5: the same day, the departure blank here (a worked day needs its arrival: the program refuses a blank one)
            Mark(5);
            await Task.Delay(TimeSpan.FromSeconds(Local ? 20 : 60)); // both offline at once
            Counted.Unplug(false);
            link.KickSync();
            await Until(() => St().Waiting == 0 && Seen(4), "P T3: back, delivered, and the office's offline work arrived", 900);
            Say("P T3 after: BENALI dept " + S(db, "SELECT Department FROM Employees WHERE LastNameFr='BENALI'") + ", address " + S(db, "SELECT Address FROM Employees WHERE LastNameFr='BENALI'")
                + ", KACI poste " + S(db, "SELECT Poste FROM Employees WHERE LastNameFr='KACI'") + ", the shared advance " + S(db, "SELECT CAST(Principal AS REAL) FROM Loans WHERE Id=" + shared)
                + ", SAIDI day " + S(db, "SELECT IFNULL(CheckIn,'-') || '/' || IFNULL(CheckOut,'-') FROM AttendanceRecords WHERE EmployeeId=" + Id("SAIDI") + " AND WorkDate LIKE '" + D0.AddDays(21).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "%'")
                + ", decisions on his PC " + St().Decisions);

            // ---------------------------------------------------------------- T6: the line cut at 30, 60 and 90 %
            await Until(() => Seen(5), "P sees SIG-O-5 (T6 may start)", 900);
            Counted.Unplug(true);
            long t6Before = N(db, "SELECT COUNT(*) FROM AttendanceRecords");
            const int Big = 600;
            for (int i = 0; i < Big; i++) Save(() => days.Save(Day(Id(Names[i % 5]), new DateTime(2025, 1, 1).AddDays(i / 5))));
            Mark(6);
            int total = St().Waiting;
            Say("P T6: " + total + " saves waiting, the line comes back and is cut at 30, 60 and 90 %");
            Counted.Unplug(false);
            link.KickSync();
            foreach (int pct in new[] { 30, 60, 90 })
            {
                await Until(() => St().OnServer + (total - St().Waiting) >= total * pct / 100, "P T6: " + pct + " % on the server", 900);
                Counted.Unplug(true);
                Say("P T6 cut at " + pct + " %: on the server " + St().OnServer + ", delivered " + (total - St().Waiting) + ", still here " + (St().Waiting - St().OnServer));
                await Task.Delay(TimeSpan.FromSeconds(Local ? 3 : 15));
                Counted.Unplug(false);
                link.KickSync();
            }
            await Until(() => St().Waiting == 0, "P T6: everything delivered after the three cuts", 1200);
            Say("P T6 after: attendance +" + (N(db, "SELECT COUNT(*) FROM AttendanceRecords") - t6Before) + ", duplicates " + N(db, Dupes));

            // ---------------------------------------------------------------- T7: a renewal with 40 saves waiting
            await Until(() => Seen(6), "P sees SIG-O-6 (T7 may start)", 900);
            Counted.Unplug(true);
            for (int i = 0; i < 40; i++) Save(() => days.Save(Day(Id(Names[i % 5]), new DateTime(2024, 6, 3).AddDays(i / 5))));
            Mark(7);
            Say("P T7: 40 saves + the signal waiting on this PC: " + St().Waiting);
            await Task.Delay(TimeSpan.FromSeconds(Local ? 20 : 120)); // the office applies the renewal meanwhile
            Counted.Unplug(false);
            link.KickSync();
            await Until(() => St().Waiting == 0, "P T7: all 40 delivered after the renewal", 900);
            link.Enter("loans");
            Mark(8);
            await Until(() => St().Waiting == 0 && Seen(8), "P T7: the office saw him in « loans » after the renewal", 900);
            await Until(() => N(db, "SELECT CAST(Principal AS INTEGER) FROM Loans WHERE Id=" + shared) == 13000, "P T4: the administrator's choice (his 13 000) is on this PC", 600);
            Say("P done. Server calls " + Counted.Calls + ". On this PC: " + Line(db) + ", money " + N(db, Money));
            link.Dispose();
        }

        // ================================================================== the office, on this PC

        private SqliteConnectionFactory _admin;
        private UnitOfWorkFactory _uow;
        private JObject _lic;
        private string _key, _dir;
        private OnlineHost _host;
        private int _asked;

        private OnlineHost NewHost() =>
            new OnlineHost(new Counted(_key), _admin, _uow, _dir, new Plain(), new Log(),
                () => new { productKey = "payroll", licenseKey = (string)_lic["key"], deviceId = (string)_lic["host"] })
            {
                Backup = () => true,
                AdminName = () => "Direction",
                Approve = (n, p) => { Interlocked.Increment(ref _asked); Say("O allow asked for " + n + " on " + p + ": yes"); return Task.FromResult(true); }
            };

        /// <summary>SQL on the real project, run by hand in its SQL editor (TWO_ASK); the local server takes a control.</summary>
        private void Renew()
        {
            if (Local)
            {
                using (var h = new HttpClient())
                    h.PostAsync(Url + "/control", new StringContent("{\"until\":\"" + DateTime.UtcNow.AddMonths(24).ToString("o", CultureInfo.InvariantCulture) + "\"}", Encoding.UTF8, "application/json")).Wait();
                return;
            }
            string ask = Environment.GetEnvironmentVariable("TWO_ASK");
            string q = Path.Combine(ask, "ask-renew.sql"), a = Path.Combine(ask, "ask-renew.json");
            File.WriteAllText(q, "update license_modules set expires_at = date_trunc('day', now()) + interval '24 months' where module_key = 'online' and license_id = '" + (string)_lic["id"] + "' returning expires_at;");
            Say("O renewal asked by hand: " + q);
            for (DateTime end = DateTime.UtcNow.AddMinutes(30); DateTime.UtcNow < end; Thread.Sleep(1000))
                if (File.Exists(a)) { Say("O renewal done: " + File.ReadAllText(a).Trim()); return; }
            Assert.Fail("renewal not done");
        }

        [Test]
        public async Task Office169()
        {
            if (Tracing) OnlineLine.Trace = s => Say("O line " + s);
            string real = Environment.GetEnvironmentVariable("ONLINE_REAL");
            _lic = Local ? JObject.Parse("{\"id\":\"l1\",\"key\":\"PAY-TEST-TEST-TEST\",\"host\":\"PC-ADMIN\"}") : JObject.Parse(File.ReadAllText(real));
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config"))) root = Path.GetDirectoryName(root);
            _key = Local ? "local" : Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-office169-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _admin = new SqliteConnectionFactory(Path.Combine(_dir, "admin.db"));
            using (SQLiteConnection c = _admin.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_admin);
            long company = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted).Create(new Company { NameFr = "ATLAS SECRETNAME", Nif = "1" }).Value;
            var employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            var days = new AttendanceService(_uow, AccessContext.Unrestricted);
            var loans = new LoanService(_uow, AccessContext.Unrestricted);
            foreach (string n in Names) employees.Create(NewEmp(company, n));
            long nadia;
            using (IUnitOfWork w = _uow.Create())
                nadia = w.Users.Insert(new User { Username = "nadia", FullName = "Nadia", PasswordHash = "h", Salt = "s", Role = UserRole.Admin, IsActive = true });
            if (Local)
                using (var h = new HttpClient())
                    await h.PostAsync(Url + "/control", new StringContent("{\"subscription\":\"on\",\"seats\":3}", Encoding.UTF8, "application/json"));

            T Save<T>(Func<T> s) where T : OptiPaie.Core.Primitives.Result { T r = With(_host.BeforeWrite, s); Ok(r, "office save"); return r; }
            void Mark(int n) { Save(() => employees.Create(NewEmp(company, "SIG-O-" + n))); Say("O signal SIG-O-" + n); }
            bool Seen(int n) => Emp(_admin, "SIG-P-" + n) > 0;
            long Id(string n) => Emp(_admin, n);

            try
            {
                Say("O machine " + Environment.MachineName + " (the office). Server " + (Local ? Url : "the real Supabase project"));
                _host = NewHost();
                OnlineUser u = await _host.TurnOn(nadia);
                Say("O switched on for Nadia (Administrateur)");
                if (Local)
                {
                    var psi = new ProcessStartInfo("dotnet", "test \"" + Path.Combine(root, "tests", "OptiPaie.Tests", "OptiPaie.Tests.csproj") + "\" -c Debug --no-build --filter \"FullyQualifiedName=OptiPaie.Tests.OnlineTwoMachines169.Person169\" --logger \"console;verbosity=detailed\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    psi.EnvironmentVariables["ONLINE_URL"] = Url;
                    psi.EnvironmentVariables["ONLINE_PERSON_CODE"] = u.Code;
                    Process p = Process.Start(psi);
                    p.OutputDataReceived += (s, e) => { if (e.Data != null && (Tracing || e.Data.Contains("Z "))) TestContext.Progress.WriteLine("   [other process] " + e.Data.Trim()); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) TestContext.Progress.WriteLine("   [other process, error] " + e.Data.Trim()); };
                    p.EnableRaisingEvents = true;
                    p.Exited += (s, e) => _otherEnded = "the other process ended (exit code " + p.ExitCode + ")";
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    Say("O the other process is started (pid " + p.Id + ")");
                }
                else
                {
                    Run("gh", "workflow run person169.yml -R " + Repo + " -f code=\"" + u.Code + "\" -f key=" + _key);
                    Say("O the other machine is asked to start (GitHub private workflow)");
                }
                await Until(() => _asked >= 1, "O: the other machine typed the code and asks to join", 1200);
                await Until(() => Seen(1), "O sees SIG-P-1 (he is in)", 600);

                // ---------------------------------------------------------------- T1 + T8: the office closes
                string before = Line(_admin);
                Mark(1);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 8 : 30)); // SIG-O-1 leaves for him
                _host.Dispose();
                Say("O T1: the office's program is CLOSED. " + before);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 40 : 240)); // the office stays closed while he works (T1, T8)
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'T1-%'"), Is.Zero, "nothing reached the closed office");
                var sw = Stopwatch.StartNew();
                (_host = NewHost()).Start();
                await Until(() => Seen(2) && N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State<>'done'") == 0, "O T1: the office opened and everything of his arrived", 1800);
                Say("O T1 after " + sw.ElapsedMilliseconds + " ms: " + Line(_admin));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'T1-%'"), Is.EqualTo(40), "50 created, 10 deleted");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Modifié%'"), Is.EqualTo(30), "30 modified");
                Assert.That(S(_admin, "SELECT Poste FROM Employees WHERE LastNameFr='BENALI'"), Is.EqualTo("Chef d'équipe"), "a record the owner created, modified by him");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(30));
                Assert.That(N(_admin, Dupes), Is.Zero, "0 duplicates");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM LeaveRequests"), Is.EqualTo(10));
                Assert.That(N(_admin, Money), Is.EqualTo(10045 + 20000), "advances 1000..1009 + a loan of 20 000");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM EmploymentContracts"), Is.GreaterThanOrEqualTo(1));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Assets WHERE Name='PC portable T8'"), Is.EqualTo(1));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM TrainingSessions WHERE Title='Sécurité T8'"), Is.EqualTo(1));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State='done'")), "each applied once");
                Say("O T1 inbox: " + N(_admin, "SELECT COUNT(*) FROM SyncInbox") + " saves, applied " + N(_admin, "SELECT COUNT(*) FROM SyncApplied") + ", refused " + N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State='refused'"));

                // ---------------------------------------------------------------- T2: his internet is down, three restarts
                Mark(2);
                await Until(() => Seen(3) && N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State<>'done'") == 0, "O T2: his offline work arrived", 1800);
                Say("O T2 after: " + Line(_admin));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr LIKE 'T2-%'"), Is.EqualTo(9), "12 created offline, 3 deleted offline");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Modifié T2-%'"), Is.EqualTo(3));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Modifié hors ligne%'"), Is.EqualTo(3));
                Assert.That(N(_admin, Money), Is.EqualTo(10045 + 20000 + 1500));
                Assert.That(N(_admin, Dupes), Is.Zero);

                // ---------------------------------------------------------------- T3 / T4 / T5: both offline
                long shared = Save(() => loans.Save(Advance(Id("SAIDI"), 10000m))).Value;
                Mark(3);
                await Until(() => Seen(4), "O sees SIG-P-4 (he goes offline now)", 900);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 2 : 10));
                Counted.Unplug(true);
                Say("O T3: offline");
                for (int day = 0; day < 3; day++)
                {
                    Save(() => days.Save(Day(Id("BENALI"), D0.AddDays(7 + day))));
                    Save(() => days.Save(Day(Id("KACI"), D0.AddDays(7 + day))));
                }
                Employee bo = employees.Get(Id("BENALI")); bo.Address = "Bureau"; Save(() => employees.Update(bo));
                Employee ko = employees.Get(Id("KACI")); ko.Poste = "Chef (bureau)"; Save(() => employees.Update(ko));
                Loan lo = loans.Get(shared); lo.Principal = 11000m; lo.MonthlyInstallment = 11000m; Save(() => loans.Save(lo));
                Save(() => days.Save(Day(Id("SAIDI"), D0.AddDays(21))));
                Mark(4);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 25 : 75));
                Counted.Unplug(false);
                _host.SyncNow();
                await Until(() => Seen(5) && N(_admin, Undone) == 0, "O T3: back, and his offline work arrived", 1200);
                List<SyncDecisionRow> d = _host.Sync.Decisions();
                Say("O T3 after: " + Line(_admin));
                Say("O T3 BENALI address " + S(_admin, "SELECT Address FROM Employees WHERE LastNameFr='BENALI'") + " + department " + S(_admin, "SELECT Department FROM Employees WHERE LastNameFr='BENALI'")
                    + "; KACI poste " + S(_admin, "SELECT Poste FROM Employees WHERE LastNameFr='KACI'") + " (history: " + N(_admin, "SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste'") + " line(s))");
                foreach (SyncDecisionRow x in d)
                    Say("O T4 decision waiting: " + x.What + " / " + x.Field + " — office " + x.OurValue + " (" + x.OurAuthor + ", " + x.OurUtc + ") vs online " + x.TheirValue + " (" + x.TheirAuthor + ", " + x.TheirUtc + ")");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId IN (" + Id("BENALI") + "," + Id("KACI") + ")"), Is.EqualTo(12), "both sets of days");
                Assert.That(S(_admin, "SELECT Address FROM Employees WHERE LastNameFr='BENALI'"), Is.EqualTo("Bureau"));
                Assert.That(S(_admin, "SELECT Department FROM Employees WHERE LastNameFr='BENALI'"), Is.EqualTo("Atelier"), "different fields: both kept");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste'"), Is.GreaterThan(0), "the same field: the earlier value in the history");
                Assert.That(d.Any(x => x.Field == "Principal" && x.TheirAuthor != null && x.OurAuthor != null), Is.True, "T4: the money waits, both values and both authors");
                Assert.That(N(_admin, "SELECT CAST(Principal AS INTEGER) FROM Loans WHERE Id=" + shared), Is.EqualTo(11000), "T4: nothing overwritten");
                string saidi = S(_admin, "SELECT IFNULL(CheckIn,'-') || '/' || IFNULL(CheckOut,'-') FROM AttendanceRecords WHERE EmployeeId=" + Id("SAIDI") + " AND WorkDate LIKE '" + D0.AddDays(21).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "%'");
                Say("O T5 SAIDI's day typed on both: rows " + N(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + Id("SAIDI") + " AND WorkDate LIKE '" + D0.AddDays(21).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "%'") + ", hours " + saidi);
                Assert.That(saidi, Is.EqualTo("08:00/16:00"), "T5: a blank field never overwrites a real entry");
                Assert.That(N(_admin, Dupes), Is.Zero, "T5: one row per employee and day");

                // ---------------------------------------------------------------- T6: cut at 30 / 60 / 90 %
                long t6 = N(_admin, "SELECT COUNT(*) FROM AttendanceRecords");
                Mark(5);
                await Until(() => Seen(6) && N(_admin, Undone) == 0 && N(_admin, "SELECT COUNT(*) FROM AttendanceRecords") >= t6 + 600, "O T6: the 600 saves arrived", 2400);
                Say("O T6 after: attendance +" + (N(_admin, "SELECT COUNT(*) FROM AttendanceRecords") - t6) + ", duplicates " + N(_admin, Dupes) + ", applied " + N(_admin, "SELECT COUNT(*) FROM SyncApplied"));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM AttendanceRecords") - t6, Is.EqualTo(600));
                Assert.That(N(_admin, Dupes), Is.Zero);

                // ---------------------------------------------------------------- T7: a renewal while 40 wait on his PC
                long t7 = N(_admin, "SELECT COUNT(*) FROM AttendanceRecords");
                Mark(6);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 5 : 30)); // he is offline with his 40
                Renew();
                _host.Retry();
                Say("O T7: renewal applied, the office's program asked the server again");
                await Until(() => Seen(7) && N(_admin, "SELECT COUNT(*) FROM AttendanceRecords") == t7 + 40, "O T7: his 40 saves arrived after the renewal", 1200);
                await Until(() => Seen(8) && _host.IsBusy("loans"), "O T7: he still announces his section (« loans ») after the renewal", 600);

                // T4 ends: the administrator chooses his amount; it then counts here and reaches his PC.
                List<SyncDecisionRow> open = _host.Sync.Decisions();
                Say("O T4: " + open.Count + " decision line(s) waited until now; the administrator takes the online user's amount");
                foreach (SyncDecisionRow x in open) _host.Sync.Choose(x.Id, true, "Direction");
                _host.RingSync();
                Assert.That(N(_admin, "SELECT CAST(Principal AS INTEGER) FROM Loans WHERE Id=" + shared), Is.EqualTo(13000), "T4: his amount, once chosen");
                Assert.That(N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State<>'done'"), Is.Zero, "nothing of his left waiting");
                Mark(8);
                Say("O done. " + Line(_admin) + ", money " + N(_admin, Money) + ", server calls " + Counted.Calls);
                await Task.Delay(TimeSpan.FromSeconds(Local ? 10 : 60)); // SIG-O-8 leaves for him
                await _host.Remove(nadia);
            }
            finally
            {
                try { _host?.Dispose(); } catch (Exception) { }
                SQLiteConnection.ClearAllPools();
            }
        }

        private static string Run(string exe, string args)
        {
            using (Process p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true }))
            {
                string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0) throw new InvalidOperationException(exe + " " + args + ": " + o);
                return o;
            }
        }
    }
}
