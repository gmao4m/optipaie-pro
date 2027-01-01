using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.Views;
using OptiPaie.Desktop.ViewModels;
using static OptiPaie.UiTests.Study3Timing;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.73.0 Part 1 ([Explicit]): how long EVERY section of the left menu takes to become usable, from the click
    /// (the menu entry's own command) to the screen drawn with its data (IsLoading false and the screen thread idle),
    /// on a COPY of a big study company. Three rounds through the whole menu: round 1 is the first visit of the
    /// session, rounds 2 and 3 are coming back. Database requests are counted per open.
    ///   NAVT_DB  = folder holding optipaie.db (e.g. the study builder's db-300)   NAVT_OUT = where the table goes
    ///   NAVT_TAG = a name for the table file (before / after)
    /// Never the live folder: the database is copied to a new temp folder first.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class NavTiming
    {
        private static readonly ConcurrentQueue<string> Sql = new ConcurrentQueue<string>();
        private static bool _hooked;

        [Test]
        public void Time_every_section()
        {
            string src = Environment.GetEnvironmentVariable("NAVT_DB");
            string outDir = Environment.GetEnvironmentVariable("NAVT_OUT");
            string tag = Environment.GetEnvironmentVariable("NAVT_TAG") ?? "now";
            string lang = Environment.GetEnvironmentVariable("NAVT_LANG") ?? "fr";
            Assert.That(src, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            Assert.That(outDir, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            Directory.CreateDirectory(outDir);

            var total = Stopwatch.StartNew();
            if (Application.Current == null) { var app = new App(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; typeof(App).GetMethod("InitializeComponent")?.Invoke(app, null); }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")?.GetMethod("Register", BindingFlags.Public | BindingFlags.Static)?.Invoke(null, null);
            if (!_hooked)
            {
                _hooked = true;
                SQLiteConnection.Changed += (sender, e) =>
                {
                    try
                    {
                        if (e.EventType == SQLiteConnectionEventType.DisposingCommand && e.Command != null && !string.IsNullOrEmpty(e.Command.CommandText)
                            && !e.Command.CommandText.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
                        {
                            string t = e.Command.CommandText;
                            if (t.Contains("AppSettings WHERE SettingKey") || t.Contains("FROM Employees WHERE Id = @id") || t.Contains("EmployeeContractKinds WHERE") || t.Contains("LoanMovements WHERE LoanId") || t.Contains("AssetAssignments WHERE AssetId") || t.Contains("LoanRepayments WHERE LoanId") || t.Contains("PayrollRuns WHERE Id"))
                                t += " /*" + string.Join(" <- ", Environment.StackTrace.Split('\n').Select(f => f.Trim()).Where(f => f.Contains("OptiPaie.") && !f.Contains("OptiPaie.Data.") && !f.Contains("UiTests")).Take(4).Select(f => f.Length > 3 ? f.Substring(3) : f)) + "*/";
                            Sql.Enqueue(t);
                        }
                    }
                    catch { }
                };
            }

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-navt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(Path.Combine(src, "optipaie.db"), Path.Combine(dir, "optipaie.db"));
            var lines = new List<string>();

            var sw = Stopwatch.StartNew();
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, lang));
            double tServices = sw.Elapsed.TotalMilliseconds;
            try { s.Trial.StartTrial(); } catch { }
            OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage(lang);
            long cid = s.Companies.GetAll().First().Id;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

            sw.Restart();
            var shell = new MainWindow();
            Place(shell);
            App.ApplyFlowDirection(shell);
            shell.Show();
            var vm = (ShellViewModel)shell.DataContext;
            Pump(() => !(Prop(vm.Current, "IsLoading") is bool b) || !b);
            double tShell = sw.Elapsed.TotalMilliseconds;
            lines.Add($"start-up\tservices (database open + checks)\t{tServices:0}");
            lines.Add($"start-up\tmain window shown with the dashboard\t{tShell:0}");
            lines.Add($"start-up\ttotal\t{tServices + tShell:0}");

            List<NavItemViewModel> items = vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav).ToList();
            string only = Environment.GetEnvironmentVariable("NAVT_ONLY");
            if (!string.IsNullOrEmpty(only)) items = items.Where(i => only.Split(',').Contains(i.Key)).ToList();
            bool sample = Environment.GetEnvironmentVariable("NAVT_SAMPLE") == "1";
            Thread ui = Thread.CurrentThread;
            var samples = new Dictionary<string, Dictionary<string, int>>();
            string sampling = null;
            Thread sampler = null;
            if (sample)
            {
                sampler = new Thread(() =>
                {
                    while (true)
                    {
                        Thread.Sleep(40);
                        string key = sampling;
                        if (key == null) continue;
                        string trace = null;
#pragma warning disable 618
                        try { ui.Suspend(); try { trace = new StackTrace(ui, false).ToString(); } finally { ui.Resume(); } } catch { }
#pragma warning restore 618
                        if (trace == null) continue;
                        var all = trace.Split('\n').Select(f => f.Trim()).Where(f => f.Length > 0).ToList();
                        var frames = all.Where(f => f.Contains("OptiPaie.")).Take(5).ToList();
                        string sig = string.Join(" <- ", all.Take(8)) + (frames.Count == 0 ? "" : "  ||| " + string.Join(" <- ", frames));
                        lock (samples)
                        {
                            if (!samples.TryGetValue(key, out var d)) samples[key] = d = new Dictionary<string, int>();
                            d[sig] = d.TryGetValue(sig, out int c) ? c + 1 : 1;
                        }
                    }
                }) { IsBackground = true };
                sampler.Start();
            }
            var table = new Dictionary<string, List<(double Ms, int Sql)>>();
            var sqlBy = new Dictionary<string, Dictionary<string, int>>();
            var exec = new Dictionary<string, List<double>>();
            var titles = new Dictionary<string, string>();
            for (int round = 1; round <= 3; round++)
            {
                foreach (NavItemViewModel item in items)
                {
                    titles[item.Key] = item.Title;
                    Pump();
                    Settle();
                    while (Sql.TryDequeue(out _)) { }
                    sw.Restart();
                    if (round == 1) sampling = item.Key;
                    try { item.Command.Execute(null); }
                    catch (Exception ex) { lines.Add($"ERROR\t{item.Key}\t{ex.GetType().Name}: {ex.Message}"); continue; }
                    double execMs = sw.Elapsed.TotalMilliseconds;
                    if (!exec.TryGetValue(item.Key, out var el)) exec[item.Key] = el = new List<double>();
                    el.Add(execMs);
                    Pump(() => !(Prop(vm.Current, "IsLoading") is bool b) || !b);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    sampling = null;
                    Settle();
                    int n = 0;
                    while (Sql.TryDequeue(out string q))
                    {
                        n++;
                        if (round == 1)
                        {
                            string norm = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(q, "\\s+", " "), "'[^']*'|\\b\\d+\\b(?![^/]*\\*/)", "?");
                            if (norm.Length > 900) norm = norm.Substring(0, 900);
                            if (!sqlBy.TryGetValue(item.Key, out var m)) sqlBy[item.Key] = m = new Dictionary<string, int>();
                            m[norm] = m.TryGetValue(norm, out int c) ? c + 1 : 1;
                        }
                    }
                    if (!table.TryGetValue(item.Key, out var l)) table[item.Key] = l = new List<(double, int)>();
                    l.Add((ms, n));
                }
            }

            var inv = CultureInfo.InvariantCulture;
            lines.Add("section\tkey\tfirst visit ms\tcoming back ms (median of 2)\tdatabase requests (first / back)\tof which in the click itself (first / back)");
            foreach (NavItemViewModel item in items)
            {
                if (!table.TryGetValue(item.Key, out var l) || l.Count == 0) continue;
                double first = l[0].Ms;
                double back = l.Count >= 3 ? (l[1].Ms + l[2].Ms) / 2 : l.Last().Ms;
                var ex = exec[item.Key];
                lines.Add($"{titles[item.Key]}\t{item.Key}\t{first.ToString("0", inv)}\t{back.ToString("0", inv)}\t{l[0].Sql} / {(l.Count > 1 ? l[1].Sql : 0)}\t{ex[0]:0} / {(ex.Count > 2 ? (ex[1] + ex[2]) / 2 : ex.Last()):0}");
            }
            // one payslip opened the way the archive's « › » opens it (data + the PDF the preview shows), twice
            try
            {
                var fiche = new OptiPaie.Desktop.Documents.FicheService();
                var company = s.Companies.Get(cid);
                var someone = s.Employees.GetByCompany(cid, false).Skip(10).First();
                var slip = s.Archive.GetPayslipsByEmployee(someone.Id).First(p => p.Status == OptiPaie.Core.Enums.PayslipStatus.Active);
                var run = s.Archive.GetRun(slip.RunId);
                for (int i = 1; i <= 2; i++)
                {
                    sw.Restart();
                    var m = fiche.FromPayslip(company, s.Employees.Get(someone.Id), s.Archive.GetPayslip(slip.Id), false, run.PeriodYear, run.PeriodMonth);
                    fiche.ExportPdf(m, Path.Combine(dir, "open-" + i + ".pdf"));
                    lines.Add($"open one payslip (data + PDF)\t{(i == 1 ? "first" : "again")}\t{sw.Elapsed.TotalMilliseconds:0}");
                }
            }
            catch (Exception ex) { lines.Add("open one payslip\tERROR\t" + ex.Message); }
            lines.Add($"total harness time\t\t{total.Elapsed.TotalSeconds:0} s");
            File.WriteAllLines(Path.Combine(outDir, "nav-" + tag + "-sql.txt"), sqlBy.SelectMany(kv =>
                new[] { "### " + kv.Key + " (" + kv.Value.Values.Sum() + ")" }.Concat(kv.Value.OrderByDescending(x => x.Value).Take(10).Select(x => x.Value + "\t" + x.Key))));
            if (sample)
                lock (samples)
                    File.WriteAllLines(Path.Combine(outDir, "nav-" + tag + "-samples.txt"), samples.SelectMany(kv =>
                        new[] { "### " + kv.Key + " (" + kv.Value.Values.Sum() + " samples x 40 ms)" }
                        .Concat(kv.Value.OrderByDescending(x => x.Value).Take(12).Select(x => x.Value + "\t" + x.Key))));
            File.WriteAllLines(Path.Combine(outDir, "nav-" + tag + "-" + lang + ".tsv"), lines);
            TestContext.Progress.WriteLine(string.Join(Environment.NewLine, lines));
            // NAVT_SHOT=key1,key2: a picture of the whole window (menu + section), light then dark
            string shotKeys = Environment.GetEnvironmentVariable("NAVT_SHOT");
            if (!string.IsNullOrWhiteSpace(shotKeys))
            {
                foreach (bool dark in new[] { false, true })
                {
                    OptiPaie.Desktop.Composition.ThemeManager.Apply(dark);
                    foreach (string k in shotKeys.Split(','))
                    {
                        var item = items.FirstOrDefault(n => n.Key == k.Trim());
                        if (item == null) continue;
                        item.Command.Execute(null);
                        Pump(() => !(Prop(vm.Current, "IsLoading") is bool b2) || !b2); Settle(); Settle();
                        var root = (FrameworkElement)shell.Content;
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(root);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(Path.Combine(outDir, $"win-{tag}-{lang}-{k.Trim()}{(dark ? "-dark" : "")}.png"))) enc.Save(fs);
                    }
                }
                OptiPaie.Desktop.Composition.ThemeManager.Apply(false);
            }
            // 1.73.0 NAVT_F1=section1,section2: F1 on a section opens the guide at that section's page (picture of each)
            // NAVT_GUIDESEARCH=q1|q2: a search inside the guide, its result count and first page (picture of each)
            string f1Keys = Environment.GetEnvironmentVariable("NAVT_F1");
            string guideSearches = Environment.GetEnvironmentVariable("NAVT_GUIDESEARCH");
            if (!string.IsNullOrWhiteSpace(f1Keys) || !string.IsNullOrWhiteSpace(guideSearches))
            {
                var glines = new List<string>();
                void ShotWin(string name)
                {
                    Settle(); Settle();
                    var root = (FrameworkElement)shell.Content;
                    int rw = (int)root.ActualWidth, rh = (int)root.ActualHeight;
                    var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(rw, rh, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                    // a right-to-left window pictured on its own comes out mirrored (a WPF capture quirk, not the screen): draw it back
                    var dv = new System.Windows.Media.DrawingVisual();
                    using (var dc = dv.RenderOpen())
                    {
                        if (root.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new System.Windows.Media.ScaleTransform(-1, 1, rw / 2.0, 0));
                        dc.DrawRectangle(new System.Windows.Media.VisualBrush(root) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left, AlignmentY = System.Windows.Media.AlignmentY.Top }, null, new Rect(0, 0, rw, rh));
                    }
                    rtb.Render(dv);
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                    using (var fs = File.Create(Path.Combine(outDir, $"guide-{tag}-{lang}-{name}.png"))) enc.Save(fs);
                }
                foreach (string k in (f1Keys ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var item = items.FirstOrDefault(n => n.Key == k.Trim());
                    if (item == null) { glines.Add("F1	" + k + "	NOT IN MENU"); continue; }
                    item.Command.Execute(null);
                    Pump(() => !(Prop(vm.Current, "IsLoading") is bool b3) || !b3); Settle();
                    var sw1 = Stopwatch.StartNew();
                    vm.OpenGuideForCurrent();
                    Settle();
                    sw1.Stop();
                    var g = vm.Current as OptiPaie.Desktop.ViewModels.Guide.GuideViewModel;
                    glines.Add($"F1\t{k}\t{(g == null ? "NOT THE GUIDE" : g.Selected?.Feature?.Id + " | " + g.Selected?.Text)}\t{sw1.ElapsedMilliseconds} ms");
                    ShotWin("f1-" + k.Trim());
                }
                foreach (string q in (guideSearches ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var g = vm.Current as OptiPaie.Desktop.ViewModels.Guide.GuideViewModel;
                    if (g == null) { vm.SettingsNav.First(n => n.Key == "guide").Command.Execute(null); Settle(); g = (OptiPaie.Desktop.ViewModels.Guide.GuideViewModel)vm.Current; }
                    var sw2 = Stopwatch.StartNew();
                    g.Search = q;
                    Pump(() => g.ShownSearch == q || sw2.ElapsedMilliseconds > 3000);
                    sw2.Stop();
                    glines.Add($"SEARCH\t{q}\t{g.Items.Count} pages\tfirst: {g.Items.FirstOrDefault()?.Text}\t{sw2.ElapsedMilliseconds} ms incl. 150 ms pause");
                    ShotWin("search-" + string.Concat(q.Where(char.IsLetterOrDigit)).ToLowerInvariant());
                }
                File.WriteAllLines(Path.Combine(outDir, "guide-" + tag + "-" + lang + ".txt"), glines);
                TestContext.Progress.WriteLine(string.Join(Environment.NewLine, glines));
            }
            // 1.73.0 NAVT_SEARCH=q1|q2: type in the top search box of the real window, time it, and picture the results
            string searches = Environment.GetEnvironmentVariable("NAVT_SEARCH");
            if (!string.IsNullOrWhiteSpace(searches))
            {
                var gs = vm.GlobalSearch;
                var box = (System.Windows.Controls.TextBox)shell.FindName("GlobalSearchBox");
                var popup = FindPopup(shell);
                var report = new List<string>();
                int n = 0;
                // a customer opens the program, then searches: the first search right away, the others after
                foreach (string q0 in searches.Split('|').Select((q, i) => i == 0 ? q : q))
                {
                    string q = q0;
                    box.Text = string.Empty; Pump();
                    var sq = Stopwatch.StartNew();
                    box.Focus();
                    box.Text = q;                       // as if typed: the 180 ms wait, then the search off the screen thread
                    Pump(() => gs.IsOpen && gs.ShownQuery == q);
                    long ms = sq.ElapsedMilliseconds;
                    Settle();
                    report.Add($"« {q} »: {gs.Groups.Sum(g => g.Items.Count)} results in {gs.Groups.Count} groups; search itself {gs.LastMilliseconds} ms; typed-to-shown {ms} ms (includes the 180 ms pause after the last key)");
                    if (popup?.Child is FrameworkElement child)
                    {
                        Settle();
                        child.Measure(new Size(520, double.PositiveInfinity));
                        child.Arrange(new Rect(child.DesiredSize));
                        child.UpdateLayout();
                        int pw = (int)Math.Ceiling(child.ActualWidth), ph = (int)Math.Ceiling(child.ActualHeight);
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(pw, ph, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        // a right-to-left panel pictured on its own comes out mirrored (a WPF capture quirk, not the screen): draw it back
                        var dv = new System.Windows.Media.DrawingVisual();
                        using (var dc = dv.RenderOpen())
                        {
                            if (child.FlowDirection == FlowDirection.RightToLeft) dc.PushTransform(new System.Windows.Media.ScaleTransform(-1, 1, pw / 2.0, 0));
                            dc.DrawRectangle(new System.Windows.Media.VisualBrush(child) { Stretch = System.Windows.Media.Stretch.None, AlignmentX = System.Windows.Media.AlignmentX.Left, AlignmentY = System.Windows.Media.AlignmentY.Top }, null, new Rect(0, 0, pw, ph));
                        }
                        rtb.Render(dv);
                        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                        using (var fs = File.Create(Path.Combine(outDir, $"search-{tag}-{lang}-{++n}.png"))) enc.Save(fs);
                    }
                }
                File.WriteAllLines(Path.Combine(outDir, $"search-{tag}-{lang}.txt"), report);
                foreach (string l in report) TestContext.Progress.WriteLine(l);
            }
            shell.Close();
            Pump();
        }

        private static System.Windows.Controls.Primitives.Popup FindPopup(DependencyObject root)
        {
            foreach (object o in System.Windows.LogicalTreeHelper.GetChildren(root))
            {
                if (o is System.Windows.Controls.Primitives.Popup p && p.PlacementTarget is FrameworkElement fe && fe.Name == "SearchShell") return p;
                if (o is DependencyObject d) { var f = FindPopup(d); if (f != null) return f; }
            }
            return null;
        }

        /// <summary>Waits until the database has been quiet for 250 ms (a screen may finish loading in the background).</summary>
        private static void Settle()
        {
            var limit = Stopwatch.StartNew();
            var quiet = Stopwatch.StartNew();
            int seen = Sql.Count;
            while (quiet.ElapsedMilliseconds < 250 && limit.ElapsedMilliseconds < 15000)
            {
                Thread.Sleep(20);
                IdleFrame();
                if (Sql.Count != seen) { seen = Sql.Count; quiet.Restart(); }
            }
        }
    }
}
