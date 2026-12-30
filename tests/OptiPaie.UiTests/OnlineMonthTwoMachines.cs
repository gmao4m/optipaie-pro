using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Online;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Services;
using OptiPaie.Services.Licensing;
using OptiPaie.Services.Online;
using OptiPaie.Services.Online.Sync;
using OptiPaie.Services.Validation;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.69.1, the month lease on TWO computers, with the administrator's program CLOSED:
    /// - the office (this PC, <see cref="OfficeMonth"/>) hands December 2026 to Nadia, then closes;
    /// - Nadia's PC (another Windows machine on another network, <see cref="PersonMonth"/>) runs the whole month, closes it
    ///   (journal, IRG/CNAS totals, payment lists) and prints every payslip in one PDF;
    /// - a second online PC with no lease (Karim's, on this PC once the office is closed) tries the same month and is refused.
    /// Both online PCs are THE PROGRAM itself (CompositionRoot.Build on their own folder, joined as the program joins), not a test
    /// stand-in. Signals: inactive employees SIG-O-n / SIG-PA-n, which the December run never pays.
    /// </summary>
    [TestFixture, Explicit("Two machines: ONLINE_REAL or ONLINE_URL on the office, ONLINE_PERSON_CODE on the other one."), NonParallelizable]
    public sealed class OnlineMonthTwoMachines
    {
        private static readonly string Url = Environment.GetEnvironmentVariable("ONLINE_URL") ?? "https://bajiomgtkpdqyvgpigsc.supabase.co/functions/v1";
        private static bool Local => Environment.GetEnvironmentVariable("ONLINE_URL") != null;
        private static volatile string _otherEnded;
        private const string Repo = "gmao4m/optipaie-online-proof";
        private const int Y = 2026, M = 12;
        private static readonly (string Name, decimal Salary, PaymentMode Pay)[] Staff =
        {
            ("BENALI", 40000m, PaymentMode.Cash), ("KACI", 52000m, PaymentMode.BankTransfer), ("SAIDI", 65000m, PaymentMode.BankTransfer),
            ("AMRANI", 80000m, PaymentMode.BankTransfer), ("ZERROUK", 95000m, PaymentMode.Cheque), ("HADDAD", 120000m, PaymentMode.BankTransfer)
        };

        private sealed class Plain : ILocalCipher { public string Protect(string s) => s; public string Unprotect(string s) => s; }

        private sealed class Log : OptiPaie.Common.Logging.ILogger
        {
            public void Info(string m) { }
            public void Warn(string m) => Say("  warn: " + m);
            public void Error(string m) => Say("  error: " + m);
            public void Error(string m, Exception e) => Say("  error: " + m + " " + e.Message);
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
                await Task.Delay(250);
            }
            Say("   NEVER: " + what);
            Assert.Fail("Never happened: " + what);
        }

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

        private static Employee NewEmp(long company, string name, decimal salary, PaymentMode pay, DateTime hired) => new Employee
        {
            CompanyId = company, LastNameFr = name, FirstNameFr = "Karim", Poste = "Agent", Department = "Atelier", Gender = Gender.Male,
            MaritalStatus = MaritalStatus.Single, PaymentMode = pay, ContractType = ContractType.Cdi, HireDate = hired, BaseSalary = salary,
            Nss = name.StartsWith("SIG", StringComparison.Ordinal) ? null : "0001234500" + ((int)(salary / 1000m) % 100).ToString("00", CultureInfo.InvariantCulture), // one each
            IsActive = true,
            // a 20-digit account: 007… is a CCP (Algérie Poste), 002… a bank; cash and cheque need none
            Rib = pay != PaymentMode.BankTransfer ? null : (salary < 70000m ? "00799999" : "00200101") + (salary / 1000m).ToString("000000000000", CultureInfo.InvariantCulture)
        };

        // a signal is an inactive employee with no exit date: the month run never pays one (BatchPayrollService.EmployedInPeriod)
        private static Employee Signal(long company, string name)
        {
            Employee e = NewEmp(company, name, 30000m, PaymentMode.Cash, new DateTime(2025, 1, 6));
            e.IsActive = false;
            return e;
        }

        // Salaries, CNAS, IRG and net of December as saved in the payslips of a database (the office's or an online PC's).
        private const string MonthSql = " FROM Payslips p JOIN PayrollRuns r ON r.Id=p.RunId WHERE r.PeriodYear=2026 AND r.PeriodMonth=12 AND p.Status=1";

        private static string Figures(SqliteConnectionFactory f) =>
            "payrolls " + N(f, "SELECT COUNT(*) FROM PayrollRuns WHERE PeriodYear=2026 AND PeriodMonth=12")
            + ", payslips " + N(f, "SELECT COUNT(*)" + MonthSql)
            + ", brut " + S(f, Brut) + ", net " + S(f, Net);

        private const string Brut = "SELECT printf('%.2f', SUM(CAST(p.SalaireBrut AS REAL)))" + MonthSql;
        private const string Net = "SELECT printf('%.2f', SUM(CAST(p.NetSalaire AS REAL)))" + MonthSql;

        /// <summary>The program on an online PC, as it starts: built on its folder, joined with the code as the welcome screen
        /// joins (this PC's device number, the Windows-protected file), then built again: it opens as that company's online PC.</summary>
        /// <summary>The login screen's step: the user of this PC is signed in.</summary>
        private static void SignIn(AppServices s, string username)
        {
            s.Session.Current = s.Users.GetAll().Single(u => u.IsActive && string.Equals(u.Username, username, StringComparison.OrdinalIgnoreCase));
        }

        private static async Task<AppServices> OnlinePc(string home, string code, string key, string pc)
        {
            CompositionRoot.TestLicensingOptions = o => { o.ActivateUrl = Url + "/activate"; o.ValidateUrl = Url + "/validate"; o.AnonKey = key; return o; };
            var cfg = new AppConfiguration(home, "fr");
            AppServices first = CompositionRoot.Build(cfg);
            using (var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
                await OnlineMember.Join(new OnlineServer(Url + "/activate", key), code, first.DeviceIdentity.GetDeviceId(), pc, home,
                    new DpapiLocalCipher(first.Logger), s => Say(pc + " join: " + s), limit.Token);
            SQLiteConnection.ClearAllPools();
            AppServices s2 = CompositionRoot.Build(cfg);
            OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(s2.Localization); // as App.OnStartup: the French sentences
            Assert.That(s2.OnlineMember, Is.Not.Null, pc + " opens as an online PC");
            OnlineUi.Attach(s2);
            s2.OnlineMember.Start();
            return s2;
        }

        private static SqliteConnectionFactory Replica(string home) =>
            new SqliteConnectionFactory(Path.Combine(OnlineFile.MemberData(home), "optipaie.db"));

        // ================================================================== Nadia's PC: the month is hers

        [Test]
        public async Task PersonMonth()
        {
            string code = Environment.GetEnvironmentVariable("ONLINE_PERSON_CODE"), key = Environment.GetEnvironmentVariable("ONLINE_PERSON_KEY") ?? "local";
            Assert.That(code, Is.Not.Null.And.Not.Empty, "ONLINE_PERSON_CODE");
            SqliteTypeHandlers.Register();
            // the payslip faces are read through pack:// as in the program; a plain WPF Application registers that scheme
            // (no OptiPaie App: its start-up never runs here)
            if (System.Windows.Application.Current == null) new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
            typeof(FicheService).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            string home = Path.Combine(Path.GetTempPath(), "optipaie-paie-" + Guid.NewGuid().ToString("N"));
            Say("P machine " + Environment.MachineName + ", " + Environment.OSVersion + ", server " + (Local ? "local" : "real"));
            AppServices s = await OnlinePc(home, code, key, "PC-PAIE");
            SqliteConnectionFactory db = Replica(home);
            long company = 0;
            await Until(() => (company = N(db, "SELECT Id FROM Companies LIMIT 1")) > 0 && Staff.All(x => Emp(db, x.Name) > 0), "P has the office's 6 employees", 300);
            SignIn(s, "nadia");
            var r1 = s.Employees.Create(Signal(company, "SIG-PA-1"));
            Assert.That(r1.IsSuccess, "signal 1: " + r1.Error);
            Say("P signal SIG-PA-1");

            await Until(() => Emp(db, "SIG-O-1") > 0, "P sees SIG-O-1 (December is handed to Nadia; the office closes)", 900);
            await Until(() => !s.OnlineMember.Connected, "P: the administrator's program is CLOSED", 600);
            LeaseLine lease = s.OnlineMember.Leases.Local(company, Y, M);
            Say("P lease of December as this PC knows it: " + (lease.Office ? "the office" : lease.HolderName + " until " + lease.UntilUtc?.ToString("u", CultureInfo.InvariantCulture)));

            // 1. the whole month
            var sw = Stopwatch.StartNew();
            BatchPayrollResult run = s.Batch.Run(company, Y, M);
            Say("P RUN December 2026 in " + sw.ElapsedMilliseconds + " ms: " + run.Succeeded + " payslips, " + run.Skipped + " skipped, " + run.Failed + " failed"
                + string.Concat(run.Results.Where(r => !string.IsNullOrEmpty(r.Message)).Take(3).Select(r => " | " + r.Message)));
            Assert.That(run.Succeeded, Is.EqualTo(Staff.Length), "the 6 employees paid");
            Assert.That(run.Failed, Is.Zero);
            Say("P on this PC: " + Figures(db));

            // 2. closing the month: the journal, the IRG/CNAS totals and the payment lists, from the saved payslips
            PayrollJournal j = s.MonthClose.BuildJournal(company, Y, M);
            TaxTotals t = s.MonthClose.BuildTaxTotals(company, Y, M);
            PaymentLists pay = s.MonthClose.BuildPaymentLists(company, Y, M);
            JournalMonthTotal mt = j.MonthTotals.Single();
            Say("P CLOSE journal: " + mt.Payslips + " payslips, brut " + mt.Brut.ToString("N2", CultureInfo.InvariantCulture) + ", CNAS 9 % " + mt.CnasEmployee.ToString("N2", CultureInfo.InvariantCulture)
                + ", CNAS employer " + mt.CnasEmployer.ToString("N2", CultureInfo.InvariantCulture) + ", imposable " + mt.Imposable.ToString("N2", CultureInfo.InvariantCulture)
                + ", IRG " + mt.Irg.ToString("N2", CultureInfo.InvariantCulture) + ", net " + mt.Net.ToString("N2", CultureInfo.InvariantCulture) + "; problems " + j.Problems.Count);
            Say("P CLOSE totals: IRG " + t.Rows.Sum(r => r.Irg).ToString("N2", CultureInfo.InvariantCulture) + ", DAC assiette " + t.DacAssiette.ToString("N2", CultureInfo.InvariantCulture)
                + ", CNAS employee " + t.DacCnasEmployee.ToString("N2", CultureInfo.InvariantCulture) + ", CNAS employer " + t.DacCnasEmployer.ToString("N2", CultureInfo.InvariantCulture) + "; problems " + t.Problems.Count);
            Say("P CLOSE payment lists: " + string.Join(", ", pay.Lists.Values.Select(l => l.Channel + " " + l.Count + " = " + l.Total.ToString("N2", CultureInfo.InvariantCulture)))
                + "; net of the payslips " + pay.PayslipsNet.ToString("N2", CultureInfo.InvariantCulture) + "; problems " + pay.Problems.Count);
            Assert.That(mt.Payslips, Is.EqualTo(Staff.Length));
            Assert.That(pay.Lists.Values.Sum(l => l.Total), Is.EqualTo(pay.PayslipsNet), "every dinar of net is on a payment list");
            Assert.That(j.Problems.Count + t.Problems.Count + pay.Problems.Count, Is.Zero, "no problem in the month close");

            // 3. printing every payslip of the month, one PDF
            // as « Exporter tout » on the month screen (BatchPayrollViewModel.ExportAll): one PDF with every payslip
            Company co = s.Companies.Get(company);
            var fiche = new FicheService();
            var models = new List<FichePaieModel>();
            foreach (BatchEmployeeResult row in run.Results.Where(r => r.PayslipId > 0))
                models.Add(fiche.FromPayslip(co, s.Employees.Get(row.EmployeeId), s.Archive.GetPayslip(row.PayslipId), false, Y, M));
            string pdf = Path.Combine(home, "bulletins-2026-12.pdf");
            sw.Restart();
            PayslipRender.BatchResult printed = PayslipRender.ExportBatch(models, pdf);
            foreach (PayslipRenderException f in printed.Failed.Take(2)) Say("P print failed, cause: " + (f.InnerException?.ToString() ?? "?").Replace("\r\n", " / ").Replace("\n", " / ").Substring(0, Math.Min(1200, (f.InnerException?.ToString() ?? "?").Length)));
            byte[] head = File.ReadAllBytes(pdf).Take(12).ToArray();
            Say("P printed file: " + new FileInfo(pdf).Length + " bytes, starts " + BitConverter.ToString(head) + " « " + Encoding.ASCII.GetString(head) + " », models " + models.Count);
            int pages;
            string text;
            using (var d = UglyToad.PdfPig.PdfDocument.Open(pdf)) { pages = d.NumberOfPages; text = string.Concat(d.GetPages().Select(g => g.Text)); }
            Say("P PRINT " + printed.Exported + " payslips in one PDF in " + sw.ElapsedMilliseconds + " ms: " + pages + " pages, " + new FileInfo(pdf).Length.ToString("N0", CultureInfo.InvariantCulture)
                + " bytes, failed " + printed.Failed.Count + "; every name printed: " + Staff.All(x => text.Contains(x.Name)));
            Assert.That(printed.Exported, Is.EqualTo(Staff.Length));
            Assert.That(printed.Failed, Is.Empty);
            Assert.That(Staff.All(x => text.Contains(x.Name)), "each employee's payslip is in the PDF");

            // 4. what the office must find when it opens
            Employee sig = Signal(company, "SIG-PA-2");
            sig.Poste = "RUN " + run.Succeeded + " BRUT " + mt.Brut.ToString("F2", CultureInfo.InvariantCulture) + " NET " + mt.Net.ToString("F2", CultureInfo.InvariantCulture)
                + " IRG " + mt.Irg.ToString("F2", CultureInfo.InvariantCulture) + " CNAS " + mt.CnasEmployee.ToString("F2", CultureInfo.InvariantCulture);
            var r2 = s.Employees.Create(sig);
            Assert.That(r2.IsSuccess, "signal 2: " + r2.Error);
            Say("P signal SIG-PA-2: " + sig.Poste + "; waiting here " + s.OnlineMember.Sync.Status().Waiting);
            await Until(() => Emp(db, "SIG-O-2") > 0, "P sees SIG-O-2 (the office opened and took the month)", 1800);
            Say("P done. On this PC: " + Figures(db) + "; waiting " + s.OnlineMember.Sync.Status().Waiting);
            s.OnlineMember.Dispose();
        }

        // ================================================================== the office, then Karim's PC, on this PC

        private SqliteConnectionFactory _admin;
        private UnitOfWorkFactory _uow;
        private JObject _lic;
        private string _key, _dir;
        private OnlineHost _host;
        private int _asked;

        private OnlineHost NewHost() =>
            new OnlineHost(new OnlineServer(Url + "/activate", _key), _admin, _uow, _dir, new Plain(), new Log(),
                () => new { productKey = "payroll", licenseKey = (string)_lic["key"], deviceId = (string)_lic["host"] })
            {
                Backup = () => true,
                AdminName = () => "Direction",
                Approve = (n, p) => { Interlocked.Increment(ref _asked); Say("O allow asked for " + n + " on " + p + ": yes"); return Task.FromResult(true); }
            };

        private static T With<T>(Action<string> guard, Func<T> save)
        {
            SectionGuard.BeforeWrite = guard;
            try { return save(); } finally { SectionGuard.BeforeWrite = null; }
        }

        [Test]
        public async Task OfficeMonth()
        {
            string real = Environment.GetEnvironmentVariable("ONLINE_REAL");
            _lic = Local ? JObject.Parse("{\"id\":\"l1\",\"key\":\"PAY-TEST-TEST-TEST\",\"host\":\"PC-ADMIN\"}") : JObject.Parse(File.ReadAllText(real));
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config"))) root = Path.GetDirectoryName(root);
            _key = Local ? "local" : Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-officemonth-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _admin = new SqliteConnectionFactory(Path.Combine(_dir, "admin.db"));
            using (SQLiteConnection c = _admin.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_admin);
            long company = new CompanyService(_uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted)
                .Create(new Company { NameFr = "SARL ATLAS ESSAI", Nif = "000216001234567", Nis = "000216001234567", CnasEmployerNumber = "16123456789" }).Value;
            var employees = new EmployeeService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            var contracts = new ContractService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            foreach (var x in Staff)
            {
                var made = employees.Create(NewEmp(company, x.Name, x.Salary, x.Pay, new DateTime(2025, 1, 6)));
                Assert.That(made.IsSuccess, x.Name + ": " + made.Error);
                var contract = contracts.CreateFromEmployee(made.Value, null, false); // a CDI in force, as « Embaucher » makes it
                Assert.That(contract.IsSuccess, x.Name + " contract: " + contract.Error);
            }
            long nadia, karim;
            using (IUnitOfWork w = _uow.Create())
            {
                nadia = w.Users.Insert(new User { Username = "nadia", FullName = "Nadia", PasswordHash = "h", Salt = "s", Role = UserRole.Admin, IsActive = true });
                karim = w.Users.Insert(new User { Username = "karim", FullName = "Karim", PasswordHash = "h", Salt = "s", Role = UserRole.Admin, IsActive = true });
            }
            if (Local)
                using (var h = new HttpClient())
                    await h.PostAsync(Url + "/control", new StringContent("{\"subscription\":\"on\",\"seats\":3}", Encoding.UTF8, "application/json"));
            void Mark(string n) { Assert.That(With(_host.BeforeWrite, () => employees.Create(Signal(company, n))).IsSuccess, n); Say("O signal " + n); }
            bool Seen(string n) => Emp(_admin, n) > 0;
            string homeB = Path.Combine(Path.GetTempPath(), "optipaie-rh-" + Guid.NewGuid().ToString("N"));
            AppServices karimPc = null;

            try
            {
                Say("O machine " + Environment.MachineName + " (the office). Server " + (Local ? Url : "the real Supabase project"));
                _host = NewHost();
                OnlineUser a = await _host.TurnOn(nadia), b = await _host.TurnOn(karim);
                Say("O switched on for Nadia and Karim (2 places)");
                if (Local)
                {
                    var psi = new ProcessStartInfo("dotnet", "test \"" + Path.Combine(root, "tests", "OptiPaie.UiTests", "OptiPaie.UiTests.csproj") + "\" -c Debug --no-build --filter \"FullyQualifiedName=OptiPaie.UiTests.OnlineMonthTwoMachines.PersonMonth\" --logger \"console;verbosity=detailed\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
                    psi.EnvironmentVariables["ONLINE_URL"] = Url;
                    psi.EnvironmentVariables["ONLINE_PERSON_CODE"] = a.Code;
                    Process p = Process.Start(psi);
                    p.OutputDataReceived += (o, e) => { if (!string.IsNullOrWhiteSpace(e.Data) && !e.Data.Contains("warning")) TestContext.Progress.WriteLine("   [Nadia's PC] " + e.Data.Trim()); };
                    p.ErrorDataReceived += (o, e) => { if (e.Data != null) TestContext.Progress.WriteLine("   [Nadia's PC, error] " + e.Data.Trim()); };
                    p.EnableRaisingEvents = true;
                    p.Exited += (o, e) => _otherEnded = "Nadia's PC ended (exit code " + p.ExitCode + ")";
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                }
                else
                {
                    Run("gh", "workflow run personmonth.yml -R " + Repo + " -f code=\"" + a.Code + "\" -f key=" + _key);
                    Say("O Nadia's PC is asked to start (the other machine, GitHub private workflow)");
                }
                await Until(() => _asked >= 1, "O: Nadia's PC typed the code", 1200);
                await Until(() => Seen("SIG-PA-1"), "O sees SIG-PA-1 (Nadia's PC is in)", 600);

                // Karim's PC joins too (on this PC, its own folder: the program as Karim would run it)
                Task<AppServices> joinB = OnlinePc(homeB, b.Code, _key, "PC-RH");
                await Until(() => _asked >= 2, "O: Karim's PC typed the code", 300);
                karimPc = await joinB;
                karimPc.OnlineMember.Dispose(); // the program on Karim's PC is closed for now
                SectionGuard.BeforeWrite = null; SectionGuard.MonthAllowed = null; SectionGuard.BeginMonthRun = null;
                SQLiteConnection.ClearAllPools();
                Say("O Karim's PC joined, then its program was closed");

                // the office hands December to Nadia
                Assert.That(_host.Leases.Check(company, Y, M), Is.Null, "the office holds every month by default");
                LeaseLine given = await _host.Leases.Give(company, Y, M, a.MemberId, "Nadia", 72);
                SectionBusyException officeNow = _host.Leases.Check(company, Y, M);
                Say("O December 2026 handed to " + given.HolderName + " until " + given.UntilUtc?.ToString("u", CultureInfo.InvariantCulture) + "; the office itself now: « " + officeNow?.Message + " »");
                Assert.That(officeNow?.Reason, Is.EqualTo(SectionBusyReason.MonthLease));
                Mark("SIG-O-1");
                await Task.Delay(TimeSpan.FromSeconds(Local ? 8 : 30)); // SIG-O-1 leaves for her
                _host.Dispose();
                SectionGuard.BeforeWrite = null;
                Say("O the administrator's program is CLOSED. Office: " + Figures(_admin));

                // Karim's PC, opened while the office is closed: no lease, the same month
                SQLiteConnection.ClearAllPools();
                karimPc = CompositionRoot.Build(new AppConfiguration(homeB, "fr"));
                OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(karimPc.Localization);
                OnlineUi.Attach(karimPc);
                karimPc.OnlineMember.Start();
                SignIn(karimPc, "karim");
                SqliteConnectionFactory dbB = Replica(homeB);
                long changesB = N(dbB, "SELECT COUNT(*) FROM SyncChanges");
                await Task.Delay(TimeSpan.FromSeconds(Local ? 10 : 40)); // Nadia works meanwhile
                SectionBusyException refused = null;
                BatchPayrollResult runB = null;
                try { runB = karimPc.Batch.Run(company, Y, M); }
                catch (SectionBusyException ex) { refused = ex; }
                Say("O KARIM's PC (no lease, office closed) runs December: " + (refused != null ? "REFUSED « " + refused.Message + " »" : "NOT refused: " + runB?.Succeeded + " payslips")
                    + "; on his PC: " + Figures(dbB) + ", new saves " + (N(dbB, "SELECT COUNT(*) FROM SyncChanges") - changesB));
                Assert.That(refused, Is.Not.Null, "a PC without the month is refused");
                Assert.That(refused.Reason, Is.EqualTo(SectionBusyReason.MonthLease));
                Assert.That(refused.Message, Does.Contain("Nadia"), "the sentence names who holds the month");
                Assert.That(N(dbB, "SELECT COUNT(*) FROM PayrollRuns WHERE PeriodYear=2026 AND PeriodMonth=12"), Is.Zero, "nothing calculated on his PC");
                Assert.That(N(dbB, "SELECT COUNT(*) FROM SyncChanges") - changesB, Is.Zero, "nothing of it written to send");
                await Task.Delay(TimeSpan.FromSeconds(Local ? 30 : 180)); // the office stays closed while Nadia runs, closes and prints

                // the office opens
                var sw = Stopwatch.StartNew();
                (_host = NewHost()).Start();
                await Until(() => Seen("SIG-PA-2") && N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State NOT IN ('done')") == 0, "O opened: Nadia's month arrived", 1800);
                string said = S(_admin, "SELECT Poste FROM Employees WHERE LastNameFr='SIG-PA-2'");
                Say("O after " + sw.ElapsedMilliseconds + " ms: " + Figures(_admin) + " | Nadia's PC said: " + said
                    + " | refused here: " + N(_admin, "SELECT COUNT(*) FROM SyncInbox WHERE State='refused'"));
                Assert.That(N(_admin, "SELECT COUNT(*) FROM PayrollRuns WHERE PeriodYear=2026 AND PeriodMonth=12"), Is.EqualTo(1), "exactly one payroll for December");
                Assert.That(N(_admin, "SELECT COUNT(*)" + MonthSql), Is.EqualTo(Staff.Length));
                string brut = S(_admin, Brut), net = S(_admin, Net);
                Assert.That(said, Does.Contain("BRUT " + brut).And.Contain("NET " + net), "the office has the very figures Nadia's PC printed");

                // Karim again, with the office open: still Nadia's month
                refused = null;
                try { karimPc.Batch.Run(company, Y, M); } catch (SectionBusyException ex) { refused = ex; }
                Say("O KARIM's PC again (office open): " + (refused != null ? "REFUSED « " + refused.Message + " »" : "NOT refused"));
                Assert.That(refused?.Reason, Is.EqualTo(SectionBusyReason.MonthLease));
                Mark("SIG-O-2");
                await Task.Delay(TimeSpan.FromSeconds(Local ? 10 : 60)); // SIG-O-2 leaves for her
                await _host.Leases.TakeBack(company, Y, M);
                Say("O December taken back by the office: " + (_host.Leases.Check(company, Y, M) == null ? "the office may calculate it again" : "?") + ". Office: " + Figures(_admin));
                await _host.Remove(a.UserId);
                await _host.Remove(b.UserId);
            }
            finally
            {
                try { karimPc?.OnlineMember?.Dispose(); } catch (Exception) { }
                try { _host?.Dispose(); } catch (Exception) { }
                SectionGuard.BeforeWrite = null; SectionGuard.MonthAllowed = null; SectionGuard.BeginMonthRun = null;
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
