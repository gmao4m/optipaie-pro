using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.72.0 — before/after pictures of the sections, French and Arabic, for the « easy to use » pass.
    /// UX_DB: a database COPY in the temporary folder (never the live one), or empty for a new empty company.
    /// UX_OUT: the folder for the pictures; UX_TAG: before / after; UX_KEYS: section keys (default: all), « kit » = the design kit.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class UxShots
    {
        private const double Width = 1360;
        private const double Scale = 1.0;

        internal static readonly (string Key, string Vm, string View)[] Screens =
        {
            ("kit",          null,                        "DesignKitView"),
            ("dashboard",    "DashboardViewModel",       "DashboardView"),
            ("employees",    "EmployeesViewModel",       "EmployeesView"),
            ("attendance",   "AttendanceMatrixViewModel","AttendanceMatrixView"),
            ("pointagesettings", "PointageSettingsViewModel", "PointageSettingsWindow"),
            ("payroll",      "PayrollViewModel",         "PayrollView"),
            ("leave",        "LeaveViewModel",           "LeaveView"),
            ("loans",        "LoanViewModel",            "LoanView"),
            ("loansreport",  "LoanReportViewModel",      "LoanReportView"),
            ("contracts",    "ContractViewModel",        "ContractView"),
            ("certificates", "CertificateViewModel",     "CertificateView"),
            ("cnas",         "CnasHubViewModel",         "CnasHubView"),
            ("attestations", "AttestationsViewModel",    "AttestationsView"),
            ("performance",  "PerformanceViewModel",     "PerformanceView"),
            ("training",     "TrainingViewModel",        "TrainingView"),
            ("assets",       "AssetViewModel",           "AssetView"),
            ("ats",          "AtsViewModel",             "AtsView"),
            ("archive",      "ArchiveViewModel",         "ArchiveView"),
            ("reports",      "ReportsViewModel",         "ReportsView"),
            ("settings",     "SettingsViewModel",        "SettingsView"),
            ("companies",    "CompaniesViewModel",       "CompaniesView"),
            ("guide",        "GuideViewModel",           "GuideView"),
        };

        [Test]
        public void Shots()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            string temp = Path.GetFullPath(Path.GetTempPath());
            string work = Path.Combine(temp, "optipaie-ux-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string source = Environment.GetEnvironmentVariable("UX_DB");
            if (!string.IsNullOrWhiteSpace(source))
            {
                source = Path.GetFullPath(source);
                if (source.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) Assert.Fail("never the live database");
                File.Copy(source, Path.Combine(work, "optipaie.db"));
            }
            var config = new AppConfiguration(work, "fr");
            Assert.That(config.DatabaseFilePath, Does.StartWith(work), "the copy, never the default database");
            AppServices services = CompositionRoot.Build(config);
            try { services.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(services.Localization);
            services.CompanyContext.Reload();
            if (services.CompanyContext.Active == null)
            {
                long cid = services.Companies.Create(new Company { NameFr = "SARL Exemple", NameAr = "شركة مثال", Nif = "000000000000172" }).Value;
                services.CompanyContext.Reload();
                services.CompanyContext.Active = services.Companies.Get(cid);
            }

            // 1.73.0: UX_RECORDMODE = NotAsked | Manual | Device | Both, set on the copy before the pictures
            string rm = Environment.GetEnvironmentVariable("UX_RECORDMODE");
            if (!string.IsNullOrWhiteSpace(rm) && services.TimeClock != null)
            {
                var prefs = services.TimeClock.GetPrefs(services.CompanyContext.Active.Id);
                prefs.RecordMode = (OptiPaie.Core.TimeClock.RecordMode)Enum.Parse(typeof(OptiPaie.Core.TimeClock.RecordMode), rm, true);
                services.TimeClock.SavePrefs(services.CompanyContext.Active.Id, prefs);
            }

            string outDir = Environment.GetEnvironmentVariable("UX_OUT") ?? Path.Combine(temp, "optipaie-ux-shots");
            string tag = Environment.GetEnvironmentVariable("UX_TAG") ?? "now";
            Directory.CreateDirectory(outDir);
            string keys = Environment.GetEnvironmentVariable("UX_KEYS");
            var wanted = string.IsNullOrWhiteSpace(keys) ? null : new HashSet<string>(keys.Split(',').Select(k => k.Trim()));
            ThemeManager.Apply(false);
            Assembly asm = typeof(App).Assembly;
            var log = new List<string>();

            foreach ((string key, string vmName, string viewName) in Screens)
            {
                if (wanted != null && !wanted.Contains(key)) continue;
                foreach (string lang in new[] { "fr", "ar" })
                {
                    try
                    {
                        services.Localization.SetLanguage(lang);
                        object vm = vmName == "PointageSettingsViewModel"
                            ? new OptiPaie.Desktop.ViewModels.Attendance.PointageSettingsViewModel(services, services.TimeClock, services.CompanyContext.Active.Id)
                            : vmName == null ? null : BuildVm(asm, vmName, services);
                        if (vmName != null && vm == null) { log.Add($"{key}/{lang}: VM {vmName} not built"); continue; }
                        if (vm != null) Activate(vm);
                        Type viewType = asm.GetTypes().First(t => t.Name == viewName);
                        var view = (FrameworkElement)Activator.CreateInstance(viewType);
                        if (view is Window w0) { var inner = (FrameworkElement)w0.Content; w0.Content = null; inner.Width = Width - 40; view = inner; } // a window: its content
                        if (vm != null) view.DataContext = vm;
                        var host = new Border
                        {
                            Background = (Brush)Application.Current.Resources["Canvas"],
                            FlowDirection = services.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                            Child = view
                        };
                        OptiPaie.Desktop.Controls.SectionLookProps.SetKey(host, key == "certificates" ? "work_certificate" : key); // 1.73.0: the section's icon + accent
                        var win = new Window { Width = Width + 2, Height = 900, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Content = host };
                        win.Show();
                        Settle(1500);
                        host.Measure(new Size(Width, double.PositiveInfinity));
                        double h = Math.Max(760, Math.Min(2400, host.DesiredSize.Height));
                        win.Height = h + 2; win.UpdateLayout();
                        host.Arrange(new Rect(0, 0, Width, h)); host.UpdateLayout();
                        Settle(400);
                        var rtb = new RenderTargetBitmap((int)(Width * Scale), (int)(h * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
                        rtb.Render(host);
                        string file = Path.Combine(outDir, $"{key}-{tag}-{lang}.png");
                        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                        using (var fs = new FileStream(file, FileMode.Create)) enc.Save(fs);
                        log.Add($"{key}/{lang}: OK buttons {CountButtons(host)}");
                        win.Close();
                    }
                    catch (Exception ex)
                    {
                        while (ex.InnerException != null) ex = ex.InnerException;
                        log.Add($"{key}/{lang}: ERROR {ex.GetType().Name}: {ex.Message}");
                    }
                }
            }
            File.WriteAllLines(Path.Combine(outDir, $"_log-{tag}.txt"), log);
            foreach (string l in log) TestContext.WriteLine(l);
            try { Directory.Delete(work, true); } catch { }
        }

        /// <summary>Buttons a customer sees (visible, with a size), as the audit counts them.</summary>
        internal static int CountButtons(DependencyObject root)
        {
            int n = 0;
            int c = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < c; i++)
            {
                DependencyObject d = VisualTreeHelper.GetChild(root, i);
                if (d is System.Windows.Controls.Primitives.ButtonBase b && b.IsVisible && b.ActualWidth > 0 && !(b is System.Windows.Controls.Primitives.ScrollBar)
                    && !(b is System.Windows.Controls.Primitives.RepeatButton) && !(b is System.Windows.Controls.Primitives.DataGridColumnHeader)) n++;
                n += CountButtons(d);
            }
            return n;
        }

        /// <summary>1.72.0: set by the button audit, so a button that opens another section counts as working.</summary>
        internal static Action<string> NavHook;

        internal static object BuildVm(Assembly asm, string vmName, AppServices services)
        {
            Type t = asm.GetTypes().FirstOrDefault(x => x.Name == vmName);
            if (t == null) return null;
            Action<string> nav = k => NavHook?.Invoke(k);
            foreach (ConstructorInfo c in t.GetConstructors())
            {
                ParameterInfo[] p = c.GetParameters();
                try
                {
                    if (p.Length == 1 && p[0].ParameterType.IsInstanceOfType(services)) return c.Invoke(new object[] { services });
                    if (p.Length == 2 && p[0].ParameterType.IsInstanceOfType(services) && typeof(Delegate).IsAssignableFrom(p[1].ParameterType))
                        return c.Invoke(new object[] { services, nav });
                    // « Réglages du pointage »: (services, clock, company) — the way the attendance screen opens it
                    if (p.Length == 3 && p[0].ParameterType.IsInstanceOfType(services) && p[1].ParameterType.IsInstanceOfType(services.TimeClock) && p[2].ParameterType == typeof(long))
                        return c.Invoke(new object[] { services, services.TimeClock, services.CompanyContext.ActiveId });
                }
                catch { }
            }
            return null;
        }

        internal static void Activate(object vm)
        {
            try
            {
                MethodInfo sync = vm.GetType().GetMethod("LoadSynchronouslyForRender", BindingFlags.Public | BindingFlags.Instance);
                if (sync != null) { sync.Invoke(vm, null); return; }
                vm.GetType().GetMethod("OnActivated", BindingFlags.Public | BindingFlags.Instance)?.Invoke(vm, null);
            }
            catch { }
        }

        internal static void Settle(int ms)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            do
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            } while (DateTime.UtcNow < end);
        }
    }
}
