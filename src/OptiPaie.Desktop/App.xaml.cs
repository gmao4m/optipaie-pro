using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Diagnostics;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Updates;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.Auth;
using OptiPaie.Services.Startup;
using OptiPaie.Services.Updates;

namespace OptiPaie.Desktop
{
    /// <summary>
    /// Application entry point. Builds the service graph, applies the saved language,
    /// enforces the activation/trial gate, and opens the main window. The payroll
    /// engine and services are reused unchanged.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>The composed services, available to the whole UI.</summary>
        public static AppServices Services { get; private set; }

        private DispatcherTimer _licenseSyncTimer;
        private DispatcherTimer _updateTimer;
        private DispatcherTimer _trialWatchdog;
        private bool _updateDialogOpen;
        private bool _accessBlocked;
        private MainWindow _shell;
        private bool _timersStarted;
        private bool _companyChangeHooked;
        private bool _rebuildingShell;

        protected override void OnStartup(StartupEventArgs e)
        {
            // A harness that creates an App and pumps the dispatcher (or shows a MessageBox) makes WPF run
            // this queued startup inside the test process — which would open the LIVE database, migrate it
            // and show the sign-in window (it happened on 2026-11-25). Never start the real app in a test host.
            if (OptiPaie.Desktop.Composition.CompositionRoot.IsTestHost)
            {
                return;
            }

            // Install last-resort crash capture FIRST, so any failure during startup,
            // composition, or later navigation is written to disk (see Common/CrashLog).
            CrashLog.Install(this);
            CrashLog.Breadcrumb("OnStartup");

            // Every dialog fits the screen (its bottom buttons were cut on a 1366 x 768 screen).
            OptiPaie.Desktop.Behaviors.DialogChrome.InstallForAllWindows();

            // CRITICAL: drive shutdown EXPLICITLY. With the WPF default (OnLastWindowClose) the
            // process dies the instant a login/activation dialog closes while it is the only open
            // window — before MainWindow exists — so a correct sign-in silently closed the app
            // (the v1.26 production crash). The main window's own close triggers Shutdown() via
            // Shell_Closed. See OptiPaie.Services.Auth.AppShellPolicy + LoginFlowTests.
            ShutdownMode = AppShellPolicy.ShutdownModeDuringGate == AppShutdownMode.OnExplicitShutdown
                ? ShutdownMode.OnExplicitShutdown
                : ShutdownMode.OnLastWindowClose;

            // Force modern TLS for every outbound HTTPS call (Supabase activation, GitHub
            // updates). .NET Framework can otherwise negotiate only TLS 1.0/1.1, which
            // Supabase/Cloudflare reject — the handshake then throws and was being reported
            // to the user as a bogus "Aucune connexion Internet" during activation.
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; }
            catch (Exception ex) { OptiPaie.Desktop.Common.CrashLog.Breadcrumb("TLS 1.2 non activable: " + ex.Message); }
            // TLS 1.3 is unavailable on older Windows (e.g. 7); best-effort, the TLS 1.2 line above suffices there.
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls13; }
            catch (Exception ex) { OptiPaie.Desktop.Common.CrashLog.Breadcrumb("TLS 1.3 non activable: " + ex.Message); }

            base.OnStartup(e);

            // Fail fast with a CLEAR message if the install is INCOMPLETE (a required runtime
            // assembly is missing next to the exe — e.g. after an interrupted update, the class of
            // failure behind the 1.29.0 Newtonsoft.Json crash). Better than the cryptic
            // "Erreur d'initialisation" that a missing DLL otherwise produces deep in composition.
            if (!EnsureRuntimeIntegrity())
            {
                return;
            }

            // NOTE: this QuestPDF version predates the community-licence API
            // (Settings.License / LicenseType were introduced in QuestPDF 2023.4+),
            // so no runtime licence call is required — this build is MIT-licensed.

            // Register the bundled IBM Plex faces with QuestPDF so printed documents share
            // the on-screen type identity on any machine. Must run before any PDF is built.
            Documents.PdfFonts.Register();

            try
            {
                Services = CompositionRoot.Build();

                // Route technical error detail to the journal (Dialogs.ErrorWithLog) instead of the screen.
                OptiPaie.Desktop.Common.Dialogs.Logger = Services.Logger;

                string language = Services.Settings.GetLanguage();
                if (string.IsNullOrWhiteSpace(language))
                {
                    language = AppConstants.DefaultLanguage;
                }

                Services.Localization.SetLanguage(language);

                // WPF binding StringFormat ignores the thread culture and formats via each
                // element's Language (default en-US), so amounts/dates showed US-style
                // ("60,000.00 DA"). Make elements inherit the app culture so numbers and
                // dates read the Algerian way ("60 000,00 DA", dd/MM/yyyy). Format only.
                try
                {
                    System.Windows.FrameworkElement.LanguageProperty.OverrideMetadata(
                        typeof(System.Windows.FrameworkElement),
                        new System.Windows.FrameworkPropertyMetadata(
                            System.Windows.Markup.XmlLanguage.GetLanguage(
                                Services.Localization.CurrentCulture.IetfLanguageTag)));
                }
                catch { /* already overridden — ignore */ }

                // Bridge the localization service to data binding so {loc:Loc ...} text
                // resolves for the active language and updates live on a language switch.
                Localization.TranslationSource.Instance.Attach(Services.Localization);

                // Apply the saved colour theme (light/dark) before any window is shown.
                bool darkTheme = string.Equals(Services.Settings.Get("Ui.Theme", "light"), "dark", StringComparison.OrdinalIgnoreCase);
                ThemeManager.Apply(darkTheme);
            }
            catch (OptiPaie.Common.Configuration.DataPathException dpe)
            {
                // Data directory is on a network share/UNC: show the bilingual, non-technical
                // warning (its own .Message) and refuse to start, rather than risking corruption.
                CrashLog.Fatal("Démarrage refusé : base de données sur un emplacement réseau", dpe);
                MessageBox.Show(dpe.Message, "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(-1);
                return;
            }
            catch (Exception ex)
            {
                // Consistent with the other fatal catches: persist the full technical detail to the
                // crash log and show the bilingual, log-pointing message — never the raw .NET text.
                CrashLog.Fatal("Composition/initialisation au démarrage", ex);
                MessageBox.Show(StartupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
                return;
            }

            // 1.54.0: this PC joined a company. No licence, no account, no password of its own: the
            // administrator allowed this PC, and his permissions for this user are the only rule.
            if (Services.OnlineMember != null)
            {
                OpenOnline();
                return;
            }

            // Migration / backfill: a machine already activated under an OLDER version has a
            // stored license but no "activated" marker yet. Recognise it as activated so this
            // update never asks such a paying customer to re-enter their license.
            if (Services.Licensing.HasStoredLicense)
            {
                Services.ActivationState.MarkActivated();
            }

            // 1.62.0 (RULE 3): « must change password » marks written by older versions and never shown before 1.61.0
            // are forgotten once, so an update never stops anyone at opening with a question he was never asked.
            try { Services.Users.ForgetOldPasswordChangeRequests(); }
            catch (Exception ex) { CrashLog.Breadcrumb("old password-change marks not cleared: " + ex.Message); }

            // Activation gate: license checked only until the poste is activated; afterwards it
            // opens on the trusted marker and never re-asks for the license.
            if (!EnsureAccess())
            {
                CrashLog.Breadcrumb("access/activation gate not passed at startup -> exit");
                Shutdown();
                return;
            }

            // First launch after the permission system: make sure an OWNER is established BEFORE
            // anything else. An activated install from before this update has its existing account
            // adopted in place (password preserved); an install with real data but no account walks
            // through creating one. The business data is never touched. Runs AFTER the activation
            // gate (so a freshly-activated account exists to adopt) and BEFORE demo seeding (so a
            // trial is never forced to create an owner). If it cannot complete, the app refuses to
            // open with a restricted view — it shows a bilingual error and leaves the DB unchanged.
            if (!EnsureOwnerEstablished())
            {
                CrashLog.Breadcrumb("owner setup not completed at startup -> exit (database left unchanged)");
                Shutdown();
                return;
            }

            // Demo experience: on a trial with an empty database, fill it with a realistic
            // Algerian sample dataset so every screen demonstrates the product immediately.
            // Never runs for a licensed install or a database that already has data.
            SeedDemoDataIfTrial();

            // Single sign-in gate → single path to the main window. Cold start and post-signout
            // both converge here, and any exception is shown (not a silent process kill).
            try
            {
                if (AuthenticateIfNeeded())
                {
                    // Recovery backfill: an owner account created before the recovery screen existed
                    // has no code — issue one and show it ONCE, now that the owner just signed in.
                    OfferRecoveryBackfill();

                    // Company gate: pick / create the active company BEFORE any data screen. A
                    // multi-company install never auto-opens one silently; nothing is loaded until
                    // a company is chosen. Closing the gate without a choice does not open the app.
                    if (!EnsureCompanySelected())
                    {
                        CrashLog.Breadcrumb("no company selected at startup -> exit");
                        Shutdown();
                        return;
                    }

                    HookCompanyChange();
                    ShowMainShell();
                }
                else
                {
                    CrashLog.Breadcrumb("sign-in cancelled at startup -> exit");
                    Shutdown();
                }
            }
            catch (Exception ex)
            {
                CrashLog.Fatal("Startup sign-in flow", ex);
                MessageBox.Show(StartupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
            }
        }

        private void OpenOnline()
        {
            try
            {
                if (Services.Session.Current == null || !Services.Session.Current.IsActive)
                {
                    OnlineClosed();
                    return;
                }

                OnlineUi.StartMember(Services, OnlineClosed);
                if (!MemberPasswordOk())
                {
                    CrashLog.Breadcrumb("online user did not open with his password -> exit");
                    Shutdown();
                    return;
                }

                if (!EnsureCompanySelected())
                {
                    Shutdown();
                    return;
                }

                HookCompanyChange();
                ShowMainShell();
            }
            catch (Exception ex)
            {
                CrashLog.Fatal("Online start", ex);
                MessageBox.Show(StartupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
            }
        }

        /// <summary>
        /// 1.61.1 — an online user's PC opens only with HIS password, kept on this PC (never at the office). The first time,
        /// and after the administrator pressed « Réinitialiser le mot de passe », he chooses one (the old one is not asked).
        /// The line runs first for a few seconds so that a reset made while this PC was off is already here.
        /// </summary>
        private bool MemberPasswordOk()
        {
            OptiPaie.Services.Online.OnlineMember member = Services.OnlineMember;
            DateTime until = DateTime.UtcNow.AddSeconds(6);
            while (!member.UpToDate && DateTime.UtcNow < until) System.Threading.Thread.Sleep(100);

            Core.Entities.User me = Services.Users.Get(member.UserId) ?? Services.Session.Current;
            string name = string.IsNullOrWhiteSpace(me.FullName) ? me.Username : me.FullName;
            var step = OptiPaie.Services.Online.OnlineMember.NextPasswordStep(member.HasOwnPassword, member.OwnPasswordStamp, me.MustChangePassword, me.Salt);
            if (step == OptiPaie.Services.Online.OnlineMember.PasswordStep.SignIn)
            {
                var signIn = new MemberSignInWindow(member, name);
                ApplyFlowDirection(signIn);
                return signIn.ShowDialog() == true;
            }

            // 1.62.0: FIRST the username and password the administrator gave him (when this PC holds their check: always
            // with an office on 1.62.0 or later; an older office sends none, and he chooses his own as in 1.61).
            DateTime wait = DateTime.UtcNow.AddSeconds(15);
            while (!member.HasGivenPassword(me.Salt) && member.Connected && DateTime.UtcNow < wait) System.Threading.Thread.Sleep(200);
            if (member.HasGivenPassword(me.Salt))
            {
                var given = new MemberSignInWindow(member, name, given: true);
                ApplyFlowDirection(given);
                if (given.ShowDialog() != true) return false;
            }

            var choose = new ChangePasswordWindow(member, me.Salt, choose: true,
                afterReset: step == OptiPaie.Services.Online.OnlineMember.PasswordStep.ChooseAfterReset);
            ApplyFlowDirection(choose);
            return choose.ShowDialog() == true;
        }

        /// <summary>The administrator ended the access: the copy is deleted from this PC.</summary>
        private void OnlineClosed()
        {
            if (_shell != null)
            {
                _shell.Closed -= Shell_Closed;
                _shell.Close();
                _shell = null;
            }

            OptiPaie.Services.Online.OnlineMember.Forget(Services.HomeDirectory);
            MessageBox.Show(OptiPaie.Desktop.Localization.TranslationSource.Instance["Online_Closed"], "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
        }

        /// <summary>Opens the program again (a PC that just joined, or whose permissions changed).</summary>
        public void Restart()
        {
            System.Diagnostics.Process.Start(System.Reflection.Assembly.GetExecutingAssembly().Location);
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            Services?.OnlineMember?.Dispose();
            Services?.OnlineHost?.Dispose();
            base.OnExit(e);
        }

        /// <summary>
        /// Builds and shows a FRESH main window — the single place the app is opened, used by
        /// both cold start and post-signout so the two paths cannot diverge. The main window's
        /// own close drives an explicit app shutdown (ShutdownMode is OnExplicitShutdown).
        /// </summary>
        private void ShowMainShell()
        {
            var window = new MainWindow();
            _shell = window;
            MainWindow = window;
            ApplyFlowDirection(window);
            window.Closed += Shell_Closed;
            window.Show();
            CrashLog.Breadcrumb("main shell shown");

            if (!_timersStarted)
            {
                _timersStarted = true;
                if (Services.OnlineMember != null)
                {
                    StartUpdateChecks();
                    WarmAttendanceScreen();
                    return;
                }

                OnlineUi.StartHost(Services);
                StartBackgroundLicenseSync();
                StartUpdateChecks();
                StartTrialWatchdog();
                WarmAttendanceScreen();
                CheckLoanLedger();
                // 1.71.0 — the fingerprint devices are read by themselves: now, then every 15 minutes, off the main
                // thread (the office PC only: an online member's PC never reads a device by itself).
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(() => { try { OptiPaie.Desktop.Composition.PointageSync.Start(Services); } catch (Exception ex) { Services?.Logger?.Error("Pointage sync start", ex); } }));
            }
        }

        /// <summary>
        /// 1.51.0 - the rollback guard. If payslips were made with an older program after this file was
        /// upgraded (a customer went back without restoring the backup), the loans are put back in line
        /// from those payslips' repayment rows BEFORE any month is run, and one plain sentence says so.
        /// The month run and every loan calculation check again by themselves (LoanService).
        /// </summary>
        private void CheckLoanLedger()
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
            {
                try
                {
                    if (Services == null) return;
                    OptiPaie.Core.Dtos.LedgerRepairResult r = Services.Loans.EnsureLedgerInLine();
                    if (r.Applied && r.Fixes > 0)
                        OptiPaie.Desktop.Common.Dialogs.Info(OptiPaie.Desktop.Localization.TranslationSource.Instance["Loan_LedgerRepairedMsg"]);
                }
                catch (Exception ex)
                {
                    Services?.Logger?.Error("Loan ledger check at start", ex);
                }
            }));
        }

        /// <summary>
        /// Absorbs the one-time realization cost of the attendance matrix (its visual tree + resources,
        /// the per-day DataTemplate parse, and the first DataGrid/render JIT) by rendering the real view
        /// ONCE off-screen at idle, right after the shell appears — so the user's first open is WARM
        /// (~20 ms) instead of paying ~0.6 s then. Pure startup/screen layer: it uses a BARE view model
        /// (no <c>OnActivated</c>, so NO data is read and NO number is computed), renders to a throwaway
        /// bitmap and discards everything. Best-effort; a failure is a breadcrumb, never a crash.
        /// </summary>
        private void WarmAttendanceScreen()
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() =>
                {
                    try
                    {
                        if (Services == null) return;
                        var vm = new ViewModels.Attendance.AttendanceMatrixViewModel(Services);
                        var view = new Views.AttendanceMatrixView { DataContext = vm }; // triggers BuildColumns (parse+cache)
                        view.Measure(new Size(1400, 850));
                        view.Arrange(new Rect(0, 0, 1400, 850));
                        view.UpdateLayout();
                        var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(
                            1400, 850, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                        rtb.Render(view); // JITs the DataGrid/template-column realization + first render
                    }
                    catch (Exception ex)
                    {
                        CrashLog.Breadcrumb("Attendance warm skipped: " + ex.Message);
                    }
                }));
        }

        private void Shell_Closed(object sender, EventArgs e)
        {
            // Only a genuine user close of the CURRENT shell exits the app. During signout the
            // handler is detached before the old shell is closed, so a rebuild never exits.
            if (ReferenceEquals(sender, _shell))
            {
                CrashLog.Breadcrumb("main window closed by user -> shutdown");
                Shutdown();
            }
        }

        private static string StartupErrorText()
        {
            return "حدث خطأ تقني. تم تسجيل التفاصيل في:\n" + CrashLog.Directory +
                   "\n\nUne erreur technique est survenue. Détails enregistrés dans le dossier ci-dessus.";
        }

        /// <summary>
        /// Verifies the app folder contains the runtime assemblies loaded at startup. If any is
        /// missing (an interrupted / partial install — the class of failure behind the 1.29.0
        /// Newtonsoft.Json crash), shows a CLEAR bilingual message naming the file and directing
        /// to reinstall / contact support, then shuts down — instead of a cryptic crash deep in
        /// composition. Returns true when the install is complete.
        /// </summary>
        private static string RepairMarkerPath
        {
            get { return System.IO.Path.Combine(System.IO.Path.GetTempPath(), "OptiPaiePRO-Update", "repair-attempted.marker"); }
        }

        private bool EnsureRuntimeIntegrity()
        {
            System.Collections.Generic.IReadOnlyList<string> missing =
                RuntimeIntegrity.MissingCriticalFiles(AppDomain.CurrentDomain.BaseDirectory);
            if (missing.Count == 0)
            {
                TryClearRepairMarker(); // if we had just repaired, it worked — reset the guard
                return true;
            }

            CrashLog.Breadcrumb("incomplete install - missing runtime file(s): " + string.Join(", ", missing));

            bool repairAlreadyTried = SafeFileExists(RepairMarkerPath);
            string productCode = OptiPaie.Desktop.Common.AppRepair.FindProductCode();

            // Repair already attempted and STILL broken, OR the app was not installed via our MSI
            // (nothing msiexec can repair) → the plain "contact support" fallback, then exit.
            if (repairAlreadyTried || string.IsNullOrEmpty(productCode))
            {
                TryClearRepairMarker();
                ShowRepairDialog(true);
                Shutdown(-1);
                return false;
            }

            // Offer the single « إصلاح » button. On confirm, a detached helper waits for this app
            // to exit, runs a visible elevated repair from the Installer cache, then reopens the app.
            if (ShowRepairDialog(false))
            {
                TryWriteRepairMarker();
                InstallerLauncher.LaunchRepairAndExit(productCode, null); // detached; calls Environment.Exit
                return false;
            }

            Shutdown(-1); // user declined the repair
            return false;
        }

        private bool ShowRepairDialog(bool fallback)
        {
            var window = new RepairWindow(fallback);
            ApplyFlowDirection(window);
            window.ShowDialog();
            return window.RepairRequested;
        }

        private static bool SafeFileExists(string path)
        {
            try { return System.IO.File.Exists(path); } catch { return false; }
        }

        private static void TryWriteRepairMarker()
        {
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(RepairMarkerPath));
                System.IO.File.WriteAllText(RepairMarkerPath, "1");
            }
            catch { /* best effort */ }
        }

        private static void TryClearRepairMarker()
        {
            try { if (System.IO.File.Exists(RepairMarkerPath)) System.IO.File.Delete(RepairMarkerPath); }
            catch { /* best effort */ }
        }

        /// <summary>
        /// The blocking company gate, run BEFORE any data screen. Decides purely from how many
        /// companies exist (see <see cref="CompanySelectionPolicy"/>):
        /// <list type="bullet">
        /// <item>exactly one → enter it directly (no screen, no question, no click);</item>
        /// <item>several → a blocking picker (click a company to open it — no "validate" button);</item>
        /// <item>none → the same screen, offering to create the first company.</item>
        /// </list>
        /// Returns true only once a company is active. Nothing else is loaded until it does, so a
        /// data screen is never shown without an active company. Closing the gate without a choice
        /// returns false — the caller then exits rather than opening the app.
        /// </summary>
        private bool EnsureCompanySelected()
        {
            System.Collections.Generic.IReadOnlyList<Core.Entities.Company> companies = Services.Companies.GetAll();

            if (CompanySelectionPolicy.Decide(companies.Count) == CompanyStartupAction.EnterDirect)
            {
                // Exactly one company — open it directly, with no UI at all.
                Services.CompanyContext.Active = companies[0];
                return true;
            }

            // None (create the first) or several (choose) — a blocking screen the user cannot bypass.
            var viewModel = new CompanySelectionViewModel(Services);
            var window = new CompanySelectionWindow { DataContext = viewModel };
            ApplyFlowDirection(window);
            viewModel.CloseRequested = () => { try { window.DialogResult = true; } catch { window.Close(); } };
            window.ShowDialog();

            return Services.CompanyContext.ActiveId > 0;
        }

        /// <summary>Subscribes ONCE to header company switches so each one rebuilds the shell.</summary>
        private void HookCompanyChange()
        {
            if (_companyChangeHooked)
            {
                return;
            }

            _companyChangeHooked = true;
            Services.CompanyContext.ActiveChanged += OnHeaderCompanyChanged;
        }

        private void OnHeaderCompanyChanged(object sender, EventArgs e)
        {
            // Only a genuine header switch on a LIVE shell rebuilds. Company changes made before the
            // shell exists (the startup/signout gate) or during an in-progress rebuild are ignored.
            if (_shell == null || _rebuildingShell)
            {
                return;
            }

            _rebuildingShell = true; // coalesce re-entrancy; cleared when the rebuild completes
            // Defer: closing the shell from inside the header ComboBox's own selection event is
            // unsafe, so let that update finish first, then swap the shell.
            Dispatcher.BeginInvoke(new Action(RebuildShellForCompanyChange));
        }

        /// <summary>
        /// Changing the active company reloads EVERYTHING: every other open window is closed and a
        /// FRESH shell is built (new view models), so no screen keeps a byte of the previous
        /// company's data. There is no cache to leak between companies.
        /// </summary>
        private void RebuildShellForCompanyChange()
        {
            try
            {
                CrashLog.Breadcrumb("company changed -> full shell rebuild (no residual cache)");

                // Close every other open window so nothing keeps the previous company's data.
                foreach (Window w in Application.Current.Windows.OfType<Window>().ToList())
                {
                    if (!ReferenceEquals(w, _shell))
                    {
                        try { w.Close(); } catch { /* a window refusing to close must not block the rebuild */ }
                    }
                }

                // Tear down the current shell WITHOUT exiting the process (detach close->shutdown),
                // then build a brand-new one: new ShellViewModel, new module view models, no stale state.
                MainWindow oldShell = _shell;
                if (oldShell != null)
                {
                    oldShell.Closed -= Shell_Closed;
                    _shell = null;
                    oldShell.Close();
                }

                // Defensive: if the change left no valid active company (e.g. the active company was
                // just deleted, or all companies were removed), re-run the gate instead of building a
                // shell with no company — which would throw in Navigate. The gate re-picks or offers
                // to create one; if the user declines, exit cleanly rather than crash.
                if (Services.CompanyContext.ActiveId <= 0 && !EnsureCompanySelected())
                {
                    CrashLog.Breadcrumb("no company after change -> exit");
                    Shutdown();
                    return;
                }

                ShowMainShell();
            }
            catch (Exception ex)
            {
                CrashLog.Fatal("Company-change shell rebuild", ex);
                MessageBox.Show(StartupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
            }
            finally
            {
                _rebuildingShell = false;
            }
        }

        /// <summary>
        /// First-launch-after-upgrade OWNER establishment. Classifies the installation and either
        /// adopts the existing account as owner (silently, password preserved), walks the customer
        /// through creating one (the data-but-no-account case), or does nothing. Returns true to
        /// proceed. Returns FALSE only when the owner could not be established — the caller then
        /// exits WITHOUT opening a restricted view; the business data is never touched either way.
        /// </summary>
        private bool EnsureOwnerEstablished()
        {
            OwnerSetupService setup = Services.OwnerSetup;
            if (setup == null)
            {
                return true; // defensive: never block startup on a wiring gap
            }

            try
            {
                switch (setup.DecideAction())
                {
                    case OwnerSetupAction.AdoptExistingAccount:
                        setup.AdoptExistingAccount(); // silent: the existing account IS the owner
                        return true;

                    case OwnerSetupAction.CreateOwnerRequired:
                        // 1.63.0: data but no account (a customer who activated before accounts existed and
                        // stayed on 1.39/1.40). His program opened straight on the main screen; after an update
                        // it opens exactly the same way. The owner account is OFFERED in the menu
                        // (« Créer le compte propriétaire »), never forced at opening.
                        CrashLog.Breadcrumb("data without an owner account: opens as before; owner account offered in the menu");
                        return true;

                    default:
                        return true; // None
                }
            }
            catch (Exception ex)
            {
                // Never open with an empty or restricted view of existing data on a setup failure.
                CrashLog.Fatal("Owner setup (first launch after update)", ex);
                MessageBox.Show(OwnerSetupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>
        /// Shows the blocking owner-creation wizard. Returns true only once the owner has actually
        /// been created (and the recovery code acknowledged) — a cancelled wizard leaves the install
        /// unchanged and returns false, so the app exits rather than opening unprotected data.
        /// </summary>
        private bool RunOwnerSetupWizard(OwnerSetupService setup, bool optional = false)
        {
            var viewModel = new OwnerSetupViewModel(Services) { Optional = optional };
            var window = new OwnerSetupWindow { DataContext = viewModel };
            ApplyFlowDirection(window);
            viewModel.CloseRequested = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
            window.ShowDialog();
            return setup.IsOwnerEstablished;
        }

        /// <summary>
        /// 1.63.0: « Créer le compte propriétaire » from the menu, for an installation with data but no account.
        /// Optional: closing the window changes nothing. Returns true once the owner exists.
        /// </summary>
        public bool CreateOwnerAccountFromMenu()
        {
            OwnerSetupService setup = Services.OwnerSetup;
            if (setup == null || Services.OnlineMember != null || setup.DecideAction() != OwnerSetupAction.CreateOwnerRequired) return false;
            try { return RunOwnerSetupWizard(setup, optional: true); }
            catch (Exception ex) { CrashLog.Breadcrumb("owner account from the menu failed: " + ex.Message); return false; }
        }

        /// <summary>
        /// Backfills and shows the one-time recovery code when the OWNER just signed in and has none
        /// yet (an account created before the recovery screen existed). Shown ONLY to the owner
        /// principal (owner signed in, no local user seated) — a local user must never see the
        /// owner's code. Never throws; a failure is a breadcrumb, never a crash.
        /// </summary>
        private void OfferRecoveryBackfill()
        {
            try
            {
                if (Services.OwnerSetup == null)
                {
                    return;
                }

                // 1.63.0: only right after the owner TYPED his password on the sign-in screen - never when the
                // program reopens on its own, so an update never puts a window in front of the main screen.
                if (!_signInScreenUsedNow)
                {
                    return;
                }

                bool ownerIsPrincipal =
                    Services.CustomerAccount != null && Services.CustomerAccount.IsSignedIn &&
                    (Services.Session == null || !Services.Session.IsAuthenticated);
                if (!ownerIsPrincipal)
                {
                    return;
                }

                string code = Services.OwnerSetup.BackfillRecoveryCodeIfMissing();
                if (string.IsNullOrEmpty(code))
                {
                    return;
                }

                var viewModel = new ViewModels.RecoveryCodeViewModel(code);
                var window = new RecoveryCodeWindow { DataContext = viewModel };
                ApplyFlowDirection(window);
                viewModel.CloseRequested = () => { try { window.DialogResult = true; } catch { window.Close(); } };
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                CrashLog.Breadcrumb("Recovery backfill skipped: " + ex.Message);
            }
        }

        private static string OwnerSetupErrorText()
        {
            return "تعذّر إعداد حساب المالك. لم يتمّ تعديل بياناتك. التفاصيل في:\n" + CrashLog.Directory +
                   "\n\nLa configuration du compte propriétaire a échoué. Vos données n'ont pas été modifiées.";
        }

        /// <summary>
        /// Seeds the demo dataset when the app is running on the trial AND the database is
        /// empty (a fresh demo install). A licensed install, or any database that already
        /// contains data, is left completely untouched. Failures never block startup.
        /// </summary>
        private void SeedDemoDataIfTrial()
        {
            try
            {
                if (Services.Access.Evaluate().State != AccessState.Trial)
                {
                    return;
                }

                var seeder = new OptiPaie.Services.DemoDataSeeder(
                    Services.Companies, Services.Employees, Services.Contracts, Services.Attendance,
                    Services.Leave, Services.Loans, Services.Assets, Services.Training,
                    Services.Certificates, Services.Performance);

                // Activate the demo company as soon as it is created, so every audited seed action
                // is attributed to it and shows up in the activity journal — the sales demo must
                // never open with an empty journal. The company gate later confirms this same
                // (single) company, so no picker is shown.
                seeder.CompanyActivated = id =>
                {
                    Core.Entities.Company company = Services.Companies.Get(id);
                    if (company != null)
                    {
                        Services.CompanyContext.Active = company;
                    }
                };

                // Ensure the Algerian demo is present in trial mode: seeds on an empty DB, and
                // replaces any leftover (non-demo) data so the demo always shows.
                seeder.EnsureDemo();
            }
            catch
            {
                // Seeding demo data must never prevent the app from opening.
            }
        }

        /// <summary>
        /// Signs out and returns to the SINGLE sign-in screen — never closes the app. The
        /// license AND the local account are kept, so signing back in never re-asks for the
        /// license key. Converges with startup: on success a FRESH main window is built via
        /// the same <see cref="ShowMainShell"/> used at cold start.
        /// </summary>
        public void SignOut()
        {
            if (Services == null)
            {
                return;
            }

            CrashLog.Breadcrumb("SignOut");

            // End both principals but keep the license and the local account intact.
            Services.Session.Current = null;
            Services.CustomerAccount.SignOut();

            // Close the current shell WITHOUT exiting the process: detach the close->shutdown
            // handler first (ShutdownMode is OnExplicitShutdown, so no window = no auto-exit).
            MainWindow oldShell = _shell;
            if (oldShell != null)
            {
                oldShell.Closed -= Shell_Closed;
                _shell = null;
                oldShell.Close();
            }

            try
            {
                if (AuthenticateIfNeeded() && (Services.Access.Evaluate().CanUseApp || EnsureAccess()))
                {
                    OfferRecoveryBackfill();

                    // Re-run the company gate on a fresh sign-in: a different user must not inherit
                    // the previous session's company, and a multi-company install re-picks explicitly.
                    if (!EnsureCompanySelected())
                    {
                        CrashLog.Breadcrumb("no company selected after signout -> exit");
                        Shutdown();
                        return;
                    }

                    HookCompanyChange();
                    ShowMainShell();
                }
                else
                {
                    CrashLog.Breadcrumb("sign-in cancelled after signout -> exit");
                    Shutdown();
                }
            }
            catch (Exception ex)
            {
                CrashLog.Fatal("SignOut sign-in flow", ex);
                MessageBox.Show(StartupErrorText(), "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(-1);
            }
        }

        /// <summary>
        /// The single authentication gate. Shows the ONE unified login screen only when a
        /// sign-in is actually needed (owner account signed out, or the local login gate is on
        /// with no active session). Returns true once an authenticated principal exists — the
        /// owner account (email) OR a local user (username), auto-detected on the same screen.
        /// A remembered local user is restored silently first.
        /// </summary>
        private bool AuthenticateIfNeeded()
        {
            // 1.61.0: after an administrator reset the user chooses his own password before anything opens. « Se
            // déconnecter » in that window brings back the sign-in screen; nothing opens with the temporary one.
            while (true)
            {
                if (!AuthenticateOnce()) return false;
                if (OwnPasswordChosen()) return true;
                Services.Session.Current = null;
                try { Services.Settings.Set(LoginViewModel.RememberedUserKey, string.Empty); } catch { /* the sign-in screen comes back anyway */ }
                CrashLog.Breadcrumb("forced password change not done -> back to sign-in");
                if (!Services.Users.IsLoginRequired()) return true; // no sign-in on this PC: nothing to protect with a password
            }
        }

        /// <summary>1.62.0: true only while the user has just TYPED his password on the sign-in screen.</summary>
        private bool _passwordTypedNow;

        /// <summary>
        /// True unless the signed-in local user still has the password the administrator gave him and refused to choose his own.
        /// 1.62.0: asked ONLY right after he typed that password on the sign-in screen — never when the program reopens on
        /// its own (« Rester connecté »), so an update never stops a customer at opening.
        /// </summary>
        private bool OwnPasswordChosen()
        {
            if (!_passwordTypedNow) return true;
            Core.Entities.User signedIn = Services.Session?.Current;
            if (signedIn == null) return true;
            Core.Entities.User now = Services.Users.Get(signedIn.Id);
            if (now == null || !now.MustChangePassword) return true;
            var window = new ChangePasswordWindow(Services, now.Id, forced: true);
            ApplyFlowDirection(window);
            return window.ShowDialog() == true;
        }

        /// <summary>1.63.0: true only when the sign-in screen (or the licence-key escape) was used in this pass.</summary>
        private bool _signInScreenUsedNow;

        private bool AuthenticateOnce()
        {
            _passwordTypedNow = false;
            _signInScreenUsedNow = false;
            TryRestoreRememberedUser();

            ICustomerAccountService account = Services.CustomerAccount;
            bool ownerNeedsSignin = account != null && account.HasAccount && !account.IsSignedIn;
            bool localGateOn = Services.Users.IsLoginRequired();
            bool haveLocalSession = Services.Session != null && Services.Session.IsAuthenticated;

            if (!ownerNeedsSignin && (!localGateOn || haveLocalSession))
            {
                return true;
            }

            // Loop so the permanent « الدخول بمفتاح الترخيص » escape can bounce to the activation
            // screen and back without ever stranding the user. Every turn waits on a user action.
            while (true)
            {
                var viewModel = new LoginViewModel(Services);
                var window = new LoginWindow { DataContext = viewModel };
                ApplyFlowDirection(window);
                viewModel.CloseRequested = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
                window.ShowDialog();

                // 1.62.0: the « choose your own password » question comes only right after a typed password.
                _passwordTypedNow = viewModel.LocalUserTypedPassword;

                if (IsAuthenticated())
                {
                    _signInScreenUsedNow = true;
                    return true;
                }

                if (viewModel.ActivationRequested)
                {
                    // Owner recovery: re-activating with the license key re-creates the account
                    // with a new password and signs it in — so a forgotten password is never a
                    // lock-out. If it worked, proceed; otherwise re-show the login screen.
                    ShowActivationScreen();
                    if (IsAuthenticated())
                    {
                        _signInScreenUsedNow = true;
                        return true;
                    }
                    continue;
                }

                // The user closed the login without signing in and without asking for activation.
                return false;
            }
        }

        /// <summary>
        /// Shows the activation screen UNCONDITIONALLY (unlike <see cref="EnsureAccess"/>, which
        /// skips it when the license is already valid). Reached from the login screen's permanent
        /// license-key escape so an owner who forgot their password can re-activate and regain
        /// access even on an already-activated poste.
        /// </summary>
        private void ShowActivationScreen()
        {
            string knownEmail = Services.CustomerAccount != null && Services.CustomerAccount.HasAccount
                ? Services.CustomerAccount.Email
                : null;
            var viewModel = new ActivationViewModel(Services, ActivationMode.Activate, knownEmail);
            var window = new ActivationWindow { DataContext = viewModel };
            ApplyFlowDirection(window);
            viewModel.CloseRequested = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
            window.ShowDialog();
        }

        /// <summary>True when either principal is established: the owner session or a local user.</summary>
        private bool IsAuthenticated()
        {
            bool owner = Services.CustomerAccount != null && Services.CustomerAccount.IsSignedIn;
            bool local = Services.Session != null && Services.Session.IsAuthenticated;
            return owner || local;
        }

        /// <summary>
        /// "Remember me": silently restores a previously-remembered local user (still active)
        /// so the login screen is skipped. Never throws — any issue just falls through to login.
        /// </summary>
        private void TryRestoreRememberedUser()
        {
            try
            {
                if (Services.Session != null && Services.Session.IsAuthenticated) return;
                if (!Services.Users.IsLoginRequired()) return;

                string remembered = Services.Settings.Get(LoginViewModel.RememberedUserKey, null);
                if (string.IsNullOrWhiteSpace(remembered)) return;

                Core.Entities.User user = Services.Users.GetAll()
                    .FirstOrDefault(u => u.IsActive &&
                        string.Equals(u.Username, remembered, StringComparison.OrdinalIgnoreCase));
                if (user != null)
                {
                    Services.Session.Current = user;
                }
            }
            catch
            {
                // A failed auto-restore must never block the login screen.
            }
        }

        /// <summary>
        /// Enforces the 48-hour trial while the app runs: every 5 minutes it re-checks
        /// access, and the moment the trial lapses (with no license) it blocks the app,
        /// shows the activation window with the support contact, and closes if the user
        /// still cannot proceed. A licensed app is unaffected.
        /// </summary>
        private void StartTrialWatchdog()
        {
            _trialWatchdog = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _trialWatchdog.Tick += (s, e) => EnforceAccessStillValid();
            _trialWatchdog.Start();
        }

        private void EnforceAccessStillValid()
        {
            if (_accessBlocked || Services == null)
            {
                return;
            }

            // An already-activated poste is never hard-blocked mid-session by a local
            // re-verification issue; server-confirmed expiry / revocation are surfaced by the
            // background sync, not by tearing the app down at runtime.
            if (FirstScreenPolicy.Decide(ReadTraces()) == FirstScreen.None)
            {
                return;
            }

            _accessBlocked = true;
            _trialWatchdog?.Stop();

            // The trial lapsed mid-session — require activation before continuing.
            bool restored = EnsureAccess();
            if (restored)
            {
                _accessBlocked = false;
                _trialWatchdog?.Start();
                return;
            }

            MessageBox.Show(
                OptiPaie.Desktop.Localization.ServiceText.Show("Votre essai gratuit de 48 heures est terminé. Veuillez activer une licence pour continuer."),
                "OptiPaie PRO", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown();
        }

        /// <summary>
        /// Checks for updates at startup and every 24 hours. Only active when an
        /// update source (version.json / GitHub) is configured; otherwise a no-op.
        /// </summary>
        private void StartUpdateChecks()
        {
            if (Services.Update == null || !Services.Update.IsSupported)
            {
                return;
            }

            RunUpdateCheck();

            _updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(24) };
            _updateTimer.Tick += (s, e) => RunUpdateCheck();
            _updateTimer.Start();
        }

        private async void RunUpdateCheck()
        {
            try
            {
                AppUpdateCheck check = await Services.Update.CheckForUpdatesAsync(CancellationToken.None);
                if (check.UpdateAvailable)
                {
                    ShowUpdateDialog(check);
                }
            }
            catch (Exception ex)
            {
                // A background check must never crash the app — but log it (not silently
                // swallow), so a real failure is visible in the breadcrumbs, not hidden.
                CrashLog.Breadcrumb("Update check skipped: " + ex.Message);
            }
        }

        /// <summary>Shows the update dialog. Dismissing it (even a « mandatory » one) never closes or limits the app.</summary>
        public void ShowUpdateDialog(AppUpdateCheck check)
        {
            if (_updateDialogOpen || MainWindow == null)
            {
                return;
            }

            _updateDialogOpen = true;
            bool proceed = false;

            // Defensive: a failure building/showing the dialog must never crash the app
            // (this is where a read-only-binding bug used to throw and be swallowed silently).
            try
            {
                var viewModel = new UpdateViewModel(Services, check);
                var window = new UpdateWindow { DataContext = viewModel, Owner = MainWindow };
                ApplyFlowDirection(window);
                viewModel.CloseRequested = ok =>
                {
                    proceed = ok;
                    try { window.DialogResult = ok; } catch { window.Close(); }
                };
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                CrashLog.Breadcrumb("Update dialog failed: " + ex.Message);
            }

            _updateDialogOpen = false;

            // 1.56.0: an update is NEVER a condition to keep working. A « mandatory » update that is not
            // installed now is simply offered again at the next check; the program stays fully usable, and a
            // PC that never receives another update keeps working forever.
            if (check.Mandatory && !proceed)
            {
                CrashLog.Breadcrumb("Mandatory update postponed by the user; the program keeps working.");
            }
        }

        /// <summary>
        /// Shows the activation window when the app cannot be used yet, and returns
        /// true once a valid license or an active trial is in place.
        /// </summary>
        private bool EnsureAccess()
        {
            // 1.62.0 (RULE 1 + RULE 2): ANY trace of a past activation on this PC opens the program — the mark (in the
            // database or its copy beside it), a stored licence, and, on a PC that never ran a trial, an account, an
            // established owner or the customer's own company. The key is typed once in a lifetime.
            FirstScreen screen = FirstScreenPolicy.Decide(ReadTraces());
            if (screen == FirstScreen.None)
            {
                Services.ActivationState.MarkActivated(); // confirm (or put back) the mark
                return true;
            }

            CrashLog.Breadcrumb("first screen: " + screen);
            // Pre-fill the email from the local account so a returning customer never retypes it.
            string knownEmail = Services.CustomerAccount != null && Services.CustomerAccount.HasAccount
                ? Services.CustomerAccount.Email
                : null;
            var viewModel = new ActivationViewModel(Services, ActivationMode.Activate, knownEmail);
            var activationWindow = new ActivationWindow { DataContext = viewModel };
            ApplyFlowDirection(activationWindow);
            viewModel.CloseRequested = ok => { try { activationWindow.DialogResult = ok; } catch { activationWindow.Close(); } };
            bool restarting = false;
            viewModel.PickBackupFile = ActivationWindow.PickBackup;
            viewModel.RestartRequested = () =>
            {
                restarting = true; // the backup from the old PC was put back: open again on it
                try { activationWindow.DialogResult = false; } catch { activationWindow.Close(); }
                Restart();
            };
            activationWindow.ShowDialog();
            if (restarting) return false;

            // Activation may now have made the app usable and/or set the marker.
            return AccessDecision.MayOpen(Services.Access.Evaluate().CanUseApp, Services.ActivationState.IsActivated);
        }

        /// <summary>Reads, never writes, everything on disk that tells whether this PC was activated once. A reading problem counts as « yes ».</summary>
        private InstallTraces ReadTraces()
        {
            var t = new InstallTraces();
            try { t.CanUseNow = Services.Access.Evaluate().CanUseApp; } catch { t.CanUseNow = false; }
            try { t.ActivatedMark = Services.ActivationState.IsActivated; } catch { t.ActivatedMark = true; }
            try { t.StoredLicence = Services.Licensing.HasStoredLicense; } catch { t.StoredLicence = false; }
            try { t.Account = Services.CustomerAccount != null && Services.CustomerAccount.HasAccount; } catch { t.Account = false; }
            try { t.OwnerEstablished = Services.OwnerSetup != null && Services.OwnerSetup.IsOwnerEstablished; } catch { t.OwnerEstablished = false; }
            try { t.OwnCompany = Services.Companies.GetAll().Any(c => !c.IsDemo); } catch { t.OwnCompany = true; }
            try { t.TrialEverStarted = Services.Trial.GetStatus().HasStarted; } catch { t.TrialEverStarted = false; }
            return t;
        }

        /// <summary>
        /// Silent license validation: once at startup (picks up new modules / status)
        /// and every 24 hours while running. No-op when offline or not activated.
        /// </summary>
        private void StartBackgroundLicenseSync()
        {
            Task.Run(() => Services.Licensing.SynchronizeAsync(CancellationToken.None));

            _licenseSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(24) };
            _licenseSyncTimer.Tick += (s, e) =>
                Task.Run(() => Services.Licensing.SynchronizeAsync(CancellationToken.None));
            _licenseSyncTimer.Start();
        }

        /// <summary>Mirrors the whole UI for Arabic with a single flag — no per-control work.</summary>
        public static void ApplyFlowDirection(FrameworkElement root)
        {
            root.FlowDirection = Services != null && Services.Localization.IsRightToLeft
                ? FlowDirection.RightToLeft
                : FlowDirection.LeftToRight;
        }
    }
}
