using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using OptiPaie.Desktop.ViewModels.Performance;
using static OptiPaie.UiTests.Study3Timing;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.0: opens the REAL main window on a COPY of a company database, every menu section the way a click
    /// opens it plus the main dialogs, at the size of a 1366 × 768 laptop (the maximised window above a 48 px
    /// taskbar), and reads what is on the screen:
    ///   - the left menu: does every entry fit with no scrolling, at a readable height;
    ///   - cut texts: a label whose words do not fit its box (trimmed « … », sliced by its container);
    ///   - French on an Arabic screen: Latin words that are neither data (names, posts…) nor kept names (CNAS…).
    /// Shared by the [Explicit] capture harness (pictures for the owner) and the release check (Arabic screens).
    /// </summary>
    internal static class ScreenAudit
    {
        /// <summary>The maximised window on a 1366 × 768 screen with the Windows 11 taskbar (48 px).</summary>
        /// <summary>A 1366 × 768 laptop without its task bar; SHOTS_SIZE=1120x600 = the same laptop at 125 % (the smallest the window accepts).</summary>
        public static readonly double LaptopWidth = SizeOf(0, 1366), LaptopHeight = SizeOf(1, 720);
        private static double SizeOf(int i, double usual)
        {
            string[] size = (Environment.GetEnvironmentVariable("SHOTS_SIZE") ?? string.Empty).Split('x');
            return size.Length == 2 && double.TryParse(size[i], NumberStyles.Number, CultureInfo.InvariantCulture, out double v) ? v : usual;
        }

        public sealed class Finding
        {
            public string Screen;
            public string Kind;   // MENU · CUT · FRENCH · ERROR
            public string Text;
            /// <summary>The French word itself (FRENCH findings).</summary>
            public string Word;
            public override string ToString() => Kind + "\t" + Screen + "\t" + Text;
        }

        /// <summary>Walks every section and dialog; calls <paramref name="onScreen"/> with each window while it is shown.</summary>
        public static List<Finding> Walk(string dbFile, string lang, Action<string, Window> onScreen, bool everyWindow = false)
        {
            if (dbFile.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) throw new InvalidOperationException("never the live folder");
            if (Application.Current == null) { var app = new App(); typeof(App).GetMethod("InitializeComponent")?.Invoke(app, null); }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-screenaudit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            File.Copy(dbFile, Path.Combine(dir, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, lang));
            try { s.Trial.StartTrial(); } catch { }
            OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage(lang);
            long cid = s.Companies.GetAll().First().Id;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

            StartWatchdog();
            HashSet<string> data = DataWords(Path.Combine(dir, "optipaie.db"));
            data.Add(System.Drawing.Printing.PrinterSettings.InstalledPrinters.Cast<string>().FirstOrDefault() ?? "-"); // the PC's printer names
            foreach (string printer in System.Drawing.Printing.PrinterSettings.InstalledPrinters) data.Add(printer);
            var findings = new List<Finding>();
            var shell = new MainWindow();
            Size(shell);
            App.ApplyFlowDirection(shell);
            shell.Show();
            Pump();
            var vm = (ShellViewModel)shell.DataContext;
            findings.AddRange(Menu(shell));

            int i = 0;
            foreach (NavItemViewModel item in vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav).ToList())
            {
                i++;
                string name = $"{i:00}-{item.Key}";
                string only = Environment.GetEnvironmentVariable("SHOTS_ONLY");
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(item.Key)) continue;
                try
                {
                    var t = System.Diagnostics.Stopwatch.StartNew();
                    item.Command.Execute(null);
                    Log(name + " opened " + t.ElapsedMilliseconds + " ms");
                    Pump(() => !(Prop(vm.Current, "IsLoading") is bool b) || !b);
                    Pump();
                    Log(name + " loaded " + t.ElapsedMilliseconds + " ms");
                    findings.AddRange(Read(shell, name, lang, data));
                    if (everyWindow) findings.AddRange(Tabs(shell, name, lang, data));
                    Log(name + " read " + t.ElapsedMilliseconds + " ms");
                    onScreen?.Invoke(name, shell);
                }
                catch (Exception ex) { findings.Add(new Finding { Screen = name, Kind = "ERROR", Text = ex.GetType().Name + ": " + ex.Message }); }
            }

            List<Employee> roster = s.Employees.GetByCompany(cid, true).ToList();
            Employee someone = roster[roster.Count / 2];
            var dialogs = new List<(string, Func<Window>)>
            {
                ("d01-employee-card", () => new EmployeeProfileWindow { DataContext = new EmployeeProfileViewModel(s, someone.Id, _ => { }) }),
                ("d02-new-employee", () => new EmployeeEditWindow { DataContext = new EmployeeEditViewModel(s, new Employee { CompanyId = cid, IsActive = true }, true) }),
                ("d03-whole-month-payroll", () => new BatchPayrollWindow { DataContext = new BatchPayrollViewModel(s) }),
                ("d04-month-close", () => new MonthCloseWindow { DataContext = new MonthCloseViewModel(s, cid) }),
                ("d05-users", () => new UsersWindow { DataContext = new UsersViewModel(s) }),
                ("d06-new-leave", () => new LeaveEditWindow { DataContext = new LeaveEditViewModel(s, roster, null) }),
                ("d07-new-advance-or-loan", () => new LoanEditWindow { DataContext = new LoanEditViewModel(s, roster, null) }),
                ("d08-new-contract", () => new ContractEditWindow { DataContext = new ContractEditViewModel(s, roster, null) }),
                ("d09-fingerprint-device", () => new TimeClockWindow { DataContext = new OptiPaie.Desktop.ViewModels.Attendance.TimeClockViewModel(s, s.TimeClock, cid) }),
            };
            if (everyWindow) dialogs.AddRange(OtherWindows(s, cid, roster, someone));
            foreach ((string name, Func<Window> make) in dialogs)
            {
                string only = Environment.GetEnvironmentVariable("SHOTS_ONLY");
                if (!string.IsNullOrEmpty(only) && !only.Split(',').Contains(name)) continue;
                Log(name);
                Window w = null;
                try
                {
                    w = make();
                    w.WindowStartupLocation = WindowStartupLocation.Manual;
                    w.Left = -32000; w.Top = -32000; w.ShowActivated = false; w.ShowInTaskbar = false;
                    App.ApplyFlowDirection(w);
                    w.Show();
                    Pump(() => !(Prop(w.DataContext, "IsLoading") is bool b) || !b);
                    Pump();
                    findings.AddRange(Read(w, name, lang, data));
                    if (everyWindow) findings.AddRange(Tabs(w, name, lang, data));
                    string title = TitleCut(w);
                    if (title != null) findings.Add(new Finding { Screen = name, Kind = "CUT", Text = title });
                    onScreen?.Invoke(name, w);
                    w.Close();
                    Pump();
                }
                catch (Exception ex)
                {
                    findings.Add(new Finding { Screen = name, Kind = "ERROR", Text = ex.GetType().Name + ": " + ex.Message });
                    // A window whose layout throws (1.65.0: « Types de congé ») throws again at every layout pass: take it away.
                    try { if (w != null) { w.Content = null; w.Close(); } } catch { }
                }
            }

            if (everyWindow)
            {
                // The bell: what the program itself writes in it (names are data).
                foreach (OptiPaie.Core.Dtos.Notification n in s.Notifications.GetNotifications(cid, 400))
                    foreach (string t in new[] { n.Title, n.Detail })
                        if (lang == "ar" && HasFrench(t, data, out string word))
                            findings.Add(new Finding { Screen = "bell", Kind = "FRENCH", Word = word, Text = t + "  [" + word + "]" });
                ScreensRead = i + dialogs.Count + 1;
            }

            shell.Close();
            Pump();
            try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); Directory.Delete(dir, true); } catch { }
            return findings;
        }

        /// <summary>How many screens the last full walk read (sections + windows + the bell).</summary>
        public static int ScreensRead;

        /// <summary>1.65.0: every other window of the program. Left out on purpose: the owner's rescue windows (owner
        /// creation, recovery code, recovery, repair), which stay in both languages by the owner's decision.</summary>
        private static IEnumerable<(string, Func<Window>)> OtherWindows(AppServices s, long cid, List<Employee> roster, Employee someone)
        {
            Company company = s.Companies.Get(cid);
            int y = DateTime.Today.Year, m = DateTime.Today.Month;
            yield return ("w01-company", () => new CompanyEditWindow { DataContext = new CompanyEditViewModel(s, company, false) });
            yield return ("w02-standing-primes", () => new StandingPrimesWindow { DataContext = new StandingPrimesViewModel(s, cid) });
            yield return ("w03-payroll-items", () => new PayrollItemsWindow { DataContext = new PayrollItemsViewModel(s) });
            yield return ("w04-payroll-item", () => new PayrollItemEditWindow { DataContext = new PayrollItemEditViewModel(s, new PayrollElement { IsEnabled = true }, true) });
            yield return ("w05-payslip-history", () => new PayslipHistoryWindow { DataContext = new PayslipHistoryViewModel(s, cid, y, null) });
            yield return ("w06-asset", () => new AssetEditWindow { DataContext = new AssetEditViewModel(s, cid, null) });
            yield return ("w07-asset-assign", () => new AssetAssignWindow { DataContext = new AssetAssignViewModel(roster) });
            yield return ("w08-asset-return", () => new AssetReturnWindow { DataContext = new AssetReturnViewModel() });
            foreach (var a in s.Assets.GetByCompany(cid).Take(1))
                yield return ("w09-asset-history", () => new AssetHistoryWindow { DataContext = new AssetHistoryViewModel(s, cid, a.AssetId) });
            yield return ("w10-job", () => new AtsPostingEditWindow { DataContext = new AtsPostingEditViewModel(s, cid, null) });
            yield return ("w11-candidate", () => new AtsCandidateEditWindow { DataContext = new AtsCandidateEditViewModel(s, 0, null) });
            yield return ("w12-attendance-reports", () => new AttendanceReportsWindow { DataContext = new AttendanceReportsViewModel(s, y, m) });
            yield return ("w13-attendance-employee", () => new AttendanceEmployeeDetailWindow { DataContext = new OptiPaie.Desktop.ViewModels.Attendance.AttendanceEmployeeDetailViewModel(s, someone.Id, someone.ToString(), y, m) });
            yield return ("w14-attendance-settings", () => new AttendanceSettingsWindow { DataContext = new AttendanceSettingsViewModel(s.Attendance) });
            yield return ("w15-work-calendar", () => new WorkCalendarWindow { DataContext = new WorkCalendarViewModel(s) });
            yield return ("w16-work-weeks", () => new WorkWeeksWindow { DataContext = new OptiPaie.Desktop.ViewModels.Attendance.WorkWeeksViewModel(s, cid) });
            yield return ("w17-payroll-review", () => new PayrollReviewWindow { DataContext = new PayrollReviewViewModel("—", new List<OptiPaie.Core.Dtos.PayrollReviewRow> { new OptiPaie.Core.Dtos.PayrollReviewRow { Employee = "—", DaysDue = 22, Worked = 20, Absent = 2 } }) });
            yield return ("w18-certificate", () => new CertificateEditWindow { DataContext = new CertificateEditViewModel(s, roster, null) });
            yield return ("w19-contract-end", () => new ContractTerminateWindow { DataContext = new ContractTerminateViewModel(30) });
            foreach (var c in s.Contracts.GetByCompany(cid).Take(1))
                yield return ("w20-contract-renew", () => new ContractRenewWindow { DataContext = new ContractRenewViewModel(s.Contracts.Get(c.ContractId)) });
            foreach (var l in s.Loans.GetByCompany(cid).Take(1))
                yield return ("w21-loan", () => new LoanDetailWindow { DataContext = new LoanDetailViewModel(s, l.LoanId, someone.ToString()) });
            yield return ("w22-leave-opening", () => new LeaveOpeningWindow { DataContext = new LeaveOpeningViewModel(s, company) });
            yield return ("w23-leave-settings", () => new LeaveSettingsWindow { DataContext = new LeaveSettingsViewModel(s.Leave, cid) });
            yield return ("w24-leave-types", () => new LeaveTypesWindow { DataContext = new LeaveTypesViewModel(s, cid) });
            yield return ("w25-holidays", () => new HolidaysWindow { DataContext = new HolidaysViewModel(s, cid) });
            yield return ("w26-leave-balances", () => new LeaveBalancesWindow { DataContext = new LeaveBalancesViewModel(s, company, y) });
            yield return ("w27-leave-accrual", () => new AccrualDetailWindow { DataContext = new AccrualDetailViewModel(s, someone.Id, someone.ToString(), y) });
            yield return ("w28-absence-calendar", () => new AbsenceCalendarWindow { DataContext = new AbsenceCalendarViewModel(s, company, y) });
            yield return ("w29-behaviour", () => new BehaviorQuickWindow { DataContext = new BehaviorQuickViewModel(s, cid, someone.Id) });
            yield return ("w30-evaluation-period", () => new PeriodEditWindow { DataContext = new PeriodEditViewModel(s, cid) });
            yield return ("w31-evaluation-model", () => new TemplateEditorWindow { DataContext = new TemplateEditorViewModel(s, cid, 0) });
            var periods = s.Performance.GetPeriods(cid);
            foreach (var e in periods.SelectMany(p => s.Performance.GetEvaluationBoard(p.PeriodId)).Where(x => x.EvaluationId > 0).Take(1))
            {
                yield return ("w32-evaluation", () => new EvaluationFormWindow { DataContext = new EvaluationFormViewModel(s, e.EvaluationId) });
                yield return ("w33-evaluation-prime", () => new EvaluationPrimeWindow { DataContext = new EvaluationPrimeViewModel(s, cid, e) });
            }
            yield return ("w34-training", () => new TrainingEditWindow { DataContext = new TrainingEditViewModel(s, cid, null) });
            foreach (var t in s.Training.GetByCompany(cid).Take(1))
                yield return ("w35-training-people", () => new TrainingParticipantsWindow { DataContext = new TrainingParticipantsViewModel(s, t.SessionId, t.Title, roster) });
            yield return ("w36-legal-deductions", () => new LegalDeductionsConfirmWindow());
            yield return ("w37-activation", () => new ActivationWindow { DataContext = new ActivationViewModel(s) });
            yield return ("w38-sign-in", () => new LoginWindow { DataContext = new LoginViewModel(s) });
            yield return ("w39-companies", () => new CompanySelectionWindow { DataContext = new CompanySelectionViewModel(s) });
            yield return ("w40-joining-code", () => new JoinCodeWindow("—", "0000-0000-0000", "—"));
            yield return ("w41-employee-list", () => new EmployeeListWindow { DataContext = new EmployeeListViewModel(s, "—", cid, roster.Take(3).Select(x => x.Id).ToList()) });
            yield return ("w42-update", () => new UpdateWindow { DataContext = new UpdateViewModel(s, new OptiPaie.Core.Updates.AppUpdateCheck(true, "OptiPaie PRO", "1.0.0", "2.0.0", "", false)) });
            // 1.65.0: the windows that only open in special moments
            List<string> heads = s.EmployeeImportExport.Columns.Select(c => c.HeaderAr).ToList(); // the file of an Arabic customer
            IReadOnlyList<string> Line(string last, string first, string hired) => s.EmployeeImportExport.Columns.Select(c =>
                c.Key == "LastNameFr" ? last : c.Key == "FirstNameFr" ? first : c.Key == "HireDate" ? hired : c.Key == "BaseSalary" ? "45000" : "").ToList();
            yield return ("w43-import", () => new EmployeeImportWindow { DataContext = new EmployeeImportViewModel(s, cid, "1.xlsx", new OptiPaie.Core.Dtos.ImportTable(heads,
                new[] { Line(someone.LastNameFr, someone.FirstNameFr, "2024-01-01"), Line("بن علي", "كريم", "2024-01-01"), Line(someone.LastNameFr, "", "32/13/2024") })) });
            foreach (var slip in roster.SelectMany(x => s.Archive.GetPayslipsByEmployee(x.Id)).Take(1))
                yield return ("w44-payslip-correction", () => new PayslipCorrectionWindow { DataContext = new PayslipCorrectionViewModel(s, s.Archive.GetPayslip(slip.Id), company, s.Employees.Get(slip.EmployeeId), y, 11) });
            yield return ("w45-retirement", () => new RetirementListWindow { DataContext = new RetirementListViewModel(s, "—", cid, roster.Take(2)
                .Select((x, k) => new OptiPaie.Core.Dtos.RetirementCandidate { EmployeeId = x.Id, RetirementDate = new DateTime(y, 6, 1), AlreadyReached = k == 0 }).ToList()) });
            yield return ("w46-repair", () => new RepairWindow(false));
            yield return ("w47-repair-network", () => new RepairWindow(true));
            yield return ("w48-online-first-sign-in", () => new MemberSignInWindow(null, "—", true));
            yield return ("w49-online-sign-in", () => new MemberSignInWindow(null, "—", false));
            yield return ("w50-choose-password", () => new ChangePasswordWindow(null, null, true, false));
            yield return ("w51-choose-password-after-reset", () => new ChangePasswordWindow(null, null, true, true));
            yield return ("w52-change-password", () => new ChangePasswordWindow(null, null, false, false));
            yield return ("w53-must-change-password", () => new ChangePasswordWindow(s, 1, true));
            yield return ("w56-employee-bin", () => new EmployeeBinWindow { DataContext = new EmployeeBinViewModel(s, cid) });
            foreach (bool only in new[] { false, true })
                yield return (only ? "w55-demo-only-company" : "w54-demo-removal", () => new DemoRemovalWindow
                {
                    DataContext = new DemoRemovalPreviewViewModel(new OptiPaie.Services.DemoDeletionPreview
                    {
                        Company = new OptiPaie.Services.DemoCompanyInfo { Name = "—", MatchedBy = only ? "fingerprint" : "flag" },
                        IsOnlyCompany = only,
                        Rows = new[] { new OptiPaie.Core.Interfaces.Repositories.TableRows("Employees", 12), new OptiPaie.Core.Interfaces.Repositories.TableRows("Payslips", 24) }
                    }, s.Localization.IsRightToLeft)
                });
        }

        /// <summary>Every tab of a window, one after the other (a first reading sees only the open one).</summary>
        private static IEnumerable<Finding> Tabs(Window w, string screen, string lang, HashSet<string> data)
        {
            var found = new List<Finding>();
            foreach (TabControl tabs in Descendants<TabControl>(w).Where(t => t.IsVisible).ToList())
                for (int k = 0; k < tabs.Items.Count; k++)
                {
                    tabs.SelectedIndex = k;
                    Pump();
                    found.AddRange(Read(w, screen + "/" + (k + 1), lang, data));
                }
            return found;
        }

        /// <summary>
        /// The window's title in its title bar: Windows draws it in the caption font between the icon and the three
        /// buttons (about 46 px each) and cuts it with « … » when it does not fit.
        /// </summary>
        internal static string TitleCut(Window w)
        {
            if (string.IsNullOrEmpty(w.Title) || w.WindowStyle == WindowStyle.None) return null;
            double buttons = w.ResizeMode == ResizeMode.NoResize ? 46 : 3 * 46;
            double room = w.ActualWidth - buttons - 16 /* icon margin */ - 24 /* icon */ - 16;
            var ft = new FormattedText(w.Title, CultureInfo.CurrentUICulture, w.FlowDirection,
                new Typeface(SystemFonts.CaptionFontFamily, SystemFonts.CaptionFontStyle, SystemFonts.CaptionFontWeight, FontStretches.Normal),
                Math.Max(12, SystemFonts.CaptionFontSize), Brushes.Black, VisualTreeHelper.GetDpi(w).PixelsPerDip);
            return ft.WidthIncludingTrailingWhitespace > room
                ? "window title « " + w.Title + " » needs " + ft.WidthIncludingTrailingWhitespace.ToString("0") + " px, the title bar has " + room.ToString("0")
                : null;
        }

        private static int _beat;
        private static bool _watching;

        /// <summary>If the screen thread stops answering for 30 s, write where it is stuck (its call stack) to the log.</summary>
        private static void StartWatchdog()
        {
            if (_watching) return;
            _watching = true;
            System.Threading.Thread ui = System.Threading.Thread.CurrentThread;
            var beat = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send) { Interval = TimeSpan.FromSeconds(1) };
            beat.Tick += (o, e) => System.Threading.Interlocked.Increment(ref _beat);
            beat.Start();
            var dog = new System.Threading.Thread(() =>
            {
                int last = -1, still = 0;
                while (true)
                {
                    System.Threading.Thread.Sleep(5000);
                    int now = System.Threading.Volatile.Read(ref _beat);
                    still = now == last ? still + 5 : 0;
                    last = now;
                    if (still != 30) continue;
                    string trace;
#pragma warning disable 618
                    try { ui.Suspend(); try { trace = new System.Diagnostics.StackTrace(ui, false).ToString(); } finally { ui.Resume(); } }
#pragma warning restore 618
                    catch (Exception ex) { trace = "no stack: " + ex.Message; }
                    Log("SCREEN THREAD BLOCKED 30 s - stack: " + Environment.NewLine + trace);
                    string f = Environment.GetEnvironmentVariable("SHOTS_OUT");
                    if (!string.IsNullOrEmpty(f)) File.AppendAllText(Path.Combine(f, "blocked-stack.txt"), DateTime.Now + Environment.NewLine + trace + Environment.NewLine + Environment.NewLine);
                }
            }) { IsBackground = true, Name = "screen-watchdog" };
            dog.Start();
        }

        internal static void Log(string line)
        {
            NUnit.Framework.TestContext.Progress.WriteLine(DateTime.Now.ToString("HH:mm:ss") + " " + line);
            // A crash of the test host loses the lines above: SCREEN_LOG=<file> keeps them, so the screen is known.
            string f = Environment.GetEnvironmentVariable("SCREEN_LOG");
            if (!string.IsNullOrEmpty(f)) File.AppendAllText(f, DateTime.Now.ToString("HH:mm:ss") + " " + line + Environment.NewLine);
        }

        private static void Size(Window w)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.WindowState = WindowState.Normal; w.Left = -32000; w.Top = -32000;
            w.Width = LaptopWidth; w.Height = LaptopHeight; w.ShowActivated = false; w.ShowInTaskbar = false;
        }

        // ------------------------------------------------------------------ the left menu

        private static IEnumerable<Finding> Menu(Window shell)
        {
            var scroll = (ScrollViewer)shell.FindName("NavScroll");
            if (scroll == null) yield break;
            if (scroll.ScrollableHeight > 0.5)
                yield return new Finding { Screen = "menu", Kind = "MENU", Text = "the menu scrolls: " + scroll.ScrollableHeight.ToString("0", CultureInfo.InvariantCulture) + " px hidden" };
            foreach (Button b in Descendants<Button>((DependencyObject)shell.FindName("NavRail")).Where(x => x.IsVisible))
            {
                if (b.ActualHeight < 23.5)
                    yield return new Finding { Screen = "menu", Kind = "MENU", Text = AutomationName(b) + ": " + b.ActualHeight.ToString("0", CultureInfo.InvariantCulture) + " px high" };
                Point top = b.TranslatePoint(new Point(0, 0), scroll);
                bool insideScroll = IsAncestor(scroll, b);
                if (insideScroll && (top.Y < -0.5 || top.Y + b.ActualHeight > scroll.ViewportHeight + 0.5))
                    yield return new Finding { Screen = "menu", Kind = "MENU", Text = AutomationName(b) + ": not fully visible" };
            }
        }

        /// <summary>The menu entries and their height (for the report).</summary>
        public static string MenuLine(Window shell)
        {
            var scroll = (ScrollViewer)shell.FindName("NavScroll");
            List<Button> entries = Descendants<Button>((DependencyObject)shell.FindName("NavRail")).Where(x => x.IsVisible).ToList();
            return "menu: " + entries.Count + " entries, " + entries.Min(b => b.ActualHeight).ToString("0", CultureInfo.InvariantCulture) + "–" +
                   entries.Max(b => b.ActualHeight).ToString("0", CultureInfo.InvariantCulture) + " px each, hidden by scrolling: " +
                   (scroll?.ScrollableHeight ?? 0).ToString("0", CultureInfo.InvariantCulture) + " px, window " + shell.ActualWidth + "×" + shell.ActualHeight;
        }

        // ------------------------------------------------------------------ what a screen shows

        private static readonly Regex Latin = new Regex(@"[A-Za-zÀ-ÖØ-öø-ÿ][A-Za-zÀ-ÖØ-öø-ÿ'’\-]*", RegexOptions.Compiled);

        /// <summary>Names a customer reads as names in an Arabic screen (official bodies, file kinds, the product).</summary>
        internal static readonly HashSet<string> Kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OptiPaie", "PRO", "CNAS", "CASNOS", "IRG", "NIF", "NIS", "NSS", "RIB", "RIP", "CCP", "ATS", "DRT", "DAC", "DAS", "SNMG", "PDF", "Excel",
            "CSV", "xlsx", "xls", "ZKTeco", "IP", "TCP", "USB", "CDI", "CDD", "OK", "ID", "N°", "Windows", "Word", "BNA", "CPA", "BEA", "BADR", "BDL", "CNEP",
            "SARL", "EURL", "SPA", "SNC", "Algérie", "Poste", "CACOBATPH", "MAJ", "AM", "PM", "dd", "MM", "yyyy", "e", "mail", "email", "www", "http", "https",
            // 1.65.0: the language switch names each language in itself; the key as it is printed on the keyboard; the licence key's shape
            "Français", "Enter", "PAY-XXXX-XXXX-XXXX",
            // 1.73.0: the keyboard key of the search (Ctrl+K), printed as on the keyboard; the installer's file name in the guide
            "Ctrl", "OptiPaie-PRO-Setup", "exe"
        };

        public static IEnumerable<Finding> Read(Window w, string screen, string lang, HashSet<string> data)
        {
            var seen = new HashSet<string>();
            if (lang == "ar" && HasFrench(w.Title, data, out string tf))
                yield return new Finding { Screen = screen, Kind = "FRENCH", Word = tf, Text = "window title: " + w.Title + "  [" + tf + "]" };
            foreach (FrameworkElement e in Descendants<FrameworkElement>(w))
            {
                if (lang == "ar" && e.IsVisible && e.ToolTip is string tip && HasFrench(tip, data, out string tw) && seen.Add("T" + tip))
                    yield return new Finding { Screen = screen, Kind = "FRENCH", Word = tw, Text = "tooltip: " + tip + "  [" + tw + "]" };
                if (!(e is TextBlock) && !(e is AccessText)) continue;
                if (!e.IsVisible || e.ActualWidth <= 0) continue;
                string text = e is TextBlock tb ? tb.Text : ((AccessText)e).Text;
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (InsideInput(e)) continue; // what the user typed / a value in a field is data

                if (lang == "ar" && HasFrench(text, data, out string word) && seen.Add("F" + text))
                    yield return new Finding { Screen = screen, Kind = "FRENCH", Word = word, Text = text.Replace("\n", " ") + "  [" + word + "]" };

                string cut = Cut(e, text, w);
                if (cut != null && seen.Add("C" + text))
                    yield return new Finding { Screen = screen, Kind = "CUT", Text = text.Replace("\n", " ") + "  (" + cut + ")" };
            }
        }

        private static bool InsideInput(DependencyObject e)
        {
            for (DependencyObject p = VisualTreeHelper.GetParent(e); p != null; p = VisualTreeHelper.GetParent(p))
            {
                if (p is TextBoxBase || p is PasswordBox) return true;
                if (p is Window) return false;
            }
            return false;
        }

        internal static bool HasFrench(string text, HashSet<string> data, out string word)
        {
            word = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string rest = text;
            // longest first: « BENSALEM Amina » is removed whole before a shorter name (« BEN… ») can cut it in two
            foreach (string d in data.Where(x => x.Length >= 3).OrderByDescending(x => x.Length))
                if (rest.IndexOf(d, StringComparison.OrdinalIgnoreCase) >= 0) rest = Regex.Replace(rest, Regex.Escape(d), " ", RegexOptions.IgnoreCase);
            // identifiers are data, not words: a device code « DFCFE0C1AD… », a key « OPT-7F3A-… », a hash.
            // A run of 8+ letters/digits/dashes that holds at least one digit is removed whole before the word scan.
            rest = Regex.Replace(rest, @"\b(?=[A-Za-z0-9-]*\d)[A-Za-z0-9-]{8,}\b", " ");
            foreach (Match m in Latin.Matches(rest))
            {
                string t = m.Value.Trim('\'', '’', '-');
                if (t.Length < 2) continue;
                if (Kept.Contains(t)) continue;
                if (data.Contains(t)) continue;
                if (Regex.IsMatch(t, "^[A-Z]{1,3}$") && !t.Equals("DA", StringComparison.Ordinal)) continue; // initials, column letters
                word = t;
                return true;
            }
            return false;
        }

        private static string Cut(FrameworkElement e, string text, Window w)
        {
            TextTrimming trimming = e is TextBlock tb ? tb.TextTrimming : TextTrimming.None;
            TextWrapping wrapping = e is TextBlock tb2 ? tb2.TextWrapping : TextWrapping.NoWrap;
            Thickness pad = e is TextBlock tb3 ? tb3.Padding : new Thickness();
            double avail = e.ActualWidth - pad.Left - pad.Right;
            double natural = Natural(e, text, double.PositiveInfinity, out _);
            if (wrapping == TextWrapping.NoWrap)
            {
                if (natural > avail + 1.0) return trimming != TextTrimming.None ? "« … » " + natural.ToString("0") + " px in " + avail.ToString("0") : "sliced " + natural.ToString("0") + " px in " + avail.ToString("0");
            }
            else
            {
                Natural(e, text, Math.Max(1, avail + 1.0), out double height); // +1: layout rounding gives a box exactly its text width
                if (height > e.ActualHeight - pad.Top - pad.Bottom + 2.0) return "wrapped text needs " + height.ToString("0") + " px high, has " + e.ActualHeight.ToString("0");
            }

            // sliced by a container: part of the text box outside a clipping parent (left/right only - scrolled rows are normal)
            Rect box = new Rect(0, 0, e.ActualWidth, e.ActualHeight);
            for (DependencyObject p = VisualTreeHelper.GetParent(e); p != null && !(p is Window); p = VisualTreeHelper.GetParent(p))
            {
                if (!(p is FrameworkElement fe) || fe.ActualWidth <= 0) continue;
                bool clips = fe.ClipToBounds || p is ScrollContentPresenter || LayoutInformation.GetLayoutClip(fe) != null;
                if (!clips) continue;
                if (p is ScrollContentPresenter scp && FindAncestor<ScrollViewer>(scp)?.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled) break;
                GeneralTransform t = e.TransformToAncestor(fe);
                Rect r = t.TransformBounds(new Rect(0, 0, Math.Min(e.ActualWidth, natural + pad.Left + pad.Right), e.ActualHeight));
                if (r.Left < -1.0 || r.Right > fe.ActualWidth + 1.0)
                {
                    if (r.Bottom < 0 || r.Top > fe.ActualHeight) break; // scrolled away vertically, not on screen
                    return "sliced by its container (" + fe.GetType().Name + ")";
                }
            }
            return null;
        }

        private static double Natural(FrameworkElement e, string text, double maxWidth, out double height)
        {
            var tb = e as TextBlock;
            var ft = new FormattedText(text, CultureInfo.CurrentUICulture, e.FlowDirection,
                new Typeface(System.Windows.Documents.TextElement.GetFontFamily(e), System.Windows.Documents.TextElement.GetFontStyle(e), System.Windows.Documents.TextElement.GetFontWeight(e), System.Windows.Documents.TextElement.GetFontStretch(e)),
                System.Windows.Documents.TextElement.GetFontSize(e), Brushes.Black, VisualTreeHelper.GetDpi(e).PixelsPerDip);
            if (!double.IsInfinity(maxWidth)) ft.MaxTextWidth = maxWidth;
            if (tb != null && tb.LineHeight > 0 && !double.IsNaN(tb.LineHeight)) ft.LineHeight = tb.LineHeight;
            height = ft.Height;
            return ft.WidthIncludingTrailingWhitespace;
        }

        // ------------------------------------------------------------------ data the screens show as-is

        /// <summary>What the customer typed (names, posts, trainings, equipment…): shown as typed, never translated.
        /// Read from the tables that hold the customer's own data - not the program's labels (payroll elements,
        /// leave types, payslip lines are the program's and must be in Arabic).</summary>
        internal static readonly string[] DataTables =
        {
            "Companies", "Departments", "Employees", "EmploymentContracts", "Assets", "AssetAssignments", "EvalPeriods", "EvalTemplates",
            "EvalCriteria", "TrainingSessions", "TrainingParticipants", "WorkCertificates", "Loans", "LeaveRequests", "JobOpenings", "Candidates"
        };

        internal static HashSet<string> DataWords(string dbFile)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string v)
            {
                if (string.IsNullOrWhiteSpace(v)) return;
                // 1.65.0: the criteria the program ships are the program's words, not the customer's: they must be in Arabic.
                if (OptiPaie.Desktop.Localization.UiNames.IsProgramCriterion(v)) return;
                set.Add(v.Trim());
                foreach (string part in Regex.Split(v, @"[\s,;:/()\-]+")) if (part.Length >= 2) set.Add(part);
            }
            using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + dbFile + ";Read Only=True;Pooling=False"))
            {
                c.Open();
                var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var cmd = new System.Data.SQLite.SQLiteCommand("SELECT name FROM sqlite_master WHERE type='table'", c))
                using (var r = cmd.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                foreach (string t in DataTables.Where(tables.Contains))
                    using (var cmd = new System.Data.SQLite.SQLiteCommand("SELECT * FROM \"" + t + "\"", c))
                    using (var r = cmd.ExecuteReader())
                        while (r.Read())
                            for (int i = 0; i < r.FieldCount; i++)
                                if (!r.IsDBNull(i) && r.GetValue(i) is string v) Add(v);
            }
            return set;
        }

        // ------------------------------------------------------------------ tree helpers

        public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) yield break;
            var stack = new Stack<DependencyObject>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                DependencyObject d = stack.Pop();
                if (d is T t) yield return t;
                int n = d is Visual || d is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(d) : 0;
                for (int i = n - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(d, i));
            }
        }

        private static T FindAncestor<T>(DependencyObject d) where T : DependencyObject
        {
            for (DependencyObject p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p)) if (p is T t) return t;
            return null;
        }

        private static bool IsAncestor(DependencyObject ancestor, DependencyObject d)
        {
            for (DependencyObject p = VisualTreeHelper.GetParent(d); p != null; p = VisualTreeHelper.GetParent(p)) if (p == ancestor) return true;
            return false;
        }

        private static string AutomationName(DependencyObject d) => System.Windows.Automation.AutomationProperties.GetName(d);

        public static void Save(Window w, string path)
        {
            var root = (FrameworkElement)w.Content;
            double width = root.ActualWidth > 0 ? root.ActualWidth : LaptopWidth, height = root.ActualHeight > 0 ? root.ActualHeight : LaptopHeight;
            var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                // A right-to-left root comes out mirrored through a VisualBrush: flip it back so the picture is what the customer sees.
                bool rtl = root.FlowDirection == FlowDirection.RightToLeft;
                if (rtl) dc.PushTransform(new ScaleTransform(-1, 1, width / 2, 0));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
                if (rtl) dc.Pop();
            }
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream f = File.Create(path)) enc.Save(f);
        }
    }
}
