using OptiPaie.Common.Configuration;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Updates;
using OptiPaie.Localization;

namespace OptiPaie.Desktop.Composition
{
    /// <summary>
    /// The composed application services for the WPF client. Same shape as the original
    /// composition, but without the DevExpress reporting service — documents are now
    /// produced by the WPF layer. Everything is exposed through interfaces.
    /// </summary>
    public sealed class AppServices
    {
        public AppServices(
            AppConfiguration configuration,
            ILogger logger,
            ICompanyService companies,
            IEmployeeService employees,
            IPayrollElementService payrollElements,
            IConfigurationService configurationService,
            ISettingsService settings,
            IArchiveService archive,
            IBackupService backup,
            IPayrollService payroll,
            IPayslipRevisionService payslipRevision,
            IEmployeeImportExportService employeeImportExport,
            ILocalizationService localization,
            IModuleRegistry modules,
            ILicensingService licensing,
            ILicenseGate licenseGate,
            ITrialService trial,
            IAccessController access,
            IUpdateService update,
            IAttendanceService attendance,
            ILeaveService leave,
            ILoanService loans,
            IContractService contracts,
            IPerformanceService performance,
            IAssetService assets,
            IDepartmentService departments,
            ITrainingService training,
            IAtsService ats,
            IWorkCertificateService certificates,
            IDashboardService dashboard,
            IReportService reports,
            INotificationService notifications,
            IAuditService audit,
            IUserService users,
            ICnasDeclarationService cnasDeclarations,
            IAtsDrtDocumentService atsDrtDocuments,
            ICustomerAccountService customerAccount,
            IActivationState activationState,
            IPayrollExposureService payrollExposure,
            IWorkCalendarService workCalendar)
        {
            Configuration = configuration;
            Logger = logger;
            Companies = companies;
            Employees = employees;
            PayrollElements = payrollElements;
            ConfigurationService = configurationService;
            Settings = settings;
            Archive = archive;
            Backup = backup;
            Payroll = payroll;
            PayslipRevision = payslipRevision;
            EmployeeImportExport = employeeImportExport;
            Localization = localization;
            Modules = modules;
            Licensing = licensing;
            LicenseGate = licenseGate;
            Trial = trial;
            Access = access;
            Update = update;
            Attendance = attendance;
            Leave = leave;
            Loans = loans;
            Contracts = contracts;
            Performance = performance;
            Assets = assets;
            Departments = departments;
            Training = training;
            Ats = ats;
            Certificates = certificates;
            Dashboard = dashboard;
            Reports = reports;
            Notifications = notifications;
            Audit = audit;
            Users = users;
            CnasDeclarations = cnasDeclarations;
            PayrollExposure = payrollExposure;
            WorkCalendar = workCalendar;
            AtsDrtDocuments = atsDrtDocuments;
            CustomerAccount = customerAccount;
            ActivationState = activationState;
        }

        /// <summary>
        /// Whether THIS machine has ever completed a license activation. Once true, the
        /// startup / reconnection gate never re-asks for the license.
        /// </summary>
        public IActivationState ActivationState { get; }

        /// <summary>Local user accounts &amp; the optional login gate.</summary>
        public IUserService Users { get; }

        /// <summary>
        /// The single local customer account (email + password) that drives the app's
        /// login / logout after the first activation — offline, independent of the license.
        /// </summary>
        public ICustomerAccountService CustomerAccount { get; }

        /// <summary>The current login session (who is signed in and their role).</summary>
        public UserSession Session { get; } = new UserSession();

        /// <summary>
        /// The service-layer authorization context (the same instance the services enforce with), so
        /// the UI gates navigation/actions from the one source of truth. Set by composition; null
        /// until then is treated as "not enforced" (show everything).
        /// </summary>
        public OptiPaie.Core.Security.IAccessContext Authorization { get; set; }

        /// <summary>
        /// The first-launch-after-upgrade owner-setup path (adopt an existing account as owner, or
        /// create one, and backfill the recovery code). Set by composition.
        /// </summary>
        public OptiPaie.Services.Startup.OwnerSetupService OwnerSetup { get; set; }

        /// <summary>
        /// Stable device identity — used by the recovery screen to show the install fingerprint when
        /// the customer has lost BOTH the password and the recovery code (the vendor procedure). Set
        /// by composition.
        /// </summary>
        public OptiPaie.Core.Licensing.IDeviceIdentity DeviceIdentity { get; set; }

        private CompanyContext _companyContext;

        /// <summary>
        /// The app-wide active-company selection shared by the header selector and every
        /// module. Created lazily from the company service so no composition change is needed.
        /// </summary>
        public CompanyContext CompanyContext => _companyContext ?? (_companyContext = new CompanyContext(Companies));

        public AppConfiguration Configuration { get; }
        public ILogger Logger { get; }
        public ICompanyService Companies { get; }
        public IEmployeeService Employees { get; }
        public IPayrollElementService PayrollElements { get; }
        public IConfigurationService ConfigurationService { get; }
        public ISettingsService Settings { get; }
        public IArchiveService Archive { get; }
        public IBackupService Backup { get; }
        public IPayrollService Payroll { get; }

        /// <summary>Correct / cancel / restore a saved payslip, with atomic downstream consistency.</summary>
        public IPayslipRevisionService PayslipRevision { get; }

        /// <summary>Import / export of employees for the active company (xlsx/csv, atomic bulk import).</summary>
        public IEmployeeImportExportService EmployeeImportExport { get; }

        public ILocalizationService Localization { get; }

        /// <summary>Catalogue of licensable modules (nav is generated from this).</summary>
        public IModuleRegistry Modules { get; }

        /// <summary>Licensing orchestrator (activation, synchronization, offline verification).</summary>
        public ILicensingService Licensing { get; }

        /// <summary>Read-only gate the UI uses to unlock or lock (🔒) each module.</summary>
        public ILicenseGate LicenseGate { get; }

        /// <summary>Offline 48-hour trial manager.</summary>
        public ITrialService Trial { get; }

        /// <summary>Combined access decision (license + trial) for startup gating.</summary>
        public IAccessController Access { get; }

        /// <summary>Auto-update service (version.json / GitHub Releases).</summary>
        public IUpdateService Update { get; }

        /// <summary>Attendance module (premium) — shares Employees/Companies.</summary>
        public IAttendanceService Attendance { get; }

        /// <summary>Leave module (premium) — writes approved days into Attendance.</summary>
        public ILeaveService Leave { get; }

        /// <summary>CRUD of configurable leave types (wired post-construction by the composition root).</summary>
        public ILeaveTypeService LeaveTypes { get; set; }

        /// <summary>Public-holidays calendar (wired post-construction by the composition root).</summary>
        public IHolidayService Holidays { get; set; }

        /// <summary>Finds and removes the trial demo company (administrator-only, backup first).</summary>
        public OptiPaie.Services.DemoDataService DemoData { get; set; }

        /// <summary>Loans module (premium) — feeds instalments into payroll as deductions.</summary>
        public ILoanService Loans { get; }

        /// <summary>Contracts module (premium) — syncs the shared employee's terms.</summary>
        public IContractService Contracts { get; }

        /// <summary>Performance module (premium) — pulls attendance context live.</summary>
        public IPerformanceService Performance { get; }

        /// <summary>Assets module (premium) — company property assigned to shared employees.</summary>
        public IAssetService Assets { get; }

        /// <summary>Per-company departments — the backbone of the evaluation module and the employee dropdown.</summary>
        public IDepartmentService Departments { get; }

        /// <summary>Training module (premium) — sessions with shared-employee enrolments.</summary>
        public ITrainingService Training { get; }

        /// <summary>Recruitment/ATS module (premium) — creates the shared employee on hire.</summary>
        public IAtsService Ats { get; }

        /// <summary>Work-certificates module (premium) — renders live from the shared records.</summary>
        public IWorkCertificateService Certificates { get; }

        /// <summary>Executive dashboard aggregation across every HR module (read-only).</summary>
        public IDashboardService Dashboard { get; }

        /// <summary>Reports Center — cross-module report library (read-only).</summary>
        public IReportService Reports { get; }

        /// <summary>Central notification engine — cross-module alerts for the bell (read-only).</summary>
        public INotificationService Notifications { get; }

        /// <summary>Audit trail — records lifecycle changes and serves history/activity feeds.</summary>
        public IAuditService Audit { get; }

        /// <summary>CNAS declarations (DAC/DAS) — read-only over persisted payroll, company-scoped.</summary>
        public ICnasDeclarationService CnasDeclarations { get; }
        public IPayrollExposureService PayrollExposure { get; }
        public IWorkCalendarService WorkCalendar { get; }

        /// <summary>Company-wide payroll + the pre-run review table. Set post-construction (needs the license gate).</summary>
        public IBatchPayrollService Batch { get; set; }

        /// <summary>Primes that come back every month + the hours the month pays (one resolution for both payroll screens).</summary>
        public IStandingPayService StandingPay { get; set; }

        /// <summary>1.67.0 « Période de paie »: which days each pay month covers.</summary>
        public IPayPeriodService PayPeriods { get; set; }

        /// <summary>The month-end papers from the saved payslips: livre de paie, IRG/CNAS totals, payment lists.</summary>
        public IMonthCloseService MonthClose { get; set; }

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public OptiPaie.Services.WithoutContractRules WithoutContractRules { get; set; }

        /// <summary>1.57.0, the fingerprint device (« Lier une pointeuse »): idle until the button is pressed.</summary>
        public OptiPaie.Services.TimeClock.ITimeClockService TimeClock { get; set; }

        /// <summary>1.58.0 — sends ONE device report to the support, only when the customer presses « Envoyer ».</summary>
        public OptiPaie.Services.TimeClock.DeviceReportSender DeviceReportSender { get; set; }

        /// <summary>1.54.0, the online option: the administrator's side (idle while the option is off)...</summary>
        public OptiPaie.Services.Online.OnlineHost OnlineHost { get; set; }

        /// <summary>...or this PC is an online user's PC. Null everywhere else.</summary>
        public OptiPaie.Services.Online.OnlineMember OnlineMember { get; set; }

        /// <summary>The folder of the program's own data on this PC.</summary>
        public string HomeDirectory { get; set; }

        /// <summary>ATS/DRT official attestations — fills the CNAS .docx templates from employee files.</summary>
        public IAtsDrtDocumentService AtsDrtDocuments { get; }

        /// <summary>1.73.0 — the search box at the top of the window (read-only).</summary>
        public OptiPaie.Services.Search.IGlobalSearchService Search { get; set; }
    }
}
