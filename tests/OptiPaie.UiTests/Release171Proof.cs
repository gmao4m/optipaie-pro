using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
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
    /// 1.71.0 — the screens a customer with one K40 at the entrance sees, on a TEMPORARY database (never the live
    /// folder) with the ZKTeco simulator: the attendance screen's status line (P2), the device window on first open,
    /// « Réglages du pointage », « Ajouter une pointeuse » in three steps (P9), December after the fix, and the December
    /// payroll from the imported days (P10). Pictures go to PROOF_IMG.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release171Proof
    {
        private static readonly string[] Names = { "BENALI KARIM", "HAMIDI SAMIRA", "MEZIANE NABIL", "LARBI AMINA", "DJABRI YACINE", "AMRANI SOUAD", "BELKACEM RIAD", "TOUATI NADIA", "SAIDI FARID", "KHELIFI LINDA", "BOUZID OMAR", "REZKI MERIEM" };

        [Test]
        public void Screens()
        {
            EnsureApp();
            string img = Environment.GetEnvironmentVariable("PROOF_IMG") ?? Path.Combine(Path.GetTempPath(), "optipaie-171-img");
            Directory.CreateDirectory(img);
            var log = new List<string>();
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-171proof-" + Guid.NewGuid().ToString("N"));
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
            var emp = new List<long>();
            foreach (string n in Names)
            {
                var e = new Employee
                {
                    CompanyId = cid, LastNameFr = n.Split(' ')[0], FirstNameFr = n.Split(' ')[1], Poste = "Agent", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true
                };
                long id = s.Employees.Create(e).Value;
                emp.Add(id);
                try { s.Contracts.Activate(s.Contracts.CreateDraftFromEmployee(id).Value); } catch { }
            }
            var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
            var svc = new TimeClockService(uowf, null, s.Attendance, AccessContext.Unrestricted)
            {
                SearchOnlyKnown = true, AnswerTimeoutMs = 9000, VariantBudgetMs = 20000, HardLimitReadMs = 60000, HardLimitProbeMs = 15000,
                Today = () => new DateTime(2026, 12, 30),
                ReportStore = new DeviceReportStore(Path.Combine(dir, "device-reports"))
            };
            s.TimeClock = svc;

            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = "A8N5201660229" })
            using (var sim2 = new ZkSimulator { Model = "MB20", Serial = "CQZ7232460001" })
            {
                // Her shape: one punch a day at the entrance, a company that starts at 08:30 and works Saturday to
                // Wednesday, 3 real absences, and the device's punches from December 2020.
                for (int k = 0; k < Names.Length; k++) sim.AddUser((11 + k).ToString(CultureInfo.InvariantCulture), Names[k]);
                var absences = new HashSet<(int, int)> { (3, 8), (7, 15), (9, 22) };
                int i = 0;
                for (DateTime d = new DateTime(2026, 12, 1); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
                {
                    if (d.DayOfWeek == DayOfWeek.Thursday || d.DayOfWeek == DayOfWeek.Friday) continue;
                    for (int k = 0; k < Names.Length; k++)
                        if (!absences.Contains((k, d.Day)))
                            sim.AddPunch((11 + k).ToString(CultureInfo.InvariantCulture), d + new TimeSpan(8, 12, 0).Add(TimeSpan.FromMinutes((k * 7 + i * 13) % 40)));
                    i++;
                }
                for (DateTime d = new DateTime(2020, 12, 3); d <= new DateTime(2020, 12, 31); d = d.AddDays(1))
                    for (int k = 0; k < Names.Length; k++) sim.AddPunch((11 + k).ToString(CultureInfo.InvariantCulture), d.AddHours(8));
                sim2.AddUser("1", "BENALI KARIM");

                // 1. NO device yet: the attendance screen says « Lier une pointeuse » (and only then).
                var matrix0 = new AttendanceMatrixViewModel(s);
                matrix0.OnActivated();
                matrix0.RefreshTimeClockLine();
                log.Add("P2 no device: « " + matrix0.TimeClockLabel + " »");
                Assert.That(matrix0.TimeClockLabel, Is.EqualTo("Lier une pointeuse"));

                // 2. « Ajouter une pointeuse » in three steps (P9) — her K40.
                var add = new AddDeviceViewModel(s, svc, cid) { Address = "127.0.0.1:" + sim.Port };
                var aw = new AddDeviceWindow { DataContext = add };
                Show(aw);
                Snap(aw, Path.Combine(img, "p9-step1.png")); log.Add("P9 step 1: " + add.StepLine);
                add.TryCommand.Execute(null);
                WaitFor(() => !add.Busy && add.Step == 2, 30000);
                Snap(aw, Path.Combine(img, "p9-step2.png")); log.Add("P9 step 2: " + add.StepLine + " — " + add.Found[0].Model + " · " + add.Found[0].Identity);
                add.ChooseCommand.Execute(add.Found[0]);
                Assert.That(add.Step, Is.EqualTo(3));
                Snap(aw, Path.Combine(img, "p9-step3.png")); log.Add("P9 step 3: " + add.DoneText);
                aw.Close(); add.Cancel();
                Assert.That(svc.GetDevices(cid).Count(d => !d.IsDeleted), Is.EqualTo(1));

                // 3. The automatic sync (what the program does by itself at opening and every 15 minutes).
                ClockSyncState st = svc.SyncNow(cid, CancellationToken.None);
                log.Add("sync 1: " + st.NewPunches + " new punches, problem " + (st.Problem ?? "none"));
                int unknown = 0;
                // the names on the device match the staff: link them (as « Relier » does)
                var reading = svc.ReadDevice(svc.GetDevices(cid).First());
                for (int k = 0; k < Names.Length; k++)
                {
                    ClockUser u = reading.Users.First(x => x.Number == (11 + k).ToString(CultureInfo.InvariantCulture));
                    if (svc.Confirm(cid, reading.SourceKey, u, emp[k]).IsFailure) unknown++;
                }
                ClockSyncState st2 = svc.SyncNow(cid, CancellationToken.None), st3 = svc.SyncNow(cid, CancellationToken.None);
                log.Add("P4 sync 2: " + st2.NewPunches + " new, sync 3: " + st3.NewPunches + " new (nothing changes)");

                // 4. « Réglages du pointage » as she first sees it (start never confirmed: the proposal from the punches).
                var set = new PointageSettingsViewModel(s, svc, cid);
                var sw = new PointageSettingsWindow { DataContext = set, Height = 1500 };
                Show(sw);
                Snap(sw, Path.Combine(img, "reglages-du-pointage-first.png"));
                log.Add("Réglages: " + set.NotConfirmedText.Replace(Environment.NewLine, " "));
                set.UseSuggestionCommand.Execute(null);
                set.Tolerance = "15";
                set.SaveCommand.Execute(null);
                log.Add("Réglages saved: " + set.Status + " · start " + set.Start + " · tolerance " + set.Tolerance);
                Snap(sw, Path.Combine(img, "reglages-du-pointage-saved.png"));
                sw.Close();

                // 5. The device window on first open: one button in front.
                var vm = new TimeClockViewModel(s, svc, cid);
                var w = new TimeClockWindow { DataContext = vm, Height = 900 };
                Show(w);
                vm.Start();
                WaitFor(() => !vm.Pulling && vm.HasResult, 90000);
                Pump(); w.UpdateLayout(); Pump();
                List<Button> visible = Release171Buttons.Descendants(w).OfType<Button>().Where(b => b.IsVisible).ToList();
                log.Add("P1 buttons visible on first open: " + visible.Count + " — " + string.Join(" | ", visible.Select(b => (b.Content as string ?? b.Content?.ToString() ?? "").Replace("\n", " "))));
                Snap(w, Path.Combine(img, "device-window-first-open.png"));
                // Put December into the attendance (the big button's result, then « Mettre dans la présence »).
                w.Close(); vm.Cancel();
                ClockImportPreview p = svc.Preview(cid, Enumerable.Empty<ClockReading>(), new DateTime(2026, 12, 1), new DateTime(2026, 12, 29));
                var outc = svc.Commit(p, Enumerable.Empty<ClockReading>());
                log.Add("December into the attendance: " + (outc.IsSuccess ? outc.Value.DaysWritten + " days" : outc.Error) + " · missing exit " + p.Days.Count(d => d.Result != null && d.Result.Finding == DayFinding.MissingPunch));

                // 6. The attendance screen: the honest line (P2), December after the fix (P5).
                var matrix = new AttendanceMatrixViewModel(s);
                matrix.OnActivated();
                matrix.RefreshTimeClockLine();
                SetMonth(matrix, 2026, 12);
                log.Add("P2 linked: « " + matrix.TimeClockLabel + " » — " + matrix.TimeClockDetail);
                Assert.That(matrix.TimeClockLabel, Does.StartWith("Pointeuse K40/ID connectée"));
                var view = new AttendanceMatrixView { DataContext = matrix };
                var host = Host(view, 1500);
                string[] texts = Release171Buttons.Descendants(host).Select(Text).Where(t => !string.IsNullOrEmpty(t)).ToArray();
                int lier = texts.Count(t => t.Contains("Lier une pointeuse"));
                log.Add("P2 « Lier une pointeuse » visible on the attendance screen with a device linked: " + lier);
                Assert.That(lier, Is.EqualTo(0));
                SnapHost(host, Path.Combine(img, "attendance-status-line.png"));
                log.Add("P5 December after the fix (matrix): présence " + matrix.KpiAttendance + " · absence " + matrix.KpiAbsence + " · retard " + matrix.KpiLate + " · jours ouvrés " + matrix.KpiWorkingDays);

                // 7. P10 — the December payroll from the imported days: every payslip balances to 0,00.
                var run = s.Batch.Run(cid, 2026, 12, null, false);
                decimal worst = 0m; int slips = 0;
                using (IUnitOfWork uow = uowf.Create())
                    foreach (Payslip ps in uow.Payslips.GetByRun(run.RunId))
                    {
                        Payslip full = uow.Payslips.GetById(ps.Id);
                        var lines = uow.PayrollDetails.GetByPayslip(ps.Id).ToList();
                        decimal gains = lines.Where(x => x.ElementType == ElementType.Gain).Sum(x => x.Amount);
                        decimal ded = lines.Where(x => x.ElementType == ElementType.Deduction).Sum(x => x.Amount);
                        // The payslip's own arithmetic: every line, then CNAS and IRG, give the net to the centime.
                        decimal bal = gains - ded - full.CnasEmployee - full.Irg - full.NetSalaire;
                        if (slips == 0) log.Add("P10 first payslip: gains " + gains + " · deductions " + ded + " · CNAS " + full.CnasEmployee + " · IRG " + full.Irg + " · net " + full.NetSalaire + " · days " + full.WorkedDays);
                        worst = Math.Max(worst, Math.Abs(bal)); slips++;
                    }
                log.Add("P10 December payroll: " + run.Succeeded + " payslips, " + run.Failed + " failed, largest gap between the lines and the net " + worst.ToString("N2", CultureInfo.GetCultureInfo("fr-FR")) + " DA over " + slips + " payslips");
            }
            File.WriteAllLines(Path.Combine(img, "proof-171.txt"), log);
            foreach (string l in log) TestContext.WriteLine(l);
            try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); } catch { }
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }

        private static void SetMonth(AttendanceMatrixViewModel m, int y, int mo)
        {
            m.SelectedYear = y; m.SelectedMonth = mo;
            for (int i = 0; i < 50; i++) { Pump(); Thread.Sleep(20); }
        }

        private static string Text(DependencyObject d) => d is TextBlock tb ? tb.Text : d is ContentControl cc ? cc.Content as string : null;

        private static Border Host(FrameworkElement view, double width)
        {
            var host = new Border { Background = (Brush)Application.Current.Resources["Canvas"], Width = width, Child = view };
            for (int k = 0; k < 2; k++)
            {
                host.Measure(new Size(width, double.PositiveInfinity));
                double h = Math.Max(700, Math.Min(2200, host.DesiredSize.Height));
                host.Arrange(new Rect(0, 0, width, h)); host.UpdateLayout(); Pump();
            }
            return host;
        }

        private static void SnapHost(Border host, string file)
        {
            var rtb = new RenderTargetBitmap((int)host.ActualWidth, (int)Math.Max(700, host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            Save(rtb, file);
        }

        private static void Show(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
            w.Show(); Pump(); w.UpdateLayout(); Pump();
        }

        private static void Snap(Window w, string file)
        {
            Pump(); w.UpdateLayout(); Pump();
            var content = (FrameworkElement)w.Content;
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth), (int)Math.Ceiling(content.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle((Brush)Application.Current.Resources["Canvas"], null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
                dc.DrawRectangle(new VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight));
            }
            rtb.Render(dv);
            Save(rtb, file);
        }

        private static void Save(BitmapSource b, string file)
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b));
            using (var fs = new FileStream(file, FileMode.Create)) enc.Save(fs);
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
