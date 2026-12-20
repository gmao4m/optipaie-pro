using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    // ---- section row view-models (all read-only projections) -------------------

    public sealed class ProfileContractRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly bool _canSeeSalary;
        public ProfileContractRow(ContractSummary s, bool canSeeSalary = true) { S = s; _canSeeSalary = canSeeSalary; }
        public ContractSummary S { get; }
        public string TypeLabel => EnumLabels.ContractLabel(S.Type);
        public string TypeKind => S.Type == ContractType.Cdi ? "accent" : S.Type == ContractType.Cdd ? "pending" : "neutral";
        public string StatusLabel => ContractLabels.Status(S.Status);
        public string StatusKind =>
            S.Status == ContractStatus.Active ? "success" :
            S.Status == ContractStatus.Expired ? "danger" :
            S.Status == ContractStatus.Renewed ? "accent" : "neutral";
        public string Position => S.Position;
        public string SalaryText => OptiPaie.Core.Security.SalaryVisibility.Text(S.BaseSalary, _canSeeSalary, Fr);
        public string PeriodText => S.StartDate.ToString("dd/MM/yyyy", Fr) + " → " +
                                    (S.EndDate.HasValue ? S.EndDate.Value.ToString("dd/MM/yyyy", Fr) : "—");
        public bool IsCurrent => S.Status == ContractStatus.Active;
    }

    public sealed class ProfilePayslipRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfilePayslipRow(long payslipId, int year, int month, decimal net)
        { PayslipId = payslipId; Year = year; Month = month; NetText = net.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da; }
        public long PayslipId { get; }
        public int Year { get; }
        public int Month { get; }
        // 1.64.0: Arabic month names on an Arabic screen.
        public string PeriodText => (Month >= 1 && Month <= 12 ? OptiPaie.Desktop.Localization.UiMonths.Name(Month, Fr.DateTimeFormat.GetMonthName(Month)) : Month.ToString()) + " " + Year;
        public string NetText { get; }
    }

    public sealed class ProfileLeaveRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileLeaveRow(LeaveRequest r) { R = r; }
        public LeaveRequest R { get; }
        public string TypeLabel => LeaveLabels.Type(R.Type);
        public string PeriodText => R.StartDate.ToString("dd/MM/yyyy", Fr) + " → " + R.EndDate.ToString("dd/MM/yyyy", Fr);
        public string DaysText => R.Days.ToString("0.##", Fr);
        public string StatusLabel => LeaveLabels.Status(R.Status);
        public string StatusKind =>
            R.Status == LeaveStatus.Approved ? "success" :
            R.Status == LeaveStatus.Pending ? "pending" :
            R.Status == LeaveStatus.Rejected ? "danger" : "neutral";
    }

    public sealed class ProfileLoanRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileLoanRow(LoanSummary s) : this(s, null) { }

        /// <param name="schedule">The loan's schedule (0048): months withheld, then months to come.</param>
        public ProfileLoanRow(LoanSummary s, System.Collections.Generic.IReadOnlyList<LoanScheduleLine> schedule)
        {
            S = s;
            Schedule = schedule ?? new System.Collections.Generic.List<LoanScheduleLine>();
        }

        public LoanSummary S { get; }
        public System.Collections.Generic.IReadOnlyList<LoanScheduleLine> Schedule { get; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        /// <summary>« Avance sur salaire » / « Prêt ».</summary>
        public string TypeLabel => LoanLabels.Type(S.Type);

        /// <summary>Granted · withheld · still owed (0048).</summary>
        public string TotalsText => string.Format(Fr, L("Profile_LoanTotals"),
            S.Principal.ToString("N2", Fr), S.Repaid.ToString("N2", Fr), S.Outstanding.ToString("N2", Fr))
            + (S.Carry > 0m ? "  ·  " + string.Format(Fr, L("Profile_LoanCarry"), S.Carry.ToString("N2", Fr)) : string.Empty);

        /// <summary>The next payroll month that will take an instalment.</summary>
        public string NextText
        {
            get
            {
                // 1.59.0: « échéance 2 sur 3 · sera retenu sur la paie de janvier 2027 », from the schedule.
                LoanScheduleLine next = S.Status == LoanStatus.Active ? LoanPlan.Next(Schedule) : null;
                if (next != null)
                    return LoanPlan.InstalmentOf(next.InstallmentNo, LoanPlan.Count(Schedule)) + "  ·  " + LoanPlan.WillBeWithheld(next.Year, next.Month);
                return S.NextYear.HasValue && S.NextMonth.HasValue
                    ? string.Format(Fr, L("Profile_LoanNext"), LoanPlan.MonthName(S.NextYear.Value, S.NextMonth.Value))
                    : L("Profile_LoanNoNext");
            }
        }

        /// <summary>The schedule month by month: ✓ = withheld, ✋ = repaid by hand, then the months to come.</summary>
        public string ScheduleText
        {
            get
            {
                if (Schedule.Count == 0) return string.Empty;
                var parts = new System.Collections.Generic.List<string>();
                foreach (LoanScheduleLine l in Schedule)
                {
                    if (l.Deferred)
                    {
                        // 1.50.0: a month the employer postponed - « 12/2026 reportée 10 000 ».
                        parts.Add("⏸ " + LoanPlan.MonthName(l.Year, l.Month) + " " + L("Batch_LoanPostponed") + " " + l.Postponed.ToString("N0", Fr));
                        continue;
                    }

                    string mark = l.Done ? (l.ByHand ? "✋ " : "✓ ") : string.Empty;
                    parts.Add(mark + LoanPlan.MonthName(l.Year, l.Month) + " " + l.Amount.ToString("N0", Fr)
                        + (l.Postponed > 0m ? " (" + L("Profile_LoanPostponed") + " " + l.Postponed.ToString("N0", Fr) + ")" : string.Empty));
                }

                return L("LoanEdit_Schedule") + " " + string.Join("  ·  ", parts);
            }
        }
        public string PrincipalText => S.Principal.ToString("N2", Fr);
        public string OutstandingText => S.Outstanding.ToString("N2", Fr);
        public string InstallmentText => S.MonthlyInstallment.ToString("N2", Fr);
        public string RemainingText => S.RemainingInstallments + " × ";
        public string StatusLabel => LoanLabels.Status(S.Status);
        public string StatusKind =>
            S.Status == LoanStatus.Active ? "accent" :
            S.Status == LoanStatus.Settled ? "success" :
            S.Status == LoanStatus.Suspended ? "pending" : "neutral";
    }

    public sealed class ProfileAssetRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileAssetRow(AssetAssignmentSummary a) { A = a; }
        public AssetAssignmentSummary A { get; }
        public string AssetName => A.AssetName;
        public string AssignedText => A.AssignedDate.ToString("dd/MM/yyyy", Fr);
        public string ReturnedText => A.ReturnedDate.HasValue ? A.ReturnedDate.Value.ToString("dd/MM/yyyy", Fr) : "—";
        public bool IsOpen => A.ReturnedDate == null;
        public string StatusLabel => OptiPaie.Desktop.Localization.TranslationSource.Instance[IsOpen ? "Profile_AssetHeld" : "Profile_AssetReturned"];
        public string StatusKind => IsOpen ? "accent" : "neutral";

        /// <summary>1.53.0: the item's value, « 85 000 DA ».</summary>
        public string ValueText => A.PurchaseValue > 0m ? A.PurchaseValue.ToString("N0", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—";
    }

    public sealed class ProfileTrainingRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileTrainingRow(TrainingHistoryItem t) : this(t, null) { }

        public ProfileTrainingRow(TrainingHistoryItem t, Action<ProfileTrainingRow> print)
        {
            T = t;
            PrintCommand = new RelayCommand(() => print?.Invoke(this));
        }

        public TrainingHistoryItem T { get; }

        /// <summary>1.53.0: prints the attestation de formation (FR + AR).</summary>
        public System.Windows.Input.ICommand PrintCommand { get; }

        /// <summary>« 12 000 DA » (the session's cost), « — » when none.</summary>
        public string CostText => T.Cost > 0m ? T.Cost.ToString("N0", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—";

        /// <summary>« expire le 30/06/2027 » - only a date the user typed; empty when none.</summary>
        public string ExpiryText => T.ExpiryDate.HasValue ? T.ExpiryDate.Value.ToString("dd/MM/yyyy", Fr) : "—";
        public bool IsExpired => T.ExpiryDate.HasValue && T.ExpiryDate.Value.Date < DateTime.Today;
        public string Title => T.Title;
        public string Provider => T.Provider;
        public string DateText => T.StartDate.ToString("dd/MM/yyyy", Fr);
        public string ResultLabel => TrainingLabels.Result(T.Result);
        public string CertificateText => string.IsNullOrWhiteSpace(T.CertificateRef) ? "—" : T.CertificateRef;
        public string StatusKind =>
            T.Result == TrainingResult.Completed ? "success" :
            T.Result == TrainingResult.Failed ? "danger" : "neutral";
    }

    public sealed class ProfileEvalRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileEvalRow(EvaluationSummary e) : this(e, null, null) { }

        public ProfileEvalRow(EvaluationSummary e, Action<ProfileEvalRow> print, Action<ProfileEvalRow> prime)
        {
            E = e;
            PrintCommand = new RelayCommand(() => print?.Invoke(this));
            PrimeCommand = new RelayCommand(() => prime?.Invoke(this));
        }

        public EvaluationSummary E { get; }

        /// <summary>1.53.0: the evaluation sheet (FR + AR, signed by the employee and the manager).</summary>
        public System.Windows.Input.ICommand PrintCommand { get; }

        /// <summary>1.53.0: « Créer une prime » - the user types the amount; never automatic.</summary>
        public System.Windows.Input.ICommand PrimeCommand { get; }

        public string DateText => E.EvaluatedDate.HasValue ? E.EvaluatedDate.Value.ToString("dd/MM/yyyy", Fr) : "—";
        public string EvaluatorText => string.IsNullOrWhiteSpace(E.Evaluator) ? "—" : E.Evaluator;
        public string Title => string.IsNullOrEmpty(E.PeriodName) ? "—" : E.PeriodName;
        public double ProgressValue => (double)E.TotalScore;
        public string ProgressText => E.TotalScore.ToString("0.#", Fr) + " / 100";
        public string StatusLabel => Performance.PerfLabels.BandLabel(E.Band);
        public string StatusKind => Performance.PerfLabels.BandKind(E.Band);
    }

    public sealed class ProfileBehaviorRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public ProfileBehaviorRow(BehaviorEntry b) { B = b; }
        public BehaviorEntry B { get; }
        public string DateText => B.OccurredAt.ToString("dd/MM/yyyy", Fr);
        public string Title => B.IsPositive ? "👍" : "👎";
        public string Detail => B.Note;
        public string ValueText => string.Empty;
    }

    /// <summary>
    /// The 360° employee profile — a read-only hub that pulls every module's data for one
    /// person live through the existing services. It stores nothing; each open re-reads.
    /// </summary>
    public sealed class EmployeeProfileViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly long _employeeId;
        private readonly Action<string> _navigate;
        private readonly FicheService _fiche = new FicheService();

        private Employee _employee;
        private Company _company;

        public EmployeeProfileViewModel(AppServices services, long employeeId, Action<string> navigate)
        {
            _services = services;
            _fiche.Access = services.Authorization; // payslip print/export follows the role
            _employeeId = employeeId;
            _navigate = navigate;

            EditCommand = new RelayCommand(Edit);
            EndContractCommand = new RelayCommand(EndContract);
            DeleteCommand = new RelayCommand(Delete);
            ExportCommand = new RelayCommand(ExportDossier);
            ReopenPayslipCommand = new RelayCommand(p => ReopenPayslip(p as ProfilePayslipRow));
            GoContractsCommand = new RelayCommand(() => Go(ModuleKeys.Contracts));
            GoAttendanceCommand = new RelayCommand(() => Go(ModuleKeys.Attendance));
            GoLeaveCommand = new RelayCommand(() => Go(ModuleKeys.Leave));
            GoLoansCommand = new RelayCommand(() => Go(ModuleKeys.Loans));
            OpenLoanCommand = new RelayCommand(p => OpenLoan(p as ProfileLoanRow));
            GoAssetsCommand = new RelayCommand(() => Go(ModuleKeys.Assets));
            GoTrainingCommand = new RelayCommand(() => Go(ModuleKeys.Training));
            GoPerformanceCommand = new RelayCommand(() => Go(ModuleKeys.Performance));
            GoPayrollCommand = new RelayCommand(() => Go("archive"));

            Load();
        }

        // -- collections (live projections) ----------------------------------
        public ObservableCollection<ProfileContractRow> Contracts { get; } = new ObservableCollection<ProfileContractRow>();
        public ObservableCollection<ProfilePayslipRow> Payslips { get; } = new ObservableCollection<ProfilePayslipRow>();
        public ObservableCollection<ProfileLeaveRow> LeaveRequests { get; } = new ObservableCollection<ProfileLeaveRow>();
        public ObservableCollection<ProfileLoanRow> Loans { get; } = new ObservableCollection<ProfileLoanRow>();
        public ObservableCollection<ProfileAssetRow> Assets { get; } = new ObservableCollection<ProfileAssetRow>();
        public ObservableCollection<ProfileTrainingRow> Training { get; } = new ObservableCollection<ProfileTrainingRow>();
        public ObservableCollection<ProfileEvalRow> Evaluations { get; } = new ObservableCollection<ProfileEvalRow>();
        public ObservableCollection<ProfileBehaviorRow> Behaviors { get; } = new ObservableCollection<ProfileBehaviorRow>();

        // -- header ----------------------------------------------------------
        public string FullName { get; private set; } = "—";
        public string Initials { get; private set; } = "?";
        public string Poste { get; private set; }
        public string Department { get; private set; }
        public string HireDateText { get; private set; }
        public string Matricule { get; private set; }
        public string ContractTypeLabel { get; private set; }
        public string ContractTypeKind { get; private set; } = "neutral";
        public string StatusLabel { get; private set; }
        public string StatusKind { get; private set; } = "neutral";

        /// <summary>1.63.0: « Avec contrat / Sans contrat » this month, and his periods (both, once it changed).</summary>
        public string KindLabel { get; private set; }
        public string KindKind { get; private set; } = "neutral";
        public string KindPeriodsText { get; private set; }
        public bool HasKindPeriods => !string.IsNullOrEmpty(KindPeriodsText);

        // -- attendance summary (current month) ------------------------------
        public string AttendancePeriod { get; private set; }
        public string PresentText { get; private set; } = "0";
        public string AbsentText { get; private set; } = "0";
        public string LateText { get; private set; } = "0";
        public string OnLeaveText { get; private set; } = "0";

        // -- leave balance ---------------------------------------------------
        public string LeaveEntitlementText { get; private set; } = "0";
        /// <summary>1.64.0: the reliquat carried from earlier years — the part of « Solde restant » the card did not show.</summary>
        public string LeaveCarriedText { get; private set; } = "0";
        public string LeaveTakenText { get; private set; } = "0";
        public string LeaveRemainingText { get; private set; } = "0";
        public string LeavePendingText { get; private set; } = "0";

        // -- performance snapshot --------------------------------------------
        public string LatestScoreText { get; private set; } = "—";
        public string LatestRatingText { get; private set; }
        public string LatestReviewPeriod { get; private set; }
        public bool HasReview { get; private set; }

        // -- empty-state flags ----------------------------------------------
        public bool HasContracts => Contracts.Count > 0;
        public bool HasPayslips => Payslips.Count > 0;
        public bool HasLeave => LeaveRequests.Count > 0;
        public bool HasLoans => Loans.Count > 0;
        public bool HasAssets => Assets.Count > 0;
        public bool HasTraining => Training.Count > 0;
        public bool HasEvaluations => Evaluations.Count > 0;
        public bool HasBehaviors => Behaviors.Count > 0;
        public bool HasPerformance => HasReview || HasEvaluations || HasBehaviors;

        public ICommand EditCommand { get; }
        public ICommand EndContractCommand { get; }
        public ICommand DeleteCommand { get; }
        public bool CanEditEmployees => ScreenAccess.CanEdit(_services, "employees");
        /// <summary>1.67.0: his contract was ended or he was erased here - the list behind must be read again.</summary>
        public bool ListChanged { get; private set; }
        public string DeletedMessage { get; private set; }

        private void EndContract()
        {
            if (!EmployeeActions.EndContract(_services, _employeeId)) return;
            ListChanged = true;
            Reload();
        }

        private void Delete()
        {
            DeletedMessage = EmployeeActions.Delete(_services, new[] { _employeeId });
            if (DeletedMessage == null) return;
            ListChanged = true;
            RequestClose?.Invoke();
        }

        /// <summary>1.59.0: an advance on the card opens with its whole schedule.</summary>
        public ICommand OpenLoanCommand { get; }

        private void OpenLoan(ProfileLoanRow row)
        {
            if (row == null) return;
            var vm = new LoanDetailViewModel(_services, row.S.LoanId, FullName);
            var window = new OptiPaie.Desktop.Views.LoanDetailWindow { DataContext = vm, Owner = System.Windows.Application.Current.MainWindow };
            foreach (System.Windows.Window w in System.Windows.Application.Current.Windows)
            {
                if (w.IsActive) { window.Owner = w; break; }
            }
            OptiPaie.Desktop.App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }
        public ICommand ExportCommand { get; }
        public ICommand ReopenPayslipCommand { get; }
        public ICommand GoContractsCommand { get; }
        public ICommand GoAttendanceCommand { get; }
        public ICommand GoLeaveCommand { get; }
        public ICommand GoLoansCommand { get; }
        public ICommand GoAssetsCommand { get; }
        public ICommand GoTrainingCommand { get; }
        public ICommand GoPerformanceCommand { get; }
        public ICommand GoPayrollCommand { get; }

        public Action RequestClose { get; set; }

        // ------------------------------------------------------------ loading
        private void Load()
        {
            _employee = _services.Employees.Get(_employeeId);
            if (_employee == null) return;
            _company = _services.Companies.Get(_employee.CompanyId);

            LoadHeader();
            LoadContracts();
            LoadPayroll();
            LoadAttendance();
            LoadLeave();
            LoadLoans();
            LoadAssets();
            LoadTraining();
            LoadPerformance();
        }

        private void LoadHeader()
        {
            FullName = (_employee.LastNameFr + " " + _employee.FirstNameFr).Trim();
            Initials = Initial(_employee.LastNameFr) + Initial(_employee.FirstNameFr);
            Poste = Blank(_employee.Poste);
            Department = Blank(_employee.Department);
            Matricule = _employee.Id.ToString("0000", CultureInfo.InvariantCulture);
            HireDateText = _employee.HireDate.ToString("dd/MM/yyyy", Fr);
            ContractTypeLabel = EnumLabels.ContractLabel(_employee.ContractType);
            ContractTypeKind = _employee.ContractType == ContractType.Cdi ? "accent"
                : _employee.ContractType == ContractType.Cdd ? "pending" : "neutral";

            bool exited = !_employee.IsActive || _employee.ExitDate.HasValue;
            bool onLeave = _services.Leave.GetByEmployee(_employeeId).Any(r =>
                r.Status == LeaveStatus.Approved && r.StartDate.Date <= DateTime.Today && r.EndDate.Date >= DateTime.Today);
            if (exited) { StatusLabel = OptiPaie.Desktop.Localization.TranslationSource.Instance["Profile_StatusExited"]; StatusKind = "danger"; }
            else if (onLeave) { StatusLabel = OptiPaie.Desktop.Localization.TranslationSource.Instance["Profile_StatusOnLeave"]; StatusKind = "pending"; }
            else { StatusLabel = OptiPaie.Desktop.Localization.TranslationSource.Instance["Profile_StatusActive"]; StatusKind = "success"; }

            // 1.63.0: his kind this month, and every period once he has one (« both periods »).
            var tr = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            IReadOnlyList<EmployeeContractKind> kinds = _services.Employees.GetContractKinds(_employeeId);
            bool without = EmployeeContractKind.IsWithoutContract(kinds, DateTime.Today.Year, DateTime.Today.Month);
            KindLabel = tr[without ? "Kind_Without" : "Kind_With"];
            KindKind = without ? "pending" : "neutral";
            KindPeriodsText = kinds.Count == 0 ? null : string.Join("   ·   ",
                EmployeeContractKind.Periods(kinds, _employee.HireDate).Select(per =>
                {
                    string kind = tr[per.WithoutContract ? "Kind_Without" : "Kind_With"];
                    string from = LoanPlan.MonthName(per.FromMonth.Year, per.FromMonth.Month);
                    return per.ToMonth.HasValue
                        ? string.Format(tr["Kind_PeriodFromTo"], kind, from, LoanPlan.MonthName(per.ToMonth.Value.Year, per.ToMonth.Value.Month))
                        : string.Format(tr["Kind_PeriodSince"], kind, from);
                }));
        }

        private void LoadContracts()
        {
            foreach (ContractSummary c in _services.Contracts.GetByEmployee(_employeeId)
                         .OrderByDescending(x => x.StartDate))
            {
                Contracts.Add(new ProfileContractRow(c,
                    OptiPaie.Core.Security.SalaryVisibility.CanSee(_services.Authorization)));
            }
        }

        private void LoadPayroll()
        {
            var runPeriod = new Dictionary<long, PayrollRun>();
            var rows = new List<ProfilePayslipRow>();
            foreach (Payslip p in _services.Archive.GetPayslipsByEmployee(_employeeId))
            {
                if (!runPeriod.TryGetValue(p.RunId, out PayrollRun run))
                {
                    run = _services.Archive.GetRun(p.RunId);
                    runPeriod[p.RunId] = run;
                }
                int y = run != null ? run.PeriodYear : 0;
                int m = run != null ? run.PeriodMonth : 0;
                rows.Add(new ProfilePayslipRow(p.Id, y, m, p.NetSalaire));
            }

            foreach (ProfilePayslipRow r in rows.OrderByDescending(r => r.Year).ThenByDescending(r => r.Month).Take(6))
            {
                Payslips.Add(r);
            }
        }

        private void LoadAttendance()
        {
            DateTime today = OptiPaie.Desktop.Common.PayPeriodText.MonthOf(_services, _employee?.CompanyId, DateTime.Today); // 1.67.0: the pay month of today
            OptiPaie.Core.Payroll.PayWindow window = OptiPaie.Desktop.Common.PayPeriodText.Of(_services, _employee?.CompanyId, today.Year, today.Month);
            AttendancePeriod = !window.IsCalendarMonth
                ? OptiPaie.Desktop.Common.PayPeriodText.Day(window.From) + " – " + OptiPaie.Desktop.Common.PayPeriodText.Day(window.To)
                : OptiPaie.Desktop.Localization.UiMonths.Name(today.Month, Fr.DateTimeFormat.GetMonthName(today.Month)) + " " + today.Year;
            AttendanceSummary s = _services.Attendance.GetMonthlySummary(_employeeId, today.Year, today.Month);
            if (s != null)
            {
                PresentText = s.PresentDays.ToString();
                AbsentText = s.AbsentDays.ToString();
                LateText = s.LateCount.ToString();
                OnLeaveText = s.LeaveDays.ToString();
            }
        }

        private void LoadLeave()
        {
            LeaveBalance b = _services.Leave.GetBalance(_employeeId, DateTime.Today.Year);
            if (b != null)
            {
                LeaveEntitlementText = b.Entitlement.ToString("0.##", Fr);
                LeaveCarriedText = b.Carried.ToString("0.##", Fr);
                LeaveTakenText = b.Taken.ToString("0.##", Fr);
                LeaveRemainingText = b.Remaining.ToString("0.##", Fr);
                LeavePendingText = b.Pending.ToString("0.##", Fr);
            }

            foreach (LeaveRequest r in _services.Leave.GetByEmployee(_employeeId)
                         .OrderByDescending(x => x.StartDate).Take(8))
            {
                LeaveRequests.Add(new ProfileLeaveRow(r));
            }
        }

        private void LoadLoans()
        {
            foreach (LoanSummary l in _services.Loans.GetByEmployee(_employeeId)
                         .OrderByDescending(x => x.Status == LoanStatus.Active))
            {
                Loans.Add(new ProfileLoanRow(l, _services.Loans.GetSchedule(l.LoanId)));
            }
        }

        private void LoadAssets()
        {
            foreach (AssetAssignmentSummary a in _services.Assets.GetAssignmentHistoryByEmployee(_employeeId))
            {
                Assets.Add(new ProfileAssetRow(a));
            }
            List<ProfileAssetRow> held = Assets.Where(r => r.IsOpen).ToList();
            HeldSummary = held.Count == 0 ? string.Empty
                : string.Format(Fr, _services.Localization.GetString("Profile_HeldSummary"), held.Count, held.Sum(r => r.A.PurchaseValue).ToString("N0", Fr));
        }

        /// <summary>1.53.0: « Détient 2 article(s), valeur 85 000 DA ».</summary>
        public string HeldSummary { get; private set; } = string.Empty;
        public bool HasHeldSummary => !string.IsNullOrEmpty(HeldSummary);

        private void LoadTraining()
        {
            foreach (TrainingHistoryItem t in _services.Training.GetEmployeeHistory(_employeeId))
            {
                Training.Add(new ProfileTrainingRow(t, r => OptiPaie.Desktop.Documents.HrPrinters.PrintTrainingAttestation(_services, _employeeId, r.T)));
            }
        }

        private void LoadPerformance()
        {
            // Completed evaluations, most recent first (the module returns them ordered).
            var history = _services.Performance.GetByEmployee(_employeeId);
            EvaluationSummary latest = history.FirstOrDefault();
            if (latest != null)
            {
                HasReview = true;
                LatestScoreText = latest.TotalScore.ToString("0.#", Fr) + " / 100";
                LatestRatingText = Performance.PerfLabels.BandLabel(latest.Band);
                LatestReviewPeriod = latest.PeriodName;
            }

            foreach (EvaluationSummary e in history.Take(6))
                Evaluations.Add(new ProfileEvalRow(e,
                    r => OptiPaie.Desktop.Documents.HrPrinters.PrintEvaluationSheet(_services, r.E.EvaluationId),
                    CreatePrimeFrom));

            foreach (BehaviorEntry b in _services.Performance.GetBehaviors(_employeeId).Take(6))
                Behaviors.Add(new ProfileBehaviorRow(b));
        }

        // ------------------------------------------------------------ actions

        /// <summary>1.53.0: from one completed evaluation, a prime for this employee with the amount the
        /// user types, for the month he picks - through the existing primes (rubrique) mechanism.</summary>
        private void CreatePrimeFrom(ProfileEvalRow row)
        {
            if (_services.StandingPay == null) return;
            Employee emp = _services.Employees.Get(_employeeId);
            if (emp == null) return;
            var vm = new EvaluationPrimeViewModel(_services, emp.CompanyId, row.E);
            var window = new Views.EvaluationPrimeWindow { DataContext = vm, Owner = System.Windows.Application.Current?.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;
            window.ShowDialog();
        }
        private void Edit()
        {
            Employee full = _services.Employees.Get(_employeeId);
            if (full == null) return;
            var vm = new EmployeeEditViewModel(_services, full, false);
            if (Dialogs.ShowEmployeeEditor(vm))
            {
                ListChanged = true;
                // Re-read so the profile reflects the edit immediately.
                Reload();
            }
        }

        private void Reload()
        {
            Contracts.Clear(); Payslips.Clear(); LeaveRequests.Clear(); Loans.Clear();
            Assets.Clear(); Training.Clear(); Evaluations.Clear(); Behaviors.Clear();
            Load();
            RaiseAll();
        }

        private void ReopenPayslip(ProfilePayslipRow row)
        {
            if (row == null) return;
            Payslip payslip = _services.Archive.GetPayslip(row.PayslipId);
            if (payslip == null) { Dialogs.Error(OptiPaie.Desktop.Localization.TranslationSource.Instance["Archive_PayslipMissing"]); return; }
            try
            {
                FichePaieModel model = _fiche.FromPayslip(_company, _employee, payslip,
                    _services.Localization.IsRightToLeft, row.Year, row.Month);
                _fiche.Preview(model);
            }
            catch (Exception ex) { Dialogs.ErrorWithLog("Impossible d'ouvrir le bulletin. تعذّر فتح الكشف.", ex); }
        }

        private void Go(string moduleKey)
        {
            // Close the profile, then hand off to the owning module on the next dispatcher
            // tick so the shell has fully returned from the modal before it re-navigates.
            RequestClose?.Invoke();
            if (_navigate == null) return;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => _navigate(moduleKey)));
        }

        private void ExportDossier()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                Filter = "Document PDF (*.pdf)|*.pdf",
                FileName = "Dossier_" + new string(FullName.Where(char.IsLetterOrDigit).ToArray()) + ".pdf"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                // 1.65.0: the dossier stays inside the company: it follows the program language.
                bool arabic = _services.Localization.IsRightToLeft;
                var doc = new EmployeeDossierDocument(BuildDossierData(arabic), arabic);
                QuestPDF.Fluent.Document.Create(doc.Compose).GeneratePdf(dialog.FileName);
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
                catch { /* opening is best-effort */ }
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Export dossier employé", ex);
                Dialogs.ErrorWithLog("Impossible d'exporter le dossier. تعذّر تصدير الملف.", ex);
            }
        }

        /// <summary>The flattened dossier snapshot (also used to render/verify the PDF).</summary>
        public EmployeeDossier BuildDossierData() => BuildDossierData(false);

        /// <summary>The dossier snapshot; in Arabic (1.65.0) the company and the employee under their Arabic names when filled.</summary>
        public EmployeeDossier BuildDossierData(bool arabic)
        {
            return new EmployeeDossier
            {
                CompanyName = _company != null ? (arabic ? ArabicPdf.Pick(_company.NameAr, _company.NameFr) : _company.NameFr) : "—",
                FullName = arabic && _employee != null && !string.IsNullOrWhiteSpace(_employee.LastNameAr)
                    ? ArabicPdf.FullName(_employee.LastNameAr, _employee.FirstNameAr, _employee.LastNameFr, _employee.FirstNameFr)
                    : FullName,
                Poste = Poste,
                Department = Department,
                Matricule = Matricule,
                HireDate = HireDateText,
                ContractType = ContractTypeLabel,
                Status = StatusLabel,
                AttendancePeriod = AttendancePeriod,
                Present = PresentText, Absent = AbsentText, Late = LateText, OnLeave = OnLeaveText,
                LeaveEntitlement = LeaveEntitlementText, LeaveTaken = LeaveTakenText,
                LeaveRemaining = LeaveRemainingText, LeavePending = LeavePendingText,
                LatestScore = HasReview ? (LatestScoreText + (string.IsNullOrEmpty(LatestRatingText) ? "" : " (" + LatestRatingText + ")")) : null,
                Contracts = Contracts.Select(c => new[] { c.TypeLabel, c.Position, c.SalaryText, c.PeriodText, c.StatusLabel }).ToList(),
                Payslips = Payslips.Select(p => new[] { p.PeriodText, p.NetText }).ToList(),
                Leave = LeaveRequests.Select(l => new[] { l.TypeLabel, l.PeriodText, l.DaysText, l.StatusLabel }).ToList(),
                Loans = Loans.Select(l => new[] { l.PrincipalText, l.InstallmentText, l.OutstandingText, l.StatusLabel }).ToList(),
                Assets = Assets.Select(a => new[] { a.AssetName, a.AssignedText, a.ReturnedText, a.StatusLabel }).ToList(),
                Training = Training.Select(t => new[] { t.Title, t.Provider, t.DateText, t.ResultLabel, t.CertificateText }).ToList(),
                Goals = Evaluations.Select(e => new[] { e.Title, e.ProgressText, e.StatusLabel }).ToList(),
                Career = Behaviors.Select(b => new[] { b.DateText, b.Title, b.Detail }).ToList()
            };
        }

        private void RaiseAll()
        {
            foreach (string p in new[]
            {
                nameof(FullName), nameof(Initials), nameof(Poste), nameof(Department), nameof(HireDateText),
                nameof(Matricule), nameof(ContractTypeLabel), nameof(ContractTypeKind), nameof(StatusLabel), nameof(StatusKind),
                nameof(AttendancePeriod), nameof(PresentText), nameof(AbsentText), nameof(LateText), nameof(OnLeaveText),
                nameof(LeaveEntitlementText), nameof(LeaveCarriedText), nameof(LeaveTakenText), nameof(LeaveRemainingText), nameof(LeavePendingText),
                nameof(LatestScoreText), nameof(LatestRatingText), nameof(LatestReviewPeriod), nameof(HasReview),
                nameof(HasContracts), nameof(HasPayslips), nameof(HasLeave), nameof(HasLoans),
                nameof(HasAssets), nameof(HeldSummary), nameof(HasHeldSummary), nameof(HasTraining), nameof(HasEvaluations), nameof(HasBehaviors), nameof(HasPerformance)
            }) Raise(p);
        }

        private static string Blank(string v) => string.IsNullOrWhiteSpace(v) ? "—" : v;
        private static string Initial(string s) => string.IsNullOrWhiteSpace(s) ? "" : s.Trim().Substring(0, 1).ToUpperInvariant();
    }
}
