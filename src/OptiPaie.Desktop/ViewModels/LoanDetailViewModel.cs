using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Globalization;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One repayment row in the loan detail.</summary>
    public sealed class RepaymentRowViewModel
    {
        public RepaymentRowViewModel(LoanRepayment repayment)
        {
            Repayment = repayment;
        }

        public LoanRepayment Repayment { get; }
        public long Id => Repayment.Id;
        public string Period => Repayment.Month.ToString("00", CultureInfo.InvariantCulture) + "/" + Repayment.Year;
        public string AmountText => Repayment.Amount.ToString("N2", CultureInfo.GetCultureInfo("fr-FR"));
        public string Source => OptiPaie.Desktop.Localization.TranslationSource.Instance[Repayment.IsManual ? "Loan_SourceManual" : "Loan_SourcePayroll"];
    }

    /// <summary>
    /// 1.59.0: one month of the advance - which payslip, which instalment, how much, done or to come, what is
    /// left after it. A month repaid by hand or withheld carries its repayment, so it can still be removed.
    /// </summary>
    public sealed class ScheduleRowViewModel
    {
        public ScheduleRowViewModel(LoanScheduleLine line, int count, LoanRepayment repayment)
        {
            Line = line;
            Repayment = repayment;
            MonthText = LoanPlan.MonthName(line.Year, line.Month);
            InstalmentText = line.Deferred ? "—" : string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["LoanPlan_NoOfCount"], line.InstallmentNo, count);
            AmountText = line.Deferred ? LoanPlan.Money(line.Postponed) : LoanPlan.Money(line.Amount);
            StateText = LoanPlan.State(line);
            BalanceText = LoanPlan.Money(line.BalanceAfter);
        }

        public LoanScheduleLine Line { get; }
        public LoanRepayment Repayment { get; }
        public string MonthText { get; }
        public string InstalmentText { get; }
        public string AmountText { get; }
        public string StateText { get; }
        public string BalanceText { get; }
        public bool IsDone => Line.Done;
    }

    /// <summary>
    /// Loan detail: the derived balance plus the full repayment ledger. Repayments can
    /// be added by hand (e.g. a cash reimbursement) or removed to correct a mistake —
    /// the outstanding balance and the loan status follow automatically.
    /// </summary>
    public sealed class LoanDetailViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly long _loanId;

        private RepaymentRowViewModel _selectedRepayment;
        private string _principalText, _repaidText, _outstandingText, _installmentText, _statusText;
        private string _manualAmount;
        private int _manualYear;
        private int _manualMonth;
        private string _statusMessage = string.Empty;

        public LoanDetailViewModel(AppServices services, long loanId, string employeeName)
        {
            _services = services;
            _loanId = loanId;
            EmployeeName = employeeName;

            for (int y = DateTime.Today.Year - 3; y <= DateTime.Today.Year + 1; y++) Years.Add(y);
            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            _manualYear = DateTime.Today.Year;
            _manualMonth = DateTime.Today.Month;

            AddRepaymentCommand = new RelayCommand(AddRepayment);
            RemoveRepaymentCommand = new RelayCommand(RemoveRepayment, () => _selectedRepayment != null);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());

            Load();
        }

        public Action RequestClose { get; set; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public string EmployeeName { get; }

        public ObservableCollection<RepaymentRowViewModel> Repayments { get; } = new ObservableCollection<RepaymentRowViewModel>();

        /// <summary>1.59.0: the whole schedule, month by month (withheld, then to come).</summary>
        public ObservableCollection<ScheduleRowViewModel> Schedule { get; } = new ObservableCollection<ScheduleRowViewModel>();

        private ScheduleRowViewModel _selectedLine;

        /// <summary>The selected month; a done month selects its repayment so it can be removed.</summary>
        public ScheduleRowViewModel SelectedLine
        {
            get => _selectedLine;
            set
            {
                if (!Set(ref _selectedLine, value)) return;
                SelectedRepayment = value?.Repayment != null ? Repayments.FirstOrDefault(r => r.Id == value.Repayment.Id) : null;
            }
        }

        /// <summary>« Prochaine retenue : paie de janvier 2027 - échéance 2 sur 3 ».</summary>
        private string _nextText = string.Empty;
        public string NextText { get => _nextText; private set => Set(ref _nextText, value); }
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();

        public RepaymentRowViewModel SelectedRepayment
        {
            get => _selectedRepayment;
            set => Set(ref _selectedRepayment, value);
        }

        public string PrincipalText { get => _principalText; private set => Set(ref _principalText, value); }
        public string RepaidText { get => _repaidText; private set => Set(ref _repaidText, value); }
        public string OutstandingText { get => _outstandingText; private set => Set(ref _outstandingText, value); }
        public string InstallmentText { get => _installmentText; private set => Set(ref _installmentText, value); }
        public string StatusText { get => _statusText; private set => Set(ref _statusText, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public string ManualAmount { get => _manualAmount; set => Set(ref _manualAmount, value); }
        public int ManualYear { get => _manualYear; set => Set(ref _manualYear, value); }
        public int ManualMonth { get => _manualMonth; set => Set(ref _manualMonth, value); }

        public ICommand AddRepaymentCommand { get; }
        public ICommand RemoveRepaymentCommand { get; }
        public ICommand CloseCommand { get; }

        private void Load()
        {
            LoanSummary summary = _services.Loans.GetSummary(_loanId);
            Loan loan = _services.Loans.Get(_loanId);
            if (summary == null || loan == null)
            {
                return;
            }

            PrincipalText = summary.Principal.ToString("N2", Fr);
            RepaidText = summary.Repaid.ToString("N2", Fr);
            OutstandingText = summary.Outstanding.ToString("N2", Fr);
            InstallmentText = summary.MonthlyInstallment.ToString("N2", Fr);
            StatusText = LoanLabels.Status(loan.Status);

            Repayments.Clear();
            List<LoanRepayment> repayments = _services.Loans.GetRepayments(_loanId).ToList();
            foreach (LoanRepayment repayment in repayments)
            {
                Repayments.Add(new RepaymentRowViewModel(repayment));
            }

            Schedule.Clear();
            IReadOnlyList<LoanScheduleLine> lines = _services.Loans.GetSchedule(_loanId);
            int count = LoanPlan.Count(lines);
            foreach (LoanScheduleLine line in lines)
            {
                LoanRepayment match = line.Done && !line.Deferred
                    ? repayments.FirstOrDefault(r => r.Year == line.Year && r.Month == line.Month)
                    : null;
                Schedule.Add(new ScheduleRowViewModel(line, count, match));
            }

            LoanScheduleLine next = loan.Status == OptiPaie.Core.Enums.LoanStatus.Active ? LoanPlan.Next(lines) : null;
            NextText = next != null
                ? LoanPlan.WillBeWithheld(next.Year, next.Month) + "  ·  " + LoanPlan.InstalmentOf(next.InstallmentNo, count) + "  ·  " + LoanPlan.Money(next.Amount)
                : StatusText;

            StatusMessage = string.Format(L("Loan_RemainingInstallments"), summary.RemainingInstallments);
        }

        private void AddRepayment()
        {
            if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(_manualAmount, out decimal amount))
            {
                Dialogs.Error(L("Loan_AmountInvalid"));
                return;
            }

            Result result = _services.Loans.AddManualRepayment(_loanId, _manualYear, _manualMonth, amount);
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            ManualAmount = string.Empty;
            Load();
            StatusMessage = L("Loan_RepaymentAddedMsg");
        }

        private void RemoveRepayment()
        {
            if (!Dialogs.Confirm(L("Loan_ConfirmRemoveRepayment")))
            {
                return;
            }

            Result result = _services.Loans.RemoveRepayment(_selectedRepayment.Id);
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            Load();
            StatusMessage = L("Loan_RepaymentRemovedMsg");
        }
    }
}
