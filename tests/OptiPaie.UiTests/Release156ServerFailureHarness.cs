using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Services.Licensing;
using OptiPaie.Services.Online;
using OptiPaie.Tests;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.56.0 proof harness ([Explicit], not part of the suite). « No customer's program may ever stop. »
    /// For each of the eleven ways the server can fail, on a TEMPORARY data folder the program creates itself
    /// (never the live folder), with a LIFETIME licence already activated:
    ///   open the program (the real object graph + the real main window), let the licence check run against the
    ///   failing server, run a month (the month-run service), print a payslip (the real payslip document),
    ///   open EVERY section, and read what the customer would read.
    /// The licence path is the real one end to end: the real HTTP client → a local server that fails on purpose
    /// (FaultHttpServer) → the real verifier → the real database + grant file → the real gates. Only the signing
    /// key of the « server » is a test key, through a hook that exists only inside a test runner.
    /// Also proves part 4: with the online option OFF the program makes no online call (counted), and with it ON
    /// a completely broken online server costs the online users their syncing and nothing else.
    /// Output: docs/release-1.56.0/img/ + docs/release-1.56.0/server-failures.txt
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release156ServerFailureHarness
    {
        private string _out;
        private readonly StringBuilder _log = new StringBuilder();
        private Ed25519PrivateKeyParameters _serverKey, _strangerKey;
        private string _serverPublicHex;
        private DateTime? _clock;

        [OneTimeSetUp]
        public void SetUp()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            _out = Path.Combine(FindRepoRoot(), "docs", "release-1.56.0", "img");
            Directory.CreateDirectory(_out);
            _serverKey = NewKey(out _serverPublicHex);
            _strangerKey = NewKey(out _);
            CompositionRoot.TestLicensingClock = () => _clock ?? DateTime.UtcNow;
        }

        [OneTimeTearDown]
        public void TearDown()
        {
            CompositionRoot.TestLicensingOptions = null;
            CompositionRoot.TestLicensingClock = null;
            Line("Test-side waits that hit the 5 s limit (window still busy): " + _busyPumps);
            File.WriteAllText(Path.Combine(FindRepoRoot(), "docs", "release-1.56.0", "server-failures.txt"), _log.ToString(), new UTF8Encoding(false));
        }

        // ------------------------------------------------------------------ the eleven cases

        [Test, Order(1)] public void Case01_NoInternetAtAll() => RunCase("01-no-internet", "http://127.0.0.1:1/functions/v1", null);
        [Test, Order(2)] public void Case02_NameDoesNotResolve() => RunCase("02-name-does-not-resolve", "https://optipaie-server-gone.invalid/functions/v1", null);
        [Test, Order(3)] public void Case03_Answers403() => RunCase("03-answers-403", null, (p, b) => Status(403, "{\"error\":\"restricted\",\"message\":\"Project restricted\"}"));
        [Test, Order(4)] public void Case04_Answers500Then503() => RunCase("04-answers-500-then-503", null, Alternate(Status(500, "{\"error\":\"server_error\"}"), Status(503, "")));
        [Test, Order(5)] public void Case05_HtmlRestrictionPage() => RunCase("05-html-restriction-page", null, Alternate(new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Html, Code = 200 }, new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Html, Code = 402 }));
        [Test, Order(6)] public void Case06_GarbageThenTruncated() => RunCase("06-garbage-then-truncated", null, Alternate(new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Garbage }, new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Truncated }));
        [Test, Order(7)] public void Case07_HangsForever() => RunCase("07-hangs-forever", null, (p, b) => new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Hang });
        [Test, Order(8)] public void Case08_Answers60sLate() => RunCase("08-answers-60s-late", null, (p, b) => new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Slow, DelaySeconds = 60, Body = SignedJson(b, "active", _serverKey) });
        [Test, Order(9)] public void Case09_ProjectGoneSomeoneElseAnswers() => RunCase("09-address-belongs-to-someone-else", null, Alternate(
            new FaultHttpServer.Reply { Code = 200, Body = null }, Status(404, "{\"error\":\"not_found\",\"message\":\"Project not found\"}")), stranger: true);
        [Test, Order(10)] public void Case10_ClockBack2YearsThenForward10() => RunCase("10-clock-back-2y-then-forward-10y", null, (p, b) => Status(403, "{}"), clock: true);
        [Test, Order(11)] public void Case11_LicenceFileAndFolderReadOnly() => RunCase("11-licence-file-read-only", null, (p, b) => Status(403, "{}"), readOnly: true);

        // ------------------------------------------------------------------ part 4: the online feature cannot hurt anyone else

        [Test, Order(12)]
        public void Part4a_OptionOff_TheProgramMakesNoOnlineCall()
        {
            using (var web = new FaultHttpServer())
            {
                web.Handler = GoodServer();
                string dir = NewDir("p4-off");
                Point(web.BaseUrl + "/functions/v1");
                AppServices s = OpenActivated(dir, out long cid);
                Close(s);
                web.Calls.Clear();
                // A whole session with the option OFF: open, licence check, the online part started as at startup,
                // a month, a payslip, every section (including the users screen).
                s = Build(dir);
                s.OnlineHost?.Start();
                s.Licensing.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();
                Work(s, cid, "p4a-option-off", sections: true);
                Thread.Sleep(5000);
                int online = web.Count("/online");
                Line("PART 4a option OFF — requests the server received during a whole session: " +
                     string.Join(", ", web.Calls.Select(k => k.Key + " x" + k.Value)) + " ; caused by the online feature: " + online);
                Assert.That(online, Is.EqualTo(0), "a customer who never switched the option on makes NO online call");
                Assert.That(web.Calls.Keys.All(k => k.EndsWith("/validate")), Is.True, "the only call is the licence check");
                Close(s);
            }
        }

        [Test, Order(13)]
        public void Part4b_OptionOn_OnlineServerBrokenCompletely_AdministratorKeepsEverything()
        {
            string root = FindRepoRoot();
            int port = 23000 + Process.GetCurrentProcess().Id % 8000;
            Process node = Process.Start(new ProcessStartInfo("node", "\"" + Path.Combine(root, "backend", "scripts", "online-dev-server.ts") + "\" " + port) { UseShellExecute = false, CreateNoWindow = true });
            string onlineUrl = "http://127.0.0.1:" + port + "/functions/v1";
            var http = new System.Net.Http.HttpClient();
            Func<string, string, string> post = (path, json) => http.PostAsync(onlineUrl + path, new System.Net.Http.StringContent(json, Encoding.UTF8, "application/json")).Result.Content.ReadAsStringAsync().Result;
            for (int i = 0; i < 50; i++) try { post("/control", "{}"); break; } catch (Exception) { Thread.Sleep(100); }

            using (var licence = new FaultHttpServer())
            {
                licence.Handler = GoodServer();
                Point(licence.BaseUrl + "/functions/v1");
                string dir = NewDir("p4-on");
                AppServices s = OpenActivated(dir, out long cid);
                long nadia = s.Users.Create("nadia", "Nadia Belaid", "Test-Only-Pass-156", UserRole.Payroll, null).Value;
                long karim = s.Users.Create("karim", "Karim Ait", "Test-Only-Pass-156", UserRole.Hr, null).Value;
                s.Batch.Run(cid, 2026, 10, null, true);

                var factory = new SqliteConnectionFactory(Path.Combine(dir, "optipaie.db"));
                LicenseSnapshot lic = s.Licensing.Current;
                OnlineHost host = s.OnlineHost = new OnlineHost(new OnlineServer(onlineUrl + "/activate", "k"), factory, new UnitOfWorkFactory(factory), dir,
                    new DpapiLocalCipher(s.Logger), s.Logger, () => new { productKey = "payroll", licenseKey = lic.LicenseKey, deviceId = s.Licensing.DeviceId })
                { Backup = () => true, AdminName = () => "Direction" };
                post("/activate-module", "{\"activationKey\":\"TEST-ONLINE-3-12\"}");
                Assert.That(host.TurnOn(nadia).Wait(15000) && host.TurnOn(karim).Wait(15000), Is.True, "two online users while the server was fine");
                int usersBefore = host.Users.Count;
                long payslipsBefore = Scalar(dir, "SELECT COUNT(*) FROM Payslips");
                long employeesBefore = Scalar(dir, "SELECT COUNT(*) FROM Employees");

                // The online server is broken COMPLETELY: the process is gone and its address now answers only a
                // restriction page. The licence server is restricted too (403) for good measure.
                try { node.Kill(); node.WaitForExit(5000); } catch (InvalidOperationException) { }
                licence.Handler = (p, b) => Status(403, "{\"error\":\"restricted\"}");
                using (var dead = new FaultHttpServer(port) { Handler = (p, b) => new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Html, Code = 402 } })
                {
                    host.Retry();
                    for (int i = 0; i < 100 && dead.Count("/online") == 0; i++) { Pump(); Thread.Sleep(100); }
                    Thread.Sleep(2000);
                    LicenseResult check = s.Licensing.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();

                    WorkResult w = Work(s, cid, "p4b-online-server-broken", sections: true);
                    LicenseSnapshot after = s.Licensing.Current;
                    long payslipsAfter = Scalar(dir, "SELECT COUNT(*) FROM Payslips");
                    long employeesAfter = Scalar(dir, "SELECT COUNT(*) FROM Employees");
                    Line("PART 4b option ON, online server broken completely (" + dead.Count("/online") + " online calls met a restriction page): " +
                         "online problem seen by the office PC: " + (host.Problem ?? "no connection") + "; online users still listed: " + host.Users.Count + "/" + usersBefore +
                         "; licence " + after.State + " " + (after.IsMultiCompany ? "multi" : "mono") + " lifetime=" + (after.ExpiresAtUtc == null) + " (check -> " + check.Kind + ")" +
                         "; employees " + employeesBefore + " -> " + employeesAfter + "; payslips " + payslipsBefore + " -> " + payslipsAfter +
                         "; month " + w.Month + "; sections open " + w.Open + "/" + w.Total + " locked " + w.Locked);
                    Assert.Multiple(() =>
                    {
                        Assert.That(after.IsUsable && after.IsMultiCompany && after.ExpiresAtUtc == null && after.LicenseKey == lic.LicenseKey, Is.True, "the licence is untouched");
                        Assert.That(w.MonthOk && w.Locked == 0, Is.True, "the administrator works: month, payslip, every section");
                        Assert.That(employeesAfter, Is.EqualTo(employeesBefore), "no employee lost");
                        Assert.That(payslipsAfter, Is.GreaterThanOrEqualTo(payslipsBefore), "no payslip lost");
                        Assert.That(host.Users.Count, Is.EqualTo(usersBefore), "the online users are still known to the office PC");
                    });
                    host.Dispose();
                }
                Close(s);
            }
            try { if (!node.HasExited) node.Kill(); } catch (InvalidOperationException) { }
        }

        /// <summary>
        /// Part 3 — the folder of a sandbox install activated by the REAL program with an offline code made by the
        /// owner's tool, with no server reachable (OFFLINE_PROOF_DIR). Here the REAL embedded keys are used (no test
        /// key) and every server address is a name that cannot exist: open, month, payslip, every section.
        /// </summary>
        [Test, Order(14)]
        public void Part3_OfflineActivatedPc_NoServerAtAll_RunsFully()
        {
            string dir = Environment.GetEnvironmentVariable("OFFLINE_PROOF_DIR");
            if (string.IsNullOrEmpty(dir)) Assert.Ignore("OFFLINE_PROOF_DIR not set");
            CompositionRoot.TestLicensingOptions = o => new LicensingOptions
            {
                ProductKey = o.ProductKey, ActivateUrl = "https://optipaie-no-server.invalid/functions/v1/activate", ValidateUrl = "https://optipaie-no-server.invalid/functions/v1/validate",
                AnonKey = "none", PublicKeyHex = o.PublicKeyHex, OfflinePublicKeyHex = o.OfflinePublicKeyHex, AppVersion = o.AppVersion
            };
            AppServices s = Build(dir);
            LicenseSnapshot lic = s.Licensing.Current;
            long cid = s.CompanyContext.Active.Id;
            foreach (var e in new[] { new { N = "AMRANI", P = "Salima", S = 48000m }, new { N = "BOUZID", P = "Walid", S = 55000m }, new { N = "CHERIF", P = "Mourad", S = 63000m } })
            {
                long emp = s.Employees.Create(new Employee
                {
                    CompanyId = cid, LastNameFr = e.N, FirstNameFr = e.P, Poste = "Agent", Category = "Exécution", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2022, 1, 1), BaseSalary = e.S, IsActive = true
                }).Value;
                Assert.That(s.Contracts.CreateFromEmployee(emp, null, false).IsSuccess);
            }
            Task<LicenseResult> check = s.Licensing.SynchronizeAsync(CancellationToken.None);
            WorkResult w = Work(s, cid, "p3-offline-activated", sections: true);
            check.GetAwaiter().GetResult();
            Line("PART 3 offline code, no server: licence " + lic.State + ", key " + lic.LicenseKey.Substring(0, 4) + "****, " + (lic.ExpiresAtUtc == null ? "lifetime" : "dated") + ", " +
                 (lic.IsMultiCompany ? "multi" : "mono") + ", " + lic.Modules.Count + " modules; month " + w.Month + "; sections open " + w.Open + "/" + w.Total + " locked " + w.Locked +
                 "; may open: " + AccessDecision.MayOpen(s.Access.Evaluate().CanUseApp, s.ActivationState.IsActivated));
            Assert.That(lic.IsUsable && lic.LicenseKey.StartsWith("OFF-") && w.MonthOk && w.Locked == 0, Is.True);
            Close(s);
        }

        private static long Scalar(string dir, string sql)
        {
            using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + Path.Combine(dir, "optipaie.db") + ";Version=3;"))
            {
                c.Open();
                using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar()); }
            }
        }

        // ------------------------------------------------------------------ one case

        private void RunCase(string name, string deadUrl, Func<string, string, FaultHttpServer.Reply> failing, bool stranger = false, bool clock = false, bool readOnly = false)
        {
            _clock = null;
            using (var web = new FaultHttpServer())
            {
                // 1. A customer activated a LIFETIME, MULTI-company licence while the server was fine.
                web.Handler = GoodServer();
                Point(web.BaseUrl + "/functions/v1");
                string dir = NewDir(name);
                AppServices s = OpenActivated(dir, out long cid);
                LicenseSnapshot before = s.Licensing.Current;
                Close(s);

                // 2. The server fails — in this case's way. From now on it never answers properly again.
                if (stranger) failing = Alternate(new FaultHttpServer.Reply { Body = SignedJson(null, "revoked", _strangerKey, Device(dir)) }, Status(404, "{\"error\":\"not_found\"}"));
                if (deadUrl != null) Point(deadUrl); else web.Handler = failing;
                if (readOnly) MakeReadOnly(dir);

                var report = new StringBuilder();
                IEnumerable<DateTime?> clocks = clock ? new DateTime?[] { DateTime.UtcNow.AddYears(-2), DateTime.UtcNow.AddYears(10) } : new DateTime?[] { null };
                foreach (DateTime? c in clocks)
                {
                    _clock = c;
                    string tag = name + (c.HasValue ? (c.Value < DateTime.UtcNow ? "-back2y" : "-fwd10y") : "");

                    // 3. Open the program. It must not wait for the server.
                    var sw = Stopwatch.StartNew();
                    AppServices app = Build(dir);
                    long openMs = sw.ElapsedMilliseconds;
                    bool mayOpen = AccessDecision.MayOpen(app.Access.Evaluate().CanUseApp, app.ActivationState.IsActivated);

                    // 4. The licence check runs in the background, as the program does it (twice: 500 then 503, etc.).
                    Task<LicenseResult> check = Task.Run(() => app.Licensing.SynchronizeAsync(CancellationToken.None));
                    var whileWaiting = Stopwatch.StartNew();
                    WorkResult w = Work(app, cid, tag, sections: true);
                    long workMs = whileWaiting.ElapsedMilliseconds;
                    bool stillWaiting = !check.IsCompleted;
                    LicenseResult r1 = check.GetAwaiter().GetResult();
                    LicenseResult r2 = app.Licensing.SynchronizeAsync(CancellationToken.None).GetAwaiter().GetResult();

                    // 5. What the customer would read: the licence card and the « Vérifier la licence » button.
                    var settings = new SettingsViewModel(app);
                    string said = null;
                    settings.ShowLicenseReport = m => said = m;
                    settings.SyncLicenseCommand.Execute(null);
                    for (int i = 0; i < 300 && !settings.LastLicenseSync.IsCompleted; i++) { Pump(); Thread.Sleep(100); }

                    LicenseSnapshot after = app.Licensing.Current;
                    var gate = new LicenseGate(app.Licensing, app.Trial);
                    bool same = after.IsUsable && after.State == LicenseStateKind.Active && after.LicenseKey == before.LicenseKey
                                && after.ExpiresAtUtc == null && after.IsMultiCompany && gate.CanAddCompany(25)
                                && before.Modules.All(m => after.Modules.Contains(m));
                    report.AppendLine(tag + ": opened in " + openMs + " ms (may open: " + mayOpen + "), month+payslip+every section done in " + workMs +
                                      " ms; the licence check was still waiting for the server meanwhile: " + stillWaiting + "; checks -> " + r1.Kind + ", " + r2.Kind +
                                      "; licence " + after.State + " (" + (after.ExpiresAtUtc == null ? "lifetime" : "dated") + ", " + (after.IsMultiCompany ? "multi" : "mono") +
                                      ", " + after.Modules.Count + " modules); same as before: " + same + "; month: " + w.Month + "; sections open " + w.Open + "/" + w.Total +
                                      " locked " + w.Locked + "; licence card: « " + settings.AccessStateText + " »; button says: « " + (said ?? "").Replace(Environment.NewLine, " / ") + " »; server calls: " +
                                      string.Join(", ", web.Calls.Select(k => k.Key + " x" + k.Value)));

                    Assert.Multiple(() =>
                    {
                        Assert.That(mayOpen, Is.True, tag + ": opens");
                        Assert.That(openMs, Is.LessThan(15000), tag + ": opening does not wait for the server");
                        Assert.That(same, Is.True, tag + ": the licence is exactly what was granted");
                        Assert.That(w.Locked, Is.EqualTo(0), tag + ": no section locked");
                        Assert.That(w.MonthOk, Is.True, tag + ": the month ran");
                        Assert.That(settings.AccessStateText, Is.EqualTo("Sous licence — active"), tag + ": licence card");
                        foreach (string scary in new[] { "révoqu", "suspend", "invalide", "expir", "restrict", "Upgrade", "<html", "non utilisable" })
                            Assert.That(said ?? "", Does.Not.Contain(scary).IgnoreCase, tag + ": never frightens the customer");
                    });
                    Close(app);
                }
                Line("CASE " + report.ToString().TrimEnd());
                if (readOnly) UndoReadOnly(dir);
            }
            _clock = null;
        }

        // ------------------------------------------------------------------ the program's work

        private sealed class WorkResult { public string Month; public bool MonthOk; public int Open, Locked, Total; }

        private WorkResult Work(AppServices s, long cid, string tag, bool sections)
        {
            var result = new WorkResult();
            // Run a month (the month-run service the « Lancer la paie du mois » button uses).
            var run = s.Batch.Run(cid, 2026, 11, null, true);
            result.Month = "succeeded " + run.Succeeded + ", failed " + run.Failed;
            result.MonthOk = run.Succeeded >= 3 && run.Failed == 0;

            // Print a payslip (the real payslip document, drawn to an image).
            Assert.That(run.Results.Any(x => x.PayslipId > 0), Is.True, tag + ": month run: " + string.Join(" | ", run.Results.Select(x => x.EmployeeName + " " + x.Outcome + " " + x.Message)));
            var slip = run.Results.First(x => x.PayslipId > 0);
            Payslip p = s.Archive.GetPayslip(slip.PayslipId);
            FichePaieModel m = new FicheService().FromPayslip(s.Companies.Get(cid), s.Employees.Get(p.EmployeeId), p, false, 2026, 11);
            Document.Create(c => new FichePaieDocument(m).Compose(c)).GenerateImages(i => Path.Combine(_out, tag + "-payslip.png"));

            if (!sections) return result;
            // Open EVERY section of the main window.
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false, Width = 1440, Height = 900, WindowState = WindowState.Normal };
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            _maskId = s.Licensing.DeviceId;
            Save(w, tag + "-main");
            var vm = (ShellViewModel)w.DataContext;
            foreach (NavItemViewModel n in vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav))
            {
                n.Command.Execute(null);
                Pump(); w.UpdateLayout(); Pump();
                result.Total++;
                if (n.IsLocked) result.Locked++; else result.Open++;
                if (n.Key == "payroll" || n.Key == "settings" || n.Key == "cnas") Save(w, tag + "-" + n.Key);
            }
            w.Close();
            return result;
        }

        // ------------------------------------------------------------------ plumbing

        private string NewDir(string name)
        {
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-156-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private void Point(string functionsBase)
        {
            string hex = _serverPublicHex;
            CompositionRoot.TestLicensingOptions = o => new LicensingOptions
            {
                ProductKey = o.ProductKey, ActivateUrl = functionsBase + "/activate", ValidateUrl = functionsBase + "/validate",
                AnonKey = "test-anon", PublicKeyHex = hex, OfflinePublicKeyHex = o.OfflinePublicKeyHex, AppVersion = o.AppVersion
            };
        }

        private static AppServices Build(string dir)
        {
            var config = new AppConfiguration(dir, "fr");
            AppServices s = CompositionRoot.Build(config);
            TranslationSource.Instance.Attach(s.Localization);
            s.CompanyContext.Reload();
            Company c = s.Companies.GetAll().FirstOrDefault();
            if (c != null) s.CompanyContext.Active = c;
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
            return s;
        }

        private static AppServices Reopen(string dir, AppServices old) { Close(old); return Build(dir); }

        private static void Close(AppServices s)
        {
            try { s.OnlineHost?.Dispose(); } catch { }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
        }

        private AppServices OpenActivated(string dir, out long cid)
        {
            AppServices s = Build(dir);
            LicenseResult r = s.Licensing.ActivateAsync("PAY-TEST-0156-SAFE", "SARL Test Licence", "test@example.invalid", CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(r.Kind, Is.EqualTo(LicenseResultKind.Ok), "activation while the server was fine: " + r.Message);
            s.ActivationState.MarkActivated();
            cid = s.Companies.Create(new Company { NameFr = "SARL Test Licence", NameAr = "شركة اختبار", Nif = "000000000000156" }).Value;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            foreach (var e in new[] { new { N = "BENALI", P = "Karim", S = 52000m }, new { N = "HADDAD", P = "Nassima", S = 61000m }, new { N = "MEZIANE", P = "Rachid", S = 45000m } })
            {
                long emp = s.Employees.Create(new Employee
                {
                    CompanyId = cid, LastNameFr = e.N, FirstNameFr = e.P, Poste = "Agent", Category = "Exécution", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2022, 1, 1), BaseSalary = e.S, IsActive = true
                }).Value;
                Assert.That(s.Contracts.CreateFromEmployee(emp, null, false).IsSuccess, "active contract");
            }
            Assert.That(s.Licensing.Current.IsUsable && s.Licensing.Current.ExpiresAtUtc == null && s.Licensing.Current.IsMultiCompany, Is.True, "lifetime multi");
            return s;
        }

        private string Device(string dir) => new WmiDeviceIdentity().GetDeviceId();

        /// <summary>The server while it is fine: activation answers a signed lifetime multi-company licence with every module.</summary>
        private Func<string, string, FaultHttpServer.Reply> GoodServer() => (path, body) =>
            new FaultHttpServer.Reply { Body = SignedJson(body, "active", _serverKey) };

        private string SignedJson(string requestBody, string status, Ed25519PrivateKeyParameters key, string device = null)
        {
            string d = device;
            if (d == null && requestBody != null) { try { d = (string)JObject.Parse(requestBody)["deviceId"]; } catch { } }
            var payload = new
            {
                v = 1, product = "payroll", licenseKey = "PAY-TEST-0156-SAFE", companyName = "SARL Test Licence", email = "test@example.invalid",
                customerName = "SARL Test Licence", deviceId = d ?? "UNKNOWN", status, type = "lifetime", maxCompanies = 0,
                modules = new[] { "payroll", "ats", "attendance", "leave", "loans", "performance", "contracts", "training", "assets", "work_certificate" },
                issuedAt = DateTime.UtcNow, expiresAt = (DateTime?)null
            };
            string b = B64(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload)));
            byte[] msg = Encoding.ASCII.GetBytes(b);
            var signer = new Ed25519Signer(); signer.Init(true, key); signer.BlockUpdate(msg, 0, msg.Length);
            return JsonConvert.SerializeObject(new { token = b + "." + B64(signer.GenerateSignature()), status, modules = payload.modules });
        }

        private static FaultHttpServer.Reply Status(int code, string body) => new FaultHttpServer.Reply { Mode = FaultHttpServer.Mode.Status, Code = code, Body = body };

        private static Func<string, string, FaultHttpServer.Reply> Alternate(FaultHttpServer.Reply a, FaultHttpServer.Reply b)
        {
            int n = 0;
            return (p, body) => Interlocked.Increment(ref n) % 2 == 1 ? a : b;
        }

        private static void MakeReadOnly(string dir)
        {
            string grant = Path.Combine(dir, "licence.grant");
            File.SetAttributes(grant, FileAttributes.ReadOnly);
            var acl = File.GetAccessControl(grant);
            acl.AddAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Write | FileSystemRights.Delete, AccessControlType.Deny));
            File.SetAccessControl(grant, acl);
            new DirectoryInfo(dir).Attributes |= FileAttributes.ReadOnly;
        }

        private static void UndoReadOnly(string dir)
        {
            string grant = Path.Combine(dir, "licence.grant");
            var acl = File.GetAccessControl(grant);
            acl.RemoveAccessRule(new FileSystemAccessRule(WindowsIdentity.GetCurrent().User, FileSystemRights.Write | FileSystemRights.Delete, AccessControlType.Deny));
            File.SetAccessControl(grant, acl);
            File.SetAttributes(grant, FileAttributes.Normal);
            new DirectoryInfo(dir).Attributes &= ~FileAttributes.ReadOnly;
        }

        private void Line(string s) { _log.AppendLine(s); TestContext.WriteLine(s); }

        private string _maskId;

        private static readonly System.Text.RegularExpressions.Regex HexId = new System.Text.RegularExpressions.Regex("[0-9A-Fa-f]{24,}|([0-9A-Fa-f]{4}-){5,}[0-9A-Fa-f]{2,}");

        /// <summary>The repository is public: this PC's device id never appears in an image. Returns how many texts still show it.</summary>
        private static int MaskDeviceId(DependencyObject root, string deviceId, bool fix)
        {
            if (root == null) return 0;
            int left = 0;
            var tb = root as System.Windows.Controls.TextBlock;
            var box = root as System.Windows.Controls.TextBox;
            string text = tb != null ? tb.Text : box?.Text;
            if (!string.IsNullOrEmpty(text) && ((!string.IsNullOrEmpty(deviceId) && text.IndexOf(deviceId, StringComparison.OrdinalIgnoreCase) >= 0) || HexId.IsMatch(text)))
            {
                string masked = (text.Length >= 4 ? text.Substring(0, 4) : "") + "•••••••• (masqué)";
                if (fix) { if (tb != null) tb.Text = masked; else box.Text = masked; } else left++;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) left += MaskDeviceId(VisualTreeHelper.GetChild(root, i), deviceId, fix);
            return left;
        }

        private void Save(Window w, string name)
        {
            Pump(); w.UpdateLayout();
            MaskDeviceId(w, _maskId, true);
            w.UpdateLayout();
            Assert.That(MaskDeviceId(w, _maskId, false), Is.EqualTo(0), name + ": a device id would appear in the image");
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_out, name + ".png"), FileMode.Create)) enc.Save(fs);
        }

        /// <summary>Times the window was still busy after 5 s (an animation keeps it busy; a frozen program would show here too).</summary>
        private static int _busyPumps;

        private static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                var frame = new DispatcherFrame();
                bool idle = false;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => { idle = true; frame.Continue = false; }));
                Dispatcher ui = Dispatcher.CurrentDispatcher;
                // The timer thread only POSTS to the window's own thread (Send = ahead of rendering); it never touches the frame itself.
                using (new Timer(_ => { try { ui.BeginInvoke(DispatcherPriority.Send, new Action(() => frame.Continue = false)); } catch { } }, null, 5000, Timeout.Infinite)) Dispatcher.PushFrame(frame);
                if (!idle) { _busyPumps++; TestContext.Progress.WriteLine("window still busy after 5 s (pump #" + _busyPumps + ")"); }
            }
        }

        private static Ed25519PrivateKeyParameters NewKey(out string publicHex)
        {
            var gen = new Ed25519KeyPairGenerator();
            gen.Init(new Ed25519KeyGenerationParameters(new SecureRandom()));
            AsymmetricCipherKeyPair pair = gen.GenerateKeyPair();
            publicHex = BitConverter.ToString(((Ed25519PublicKeyParameters)pair.Public).GetEncoded()).Replace("-", "").ToLowerInvariant();
            return (Ed25519PrivateKeyParameters)pair.Private;
        }

        private static string B64(byte[] bytes) => Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OptiPaie.sln"))) dir = dir.Parent;
            return dir?.FullName ?? TestContext.CurrentContext.TestDirectory;
        }
    }
}
