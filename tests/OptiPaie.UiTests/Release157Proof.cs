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
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.ViewModels.Attendance;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.TimeClock;
using OptiPaie.Tests;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.57.0 « Lier une pointeuse » — the proof on a TEMPORARY database the harness creates itself (never the live
    /// folder) and the ZKTeco SIMULATOR (never a real device):
    ///   * the real window, FR and AR, at each step (devices found / nothing found, matching, week, dry run, preview);
    ///   * a full month (30 employees, late, missing punch, double punch, night shift, clock an hour off, a typed day,
    ///     an approved leave) → saved into the same attendance records → payslips → attendance report → dashboard;
    ///   * the attendance screen with its one new button;
    ///   * a customer who never presses the button: no table filled, no socket opened by this process.
    /// Output: docs/release-1.57.0/img/*.png and docs/release-1.57.0/proof-log.txt.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release157Proof
    {
        private static readonly DateTime MonthStart = new DateTime(2026, 11, 1), MonthEnd = new DateTime(2026, 11, 30);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private static readonly string[][] Staff =
        {
            new[] { "BENALI", "Mohamed" }, new[] { "BENALI", "Mourad" }, new[] { "HAMIDI", "Karim" }, new[] { "BOUDIAF", "Yacine" },
            new[] { "MEZIANE", "Sofiane" }, new[] { "KHELIFI", "Nadia" }, new[] { "SAIDI", "Rachid" }, new[] { "BELKACEM", "Amina" },
            new[] { "TOUATI", "Samir" }, new[] { "OULD ALI", "Fatima" }, new[] { "CHERIF", "Walid" }, new[] { "BOUZID", "Lamia" },
            new[] { "DJEBBAR", "Hocine" }, new[] { "LARBI", "Nassima" }, new[] { "MANSOURI", "Bilal" }, new[] { "REZKI", "Souad" },
            new[] { "GUERFI", "Adel" }, new[] { "AMRANI", "Leila" }, new[] { "HADDAD", "Omar" }, new[] { "BRAHIMI", "Imane" },
            new[] { "ZERROUKI", "Farid" }, new[] { "MEBARKI", "Sarah" }, new[] { "TALEB", "Nabil" }, new[] { "AISSAOUI", "Meriem" },
            new[] { "BOUAZZA", "Djamel" }, new[] { "KACI", "Yasmine" }, new[] { "FERHAT", "Mehdi" }, new[] { "SLIMANI", "Rym" },
            new[] { "BENSALEM", "Tarek" }, new[] { "NAIT", "Kenza" }
        };

        private readonly List<string> _log = new List<string>();
        private string _root, _img;

        private void Log(string s) { _log.Add(s); TestContext.WriteLine(s); }

        [Test]
        public void TheFingerprintDevice_FromTheButton_ToThePayslip()
        {
            EnsureApp();
            _root = FindRepoRoot();
            _img = Path.Combine(_root, "docs", "release-1.57.0", "img");
            Directory.CreateDirectory(_img);

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-157-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Log("Temporary database: " + config.DatabaseFilePath);
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");
            try
            {
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL Pointeuse Démo", NameAr = "شركة تجريبية", Nif = "000000000000157" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

                var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
                var emp = new List<long>();
                using (IUnitOfWork uow = uowf.Create())
                {
                    uow.BeginTransaction();
                    foreach (string[] n in Staff)
                        emp.Add(uow.Employees.Insert(new Employee
                        {
                            CompanyId = cid, LastNameFr = n[0], FirstNameFr = n[1], Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                            PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 45000m, IsActive = true
                        }));
                    uow.Commit();
                }
                Log("30 employees created.");

                // A day typed by a person (Hamidi, the 10th) and an approved leave (Belkacem, 9-10) BEFORE the import.
                using (IUnitOfWork uow = uowf.Create())
                {
                    uow.Attendance.Upsert(new AttendanceRecord { EmployeeId = emp[2], WorkDate = new DateTime(2026, 11, 10), Status = AttendanceStatus.Present, CheckIn = "08:00", CheckOut = "16:00", WorkedHours = 8m, Notes = "saisi à la main" });
                    uow.Holidays.Insert(new Holiday { CompanyId = null, HolidayDate = MonthStart, NameAr = "عيد الثورة" });
                    foreach (int day in new[] { 9, 10 })
                        uow.Attendance.Upsert(new AttendanceRecord { EmployeeId = emp[7], WorkDate = new DateTime(2026, 11, day), Status = AttendanceStatus.Leave, Notes = "[Congé] Annuel" });
                }

                var svc = (TimeClockService)s.TimeClock;
                svc.SearchOnlyKnown = true; // the harness never sweeps the real office network

                using (ZkSimulator sim = Month(emp.Count))
                {
                    sim.ClockOffset = TimeSpan.FromHours(1); // the device clock is an hour off
                    // 1) nothing found: the three causes
                    foreach (string lang in new[] { "fr", "ar" })
                    {
                        s.Localization.SetLanguage(lang);
                        var vm0 = new TimeClockViewModel(s, s.TimeClock, cid);
                        vm0.SearchCommand.Execute(null);
                        WaitFor(() => !vm0.Busy && vm0.NothingFound, 20000);
                        Shot(vm0, "01-nothing-found-" + lang, s);
                    }

                    // 2) the device answers at its address (the simulator) → linked once → read
                    s.Localization.SetLanguage("fr");
                    var vm = new TimeClockViewModel(s, s.TimeClock, cid) { TypedAddress = "127.0.0.1", TypedPort = sim.Port.ToString(Inv) };
                    vm.ShowAddressCommand.Execute(null);
                    vm.ProbeCommand.Execute(null);
                    WaitFor(() => !vm.Busy && vm.Found.Count == 1, 20000);
                    Shot(vm, "02-found-fr", s);
                    vm.LinkCommand.Execute(vm.Found[0]);
                    WaitFor(() => !vm.Busy && vm.Readings.Count == 1, 30000);
                    Assert.That(vm.Readings[0].Ok, Is.True, vm.Readings[0].Text);
                    Assert.That(sim.ActiveSessions, Is.EqualTo(0), "connected for a second and let go");
                    Log("Linked + read: " + vm.Readings[0].Text + " | device row: " + vm.Devices[0].LastResult + " | clock: " + vm.Devices[0].ClockText);
                    Assert.That(vm.Devices[0].ClockWrong, Is.True, "the hour-off clock is noticed");
                    Shot(vm, "03-linked-read-fr", s);

                    // 3) matching
                    vm.Step = 1;
                    Log("Matching: " + vm.MatchSummary);
                    foreach (MatchItem m in vm.ProposedMatches.Concat(vm.ChoiceMatches))
                        Log("  " + m.DeviceName + " (" + m.Number + ") → " + m.EmployeeName + " · " + m.Reason + " · " + m.Candidates);
                    Assert.That(vm.AutoMatches.Count, Is.EqualTo(28), "28 exact names link by themselves");
                    Assert.That(vm.AutoMatches.All(a => a.Row.Verdict.EmployeeId.HasValue && Staff[emp.IndexOf(a.Row.Verdict.EmployeeId.Value)][0] + " " + Staff[emp.IndexOf(a.Row.Verdict.EmployeeId.Value)][1] == Title(a.DeviceName)),
                        Is.True, "every automatic link is the right person");
                    Shot(vm, "04-matching-fr", s);

                    // « Ce n'est pas lui » on an automatic link: remembered, the line goes to « À choisir », then undone by choosing him again.
                    MatchItem taleb = vm.AutoMatches.First(x => x.DeviceName == "TALEB NABIL");
                    vm.NotHimCommand.Execute(taleb);
                    MatchItem back = vm.ChoiceMatches.Single(x => x.DeviceName == "TALEB NABIL");
                    Log("Not him: TALEB NABIL → « " + back.Reason + " »; auto now " + vm.AutoMatches.Count);
                    Assert.That(vm.AutoMatches.Count, Is.EqualTo(27));
                    back.Chosen = vm.EmployeeList.First(e => e.Id == emp[22]);
                    vm.AssignCommand.Execute(back);
                    Assert.That(vm.AutoMatches.Count, Is.EqualTo(28), "chosen again by the user");

                    // 4) the week
                    vm.Step = 2;
                    vm.Week.PersonToAdd = vm.Week.Employees.First(e => e.Id == emp[4]); // MEZIANE works nights, 22:00 → 06:00
                    vm.AddPersonCommand.Execute(null);
                    vm.SaveWeekCommand.Execute(null);
                    Log("Week saved: " + vm.Status + " | " + vm.Week.AppliesFromText);
                    Shot(vm, "05-week-fr", s);

                    // 5) the dry run of one day, with names, before the first import
                    vm.Step = 3;
                    Assert.That(vm.NeedsDryRun, Is.True);
                    Assert.That(vm.PreviewCommand.CanExecute(null), Is.False, "no import before the dry run");
                    vm.DryRunDate = new DateTime(2026, 11, 4);
                    vm.RunPreview(true);
                    Log("Dry run 04/11: " + vm.PreviewSummary.Replace(Environment.NewLine, " "));
                    Assert.That(AttendanceCount(uowf, cid), Is.EqualTo(3), "the dry run saved nothing");
                    Shot(vm, "06-dry-run-fr", s);

                    // 6) the preview of the month
                    vm.From = MonthStart; vm.To = MonthEnd;
                    vm.RunPreview(false);
                    Log("Preview: " + vm.PreviewSummary);
                    Log("Messages: " + vm.PreviewMessages.Replace(Environment.NewLine, " | "));
                    Shot(vm, "07-preview-fr", s);

                    // The same screens in Arabic.
                    s.Localization.SetLanguage("ar");
                    var ar = new TimeClockViewModel(s, s.TimeClock, cid);
                    ar.ReadAllCommand.Execute(null);
                    WaitFor(() => !ar.Busy && ar.Readings.Count == 1, 30000);
                    Shot(ar, "03-linked-read-ar", s);
                    ar.Step = 1; Shot(ar, "04-matching-ar", s);
                    ar.Step = 2; Shot(ar, "05-week-ar", s);
                    ar.Step = 3; ar.DryRunDate = new DateTime(2026, 11, 4); ar.RunPreview(true); Shot(ar, "06-dry-run-ar", s);
                    ar.From = MonthStart; ar.To = MonthEnd; ar.RunPreview(false); Shot(ar, "07-preview-ar", s);
                    s.Localization.SetLanguage("fr");

                    // 7) save (the service call behind « Enregistrer », without the confirmation box)
                    ClockImportPreview p = vm.Preview;
                    int conflicts = p.Conflicts, settle = p.Days.Count(d => d.Action == DayPlanAction.ToSettle);
                    ImportOutcome o = s.TimeClock.Commit(p, vm.Readings.Select(r => r.Reading)).Value;
                    Log($"Saved: {o.DaysWritten} days written, {o.PunchesRecorded} punches kept, {o.LinksSaved} links, {conflicts} typed-day conflicts kept as typed, {settle} missing punches left as they are.");
                    Assert.That(Rec(uowf, emp[2], 10).CheckIn, Is.EqualTo("08:00"), "the typed day is kept");
                    Assert.That(Rec(uowf, emp[7], 9).Status, Is.EqualTo(AttendanceStatus.Leave), "the leave is not contradicted");

                    // 8) importing again changes nothing
                    ClockReading again = svc.ReadDevice(svc.GetDevices(cid).Single());
                    ClockImportPreview p2 = s.TimeClock.Preview(cid, new[] { again }, MonthStart, MonthEnd);
                    ImportOutcome o2 = s.TimeClock.Commit(p2, new[] { again }).Value;
                    Log($"Second import: {o2.DaysWritten} days, {o2.PunchesRecorded} punches.");
                    Assert.That(o2.DaysWritten + o2.PunchesRecorded, Is.EqualTo(0));
                    Assert.That(sim.Refused, Is.Empty, "law 1: no destructive command ever sent");
                    Log("Device log after both imports: " + sim.Punches.Count + " punches (never cleared); refused commands: 0.");
                }

                // 9) payroll, report, dashboard — through the existing mechanism only
                Company company = s.Companies.Get(cid);
                decimal masse = 0m;
                var slips = new Dictionary<int, long>();
                for (int k = 0; k < emp.Count; k++)
                {
                    PayrollGenerationRequest req = s.Batch.BuildRequest(cid, emp[k], 2026, 11);
                    PayrollResult pr = s.Payroll.Preview(req);
                    Assert.That(pr.IsSuccess, Is.True, Staff[k][0]);
                    Result<long> saved = s.Payroll.Generate(req, true);
                    Assert.That(saved.IsSuccess, Is.True, saved.Error);
                    slips[k] = saved.Value;
                    masse += pr.Totals.SalaireBrut;
                    if (k == 0 || k == 1 || k == 5 || k == 6)
                        Log($"Payslip {Staff[k][0]} {Staff[k][1]}: brut {pr.Totals.SalaireBrut:N2}, net {pr.Totals.NetSalaire:N2}; lines: "
                            + string.Join(" ; ", pr.Lines.Select(l => l.LabelFr + " " + l.Amount.ToString("N2", Inv))));
                }
                AttendanceSummary absent = s.Attendance.GetMonthlySummary(emp[5], 2026, 11);
                Log($"Attendance summary KHELIFI (one day without punch): absent days {absent.AbsentDays}");
                Assert.That(absent.AbsentDays, Is.EqualTo(1m));

                var fiche = new FicheService();
                Payslip slip = s.Archive.GetPayslip(slips[5]);
                Employee khelifi = s.Employees.GetByCompany(cid).First(e => e.Id == emp[5]);
                string fichePdf = Path.Combine(_root, "docs", "release-1.57.0", "fiche-khelifi-nov-2026.pdf");
                fiche.ExportPdf(fiche.FromPayslip(company, khelifi, slip, false, 2026, 11), fichePdf);
                Log("Payslip PDF: " + new FileInfo(fichePdf).Length.ToString("N0", Inv) + " bytes");

                var reports = new AttendanceReportsViewModel(s, 2026, 11);
                string sheetPdf = Path.Combine(_root, "docs", "release-1.57.0", "attendance-sheet-nov-2026.pdf");
                Document.Create(new AttendanceSheetDocument(reports.BuildSheetModel()).Compose).GeneratePdf(sheetPdf);
                Log("Attendance sheet PDF: " + new FileInfo(sheetPdf).Length.ToString("N0", Inv) + " bytes");

                DashboardOverview dash = s.Dashboard.BuildOverview(cid, MonthStart, MonthEnd);
                Log($"Dashboard November: masse salariale {dash.MasseSalariale:N2} (sum of the 30 payslips {masse:N2})");
                Assert.That(dash.MasseSalariale, Is.EqualTo(masse));

                // 10) the attendance screen with its one new button
                foreach (string lang in new[] { "fr", "ar" })
                    ScreenAttendance(s, lang, new DateTime(2026, 11, 4), Path.Combine(_img, "00-attendance-button-" + lang + ".png"));
            }
            finally
            {
                File.WriteAllLines(Path.Combine(_root, "docs", "release-1.57.0", "proof-log.txt"), _log);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        /// <summary>A customer who never presses the button: the app starts, the attendance screen opens, nothing more.</summary>
        [Test]
        public void ACustomerWhoNeverPressesTheButton_OpensNoSocket_AndFillsNoTable()
        {
            EnsureApp();
            string root = FindRepoRoot();
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-157-nouser-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            var log = new List<string>();
            try
            {
                string before = Sockets();
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL Sans Pointeuse", Nif = "000000000000158" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
                var vm = new AttendanceMatrixViewModel(s);
                vm.OnActivated();
                ScreenAttendance(s, "fr", DateTime.Today, Path.Combine(dir, "attendance.png"));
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
                    Assert.That(s.TimeClock.HasImportedBefore(cid), Is.False);
                }
            }
            finally
            {
                foreach (string l in log) TestContext.WriteLine(l);
                File.WriteAllLines(Path.Combine(root, "docs", "release-1.57.0", "non-user-log.txt"), log);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        // ------------------------------------------------------------------ the month on the simulator

        /// <summary>k: 1 late twice · 2 one missing punch (4th) · 3 double punches · 4 night shift · 5 absent once (5th) · 6 works a Friday.
        /// Plus three device names that are not exact: « BENALI M » (two Benali), « BOUDIAF YASSIN », « HADJ AHMED » (new).</summary>
        private static ZkSimulator Month(int count)
        {
            var sim = new ZkSimulator { MaxSessions = 1 };
            for (int k = 0; k < count; k++)
                if (k != 0 && k != 3) sim.AddUser((200 + k).ToString(Inv), (Staff[k][0] + " " + Staff[k][1]).ToUpperInvariant());
            sim.AddUser("200", "BENALI M");
            sim.AddUser("203", "BOUDIAF YASSIN");
            sim.AddUser("299", "HADJ AHMED");
            for (DateTime d = MonthStart; d <= MonthEnd; d = d.AddDays(1))
            {
                bool working = d.DayOfWeek != DayOfWeek.Friday && d.DayOfWeek != DayOfWeek.Saturday && d != MonthStart;
                if (working) { sim.AddPunch("299", d.AddHours(8)); sim.AddPunch("299", d.AddHours(16)); }
                for (int k = 0; k < count; k++)
                {
                    string n = (200 + k).ToString(Inv);
                    if (k == 6 && d == new DateTime(2026, 11, 6)) { sim.AddPunch(n, d.AddHours(9)); sim.AddPunch(n, d.AddHours(13)); continue; }
                    if (!working) continue;
                    if (k == 5 && d.Day == 5) continue;
                    if (k == 4) { sim.AddPunch(n, d.AddHours(21).AddMinutes(55)); sim.AddPunch(n, d.AddDays(1).AddHours(6).AddMinutes(3)); continue; }
                    DateTime arrive = d.AddHours(7).AddMinutes(52 + k % 7);
                    if (k == 1 && (d.Day == 2 || d.Day == 3)) arrive = d.AddHours(8).AddMinutes(30);
                    sim.AddPunch(n, arrive);
                    if (k == 3) sim.AddPunch(n, arrive.AddSeconds(25));
                    if (k == 2 && d.Day == 4) continue;
                    sim.AddPunch(n, d.AddHours(17).AddMinutes(1 + k % 5));
                }
            }
            return sim;
        }

        private static string Title(string upper)
        {
            string[] w = upper.Split(' ');
            return string.Join(" ", w.Take(w.Length - 1)) + " " + CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w.Last().ToLowerInvariant());
        }

        private static int AttendanceCount(UnitOfWorkFactory f, long cid)
        {
            using (IUnitOfWork uow = f.Create()) return uow.Attendance.GetByCompanyRange(cid, MonthStart, MonthEnd).Count(r => !r.IsDeleted);
        }

        private static AttendanceRecord Rec(UnitOfWorkFactory f, long employeeId, int day)
        {
            using (IUnitOfWork uow = f.Create()) return uow.Attendance.GetByEmployeeAndDate(employeeId, new DateTime(2026, 11, day));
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

        // ------------------------------------------------------------------ rendering

        private void Shot(TimeClockViewModel vm, string name, AppServices s)
        {
            var w = new TimeClockWindow { DataContext = vm, Height = 980 };
            w.FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_img, name + ".png"), FileMode.Create)) enc.Save(fs);
            w.DataContext = null; // 1.58.0: closing a real window cancels its device calls; a snapshot window must not
            w.Close();
            Log("image " + name + ".png");
        }

        private static void ScreenAttendance(AppServices s, string lang, DateTime date, string file)
        {
            s.Localization.SetLanguage(lang);
            var vm = new AttendanceMatrixViewModel(s);
            vm.OnActivated();
            vm.Daily.Date = date;
            var view = new AttendanceMatrixView { DataContext = vm };
            const double width = 1400;
            var host = new Border
            {
                Background = (Brush)Application.Current.Resources["Canvas"],
                FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Width = width,
                Child = view
            };
            host.Measure(new Size(width, double.PositiveInfinity));
            double h = Math.Min(900, Math.Max(640, host.DesiredSize.Height));
            host.Arrange(new Rect(0, 0, width, h)); host.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)width, (int)h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(file, FileMode.Create)) enc.Save(fs);
            s.Localization.SetLanguage("fr");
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
