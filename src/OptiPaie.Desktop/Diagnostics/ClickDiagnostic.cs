using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace OptiPaie.Desktop.Diagnostics
{
    /// <summary>
    /// 1.64.3 « Diagnostic de lenteur ». The customer turns it on with one click in Settings; from then on every
    /// section change is written to a small text file on his PC with its time and the number of layout passes it
    /// caused, plus every 10 seconds of the window doing nothing (layout passes and processor use: a layout that never
    /// settles shows here even with no click). The file's first lines say how the PC draws: graphics acceleration tier,
    /// screen size, scaling, window size, menu entry height. No names, no salaries, no company data: section keys,
    /// times and counts only. One button saves a copy where he chooses, to send it by e-mail or WhatsApp.
    /// Off by default; when off it costs one boolean test per click.
    /// </summary>
    internal static class ClickDiagnostic
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private static readonly object Gate = new object();
        private static bool? _enabled;
        private static int _layouts;
        private static Window _shell;
        private static DispatcherTimer _idle;
        private static int _idleLayouts0;
        private static TimeSpan _idleCpu0;
        private static readonly Stopwatch IdleClock = new Stopwatch();

        public static string Folder
        {
            get
            {
                string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiPaie PRO", "diagnostic");
                try { Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static string LogFile => Path.Combine(Folder, "diagnostic-lenteur.txt");
        private static string FlagFile => Path.Combine(Folder, "on");

        public static bool Enabled
        {
            get
            {
                if (_enabled == null)
                {
                    try { _enabled = File.Exists(FlagFile); } catch { _enabled = false; }
                }
                return _enabled.Value;
            }
            set
            {
                try
                {
                    if (value) File.WriteAllText(FlagFile, DateTime.Now.ToString("s", Inv));
                    else if (File.Exists(FlagFile)) File.Delete(FlagFile);
                }
                catch { }
                bool was = Enabled;
                _enabled = value;
                if (value && !was) { Write("=== diagnostic turned on"); Write(Describe()); }
                if (!value && was) Write("=== diagnostic turned off");
                Arm();
            }
        }

        /// <summary>Called once per main window.</summary>
        public static void Attach(Window shell)
        {
            _shell = shell;
            shell.LayoutUpdated += (s, e) => { if (_enabled == true) _layouts++; };
            shell.Closed += (s, e) => { if (ReferenceEquals(_shell, shell)) { _shell = null; _idle?.Stop(); } };
            if (Enabled)
            {
                shell.Loaded += (s, e) => { Write("=== program started"); Write(Describe()); };
            }
            Arm();
        }

        /// <summary>A section change starts: the time until the window answers again (idle) is written.</summary>
        public static void BeginClick(string key)
        {
            if (_enabled != true && !Enabled) return;
            var sw = Stopwatch.StartNew();
            int l0 = _layouts;
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                Write("CLICK " + key + " | " + sw.ElapsedMilliseconds.ToString(Inv) + " ms until the window answers | layout passes " + (_layouts - l0).ToString(Inv))));
        }

        public static void Note(string text)
        {
            if (Enabled) Write("NOTE " + text);
        }

        /// <summary>How this PC draws the program (no personal data).</summary>
        public static string Describe()
        {
            var sb = new StringBuilder();
            sb.Append("version ").Append(typeof(ClickDiagnostic).Assembly.GetName().Version);
            sb.Append(" | Windows ").Append(Environment.OSVersion.Version);
            int tier = RenderCapability.Tier >> 16;
            sb.Append(" | graphics acceleration tier ").Append(tier).Append(tier == 0 ? " (NONE: drawn by the processor)" : tier == 1 ? " (partial)" : " (full)");
            sb.Append(" | effects ").Append(RenderSettings.EffectsOff ? "off" : "on");
            sb.Append(" | screen ").Append(SystemParameters.PrimaryScreenWidth.ToString("0", Inv)).Append("x").Append(SystemParameters.PrimaryScreenHeight.ToString("0", Inv));
            sb.Append(" | work area ").Append(SystemParameters.WorkArea.Width.ToString("0", Inv)).Append("x").Append(SystemParameters.WorkArea.Height.ToString("0", Inv));
            if (_shell != null)
            {
                try
                {
                    DpiScale dpi = VisualTreeHelper.GetDpi(_shell);
                    sb.Append(" | scaling ").Append((dpi.DpiScaleY * 100).ToString("0", Inv)).Append(" %");
                }
                catch { }
                sb.Append(" | window ").Append(_shell.ActualWidth.ToString("0", Inv)).Append("x").Append(_shell.ActualHeight.ToString("0", Inv))
                  .Append(" ").Append(_shell.WindowState);
                object h = _shell.TryFindResource("NavItemHeight");
                if (h is double d) sb.Append(" | menu entry ").Append(d.ToString("0", Inv)).Append(" px");
                if (_shell is OptiPaie.Desktop.Shell.MainWindow mw) sb.Append(" | menu size changes ").Append(mw.NavFitChanges.ToString(Inv));
            }
            sb.Append(" | processors ").Append(Environment.ProcessorCount.ToString(Inv));
            sb.Append(" | language ").Append(CultureInfo.CurrentUICulture.Name);
            return "PC " + sb;
        }

        /// <summary>Copies the file to a place the customer chooses. Returns the new path, or null.</summary>
        public static bool HasFile => File.Exists(LogFile);

        private static void Arm()
        {
            if (_enabled == true && _shell != null)
            {
                if (_idle == null)
                {
                    _idle = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
                    _idle.Tick += (s, e) => SampleIdle();
                }
                _idleLayouts0 = _layouts;
                _idleCpu0 = Process.GetCurrentProcess().TotalProcessorTime;
                IdleClock.Restart();
                _idle.Start();
            }
            else _idle?.Stop();
        }

        private static void SampleIdle()
        {
            try
            {
                double ms = IdleClock.Elapsed.TotalMilliseconds;
                TimeSpan cpu = Process.GetCurrentProcess().TotalProcessorTime;
                int passes = _layouts - _idleLayouts0;
                double pct = ms > 0 ? (cpu - _idleCpu0).TotalMilliseconds / ms * 100 : 0;
                Write("EVERY 10 s | layout passes " + passes.ToString(Inv) + " | processor " + pct.ToString("0", Inv) + " % of one core");
                _idleLayouts0 = _layouts; _idleCpu0 = cpu; IdleClock.Restart();
            }
            catch { }
        }

        private static void Write(string line)
        {
            lock (Gate)
            {
                try
                {
                    string f = LogFile;
                    if (File.Exists(f) && new FileInfo(f).Length > 2 * 1024 * 1024)
                    {
                        string old = Path.Combine(Folder, "diagnostic-lenteur-old.txt");
                        if (File.Exists(old)) File.Delete(old);
                        File.Move(f, old);
                    }
                    File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", Inv) + " " + line + Environment.NewLine, Encoding.UTF8);
                }
                catch { }
            }
        }
    }

    /// <summary>
    /// 1.64.3: with no graphics acceleration (render tier 0: a virtual machine, a remote desktop, a Mac running
    /// Windows without its graphics driver) WPF draws with the processor, and the soft shadows under the cards and the
    /// popups are the most expensive thing on the screen. They are switched off there, by the program itself.
    /// </summary>
    internal static class RenderSettings
    {
        public static bool EffectsOff { get; private set; }

        public static void Apply(Application app)
        {
            bool software = (RenderCapability.Tier >> 16) == 0
                            || System.Windows.Media.RenderOptions.ProcessRenderMode == System.Windows.Interop.RenderMode.SoftwareOnly
                            || Environment.GetEnvironmentVariable("OPTIPAIE_NO_EFFECTS") == "1";
            if (!software || app == null) return;
            EffectsOff = true;
            app.Resources["CardShadowEffect"] = null;
            app.Resources["HeroShadowEffect"] = null;
            app.Resources["PopupShadowEffect"] = null;
            app.Resources["PanelShadowEffect"] = null;
        }
    }
}
