using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// Study 3 (speed) - times every customer action on a COPY of the companies built by <see cref="Study3Companies"/>
    /// (STUDY3_OUT\db-N), never the live folder. Each action is timed from the call the screen makes to the moment the
    /// window has finished drawing (the dispatcher idle after layout and render), three times on three fresh copies;
    /// every SQL statement is recorded (count + text) through SQLite's own trace. [Explicit].
    ///   STUDY3_OUT=&lt;folder&gt; STUDY3_SIZES=10,50,100,200 STUDY3_TAG=before dotnet test ... --filter FullyQualifiedName~Study3Timing
    /// Optional STUDY3_WEAK=1: the test process is limited to 2 cores at below-normal priority.
    /// Output: STUDY3_OUT\timing-&lt;tag&gt;.csv and sql-&lt;tag&gt;-&lt;N&gt;.txt (the statements of each action).
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Study3Timing
    {
        private static readonly ConcurrentQueue<string> Sql = new ConcurrentQueue<string>();
        private static bool _hooked;
        private static int _opens;
        private readonly List<string> _csv = new List<string>();
        private readonly Dictionary<string, List<string>> _sqlByAction = new Dictionary<string, List<string>>();
        private int _size, _rep;
        private Window _host;

        [Test]
        public void Measure()
        {
            string outDir = Environment.GetEnvironmentVariable("STUDY3_OUT");
            Assert.That(outDir, Is.Not.Null.And.Not.Empty);
            Assert.That(outDir.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase), Is.LessThan(0), "never the live folder");
            string tag = Environment.GetEnvironmentVariable("STUDY3_TAG") ?? "run";
            int[] sizes = (Environment.GetEnvironmentVariable("STUDY3_SIZES") ?? "10,50,100,200").Split(',').Select(int.Parse).ToArray();
            int reps = int.Parse(Environment.GetEnvironmentVariable("STUDY3_REPS") ?? "3");
            List<string> rows = new Study3Timing().Collect(outDir, Path.Combine(outDir, "import-50.xlsx"), sizes, reps, tag,
                Environment.GetEnvironmentVariable("STUDY3_WEAK") == "1");
            File.WriteAllLines(Path.Combine(outDir, "timing-" + tag + ".csv"), rows);
        }

        /// <summary>Times every action at each size (dbRoot\db-N\optipaie.db, copied fresh for each pass) and
        /// returns the csv rows "size,rep,action,ms,statements,connections". With a tag, the SQL of pass 1 is
        /// written to dbRoot\sql-tag-N.txt. Used by Measure (study 3) and by SpeedCheckTests (release check).</summary>
        internal List<string> Collect(string outDir, string importFile, int[] sizes, int reps, string tag, bool weak)
        {
            ProgressDir = outDir;
            if (weak)
            {
                Process me = Process.GetCurrentProcess();
                me.ProcessorAffinity = (IntPtr)3;
                me.PriorityClass = ProcessPriorityClass.BelowNormal;
            }

            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            if (!_hooked)
            {
                _hooked = true;
                // No native trace callback (it can deadlock SQLite's connection pool against the finalizer):
                // the managed "command executed" events give every statement the program sends.
                SQLiteConnection.Changed += (sender, e) =>
                {
                    try
                    {
                        if (e.EventType == SQLiteConnectionEventType.Opened) Interlocked.Increment(ref _opens);
                        // Every command the program runs is disposed once: its text and values are read then.
                        else if (e.EventType == SQLiteConnectionEventType.DisposingCommand && e.Command != null && !string.IsNullOrEmpty(e.Command.CommandText))
                            Sql.Enqueue("C " + Bound(e.Command));
                    }
                    catch { }
                };
            }

            _csv.Add("size,rep,action,ms,statements,connections");
            // Warm-up pass (JIT, fonts, XAML) on the smallest company, discarded - every customer pays it once per session.
            RunAll(Path.Combine(outDir, "db-" + sizes.Min()), importFile, warm: true);
            foreach (int n in sizes)
            {
                _size = n;
                for (_rep = 1; _rep <= reps; _rep++) RunAll(Path.Combine(outDir, "db-" + n), importFile, warm: false);
                if (tag != null)
                    File.WriteAllLines(Path.Combine(outDir, "sql-" + tag + "-" + n + ".txt"),
                        _sqlByAction.SelectMany(kv => new[] { "### " + kv.Key + " (" + kv.Value.Count + ")" }.Concat(kv.Value)));
                _sqlByAction.Clear();
            }
            return _csv.ToList();
        }

        private void RunAll(string source, string importFile, bool warm)
        {
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-s3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(Path.Combine(source, "optipaie.db"), Path.Combine(dir, "optipaie.db"));
            string pdfDir = Path.Combine(dir, "out");
            Directory.CreateDirectory(pdfDir);
            AppServices s = null;
            try
            {
                s = M("services start (database open + checks)", () => CompositionRoot.Build(new AppConfiguration(dir, "fr")), warm);
                try { s.Trial.StartTrial(); } catch { }
                long cid = s.Companies.GetAll().First().Id;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
                Company company = s.Companies.Get(cid);
                company.BtphSector = true; company.CacobatphEnabled = true; company.Cacobatph = "16000000001";
                s.Companies.Update(company);
                company = s.Companies.Get(cid);

                // ── the main window, and every section opened from the sidebar ─────────────────────
                MainWindow shell = M("main window (shell) shown", () => { var w = new MainWindow(); Place(w); w.Show(); return w; }, warm);
                _host = shell;
                var vm = (ShellViewModel)shell.DataContext;
                Open(vm, "dashboard", "open: dashboard", warm, () => !(bool)Prop(vm.Current, "IsLoading") && (bool)Prop(vm.Current, "HasPulse"));
                var employees = Open(vm, "employees", "open: employee list", warm);
                var att = Open(vm, "attendance", "open: attendance (this month + today)", warm);
                Open(vm, "leave", "open: leave", warm);
                Open(vm, "loans", "open: advances & loans", warm);
                Open(vm, "loansreport", "open: advances follow-up", warm);
                Open(vm, "payroll", "open: payroll", warm);
                var archive = Open(vm, "archive", "open: archive", warm);
                var reports = Open(vm, "reports", "open: reports", warm);
                Open(vm, "cnas", "open: CNAS declarations", warm);
                Open(vm, "attestations", "open: ATS/DRT", warm);
                Open(vm, "contracts", "open: contracts", warm);
                Open(vm, "work_certificate", "open: certificates", warm);
                Open(vm, "performance", "open: evaluation", warm);
                Open(vm, "training", "open: training", warm);
                Open(vm, "assets", "open: equipment", warm);
                Open(vm, "ats", "open: recruitment", warm);
                Open(vm, "settings", "open: settings", warm);
                Open(vm, "companies", "open: companies", warm);

                // ── inside the screens ───────────────────────────────────────────────────────────────
                Open(vm, "employees", "open: employee list", warm, null, record: false);
                // STUDY3_SKIPSEARCH=1: the 1.63.0 code freezes here (connection pool waits for the finalizer on the
                // screen's thread); that freeze is measured on the real program instead (exe.ps1 -Mode search).
                if (Environment.GetEnvironmentVariable("STUDY3_SKIPSEARCH") == "1") { if (!warm) _csv.Add($"{_size},{_rep},\"search employee by name (typed letter by letter: B,BE,BEN,BENA)\",FROZE,,"); }
                else M("search employee by name (typed letter by letter: B,BE,BEN,BENA)", () => { foreach (string q in new[] { "B", "BE", "BEN", "BENA" }) { SetProp(employees, "Search", q); Pump(); } return 0; }, warm);
                SetProp(employees, "Search", "");
                List<Employee> roster = s.Employees.GetByCompany(cid, true).ToList();
                Employee someone = roster[roster.Count / 2];
                M("open one employee's card", () =>
                {
                    var w = new EmployeeProfileWindow { DataContext = new EmployeeProfileViewModel(s, someone.Id, _ => { }) };
                    Place(w); w.Show(); Pump(); w.Close(); return 0;
                }, warm);

                Open(vm, "attendance", "open: attendance (this month + today)", warm, null, record: false);
                M("attendance: switch to another month (November)", () => { SetProp(att, "SelectedMonth", 11); return 0; }, warm);
                // On a rest day or a holiday nobody has status buttons (the check failed on a Saturday, 2026-12-19): the day
                // measured is the last working day. Not timed.
                object daily = Prop(att, "Daily");
                for (int back = 0; back < 15 && !((IEnumerable)Prop(daily, "Rows")).Cast<object>().Any(r => ((IEnumerable)Prop(r, "PrimaryChips")).Cast<object>().Any()); back++)
                    SetProp(daily, "Date", ((DateTime)Prop(daily, "Date")).AddDays(-1));
                Pump();
                M("attendance: save one day (one employee absent today)", () =>
                {
                    object row = ((IEnumerable)Prop(daily, "Rows")).Cast<object>().First();
                    object chip = ((IEnumerable)Prop(row, "PrimaryChips")).Cast<object>().First(c => !Equals(Prop(c, "Status"), AttendanceStatus.Present));
                    ((ICommand)Prop(chip, "PickCommand")).Execute(null);
                    return 0;
                }, warm);

                M("payroll: open the « whole month » window (plan of December)", () => new BatchPayrollViewModel(s), warm);
                BatchPayrollResult run = M("payroll: run the whole month for everyone (December)", () => s.Batch.Run(cid, 2026, 12, null, false), warm);
                if (!warm && _rep == 1) TestContext.Progress.WriteLine($"N={_size} December run: {run.Succeeded} ok, {run.Skipped} skipped, {run.Failed} failed");

                var fiche = new FicheService();
                Payslip slip = s.Archive.GetPayslipsByEmployee(someone.Id).First(p => p.Status == PayslipStatus.Active);
                PayrollRun slipRun = s.Archive.GetRun(slip.RunId);
                M("open one payslip (archive « › »: data + PDF)", () =>
                {
                    FichePaieModel m = fiche.FromPayslip(company, s.Employees.Get(someone.Id), s.Archive.GetPayslip(slip.Id), false, slipRun.PeriodYear, slipRun.PeriodMonth);
                    fiche.ExportPdf(m, Path.Combine(pdfDir, "open.pdf")); return 0;
                }, warm);
                M("print one payslip to PDF (Arabic)", () =>
                {
                    FichePaieModel m = fiche.FromPayslip(company, s.Employees.Get(someone.Id), s.Archive.GetPayslip(slip.Id), true, slipRun.PeriodYear, slipRun.PeriodMonth);
                    fiche.ExportPdf(m, Path.Combine(pdfDir, "one-ar.pdf")); return 0;
                }, warm);
                // the payslip ids of November are what the batch window holds in its result rows
                var novRuns = new HashSet<long>(s.Archive.SearchRuns(cid, 2026, 11).Select(r => r.Id));
                var novSlips = roster.SelectMany(e => s.Archive.GetPayslipsByEmployee(e.Id))
                    .Where(p => p.Status == PayslipStatus.Active && novRuns.Contains(p.RunId)).Select(p => (p.Id, p.EmployeeId)).ToList();
                M("batch printing: all payslips of November in one PDF", () =>
                {
                    var models = new List<FichePaieModel>();
                    foreach (var p in novSlips)
                        models.Add(fiche.FromPayslip(company, s.Employees.Get(p.EmployeeId), s.Archive.GetPayslip(p.Id), false, 2026, 11));
                    PayslipRender.ExportBatch(models, Path.Combine(pdfDir, "batch.pdf")); return 0;
                }, warm);

                // every report, one by one (the screen generates on selection)
                Open(vm, "reports", "open: reports", warm, null, record: false);
                SetProp(reports, "SelectedYear", 2026);
                SetProp(reports, "SelectedMonth", 11);
                List<object> allReports = ((IEnumerable)Prop(reports, "Reports")).Cast<object>().ToList();
                SetProp(reports, "SelectedReport", allReports.Last());
                Pump();
                foreach (object rep in allReports)
                    M("report: " + Prop(rep, "Key"), () => { SetProp(reports, "SelectedReport", rep); return 0; }, warm);

                // every declaration, one by one
                var months = new List<int> { 10, 11, 12 }.AsReadOnly();
                M("declaration: CNAS readiness check (2026)", () => s.CnasDeclarations.CheckReadiness(cid, 2026), warm);
                M("declaration: DAC Q4 (Oct-Nov-Dec)", () => s.CnasDeclarations.BuildDac(cid, 2026, months), warm);
                M("declaration: DAC November (month)", () => s.CnasDeclarations.BuildDac(cid, 2026, new List<int> { 11 }.AsReadOnly()), warm);
                M("declaration: CNAS movements Q4", () => s.CnasDeclarations.BuildMovements(cid, 2026, months), warm);
                M("declaration: DAS annual 2026 (data + check)", () => { s.CnasDeclarations.ValidateDasForExport(cid, 2026); return s.CnasDeclarations.BuildDas(cid, 2026); }, warm);
                M("declaration: ATS/DRT 12-month grid for one employee", () => s.AtsDrtDocuments.BuildContributionsFromPayroll(cid, someone.Id, new DateTime(2025, 12, 1), 12, false), warm);
                M("declaration: IRG & CNAS month totals (G50 paper)", () => s.MonthClose.BuildTaxTotals(cid, 2026, 11), warm);

                M("close the month (November: journal + totals + payment lists)", () =>
                {
                    var mc = new MonthCloseViewModel(s, cid);
                    var w = new MonthCloseWindow { DataContext = mc }; Place(w); w.Show(); Pump(); w.Close(); return 0;
                }, warm);
                M("livre de paie, whole year 2026", () => s.MonthClose.BuildJournal(cid, 2026, null), warm);

                M("add one new employee (form → save)", () =>
                {
                    var e = new Employee
                    {
                        CompanyId = cid, LastNameFr = "NOUVEAU", FirstNameFr = "Salim", LastNameAr = "جديد", FirstNameAr = "سليم", Gender = Gender.Male,
                        MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 12, 1),
                        BaseSalary = 45000m, Poste = "Magasinier", Department = "Logistique", Nss = "991234567890", IsActive = true
                    };
                    var ed = new EmployeeEditViewModel(s, e, true);
                    var w = new EmployeeEditWindow { DataContext = ed }; Place(w); w.Show(); Pump();
                    ed.SaveCommand.Execute(null); Pump(); w.Close(); return 0;
                }, warm);

                if (File.Exists(importFile))
                    M("import 50 employees from Excel (read + preview + import)", () =>
                    {
                        ImportTable table = s.EmployeeImportExport.Read(importFile);
                        var mapping = table.Headers.ToDictionary(h => h, h => h);
                        var preview = s.EmployeeImportExport.BuildPreview(cid, table, null);
                        return s.EmployeeImportExport.Commit(cid, table, null, DuplicateResolution.SkipDuplicates, "import-50.xlsx");
                    }, warm);

                shell.Close();
            }
            finally
            {
                _host = null;
                SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        private object Open(ShellViewModel vm, string key, string name, bool warm, Func<bool> done = null, bool record = true)
        {
            NavItemViewModel item = vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav).FirstOrDefault(i => i.Key == key);
            if (item == null) { if (record && !warm) _csv.Add($"{_size},{_rep},\"{name}\",NA,NA,NA"); return null; }
            return M(name, () => { item.Command.Execute(null); return vm.Current; }, warm || !record, done);
        }

        private T M<T>(string name, Func<T> act, bool warm, Func<bool> done = null)
        {
            Pump();
            File.AppendAllText(Path.Combine(ProgressDir, "progress.txt"), DateTime.Now.ToString("HH:mm:ss") + " " + _size + "/" + _rep + (warm ? " warm " : " ") + name + Environment.NewLine);
            while (Sql.TryDequeue(out _)) { }
            int opens0 = _opens;
            var sw = Stopwatch.StartNew();
            T r = act();
            _stalled = false;
            Pump(done);
            sw.Stop();
            Settle();
            var stmts = new List<string>();
            while (Sql.TryDequeue(out string q)) stmts.Add(q);
            int real = stmts.Count(q => !q.Substring(2).TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase));
            if (!warm)
            {
                _csv.Add($"{_size},{_rep},\"{name}\",{sw.Elapsed.TotalMilliseconds:0},{real},{_opens - opens0}" + (_stalled ? ",STALL" : ""));
                if (_rep == 1) _sqlByAction[name] = stmts;
            }
            return r;
        }

        /// <summary>1.65.0: a screen may finish loading in the background (the dashboard does, so the window opens at once).
        /// Its reads used to be counted on whichever action was being measured when they arrived, so the same program
        /// gave different counts from one run to the next. They are now waited for, after the clock has stopped, and
        /// counted on the action that asked for them.</summary>
        private static void Settle()
        {
            var limit = Stopwatch.StartNew();
            var quiet = Stopwatch.StartNew();
            int seen = Sql.Count;
            while (quiet.ElapsedMilliseconds < 250 && limit.ElapsedMilliseconds < 10000)
            {
                Thread.Sleep(20);
                IdleFrame();
                if (Sql.Count != seen) { seen = Sql.Count; quiet.Restart(); }
            }
        }

        private static void Note(string t) => File.AppendAllText(Path.Combine(ProgressDir, "progress.txt"), DateTime.Now.ToString("HH:mm:ss.fff") + "   " + t + Environment.NewLine);

        private static string Bound(System.Data.IDbCommand c)
        {
            string t = c.CommandText ?? "";
            foreach (System.Data.IDataParameter p in c.Parameters)
            {
                string v = p.Value == null || p.Value is DBNull ? "NULL" : p.Value is string str ? "'" + str.Replace("'", "''") + "'" : Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture);
                string n = p.ParameterName ?? "";
                if (n.Length > 0) t = Regex.Replace(t, Regex.Escape(n.StartsWith("@") || n.StartsWith(":") || n.StartsWith("$") ? n : "@" + n) + @"\b", v.Replace("$", "$$"));
            }
            return t.Replace("\r", " ").Replace("\n", " ");
        }

        private static readonly Dictionary<string, int> Posted = new Dictionary<string, int>();
        private static bool _hookOn;
        private static bool _stalled;
        private static string ProgressDir = Path.GetTempPath();
        internal static bool AnyStall;

        internal static void IdleFrame()
        {
            var frame = new DispatcherFrame();
            var sw = Stopwatch.StartNew();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            // a watchdog: if the queue never goes idle within 20 s, say what keeps it busy and move on
            var dog = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(20) };
            dog.Tick += (o, e) =>
            {
                dog.Stop();
                lock (Posted) Note("STALL 20s; posted: " + string.Join(", ", Posted.OrderByDescending(k => k.Value).Take(8).Select(k => k.Key + "×" + k.Value)));
                _stalled = true;
                AnyStall = true;
                frame.Continue = false;
            };
            if (!_hookOn)
            {
                _hookOn = true;
                Dispatcher.CurrentDispatcher.Hooks.OperationPosted += (o, e) =>
                {
                    string k = e.Operation.Priority + ":" + DescribeOp(e.Operation);
                    lock (Posted) { Posted.TryGetValue(k, out int c); Posted[k] = c + 1; }
                };
            }
            lock (Posted) Posted.Clear();
            dog.Start();
            Dispatcher.PushFrame(frame);
            dog.Stop();
        }

        private static string DescribeOp(DispatcherOperation op)
        {
            try
            {
                object m = typeof(DispatcherOperation).GetField("_method", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(op);
                if (m is Delegate d) return (d.Method.DeclaringType?.Name ?? "?") + "." + d.Method.Name;
                return m?.GetType().Name ?? "?";
            }
            catch { return "?"; }
        }

        internal static void Pump(Func<bool> done = null)
        {
            var limit = Stopwatch.StartNew();
            do
            {
                IdleFrame();
                if (done == null || done()) break;
                Thread.Sleep(2);
            } while (limit.Elapsed.TotalSeconds < 300);
            IdleFrame();
        }

        internal static void Place(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.WindowState = WindowState.Normal; w.Left = -32000; w.Top = -32000; w.Width = 1366; w.Height = 768; w.ShowActivated = false; w.ShowInTaskbar = false;
        }

        internal static object Prop(object o, string name) => o?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(o);
        internal static void SetProp(object o, string name, object v) => o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance).SetValue(o, v);
    }
}
