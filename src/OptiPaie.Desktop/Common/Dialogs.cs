using System.Linq;

using System.Windows;

using OptiPaie.Desktop.ViewModels;

using OptiPaie.Desktop.Views;



namespace OptiPaie.Desktop.Common

{

    /// <summary>Small helper for modal dialogs and message boxes (kept out of view models).</summary>

    public static class Dialogs

    {

        /// <summary>Set once at startup so <see cref="ErrorWithLog"/> can write the technical detail

        /// to the journal instead of showing it to the client.</summary>

        public static OptiPaie.Common.Logging.ILogger Logger { get; set; }



        /// <summary>1.59.0: one title in both languages (it used to be « Confirmation », « Erreur » or the old name).</summary>

        private const string Caption = "OptiPaie PRO";



        /// <summary>1.59.0: an Arabic sentence reads from the right.</summary>

        private static MessageBoxOptions Reading => OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft

            ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : MessageBoxOptions.None;



        /// <summary>1.65.0: the message in the language of the program only.</summary>
        private static string One(string message) => OptiPaie.Desktop.Localization.ServiceText.Show(message);

        /// <summary>1.72.0: every notice of the program in the one house window (ConfirmWindow.Notice), from any
        /// thread. If that window cannot be shown (no application yet), the Windows box is the fallback.</summary>
        private static void Notice(string message, string kind, string copyLabel = null, string copyText = null, string title = Caption)
        {
            System.Windows.Threading.Dispatcher ui = Application.Current?.Dispatcher;
            if (ui != null && !ui.CheckAccess()) { ui.Invoke(() => Notice(message, kind, copyLabel, copyText, title)); return; }
            try
            {
                if (Application.Current == null) throw new System.InvalidOperationException("no application");
                var T = OptiPaie.Desktop.Localization.TranslationSource.Instance;
                Window owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current.MainWindow;
                var window = ConfirmWindow.Notice(message, T["Common_Ok"], kind, copyLabel, copyText);
                window.Title = title;
                if (owner != null && owner.IsVisible) window.Owner = owner;
                else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                App.ApplyFlowDirection(window);
                window.ShowDialog();
            }
            catch
            {
                MessageBoxImage image = kind == "error" ? MessageBoxImage.Error : kind == "warning" ? MessageBoxImage.Warning : MessageBoxImage.Information;
                MessageBox.Show(message, title, MessageBoxButton.OK, image, MessageBoxResult.OK, Reading);
            }
        }

        public static void Error(string message)

        {

            Notice(One(message), "error");

        }



        /// <summary>

        /// Shows the business message AND the real technical exception (type · message · full dump

        /// with a bilingual « Copier les détails » button), and writes it to the journal. A caught

        /// failure — e.g. a payslip that will not render — must never be a dead end that tells the

        /// customer and support nothing: the exact cause is on screen and one click from the clipboard.

        /// Reuses the crash dialog built for unhandled UI exceptions.

        /// </summary>

        /// <summary>1.54.0: a save that did not happen, in one sentence; then the screen shows the real data again.</summary>

        public static void Busy(OptiPaie.Core.Online.SectionBusyException busy)

        {

            CrashLog.Breadcrumb("Save not made: " + busy.Reason);

            Notice(One(busy.Message), "info");

            ((Application.Current?.MainWindow)?.DataContext as OptiPaie.Desktop.Shell.ShellViewModel)?.ShowCurrentData();

        }



        /// <summary>1.70.0: the plain sentence for the customer; the technical detail goes to the log for support only.</summary>
        public static void ErrorQuiet(string plainMessage, System.Exception ex)
        {
            try { Logger?.Error(plainMessage, ex); } catch { /* logging must never mask the message */ }
            Error(plainMessage);
        }

        public static void ErrorWithLog(string businessMessage, System.Exception ex)

        {

            if (ex is OptiPaie.Core.Online.SectionBusyException busy)

            {

                Busy(busy);

                return;

            }



            // A payslip that could not be produced: log the FULL original exception for support, but show the

            // accountant only a plain bilingual message naming the employee — never a raw stack trace.

            if (ex is OptiPaie.Desktop.Documents.PayslipRenderException payslip)

            {

                try { Logger?.Error(businessMessage + " — " + payslip.Employee + " " + payslip.Period, payslip.InnerException ?? payslip); } catch { }

                try { CrashLog.Fatal(businessMessage + " — " + payslip.Employee + " " + payslip.Period, payslip.InnerException ?? payslip); } catch { }

                Notice(One(payslip.Message), "warning");

                return;

            }



            try { Logger?.Error(businessMessage, ex); } catch { /* logging must never mask the message */ }



            try

            {

                string details = businessMessage + System.Environment.NewLine +

                                 CrashLog.Describe(businessMessage, ex);

                CrashLog.Fatal(businessMessage, ex); // also persist to crash.log for after-the-fact support

                // 1.72.0: the customer reads one plain sentence; the technical detail is in the journal and
                // « Copier le détail pour le support » puts it on the clipboard (it used to fill the screen).
                var T = OptiPaie.Desktop.Localization.TranslationSource.Instance;
                Notice(One(businessMessage) + System.Environment.NewLine + System.Environment.NewLine + T["Kit_ProblemSaved"], "error",
                       T["Kit_CopyForSupport"], details);

            }

            catch

            {

                // The rich dialog must never itself swallow the error — fall back to a plain box.

                MessageBox.Show(One(businessMessage), Caption, MessageBoxButton.OK, MessageBoxImage.Error, MessageBoxResult.OK, Reading);

            }

        }



        public static void Info(string message, string caption = Caption)

        {

            Notice(One(message), "info", title: caption);

        }



        public static bool Confirm(string message)

        {

            var T = OptiPaie.Desktop.Localization.TranslationSource.Instance;

            return Ask(message, T["Common_Yes"], T["Common_No"]);

        }



        /// <summary>

        /// 1.61.0: a question whose buttons are in the program's language (the Windows box said « Yes / No » in the

        /// language of Windows). <paramref name="yes"/> / <paramref name="no"/> may name the action (« Autoriser »).

        /// </summary>

        public static bool Ask(string message, string yes, string no)

        {

            // A WPF window must be opened on the screen's thread (the system box it replaces worked from any thread).

            System.Windows.Threading.Dispatcher ui = Application.Current?.Dispatcher;

            if (ui != null && !ui.CheckAccess()) return ui.Invoke(() => Ask(message, yes, no));

            Window owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

            var window = new ConfirmWindow(One(message), yes, no);

            if (owner != null && owner.IsVisible) window.Owner = owner;

            else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            App.ApplyFlowDirection(window);

            return window.ShowDialog() == true;

        }



        /// <summary>
        /// 1.67.0: the question before something is erased. Its sentence is already in the program's language and holds
        /// names, so it is shown as written; the button that erases is red and « Annuler » stays the default.
        /// </summary>
        public static bool AskDanger(string message, string yes, string no)
        {
            Window owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;
            var window = new ConfirmWindow(message, yes, no, true);
            if (owner != null && owner.IsVisible) window.Owner = owner;
            else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            App.ApplyFlowDirection(window);
            return window.ShowDialog() == true;
        }

        /// <summary>1.67.0: the 30-day bin of the active company.</summary>
        public static void ShowEmployeeBin(EmployeeBinViewModel vm)
        {
            var window = new EmployeeBinWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        /// <summary>1.68.0: « Synchronisation » of the online users (administrator's PC or online user's PC).</summary>
        public static void ShowSync(OptiPaie.Desktop.Composition.AppServices services)
        {
            var vm = new SyncViewModel(services);
            var window = new SyncWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        /// <summary>1.61.0: an online user's joining code, large, with « Copier » and what to do with it.</summary>

        public static void ShowJoinCode(string name, string code, string username = null)

        {

            System.Windows.Threading.Dispatcher ui = Application.Current?.Dispatcher;

            if (ui != null && !ui.CheckAccess()) { ui.Invoke(() => ShowJoinCode(name, code, username)); return; }

            var window = new JoinCodeWindow(name, code, username);

            Window owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

            if (owner != null && owner.IsVisible) window.Owner = owner;

            App.ApplyFlowDirection(window);

            window.ShowDialog();

        }



        /// <summary>

        /// Shows a small themed text prompt. Returns the entered text, or <c>null</c> when the user

        /// cancels. When <paramref name="required"/> is true, an empty value keeps the dialog open.

        /// </summary>

        public static string Prompt(string title, string label, string initial = null, bool required = true)

        {

            var window = new TextPromptWindow(title, label, initial, required)

            {

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            return window.ShowDialog() == true ? window.Value : null;

        }



        /// <summary>
        /// 1.61.2: a box for a code (« ABCD-EFGH-… »). The code always reads left to right, even on an Arabic screen:
        /// in a right-to-left box its five groups showed in reverse order.
        /// </summary>
        public static string PromptCode(string title, string label, string initial = null)
        {
            var window = new TextPromptWindow(title, label, initial, true)
            {
                Owner = Application.Current.MainWindow
            };
            App.ApplyFlowDirection(window);
            window.InputBox.FlowDirection = FlowDirection.LeftToRight;
            window.InputBox.TextAlignment = TextAlignment.Left;
            window.InputBox.AcceptsReturn = false;
            window.InputBox.TextWrapping = TextWrapping.NoWrap;
            window.InputBox.FontFamily = (System.Windows.Media.FontFamily)Application.Current.FindResource("MonoFont");
            window.InputBox.FontSize = 16;
            window.InputBox.VerticalContentAlignment = VerticalAlignment.Center;
            return window.ShowDialog() == true ? window.Value : null;
        }

        public static bool ShowEmployeeEditor(EmployeeEditViewModel vm)

        {

            var window = new EmployeeEditWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window); // RTL in Arabic, like every other dialog

            vm.RequestClose = ok => window.DialogResult = ok;

            return window.ShowDialog() == true;

        }



        public static bool ShowCompanyEditor(CompanyEditViewModel vm)

        {

            var window = new CompanyEditWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = ok => window.DialogResult = ok;

            return window.ShowDialog() == true;

        }



        /// <summary>« Clôture du mois » — livre de paie, IRG / CNAS totals and payment lists of a closed month.</summary>

        public static void ShowMonthClose(MonthCloseViewModel vm)

        {

            var window = new OptiPaie.Desktop.Views.MonthCloseWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = () => window.Close();

            window.ShowDialog();

        }



        /// <summary>« Primes fixes » — the primes that come back every month (one or many employees).</summary>

        public static void ShowStandingPrimes(StandingPrimesViewModel vm)

        {

            var window = new OptiPaie.Desktop.Views.StandingPrimesWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = () => window.Close();

            window.ShowDialog();

        }



        public static void ShowPayrollItemsManager(PayrollItemsViewModel vm)

        {

            var window = new PayrollItemsWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = () => window.Close();

            window.ShowDialog();

        }



        public static void ShowEmployeeProfile(EmployeeProfileViewModel vm)

        {

            var window = new EmployeeProfileWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = () => window.Close();

            window.ShowDialog();

        }



        public static void ShowBatchPayroll(BatchPayrollViewModel vm)

        {

            var window = new BatchPayrollWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = () => window.Close();

            window.ShowDialog();

        }



        /// <summary>Opens the employee import window (mapping + preview + confirm). True when an import was committed.</summary>

        public static bool ShowEmployeeImport(EmployeeImportViewModel vm)

        {

            var window = new EmployeeImportWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = ok => window.DialogResult = ok;

            return window.ShowDialog() == true;

        }



        /// <summary>Opens the payslip correction editor. Returns true when a correction was saved.</summary>

        public static bool ShowPayslipCorrection(PayslipCorrectionViewModel vm)

        {

            var window = new PayslipCorrectionWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = ok => window.DialogResult = ok;

            return window.ShowDialog() == true;

        }



        /// <summary>Opens the cancelled/corrected payslips history (with restore).</summary>

        public static void ShowPayslipHistory(PayslipHistoryViewModel vm)

        {

            var window = new PayslipHistoryWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            window.ShowDialog();

        }



        public static bool ShowPayrollItemEditor(PayrollItemEditViewModel vm)

        {

            var window = new PayrollItemEditWindow

            {

                DataContext = vm,

                Owner = Application.Current.MainWindow

            };

            App.ApplyFlowDirection(window);

            vm.RequestClose = ok => window.DialogResult = ok;

            return window.ShowDialog() == true;

        }

    }

}

