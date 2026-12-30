using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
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
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.54.0: the administrator's PC and two online users, through the real server logic (core.ts, run by node on
    /// memory tables). Skipped where node 24 is not installed.
    /// With ONLINE_REAL = the test licence file, the very same proof runs on the REAL Supabase project instead: the
    /// real functions, the real database, the real Realtime. Its controls then act for real: the subscription is
    /// changed in the licence database, « no connection » unplugs the online PCs' own connection, and the search for
    /// readable data covers every byte the program sent and every row the server keeps.
    /// </summary>
    [TestFixture, NonParallelizable]
    public sealed partial class OnlineLinkTests
    {
        private sealed class Plain : ILocalCipher
        {
            public string Protect(string s) => s;
            public string Unprotect(string s) => s;
        }

        private sealed class Log : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { if (m.StartsWith("Sync", StringComparison.Ordinal)) TestContext.Progress.WriteLine("  info: " + m); }
            public void Warn(string m) => TestContext.Progress.WriteLine("  warn: " + m);
            public void Error(string m) { }
            public void Error(string m, Exception e) { }
        }

        private static readonly HttpClient Http = new HttpClient();
        private static readonly string Real = Environment.GetEnvironmentVariable("ONLINE_REAL");
        private const string RealUrl = "https://bajiomgtkpdqyvgpigsc.supabase.co/functions/v1";
        private static readonly ConcurrentQueue<string> Wire = new ConcurrentQueue<string>();
        private readonly List<Counted> _servers = new List<Counted>();
        private JObject _lic;
        private string _key = "k", _backend;

        /// <summary>The server as the program sees it, counted; on the real server it can also be unplugged.</summary>
        private sealed class Counted : IOnlineServer
        {
            public static int Calls;
            private readonly IOnlineServer _in;
            private readonly List<OnlineLine> _lines = new List<OnlineLine>();
            private bool _down;
            public bool Member;
            public Counted(IOnlineServer inner) { _in = inner; }

            public Task<JObject> Call(string op, object body, CancellationToken ct)
            {
                if (_down) throw new HttpRequestException("unplugged");
                Interlocked.Increment(ref Calls);
                Wire.Enqueue(JsonConvert.SerializeObject(body));
                return _in.Call(op, body, ct);
            }

            public OnlineLine Line()
            {
                OnlineLine l = _in.Line();
                l.Unplugged = _down;
                lock (_lines) _lines.Add(l);
                return l;
            }

            public void Unplug(bool down)
            {
                _down = down;
                lock (_lines) foreach (OnlineLine l in _lines) l.Unplugged = down;
            }
        }

        private IOnlineServer Server(bool member)
        {
            var s = new Counted(new OnlineServer(_url + "/activate", _key)) { Member = member };
            lock (_servers) _servers.Add(s);
            return s;
        }

        /// <summary>The live licence database, through the signed-in Supabase CLI (the real-server run only).</summary>
        private JArray Sql(string sql)
        {
            // The CLI goes through Supabase's management API, which sometimes answers « 502, retry in 60 s »: that is the
            // tool, not what is proved here, so it is asked again (at most three times).
            for (int attempt = 1; ; attempt++)
                try { return SqlOnce(sql); }
                catch (InvalidOperationException ex) when (attempt < 3 && ex.Message.Contains("\"retryable\":true")) { Thread.Sleep(60000); }
        }

        private JArray SqlOnce(string sql)
        {
            string f = Path.Combine(_dir ?? Path.GetTempPath(), "q-" + Guid.NewGuid().ToString("N") + ".sql");
            File.WriteAllText(f, sql);
            string cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "supabase.cmd");
            using (Process p = Process.Start(new ProcessStartInfo("cmd.exe", "/c \"\"" + cli + "\" db query --linked -f \"" + f + "\"\"")
                { WorkingDirectory = _backend, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true }))
            {
                Task<string> err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                File.Delete(f);
                int i = o.IndexOf('{');
                if (i < 0) throw new InvalidOperationException("sql: " + o + err.Result);
                return (JArray)JObject.Parse(o.Substring(i))["rows"] ?? throw new InvalidOperationException("sql: " + o);
            }
        }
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
            OnlineLine.Trace = s => TestContext.Progress.WriteLine(DateTime.Now.ToString("ss.fff") + " " + s);
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "backend", "scripts", "online-dev-server.ts"))) root = Path.GetDirectoryName(root);
            int port = 20000 + Process.GetCurrentProcess().Id % 9000 + TestContext.CurrentContext.Random.Next(900);
            _backend = root == null ? null : Path.Combine(root, "backend");
            OnlineLine.Wire = t => Wire.Enqueue(t);
            if (Real != null)
            {
                _lic = JObject.Parse(File.ReadAllText(Real));
                _key = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;
                _url = RealUrl;
            }
            else if (root != null)
                try
                {
                    _node = Process.Start(new ProcessStartInfo("node", "\"" + Path.Combine(root, "backend", "scripts", "online-dev-server.ts") + "\" " + port)
                        { UseShellExecute = false, CreateNoWindow = true });
                }
                catch (System.ComponentModel.Win32Exception) { }
            if (Real == null)
            {
                _url = "http://127.0.0.1:" + port + "/functions/v1";
                for (int i = 0; _node != null && !_node.HasExited && i < 50; i++)
                    try { await Control("{}"); break; } catch (HttpRequestException) { await Task.Delay(100); }
                if (_node == null || _node.HasExited) Assert.Ignore("node 24 is needed for the online server logic.");
            }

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
            lock (_servers) _servers.Clear();
            OnlineLine.Wire = null;
            try { if (_node != null && !_node.HasExited) _node.Kill(); } catch (InvalidOperationException) { }
            SQLiteConnection.ClearAllPools();
            try { if (_dir != null) Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private OnlineHost NewHost() => new OnlineHost(Server(false), _admin, _uow, _dir, new Plain(), new Log(),
            () => new { productKey = "payroll", licenseKey = Real == null ? "PAY-TEST-TEST-TEST" : (string)_lic["key"], deviceId = Real == null ? "PC-ADMIN" : (string)_lic["host"] })
        {
            Backup = () => { _backups++; return true; },
            AdminName = () => "Direction",
            Approve = (n, p) => Task.FromResult(_answer(n, p))
        };

        private async Task<JObject> Control(string json)
        {
            if (Real != null) return await Task.Run(() => RealControl(JObject.Parse(json)));
            HttpResponseMessage r = await Http.PostAsync(_url + "/control", new StringContent(json, Encoding.UTF8, "application/json"));
            return JObject.Parse(await r.Content.ReadAsStringAsync());
        }

        /// <summary>The same controls, for real: calls counted by the program, the licence database, the online PCs' own cable.</summary>
        private JObject RealControl(JObject c)
        {
            string lid = (string)_lic["id"];
            var r = new JObject { ["calls"] = Counted.Calls, ["messages"] = OnlineLine.Sent + OnlineLine.Received };
            if (c["subscription"] != null)
                Sql("update license_modules set enabled = " + ((string)c["subscription"] == "off" ? "false" : "true") + ", seats = coalesce(seats, 3), expires_at = " + ((string)c["subscription"] == "ended" ? "now() - interval '1 day'" : "null")
                    + " where module_key = 'online' and license_id = '" + lid + "'");
            if (c["seats"] != null) Sql("update license_modules set seats = " + (int)c["seats"] + " where module_key = 'online' and license_id = '" + lid + "'");
            if (c["until"] != null)
                Sql("update license_modules set expires_at = " + (c["until"].Type == JTokenType.Null ? "null" : "'" + ((DateTime)c["until"]).ToUniversalTime().ToString("o") + "'")
                    + " where module_key = 'online' and license_id = '" + lid + "'");
            if (c["down"] != null) lock (_servers) foreach (Counted s in _servers.Where(x => x.Member)) s.Unplug((bool)c["down"]);
            if (c["find"] != null)
            {
                string f = ((string)c["find"]).Replace("'", "''");
                bool sent = Wire.Any(w => w.Contains((string)c["find"]));
                JToken kept = Sql("select (select count(*) from online_messages where body like '%" + f + "%') + (select count(*) from online_blobs where data like '%" + f + "%') "
                    + "+ (select count(*) from online_members where coalesce(device_hash,'') like '%" + f + "%') as n")[0]["n"];
                TestContext.WriteLine("search « " + c["find"] + " »: in what was sent " + sent + ", rows kept by the server " + kept);
                r["find"] = sent || (long)kept > 0;
            }
            if (c["rows"] != null)
            {
                JToken n = Sql("select (select count(*) from online_workspaces) as online_workspaces, (select count(*) from online_members) as online_members, "
                    + "(select count(*) from online_messages) as online_messages, (select count(*) from online_blobs) as online_blobs")[0];
                r["rows"] = new JObject(((JObject)n).Properties().Select(x => new JProperty(x.Name, (int)x.Value)));
            }
            return r;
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
            if (Real != null) seconds *= 3; // the real server: a cold start, a slower database
            string dir = Path.Combine(_dir, pc);
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(seconds)))
                await OnlineMember.Join(Server(true), u.Code.ToLowerInvariant().Replace("-", " "), pc, pc, dir, new Plain(), null, limit.Token);
            return Open(pc);
        }

        private Pc Open(string pc)
        {
            var p = new Pc { Dir = Path.Combine(_dir, pc) };
            p.Db = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(p.Dir), "optipaie.db"));
            MemberFile f = OnlineFile.Read<MemberFile>(OnlineFile.Member(p.Dir), new Plain());
            p.Link = new OnlineMember(Server(true), f, p.Dir, pc, p.Db, new Plain(), new Log());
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
        public async Task Two_people_see_the_same_data_and_both_save_in_the_same_section()
        {
            OnlineUser a = await _host.TurnOn(User("Amine", UserRole.Hr)), b = await _host.TurnOn(User("Nadia", UserRole.Hr));
            Assert.That(_backups, Is.EqualTo(1), "one full backup, before the first upload");
            using (Pc pa = await Join(a, "PC-A"))
            using (Pc pb = await Join(b, "PC-B"))
            {
                Assert.That(Sees(pa.Db, "BENALI") && Sees(pb.Db, "BENALI"));
                await Until(() => pa.Link.Connected && pb.Link.Connected, "both connected");

                pa.Link.Enter("employees");
                // 1.66: Nadia and the administrator were REFUSED (« Amine travaille dans cette partie ») while Amine was there:
                //   Assert.Throws<SectionBusyException>(...).UserName == "Amine". 1.69.0 (brief, Part 1): nobody is refused for
                //   that any more; she still SEES that he is there, and both saves go (field-level merge, OfflineSyncTests P7-P10).
                await Until(() => pb.Link.IsBusy("employees"), "Nadia sees Amine is there");
                Assert.DoesNotThrow(() => pb.Link.BeforeWrite("employees"), "Nadia is not refused");
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("ADMIN-SAME-TIME")).IsSuccess, "the administrator is not refused either");

                var sw = Stopwatch.StartNew();
                Assert.That(Save(pa.Link.BeforeWrite, pa.Employees, Emp("FROM-A")).IsSuccess);
                TestContext.WriteLine("save: " + sw.ElapsedMilliseconds + " ms");
                // 1.68.0: kept on his PC first (in his change log), then at the office within seconds.
                Assert.That(Sees(pa.Db, "FROM-A"), "kept on his PC at once");
                await Until(() => Sees(_admin, "FROM-A"), "at the office");
                await Until(() => Sees(pb.Db, "FROM-A"), "Nadia sees it");
                TestContext.WriteLine("seen by the other PC: " + sw.ElapsedMilliseconds + " ms");
                // 1.66: refused, then saved once Amine left the section. 1.69.0: she saves while he is still there.
                pb.Link.Enter("employees");
                Assert.That(Save(pb.Link.BeforeWrite, pb.Employees, Emp("FROM-B")).IsSuccess, "Nadia saves while Amine is in the same section");
                Assert.That(Sees(pb.Db, "FROM-B"), "kept on her PC at once");
                pa.Link.Enter("leave");
                await Until(() => Sees(_admin, "FROM-B"), "at the office");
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
        public async Task A_PC_set_to_Arabic_opens_the_online_copy_in_Arabic()
        {
            // 1.61.2: the language chosen on his first screen is his own; the office's (French here) never travels.
            using (SQLiteConnection c = _admin.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
            { q.CommandText = "INSERT OR REPLACE INTO AppSettings(SettingKey,SettingValue,CreatedAtUtc,UpdatedAtUtc) VALUES('LANGUAGE','fr',datetime('now'),datetime('now'))"; q.ExecuteNonQuery(); }
            string dir = Path.Combine(_dir, "PC-AR");
            Directory.CreateDirectory(dir);
            var own = new SqliteConnectionFactory(Path.Combine(dir, "optipaie.db"));
            using (SQLiteConnection c = own.CreateOpenConnection())
            {
                new MigrationRunner(c).Run();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "INSERT OR REPLACE INTO AppSettings(SettingKey,SettingValue,CreatedAtUtc,UpdatedAtUtc) VALUES('LANGUAGE','ar',datetime('now'),datetime('now')),('THEME','dark',datetime('now'),datetime('now'))";
                    q.ExecuteNonQuery();
                }
            }
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            using (Pc p = await Join(u, "PC-AR"))
            {
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM AppSettings WHERE SettingKey='LANGUAGE' AND SettingValue='ar'"), Is.EqualTo(1), "opens in Arabic");
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM AppSettings WHERE SettingKey='THEME' AND SettingValue='dark'"), Is.EqualTo(1), "and in his colours");
            }
            using (Pc q = await Join(await _host.TurnOn(User("Nadia", UserRole.Hr)), "PC-NEW"))
                Assert.That(Count(q.Db, "SELECT COUNT(*) FROM AppSettings WHERE SettingKey='LANGUAGE'"), Is.Zero, "a PC with nothing of its own: the default, never the office's");
        }

        [Test]
        public async Task His_own_password_stays_on_his_PC_and_an_office_reset_asks_him_for_a_new_one()
        {
            // 1.61.1: no password hash leaves the office; his PC keeps its own; « Réinitialiser le mot de passe » reaches it.
            long id = User("Karim", UserRole.Hr);
            var users = new UserService(_uow, new SettingsService(_uow), AccessContext.Unrestricted);
            Assert.That(users.ChangePassword(id, "Initial-du-bureau", mustChangePassword: true).IsSuccess);
            string Salt(SqliteConnectionFactory f) { using (IUnitOfWork w = new UnitOfWorkFactory(f).Create()) return w.Users.GetById(id).Salt; }
            User Copy(SqliteConnectionFactory f) { using (IUnitOfWork w = new UnitOfWorkFactory(f).Create()) return w.Users.GetById(id); }

            OnlineUser k = await _host.TurnOn(id);
            Pc p = await Join(k, "PC-K");
            string stamp1;
            try
            {
                User mine = Copy(p.Db);
                Assert.That(mine.PasswordHash, Is.Empty, "the office password hash never travels");
                Assert.That(mine.Salt, Is.EqualTo(ReplicaCopy.ResetStamp(Salt(_admin))).And.Not.EqualTo(Salt(_admin)), "only a fingerprint of the salt");
                stamp1 = mine.Salt;
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.Choose), "first opening: he chooses his own");
                Assert.Throws<ArgumentException>(() => p.Link.SetOwnPassword("court", stamp1), "at least 10 characters");
                p.Link.SetOwnPassword("Karim-chez-lui-1", stamp1);
                Assert.That(p.Link.CheckOwnPassword("Karim-chez-lui-1"), Is.True);
                Assert.That(p.Link.CheckOwnPassword("Initial-du-bureau"), Is.False, "the administrator's one does not open his PC");
                Assert.That(p.Link.CheckOwnPassword(""), Is.False);
            }
            finally { p.Dispose(); }

            Assert.That(File.ReadAllText(OnlineFile.Member(p.Dir)), Does.Not.Contain("Karim-chez-lui-1"), "only a salted hash is kept");
            Assert.That(Salt(_admin), Is.Not.EqualTo(stamp1).And.Not.Contain("Karim"), "nothing of it at the office");

            p = Open("PC-K"); // the PC is opened again
            try
            {
                Assert.That(p.Link.CheckOwnPassword("Karim-chez-lui-1"), Is.True, "kept on his PC");
                User mine = Copy(p.Db);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.SignIn), "« à changer » from the creation is already answered");

                // He forgot it: the administrator presses « Réinitialiser le mot de passe ».
                Assert.That(users.ChangePassword(id, "Temporaire-2026", mustChangePassword: true).IsSuccess);
                await Until(() => Copy(p.Db).Salt != stamp1, "the reset reaches his PC");
                mine = Copy(p.Db);
                Assert.That(mine.PasswordHash, Is.Empty);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.ChooseAfterReset), "next opening: a new one, the old one is not asked");
                p.Link.SetOwnPassword("Nouveau-mot-2026", mine.Salt);
                Assert.That(p.Link.CheckOwnPassword("Karim-chez-lui-1"), Is.False);
                Assert.That(p.Link.CheckOwnPassword("Nouveau-mot-2026"), Is.True);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.SignIn), "asked once, not at every opening");

                // Anything else about him that changes at the office (his role, his name) does not ask him again.
                using (IUnitOfWork w = _uow.Create()) { User u = w.Users.GetById(id); u.FullName = "Karim B."; w.Users.Update(u); }
                await Until(() => Copy(p.Db).FullName == "Karim B.", "the name change arrives");
                mine = Copy(p.Db);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.SignIn));
            }
            finally { p.Dispose(); }

            OnlineMember.Forget(p.Dir); // « Retirer l'accès »: his copy and his password go together
            Assert.That(File.Exists(OnlineFile.Member(p.Dir)), Is.False);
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
                Assert.DoesNotThrow(() => p.Link.BeforeWrite("employees"), "1.68.0: with the office closed he goes on working (his saves wait)");
                (_host = NewHost()).Start();
                await Until(() => p.Link.Connected, "and back as soon as he opens it again");

                // 1.61.1: in the users screen he is still « connected », never « pas encore connecté » again after a restart
                for (int i = 0; i < 2; i++)
                {
                    _host.Dispose();
                    (_host = NewHost()).Start();
                    await Until(() => p.Link.Connected, "back after restart " + (i + 2));
                    await Task.Delay(1500); // the mailbox and the members' list are read again
                    OnlineUser again = _host.Users.Single(x => x.UserId == u.UserId);
                    Assert.That(again.Asking, Is.Null, "his PC, already allowed, is not asking to join again");
                    Assert.That(again.Pc, Is.Not.Null.And.Not.Empty, "his PC is named");
                }
            }
        }

        private static int Count(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return Convert.ToInt32(q.ExecuteScalar()); }
        }

        private static T With<T>(Action<string> guard, Func<T> save)
        {
            SectionGuard.BeforeWrite = guard;
            try { return save(); } finally { SectionGuard.BeforeWrite = null; }
        }

        [Test]
        public async Task What_he_adds_while_the_office_is_closed_is_there_the_next_morning_once()
        {
            OnlineUser u = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                long e = Count(_admin, "SELECT Id FROM Employees LIMIT 1");
                DateTime d = DateTime.Today;
                var office = new AttendanceService(_uow, AccessContext.Unrestricted);
                office.SetDayStatus(e, d.AddDays(-9), AttendanceStatus.HalfDay);
                await Until(() => Count(p.Db, "SELECT COUNT(*) FROM AttendanceRecords") == 1, "he has the office's day");

                _host.Dispose(); // the accountant goes home at five
                await Until(() => !p.Link.Connected, "the office is closed");
                var days = new AttendanceService(new UnitOfWorkFactory(p.Db), AccessContext.Unrestricted);
                var loans = new LoanService(new UnitOfWorkFactory(p.Db), AccessContext.Unrestricted);
                for (int i = 1; i <= 3; i++) Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(e, d.AddDays(-i), AttendanceStatus.Absent)).IsSuccess);
                Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(e, d.AddDays(-2), AttendanceStatus.HalfDay)).IsSuccess, "he corrects what he just entered");
                var advance = new Loan { EmployeeId = e, Type = LoanType.Advance, Principal = 5000m, MonthlyInstallment = 5000m, StartYear = d.Year, StartMonth = d.Month };
                Assert.That(With(p.Link.BeforeWrite, () => loans.Save(advance)).IsSuccess);
                Assert.That(p.Link.Sync.Status().Waiting, Is.GreaterThan(0), "kept on his PC, waiting for the office");
                Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Loans"), Is.EqualTo(1), "he sees his own entry");

                // 1.68.0 (L4): he also CHANGES what already exists, and creates anything, with the office closed.
                Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(e, d.AddDays(-9), AttendanceStatus.Absent)).IsSuccess, "he changes the office's day");
                var loan = new Loan { EmployeeId = e, Type = LoanType.Loan, Principal = 5000m, MonthlyInstallment = 500m, StartYear = d.Year, StartMonth = d.Month };
                Assert.That(With(p.Link.BeforeWrite, () => loans.Save(loan)).IsSuccess, "a loan too");
                Assert.That(Save(p.Link.BeforeWrite, p.Employees, Emp("X")).IsSuccess, "and a new employee");
                Assert.That(Count(_admin, "SELECT (SELECT COUNT(*) FROM Loans) + (SELECT COUNT(*) FROM AttendanceRecords)"), Is.EqualTo(1), "nothing written at the office while it is closed");
                Assert.That((bool)(await Control("{\"find\":\"5000\"}"))["find"], Is.False, "the server cannot read it");

                // In the meantime the office's own numbers moved on: no row may be overwritten.
                office.SetDayStatus(e, d.AddDays(-20), AttendanceStatus.Absent);
                new LoanService(_uow, AccessContext.Unrestricted).Save(new Loan { EmployeeId = e, Type = LoanType.Advance, Principal = 700m, MonthlyInstallment = 700m, StartYear = d.Year, StartMonth = d.Month });

                for (int morning = 1; morning <= 3; morning++) // the next one, then two more restarts
                {
                    (_host = NewHost()).Start();
                    await Until(() => p.Link.Connected && p.Link.Sync.Status().Waiting == 0 && Count(p.Db, "SELECT COUNT(*) FROM Loans") == 3, "everything is in, morning " + morning, 40);
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(5), "3 days + the office's 2");
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE Status=" + (int)AttendanceStatus.HalfDay), Is.EqualTo(1), "with his correction, and his change of the office's day");
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM Loans"), Is.EqualTo(3));
                    Assert.That(Count(_admin, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"), Is.EqualTo(10700));
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr='X'"), Is.EqualTo(1), "his new employee, once");
                    // 1.68.0: every save carries its author; each is applied once (his program writes his journal lines itself).
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State='done' AND Body LIKE '%\"Author\":\"nadia\"%'"), Is.EqualTo(Count(_admin, "SELECT COUNT(*) FROM SyncInbox")), "every save written as his");
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(Count(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State='done'")), "each applied once");
                    Assert.That(Count(p.Db, "SELECT COUNT(*) FROM Loans"), Is.EqualTo(3), "and both PCs agree");
                    Assert.That(Count(p.Db, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(5));
                    if (morning < 3) { _host.Dispose(); await Until(() => !p.Link.Connected, "closed"); }
                }
                Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(e, d.AddDays(-9), AttendanceStatus.Absent)).IsSuccess, "with the office open he changes too");
            }
        }

        [Test]
        public async Task A_screen_left_open_frees_its_section()
        {
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                p.Link.Enter("employees");
                await Until(() => _host.IsBusy("employees"), "he holds it"); // 1.66: _host.BeforeWrite threw
                p.Link.Away(true); // five minutes without a key or a click
                await Until(() => !_host.IsBusy("employees"), "free while he is away");
                p.Link.Away(false);
                await Until(() => _host.IsBusy("employees"), "his again when he comes back"); // 1.66: _host.BeforeWrite threw
                p.Link.Enter("leave");

                _host.Enter("payroll");
                await Until(() => p.Link.IsBusy("payroll"), "the administrator holds payroll");
                _host.Away(true); // the accountant leaves the payroll screen open all day
                await Until(() => !p.Link.IsBusy("payroll"), "free");
                Assert.DoesNotThrow(() => p.Link.BeforeWrite("payroll"));
                _host.Away(false);
                await Until(() => p.Link.IsBusy("payroll"), "his again");
            }
        }

        [Test]
        public async Task Nobody_asks_the_server_when_nothing_happens()
        {
            OnlineUser a = await _host.TurnOn(User("Amine", UserRole.Hr)), b = await _host.TurnOn(User("Nadia", UserRole.Hr));
            using (Pc pa = await Join(a, "PC-A"))
            using (Pc pb = await Join(b, "PC-B"))
            {
                await Until(() => pa.Link.Connected && pb.Link.Connected, "both connected");
                await Task.Delay(3000);
                JObject before = await Control("{}");
                pa.Link.Enter("employees");
                Assert.That(Save(pa.Link.BeforeWrite, pa.Employees, Emp("FROM-A")).IsSuccess);
                await Until(() => Sees(pb.Db, "FROM-A"), "the other sees it");
                await Task.Delay(5000); // the answers settle
                JObject saved = await Control("{}");
                TestContext.WriteLine("one save, 2 online users: calls " + ((int)saved["calls"] - (int)before["calls"]) + ", messages " + ((int)saved["messages"] - (int)before["messages"]));
                // 1.68.0: a save now goes through the change log (a few calls, batched); when nothing happens, nothing is asked.
                Assert.That((int)saved["calls"] - (int)before["calls"], Is.LessThanOrEqualTo(8), "a few calls for a save, never more");
                await Task.Delay(20000);
                JObject after = await Control("{}");
                Assert.That((int)after["calls"], Is.EqualTo((int)saved["calls"]), "not one call while nothing happens");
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
            await Task.Delay(Real != null ? 8000 : 1000); // his request is in (the real server: a cold start, a slower database)
            int before = (int)(await Control("{}"))["calls"];
            await Task.Delay(4000);
            Assert.That((int)(await Control("{}"))["calls"] - before, Is.Zero);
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
                await Until(() => p1.Link.Connected, "the first PC is in");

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
            Assert.That(((JObject)(await Control("{\"rows\":true}"))["rows"]).Properties().Sum(x => (int)x.Value), Is.Zero, "the cloud copy is deleted");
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
                // 1.66: the office's save was refused while he was in the section; 1.69.0: shown in « who is where », never a refusal.
                await Until(() => _host.IsBusy("employees"), "he holds the section");
                {
                    await Control("{\"silent\":true}"); // as the real server sometimes does: nobody is told he left
                    Cable(true, true);
                    var lost = Stopwatch.StartNew();
                    // 1.66: the office waited (up to 150 s) until the lost connection freed the section, then saved.
                    // 1.69.0: the office never waits for anybody's section: it saves at once, and it is measured.
                    Assert.That(Save(_host.BeforeWrite, _employees, Emp("OFFLINE-ADMIN")).IsSuccess);
                    TestContext.WriteLine("the office saved " + lost.ElapsedMilliseconds + " ms after his connection was lost");
                    Assert.That(lost.ElapsedMilliseconds, Is.LessThan(10000), "at once, not after the section is freed");
                    Assert.That(Sees(p.Db, "BENALI"), "he still reads");
                    // 1.68.0 (L4): without internet he writes too; it waits on his PC.
                    Assert.That(Save(p.Link.BeforeWrite, p.Employees, Emp("OFFLINE-USER")).IsSuccess);
                    Assert.That(Sees(p.Db, "OFFLINE-USER"), "kept on his PC");
                    Assert.That(Sees(_admin, "OFFLINE-USER"), Is.False, "not at the office yet");
                }
                Cable(true, false);
                await Until(() => Sees(p.Db, "OFFLINE-ADMIN"), "what he missed arrives", 40);
                await Until(() => Sees(_admin, "OFFLINE-USER"), "what he typed offline arrives, once", 60);
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr='OFFLINE-USER'"), Is.EqualTo(1));

                // The subscription ends: the online user reads, the administrator works as always.
                await Control("{\"subscription\":\"ended\"}");
                _host.Retry(); // the slow check, now
                await Until(() => _host.Problem == "subscription_ended", "the administrator is informed", 60);
                await Until(() => !p.Link.Connected, "and the online user is on his own");
                await Until(() => p.Link.Ended == "subscription_ended", "he reads why (not « the office is closed »)", 20);
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("AFTER-END-USER"))).Reason, Is.EqualTo(SectionBusyReason.Ended));
                await Task.Delay(6000); // his PC looked at the server again
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("AFTER-END")).IsSuccess);
                Assert.That(Sees(p.Db, "BENALI"));
                Assert.That(p.Closed, Is.False);
            }
        }

        [Test]
        public async Task A_PC_that_missed_the_end_notice_reads_the_truth_without_a_restart_and_the_office_always_saves()
        {
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Hr));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                p.Link.Enter("employees");
                // 1.66: the office's save was refused while he was in the section; 1.69.0: shown in « who is where », never a refusal.
                await Until(() => _host.IsBusy("employees"), "he holds the section");

                // 1. The office simply closes, the subscription runs: « closed » is the truth, and the server says nothing else.
                _host.Dispose();
                await Until(() => !p.Link.Connected, "told the office closed", 5);
                await Task.Delay(3000);
                Assert.That(p.Link.Ended, Is.Null, "a closed office is not an ended subscription");
                // 1.68.0 (L4): with the office closed he still saves; it waits on his PC.
                Assert.That(Save(p.Link.BeforeWrite, p.Employees, Emp("CLOSED-USER")).IsSuccess, "saved on his PC, waiting");
                (_host = NewHost()).Start();
                await Until(() => p.Link.Connected, "back");
                await Until(() => Sees(_admin, "CLOSED-USER"), "what he typed while it was closed arrives", 40);
                p.Link.Enter("leave");
                await Until(() => { try { return Save(_host.BeforeWrite, _employees, Emp("OFFICE-2")).IsSuccess; } catch (SectionBusyException) { return false; } }, "the office saves", 20);
                p.Link.Enter("employees");
                await Until(() => _host.IsBusy("employees"), "he holds the section again"); // 1.66: _host.BeforeWrite threw

                // 2. The subscription ends and the office closes before its own check: the notice is never sent to his PC.
                await Control("{\"subscription\":\"ended\"}");
                _host.Dispose();
                var sw = Stopwatch.StartNew();
                await Until(() => p.Link.Ended == "subscription_ended", "he reads that the subscription ended, without a restart", 15);
                TestContext.WriteLine("the missed end was read after " + sw.ElapsedMilliseconds + " ms");
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("ENDED-USER"))).Reason, Is.EqualTo(SectionBusyReason.Ended));

                // 3. The office: closed program, ended subscription, his PC still « in » employees — it saves, at once, every time.
                (_host = NewHost()).Start();
                sw.Restart();
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("OFFICE-3")).IsSuccess, "the office saves right after opening");
                _host.Retry();
                await Until(() => _host.Problem == "subscription_ended", "the office learns it", 60);
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("OFFICE-4")).IsSuccess, "after learning it");
                p.Link.Enter("leave");
                p.Link.Enter("employees"); // his PC tries again: nothing reaches the office
                await Task.Delay(2000);
                Assert.That(Save(_host.BeforeWrite, _employees, Emp("OFFICE-5")).IsSuccess, "while his PC tries again");
                Assert.That(Assert.Throws<SectionBusyException>(() => Save(p.Link.BeforeWrite, p.Employees, Emp("ENDED-USER-2"))).Reason, Is.EqualTo(SectionBusyReason.Ended));
                foreach (string n in new[] { "OFFICE-2", "OFFICE-3", "OFFICE-4", "OFFICE-5" }) Assert.That(Sees(_admin, n), n);
                Assert.That(Sees(_admin, "ENDED-USER"), Is.False, "nothing new of his passed after the end");
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM Employees WHERE LastNameFr='CLOSED-USER'"), Is.EqualTo(1), "what he typed before the end stays, once");
                TestContext.WriteLine("the office's three saves took " + sw.ElapsedMilliseconds + " ms in all (with the wait for the check)");

                // 4. Renewed: his PC goes on by itself, the office's save still goes.
                await Control("{\"subscription\":\"on\"}");
                _host.Retry();
                await Until(() => p.Link.Ended == null && p.Link.Connected, "renewed: he goes on", 60);
                await Until(() => _host.IsBusy("employees"), "the office sees him back in his section, without a new step from him", 20);
                p.Link.Enter("leave"); // one at a time again, as always: once he leaves the section, the office saves
                await Until(() => { try { return Save(_host.BeforeWrite, _employees, Emp("OFFICE-6")).IsSuccess; } catch (SectionBusyException) { return false; } }, "the office saves after the renewal", 20);
                Assert.That(p.Closed, Is.False);
            }
        }

        /// <summary>This PC's own cable to the server (the online PCs', or the office's), cut or back.</summary>
        private void Cable(bool members, bool cut)
        {
            lock (_servers) foreach (Counted s in _servers.Where(x => x.Member == members)) s.Unplug(cut);
        }

        [Test]
        public async Task When_the_office_vanishes_without_a_word_what_he_adds_waits_for_it()
        {
            OnlineUser u = await _host.TurnOn(User("Nadia", UserRole.Payroll));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                long e = Count(_admin, "SELECT Id FROM Employees LIMIT 1");
                await Control("{\"silent\":true}");
                Cable(false, true); // the office's PC goes to sleep: no goodbye
                await Task.Delay(7000);
                var days = new AttendanceService(new UnitOfWorkFactory(p.Db), AccessContext.Unrestricted);
                var sw = Stopwatch.StartNew();
                Assert.That(With(p.Link.BeforeWrite, () => days.SetDayStatus(e, DateTime.Today.AddDays(-1), AttendanceStatus.Absent)).IsSuccess);
                TestContext.WriteLine("the vanished office was noticed and the day kept for it in " + sw.ElapsedMilliseconds + " ms");
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(8000), "no long wait");
                Assert.That(p.Link.Sync.Status().Waiting > 0 || Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords") == 0, "his entry waits for the office");
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.Zero);
                Cable(false, false); // it wakes up
                await Until(() => p.Link.Sync.Status().Waiting == 0 && Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords") == 1, "the day reaches the office, once", 150);
            }
        }

        [Test]
        public async Task A_role_receives_only_what_it_may_open_and_read_only_changes_nothing()
        {
            Employee rich = Emp("SALARYMARK");
            rich.BaseSalary = 61234.57m;
            _employees.Create(rich);
            OnlineUser u = await _host.TurnOn(User("Lina", UserRole.ReadOnly));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                rich = _employees.GetByCompany(_company).First(e => e.LastNameFr == "SALARYMARK");
                rich.BaseSalary = 71234.57m; rich.Poste = "Changed";
                Assert.That(_employees.Update(rich).IsSuccess);
                await Until(() => { using (IUnitOfWork w = new UnitOfWorkFactory(p.Db).Create()) return w.Employees.GetByCompany(_company).Any(e => e.Poste == "Changed"); }, "the change reached his PC");
                SQLiteConnection.ClearAllPools();
                foreach (string f in Directory.GetFiles(p.Dir, "*", SearchOption.AllDirectories)) // every file of his PC, the journal included
                {
                    string bytes = null;
                    for (int i = 0; bytes == null && i < 50; i++) // a file being replaced at that instant is read again
                        try { using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var m = new MemoryStream()) { s.CopyTo(m); bytes = Encoding.GetEncoding(28591).GetString(m.ToArray()); } }
                        catch (FileNotFoundException) { if (!File.Exists(f)) bytes = string.Empty; else await Task.Delay(20); }
                        catch (IOException) { await Task.Delay(20); }
                    Assert.That(bytes, Is.Not.Null, "read " + Path.GetFileName(f));
                    Assert.That(bytes.Contains("61234") || bytes.Contains("71234"), Is.False, "no salary in " + Path.GetFileName(f));
                }
                using (IUnitOfWork w = new UnitOfWorkFactory(p.Db).Create())
                    Assert.That(w.Employees.GetByCompany(_company).All(e => e.BaseSalary == 0m), "no pay on his PC");
                // Even a tampered program that skips the permission check is refused by the administrator's PC. 1.68.0: the
                // refusal comes back as an answer (his save is kept in his log as « refusée », with the reason, never silently).
                Assert.That(Save(p.Link.BeforeWrite, p.Employees, Emp("X")).IsSuccess, "the tampered program keeps it on its own PC");
                await Until(() => p.Link.Sync.Status().Refused == 1, "the office refuses it, in words", 40);
                Assert.That(p.Link.Sync.Status().RefusedReasons.Single(), Does.Contain("permission"));
                Assert.That(Sees(_admin, "X"), Is.False);
                Assert.That(Sees(p.Db, "X"), Is.False, "and his copy follows the office");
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

                // 1.68.0: from the online PC, the month is calculated only once the office handed it over (the month lease),
                // and it leaves in one piece when finished, or nothing is kept.
                _employees.Create(Emp("BEFORE"));
                await Until(() => Sees(p.Db, "BEFORE"), "he has the data of this moment");
                DateTime now = DateTime.Today;
                Assert.That(p.Link.Leases.Check(_company, now.Year, now.Month)?.Reason, Is.EqualTo(SectionBusyReason.MonthLease), "the office holds every month by default");
                await _host.Leases.Give(_company, now.Year, now.Month, u.MemberId, "Amine", 24);
                await p.Link.Leases.Refresh(_company, now.Year, now.Month);
                Assert.That(p.Link.Leases.Check(_company, now.Year, now.Month), Is.Null, "his now");
                Assert.That(_host.Leases.Check(_company, now.Year, now.Month)?.UserName, Is.EqualTo("Amine"), "the office is told who holds it");
                using (IMonthRunHold h = p.Link.BeginMonthRun())
                {
                    Loan(p.Db, "one"); Loan(p.Db, "two");
                    Assert.That(Loans(_admin), Is.Zero, "nothing leaves before the run is finished");
                    h.Complete();
                }
                await Until(() => Loans(_admin) == 2, "both arrive, together");

                using (p.Link.BeginMonthRun()) Loan(p.Db, "interrupted");
                Assert.That(Loans(p.Db), Is.EqualTo(2), "as if it never started");
                await Task.Delay(3000);
                Assert.That(Loans(_admin), Is.EqualTo(2));
                await _host.Leases.TakeBack(_company, now.Year, now.Month);
                Assert.That(_host.Leases.Check(_company, now.Year, now.Month), Is.Null, "the office takes it back at any time");
            }
        }

        [Test]
        public async Task A_month_handed_over_is_known_on_his_PC_without_anyone_asking_the_server_by_hand()
        {
            // 1.69.1: the program itself never asked the server who holds a month; his PC kept refusing the month the
            // administrator had just handed to him (the tests asked by hand: Leases.Refresh).
            OnlineUser u = await _host.TurnOn(User("Amine", UserRole.Payroll));
            using (Pc p = await Join(u, "PC-A"))
            {
                await Until(() => p.Link.Connected, "connected");
                DateTime now = DateTime.Today;
                await _host.Leases.Give(_company, now.Year, now.Month, u.MemberId, "Amine", 24);
                await Until(() => p.Link.Leases.Check(_company, now.Year, now.Month) == null, "his PC knows the month is his");
                await _host.Leases.TakeBack(_company, now.Year, now.Month);
                await Until(() => p.Link.Leases.Check(_company, now.Year, now.Month) != null, "and that it was taken back");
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
