using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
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
using OptiPaie.Desktop.ViewModels.Attendance;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.TimeClock;
using OptiPaie.Tests;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.70.0 — the one big button of the device window, through the REAL window, on a TEMPORARY database (never the
    /// live folder) and the ZKTeco SIMULATOR (never a real device): connected line with its numbers, the pull in
    /// progress, the result table, the unknown numbers with one choice each, then « Mettre dans la présence ».
    /// Images go to PROOF_IMG (default: a temp folder).
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release170Proof
    {
        private static readonly string[][] Staff =
        {
            new[] { "BENALI", "Karim" }, new[] { "HAMIDI", "Samira" }, new[] { "MEZIANE", "Nabil" }, new[] { "BOUDIAF", "Yacine" },
            new[] { "CHERIF", "Amina" }, new[] { "KACI", "Mourad" }, new[] { "SAIDI", "Lynda" }, new[] { "TOUATI", "Riad" },
            new[] { "ZERROUKI", "Nadia" }, new[] { "LARBI", "Sofiane" }
        };

        private string _img;

        [Test]
        public void TheBigButton_ShowsTheCompanysAttendance()
        {
            EnsureApp();
            _img = Environment.GetEnvironmentVariable("PROOF_IMG") ?? Path.Combine(Path.GetTempPath(), "optipaie-170-img");
            Directory.CreateDirectory(_img);
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-170-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");

            AppServices s = CompositionRoot.Build(config);
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage("fr");
            long cid = s.Companies.Create(new Company { NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس", Nif = "000000000000170" }).Value;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

            var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
            using (IUnitOfWork uow = uowf.Create())
            {
                uow.BeginTransaction();
                foreach (string[] n in Staff.Concat(new[] { new[] { "LIMAM", "Ines" } }))  // LIMAM is in the device only as « LI »
                    uow.Employees.Insert(new Employee
                    {
                        CompanyId = cid, LastNameFr = n[0], FirstNameFr = n[1], Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true
                    });
                uow.Commit();
            }

            var svc = new TimeClockService(uowf, null, null, AccessContext.Unrestricted)
            {
                SearchOnlyKnown = true, AnswerTimeoutMs = 9000, VariantBudgetMs = 20000, HardLimitReadMs = 40000, HardLimitProbeMs = 15000,
                ReportStore = new DeviceReportStore(Path.Combine(dir, "device-reports")) // never the real reports folder
            };
            s.TimeClock = svc;

            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = "A8N5201660229", PunchCapacity = 500, ClockOffset = TimeSpan.FromDays(3) })
            {
                for (int i = 0; i < Staff.Length; i++) sim.AddUser((i + 1).ToString(CultureInfo.InvariantCulture), Staff[i][0] + " " + Staff[i][1].ToUpperInvariant());
                sim.AddUser("11", "LI");
                sim.AddUser("12", "");
                for (DateTime d = new DateTime(2026, 12, 1); d <= new DateTime(2026, 12, 28); d = d.AddDays(1))
                {
                    if (d.DayOfWeek == DayOfWeek.Friday || d.DayOfWeek == DayOfWeek.Saturday) continue;
                    for (int i = 0; i < 12; i++)
                    {
                        string n = (i + 1).ToString(CultureInfo.InvariantCulture);
                        if (i == 4 && d.Day == 9) continue;                                  // absent one day
                        DateTime inT = d.AddHours(7).AddMinutes(48 + (i * 3) % 11);
                        if (i == 2 && (d.Day == 7 || d.Day == 14)) inT = d.AddHours(8).AddMinutes(40);   // late twice
                        sim.AddPunch(n, inT);
                        if (i == 5 && d.Day == 10) continue;                                  // forgot to punch out
                        sim.AddPunch(n, d.AddHours(17).AddMinutes(2 + (i * 7) % 13 + (i == 7 && d.Day == 15 ? 120 : 0)));
                    }
                }

                // 1. Link: the window reads at once and shows what it holds.
                var vm = new TimeClockViewModel(s, svc, cid) { TypedAddress = "127.0.0.1", TypedPort = sim.Port.ToString(CultureInfo.InvariantCulture) };
                vm.ShowAddressCommand.Execute(null);
                vm.ProbeCommand.Execute(null);
                WaitFor(() => !vm.Busy && vm.Found.Count == 1, 30000);
                vm.LinkCommand.Execute(vm.Found[0]);
                WaitFor(() => !vm.Busy && vm.HasResult, 40000);
                TestContext.WriteLine(vm.DeviceText);
                TestContext.WriteLine(vm.ResultText);
                TestContext.WriteLine(vm.UnknownText);
                Shot(vm, "01-connected-fr", s);

                // 2. The big button, on a slow device: the window counts the seconds, it never freezes.
                sim.Misbehave = ZkSimulator.Misbehaviour.LateReply;
                sim.LateBy = TimeSpan.FromSeconds(4);
                Window live = Open(vm, s);
                vm.PullCommand.Execute(null);
                WaitFor(() => vm.Pulling && vm.PullText.Contains("2 s"), 20000);
                Shot(live, "02-pull-in-progress-fr");
                WaitFor(() => !vm.Pulling, 60000);
                Shot(live, "03-result-fr");
                live.DataContext = null; live.Close();
                sim.Misbehave = ZkSimulator.Misbehaviour.None;
                vm.Cancel();

                // 3. In Arabic, the same, then the unknown number tied in one click, then into the attendance.
                s.Localization.SetLanguage("ar");
                var ar = new TimeClockViewModel(s, svc, cid);
                ar.PullCommand.Execute(null);
                WaitFor(() => !ar.Pulling && ar.HasResult && ar.Preview != null, 60000);
                Assert.That(ar.UnknownItems.Count, Is.EqualTo(2), ar.UnknownText);
                Shot(ar, "04-result-and-unknown-ar", s);

                MatchItem li = ar.UnknownItems.Single(m => m.Number == "11");
                li.Chosen = li.Choices.First(c => c.Name.StartsWith("LIMAM", StringComparison.Ordinal));
                ar.LinkUnknownCommand.Execute(li);
                WaitFor(() => ar.UnknownItems.Count == 1, 10000);
                Shot(ar, "05-number-tied-ar", s);

                // « Mettre dans la présence » asks a yes/no first; the harness answers by saving the same preview itself.
                int before = AttendanceDays(uowf, cid);
                int toWrite = ar.Preview.ToWrite;
                var readings = ar.Readings.Select(r => r.Reading).ToList();
                Assert.That(svc.Commit(ar.Preview, readings).IsSuccess, Is.True);
                typeof(TimeClockViewModel).GetMethod("ShowResult", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(ar, null);
                TestContext.WriteLine("attendance days " + before + " -> " + AttendanceDays(uowf, cid) + " (to write " + toWrite + ")");
                Shot(ar, "06-in-attendance-ar", s);

                // Pull twice more: nothing new.
                for (int i = 0; i < 2; i++)
                {
                    ClockHistory was = ar.History;
                    ar.PullCommand.Execute(null);
                    // 1.70.0 (2026-12-30): the result is now built after the pull, off the screen's thread; was:
                    // WaitFor(() => !ar.Pulling && ar.HasResult, 60000);
                    WaitFor(() => !ar.Pulling && ar.HasResult && !ReferenceEquals(ar.History, was) && ar.Preview != null, 60000);
                }
                int punches;
                using (IUnitOfWork uow = uowf.Create()) punches = uow.TimeClock.CountPunches(cid);
                TestContext.WriteLine("after three pulls: punches kept " + punches + " (device holds " + sim.Punches.Count + "), attendance days " + AttendanceDays(uowf, cid) + ", to write " + ar.Preview.ToWrite);
                Assert.That(punches, Is.EqualTo(sim.Punches.Count));
                Assert.That(ar.Preview.ToWrite, Is.Zero);
                ar.Cancel();
            }
            s.Localization.SetLanguage("fr");
        }

        /// <summary>
        /// 1.70.0 — urgent brief of 2026-12-30. Her reality at once: a K40 on the wall since August with about 20 000 punches,
        /// short names (« LI ») that match nobody, the clock 3 days ahead. The window opens on everything it holds; an empty
        /// period explains itself with its button; the clock is corrected in one click; three pulls keep each punch once;
        /// the diagnostic file holds no name.
        /// </summary>
        [Test]
        public void HerDevice_TheWindowShowsEverything_NeverAnEmptyScreen()
        {
            EnsureApp();
            _img = Environment.GetEnvironmentVariable("PROOF_IMG") ?? Path.Combine(Path.GetTempPath(), "optipaie-170-img");
            Directory.CreateDirectory(_img);
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-170b-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");
            AppServices s = CompositionRoot.Build(config);
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage("fr");
            long cid = s.Companies.Create(new Company { NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس", Nif = "000000000000171" }).Value;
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
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true,
                        Nss = "0001" + n[0].Length.ToString("00000000", CultureInfo.InvariantCulture)
                    });
                uow.Commit();
            }
            var svc = new TimeClockService(uowf, null, null, AccessContext.Unrestricted)
            {
                SearchOnlyKnown = true, AnswerTimeoutMs = 9000, VariantBudgetMs = 20000, HardLimitReadMs = 60000, HardLimitProbeMs = 15000,
                ReportStore = new DeviceReportStore(Path.Combine(dir, "device-reports"))
            };
            s.TimeClock = svc;

            string[] shortNames = { "LI", "LA", "BE", "AM", "DJ", "KA", "SA", "NO", "RI", "YA", "MO", "HA", "ZE", "TO", "CH", "" };
            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = "A8N5201660229", PunchCapacity = 80000, ClockOffset = TimeSpan.FromDays(3) })
            {
                for (int u = 0; u < shortNames.Length; u++) sim.AddUser((11 + u).ToString(CultureInfo.InvariantCulture), shortNames[u]);
                for (DateTime d = new DateTime(2026, 8, 3); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
                {
                    if (d.DayOfWeek == DayOfWeek.Friday) continue;
                    for (int u = 0; u < shortNames.Length; u++)
                        for (int k = 0; k < 10; k++)
                            sim.AddPunch((11 + u).ToString(CultureInfo.InvariantCulture), d.AddHours(7).AddMinutes(u + k * 61));
                }
                int held = sim.Punches.Count;

                // 1. Linked: read at once, the whole history in the table, dates of the oldest and newest punch on top.
                var vm = new TimeClockViewModel(s, svc, cid) { TypedAddress = "127.0.0.1", TypedPort = sim.Port.ToString(CultureInfo.InvariantCulture), DiagnosticFolder = Path.Combine(dir, "diag") };
                vm.ShowAddressCommand.Execute(null);
                vm.ProbeCommand.Execute(null);
                WaitFor(() => !vm.Busy && vm.Found.Count == 1, 30000);
                vm.LinkCommand.Execute(vm.Found[0]);
                WaitFor(() => !vm.Busy && vm.HasResult && vm.History != null && vm.History.HeldPunches == held, 90000);
                TestContext.WriteLine(vm.DeviceText); TestContext.WriteLine(vm.ResultText); TestContext.WriteLine(vm.ClockText);
                Assert.That(vm.DeviceText, Does.Contain("03/08/2026").And.Contain("29/12/2026"), "oldest and newest punch on the connected line");
                Assert.That(vm.History.PeriodPunches, Is.EqualTo(held), "the default period is everything the device holds");
                Assert.That(vm.ResultRows.Count, Is.EqualTo(vm.History.Rows.Count));
                Assert.That(vm.ResultRows.Count(r => r.IsUnknown), Is.EqualTo(vm.ResultRows.Count), "short names match nobody: shown, marked");
                Assert.That(vm.HasEmpty, Is.False);
                Assert.That(vm.HasClock && vm.CanShift, Is.True, "the clock 3 days ahead is said, with its button");
                Shot(vm, "21-connected-full-history-fr", s);

                // 2. A period that holds nothing: never an empty screen — the numbers and the button that shows everything.
                ClockHistory before = vm.History;
                vm.ViewFrom = new DateTime(2026, 1, 1);
                vm.ViewTo = new DateTime(2026, 1, 31);
                WaitFor(() => !ReferenceEquals(vm.History, before) && vm.History.From == new DateTime(2026, 1, 1) && vm.History.To == new DateTime(2026, 1, 31), 30000);
                TestContext.WriteLine(vm.EmptyText);
                Assert.That(vm.ResultRows, Is.Empty);
                Assert.That(vm.HasEmpty && vm.CanShowAll, Is.True);
                Assert.That(vm.EmptyText, Does.Contain(held.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"))).And.Contain("03/08/2026").And.Contain("Appuyez ici pour tout afficher"));
                Shot(vm, "22-empty-period-explained-fr", s);
                before = vm.History;
                vm.ShowAllCommand.Execute(null);
                WaitFor(() => !ReferenceEquals(vm.History, before) && vm.History.PeriodPunches == held, 30000);
                Assert.That(vm.HasEmpty, Is.False);

                // 3. The clock corrected in one click (the punches themselves stay as read).
                before = vm.History;
                vm.ShiftCommand.Execute(null);
                WaitFor(() => !ReferenceEquals(vm.History, before) && vm.History.Shifts.Count == 1, 30000);
                Assert.That(vm.History.Oldest.Value.Date, Is.EqualTo(new DateTime(2026, 7, 31)), "3 days earlier");
                Shot(vm, "23-clock-corrected-fr", s);

                // 4. Pulled three times in all: each punch kept once.
                for (int i = 0; i < 2; i++)
                {
                    before = vm.History;
                    vm.PullCommand.Execute(null);
                    WaitFor(() => !vm.Pulling && !ReferenceEquals(vm.History, before), 90000);
                }
                int kept;
                using (IUnitOfWork uow = uowf.Create()) kept = uow.TimeClock.CountPunches(cid);
                TestContext.WriteLine("after three pulls: punches kept " + kept + " (device holds " + held + ")");
                Assert.That(kept, Is.EqualTo(held));

                // 5. The diagnostic: one small file, no name, no identity number.
                vm.DiagnosticCommand.Execute(null);
                WaitFor(() => vm.LastDiagnosticPath != null && vm.HasDiag, 30000);
                string diag = File.ReadAllText(vm.LastDiagnosticPath);
                TestContext.WriteLine(diag);
                foreach (string[] n in Staff) { Assert.That(diag, Does.Not.Contain(n[0])); Assert.That(diag, Does.Not.Contain(n[1])); }
                Assert.That(diag, Does.Not.Contain("0001000"), "no social security number");
                foreach (string n in shortNames.Where(x => x.Length > 0))
                    Assert.That(System.Text.RegularExpressions.Regex.IsMatch(diag, "\\b" + n + "\\b"), Is.False, "no device name either: " + n);
                File.Copy(vm.LastDiagnosticPath, Path.Combine(_img, "24-diagnostic-report.txt"), true);
                Shot(vm, "24-diagnostic-saved-fr", s);
                vm.Cancel();

                // 6. The same window in Arabic, opened on a linked device: it reads at once, before anything is pressed.
                s.Localization.SetLanguage("ar");
                var ar = new TimeClockViewModel(s, svc, cid);
                ar.Start();
                WaitFor(() => !ar.Pulling && ar.HasResult && ar.History != null && ar.History.PeriodPunches == held, 90000);
                Shot(ar, "25-connected-full-history-ar", s);
                ar.Cancel();
            }
            s.Localization.SetLanguage("fr");
        }

        private static int AttendanceDays(IUnitOfWorkFactory f, long cid)
        {
            using (IUnitOfWork uow = f.Create()) return uow.Attendance.GetByCompanyRange(cid, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)).Count(r => !r.IsDeleted);
        }

        private Window Open(TimeClockViewModel vm, AppServices s, double height = 1180)
        {
            var w = new TimeClockWindow { DataContext = vm, Height = height };
            w.FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            return w;
        }

        private void Shot(TimeClockViewModel vm, string name, AppServices s, double height = 1180)
        {
            Window w = Open(vm, s, height);
            Shot(w, name);
            w.DataContext = null;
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
            TestContext.WriteLine("image " + name + ".png");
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
    }
}
