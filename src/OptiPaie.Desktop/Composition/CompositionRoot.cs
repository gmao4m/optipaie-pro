using System;
using System.IO;
using OptiPaie.Common.Configuration;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Interfaces;
using OptiPaie.Core.Interfaces.Engine;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Updates;
using OptiPaie.Data.Backup;
using OptiPaie.Data.Context;
using OptiPaie.Data.Licensing;
using OptiPaie.Localization;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Licensing;
using OptiPaie.Services.Online;
using OptiPaie.Services.Updates;
using OptiPaie.Services.Validation;

namespace OptiPaie.Desktop.Composition
{
    /// <summary>
    /// Assembles the object graph for the WPF client (manual constructor injection),
    /// mirroring the original composition but excluding the DevExpress report service.
    /// Reads configuration, initialises the SQLite database and constructs the services.
    /// </summary>
    public static class CompositionRoot
    {
        public static AppServices Build()
        {
            // The parameterless overload opens the LIVE data folder (%AppData%\OptiPaie DZ). A test host
            // must never do that: harnesses build against an explicit temp/copy configuration instead.
            if (IsTestHost)
            {
                throw new InvalidOperationException(
                    "Refused: a test host tried to open the LIVE OptiPaie database. Use Build(new AppConfiguration(tempDir, lang)).");
            }

            return Build(AppConfigurationReader.Read());
        }

        /// <summary>
        /// 1.56.0 proof hook — honoured ONLY inside a test runner (<see cref="IsTestHost"/>), ignored in the
        /// program a customer runs. Lets a harness point the REAL licensing pipeline at a local server that fails
        /// on purpose, sign its test licence with a test key, and move the licence clock. Settable only by code
        /// already running inside the process (no file, no setting, no environment variable reaches it).
        /// </summary>
        public static Func<LicensingOptions, LicensingOptions> TestLicensingOptions { get; set; }

        /// <summary>1.56.0 proof hook (test runner only): the clock the licence uses.</summary>
        public static Func<DateTime> TestLicensingClock { get; set; }

        /// <summary>True inside a unit-test runner process (VSTest testhost / NUnit console).</summary>
        public static bool IsTestHost
        {
            get
            {
                string name = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
                return name.StartsWith("testhost", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("nunit", StringComparison.OrdinalIgnoreCase);
            }
        }

        /// <summary>
        /// Builds the full object graph against an explicit configuration. Production uses
        /// <see cref="Build()"/> (machine config); this overload lets a test compose the real graph
        /// over a temporary data directory — e.g. the startup render smoke test constructing the shell.
        /// Behaviour for production is unchanged (same body, config simply injected).
        /// </summary>
        public const string KeyLastProgramVersion = "Database.LastProgramVersion";
        public const string KeyHighestProgramVersion = "Database.HighestProgramVersion";

        /// <summary>Writes the running program's version into the file (1.51.0). Best-effort.</summary>
        private static void RecordProgramVersion(IUnitOfWorkFactory factory)
        {
            try
            {
                string version = (System.Reflection.Assembly.GetExecutingAssembly()
                    .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
                    is object[] attrs && attrs.Length > 0 ? attrs[0] : null) is System.Reflection.AssemblyInformationalVersionAttribute info
                    ? info.InformationalVersion : "?";
                string numeric = version.Split('+')[0];
                using (IUnitOfWork uow = factory.Create())
                {
                    uow.AppSettings.Upsert(KeyLastProgramVersion, version);
                    var highest = uow.AppSettings.Get(KeyHighestProgramVersion);
                    if (highest == null || !Version.TryParse(highest.SettingValue, out Version h)
                        || (Version.TryParse(numeric, out Version cur) && cur > h))
                        uow.AppSettings.Upsert(KeyHighestProgramVersion, numeric);
                }
            }
            catch (Exception)
            {
                // Never blocks the start: the ledger check does not depend on it.
            }
        }

        /// <summary>1.58.0 — the « device-report » function sits beside the activation function (same base).</summary>
        private static string DeviceReportUrl(string activateUrl)
        {
            int slash = (activateUrl ?? string.Empty).LastIndexOf('/');
            return slash > 0 ? activateUrl.Substring(0, slash) + "/device-report" : string.Empty;
        }

        private static bool IsDefaultDataDirectory(string dataDirectory)
        {
            try
            {
                string standard = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    OptiPaie.Common.Constants.AppConstants.DataFolderName);
                return string.Equals(Path.GetFullPath(dataDirectory).TrimEnd('\\'), Path.GetFullPath(standard).TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static AppServices Build(AppConfiguration configuration)
        {
            // Refuse to run from a shared/network location BEFORE touching the database: an SQLite
            // file opened from two machines over a share is silently corrupted. Throws a bilingual,
            // non-technical DataPathException that startup shows as-is. (A local path — the default
            // %AppData% — passes untouched, so no existing customer is affected.)
            DataPathGuard.Validate(configuration.DataDirectory);

            ILogger logger = new FileLogger(Path.Combine(configuration.DataDirectory, "Logs", AppConstants.LogFileName));

            // 1.54.0: a PC that joined a company works on its own copy, apart from anything already here.
            string home = configuration.DataDirectory;
            MemberFile joined = OnlineFile.Read<MemberFile>(OnlineFile.Member(home), new DpapiLocalCipher(logger));
            if (joined != null) configuration = new AppConfiguration(OnlineFile.MemberData(home), configuration.DefaultLanguage);

            var bootstrapper = new DatabaseBootstrapper(configuration);
            SqliteConnectionFactory connectionFactory = bootstrapper.Initialize();

            IUnitOfWorkFactory unitOfWorkFactory = new UnitOfWorkFactory(connectionFactory);
            IDatabaseBackupProvider backupProvider = new SqliteBackupProvider(connectionFactory, configuration);

            // 1.51.0: the file remembers which program version opened it last (and the highest one).
            // An older program does not write these; the loan ledger itself is checked against the
            // repayment rows on every month (LoanService.EnsureLedgerInLine), so a gap is always caught.
            RecordProgramVersion(unitOfWorkFactory);

            // Service-layer authorization choke point. Created now (empty), passed into every
            // write-capable service, and Bind-ed to the real session once it exists (below). Until
            // then — and whenever the login gate is off — it reports "not enforced" = full access,
            // so existing installs behave exactly as before.
            var access = new SessionAccessContext();

            var companyService = new CompanyService(unitOfWorkFactory, new CompanyValidator(), access);
            var employeeService = new EmployeeService(unitOfWorkFactory, new EmployeeValidator(), access);
            var elementService = new PayrollElementService(unitOfWorkFactory, new PayrollElementValidator(), access);
            var configurationService = new ConfigurationService(unitOfWorkFactory, access); // IRG/CNAS switch: admin-only write
            var settingsService = new SettingsService(unitOfWorkFactory);
            var archiveService = new ArchiveService(unitOfWorkFactory, access);
            var attendanceService = new AttendanceService(unitOfWorkFactory, access);
            var leaveService = new LeaveService(unitOfWorkFactory, access);
            var loanService = new LoanService(unitOfWorkFactory, access);
            var contractService = new ContractService(unitOfWorkFactory, access);
            var performanceService = new PerformanceService(unitOfWorkFactory, access);
            var assetService = new AssetService(unitOfWorkFactory, access);
            var departmentService = new DepartmentService(unitOfWorkFactory, access);
            var trainingService = new TrainingService(unitOfWorkFactory, access);
            var atsService = new AtsService(unitOfWorkFactory, new EmployeeValidator(), access);
            var certificateService = new WorkCertificateService(unitOfWorkFactory, access);
            var dashboardService = new DashboardService(
                companyService, employeeService, contractService, leaveService, loanService,
                attendanceService, atsService, assetService, trainingService, access);
            var reportService = new ReportService(
                companyService, employeeService, attendanceService, leaveService, loanService,
                atsService, assetService, trainingService, access);
            reportService.Performance = performanceService;
            reportService.Contracts = contractService;
            reportService.Archive = archiveService; // 1.63.0: the « employés sans contrat » report reads saved payslips
            var notificationService = new NotificationService(
                companyService, employeeService, contractService, leaveService, trainingService, performanceService);

            // CNAS declarations (DAC/DAS) — read-only over persisted payroll + identity data.
            var cnasDeclarationService = new CnasDeclarationService(
                companyService, employeeService, archiveService, configurationService, access);

            // ATS/DRT official attestations — auto-fill the CNAS .docx templates from employee files.
            var atsDrtDocumentService = new AtsDrtDocumentService(companyService, employeeService, archiveService);

            // Audit trail. Wired into the lifecycle events of the modules through the
            // optional sink, so history is recorded without changing any service ctor.
            var auditService = new AuditService(unitOfWorkFactory, logger);
            leaveService.Audit = auditService;
            configurationService.Audit = auditService; // IRG/CNAS switch changes: who, when, old → new
            contractService.Audit = auditService;
            loanService.Audit = auditService;
            assetService.Audit = auditService;
            employeeService.Audit = auditService;   // employee lifecycle + salary changes
            attendanceService.Audit = auditService; // 1.73.0: who changed a day the fingerprint device had written
            atsService.Audit = auditService;         // recruitment: candidate hired -> employee
            // 1.63.0: where employees « sans contrat » appear - customer settings on one card (Paramètres), every change audited.
            var withoutContractRules = new WithoutContractRules(settingsService) { Audit = auditService, Access = access };
            reportService.Rules = withoutContractRules;
            certificateService.Rules = withoutContractRules;
            cnasDeclarationService.Rules = withoutContractRules;
            var backupService = new BackupService(backupProvider, unitOfWorkFactory, configuration, logger, access);
            var localizationService = new LocalizationService();
            notificationService.IsArabic = () => localizationService.IsRightToLeft; // the bell speaks the language of the program
            var userService = new UserService(unitOfWorkFactory, settingsService, access);
            userService.Audit = auditService;        // user management + login-gate changes

            IPayrollEngine engine = new PayrollCalculationEngine();
            // PART 2 — the pre-issue sanity guard, with the audit sink so an acknowledged
            // suspicious payslip records WHO issued it. Sanity service defaults inside.
            var payrollService = new PayrollService(
                unitOfWorkFactory, configurationService, engine, access, new PayslipSanityService(), auditService);
            // 0048: a payslip and its loan/advance deductions are saved in ONE transaction.
            payrollService.LoanRecorder = loanService;
            // 1.49.0: the worker always keeps his minimum (company setting, default one third of the net).
            payrollService.RecoveryFloor = loanService;

            // Payslip correction / deletion / restore. Re-runs the SAME engine (via Preview) and
            // persists the result; the payslip status change and the loan reversal/re-application
            // commit in one transaction. Audit + actor are wired below with the other sinks.
            var payslipRevisionService = new PayslipRevisionService(
                unitOfWorkFactory, payrollService, configurationService, loanService, access);
            payslipRevisionService.Audit = auditService; // payslip correction / cancellation / restore

            // Employee import/export (xlsx/csv, atomic bulk import). Shares the same EmployeeValidator
            // as manual entry so the import enforces identical rules, nothing stricter.
            var employeeImportExport = new OptiPaie.Services.ImportExport.EmployeeImportExportService(
                unitOfWorkFactory, new EmployeeValidator(), access);
            employeeImportExport.Audit = auditService;
            employeeImportExport.Rules = withoutContractRules;

            // Licensing (provider-agnostic). Only SupabaseLicenseBackend knows the
            // backend is Supabase; everything else depends on the interfaces. No
            // network I/O happens here — the service only reads/verifies the local
            // cache, so startup stays instant and fully offline-capable.
            LicensingOptions licensingOptions = LicensingConfig.Build();
            if (IsTestHost && TestLicensingOptions != null) licensingOptions = TestLicensingOptions(licensingOptions);
            IModuleRegistry moduleRegistry = new ModuleRegistry();
            ISignedLicenseVerifier verifier = new Ed25519LicenseVerifier(licensingOptions, logger);
            IDeviceIdentity deviceIdentity = new WmiDeviceIdentity();
            ILocalCipher cipher = new DpapiLocalCipher(logger);
            ILicenseBackend licenseBackend = new SupabaseLicenseBackend(licensingOptions, logger);
            ILicenseStore licenseStore = new SqliteLicenseStore(connectionFactory);
            ITrialStore trialStore = new SqliteTrialStore(connectionFactory);
            ITrialService trialService = new TrialService(trialStore, cipher, logger);
            // 1.56.0: a second copy of the granted licence outside the database (sealed to this Windows
            // installation). The normal install also keeps one in the machine's program-data folder, so a
            // restored old backup or a lost database never loses the licence; a test/sandbox folder keeps
            // its copy to itself.
            var grantPaths = new System.Collections.Generic.List<string> { Path.Combine(configuration.DataDirectory, "licence.grant") };
            if (!IsTestHost && IsDefaultDataDirectory(configuration.DataDirectory))
            {
                grantPaths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OptiPaie PRO", "licence.grant"));
            }
            ILicenseGrant licenseGrant = new LicenseGrantFile(grantPaths, logger);
            ILicensingService licensingService = new LicensingService(
                licenseBackend, verifier, deviceIdentity, licenseStore, cipher, licensingOptions, logger, licenseGrant,
                IsTestHost ? TestLicensingClock : null);
            ILicenseGate licenseGate = joined != null ? (ILicenseGate)new OnlineLicence(joined) : new LicenseGate(licensingService, trialService);
            IAccessController accessController = joined != null ? (IAccessController)new OnlineLicence(joined) : new AccessGate(licensingService, trialService);

            // The single local customer account (login/logout after first activation).
            // Stored in the settings key/value table and DPAPI-wrapped — no migration,
            // no network: sign-in after a logout is fully offline and never re-asks for a key.
            var customerAccountImpl = new CustomerAccountService(settingsService, cipher, logger);
            customerAccountImpl.Audit = auditService; // owner-recovery attempts are audited
            ICustomerAccountService customerAccount = customerAccountImpl;

            // "Activated once" marker (plain settings flag). Lets the startup / reconnection
            // gate trust a prior activation and never re-ask a paying customer for the license.
            // 1.62.0: the mark also lives next to licence.grant (same folders, same rule for a test/sandbox folder).
            IActivationState activationState = new ActivationState(settingsService,
                System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(grantPaths, g => Path.Combine(Path.GetDirectoryName(g), "activated.mark"))));

            // Auto-update. The release channel is injected; the service + metadata source are
            // provider-agnostic and unit-tested. Disabled gracefully (IsSupported=false) on
            // non-installed/dev runs or when unconfigured.
            UpdateOptions updateOptions = UpdateConfig.Build(licensingOptions);
            // Update-source precedence — both IReleaseChannel, so the pop-up, orchestration and
            // offline handling are identical: (1) a self-hosted version.json (simplest: one file
            // carrying the version + installer URL + mandatory flag), else (2) GitHub Releases.
            // Any dev/unconfigured run reports IsSupported=false (no-op).
            //
            // The old Velopack feed rail was REMOVED (2026-08-17): its Setup.exe stub statically
            // imports GetDpiForSystem and cannot launch on Windows 7 SP1. Do not reintroduce it.
            IReleaseChannel releaseChannel;
            IUpdateMetadataSource updateMetadata;
            if (!string.IsNullOrWhiteSpace(updateOptions.VersionJsonUrl))
            {
                var versionJson = new VersionJsonReleaseChannel(updateOptions, logger);
                releaseChannel = versionJson;
                updateMetadata = versionJson; // mandatory flag + notes come from the same manifest
            }
            else
            {
                releaseChannel = new GitHubReleaseChannel(updateOptions, logger);
                updateMetadata = new SupabaseUpdateMetadataSource(updateOptions, logger);
            }
            IUpdateService updateService = new UpdateService(releaseChannel, updateMetadata, updateOptions, logger);

            // PART 3 — read-only exposure diagnostic (exempt allowances / unenforced ceilings).
            var payrollExposureService = new PayrollExposureService(unitOfWorkFactory);

            // Commit 2 — per-company work calendar (weekly pattern, holidays reuse, proration basis).
            var holidayService = new HolidayService(unitOfWorkFactory, access);
            var workCalendarService = new WorkCalendarService(unitOfWorkFactory, holidayService, access);

            AppServices appServices = new AppServices(
                configuration,
                logger,
                companyService,
                employeeService,
                elementService,
                configurationService,
                settingsService,
                archiveService,
                backupService,
                payrollService,
                payslipRevisionService,
                employeeImportExport,
                localizationService,
                moduleRegistry,
                licensingService,
                licenseGate,
                trialService,
                accessController,
                updateService,
                attendanceService,
                leaveService,
                loanService,
                contractService,
                performanceService,
                assetService,
                departmentService,
                trainingService,
                atsService,
                certificateService,
                dashboardService,
                reportService,
                notificationService,
                auditService,
                userService,
                cnasDeclarationService,
                atsDrtDocumentService,
                customerAccount,
                activationState,
                payrollExposureService,
                workCalendarService);

            // Configurable-types + holidays services (post-construction, like leaveService.Audit above).
            appServices.LeaveTypes = new LeaveTypeService(unitOfWorkFactory, access);
            appServices.Holidays = holidayService;
            appServices.DemoData = new DemoDataService(unitOfWorkFactory, backupService, access);
            // Commit 4 — company-wide payroll + the pre-run review (shared by the single and batch screens).
            // 1.46 — standing primes (come back every month) + paid hours, one resolution for both screens.
            appServices.StandingPay = new StandingPayService(unitOfWorkFactory, attendanceService, workCalendarService, access);
            appServices.PayPeriods = new PayPeriodService(unitOfWorkFactory, access) { Audit = auditService };
            // 1.47 — the month-end papers (livre de paie, IRG/CNAS totals, payment lists), read-only.
            appServices.MonthClose = new MonthCloseService(unitOfWorkFactory, cnasDeclarationService) { Rules = withoutContractRules };
            appServices.WithoutContractRules = withoutContractRules;
            // 1.57.0: built here, but it opens no socket and reads nothing until the user presses « Lier une pointeuse ».
            appServices.Search = new OptiPaie.Services.Search.GlobalSearchService(unitOfWorkFactory); // 1.73.0: the search box at the top
            appServices.TimeClock = new OptiPaie.Services.TimeClock.TimeClockService(unitOfWorkFactory, appServices.MonthClose, attendanceService, access)
            {
                Audit = auditService,
                // 1.58.0 — a test host keeps its device reports beside its temporary database, never in this PC's folder.
                ReportStore = new OptiPaie.Services.TimeClock.DeviceReportStore(IsTestHost ? System.IO.Path.Combine(configuration.DataDirectory, "device-reports") : null)
            };
            // 1.58.0 — the device report goes to the licence server's « device-report » function, and only when the
            // customer presses « Envoyer » (nothing is sent otherwise; a test host sends nothing at all).
            if (!IsTestHost)
            {
                appServices.DeviceReportSender = new OptiPaie.Services.TimeClock.DeviceReportSender(
                    DeviceReportUrl(licensingOptions.ActivateUrl), licensingOptions.AnonKey,
                    () => licensingService.Current?.LicenseKey, () => deviceIdentity.GetDeviceId());
            }
            // 1.52.0: the dashboard reads the saved payslips (never today's base salaries) and the calendar.
            dashboardService.MonthClose = appServices.MonthClose;
            dashboardService.WorkCalendar = workCalendarService;
            var batchService = new BatchPayrollService(
                employeeService, elementService, loanService, attendanceService, payrollService,
                contractService, archiveService, licenseGate.IsEnabled, access, workCalendarService,
                appServices.StandingPay);
            batchService.PayWindowOf = appServices.PayPeriods.GetWindow; // 1.67.0 « Période de paie »
            reportService.PayPeriods = appServices.PayPeriods;
            batchService.NetFloor = () => configurationService.GetLegalSnapshot().Snmg; // 0048 plan flag
            // 0048: redoing a month already issued cancels the old payslip first (its loans given back).
            batchService.CancelPayslip = (id, reason) => payslipRevisionService.Cancel(id, reason);
            appServices.Batch = batchService;

            // Bind the service-layer authorization choke point to the real session now that it exists.
            // Enforcement activates only while the login gate is on AND a user exists; the signed-in
            // role then drives AccessPolicy at every write-capable service.
            access.Bind(appServices.Session, userService, customerAccount);
            appServices.Authorization = access; // the UI gates navigation/actions from the same context

            // First-launch-after-upgrade owner setup: establishes the OWNER (adopt the existing
            // account in place, or create one) without ever touching the business data. Audited.
            var ownerSetup = new OptiPaie.Services.Startup.OwnerSetupService(
                settingsService, customerAccount, companyService, logger);
            ownerSetup.Audit = auditService;
            appServices.OwnerSetup = ownerSetup;
            appServices.DeviceIdentity = deviceIdentity; // recovery screen shows the install fingerprint

            // Attribute every audit entry to WHO performed it. Evaluated at record time so it
            // always reflects the CURRENT session: the signed-in local user (username), else the
            // owner account (email), else null → AuditService falls back to a generic actor.
            auditService.ActorProvider = () =>
            {
                UserSession session = appServices.Session;
                if (session != null && session.IsAuthenticated && session.Current != null &&
                    !string.IsNullOrWhiteSpace(session.Current.Username))
                {
                    return session.Current.Username;
                }

                OptiPaie.Core.Licensing.ICustomerAccountService owner = appServices.CustomerAccount;
                if (owner != null && owner.IsSignedIn && !string.IsNullOrWhiteSpace(owner.Email))
                {
                    return owner.Email;
                }

                return null;
            };

            // The payslip revision service records WHO corrected/cancelled on the payslip row itself.
            // Reuse the exact same actor resolution as the audit log, so the two always agree.
            payslipRevisionService.ActorProvider = auditService.ActorProvider;
            // 1.63.0: the same WHO on an employee's « avec / sans contrat » row.
            employeeService.ActorProvider = auditService.ActorProvider;
            ((PayPeriodService)appServices.PayPeriods).ActorProvider = auditService.ActorProvider;
            try { employeeService.PurgeBin(); } // 1.67.0: the bin keeps 30 days
            catch (Exception ex) { logger.Error("EmployeeBin", ex); }

            // Scope every audit entry to the ACTIVE company, resolved at record time. This is the
            // single choke point through which all module writes pass, so no call site can forget
            // to tag its entry — the per-company journal can never leak one client's actions into
            // another's. Null when no company is active yet (e.g. demo seeding before login): the
            // entry is stored with CompanyId NULL and stays out of every per-company journal.
            auditService.CompanyProvider = () =>
            {
                long id = appServices.CompanyContext.ActiveId;
                return id > 0 ? id : (long?)null;
            };

            // 1.54.0, the online option. Off (no file of its own) = both stay idle and nothing is sent or written.
            appServices.HomeDirectory = home;
            var onlineServer = new OnlineServer(licensingOptions.ActivateUrl, licensingOptions.AnonKey);
            if (joined != null)
            {
                appServices.OnlineMember = new OnlineMember(onlineServer, joined, home, deviceIdentity.GetDeviceId(), connectionFactory, cipher, logger);
                connectionFactory.ReplicaGate = appServices.OnlineMember;
                appServices.Session.Current = userService.Get(joined.UserId);
                access.Always = true;
                loanService.LedgerCheckedElsewhere = true;
            }
            else
            {
                appServices.OnlineHost = new OnlineHost(onlineServer, connectionFactory, unitOfWorkFactory, home, cipher, logger,
                    () => new { productKey = licensingOptions.ProductKey, licenseKey = licensingService.Current.LicenseKey, deviceId = licensingService.DeviceId });
            }

            return appServices;
        }
    }
}
