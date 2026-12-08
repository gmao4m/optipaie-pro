using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Security;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.ViewModels.Attendance;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.TimeClock;
using OptiPaie.Tests;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.58.0 — the device connection on real-looking misbehaviour, through the REAL window, on a TEMPORARY database
    /// (never the live folder) and the ZKTeco SIMULATOR (never a real device):
    ///   * silence, half a reply, garbage, a reply after 90 s, a line dropped mid-read, a different device, nothing listening;
    ///   * each time: the window stays alive (the dispatcher keeps ticking) and closable, the result card says one plain
    ///     sentence, the USB button is on the same screen and works, the consent question is asked once, a failed send
    ///     is said once, the report is saved;
    ///   * closing the window while a device is silent lets go of the line at once.
    /// Output: docs/release-1.58.0/img/*.png and docs/release-1.58.0/proof-log.txt.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release158Proof
    {
        private static readonly string[][] Staff =
        {
            new[] { "BENALI", "Karim" }, new[] { "HAMIDI", "Samira" }, new[] { "MEZIANE", "Nabil" }, new[] { "BOUDIAF", "Yacine" }
        };

        private readonly List<string> _log = new List<string>();
        private string _root, _img;

        private void Log(string s) { _log.Add(s); TestContext.WriteLine(s); }

        [Test]
        public void TheWindow_SurvivesEveryMisbehaviour_AndTheUsbRouteAlwaysWorks()
        {
            EnsureApp();
            _root = FindRepoRoot();
            _img = Path.Combine(_root, "docs", "release-1.58.0", "img");
            Directory.CreateDirectory(_img);

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-158-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Log("Temporary database: " + config.DatabaseFilePath);
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");

            int posts = 0;
            var (listener, url) = Listen(c => { Interlocked.Increment(ref posts); c.Response.StatusCode = 500; c.Response.Close(); });
            try
            {
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL Essai Pointeuse", NameAr = "شركة تجريبية", Nif = "000000000000158" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

                var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
                using (IUnitOfWork uow = uowf.Create())
                {
                    uow.BeginTransaction();
                    foreach (string[] n in Staff)
                        uow.Employees.Insert(new Employee
                        {
                            CompanyId = cid, LastNameFr = n[0], FirstNameFr = n[1], Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true
                        });
                    uow.Commit();
                }

                // The real service, with limits short enough for a proof (the shipped ones are longer).
                string reports = Path.Combine(dir, "device-reports");
                var svc = new TimeClockService(uowf, null, null, AccessContext.Unrestricted)
                {
                    SearchOnlyKnown = true,
                    AnswerTimeoutMs = 800,
                    VariantBudgetMs = 12000,
                    HardLimitReadMs = 20000,
                    HardLimitProbeMs = 15000,
                    HardLimitClockMs = 8000,
                    HardLimitSearchMs = 20000,
                    ReportStore = new DeviceReportStore(reports)
                };
                s.TimeClock = svc;
                s.DeviceReportSender = new DeviceReportSender(url, "anon", () => "PAY-TEST-0000-0000", () => "test-device");

                ZkSimulator sim = new ZkSimulator();
                foreach (string[] n in Staff) sim.AddUser((10 + Array.IndexOf(Staff, n)).ToString(CultureInfo.InvariantCulture), n[0] + " " + n[1].ToUpperInvariant());
                for (int d = 2; d <= 6; d++)
                    for (int i = 0; i < Staff.Length; i++) sim.AddPunch((10 + i).ToString(CultureInfo.InvariantCulture), new DateTime(2026, 11, d, 7, 55 + i, 0));

                // Linked once, while the device behaves.
                var first = new TimeClockViewModel(s, svc, cid) { TypedAddress = "127.0.0.1", TypedPort = sim.Port.ToString(CultureInfo.InvariantCulture) };
                first.ShowAddressCommand.Execute(null);
                first.ProbeCommand.Execute(null);
                WaitFor(() => !first.Busy && first.Found.Count == 1, 20000);
                first.LinkCommand.Execute(first.Found[0]);
                WaitFor(() => !first.Busy && first.Readings.Count == 1, 30000);
                Log("Linked + read while it behaves: " + first.AttemptTitle + " — variant " + first.AttemptReport.Succeeded);
                Assert.That(first.AttemptWorked, Is.True);
                File.WriteAllText(Path.Combine(_root, "docs", "release-1.58.0", "sample-report-worked.json"), first.AttemptReport.SavedText, new UTF8Encoding(false));
                Shot(first, "01-worked-fr", s);
                first.Cancel();

                var rounds = new (string Name, Action<ZkSimulator> Tune)[]
                {
                    ("silence", x => x.Misbehave = ZkSimulator.Misbehaviour.Silence),
                    ("half-reply", x => x.Misbehave = ZkSimulator.Misbehaviour.HalfReply),
                    ("garbage", x => x.Misbehave = ZkSimulator.Misbehaviour.Garbage),
                    ("reply-after-90s", x => { x.Misbehave = ZkSimulator.Misbehaviour.LateReply; x.LateBy = TimeSpan.FromSeconds(90); }),
                    ("dropped-mid-read", x => x.Misbehave = ZkSimulator.Misbehaviour.DropMidRead),
                    ("different-device", x => { x.Misbehave = ZkSimulator.Misbehaviour.None; x.Serial = "AEYU198700456"; }),
                };
                string sample = Path.Combine(dir, "1_attlog.dat");
                File.WriteAllText(sample, "10\t2026-11-02 07:55:00\t1\t0\t1\t0\n11\t2026-11-02 07:56:00\t1\t0\t1\t0\n12\t2026-11-02 07:57:00\t1\t0\t1\t0\n", Encoding.ASCII);

                int k = 2;
                foreach (var round in rounds)
                {
                    round.Tune(sim);
                    Round(s, svc, cid, round.Name, (k++).ToString("00", CultureInfo.InvariantCulture), sample, ref posts, sim);
                    sim.Misbehave = ZkSimulator.Misbehaviour.None;
                    sim.Serial = "CKUH204560123";
                }

                // Nothing listening any more at the linked address.
                int deadPort = sim.Port;
                sim.Dispose();
                Round(s, svc, cid, "nothing-listening", (k++).ToString("00", CultureInfo.InvariantCulture), sample, ref posts, null);

                // Closing the window while the device is silent: the line is let go at once.
                using (ZkSimulator quiet = new ZkSimulator { Misbehave = ZkSimulator.Misbehaviour.Silence })
                {
                    svc.AnswerTimeoutMs = 5000;
                    svc.VariantBudgetMs = 60000;
                    svc.HardLimitReadMs = 120000;
                    ClockDevice dev = svc.GetDevices(cid).Single();
                    dev.Address = "127.0.0.1"; dev.Port = quiet.Port;
                    using (IUnitOfWork uow = uowf.Create()) uow.TimeClock.SaveDevice(dev);
                    var vm = new TimeClockViewModel(s, svc, cid);
                    var w = Open(vm, s);
                    vm.ReadCommand.Execute(vm.Devices[0]);
                    WaitFor(() => quiet.OpenLines > 0, 5000);
                    Thread.Sleep(300);
                    var sw = Stopwatch.StartNew();
                    w.Close();
                    WaitFor(() => quiet.OpenLines == 0, 4000);
                    Log($"Closed while the device was silent: the line was let go after {sw.ElapsedMilliseconds} ms (the device would have been waited on for up to 120 s).");
                    Assert.That(sw.ElapsedMilliseconds, Is.LessThan(3000));
                    Assert.That(quiet.Refused, Is.Empty);
                }

                // AR, two of the screens.
                s.Localization.SetLanguage("ar");
                using (ZkSimulator half = new ZkSimulator { Misbehave = ZkSimulator.Misbehaviour.HalfReply })
                {
                    svc.AnswerTimeoutMs = 800; svc.VariantBudgetMs = 12000; svc.HardLimitReadMs = 20000;
                    ClockDevice dev = svc.GetDevices(cid).Single();
                    dev.Port = half.Port;
                    using (IUnitOfWork uow = uowf.Create()) uow.TimeClock.SaveDevice(dev);
                    var vm = new TimeClockViewModel(s, svc, cid);
                    vm.ReadCommand.Execute(vm.Devices[0]);
                    WaitFor(() => !vm.Busy && vm.HasAttempt, 30000);
                    Shot(vm, "20-failed-ar", s);
                    _ = vm.ReadFileAsync(sample);
                    try { WaitFor(() => !vm.Busy && vm.AttemptWorked, 10000); }
                    catch (AssertionException) { Log("AR file: busy " + vm.Busy + ", title " + vm.AttemptTitle + ", text " + vm.AttemptText + ", mapping " + vm.HasPendingFile); throw; }
                    Shot(vm, "21-usb-worked-ar", s);
                    vm.Cancel();
                }
                s.Localization.SetLanguage("fr");

                string[] saved = Directory.GetFiles(reports);
                Log("Reports saved on this PC (temporary folder): " + saved.Length + "; POSTs received by the fake support server: " + posts);
                foreach (string f in saved)
                {
                    string text = File.ReadAllText(f);
                    foreach (string[] n in Staff)
                    {
                        Assert.That(text, Does.Not.Contain(n[0]), "no surname in " + Path.GetFileName(f));
                        Assert.That(text, Does.Not.Contain(n[1]), "no first name in " + Path.GetFileName(f));
                    }
                    Assert.That(text, Does.Not.Contain("47350").And.Not.Contain("47 350").And.Not.Contain("SARL Essai"));
                }
            }
            finally
            {
                try { listener.Stop(); } catch { }
                File.WriteAllLines(Path.Combine(_root, "docs", "release-1.58.0", "proof-log.txt"), _log);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        /// <summary>A customer who never presses the button: no socket, no row, no report file, nothing sent.</summary>
        [Test]
        public void ACustomerWhoNeverPressesTheButton_IsUnaffected_AndSendsNothing()
        {
            EnsureApp();
            string root = FindRepoRoot();
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-158-nouser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            var log = new List<string>();
            string realStore = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiPaie PRO", "device-reports");
            int realBefore = Directory.Exists(realStore) ? Directory.GetFiles(realStore).Length : 0;
            try
            {
                string before = Sockets();
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL Sans Pointeuse", Nif = "000000000000159" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
                var vm = new AttendanceMatrixViewModel(s);
                vm.OnActivated();
                var view = new AttendanceMatrixView { DataContext = vm };
                var host = new Border { Width = 1400, Child = view };
                host.Measure(new Size(1400, 900)); host.Arrange(new Rect(0, 0, 1400, 900)); host.UpdateLayout(); Pump();
                string after = Sockets();
                log.Add("Sockets of this process before: " + (before.Length == 0 ? "none" : before));
                log.Add("Sockets of this process after start + attendance screen: " + (after.Length == 0 ? "none" : after));
                Assert.That(after, Does.Not.Contain(":4370"), "no device port touched");
                Assert.That(after, Is.EqualTo(before), "no socket opened by the feature");

                var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
                using (IUnitOfWork uow = uowf.Create())
                {
                    int rows = uow.TimeClock.CountPunches(cid) + uow.TimeClock.GetDevices(cid).Count + uow.TimeClock.GetLinks(cid).Count;
                    log.Add("Fingerprint tables for this company: " + rows + " rows; import flag: " + s.TimeClock.HasImportedBefore(cid));
                    Assert.That(rows, Is.EqualTo(0));
                }
                string store = Path.Combine(dir, "device-reports");
                int files = Directory.Exists(store) ? Directory.GetFiles(store).Length : 0;
                int realAfter = Directory.Exists(realStore) ? Directory.GetFiles(realStore).Length : 0;
                log.Add("Device reports written: " + files + " (this run's folder), this PC's report folder " + realBefore + " → " + realAfter + " files");
                log.Add("Report sender in a test host: " + (s.DeviceReportSender == null ? "none (nothing can be sent)" : "present"));
                Assert.That(files, Is.EqualTo(0));
                Assert.That(realAfter, Is.EqualTo(realBefore));
                Assert.That(s.DeviceReportSender, Is.Null);
                Assert.That(Sockets(), Is.EqualTo(before), "still no socket, nothing sent");
            }
            finally
            {
                foreach (string l in log) TestContext.WriteLine(l);
                Directory.CreateDirectory(Path.Combine(root, "docs", "release-1.58.0"));
                File.WriteAllLines(Path.Combine(root, "docs", "release-1.58.0", "non-user-log.txt"), log);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        /// <summary>This process's TCP/UDP endpoints (netstat -ano filtered on our pid), sorted.</summary>
        private static string Sockets()
        {
            int pid = Process.GetCurrentProcess().Id;
            var psi = new ProcessStartInfo("netstat", "-ano") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            using (Process p = Process.Start(psi))
            {
                string all = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return string.Join(" | ", all.Split('\n').Select(l => l.Trim()).Where(l => l.EndsWith(" " + pid, StringComparison.Ordinal)).OrderBy(l => l));
            }
        }

        private void Round(AppServices s, TimeClockService svc, long cid, string name, string number, string sample, ref int posts, ZkSimulator sim)
        {
            var vm = new TimeClockViewModel(s, svc, cid);
            var w = Open(vm, s);
            LinkedDevice d = vm.Devices.Single();

            // The window's own heartbeat: a dispatcher timer that must keep ticking while the device misbehaves.
            var ticks = new List<long>();
            var clock = Stopwatch.StartNew();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input, (o, e) => ticks.Add(clock.ElapsedMilliseconds), Dispatcher.CurrentDispatcher);
            timer.Start();
            vm.ReadCommand.Execute(d);
            bool sawBusy = vm.Busy;
            WaitFor(() => !vm.Busy && vm.HasAttempt, 40000);
            timer.Stop();
            long took = clock.ElapsedMilliseconds;
            long worstGap = ticks.Zip(ticks.Skip(1), (a, b) => b - a).DefaultIfEmpty(0).Max();

            Assert.That(sawBusy, Is.True, name + ": the call runs off the main thread (the command returned at once)");
            Assert.That(worstGap, Is.LessThan(500), name + ": the window never froze");
            Assert.That(w.IsVisible, Is.True);
            Assert.That(vm.AttemptFailed, Is.True, name);
            AssertPlain(vm.AttemptTitle, name);
            AssertPlain(vm.AttemptText, name);
            AssertPlain(vm.Status, name);
            Button usb = Buttons(w).FirstOrDefault(b => (b.Content as string) == TranslationSource.Instance["Tc_UseUsb"]);
            Assert.That(usb != null && usb.IsVisible, Is.True, name + ": the USB button is on the same screen");
            Assert.That(vm.ConsentPending, Is.True, name + ": the consent question is asked");
            Assert.That(vm.AttemptReport?.SavedPath, Is.Not.Null.And.Not.Empty, name + ": saved on this PC");
            Assert.That(File.Exists(vm.AttemptReport.SavedPath), Is.True);
            if (sim != null) Assert.That(sim.Refused, Is.Empty, name + ": nothing destructive sent");
            Shot(w, number + "-" + name + "-fr");
            if (name == "half-reply")
                File.WriteAllText(Path.Combine(_root, "docs", "release-1.58.0", "sample-report-failed.json"), vm.AttemptReport.SavedText, new UTF8Encoding(false));

            // « Envoyer », the support server refuses: said once; pressed again: nothing sent twice, nothing said twice.
            int before = posts;
            vm.SendReportCommand.Execute(null);
            WaitFor(() => vm.SendNote == TranslationSource.Instance["Tc_ReportNotSent"], 15000);
            string note = vm.SendNote;
            vm.SendReportCommand.Execute(null);
            Pump();
            Assert.That(posts - before, Is.EqualTo(1), name + ": one send");
            Assert.That(vm.SendNote, Is.EqualTo(note), name + ": the note is not repeated");
            Assert.That(vm.ConsentPending, Is.False);

            // The USB route, from the same screen: the button is the window's file command, ready to press; the harness
            // reads the file it would pick (the picker itself is a modal Windows dialog the harness never opens).
            Assert.That(ReferenceEquals(usb.Command, vm.FileCommand) && usb.Command.CanExecute(null), Is.True, name + ": the USB button works");
            string outcome = vm.AttemptReport.Outcome, why = vm.AttemptText;
            int steps = vm.AttemptReport.Steps.Count;
            _ = vm.ReadFileAsync(sample);
            WaitFor(() => !vm.Busy && vm.AttemptWorked, 10000);
            Log($"{name}: back in {took} ms, window heartbeat worst gap {worstGap} ms; report outcome « {outcome} », {steps} steps; "
                + $"customer reads « {why} »; send refused → said once; USB file then read: {vm.AttemptTitle}.");
            vm.Cancel();
            w.Close();
        }

        /// <summary>No error number, no English technical word, no stack trace.</summary>
        private static void AssertPlain(string text, string name)
        {
            if (string.IsNullOrEmpty(text)) return;
            Assert.That(text, Does.Not.Match(@"\b(Exception|exception|Socket|socket|timeout|Timeout|null|error|Error|0x[0-9A-Fa-f]+|errno|HRESULT|TCP|UDP|stack)\b"), name + ": " + text);
            Assert.That(text, Does.Not.Match(@"\bat [A-Z]\w+\."), name + ": a stack trace line");
            Assert.That(text, Does.Not.Match(@"\b\d{4,}\b"), name + ": an error number");
        }

        private static IEnumerable<Button> Buttons(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                if (c is Button b) yield return b;
                foreach (Button x in Buttons(c)) yield return x;
            }
        }

        private static (HttpListener L, string Url) Listen(Action<HttpListenerContext> handle)
        {
            for (int i = 0; i < 20; i++)
            {
                int port = new Random().Next(30000, 60000);
                var l = new HttpListener();
                l.Prefixes.Add("http://127.0.0.1:" + port + "/");
                try { l.Start(); }
                catch (HttpListenerException) { continue; }
                Task.Run(async () =>
                {
                    while (l.IsListening)
                    {
                        HttpListenerContext c;
                        try { c = await l.GetContextAsync(); } catch { return; }
                        _ = Task.Run(() => handle(c));
                    }
                });
                return (l, "http://127.0.0.1:" + port + "/device-report");
            }
            throw new InvalidOperationException("no free port");
        }

        // ------------------------------------------------------------------ rendering

        private Window Open(TimeClockViewModel vm, AppServices s)
        {
            var w = new TimeClockWindow { DataContext = vm, Height = 980 };
            w.FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            return w;
        }

        private void Shot(TimeClockViewModel vm, string name, AppServices s)
        {
            Window w = Open(vm, s);
            Shot(w, name);
            w.DataContext = null; // a snapshot window: closing it must not cancel the view model's device calls
            w.Close();
        }

        private void Shot(Window w, string name)
        {
            Pump(); w.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_img, name + ".png"), FileMode.Create)) enc.Save(fs);
            Log("image " + name + ".png");
        }

        private static void WaitFor(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.ElapsedMilliseconds > ms) Assert.Fail("timed out");
                Pump();
                Thread.Sleep(20);
            }
        }

        private static void EnsureApp()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        }

        private static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }
        }

        private static string FindRepoRoot()
        {
            var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "OptiPaie.sln"))) d = d.Parent;
            return d?.FullName ?? throw new InvalidOperationException("repo root");
        }
    }
}
