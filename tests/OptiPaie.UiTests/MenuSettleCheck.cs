using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.3 - THE MENU SETTLE CHECK (its own blocking release step). The 1.64.0 left menu resized itself in a loop at
    /// some window heights (a customer filmed it; 995-996 px at 100 % here): the processor never rested and every click
    /// took seconds. This check opens the main window in French and in Arabic at 100, 125, 150 and 175 % scaling and
    /// sets every window height from 560 to 1250 units, one SCREEN pixel at a time as a window that just opened at that
    /// size, then one unit at a time as a window being resized. Heights in the report are screen pixels. It FAILS when,
    /// at any height and scaling:
    ///   - the menu still changes size after it had time to settle (a loop), or its hard limit had to stop it;
    ///   - an entry is lower than 24 px;
    ///   - the list is cut with no visible scroll bar (a section out of reach).
    /// It runs on the release machine, before the installer is built.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Category("LayoutCheck")]
    public class MenuSettleCheck
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly double[] Scalings = { 1.0, 1.25, 1.5, 1.75 };

        [Test]
        public void The_left_menu_settles_at_every_window_height_and_scaling()
        {
            string root = Path.Combine(Path.GetTempPath(), "optipaie-menucheck-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            Study3Companies.BuildCompany(root, 20);
            string db = Path.Combine(root, "db-20", "optipaie.db");
            int hMin = int.Parse(Environment.GetEnvironmentVariable("MENU_CHECK_HMIN") ?? "560", Inv);
            int hMax = int.Parse(Environment.GetEnvironmentVariable("MENU_CHECK_HMAX") ?? "1250", Inv);

            var problems = new List<string>();
            var report = new StringBuilder("## Menu settle check (window heights " + hMin + "-" + hMax + ")\n\n| language | scaling | heights | did not settle | brake | too small | out of reach | menu entry px |\n|---|---|---|---|---|---|---|---|\n");
            foreach (string lang in new[] { "fr", "ar" })
                foreach (double dpi in Scalings)
                {
                    var r = Sweep(db, lang, dpi, hMin, hMax);
                    report.AppendLine("| " + lang + " | " + (dpi * 100).ToString("0", Inv) + " % | " + r.Heights + " | " + r.Unsettled.Count + " | " + (r.Brake ? "TRIPPED" : "no") +
                                      " | " + r.TooSmall.Count + " | " + r.OutOfReach.Count + " | " + r.EntryMin.ToString("0", Inv) + "-" + r.EntryMax.ToString("0", Inv) + " |");
                    string where = lang + " " + (dpi * 100).ToString("0", Inv) + " %";
                    if (r.Unsettled.Count > 0) problems.Add(where + ": the menu did not settle at window height (screen px) " + Ranges(r.Unsettled));
                    if (r.Brake) problems.Add(where + ": the menu's hard limit had to stop it (it would have looped)");
                    if (r.TooSmall.Count > 0) problems.Add(where + ": menu entries under 24 px at " + Ranges(r.TooSmall));
                    if (r.OutOfReach.Count > 0) problems.Add(where + ": sections out of reach (cut, no scroll bar) at " + Ranges(r.OutOfReach));
                }
            report.AppendLine();
            report.AppendLine(problems.Count == 0 ? "**Verdict: the menu settles everywhere.**" : "**Verdict: " + problems.Count + " problem(s):**");
            foreach (string p in problems) report.AppendLine("- " + p);
            string here = TestContext.CurrentContext.TestDirectory;
            File.WriteAllText(Path.Combine(here, "menu-check-report.md"), report.ToString());
            string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
            if (!string.IsNullOrEmpty(summary)) File.AppendAllText(summary, report.ToString());
            TestContext.Progress.WriteLine(report.ToString());
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(root, true); } catch { }
            Assert.That(problems, Is.Empty, "The left menu does not settle - this is the 1.64.0 « every click lags » fault:\n" + string.Join("\n", problems));
        }

        private sealed class SweepResult
        {
            public int Heights; public bool Brake; public double EntryMin = double.MaxValue, EntryMax;
            public readonly List<int> Unsettled = new List<int>(), TooSmall = new List<int>(), OutOfReach = new List<int>();
        }

        private static SweepResult Sweep(string source, string lang, double dpi, int hMin, int hMax)
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-menucheck-run-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(source, Path.Combine(dir, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, lang));
            var result = new SweepResult();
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
                shell.Width = 1366 / dpi;
                shell.Show();
                VisualTreeHelper.SetRootDpi(shell, new DpiScale(dpi, dpi));
                Study3Timing.Pump();

                var stack = (FrameworkElement)shell.FindName("NavStack");
                var scroll = (ScrollViewer)shell.FindName("NavScroll");
                int sizes = 0;
                stack.SizeChanged += (o, e) => sizes++;
                FieldInfo room = typeof(MainWindow).GetField("_fitRoom", BindingFlags.NonPublic | BindingFlags.Instance);
                FieldInfo stopped = typeof(MainWindow).GetField("_fitStopped", BindingFlags.NonPublic | BindingFlags.Instance);

                // 1) as a window that just opened at this size, one SCREEN pixel at a time (the 1.64.0 loop sat on
                //    single pixels, at 150 % on fractions of a unit); 2) as a window being resized, coming down
                int pxMin = (int)Math.Ceiling(hMin * dpi), pxMax = (int)Math.Floor(hMax * dpi);
                foreach (bool fresh in new[] { true, false })
                    for (int i = 0; fresh ? i <= pxMax - pxMin : i <= hMax - hMin; i++)
                    {
                        double dip = fresh ? (pxMin + i) / dpi : hMax - i;
                        int label = fresh ? pxMin + i : (int)Math.Round((hMax - i) * dpi);
                        shell.Height = dip;
                        Run(10);
                        if (fresh)
                        {
                            // the menu's full-size values and nothing decided yet, as when the window opens
                            room?.SetValue(shell, -1d);
                            typeof(MainWindow).GetField("_fitWindowHeight", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(shell, -1d);
                            shell.Resources["NavSepMargin"] = new Thickness(6, 12, 6, 12);
                            shell.Resources["NavBrandMargin"] = new Thickness(6, 0, 0, 16);
                            shell.Resources["NavItemHeight"] = 42d;
                        }
                        sizes = 0;
                        Run(80);                                                  // a menu that settles changes a few times at most
                        result.Heights++;
                        if (sizes > 6) result.Unsettled.Add(label);
                        if (stopped != null && (bool)stopped.GetValue(shell)) { result.Brake = true; stopped.SetValue(shell, false); }
                        double entry = (double)shell.Resources["NavItemHeight"];
                        result.EntryMin = Math.Min(result.EntryMin, entry); result.EntryMax = Math.Max(result.EntryMax, entry);
                        if (entry < 23.5) result.TooSmall.Add(label);
                        if (scroll.ScrollableHeight > 0.5 && scroll.ComputedVerticalScrollBarVisibility != Visibility.Visible) result.OutOfReach.Add(label);
                    }
                result.Unsettled.Sort(); result.TooSmall.Sort(); result.OutOfReach.Sort();
                Dedup(result.Unsettled); Dedup(result.TooSmall); Dedup(result.OutOfReach);
            }
            finally
            {
                shell?.Close();
                Study3Timing.Pump();
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch { }
            }
            return result;
        }

        private static void Dedup(List<int> v)
        {
            var d = v.Distinct().ToList();
            v.Clear(); v.AddRange(d);
        }

        internal static string Ranges(List<int> v)
        {
            var parts = new List<string>();
            for (int i = 0; i < v.Count;)
            {
                int j = i;
                while (j + 1 < v.Count && v[j + 1] == v[j] + 1) j++;
                parts.Add(i == j ? v[i].ToString(Inv) : v[i] + "-" + v[j]);
                i = j + 1;
            }
            return string.Join(", ", parts);
        }

        private static void Run(int ms)
        {
            var frame = new DispatcherFrame();
            var t = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (o, e) => { t.Stop(); frame.Continue = false; };
            t.Start();
            Dispatcher.PushFrame(frame);
        }
    }
}
