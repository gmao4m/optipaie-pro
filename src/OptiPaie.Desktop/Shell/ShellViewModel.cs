using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using OptiPaie.Core.Licensing;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.ViewModels.Attendance;

namespace OptiPaie.Desktop.Shell
{
    /// <summary>
    /// Drives the whole application: hosts the current module view model and the
    /// navigation. The navigation is GENERATED from the module registry (core screens plus
    /// every HR section). Every license (and the trial) unlocks the WHOLE product — there
    /// is no per-module licensing, no lock icon and no upsell page; every section is always
    /// open while the app is usable.
    /// </summary>
    public sealed class ShellViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly IModuleRegistry _registry;
        private readonly ILicenseGate _gate;

        private DashboardViewModel _dashboard;
        private ReportsViewModel _reports;
        private OptiPaie.Desktop.ViewModels.Guide.GuideViewModel _guide;
        private string _guideFor;   // F1: the section whose guide page to open
        private EmployeesViewModel _employees;
        private CompaniesViewModel _companies;
        private PayrollViewModel _payroll;
        private ArchiveViewModel _archive;
        private SettingsViewModel _settings;
        private AttendanceMatrixViewModel _attendance;
        private LeaveViewModel _leave;
        private LoanViewModel _loans;
        private LoanReportViewModel _loansReport;
        private ContractViewModel _contracts;
        private PerformanceViewModel _performance;
        private AssetViewModel _assets;
        private TrainingViewModel _training;
        private AtsViewModel _ats;
        private CertificateViewModel _certificates;
        private CnasHubViewModel _cnas;
        private AttestationsViewModel _attestations;

        private readonly List<NavItemViewModel> _allNav = new List<NavItemViewModel>();

        private object _current;
        private string _activeKey;

        /// <summary>1.73.0: the open section's key (drives its header icon and accent colour).</summary>
        public string ActiveKey => _activeKey;
        private NavItemViewModel _cnasNav;
        private NavItemViewModel _attestationsNav;

        /// <summary>1.73.0 — the search box at the top of the window.</summary>
        public GlobalSearchViewModel GlobalSearch { get; }

        public ShellViewModel(AppServices services)
        {
            _services = services;
            GlobalSearch = new GlobalSearchViewModel(services, OpenSearchHit, key => CanShow(key));
            _registry = services.Modules;
            _gate = services.LicenseGate;
            // 1.72.0: the shared tab bars of paired screens open menu entries through this same navigation.
            OptiPaie.Desktop.Common.ShellNav.Navigate = Navigate;
            OptiPaie.Desktop.Common.ShellNav.CanOpen = CanShow;

            BuildNavigation();

            // Refresh lock states and the current page whenever the license changes
            // (e.g. after an online synchronization enables a newly purchased module).
            _lastLicense = _services.Licensing.Current;
            _services.Licensing.Changed += OnLicenseChanged;

            // Rebuild the (code-built) navigation and refresh chrome text when the UI
            // language switches, so Arabic/French applies live without a restart.
            _services.Localization.LanguageChanged += OnLanguageChanged;
            OnlineUi.Changed += OnOnlineChanged;

            OpenNotificationCommand = new RelayCommand(p => OpenNotification(p as OptiPaie.Core.Dtos.Notification));
            SignOutCommand = new RelayCommand(() => (Application.Current as OptiPaie.Desktop.App)?.SignOut());
            ChangeOwnPasswordCommand = new RelayCommand(ChangeOwnPassword);
            CreateOwnerCommand = new RelayCommand(CreateOwner);
            ToggleThemeCommand = new RelayCommand(ToggleTheme);
            ManageUsersCommand = new RelayCommand(OpenUsers);
            OpenSyncCommand = new RelayCommand(() => { if (_services.OnlineMember != null || _services.OnlineHost?.IsOn == true) OptiPaie.Desktop.Common.Dialogs.ShowSync(_services); });

            // Load the company list for the header selector. The active company is already set by
            // the startup gate; a header switch is handled by App (a full shell rebuild, so no
            // stale data survives) — this shell does not itself react to the change.
            _services.CompanyContext.Reload();

            Navigate("dashboard"); // also refreshes the notification bell
        }

        /// <summary>
        /// Unsubscribes from the long-lived (process-lifetime) service events this shell hooks in its
        /// constructor. Called by <see cref="MainWindow"/> when the shell window closes — every
        /// company switch and every sign-out closes the old shell and builds a new one, so without
        /// this the retired ShellViewModel would be kept alive forever by App.Services' event lists
        /// (a leak that grows with each switch). Idempotent.
        /// </summary>
        public void Detach()
        {
            _services.Licensing.Changed -= OnLicenseChanged;
            _services.Localization.LanguageChanged -= OnLanguageChanged;
            OnlineUi.Changed -= OnOnlineChanged;
        }

        /// <summary>1.54.0: one line for an online user (the time of his data), or during somebody else's month run. Empty = hidden.</summary>
        public string OnlineLine => OnlineUi.Line(_services, _activeKey);

        /// <summary>1.55.0: the same line stands out (7 days before the end of the online subscription, or after).</summary>
        public bool OnlineLineUrgent => OnlineUi.Urgent(_services);

        private bool _wasLocked;

        private void OnOnlineChanged(bool data)
        {
            Raise(nameof(OnlineLine));
            Raise(nameof(OnlineLineUrgent));
            // The screen follows the other person's changes while he holds the section, and once more when he leaves.
            // It never reloads under the hands of the one who is working, nor behind an open window.
            bool locked = OnlineUi.IsLocked(_services, _activeKey);
            bool free = _wasLocked && !locked && (_services.OnlineMember == null || _services.OnlineMember.UpToDate);
            if (locked) _wasLocked = true;
            bool summary = _activeKey == "dashboard" || _activeKey == "reports" || _activeKey == "loansreport"; // nobody types there
            if ((data && (locked || summary) || free) && Application.Current.Windows.Count <= 1)
            {
                if (free) _wasLocked = false;
                ShowCurrentData();
            }
        }

        /// <summary>Reads the open screen's data again, without moving it (same day, same tab).</summary>
        public void ShowCurrentData() => SafeActivate(_current, true);

        /// <summary>The single active-company selection bound to the header selector.</summary>
        public CompanyContext CompanyContext => _services.CompanyContext;

        /// <summary>Cross-module alerts for the header bell.</summary>
        public ObservableCollection<OptiPaie.Core.Dtos.Notification> Notifications { get; } =
            new ObservableCollection<OptiPaie.Core.Dtos.Notification>();

        private int _notificationCount;
        public int NotificationCount { get => _notificationCount; private set => Set(ref _notificationCount, value); }

        public bool HasNotifications => _notificationCount > 0;

        /// <summary>Badge text (capped for space).</summary>
        public string NotificationBadge => _notificationCount > 9 ? "9+" : _notificationCount.ToString();

        public ICommand OpenNotificationCommand { get; }

        /// <summary>Ends the session and returns to the activation / trial-start screen.</summary>
        public ICommand SignOutCommand { get; }

        /// <summary>Toggles the light/dark colour theme (persisted).</summary>
        public ICommand ToggleThemeCommand { get; }

        /// <summary>Opens the user &amp; access management window (admins only).</summary>
        public ICommand ManageUsersCommand { get; }
        /// <summary>1.68.0: the online line opens « Synchronisation ».</summary>
        public ICommand OpenSyncCommand { get; }

        /// <summary>True when the current session has administrator rights (or no login is enforced).</summary>
        public bool IsAdmin => _services.Session.IsAdmin;

        /// <summary>True when a user is actually signed in (login enforced).</summary>
        public bool IsSignedIn => _services.Session.IsAuthenticated;

        /// <summary>
        /// The logout button is meaningful only when there is a session to end: a local
        /// customer account, or the optional multi-user login. For a trial or a legacy
        /// licensed install with neither, it is hidden (clicking it would be a no-op).
        /// </summary>
        public bool CanSignOut => _services.CustomerAccount.HasAccount || _services.Users.IsLoginRequired();

        /// <summary>1.61.0: a user who signed in with his own name and password (not the owner, not an online PC).</summary>
        public bool CanChangeOwnPassword => _services.Session?.Current != null; // 1.61.1: an online user too (his PC's own password)

        /// <summary>
        /// 1.63.0: data but no owner account (activated before accounts existed). The program opens as before; this
        /// menu entry offers the owner account, never forces it.
        /// </summary>
        public bool CanCreateOwner
        {
            get
            {
                if (_services.OnlineMember != null) return false; // 1.65.0: an online user's PC: the owner account is the office's
                try { return _services.OwnerSetup != null && _services.OwnerSetup.DecideAction() == OptiPaie.Services.Startup.OwnerSetupAction.CreateOwnerRequired; }
                catch { return false; }
            }
        }

        /// <summary>1.63.0 « Créer le compte propriétaire ».</summary>
        public ICommand CreateOwnerCommand { get; }

        private void CreateOwner()
        {
            if ((Application.Current as OptiPaie.Desktop.App)?.CreateOwnerAccountFromMenu() == true)
            {
                Raise(nameof(CanCreateOwner));
                Raise(nameof(CanSignOut));
            }
        }

        /// <summary>1.61.0 « Changer mon mot de passe ».</summary>
        public ICommand ChangeOwnPasswordCommand { get; }

        private void ChangeOwnPassword()
        {
            OptiPaie.Core.Entities.User me = _services.Session?.Current;
            if (me == null) return;
            var window = _services.OnlineMember != null
                ? new OptiPaie.Desktop.Views.ChangePasswordWindow(_services.OnlineMember, null, choose: false, afterReset: false) { Owner = Application.Current.MainWindow }
                : new OptiPaie.Desktop.Views.ChangePasswordWindow(_services, me.Id, forced: false) { Owner = Application.Current.MainWindow };
            OptiPaie.Desktop.App.ApplyFlowDirection(window);
            if (window.ShowDialog() == true) OptiPaie.Desktop.Common.Dialogs.Info(OptiPaie.Desktop.Localization.TranslationSource.Instance["Pwd_Done"]);
        }

        /// <summary>Header label for the signed-in user, e.g. "Nadia B. · Responsable".</summary>
        public string SessionUserText
        {
            get
            {
                if (!_services.Session.IsAuthenticated)
                {
                    return string.Empty;
                }

                OptiPaie.Core.Entities.User user = _services.Session.Current;
                string role = L(RoleLabelKey(user.Role));
                return _services.Session.DisplayName + " · " + role;
            }
        }

        public string ThemeToggleText => L(Composition.ThemeManager.IsDark ? "Shell_ThemeLight" : "Shell_ThemeDark");

        private void OpenUsers()
        {
            var viewModel = new ViewModels.UsersViewModel(_services);
            var window = new Views.UsersWindow
            {
                DataContext = viewModel,
                Owner = Application.Current != null ? Application.Current.MainWindow : null
            };
            OptiPaie.Desktop.App.ApplyFlowDirection(window);
            viewModel.RequestClose = () => window.Close();

            // 1.59.0: a PC that joins, is approved or leaves shows on the open window at once (it used to wait for a reopen).
            var host = _services.OnlineHost;
            Action<bool> changed = _ => window.Dispatcher.BeginInvoke(new Action(() => { if (window.IsVisible) viewModel.Refresh(); }));
            if (host != null) host.Changed += changed;
            try { window.ShowDialog(); }
            finally { if (host != null) host.Changed -= changed; }
        }

        private void ToggleTheme()
        {
            bool dark = Composition.ThemeManager.Toggle();
            _services.Settings.Set("Ui.Theme", dark ? "dark" : "light");
            Raise(nameof(ThemeToggleText));
        }

        private void RefreshNotifications()
        {
            Notifications.Clear();

            // The bell is strictly scoped to the active company — never a cross-company view
            // (that would show another client's employees in the header). The startup gate
            // guarantees a company is active; guard defensively all the same.
            long companyId = _services.CompanyContext.ActiveId;
            if (companyId > 0)
            {
                foreach (OptiPaie.Core.Dtos.Notification n in _services.Notifications.GetNotifications(companyId))
                {
                    Notifications.Add(n);
                }
            }

            NotificationCount = Notifications.Count;
            Raise(nameof(HasNotifications));
            Raise(nameof(NotificationBadge));
        }

        private void OpenNotification(OptiPaie.Core.Dtos.Notification notification)
        {
            if (notification != null && !string.IsNullOrWhiteSpace(notification.ModuleKey))
            {
                Navigate(notification.ModuleKey);
            }
        }

        /// <summary>Fixed core screens (always accessible).</summary>
        public ObservableCollection<NavItemViewModel> CoreNav { get; } = new ObservableCollection<NavItemViewModel>();

        /// <summary>Premium modules, generated from the registry (locked or unlocked).</summary>
        public ObservableCollection<NavItemViewModel> ModuleNav { get; } = new ObservableCollection<NavItemViewModel>();

        /// <summary>Reference/output screens (Archive, Rapports) — rendered below the modules.</summary>
        public ObservableCollection<NavItemViewModel> BottomNav { get; } = new ObservableCollection<NavItemViewModel>();

        /// <summary>Settings, pinned to the bottom of the rail.</summary>
        public ObservableCollection<NavItemViewModel> SettingsNav { get; } = new ObservableCollection<NavItemViewModel>();

        public object Current
        {
            get => _current;
            private set => Set(ref _current, value);
        }

        private void BuildNavigation()
        {
            // Rebuildable: called at startup and again on a language switch.
            CoreNav.Clear();
            ModuleNav.Clear();
            BottomNav.Clear();
            SettingsNav.Clear();
            _allNav.Clear();

            bool rtl = _services.Localization.IsRightToLeft;

            // Tableau de bord is the single landing screen (Accueil is merged into it).
            // Choosing the company context comes first conceptually, so Entreprises sits at top.
            // Every entry is gated by CanShow(key) = AccessPolicy.CanOpen for the signed-in role (the
            // SAME source the services enforce with). Hidden, not disabled. Gate off = all visible.
            AddCore("dashboard", L("Shell_Nav_Dashboard"), "IconTrend");
            AddCore("companies", L("Shell_Nav_Companies"), "IconBuilding");
            AddCore("employees", L("Shell_Nav_Employees"), "IconUsers");
            AddCore("payroll", L("Shell_Nav_Payroll"), "IconCash");

            // Déclarations CNAS is a step of the payroll flow (not a report) — it sits right
            // after Paie; the DAC and DAS grow on the same screen. It follows the license:
            // shown locked (🔒) when the app is not usable, refreshed on every license change.
            _cnasNav = AddCore("cnas", L("Shell_Nav_Cnas"), "IconFileCheck");
            if (_cnasNav != null) _cnasNav.IsLocked = !_gate.IsUsable;

            // ATS/DRT official attestations — same license-follows-usability rule as CNAS.
            _attestationsNav = AddCore("attestations", L("Shell_Nav_Attestations"), "IconFileCheck");
            if (_attestationsNav != null) _attestationsNav.IsLocked = !_gate.IsUsable;

            foreach (ModuleDescriptor module in _registry.Upsells)
            {
                if (!CanShow(module.Key)) continue;
                NavItemViewModel item = NewItem(module.Key, module.DisplayName(rtl), IconKeyFor(module.Key), true);
                item.IsLocked = false; // every section is always unlocked — no per-module licensing
                ModuleNav.Add(item);
                _allNav.Add(item);

                // 1.50.0: « Suivi des avances » - one entry, right under « Prêts & avances », when the
                // loans screen itself is there.
                if (string.Equals(module.Key, ModuleKeys.Loans, StringComparison.Ordinal) && _gate.IsEnabled(ModuleKeys.Loans) && CanShow("loansreport"))
                {
                    NavItemViewModel report = NewItem("loansreport", L("Shell_Nav_LoansReport"), "IconFile", false);
                    ModuleNav.Add(report);
                    _allNav.Add(report);
                }
            }

            // Reference/output screens live below the modules.
            AddBottom("archive", L("Shell_Nav_Archive"), "IconArchive");
            AddBottom("reports", L("Shell_Nav_Reports"), "IconFile");

            if (CanShow("settings"))
            {
                NavItemViewModel settings = NewItem("settings", L("Shell_Nav_Settings"), "IconSettings", false);
                SettingsNav.Add(settings);
                _allNav.Add(settings);
            }

            // 1.73.0: the user guide — the one entry added to the menu, at its very bottom; open to every role.
            NavItemViewModel guide = NewItem("guide", L("Shell_Nav_Guide"), "IconBook", false);
            SettingsNav.Add(guide);
            _allNav.Add(guide);
        }

        private string L(string key) => _services.Localization.GetString(key);

        private static string RoleLabelKey(OptiPaie.Core.Enums.UserRole role)
        {
            switch (role)
            {
                case OptiPaie.Core.Enums.UserRole.Admin: return "Role_Admin";
                case OptiPaie.Core.Enums.UserRole.Payroll: return "Role_Payroll";
                case OptiPaie.Core.Enums.UserRole.Accountant: return "Role_Accountant";
                case OptiPaie.Core.Enums.UserRole.ReadOnly: return "Role_ReadOnly";
                default: return "Role_Hr";
            }
        }

        private void OnLanguageChanged(object sender, EventArgs e)
        {
            Action refresh = () =>
            {
                BuildNavigation();
                UpdateSelection(_activeKey ?? "dashboard");
                Raise(nameof(ThemeToggleText));
                Raise(nameof(SessionUserText));
                RefreshNotifications(); // 1.65.0: the bell follows the language

                // Re-activate the current module so its own (VM-built) labels re-read
                // in the new language, not just the shell chrome.
                SafeActivate(_current);
            };

            System.Windows.Threading.Dispatcher dispatcher = Application.Current != null ? Application.Current.Dispatcher : null;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(refresh);
            }
            else
            {
                refresh();
            }
        }

        /// <summary>
        /// Whether the signed-in role may OPEN this screen — the SAME source the service layer uses
        /// (AccessPolicy). Not enforced (gate off / no context) = everything visible, exactly as
        /// before. A visible entry can therefore never disagree with what the services allow.
        /// </summary>
        private bool CanShow(string key)
        {
            OptiPaie.Core.Security.IAccessContext a = _services.Authorization;
            if (a == null || !a.IsEnforced) return true;
            return OptiPaie.Core.Security.AccessPolicy.CanOpen(a.CurrentRole, key);
        }

        private NavItemViewModel AddCore(string key, string title, string iconKey)
        {
            if (!CanShow(key)) return null;
            NavItemViewModel item = NewItem(key, title, iconKey, false);
            CoreNav.Add(item);
            _allNav.Add(item);
            return item;
        }

        private void AddBottom(string key, string title, string iconKey)
        {
            if (!CanShow(key)) return;
            NavItemViewModel item = NewItem(key, title, iconKey, false);
            BottomNav.Add(item);
            _allNav.Add(item);
        }

        private NavItemViewModel NewItem(string key, string title, string iconKey, bool isModule)
        {
            // 1.73.0: the section's own icon (SectionLook), the same one its header shows; the entry itself is unchanged.
            iconKey = SectionLook.IconKey(key) ?? iconKey;
            Geometry icon = Application.Current != null
                ? Application.Current.TryFindResource(iconKey) as Geometry
                : null;
            return new NavItemViewModel(key, title, icon, isModule, new RelayCommand(() => Navigate(key)));
        }

        private static string IconKeyFor(string moduleKey)
        {
            switch (moduleKey)
            {
                case ModuleKeys.Ats: return "IconClipboard";
                case ModuleKeys.Attendance: return "IconClock";
                case ModuleKeys.Leave: return "IconPlane";
                case ModuleKeys.Loans: return "IconCard";
                case ModuleKeys.Performance: return "IconTrend";
                case ModuleKeys.Contracts: return "IconFileCheck";
                case ModuleKeys.Training: return "IconSchool";
                case ModuleKeys.Assets: return "IconLaptop";
                case ModuleKeys.WorkCertificate: return "IconCertificate";
                default: return "IconFile";
            }
        }

        /// <summary>
        /// 1.59.0 « Calculer sa paie »: go to the payroll and open (employee, month) with the advance inside.
        /// False when the role may not open the payroll (it is never forced open).
        /// </summary>
        public bool OpenPayslipFor(long employeeId, int year, int month, long loanId)
        {
            if (!CanShow("payroll")) return false;
            Navigate("payroll");
            return ReferenceEquals(Current, _payroll) && _payroll != null && _payroll.OpenFor(employeeId, year, month, loanId);
        }

        // ------------------------------------------------------------------ 1.73.0: a search result opens its screen on its item

        private void OpenSearchHit(OptiPaie.Core.Search.SearchHit h)
        {
            if (h == null) return;
            try
            {
                if (h.Kind == OptiPaie.Core.Search.SearchKind.Payslip) { OpenPayslipFor(h.EmployeeId, h.Year, h.Month, 0); return; }
                Navigate(h.Section);
                object vm = Current;
                string name = h.TitleFr;
                if (h.Kind != OptiPaie.Core.Search.SearchKind.Employee)
                {
                    string d = h.DetailFr ?? string.Empty; int cut = d.IndexOf(" · ", StringComparison.Ordinal);
                    name = cut > 0 ? d.Substring(0, cut) : d;
                }
                // after the screen has loaded its rows
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => Focus(vm, h, name)), System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
            catch (Exception ex) { _services.Logger?.Error("Search: open result", ex); }
        }

        /// <summary>Selects the employee or the item on the screen just opened, with the screen's own filters. Best effort: never throws.</summary>
        private static void Focus(object vm, OptiPaie.Core.Search.SearchHit h, string name)
        {
            if (vm == null) return;
            try
            {
                System.Type t = vm.GetType();
                System.Reflection.PropertyInfo P(string n) => t.GetProperty(n, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (h.Kind == OptiPaie.Core.Search.SearchKind.Period)
                {
                    P("SelectedYear")?.SetValue(vm, h.Year);
                    P("SelectedMonth")?.SetValue(vm, h.Month);
                    return;
                }
                // a name box (employees, attendance)
                var search = P("Search");
                if (search != null && search.PropertyType == typeof(string) && search.CanWrite) search.SetValue(vm, name);
                // an employee filter (leave, loans)
                var options = P("EmployeeFilters")?.GetValue(vm) as System.Collections.IEnumerable;
                var chosen = P("SelectedEmployeeFilter");
                if (options != null && chosen != null)
                    foreach (object o in options)
                        if (o is EmployeeFilterOption e && e.Id == h.EmployeeId) { chosen.SetValue(vm, o); break; }
                // the row itself (contracts, certificates), or the employee (employees, payroll)
                foreach (var (list, pick) in new[] { ("Contracts", "SelectedContract"), ("Certificates", "SelectedCertificate"), ("Employees", "SelectedEmployee") })
                {
                    var rows = P(list)?.GetValue(vm) as System.Collections.IEnumerable;
                    var target = P(pick);
                    if (rows == null || target == null) continue;
                    long want = list == "Employees" ? h.EmployeeId : h.ItemId;
                    foreach (object r in rows)
                    {
                        var idp = r.GetType().GetProperty("Id");
                        if (idp != null && System.Convert.ToInt64(idp.GetValue(r)) == want) { target.SetValue(vm, r); break; }
                    }
                }
            }
            catch (Exception) { /* the screen stays open, unfiltered */ }
        }

        /// <summary>1.73.0 — F1: opens the guide at the page that explains the section on screen.</summary>
        public void OpenGuideForCurrent()
        {
            _guideFor = _activeKey ?? "dashboard";
            Navigate("guide");
        }

        private void Navigate(string key)
        {
            OptiPaie.Desktop.Diagnostics.ClickDiagnostic.BeginClick(key);   // 1.64.3: only when the customer turned it on

            // A screen must never open without an active company — that would show an empty or
            // cross-company view. The startup gate guarantees one is set; this fails loudly if not.
            _services.CompanyContext.RequireActiveId();

            // A role can never reach a screen it may not open, even via a direct key — same source
            // (CanShow) that hides the navigation entry. Dashboard is open to everyone.
            if (!CanShow(key))
            {
                key = "dashboard";
            }

            object target;

            switch (key)
            {
                case "employees":
                    target = _employees ?? (_employees = new EmployeesViewModel(_services, Navigate));
                    break;
                case "companies":
                    target = _companies ?? (_companies = new CompaniesViewModel(_services));
                    break;
                case "payroll":
                    target = _payroll ?? (_payroll = new PayrollViewModel(_services));
                    break;
                case "archive":
                    target = _archive ?? (_archive = new ArchiveViewModel(_services));
                    break;
                case "settings":
                    target = _settings ?? (_settings = new SettingsViewModel(_services));
                    break;
                case "dashboard":
                    target = _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
                    break;
                case "reports":
                    target = _reports ?? (_reports = new ReportsViewModel(_services));
                    break;
                case "guide":
                    target = _guide ?? (_guide = new OptiPaie.Desktop.ViewModels.Guide.GuideViewModel(_services));
                    break;
                case "loansreport":
                    target = _loansReport ?? (_loansReport = new LoanReportViewModel(_services));
                    break;
                case "cnas":
                    // CNAS is a free step of the payroll flow, but it must follow the license:
                    // unavailable when the license is not usable (expired/suspended/revoked/not
                    // activated, and outside the trial). Redirect to the dashboard, like a locked
                    // module. No new module key / token / migration — gated on IsUsable only.
                    if (!_gate.IsUsable)
                    {
                        key = "dashboard";
                        target = _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
                    }
                    else
                    {
                        target = _cnas ?? (_cnas = new CnasHubViewModel(_services));
                    }
                    break;
                case "attestations":
                    // ATS/DRT attestations follow the license exactly like CNAS: available only
                    // while the app is usable, otherwise redirect to the dashboard.
                    if (!_gate.IsUsable)
                    {
                        key = "dashboard";
                        target = _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
                    }
                    else
                    {
                        target = _attestations ?? (_attestations = new AttestationsViewModel(_services));
                    }
                    break;
                default:
                    if (_registry.Exists(key))
                    {
                        target = ResolveModule(key);
                    }
                    else
                    {
                        // Tableau de bord is the single landing screen (Accueil merged into it).
                        key = "dashboard";
                        target = _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
                    }
                    break;
            }

            _activeKey = key;
            Raise(nameof(ActiveKey)); // before Current: the screen host stamps the section on the screen it shows
            _wasLocked = false;
            // 1.64.0: the salary gate is read here, outside the screen's layout (see SalaryMaskConverter).
            OptiPaie.Desktop.Converters.SalaryMaskConverter.Refresh(_services.Authorization);
            _services.OnlineMember?.Enter(key);
            _services.OnlineHost?.Enter(key);
            Raise(nameof(OnlineLine));
            Raise(nameof(OnlineLineUrgent));
            Current = target;
            UpdateSelection(key);

            SafeActivate(target);
            if (target is OptiPaie.Desktop.ViewModels.Guide.GuideViewModel g && _guideFor != null) { g.OpenFor(_guideFor); _guideFor = null; }

            // Alerts may have changed after acting on a screen — keep the bell current.
            RefreshNotifications();
        }

        /// <summary>
        /// Activates a screen without ever letting a data-load exception crash the whole
        /// application: a module that fails to load simply shows empty instead of taking
        /// the app down. Errors are surfaced non-fatally so they can still be reported.
        /// </summary>
        private void SafeActivate(object target, bool inPlace = false)
        {
            if (!(target is IActivable activable))
            {
                return;
            }

            try
            {
                if (inPlace && target is IReloadable same) same.ReloadInPlace();
                else activable.OnActivated();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("Module activation failed: " + ex);
                // Clean localized business message on screen; the technical exception goes to the journal.
                OptiPaie.Desktop.Common.Dialogs.ErrorWithLog(L("Shell_ModulePartialLoad"), ex);
            }
        }

        /// <summary>
        /// For a premium module: show its real screen when the license enables it,
        /// otherwise the premium (upsell) page. Modules whose screen is not built yet
        /// show a "module activé" placeholder once enabled.
        /// </summary>
        private object ResolveModule(string key)
        {
            if (_gate.IsEnabled(key))
            {
                if (string.Equals(key, ModuleKeys.Attendance, StringComparison.Ordinal))
                {
                    return _attendance ?? (_attendance = new AttendanceMatrixViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Leave, StringComparison.Ordinal))
                {
                    return _leave ?? (_leave = new LeaveViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Loans, StringComparison.Ordinal))
                {
                    return _loans ?? (_loans = new LoanViewModel(_services, OpenPayslipFor));
                }

                if (string.Equals(key, ModuleKeys.Contracts, StringComparison.Ordinal))
                {
                    return _contracts ?? (_contracts = new ContractViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Performance, StringComparison.Ordinal))
                {
                    return _performance ?? (_performance = new PerformanceViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Assets, StringComparison.Ordinal))
                {
                    return _assets ?? (_assets = new AssetViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Training, StringComparison.Ordinal))
                {
                    return _training ?? (_training = new TrainingViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.Ats, StringComparison.Ordinal))
                {
                    return _ats ?? (_ats = new AtsViewModel(_services));
                }

                if (string.Equals(key, ModuleKeys.WorkCertificate, StringComparison.Ordinal))
                {
                    return _certificates ?? (_certificates = new CertificateViewModel(_services));
                }

                // Every registered module resolves to a real VM above; a key that somehow reaches
                // here falls back to the dashboard (the single landing screen), not a placeholder.
                return _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
            }

            // Reachable only in a rare, transient degraded state (a background sync just
            // flagged the license unusable and the access watchdog is about to block the
            // app). There is no per-module licensing, so never show a "module not included"
            // page — fall back to the dashboard.
            return _dashboard ?? (_dashboard = new DashboardViewModel(_services, Navigate));
        }

        private void UpdateSelection(string key)
        {
            foreach (NavItemViewModel item in _allNav)
            {
                item.IsSelected = string.Equals(item.Key, key, StringComparison.Ordinal);
            }
        }

        // The licence the user was last told about, to announce a Mono ⇄ Multi change exactly once
        // (after a background check, or after the "Actualiser la licence" button).
        private LicenseSnapshot _lastLicense;

        /// <summary>Shows a licence-scope change to the user. Replaceable so it can be exercised headless.</summary>
        public Action<string> AnnounceLicenseChange { get; set; } =
            message => OptiPaie.Desktop.Common.Dialogs.Info(message, (OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? "الترخيص" : "Licence"));

        private void OnLicenseChanged(object sender, EventArgs e)
        {
            LicenseSnapshot now = _services.Licensing.Current;
            string scopeMessage = OptiPaie.Services.Licensing.LicenseScopeChange.Describe(_lastLicense, now);
            _lastLicense = now;

            Action refresh = () =>
            {
                foreach (NavItemViewModel item in ModuleNav)
                {
                    item.IsLocked = !_gate.IsEnabled(item.Key);
                }
                if (_cnasNav != null)
                {
                    _cnasNav.IsLocked = !_gate.IsUsable;
                }
                if (_attestationsNav != null)
                {
                    _attestationsNav.IsLocked = !_gate.IsUsable;
                }

                // If a module page is currently shown, re-resolve it so a freshly
                // enabled module swaps from the premium page to its real screen
                // (and vice-versa on suspension) without any restart. CNAS follows the
                // same rule (a mid-session lapse swaps it away to the dashboard at once).
                if (_activeKey != null && (_registry.Exists(_activeKey) || _activeKey == "cnas" || _activeKey == "attestations"))
                {
                    Navigate(_activeKey);
                }
            };

            System.Windows.Threading.Dispatcher dispatcher = Application.Current != null ? Application.Current.Dispatcher : null;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(refresh);
            }
            else
            {
                refresh();
            }

            if (scopeMessage != null)
            {
                if (dispatcher != null && !dispatcher.CheckAccess()) dispatcher.Invoke(() => AnnounceLicenseChange(scopeMessage));
                else AnnounceLicenseChange(scopeMessage);
            }
        }
    }
}
