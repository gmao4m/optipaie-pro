using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.1 - THE 40-CLICK CHECK (its own blocking step of the release, in its own process: category ClickCheck). The 1.64.0 customers' words: « every click between
    /// the sections lags ». The speed check opened each section ONCE in a clean company, so it never saw it. This check
    /// works the way a customer does: 40 section clicks in a row (dashboard, employees, attendance, payroll, advances,
    /// leave, reports, back...), in French and in Arabic, on a 100-employee company that has the blocking conditions a
    /// real company has: no CNAS employer number, a month whose close is refused (payslips that do not add up), 50 late
    /// evaluations, contracts ending within the month, leave waiting for approval, advances running.
    /// For every click: the time until the screen is drawn and answers again, and the database requests the WINDOW'S
    /// THREAD sent for it (the requests the click waits for). It FAILS when:
    ///   - a click takes more than 1.5 s to answer                                     (a lagging click)
    ///   - the last 8 clicks are more than 1.5 x (+ 0.15 s) slower than the first 8    (the time grows as he clicks)
    ///   - a click on a section already opened sends more database requests on the window's thread than the last release
    ///     (Speed\click-baseline.csv: more than 25 % + 20 above it; the background requests are reported) - « nothing expensive may run when the user
    ///     changes section »: a new count, check or validation on the click path shows here before any customer feels it.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Category("ClickCheck")]
    public sealed class ClickCheckTests
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly string[] Round = { "dashboard", "employees", "attendance", "payroll", "loans", "leave", "reports" };
        internal const int Clicks = 40;
        internal const double MaxClickSeconds = 1.5;

        private static readonly ConcurrentQueue<string> UiSql = new ConcurrentQueue<string>();
        private static int _allSql;
        private static bool _hooked;
        private static int _uiThread;

        [Test]
        public void Forty_section_clicks_on_a_company_with_blocking_conditions_stay_fast_and_do_not_grow()
        {
            int n = int.Parse(Environment.GetEnvironmentVariable("CLICK_CHECK_N") ?? "100", Inv);
            string root = Path.Combine(Path.GetTempPath(), "optipaie-clickcheck-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string sizeLine = Study3Companies.BuildCompany(root, n);
            string db = Path.Combine(root, "db-" + n, "optipaie.db");
            string dirt = MakeDirty(db);
            TestContext.Progress.WriteLine(sizeLine + Environment.NewLine + dirt);

            var report = new StringBuilder();
            var problems = new List<string>();
            string here = TestContext.CurrentContext.TestDirectory;
            string basePath = Path.Combine(here, "Speed", "click-baseline.csv");
            // the baseline is measured at 100 employees (the release size): request counts grow with the company
            bool unset = n != 100 || !File.Exists(basePath) || File.ReadAllText(basePath).Contains("UNSET");
            var baseline = new Dictionary<string, (int Ui, int All)>();
            if (!unset)
                foreach (string[] r in File.ReadAllLines(basePath).Skip(1).Where(l => l.Trim().Length > 0).Select(l => l.Split(',')))
                    baseline[r[0] + "|" + r[1]] = (int.Parse(r[2], Inv), int.Parse(r[3], Inv));
            var csv = new List<string> { "lang,section,uiRequests,allRequests" };
            report.AppendLine("## OptiPaie 40-click check - " + n + " employees with blocking conditions (" + dirt + ")" +
                              (Software ? " - SOFTWARE RENDERING (no graphics acceleration, as a virtual machine or remote desktop)" : ""));
            foreach (string lang in new[] { "fr", "ar" })
            {
                List<(int Click, string Key, double Ms, int UiSql, int AllSql)> clicks = Run(db, lang);
                report.AppendLine();
                report.AppendLine("### " + (lang == "fr" ? "French" : "Arabic"));
                report.AppendLine("| click | section | ms until it answers | requests on the window's thread | requests in all |");
                report.AppendLine("|---:|---|---:|---:|---:|");
                foreach (var c in clicks)
                    report.AppendLine("| " + c.Click + " | " + c.Key + " | " + c.Ms.ToString("0", Inv) + " | " + c.UiSql + " | " + c.AllSql + " |");

                foreach (var c in clicks.Where(c => c.Ms > MaxClickSeconds * 1000))
                    problems.Add(lang + ": click " + c.Click + " (" + c.Key + ") took " + (c.Ms / 1000).ToString("0.00", Inv) + " s");
                double first = Median(clicks.Take(8).Select(c => c.Ms)), last = Median(clicks.Skip(Clicks - 8).Select(c => c.Ms));
                if (last > first * 1.5 + 150) problems.Add(lang + ": the clicks get slower - median of the first 8 " + first.ToString("0", Inv) + " ms, of the last 8 " + last.ToString("0", Inv) + " ms");
                foreach (IGrouping<string, (int Click, string Key, double Ms, int UiSql, int AllSql)> g in clicks.Skip(Round.Length).GroupBy(c => c.Key))
                {
                    int ui = g.Max(c => c.UiSql), all = g.Max(c => c.AllSql);
                    csv.Add(lang + "," + g.Key + "," + ui.ToString(Inv) + "," + all.ToString(Inv));
                    // The click waits for the window's thread only: that is the count compared (the rest is reported).
                    if (baseline.TryGetValue(lang + "|" + g.Key, out var b) && ui > b.Ui * 1.25 + 20)
                        problems.Add(lang + ": a click on " + g.Key + " (already opened) sends " + ui + " requests on the window's thread" +
                                     " - the last release sent " + b.Ui);
                }
                report.AppendLine();
                report.AppendLine("clicks 1/10/20/40: " + string.Join(" / ", new[] { 1, 10, 20, 40 }.Select(i => clicks[i - 1].Ms.ToString("0", Inv) + " ms")) +
                                  " - median first 8 " + first.ToString("0", Inv) + " ms, last 8 " + last.ToString("0", Inv) + " ms");
            }
            report.AppendLine();
            report.AppendLine(problems.Count == 0 ? "**Verdict: no click lags, nothing grows.**" : "**Verdict: " + problems.Count + " problem(s):**");
            foreach (string p in problems) report.AppendLine("- " + p);
            if (unset) report.AppendLine(n != 100 ? "- (requests reported only: the baseline is for 100 employees)" : "- (no request baseline yet: measured and reported only - commit click-now.csv as Speed/click-baseline.csv)");

            File.WriteAllText(Path.Combine(here, "click-report.md"), report.ToString());
            File.WriteAllLines(Path.Combine(here, "click-now.csv"), csv);
            string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
            if (!string.IsNullOrEmpty(summary)) File.AppendAllText(summary, report.ToString());
            TestContext.Progress.WriteLine(report.ToString());
            try { Directory.Delete(root, true); } catch { }
            foreach (string d in Leftovers) { try { Directory.Delete(d, true); } catch { } }
            Leftovers.Clear();

            if (Environment.GetEnvironmentVariable("SPEED_CHECK_ACCEPT") == "1") return;     // the owner was told in the first line and accepted
            Assert.That(problems, Is.Empty, "Section clicks lag - tell the owner in the FIRST LINE before shipping:\n" + string.Join("\n", problems));
        }

        /// <summary>The blocking conditions of a real company, written straight into the copy.</summary>
        internal static string MakeDirty(string db)
        {
            using (var c = new SQLiteConnection("Data Source=" + db + ";Pooling=false"))
            {
                c.Open();
                Func<string, object> one = sql => { using (var cmd = new SQLiteCommand(sql, c)) return cmd.ExecuteScalar(); };
                Func<string, List<long>> ids = sql =>
                {
                    var l = new List<long>();
                    using (var cmd = new SQLiteCommand(sql, c)) using (var r = cmd.ExecuteReader()) while (r.Read()) l.Add(r.GetInt64(0));
                    return l;
                };
                Action<string> exec = sql => { using (var cmd = new SQLiteCommand(sql, c)) cmd.ExecuteNonQuery(); };
                string today = DateTime.Today.ToString("yyyy-MM-dd", Inv);

                exec("UPDATE Companies SET CnasEmployerNumber = NULL");
                // the latest month's close is refused: three of its payslips no longer add up
                object run = one("SELECT Id FROM PayrollRuns ORDER BY PeriodYear DESC, PeriodMonth DESC LIMIT 1");
                List<long> slips = ids("SELECT Id FROM Payslips WHERE RunId = " + run + " AND Status = 1 ORDER BY Id LIMIT 3");
                exec("UPDATE Payslips SET NetSalaire = NetSalaire + 100 WHERE Id IN (" + string.Join(",", slips) + ")");
                // 50 late evaluations: an open period that ended before today, every other active employee evaluated
                List<long> active = ids("SELECT Id FROM Employees WHERE IsActive = 1 AND IsDeleted = 0 ORDER BY Id");
                long company = Convert.ToInt64(one("SELECT Id FROM Companies LIMIT 1"), Inv);
                exec("UPDATE EvalPeriods SET Status = 2");
                exec("INSERT INTO EvalPeriods (CompanyId, Name, Cadence, StartDate, EndDate, Status, CreatedAtUtc, IsDeleted) VALUES (" + company +
                     ", 'Contrôle 40 clics', 2, '" + DateTime.Today.AddDays(-60).ToString("yyyy-MM-dd", Inv) + " 00:00:00Z', '" + DateTime.Today.AddDays(-10).ToString("yyyy-MM-dd", Inv) +
                     " 00:00:00Z', 1, '" + today + " 00:00:00Z', 0)");
                long period = Convert.ToInt64(one("SELECT last_insert_rowid()"), Inv);
                object template = one("SELECT Id FROM EvalTemplates ORDER BY Id LIMIT 1");
                if (template == null)
                {
                    exec("INSERT INTO EvalTemplates (CompanyId, Name, CreatedAtUtc, IsDeleted) VALUES (" + company + ", 'Contrôle', '" + today + " 00:00:00Z', 0)");
                    template = one("SELECT last_insert_rowid()");
                }
                foreach (long e in active.Skip(50))
                    exec("INSERT INTO Evaluations (PeriodId, EmployeeId, TemplateId, WeightingMode, TotalScore, Status, CreatedAtUtc, IsDeleted) VALUES (" +
                         period + ", " + e + ", " + template + ", 1, 3.5, 2, '" + today + " 00:00:00Z', 0)");
                // 15 contracts ending within 3..25 days
                List<long> contracts = ids("SELECT Id FROM EmploymentContracts WHERE Status = 2 AND IsDeleted = 0 ORDER BY Id LIMIT 15");
                for (int i = 0; i < contracts.Count; i++)
                    exec("UPDATE EmploymentContracts SET Type = 2, EndDate = '" + DateTime.Today.AddDays(3 + i * 22 / 15).ToString("yyyy-MM-dd", Inv) + " 00:00:00Z' WHERE Id = " + contracts[i]);
                // 12 leave requests waiting this year
                List<long> leave = ids("SELECT Id FROM LeaveRequests WHERE StartDate >= '" + DateTime.Today.Year + "-01-01' ORDER BY Id DESC LIMIT 12");
                if (leave.Count > 0) exec("UPDATE LeaveRequests SET Status = 1, IsDraft = 0 WHERE Id IN (" + string.Join(",", leave) + ")");
                long loans = Convert.ToInt64(one("SELECT COUNT(*) FROM Loans WHERE Status = 1 AND IsDeleted = 0"), Inv);
                return "no CNAS employer number, " + slips.Count + " payslips not adding up in the latest month, " + Math.Max(0, Math.Min(50, active.Count)) +
                       " late evaluations, " + contracts.Count + " contracts ending, " + leave.Count + " leave requests waiting, " + loans + " advances/loans running";
            }
        }

        private static readonly List<string> Leftovers = new List<string>();

        private static bool Software => Environment.GetEnvironmentVariable("CLICK_CHECK_SOFTWARE") == "1";

        private static List<(int, string, double, int, int)> Run(string source, string lang)
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // 1.64.3: CLICK_CHECK_SOFTWARE=1 draws everything with the processor, as a PC with no graphics acceleration
            if (Software) System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            _uiThread = Thread.CurrentThread.ManagedThreadId;
            if (!_hooked)
            {
                _hooked = true;
                SQLiteConnection.Changed += (sender, e) =>
                {
                    try
                    {
                        if (e.EventType != SQLiteConnectionEventType.DisposingCommand || e.Command == null || string.IsNullOrEmpty(e.Command.CommandText)) return;
                        if (e.Command.CommandText.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase)) return;
                        Interlocked.Increment(ref _allSql);
                        if (Thread.CurrentThread.ManagedThreadId == _uiThread) UiSql.Enqueue(e.Command.CommandText);
                    }
                    catch { }
                };
            }

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-clickcheck-run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(source, Path.Combine(dir, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, lang));
            var result = new List<(int, string, double, int, int)>();
            MainWindow shell = null;
            try
            {
                try { s.Trial.StartTrial(); } catch { }
                long cid = s.Companies.GetAll().First().Id;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
                shell = new MainWindow();
                Study3Timing.Place(shell);
                shell.Show();
                Study3Timing.Pump();
                var vm = (ShellViewModel)shell.DataContext;
                var nav = vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav).ToList();
                for (int i = 1; i <= Clicks; i++)
                {
                    string key = Round[(i - 1) % Round.Length];
                    NavItemViewModel item = nav.FirstOrDefault(x => x.Key == key);
                    Assert.That(item, Is.Not.Null, "no menu entry " + key);
                    Study3Timing.Pump();
                    Thread.Sleep(150);                                        // the user's hand moving to the next entry
                    while (UiSql.TryDequeue(out _)) { }
                    int all0 = Volatile.Read(ref _allSql);
                    var sw = Stopwatch.StartNew();
                    item.Command.Execute(null);
                    Study3Timing.IdleFrame();                                 // drawn, the window answers again
                    sw.Stop();
                    int ui = UiSql.Count;
                    // let the background work of this click finish (the dashboard reads its figures off the window's
                    // thread): no database request for 300 ms, so none of it is counted on the next click
                    Study3Timing.Pump();
                    for (int quiet = 0, last = -1, waited = 0; quiet < 3 && waited < 600; waited++)
                    {
                        int now = Volatile.Read(ref _allSql);
                        quiet = now == last ? quiet + 1 : 0;
                        last = now;
                        Thread.Sleep(100);
                        Study3Timing.IdleFrame();
                    }
                    result.Add((i, key, sw.Elapsed.TotalMilliseconds, ui, Volatile.Read(ref _allSql) - all0));
                    if (Environment.GetEnvironmentVariable("CLICK_CHECK_BREAKDOWN") == "1") Breakdown(i, key, vm, shell);
                }
            }
            finally
            {
                shell?.Close();
                Study3Timing.Pump();

                SQLiteConnection.ClearAllPools();
                // kept until the whole check ends: a closed window's commands can still ask the database whether they
                // may run (WPF re-queries them) while the next language runs - deleting the copy now fails that query
                Leftovers.Add(dir);
            }
            return result;
        }

        /// <summary>Diagnosis only: what each part of a click costs, run again on its own after the click.</summary>
        private static void Breakdown(int i, string key, ShellViewModel vm, MainWindow shell)
        {
            Func<Action, string> time = act =>
            {
                while (UiSql.TryDequeue(out _)) { }
                var sw = Stopwatch.StartNew();
                act();
                return sw.Elapsed.TotalMilliseconds.ToString("0", Inv) + "ms/" + UiSql.Count + "q";
            };
            string bell = time(() => typeof(ShellViewModel).GetMethod("RefreshNotifications", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(vm, null));
            string bellLayout = time(() => Study3Timing.IdleFrame());
            string activate = time(() => (vm.Current as OptiPaie.Desktop.Mvvm.IActivable)?.OnActivated());
            string activateLayout = time(() => Study3Timing.IdleFrame());
            string fit = time(() => typeof(MainWindow).GetMethod("FitNavigation", BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(shell, null));
            string relayout = time(() => { shell.InvalidateMeasure(); ((FrameworkElement)shell.Content).InvalidateMeasure(); shell.UpdateLayout(); });
            Study3Timing.Pump();
            TestContext.Progress.WriteLine("BREAKDOWN|" + i + "|" + key + "|bell=" + bell + "|bellLayout=" + bellLayout + "|screenReload=" + activate +
                                           "|screenLayout=" + activateLayout + "|fitNav=" + fit + "|relayout=" + relayout);
        }

        private static double Median(IEnumerable<double> values)
        {
            List<double> v = values.OrderBy(x => x).ToList();
            return v.Count == 0 ? 0 : v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
        }
    }
}
