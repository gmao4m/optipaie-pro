using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>A loan type with its French label (for the combo box).</summary>
    public sealed class LoanTypeOption
    {
        public LoanTypeOption(LoanType value) { Value = value; Label = LoanLabels.Type(value); }
        public LoanType Value { get; }
        public string Label { get; }
    }

    /// <summary>
    /// Creates or edits a loan. The instalment count is shown live so the grant is
    /// never ambiguous. The employee cannot change once the loan exists.
    /// </summary>
    public sealed class LoanEditViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly Loan _loan;

        private Employee _selectedEmployee;
        private LoanTypeOption _selectedType;
        private string _principal;
        private string _installment;
        private int _startYear;
        private int _startMonth;
        private string _reason;
        private string _scheduleText = string.Empty;
        private bool _installmentTouched;

        public LoanEditViewModel(AppServices services, IReadOnlyList<Employee> employees, Loan existing)
        {
            _services = services;
            _loan = existing ?? new Loan();

            foreach (Employee employee in employees) Employees.Add(employee);
            foreach (LoanType type in Enum.GetValues(typeof(LoanType))) Types.Add(new LoanTypeOption(type));
            for (int y = DateTime.Today.Year - 2; y <= DateTime.Today.Year + 2; y++) Years.Add(y);
            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));

            if (existing != null)
            {
                _selectedEmployee = FindEmployee(existing.EmployeeId);
                _selectedType = FindType(existing.Type);
                _principal = existing.Principal.ToString(CultureInfo.InvariantCulture);
                _installment = existing.MonthlyInstallment.ToString(CultureInfo.InvariantCulture);
                _startYear = existing.StartYear;
                _startMonth = existing.StartMonth;
                _reason = existing.Reason;
                Title = L("Loan_EditTitle");
            }
            else
            {
                _selectedEmployee = Employees.Count > 0 ? Employees[0] : null;
                // 1.50.0: an advance is the usual case - it is the default type, and its single
                // instalment is the amount itself (filled as the amount is typed).
                _selectedType = FindType(LoanType.Advance);
                // 1.67.0: the pay month today belongs to (today's month, unless the company has its own period).
                DateTime payMonth = OptiPaie.Desktop.Common.PayPeriodText.MonthOf(_services, _services.CompanyContext?.Active?.Id, DateTime.Today);
                _startYear = payMonth.Year;
                _startMonth = payMonth.Month;
                Title = L("Loan_NewTitle");
            }

            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));

            RecomputeSchedule();
        }

        public Action<bool> RequestClose { get; set; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public string Title { get; }

        public ObservableCollection<Employee> Employees { get; } = new ObservableCollection<Employee>();
        public ObservableCollection<LoanTypeOption> Types { get; } = new ObservableCollection<LoanTypeOption>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();

        public bool CanChooseEmployee => _loan.Id == 0;

        public Employee SelectedEmployee { get => _selectedEmployee; set { if (Set(ref _selectedEmployee, value)) RecomputeSchedule(); } }
        public LoanTypeOption SelectedType
        {
            get => _selectedType;
            set
            {
                if (!Set(ref _selectedType, value)) return;
                Raise(nameof(IsAdvance)); Raise(nameof(IsLoan));
                MirrorInstallment();
                RecomputeSchedule();
            }
        }

        /// <summary>1.50.0: the type as two buttons (« Avance » / « Prêt ») - one click, no list.</summary>
        public bool IsAdvance
        {
            get => _selectedType != null && _selectedType.Value == LoanType.Advance;
            set { if (value) SelectedType = FindType(LoanType.Advance); }
        }

        public bool IsLoan
        {
            get => _selectedType != null && _selectedType.Value == LoanType.Loan;
            set { if (value) SelectedType = FindType(LoanType.Loan); }
        }

        public string Principal
        {
            get => _principal;
            set { if (Set(ref _principal, value)) { MirrorInstallment(); RecomputeSchedule(); } }
        }

        public string MonthlyInstallment
        {
            get => _installment;
            set { if (Set(ref _installment, value)) { _installmentTouched = true; RecomputeSchedule(); } }
        }

        /// <summary>An advance is taken in one go: until the user types an instalment himself, the
        /// instalment follows the amount (shown in its field, never hidden).</summary>
        private void MirrorInstallment()
        {
            if (_loan.Id != 0 || _installmentTouched || !IsAdvance) return;
            if (_installment == _principal) return;
            _installment = _principal;
            Raise(nameof(MonthlyInstallment));
        }

        public int StartYear { get => _startYear; set { if (Set(ref _startYear, value)) RecomputeSchedule(); } }
        public int StartMonth { get => _startMonth; set { if (Set(ref _startMonth, value)) RecomputeSchedule(); } }
        public string Reason { get => _reason; set => Set(ref _reason, value); }

        public string ScheduleText { get => _scheduleText; private set => Set(ref _scheduleText, value); }

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }

        /// <summary>
        /// BEFORE saving (0048), in plain words: which payroll month takes the first deduction, how
        /// much, and the employee's net that month once it is taken - then, for a loan, the whole
        /// schedule month by month. The net is the payroll's own preview of that month (same request,
        /// same engine, same cap), so what is announced here is what the payslip will show.
        /// </summary>
        private void RecomputeSchedule()
        {
            if (!(TryDecimal(_principal, out decimal principal) && TryDecimal(_installment, out decimal installment)
                && principal > 0m && installment > 0m && installment <= principal))
            {
                ScheduleText = string.Empty;
                return;
            }

            try
            {
                ScheduleText = BuildProjection(principal, installment);
            }
            catch (Exception)
            {
                // A projection never blocks the dialog: fall back to the plain count.
                int months = (int)Math.Ceiling(principal / installment);
                ScheduleText = string.Format(L("Loan_ScheduleText"), months,
                    (principal - installment * (months - 1)).ToString("N2", Fr));
            }
        }

        private string BuildProjection(decimal principal, decimal installment)
        {
            if (_services == null) return string.Empty;
            int start = _startYear * 12 + (_startMonth - 1);

            // A month whose payroll is already issued for this employee cannot take it any more:
            // the first deduction goes to the next month not yet issued.
            var issued = new HashSet<int>();
            if (_selectedEmployee != null && _services.Archive != null)
            {
                foreach (Payslip p in _services.Archive.GetPayslipsByEmployee(_selectedEmployee.Id))
                {
                    if (p.Status != PayslipStatus.Active) continue;
                    PayrollRun run = _services.Archive.GetRun(p.RunId);
                    if (run != null) issued.Add(run.PeriodYear * 12 + run.PeriodMonth - 1);
                }
            }

            int first = start;
            while (issued.Contains(first)) first++;

            IReadOnlyList<OptiPaie.Core.Dtos.LoanScheduleLine> schedule =
                _services.Loans.ProjectSchedule(principal, installment, first / 12, first % 12 + 1);
            if (schedule.Count == 0) return string.Empty;
            OptiPaie.Core.Dtos.LoanScheduleLine head = schedule[0];
            string firstMonth = MonthName(head.Year, head.Month);

            var text = new System.Text.StringBuilder();
            if (first != start)
                text.Append(string.Format(Fr, L("LoanEdit_AlreadyIssued"), MonthName(start / 12, start % 12 + 1), firstMonth)).Append(Environment.NewLine);

            if (schedule.Count == 1)
                text.Append(string.Format(Fr, L("LoanEdit_ProjectionOne"), Money(head.Amount), firstMonth));
            else
                text.Append(string.Format(Fr, L("LoanEdit_ProjectionMany"), Money(installment), firstMonth,
                    MonthName(schedule[schedule.Count - 1].Year, schedule[schedule.Count - 1].Month), schedule.Count));

            // The employee's net that month: the payroll's own preview, the deductions already due included.
            if (_selectedEmployee != null && _services.CompanyContext?.Active != null && _services.Batch != null && _services.Payroll != null)
            {
                int today = DateTime.Today.Year * 12 + DateTime.Today.Month - 1;
                int basis = Math.Min(first, today); // a future month is estimated on this month's figures
                OptiPaie.Core.Dtos.PayrollGenerationRequest request =
                    _services.Batch.BuildRequest(_services.CompanyContext.Active.Id, _selectedEmployee.Id, basis / 12, basis % 12 + 1, null);
                OptiPaie.Core.Dtos.PayrollResult preview = request != null ? _services.Payroll.Preview(request) : null;
                if (preview != null && preview.IsSuccess)
                {
                    decimal before = preview.Totals.NetSalaire;
                    // Existing loans already taken this month are in « before »; the new one takes what
                    // the worker's minimum leaves (company setting, default one third of the net).
                    decimal netBeforeLoans = before + preview.Lines
                        .Where(l => l.ElementType == ElementType.Deduction && OptiPaie.Core.Payroll.LoanLines.IsRecovery(l.LabelFr))
                        .Sum(l => l.Amount);
                    decimal keep = _services.Loans.MinimumKept(_services.CompanyContext.Active.Id, netBeforeLoans);
                    decimal taken = Math.Min(head.Amount, Math.Max(0m, before - keep));
                    decimal after = before - taken;
                    text.Append(Environment.NewLine).Append(string.Format(Fr,
                        basis == first ? L("LoanEdit_ProjectedNet") : L("LoanEdit_ProjectedNetEstimate"),
                        Name(_selectedEmployee), Money(after), Money(before)));
                    if (taken < head.Amount)
                        text.Append(Environment.NewLine).Append(string.Format(Fr, L("LoanEdit_ProjectedCapped"), Money(taken), Money(head.Amount - taken), Money(keep)));
                }
            }

            if (schedule.Count > 1)
            {
                var parts = new List<string>();
                foreach (OptiPaie.Core.Dtos.LoanScheduleLine l in schedule)
                    parts.Add(l.Month.ToString("00") + "/" + l.Year + " : " + l.Amount.ToString("N2", Fr));
                text.Append(Environment.NewLine).Append(L("LoanEdit_Schedule")).Append(" ").Append(string.Join("  ·  ", parts));
            }

            return text.ToString();
        }

        private static string Money(decimal v) => v.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;

        private static string Name(Employee e) => (e.LastNameFr + " " + e.FirstNameFr).Trim();

        private string MonthName(int year, int month)
        {
            bool ar = _services?.Localization != null && _services.Localization.IsRightToLeft;
            CultureInfo c = ar ? CultureInfo.GetCultureInfo("ar-DZ") : Fr;
            return c.DateTimeFormat.GetMonthName(month) + " " + year;
        }

        private void Save()
        {
            if (_selectedEmployee == null)
            {
                Dialogs.Error(L("Common_SelectEmployee"));
                return;
            }

            if (!TryDecimal(_principal, out decimal principal))
            {
                Dialogs.Error(L("Loan_PrincipalInvalidMsg"));
                return;
            }

            if (!TryDecimal(_installment, out decimal installment))
            {
                Dialogs.Error(L("Loan_InstallmentInvalidMsg"));
                return;
            }

            _loan.EmployeeId = _selectedEmployee.Id;
            _loan.Type = _selectedType != null ? _selectedType.Value : LoanType.Loan;
            _loan.Principal = principal;
            _loan.MonthlyInstallment = installment;
            _loan.StartYear = _startYear;
            _loan.StartMonth = _startMonth;
            _loan.Reason = _reason;

            Result<long> result = _services.Loans.Save(_loan);
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            RequestClose?.Invoke(true);
        }

        private static bool TryDecimal(string text, out decimal value)
        {
            return OptiPaie.Common.Text.FlexibleNumber.TryParse(text, out value);
        }

        private Employee FindEmployee(long id)
        {
            foreach (Employee employee in Employees)
            {
                if (employee.Id == id) return employee;
            }

            return null;
        }

        private LoanTypeOption FindType(LoanType type)
        {
            foreach (LoanTypeOption option in Types)
            {
                if (option.Value == type) return option;
            }

            return null;
        }
    }
}
