using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One loan as shown in the list, with its derived position.</summary>
    public sealed class LoanRowViewModel
    {
        private readonly HashSet<int> _repaidPeriods;

        public LoanRowViewModel(Loan loan, LoanSummary summary, string employeeName, HashSet<int> repaidPeriods = null,
            IReadOnlyList<LoanScheduleLine> schedule = null)
        {
            Loan = loan;
            Summary = summary;
            EmployeeName = employeeName;
            _repaidPeriods = repaidPeriods ?? new HashSet<int>();
            Schedule = schedule ?? new List<LoanScheduleLine>();
            NextLine = loan.Status == LoanStatus.Active ? LoanPlan.Next(Schedule) : null;
        }

        /// <summary>The loan month by month (withheld, then to come) - 1.59.0.</summary>
        public IReadOnlyList<LoanScheduleLine> Schedule { get; }

        /// <summary>The instalment the next payslip will withhold, or null (finished, paused, cancelled).</summary>
        public LoanScheduleLine NextLine { get; }

        /// <summary>True when a payslip is still to withhold something: the « Calculer sa paie » button shows.</summary>
        public bool HasNext => NextLine != null;

        /// <summary>« Avance sur salaire · accordée 11/2026 ».</summary>
        public string SubText => TypeLabel + "  ·  " + string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["LoanPlan_Granted"], StartText);

        /// <summary>« échéance 2 sur 3 · 5 000,00 » - or the state when nothing is to come.</summary>
        public string NextText => NextLine != null
            ? LoanPlan.InstalmentOf(NextLine.InstallmentNo, LoanPlan.Count(Schedule)) + "  ·  " + LoanPlan.Money(NextLine.Amount)
            : StatusLabel;

        /// <summary>« sera retenu sur la paie de janvier 2027 ».</summary>
        public string NextPayText => NextLine != null ? LoanPlan.WillBeWithheld(NextLine.Year, NextLine.Month) : string.Empty;

        /// <summary>« reste dû : 10 000,00 ».</summary>
        public string StillOwedText => LoanPlan.StillOwed(Summary.Outstanding);

        public Loan Loan { get; }
        public LoanSummary Summary { get; }
        public long Id => Loan.Id;
        public string EmployeeName { get; }
        public string TypeLabel => LoanLabels.Type(Loan.Type);
        public string StatusLabel => LoanLabels.Status(Loan.Status);
        public string PrincipalText => Money(Summary.Principal);
        public string InstallmentText => Money(Summary.MonthlyInstallment);
        public string OutstandingText => Money(Summary.Outstanding);
        /// <summary>1.64.0: nothing left to pay — the amount is shown in plain grey, not in red (red means a problem).</summary>
        public bool NothingOwed => Summary.Outstanding <= 0m;
        public string StartText => Loan.StartMonth.ToString("00", CultureInfo.InvariantCulture) + "/" + Loan.StartYear;
        public string RemainingText => Summary.RemainingInstallments + " " + OptiPaie.Desktop.Localization.TranslationSource.Instance["Common_MonthsSuffix"];
        public bool IsActive => Loan.Status == LoanStatus.Active;
        public bool IsSuspended => Loan.Status == LoanStatus.Suspended;

        /// <summary>True when an instalment was skipped on an already-issued payroll month.</summary>
        public bool IsLate => Summary.IsLate;

        /// <summary>Warning badge text ("⚠ 2") when late, empty otherwise.</summary>
        public string LateText => Summary.IsLate ? "⚠ " + Summary.MissedInstallments.ToString(CultureInfo.InvariantCulture) : string.Empty;

        /// <summary>True when this loan was live in the given packed period (start reached, still carried a balance or was repaid then).</summary>
        public bool LiveInPeriod(int period) =>
            ((Loan.StartYear * 12) + (Loan.StartMonth - 1)) <= period &&
            (Summary.Outstanding > 0m || _repaidPeriods.Contains(period));

        /// <summary>Semantic colour bucket for the status pill (shared with the other lists).</summary>
        public string StatusKind
        {
            get
            {
                switch (Loan.Status)
                {
                    case LoanStatus.Active: return "accent";      // repaying
                    case LoanStatus.Settled: return "success";    // paid off
                    case LoanStatus.Suspended: return "pending";  // paused
                    default: return "neutral";                    // cancelled
                }
            }
        }

        private static string Money(decimal value) => value.ToString("N2", CultureInfo.GetCultureInfo("fr-FR"));
    }

    /// <summary>Localized labels for the loan enums (resolved for the active language).</summary>
    public static class LoanLabels
    {
        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public static string Type(LoanType type) => L(type == LoanType.Advance ? "Enum_LoanType_Advance" : "Enum_LoanType_Loan");

        public static string Status(LoanStatus status)
        {
            switch (status)
            {
                case LoanStatus.Active: return L("Enum_LoanStatus_Active");
                case LoanStatus.Settled: return L("Enum_LoanStatus_Settled");
                case LoanStatus.Suspended: return L("Enum_LoanStatus_Suspended");
                case LoanStatus.Cancelled: return L("Enum_LoanStatus_Cancelled");
                default: return string.Empty;
            }
        }
    }

    /// <summary>A loan-list state filter (All / Running / Finished / Late / Suspended).</summary>
    public sealed class LoanStateOption
    {
        public LoanStateOption(string key, string label) { Key = key; Label = label; }
        public string Key { get; }
        public string Label { get; }
    }

    /// <summary>
    /// Prêts et avances — loans of a company with their outstanding balances. The
    /// monthly instalment of an active loan is added automatically to the employee's
    /// payslip and recovered when the payroll is saved.
    /// </summary>
    public sealed class LoanViewModel : ObservableObject, IActivable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;

        /// <summary>The role may create/edit/delete loans (hides New/Edit/Delete buttons).</summary>
        public bool CanManage => OptiPaie.Desktop.Composition.ScreenAccess.CanEdit(_services, "loans");
        private readonly Dictionary<long, string> _employeeNames = new Dictionary<long, string>();

        private Company _selectedCompany;
        private LoanRowViewModel _selectedLoan;
        private string _totalOutstandingText = "0";
        private string _activeCountText = "0";
        private string _lateCountText = "0";
        private string _statusMessage = string.Empty;

        private readonly List<LoanRowViewModel> _allRows = new List<LoanRowViewModel>();
        private LoanStateOption _selectedState;
        private EmployeeFilterOption _selectedEmployeeFilter;
        private MonthOption _selectedMonth;
        private int _selectedYear = DateTime.Today.Year;

        private readonly Func<long, int, int, long, bool> _openPayslip;

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public LoanViewModel(AppServices services) : this(services, null) {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this,
                () => (SelectedState != null && SelectedState.Key != "all" ? 1 : 0) + (SelectedEmployeeFilter != null && SelectedEmployeeFilter.Id != 0 ? 1 : 0),
                () => { SelectedState = StateFilters.FirstOrDefault(); SelectedEmployeeFilter = EmployeeFilters.FirstOrDefault(); },
                nameof(SelectedState), nameof(SelectedEmployeeFilter));
 }

        /// <param name="openPayslip">1.59.0: opens the payroll worksheet of (employee, year, month) with the advance in it;
        /// false when the role may not open the payroll.</param>
        public LoanViewModel(AppServices services, Func<long, int, int, long, bool> openPayslip)
        {
            _services = services;
            _openPayslip = openPayslip;
            CalculatePayCommand = new RelayCommand(p => CalculatePay(p as LoanRowViewModel), p => _openPayslip != null && (p as LoanRowViewModel)?.HasNext == true);

            NewCommand = new RelayCommand(New);
            EditCommand = new RelayCommand(Edit, () => _selectedLoan != null);
            DetailCommand = new RelayCommand(OpenDetail, () => _selectedLoan != null);
            SuspendCommand = new RelayCommand(Suspend, () => _selectedLoan != null && _selectedLoan.IsActive);
            ResumeCommand = new RelayCommand(Resume, () => _selectedLoan != null && _selectedLoan.IsSuspended);
            CancelCommand = new RelayCommand(CancelLoan, () => _selectedLoan != null && _selectedLoan.Loan.Status != LoanStatus.Cancelled);
            DeleteCommand = new RelayCommand(Delete, () => _selectedLoan != null);
            ReportCommand = new RelayCommand(Report, () => _selectedCompany != null);
            SaveFloorCommand = new RelayCommand(SaveFloor, () => _selectedCompany != null && CanManage);

            BuildStateFilters();
            BuildMonthFilters();
            BuildYears();
        }

        public ObservableCollection<Company> Companies { get; } = new ObservableCollection<Company>();
        public ObservableCollection<LoanRowViewModel> Loans { get; } = new ObservableCollection<LoanRowViewModel>();

        public ObservableCollection<LoanStateOption> StateFilters { get; } = new ObservableCollection<LoanStateOption>();
        public ObservableCollection<EmployeeFilterOption> EmployeeFilters { get; } = new ObservableCollection<EmployeeFilterOption>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) Load(); }
        }

        public LoanRowViewModel SelectedLoan
        {
            get => _selectedLoan;
            set => Set(ref _selectedLoan, value);
        }

        public string TotalOutstandingText { get => _totalOutstandingText; private set => Set(ref _totalOutstandingText, value); }
        public string ActiveCountText { get => _activeCountText; private set => Set(ref _activeCountText, value); }

        /// <summary>1.64.0: what « en cours » counts — « dont N avances · M prêts ».</summary>
        public string ActiveSplitText { get => _activeSplitText; private set => Set(ref _activeSplitText, value); }
        private string _activeSplitText = string.Empty;
        public string LateCountText { get => _lateCountText; private set => Set(ref _lateCountText, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public LoanStateOption SelectedState
        {
            get => _selectedState;
            set { if (Set(ref _selectedState, value)) ApplyFilters(); }
        }

        public EmployeeFilterOption SelectedEmployeeFilter
        {
            get => _selectedEmployeeFilter;
            set { if (Set(ref _selectedEmployeeFilter, value)) ApplyFilters(); }
        }

        public MonthOption SelectedMonth
        {
            get => _selectedMonth;
            set { if (Set(ref _selectedMonth, value)) ApplyFilters(); }
        }

        public int SelectedYear
        {
            get => _selectedYear;
            set { if (Set(ref _selectedYear, value)) ApplyFilters(); }
        }

        public ICommand NewCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DetailCommand { get; }
        public ICommand SuspendCommand { get; }
        public ICommand ResumeCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand ReportCommand { get; }

        /// <summary>« Calculer sa paie »: the employee's payslip of the month the next instalment lands in.</summary>
        public ICommand CalculatePayCommand { get; }

        private void CalculatePay(LoanRowViewModel row)
        {
            if (row?.NextLine == null || _openPayslip == null) return;
            if (!_openPayslip(row.Loan.EmployeeId, row.NextLine.Year, row.NextLine.Month, row.Id))
            {
                Dialogs.Info(L("LoanPlan_NoPayrollAccess"));
            }
        }

        // -- « Minimum que l'employé garde toujours » (1.49.0) ---------------------
        private string _floorPercentText = string.Empty;
        private string _floorAmountText = string.Empty;

        /// <summary>Percentage of the net (before loans) the worker always keeps; default 33,33.</summary>
        public string FloorPercentText { get => _floorPercentText; set => Set(ref _floorPercentText, value); }

        /// <summary>Optional floor in dinars; empty = none.</summary>
        public string FloorAmountText { get => _floorAmountText; set => Set(ref _floorAmountText, value); }

        public ICommand SaveFloorCommand { get; }

        private void LoadFloor()
        {
            if (_selectedCompany == null) { FloorPercentText = FloorAmountText = string.Empty; return; }
            OptiPaie.Core.Dtos.RecoveryFloor f = _services.Loans.GetRecoveryFloor(_selectedCompany.Id);
            FloorPercentText = f.Percent.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
            FloorAmountText = f.MinimumAmount.HasValue ? f.MinimumAmount.Value.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : string.Empty;
        }

        private void SaveFloor()
        {
            if (_selectedCompany == null) return;
            if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(_floorPercentText, out decimal pct))
            {
                Dialogs.Error(L("Loan_FloorPercentInvalidMsg"));
                return;
            }

            // « 33,33 » typed by hand means the exact third (the default), not 33,33 %.
            if (pct == 33.33m) pct = OptiPaie.Core.Dtos.RecoveryFloor.DefaultPercent;
            decimal? amount = null;
            if (!string.IsNullOrWhiteSpace(_floorAmountText))
            {
                if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(_floorAmountText, out decimal a))
                {
                    Dialogs.Error(L("Loan_FloorAmountInvalidMsg"));
                    return;
                }

                amount = a;
            }

            Run(_services.Loans.SaveRecoveryFloor(_selectedCompany.Id, pct, amount), L("Loan_FloorSavedMsg"));
            LoadFloor();
        }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public void OnActivated()
        {
            // The active company comes from the single global selector in the header.
            _selectedCompany = _services.CompanyContext.Active;
            Raise(nameof(SelectedCompany));
            Load();
        }

        private void Load()
        {
            LoadFloor();
            Loans.Clear();
            _allRows.Clear();
            _employeeNames.Clear();

            if (_selectedCompany == null)
            {
                TotalOutstandingText = ActiveCountText = LateCountText = "0";
                ActiveSplitText = string.Empty;
                RebuildEmployeeFilter();
                return;
            }

            foreach (Employee employee in _services.Employees.GetByCompany(_selectedCompany.Id))
            {
                _employeeNames[employee.Id] = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
            }

            // 1.64.0 (speed): every loan with its position, repayments and schedule in one call
            // (four database reads for the whole company, instead of three per loan).
            foreach (LoanBookRow book in _services.Loans.GetCompanyBook(_selectedCompany.Id))
            {
                Loan loan = book.Loan;
                LoanSummary summary = book.Summary;

                var repaidPeriods = new HashSet<int>();
                foreach (LoanRepayment r in book.Repayments)
                {
                    repaidPeriods.Add((r.Year * 12) + (r.Month - 1));
                }

                _employeeNames.TryGetValue(loan.EmployeeId, out string name);
                _allRows.Add(new LoanRowViewModel(loan, summary, name ?? "—", repaidPeriods, book.Schedule));
            }

            RebuildEmployeeFilter();
            ApplyFilters();
        }

        /// <summary>Applies the state / employee / month filters to <see cref="_allRows"/> and refreshes the KPIs.</summary>
        private void ApplyFilters()
        {
            Loans.Clear();

            string state = _selectedState?.Key ?? "all";
            long empId = _selectedEmployeeFilter?.Id ?? 0;
            int monthValue = _selectedMonth?.Value ?? 0;
            int period = monthValue > 0 ? (_selectedYear * 12) + (monthValue - 1) : 0;

            foreach (LoanRowViewModel row in _allRows)
            {
                if (empId > 0 && row.Loan.EmployeeId != empId) continue;
                if (!MatchesState(row, state)) continue;
                if (period > 0 && !row.LiveInPeriod(period)) continue;
                Loans.Add(row);
            }

            SelectedLoan = Loans.FirstOrDefault();

            decimal totalOutstanding = _allRows.Where(r => r.Loan.Status == LoanStatus.Active).Sum(r => r.Summary.Outstanding);
            int active = _allRows.Count(r => r.Loan.Status == LoanStatus.Active);
            int late = _allRows.Count(r => r.IsLate);

            TotalOutstandingText = totalOutstanding.ToString("N2", Fr);
            ActiveCountText = active.ToString();
            int activeAdvances = _allRows.Count(r => r.Loan.Status == LoanStatus.Active && r.Loan.Type == LoanType.Advance);
            ActiveSplitText = string.Format(L("Loan_ActiveSplit"), activeAdvances, active - activeAdvances);
            LateCountText = late.ToString();
            StatusMessage = string.Format(L("Loan_CountStatus"), Loans.Count, active);
        }

        private static bool MatchesState(LoanRowViewModel row, string state)
        {
            switch (state)
            {
                case "running": return row.Loan.Status == LoanStatus.Active;
                case "finished": return row.Loan.Status == LoanStatus.Settled;
                case "suspended": return row.Loan.Status == LoanStatus.Suspended;
                case "late": return row.IsLate;
                default: return true; // "all"
            }
        }

        private void BuildStateFilters()
        {
            StateFilters.Add(new LoanStateOption("all", L("Common_All")));
            StateFilters.Add(new LoanStateOption("running", L("Enum_LoanStatus_Active")));
            StateFilters.Add(new LoanStateOption("finished", L("Enum_LoanStatus_Settled")));
            StateFilters.Add(new LoanStateOption("late", L("Loan_State_Late")));
            StateFilters.Add(new LoanStateOption("suspended", L("Enum_LoanStatus_Suspended")));
            _selectedState = StateFilters[0];
        }

        private void BuildMonthFilters()
        {
            Months.Add(new MonthOption(0, L("Common_All")));
            for (int m = 1; m <= 12; m++)
            {
                Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            }
            _selectedMonth = Months[0];
        }

        private void BuildYears()
        {
            int current = DateTime.Today.Year;
            for (int y = current + 1; y >= current - 6; y--) Years.Add(y);
            _selectedYear = current;
        }

        private void RebuildEmployeeFilter()
        {
            long keep = _selectedEmployeeFilter?.Id ?? 0; // 1.73.0: the employee chosen stays chosen when the screen comes back
            EmployeeFilters.Clear();
            EmployeeFilters.Add(new EmployeeFilterOption(0, L("Common_All")));
            foreach (var pair in _allRows
                         .Select(r => new { r.Loan.EmployeeId, r.EmployeeName })
                         .GroupBy(x => x.EmployeeId)
                         .Select(g => g.First())
                         .OrderBy(x => x.EmployeeName, StringComparer.CurrentCultureIgnoreCase))
            {
                EmployeeFilters.Add(new EmployeeFilterOption(pair.EmployeeId, pair.EmployeeName ?? "—"));
            }

            _selectedEmployeeFilter = EmployeeFilters.FirstOrDefault(o => o.Id == keep) ?? EmployeeFilters[0];
            Raise(nameof(SelectedEmployeeFilter));
        }

        private void Report()
        {
            if (_selectedCompany == null) return;

            long? employeeId = _selectedEmployeeFilter != null && _selectedEmployeeFilter.Id > 0
                ? _selectedEmployeeFilter.Id
                : (long?)null;

            int month = _selectedMonth?.Value ?? 0;
            int fromMonth = month > 0 ? month : 1;
            int toMonth = month > 0 ? month : 12;

            LoanLedgerReport report = _services.Loans.BuildLedger(
                _selectedCompany.Id, employeeId, _selectedYear, fromMonth, _selectedYear, toMonth);

            if (report.Lines.Count == 0)
            {
                Dialogs.Info(L("Loan_Report_Empty"));
                return;
            }

            // 1.65.0: the ledger stays inside the company, so it follows the program language. In Arabic the
            // company and the employees appear under their Arabic names when filled (read here, never in the layout).
            bool arabic = _services.Localization.IsRightToLeft;
            if (arabic)
            {
                var employees = _services.Employees.GetByCompany(_selectedCompany.Id)
                    .GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
                string ArabicName(long id) => employees.TryGetValue(id, out Employee e)
                    ? Documents.ArabicPdf.FullName(e.LastNameAr, e.FirstNameAr, e.LastNameFr, e.FirstNameFr) : null;
                report = Documents.LoanLedgerDocument.WithArabicNames(report, _selectedCompany.NameAr,
                    employeeId.HasValue ? ArabicName(employeeId.Value) : null,
                    loanId => { Loan loan = _services.Loans.Get(loanId); return loan != null ? ArabicName(loan.EmployeeId) : null; });
            }

            SavePdf(
                p => QuestPDF.Fluent.Document.Create(new Documents.LoanLedgerDocument(report, arabic).Compose).GeneratePdf(p),
                "Etat_prets_" + _selectedYear);
        }

        private void SavePdf(Action<string> generate, string defaultName)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Document PDF (*.pdf)|*.pdf", FileName = defaultName + ".pdf" };
            if (dialog.ShowDialog() != true) return;

            try
            {
                generate(dialog.FileName);
                try { OptiPaie.Desktop.Common.ShellOpen.Start(dialog.FileName); }
                catch { Dialogs.Info(L("Common_FileSaved") + Environment.NewLine + dialog.FileName); }
            }
            catch (Exception ex)
            {
                _services.Logger?.Error("Rapport prêts", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }

        private void New()
        {
            if (_selectedCompany == null)
            {
                Dialogs.Info(L("Common_SelectCompanyFirst"));
                return;
            }

            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            if (employees.Count == 0)
            {
                Dialogs.Info(L("Loan_NoActiveEmployees"));
                return;
            }

            ShowEditor(new LoanEditViewModel(_services, employees, null));
        }

        private void Edit()
        {
            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            ShowEditor(new LoanEditViewModel(_services, employees, _selectedLoan.Loan));
        }

        private void ShowEditor(LoanEditViewModel vm)
        {
            var window = new LoanEditWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() == true)
            {
                Load();
                StatusMessage = L("Loan_SavedMsg");
            }
        }

        private void OpenDetail()
        {
            var vm = new LoanDetailViewModel(_services, _selectedLoan.Id, _selectedLoan.EmployeeName);
            var window = new LoanDetailWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();

            // Manual repayments in the detail window can change the balance.
            Load();
        }

        private void Suspend() => Run(_services.Loans.SetStatus(_selectedLoan.Id, LoanStatus.Suspended), L("Loan_SuspendedMsg"));
        private void Resume() => Run(_services.Loans.SetStatus(_selectedLoan.Id, LoanStatus.Active), L("Loan_ResumedMsg"));

        private void CancelLoan()
        {
            if (!Dialogs.Confirm(L("Loan_ConfirmCancel")))
            {
                return;
            }

            Run(_services.Loans.SetStatus(_selectedLoan.Id, LoanStatus.Cancelled), L("Loan_CancelledMsg"));
        }

        private void Delete()
        {
            if (!Dialogs.Confirm(L("Loan_ConfirmDelete")))
            {
                return;
            }

            Run(_services.Loans.Delete(_selectedLoan.Id), L("Loan_DeletedMsg"));
        }

        private void Run(Result result, string success)
        {
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            Load();
            StatusMessage = success;
        }
    }
}
