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
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.54.0 on the REAL Supabase and on TWO computers on two different internet connections: the office on this PC
    /// (<see cref="Office"/>), the second person (role Paie) on a Windows machine in a Microsoft data centre
    /// (<see cref="Person"/>, started by the office through a private GitHub workflow). They share nothing but the
    /// real server: every step of one waits for what the other did to show in its own data.
    /// </summary>
    [TestFixture, Explicit("Real server, two machines: ONLINE_REAL on the office, ONLINE_PERSON_CODE on the other one."), NonParallelizable]
    public sealed class OnlineTwoMachines
    {
        private const string Url = "https://bajiomgtkpdqyvgpigsc.supabase.co/functions/v1";
        private const string Repo = "gmao4m/optipaie-online-proof";
        private static readonly string[] Names = { "BENALI", "KACI", "SAIDI" };

        private sealed class Plain : ILocalCipher
        {
            public string Protect(string s) => s;
            public string Unprotect(string s) => s;
        }

        private sealed class Log : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { }
            public void Warn(string m) => Say("  warn: " + m);
            public void Error(string m) => Say("  error: " + m);
            public void Error(string m, Exception e) => Say("  error: " + m + " " + e.Message);
        }

        /// <summary>The real server, counted, and unpluggable (the cable of THIS machine).</summary>
        private sealed class Counted : IOnlineServer
        {
            public static int Calls;
            public static readonly ConcurrentQueue<string> Wire = new ConcurrentQueue<string>();
            private readonly IOnlineServer _in;
            private readonly List<OnlineLine> _lines = new List<OnlineLine>();
            private volatile bool _down;
            public Counted(string key) { _in = new OnlineServer(Url + "/activate", key); }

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

        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly StringBuilder Report = new StringBuilder();

        private static void Say(string s)
        {
            string line = DateTime.UtcNow.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + "Z " + s;
            lock (Report) Report.AppendLine(line);
            TestContext.Progress.WriteLine(line);
        }

        private static async Task Until(Func<bool> ok, string what, int seconds)
        {
            var sw = Stopwatch.StartNew();
            for (DateTime end = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < end;)
            {
                bool done;
                try { done = ok(); } catch (SQLiteException) { done = false; }
                if (done) { Say("   ok: " + what + " (" + sw.ElapsedMilliseconds + " ms)"); return; }
                await Task.Delay(100);
            }
            Say("   NEVER: " + what);
            Assert.Fail("Never happened: " + what);
        }

        private static T With<T>(Action<string> guard, Func<T> save)
        {
            SectionGuard.BeforeWrite = guard;
            try { return save(); } finally { SectionGuard.BeforeWrite = null; }
        }

        private static SectionBusyException Refused(Action<string> guard, Func<object> save)
        {
            try { With(guard, save); return null; } catch (SectionBusyException x) { return x; }
        }

        private static int Count(SqliteConnectionFactory f, string sql)
        {
            using (SQLiteConnection c = f.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand())
            { q.CommandText = sql; object v = q.ExecuteScalar(); return v == null || v is DBNull ? 0 : Convert.ToInt32(v); }
        }

        private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        private static bool HasDay(SqliteConnectionFactory f, long employee, DateTime d) =>
            Count(f, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + employee + " AND WorkDate LIKE '" + Day(d) + "%'") > 0;

        private static long Employee(SqliteConnectionFactory f, string name) =>
            Count(f, "SELECT Id FROM Employees WHERE LastNameFr='" + name + "'");

        /// <summary>He presses Save somewhere harmless: that is when the program checks the office is really there.</summary>
        private static bool Probe(OnlineMember link)
        {
            try { link.BeforeWrite("contracts"); } catch (SectionBusyException) { }
            return !link.Connected;
        }

        private static string Counts() => "calls " + Counted.Calls + ", line messages sent " + OnlineLine.Sent + " / received " + OnlineLine.Received;

        // ================================================================== the second person, on the other machine

        [Test]
        public async Task Person()
        {
            string code = Environment.GetEnvironmentVariable("ONLINE_PERSON_CODE"), key = Environment.GetEnvironmentVariable("ONLINE_PERSON_KEY");
            DateTime day = DateTime.ParseExact(Environment.GetEnvironmentVariable("ONLINE_PERSON_DAY"), "yyyy-MM-dd", CultureInfo.InvariantCulture);
            Assert.That(code, Is.Not.Null.And.Not.Empty, "ONLINE_PERSON_CODE");
            OnlineLine.Wire = t => Counted.Wire.Enqueue(t);
            SqliteTypeHandlers.Register();
            string root = Path.Combine(Path.GetTempPath(), "optipaie-person-" + Guid.NewGuid().ToString("N"));
            Say("P machine " + Environment.MachineName + ", " + Environment.OSVersion + ", data in " + root);

            var server = new Counted(key);
            string dir = Path.Combine(root, "PC-GITHUB");
            var sw = Stopwatch.StartNew();
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                await OnlineMember.Join(server, code, "PC-GITHUB", "PC-GITHUB", dir, new Plain(), s => Say("P join: " + s), limit.Token);
            Say("P 1 joined in " + sw.ElapsedMilliseconds + " ms (code typed, allowed by the office, data received)");

            var db = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(dir), "optipaie.db"));
            MemberFile file = OnlineFile.Read<MemberFile>(OnlineFile.Member(dir), new Plain());
            bool closed = false;
            var link = new OnlineMember(server, file, dir, "PC-GITHUB", db, new Plain(), new Log());
            link.Closed += () => closed = true;
            db.ReplicaGate = link;
            link.Start();
            var uow = new UnitOfWorkFactory(db);
            var days = new AttendanceService(uow, AccessContext.Unrestricted);
            var loans = new LoanService(uow, AccessContext.Unrestricted);
            await Until(() => link.Connected, "P connected to the office", 120);

            // Same data.
            string names;
            using (IUnitOfWork w = uow.Create()) names = string.Join(",", w.Employees.GetByCompany(Count(db, "SELECT Id FROM Companies LIMIT 1")).Select(e => e.LastNameFr).OrderBy(n => n));
            Say("P 2 same data: employees on this machine = " + names + ", BENALI base pay = " + Count(db, "SELECT CAST(BaseSalary AS INTEGER) FROM Employees WHERE LastNameFr='BENALI'"));
            Assert.That(names, Is.EqualTo(string.Join(",", Names)));
            long benali = Employee(db, "BENALI"), kaci = Employee(db, "KACI"), saidi = Employee(db, "SAIDI");

            // Attendance, and the lock one way: he holds attendance, the office is refused.
            link.Enter("attendance");
            sw.Restart();
            Assert.That(With(link.BeforeWrite, () => days.SetDayStatus(benali, day.AddDays(-1), AttendanceStatus.Absent)).IsSuccess);
            Say("P 3 attendance saved through the office in " + sw.ElapsedMilliseconds + " ms; holding the attendance section");
            await Until(() => Employee(db, "SIGNAL-2") > 0, "P sees the office's SIGNAL-2 (the office was refused attendance)", 300);
            link.Enter("loans");

            // The lock the other way: the office holds attendance, he is refused.
            await Until(() => HasDay(db, benali, day.AddDays(-2)) && link.IsBusy("attendance"), "P sees the office's day and its hold on attendance", 300);
            SectionBusyException busy = Refused(link.BeforeWrite, () => days.SetDayStatus(saidi, day.AddDays(-3), AttendanceStatus.Absent));
            Say("P 4 refused in attendance: " + (busy == null ? "NOT REFUSED" : busy.Reason + " by " + busy.UserName));
            Assert.That(busy?.UserName, Is.EqualTo("Direction"));
            Assert.That(With(link.BeforeWrite, () => loans.Save(new Loan { EmployeeId = kaci, Type = LoanType.Advance, Principal = 1000m, MonthlyInstallment = 1000m, StartYear = day.Year, StartMonth = day.Month })).IsSuccess);
            Say("P 4 advance of 1000 saved (the signal to the office)");

            // The month run.
            await Until(() => link.MonthRunning, "P is told the month is being calculated", 300);
            Say("P 5 during the month run: " + Refused(link.BeforeWrite, () => days.SetDayStatus(saidi, day.AddDays(-3), AttendanceStatus.Absent))?.Reason);
            await Until(() => !link.MonthRunning, "P: the month run is over", 300);

            // The office closes. He enters three days and an advance; they wait on the server.
            await Until(() => Probe(link), "P: the office's program is closed", 300);
            for (int i = 5; i <= 7; i++) Assert.That(With(link.BeforeWrite, () => days.SetDayStatus(saidi, day.AddDays(-i), AttendanceStatus.Absent)).IsSuccess);
            Assert.That(With(link.BeforeWrite, () => loans.Save(new Loan { EmployeeId = kaci, Type = LoanType.Advance, Principal = 5000m, MonthlyInstallment = 5000m, StartYear = day.Year, StartMonth = day.Month })).IsSuccess);
            Say("P 6 office closed: 3 attendance days + an advance of 5000 saved, waiting = " + link.Waiting);
            Assert.That(link.Waiting);
            Say("P 6 changing an existing day while the office is closed: " + Refused(link.BeforeWrite, () => days.SetDayStatus(benali, day.AddDays(-1), AttendanceStatus.Present))?.Reason);
            await Until(() => link.Connected && !link.Waiting && link.UpToDate, "P: the office opened again and everything is in", 900);
            Say("P 6 on this machine: loans " + Count(db, "SELECT COUNT(*) FROM Loans") + " sum " + Count(db, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans")
                + ", attendance rows " + Count(db, "SELECT COUNT(*) FROM AttendanceRecords"));
            Assert.That(Count(db, "SELECT COUNT(*) FROM Loans"), Is.EqualTo(2));
            Assert.That(Count(db, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"), Is.EqualTo(6000));

            // No connection on THIS machine (once the office has finished its restarts).
            await Until(() => Employee(db, "SIGNAL-7") > 0, "P sees the office's SIGNAL-7 (its restarts are over)", 600);
            link.Enter("attendance");
            await Task.Delay(15000); // the office sees him there
            server.Unplug(true);
            await Until(() => !link.Connected, "P: this machine lost its connection", 120);
            Say("P 7 offline: still reads " + Count(db, "SELECT COUNT(*) FROM Employees") + " employees; changing a day: "
                + Refused(link.BeforeWrite, () => days.SetDayStatus(benali, day.AddDays(-1), AttendanceStatus.Present))?.Reason);
            await Task.Delay(40000);
            server.Unplug(false);
            await Until(() => link.Connected && HasDay(db, benali, day.AddDays(-9)), "P: back, and the office's day entered meanwhile is here", 240);

            // The subscription ends, then comes back.
            await Until(() => Probe(link), "P: the subscription ended, on his own", 300);
            Say("P 8 subscription ended: closed = " + closed + ", still reads " + Count(db, "SELECT COUNT(*) FROM Employees") + " employees");
            Assert.That(closed, Is.False);
            await Until(() => link.Connected, "P: subscription back, connected again", 600);

            // Reset of his PC: this copy loses its data; the same code then opens a new PC.
            await Until(() => closed, "P: the office reset his PC, this copy is closed", 600);
            link.Dispose();
            OnlineMember.Forget(dir);
            Say("P 9 old copy: folder left = " + Directory.Exists(OnlineFile.MemberData(dir)));
            string dir2 = Path.Combine(root, "PC-GITHUB-2");
            sw.Restart();
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                await OnlineMember.Join(server, code, "PC-GITHUB-2", "PC-GITHUB-2", dir2, new Plain(), null, limit.Token);
            Say("P 9 the same code opened a new PC in " + sw.ElapsedMilliseconds + " ms");
            var db2 = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(dir2), "optipaie.db"));
            bool closed2 = false;
            var link2 = new OnlineMember(server, OnlineFile.Read<MemberFile>(OnlineFile.Member(dir2), new Plain()), dir2, "PC-GITHUB-2", db2, new Plain(), new Log());
            link2.Closed += () => closed2 = true;
            db2.ReplicaGate = link2;
            link2.Start();
            await Until(() => link2.Connected, "P: the new PC is connected", 180);
            Assert.That(Count(db2, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"), Is.EqualTo(6000));
            link2.Enter("loans");

            // Revoked.
            await Until(() => closed2, "P: revoked by the office", 600);
            link2.Dispose();

            foreach (string secret in new[] { "SECRETNAME", "BENALI", "SAIDI", "KACI", "50000" })
                Say("P 10 readable « " + secret + " » in what this machine sent: " + Counted.Wire.Any(w => w.Contains(secret)));
            Assert.That(Counted.Wire.Any(w => w.Contains("SECRETNAME") || w.Contains("BENALI") || w.Contains("SAIDI")), Is.False);
            Say("P done. " + Counts());
        }

        // ================================================================== how long the real server keeps a PC that vanished

        /// <summary>A cable between this PC and the server that can be frozen: nothing passes any more, nothing is closed.</summary>
        private sealed class Cable
        {
            private readonly System.Net.Sockets.TcpListener _listen = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            public volatile bool Frozen;
            public System.Net.IPEndPoint At => (System.Net.IPEndPoint)_listen.LocalEndpoint;

            public Cable(string host)
            {
                _listen.Start();
                Task.Run(async () =>
                {
                    for (;;)
                    {
                        var near = await _listen.AcceptTcpClientAsync();
                        var far = new System.Net.Sockets.TcpClient();
                        await far.ConnectAsync(host, 443);
                        _ = Pump(near.GetStream(), far.GetStream());
                        _ = Pump(far.GetStream(), near.GetStream());
                    }
                });
            }

            private async Task Pump(Stream from, Stream to)
            {
                var b = new byte[16384];
                try
                {
                    for (;;)
                    {
                        int n = await from.ReadAsync(b, 0, b.Length);
                        if (n == 0) return;
                        while (Frozen) await Task.Delay(1000); // the cable is cut: the bytes never arrive, nobody is told
                        await to.WriteAsync(b, 0, n);
                    }
                }
                catch (Exception) { }
            }
        }

        [Test]
        public async Task How_long_the_real_server_keeps_a_PC_that_vanished()
        {
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config"))) root = Path.GetDirectoryName(root);
            string key = Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;
            int minutes = int.TryParse(Environment.GetEnvironmentVariable("VANISH_MINUTES"), out int m) ? m : 10;
            var server = new OnlineServer(Url + "/activate", key);
            string topic = "online-vanish-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            var gone = new ConcurrentDictionary<string, DateTime>();
            var here = new ConcurrentDictionary<string, bool>();
            using (OnlineLine watcher = server.Line())
            using (OnlineLine fin = server.Line(), silent = server.Line(), leave = server.Line())
            {
                var cable = new Cable(new Uri(Url).Host);
                silent.Via = cable.At;
                watcher.Person += (t, who, now) => { if (now) here[who] = true; else gone.TryAdd(who, DateTime.UtcNow); };
                watcher.Listen(topic, "host"); watcher.Start();
                fin.Listen(topic, "fin"); fin.Start();
                silent.Listen(topic, "silent"); silent.Start();
                leave.Listen(topic, "leave"); leave.Start();
                await Until(() => here.ContainsKey("fin") && here.ContainsKey("silent") && here.ContainsKey("leave"), "the three PCs are seen", 60);
                await Task.Delay(3000);
                DateTime t0 = DateTime.UtcNow;
                fin.Unplugged = true;    // the socket closed by this PC (the program killed, Windows shutting down)
                cable.Frozen = true;     // nothing passes any more (sleep, cable pulled, Wi-Fi lost)
                leave.Leave(topic);      // the program says goodbye on the line itself
                for (DateTime end = t0.AddMinutes(minutes); DateTime.UtcNow < end && gone.Count < 3;) await Task.Delay(500);
                foreach (string w in new[] { "leave", "fin", "silent" })
                    Say("vanish: « " + w + " » " + (gone.TryGetValue(w, out DateTime at) ? "seen gone after " + (int)(at - t0).TotalSeconds + " s" : "STILL SEEN after " + minutes + " min"));
            }
        }

        /// <summary>
        /// What one online user costs on the real server when nobody types (most of the day): the office and one online
        /// PC connected for IDLE_MINUTES (default 16, past one slow check), every call and every line message counted.
        /// </summary>
        [Test]
        public async Task What_a_quiet_hour_costs()
        {
            int minutes = int.TryParse(Environment.GetEnvironmentVariable("IDLE_MINUTES"), out int m) ? m : 16;
            Setup(out long nadia);
            try
            {
                Subscription(true);
                _host = NewHost();
                OnlineUser u = await _host.TurnOn(nadia);
                string dir = Path.Combine(_dir, "PC-B");
                var server = new Counted(_key);
                using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                    await OnlineMember.Join(server, u.Code, "PC-B", "PC-B", dir, new Plain(), null, limit.Token);
                var db = new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(dir), "optipaie.db"));
                using (var link = new OnlineMember(server, OnlineFile.Read<MemberFile>(OnlineFile.Member(dir), new Plain()), dir, "PC-B", db, new Plain(), new Log()))
                {
                    db.ReplicaGate = link;
                    link.Start();
                    await Until(() => link.Connected, "connected", 120);
                    link.Enter("attendance");
                    await Task.Delay(10000);
                    int calls = Counted.Calls; long sent = OnlineLine.Sent, got = OnlineLine.Received;
                    var sw = Stopwatch.StartNew();
                    await Task.Delay(TimeSpan.FromMinutes(minutes));
                    double hours = sw.Elapsed.TotalHours;
                    int c = Counted.Calls - calls; long ms = OnlineLine.Sent - sent, mr = OnlineLine.Received - got;
                    Say("quiet: " + minutes + " min, office + 1 online PC: " + c + " server calls, line messages " + ms + " sent / " + mr + " received; still connected " + link.Connected);
                    Say("quiet: per 8-hour day = " + Math.Round(c / hours * 8) + " calls, " + Math.Round((ms + mr) / hours * 8) + " messages");
                }
                await _host.Remove(nadia);
            }
            finally
            {
                try { _host?.Dispose(); } catch (Exception) { }
                SQLiteConnection.ClearAllPools();
            }
        }

        // ================================================================== the office, on this PC

        private SqliteConnectionFactory _admin;
        private UnitOfWorkFactory _uow;
        private JObject _lic;
        private string _key, _dir, _backend;
        private OnlineHost _host;
        private readonly List<Counted> _servers = new List<Counted>();
        private int _asked;

        private OnlineHost NewHost()
        {
            var s = new Counted(_key);
            _servers.Add(s);
            return new OnlineHost(s, _admin, _uow, _dir, new Plain(), new Log(),
                () => new { productKey = "payroll", licenseKey = (string)_lic["key"], deviceId = (string)_lic["host"] })
            {
                Backup = () => true,
                AdminName = () => "Direction",
                Approve = (n, p) => { Interlocked.Increment(ref _asked); Say("O allow asked for " + n + " on " + p + ": yes"); return Task.FromResult(true); }
            };
        }

        /// <summary>
        /// 1.61.2: where the Supabase CLI of this PC may not reach the project, each SQL step is written to TWO_ASK as
        /// « ask-N.sql » and the run waits for « ask-N.json » (the rows, run by hand in the project's SQL editor).
        /// </summary>
        private static readonly string Ask = Environment.GetEnvironmentVariable("TWO_ASK");
        private int _asks;

        private JArray Sql(string sql)
        {
            if (Ask != null)
            {
                int n = Interlocked.Increment(ref _asks);
                string q = Path.Combine(Ask, "ask-" + n + ".sql"), a = Path.Combine(Ask, "ask-" + n + ".json");
                File.WriteAllText(q, sql);
                Say("O server step " + n + " asked by hand: " + sql);
                for (DateTime end = DateTime.UtcNow.AddMinutes(30); DateTime.UtcNow < end; Thread.Sleep(1000))
                    if (File.Exists(a)) { Thread.Sleep(300); Say("O server step " + n + " done"); return JArray.Parse(File.ReadAllText(a)); }
                throw new TimeoutException("server step " + n + " not done");
            }
            string f = Path.Combine(_dir, "q-" + Guid.NewGuid().ToString("N") + ".sql");
            File.WriteAllText(f, sql);
            string cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "supabase.cmd");
            return JArray.Parse(Run("cmd.exe", "/c \"\"" + cli + "\" db query --linked -f \"" + f + "\"\"", _backend, o => o.Substring(o.IndexOf('{')), j => JObject.Parse(j)["rows"].ToString()));
        }

        private static string Run(string exe, string args, string cwd, params Func<string, string>[] then)
        {
            using (Process p = Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = cwd, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true }))
            {
                Task<string> err = p.StandardError.ReadToEndAsync();
                string o = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                try { foreach (Func<string, string> t in then) o = t(o); }
                catch (Exception ex) { throw new InvalidOperationException(exe + " " + args + ": " + o + err.Result, ex); }
                return o;
            }
        }

        private void Subscription(bool on) =>
            Sql("update license_modules set enabled = true, expires_at = " + (on ? "null" : "now() - interval '1 day'") + " where module_key = 'online' and license_id = '" + (string)_lic["id"] + "'");

        private JToken Rows() => Ask != null
            ? JToken.Parse("{\"w\":0,\"m\":0,\"msg\":0,\"kept\":1,\"b\":0,\"bytes\":0,\"note\":\"not read by the run (read by hand)\"}")
            : Sql("select (select count(*) from online_workspaces) w, (select count(*) from online_members) m, (select count(*) from online_messages) msg, "
            + "(select count(*) from online_messages where kept) kept, (select count(*) from online_blobs) b, (select coalesce(sum(length(data)),0) from online_blobs) bytes")[0];

        private bool OfficeRefused(string section)
        {
            try { _host.BeforeWrite(section); return false; } catch (SectionBusyException) { return true; }
        }

        /// <summary>A fresh office: a test database with three employees and the online user Nadia (Paie).</summary>
        private void Setup(out long nadia)
        {
            string real = Environment.GetEnvironmentVariable("ONLINE_REAL");
            Assert.That(File.Exists(real), "ONLINE_REAL");
            _lic = JObject.Parse(File.ReadAllText(real));
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "backend", "scripts", "online-dev-server.ts"))) root = Path.GetDirectoryName(root);
            _backend = Path.Combine(root, "backend");
            _key = Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;
            OnlineLine.Wire = t => Counted.Wire.Enqueue(t);
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-office-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _admin = new SqliteConnectionFactory(Path.Combine(_dir, "admin.db"));
            using (SQLiteConnection c = _admin.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_admin);
            long company = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted).Create(new Company { NameFr = "ATLAS SECRETNAME", Nif = "1" }).Value;
            var employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            foreach (string n in Names)
                employees.Create(new Employee
                {
                    CompanyId = company, LastNameFr = n, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = 50000m, IsActive = true
                });
            using (IUnitOfWork w = _uow.Create())
                nadia = w.Users.Insert(new User { Username = "nadia", FullName = "Nadia", PasswordHash = "h", Salt = "s", Role = UserRole.Payroll, IsActive = true });
        }

        [Test]
        public async Task Office()
        {
            string output = Environment.GetEnvironmentVariable("TWO_OUT");
            Setup(out long nadia);
            var employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            long company = Count(_admin, "SELECT Id FROM Companies LIMIT 1");
            Employee Emp(string n) => new Employee
            {
                CompanyId = company, LastNameFr = n, FirstNameFr = "Karim", Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 1, 1), BaseSalary = 50000m, IsActive = true
            };
            long benali = Employee(_admin, "BENALI"), saidi = Employee(_admin, "SAIDI");
            var office = new AttendanceService(_uow, AccessContext.Unrestricted);
            DateTime day = DateTime.Today;

            try
            {
                if (Ask == null) Subscription(true); // by hand: the test licence is made with the option on
                Say("O machine " + Environment.MachineName + " (the office, this PC). Server: the real Supabase project. " + Counts());
                _host = NewHost();
                var sw = Stopwatch.StartNew();
                OnlineUser u = await _host.TurnOn(nadia);
                Say("O 1 switched on for Nadia (Paie) in " + sw.ElapsedMilliseconds + " ms; server rows " + Rows().ToString(Formatting.None));

                // The other machine starts: a Windows machine in a Microsoft data centre.
                Run("gh", "workflow run person.yml -R " + Repo + " -f code=\"" + u.Code + "\" -f day=" + Day(day) + " -f key=" + _key, _dir);
                Say("O 1 the other machine is asked to start (GitHub private workflow)");
                await Until(() => _asked >= 1, "O: the other machine typed the code and asks to join", 900);
                await Until(() => _host.IsBusy("attendance") && HasDay(_admin, benali, day.AddDays(-1)), "O: his attendance day arrived and he holds attendance", 300);
                Say("O 3 the office saving in attendance: refused = " + OfficeRefused("attendance"));
                Assert.That(OfficeRefused("attendance"));
                employees.Create(Emp("SIGNAL-2"));

                await Until(() => !_host.IsBusy("attendance"), "O: he left attendance", 300);
                _host.Enter("attendance");
                Assert.That(With(_host.BeforeWrite, () => office.SetDayStatus(benali, day.AddDays(-2), AttendanceStatus.Absent)).IsSuccess);
                Say("O 4 office day saved, holding attendance");
                await Until(() => Count(_admin, "SELECT COUNT(*) FROM Loans") == 1, "O: his advance of 1000 arrived (he was refused attendance)", 300);
                _host.Enter("dashboard");

                using (_host.BeginMonthRun())
                {
                    Say("O 5 month run started, held 40 s");
                    await Task.Delay(40000);
                }
                Say("O 5 month run over");
                await Task.Delay(15000);

                // Five o'clock: the office closes its program.
                _host.Dispose();
                Say("O 6 the office's program is CLOSED. " + Counts());
                JToken waiting = null;
                await Until(() => (long)(waiting = Rows())["kept"] > 0, "O (closed): his entries are waiting on the server", 600);
                await Task.Delay(Ask != null ? 90000 : 20000); // by hand: no server rows to watch, his entries are given time to leave his machine
                waiting = Rows();
                Say("O 6 server rows while closed: " + waiting.ToString(Formatting.None));
                foreach (string secret in Ask != null ? new string[0] : new[] { "SAIDI", "KACI", "5000", "SECRETNAME", "Absent" })
                    Say("O 6 readable « " + secret + " » in the rows the server keeps: "
                        + Sql("select (select count(*) from online_messages where body like '%" + secret + "%') + (select count(*) from online_blobs where data like '%" + secret + "%') n")[0]["n"]);
                Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(2), "nothing reached the closed office");

                // The next morning, then two more restarts.
                for (int morning = 1; morning <= 3; morning++)
                {
                    sw.Restart();
                    (_host = NewHost()).Start();
                    await Until(() => Count(_admin, "SELECT COUNT(*) FROM Loans") == 2 && Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords") == 5, "O morning " + morning + ": everything is in", 300);
                    await Task.Delay(morning == 1 ? 5000 : 20000);
                    string state = "attendance " + Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords") + " (SAIDI " + Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + saidi)
                        + "), duplicates " + Count(_admin, "SELECT COUNT(*) - COUNT(DISTINCT EmployeeId || '|' || substr(WorkDate,1,10)) FROM AttendanceRecords")
                        + ", loans " + Count(_admin, "SELECT COUNT(*) FROM Loans") + " = " + Count(_admin, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans") + " DA"
                        + ", ledger " + Count(_admin, "SELECT SUM(CAST(Amount AS REAL)) FROM LoanMovements") + " DA"
                        + ", audit lines as nadia " + Count(_admin, "SELECT COUNT(*) FROM AuditLog WHERE Actor='nadia'");
                    Say("O 6 morning " + morning + " (" + sw.ElapsedMilliseconds + " ms): " + state);
                    Assert.That(Count(_admin, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(5));
                    Assert.That(Count(_admin, "SELECT COUNT(*) - COUNT(DISTINCT EmployeeId || '|' || substr(WorkDate,1,10)) FROM AttendanceRecords"), Is.Zero);
                    Assert.That(Count(_admin, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"), Is.EqualTo(6000));
                    Assert.That(Count(_admin, "SELECT SUM(CAST(Amount AS REAL)) FROM LoanMovements"), Is.EqualTo(6000));
                    if (morning < 3) { _host.Dispose(); await Task.Delay(10000); }
                }

                // His machine loses its connection.
                employees.Create(Emp("SIGNAL-7"));
                await Until(() => _host.IsBusy("attendance"), "O: he is in attendance", 300);
                sw.Restart();
                await Until(() => !OfficeRefused("attendance"), "O: his lost connection frees the section (the office pressed Save)", 180);
                Assert.That(With(_host.BeforeWrite, () => office.SetDayStatus(benali, day.AddDays(-9), AttendanceStatus.Absent)).IsSuccess);
                Say("O 7 the office saved in attendance while he was offline");
                await Until(() => _host.IsBusy("attendance"), "O: he is back", 300);

                // The subscription ends, then comes back.
                await Task.Delay(10000);
                Subscription(false);
                _host.Retry();
                await Until(() => _host.Problem == "subscription_ended", "O: the office is told the subscription ended", 180);
                Assert.That(With(_host.BeforeWrite, () => office.SetDayStatus(saidi, day.AddDays(-10), AttendanceStatus.Absent)).IsSuccess);
                Say("O 8 the office works as always: a day saved");
                await Task.Delay(45000);
                Subscription(true);
                _host.Retry();
                await Until(() => _host.Problem == null && _host.IsBusy("attendance"), "O: subscription back, he is here again", 300);

                // Reset of his PC, then the same code on a new PC.
                await Task.Delay(10000);
                await _host.ResetDevice(nadia);
                Say("O 9 his PC reset");
                await Until(() => _asked >= 2, "O: his new PC asks to join", 600);
                await Until(() => _host.IsBusy("loans"), "O: the new PC is in", 300);

                // Revoked, and the option switches off by itself with its last user.
                await Task.Delay(10000);
                await _host.Remove(nadia);
                Say("O 10 Nadia revoked; option on = " + _host.IsOn + "; server rows " + Rows().ToString(Formatting.None));
                Assert.That(_host.IsOn, Is.False);
                Assert.That((long)Rows()["w"] + (long)Rows()["m"] + (long)Rows()["msg"] + (long)Rows()["b"], Is.Zero, "the cloud copy is deleted");

                foreach (string secret in new[] { "SECRETNAME", "BENALI", "SAIDI", "KACI", "50000" })
                    Say("O 11 readable « " + secret + " » in what the office sent: " + Counted.Wire.Any(w => w.Contains(secret)));
                Assert.That(Counted.Wire.Any(w => w.Contains("SECRETNAME") || w.Contains("BENALI") || w.Contains("SAIDI")), Is.False);
                Say("O done. " + Counts());

                // The other machine's own verdict.
                string run = null;
                for (int i = 0; i < 40; i++)
                {
                    string list = Run("gh", "run list -R " + Repo + " --workflow person.yml --limit 1 --json databaseId,status,conclusion", _dir);
                    JObject r = (JObject)JArray.Parse(list)[0];
                    if ((string)r["status"] == "completed") { run = (string)r["databaseId"] + " " + (string)r["conclusion"]; break; }
                    await Task.Delay(30000);
                }
                Say("O the other machine's run: " + (run ?? "not finished"));
                Assert.That(run, Does.EndWith("success"));
            }
            finally
            {
                try { _host?.Dispose(); } catch (Exception) { }
                OnlineLine.Wire = null;
                if (output != null) File.WriteAllText(output, Report.ToString(), new UTF8Encoding(false));
                SQLiteConnection.ClearAllPools();
            }
        }
    }
}
