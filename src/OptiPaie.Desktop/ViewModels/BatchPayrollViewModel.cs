using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One employee row in the pre-run plan.</summary>
    public sealed class BatchCheckRow
    {
        public string EmployeeName { get; set; }
        public string StatusLabel { get; set; }
        public string StatusKind { get; set; }   // success / pending / danger — drives the pill
        public string Reason { get; set; }

        /// <summary>The loan/advance deductions this month will take (0048), e.g. « Avance 10 000 ».</summary>
        public string RecoveryText { get; set; }

        /// <summary>The net the payslip will show, deductions included (0048).</summary>
        public string NetText { get; set; }
    }

    /// <summary>
    /// 1.50.0 — one loan or advance in the panel shown before the run: a tick box (ticked = withheld
    /// this month, unticked = postponed to the next month), the amount, and the line below it (the
    /// net after the deduction, or what is carried to the next month).
    /// </summary>
    public sealed class LoanPanelRow : ObservableObject
    {
        private bool _isChecked;
        private string _stepText = string.Empty;
        private string _amountText = string.Empty;
        private string _secondLabel = string.Empty;
        private string _secondValue = string.Empty;
        private bool _isMuted;

        public long LoanId { get; set; }
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public string TypeLabel { get; set; }
        public bool IsAdvance { get; set; }
        public int InstallmentNo { get; set; }
        public int InstallmentCount { get; set; }

        /// <summary>What the month asks of this loan when it is ticked.</summary>
        public decimal Due { get; set; }

        /// <summary>The state found when the panel opened (true = already postponed).</summary>
        public bool InitiallyPostponed { get; set; }

        /// <summary>Called when the box changes, so the totals recompute live.</summary>
        public Action Changed { get; set; }

        public bool IsChecked
        {
            get => _isChecked;
            set { if (Set(ref _isChecked, value)) Changed?.Invoke(); }
        }

        public string StepText { get => _stepText; set => Set(ref _stepText, value); }
        public string AmountText { get => _amountText; set => Set(ref _amountText, value); }
        public string SecondLabel { get => _secondLabel; set => Set(ref _secondLabel, value); }
        public string SecondValue { get => _secondValue; set => Set(ref _secondValue, value); }
        public bool IsMuted { get => _isMuted; set => Set(ref _isMuted, value); }
    }

    /// <summary>One employee row in the completed-run results.</summary>
    public sealed class BatchResultRow
    {
        public long PayslipId { get; set; }
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public string StatusLabel { get; set; }
        public string StatusKind { get; set; }
        public string Message { get; set; }
        public string NetText { get; set; }
        public bool CanOpen => PayslipId > 0;
    }

    /// <summary>
    /// "Traiter tout le mois" — drives the batch payroll orchestration for the active
    /// company and a chosen period. It owns no calculation: it calls
    /// <see cref="IBatchPayrollService"/>, which loops the existing per-employee path.
    /// </summary>
    public sealed class BatchPayrollViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly Core.Interfaces.Services.IBatchPayrollService _batch;
        private readonly FicheService _fiche = new FicheService();
        private readonly Company _company;

        private int _selectedYear = DateTime.Today.Year;
        private int _selectedMonth = DateTime.Today.Month;
        private bool _hasPlan;
        private bool _isRunning;
        private bool _hasResults;
        private int _progressDone;
        private int _progressTotal;
        private string _statusMessage = string.Empty;
        private BatchPayrollPlan _plan;
        private BatchPayrollResult _result;
        private BatchResultRow _selectedResult;

        public BatchPayrollViewModel(AppServices services)
        {
            _services = services;
            _fiche.Access = services.Authorization; // payslip print/export follows the role
            _company = services.CompanyContext.Active;

            var batch = new BatchPayrollService(
                services.Employees, services.PayrollElements, services.Loans, services.Attendance,
                services.Payroll, services.Contracts, services.Archive, services.LicenseGate.IsEnabled,
                services.Authorization, services.WorkCalendar, services.StandingPay);
            // 0048: the plan flags a net that falls below the SNMG after the loan/advance deductions.
            batch.NetFloor = () => services.ConfigurationService.GetLegalSnapshot().Snmg;
            // 0048: redoing a month already issued cancels the old payslip first (loans given back).
            batch.CancelPayslip = (id, reason) => services.PayslipRevision.Cancel(id, reason);
            _batch = batch;

            for (int y = DateTime.Today.Year - 3; y <= DateTime.Today.Year + 1; y++) Years.Add(y);
            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));

            CheckCommand = new RelayCommand(Check, () => _company != null && !_isRunning);
            RunCommand = new RelayCommand(async () => await RunAsync(), () => CanRun);
            OpenSelectedCommand = new RelayCommand(OpenSelected, () => _selectedResult != null && _selectedResult.CanOpen);
            ExportAllCommand = new RelayCommand(ExportAll, () => _hasResults && _result != null && _result.Succeeded > 0);

            if (_company != null) Check();
        }

        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<BatchCheckRow> PlanRows { get; } = new ObservableCollection<BatchCheckRow>();
        public ObservableCollection<BatchResultRow> ResultRows { get; } = new ObservableCollection<BatchResultRow>();

        // -- 1.50.0: the loans and advances of the month, ticked by default ------------------------
        public ObservableCollection<LoanPanelRow> LoanRows { get; } = new ObservableCollection<LoanPanelRow>();
        private readonly Dictionary<long, decimal?> _netBefore = new Dictionary<long, decimal?>();
        private string _loanPanelTotalText = string.Empty;

        /// <summary>The panel appears only when someone owes something this month.</summary>
        public bool ShowLoanPanel => LoanRows.Count > 0 && !_hasResults;

        public string LoanPanelCountText => string.Format(Fr, L("Batch_LoanPanelCount"), LoanRows.Select(r => r.EmployeeId).Distinct().Count());

        public string LoanPanelTotalText { get => _loanPanelTotalText; private set => Set(ref _loanPanelTotalText, value); }

        public string CompanyName => _company != null ? _company.NameFr : "—";

        public int SelectedYear
        {
            get => _selectedYear;
            set { if (Set(ref _selectedYear, value)) { Raise(nameof(PeriodDates)); Check(); } }
        }

        public int SelectedMonth
        {
            get => _selectedMonth;
            set { if (Set(ref _selectedMonth, value)) { Raise(nameof(PeriodDates)); Check(); } }
        }

        /// <summary>1.67.0: the days this month pays, only for a company with its own period.</summary>
        public string PeriodDates => _company == null ? string.Empty : PayPeriodText.Line(PayPeriodText.Of(_services, _company.Id, _selectedYear, _selectedMonth));

        public BatchResultRow SelectedResult
        {
            get => _selectedResult;
            set => Set(ref _selectedResult, value);
        }

        // -- plan summary -----------------------------------------------------
        public bool HasPlan { get => _hasPlan; private set => Set(ref _hasPlan, value); }
        public string TotalText => _plan != null ? _plan.TotalActive.ToString() : "0";
        public string ReadyText => _plan != null ? _plan.Ready.ToString() : "0";
        public string BlockedText => _plan != null ? _plan.Blocked.ToString() : "0";
        // 1.64.0: « À vérifier » also counts the employees whose net after the loan instalments falls under the SNMG,
        // so the chip and the footer « N net sous le SNMG » always agree (the footer names them).
        public string WarningsText => _plan != null ? _plan.Employees.Count(ToCheck).ToString() : "0";

        private static bool FloorOnly(BatchEmployeeCheck c) =>
            c.Severity == BatchCheckSeverity.Ok && c.BelowFloor && c.WillProcess && !c.AlreadyIssued;

        private static bool ToCheck(BatchEmployeeCheck c) => c.Severity == BatchCheckSeverity.Warning || FloorOnly(c);
        public bool AlreadyArchived => _plan != null && _plan.AlreadyArchived;

        // -- progress ---------------------------------------------------------
        public bool IsRunning { get => _isRunning; private set { if (Set(ref _isRunning, value)) Raise(nameof(CanRun)); } }
        public int ProgressDone { get => _progressDone; private set { if (Set(ref _progressDone, value)) Raise(nameof(ProgressText)); } }
        public int ProgressTotal { get => _progressTotal; private set { if (Set(ref _progressTotal, value)) Raise(nameof(ProgressText)); } }
        public string ProgressText => ProgressDone + " / " + ProgressTotal;

        // -- results ----------------------------------------------------------
        public bool HasResults { get => _hasResults; private set => Set(ref _hasResults, value); }
        public string SucceededText => _result != null ? _result.Succeeded.ToString() : "0";
        public string SkippedText => _result != null ? _result.Skipped.ToString() : "0";
        public string FailedText => _result != null ? _result.Failed.ToString() : "0";
        public bool IsComplete => _result != null && _result.IsComplete;

        public bool CanRun => _company != null && !_isRunning && _plan != null
            && (_plan.Ready > 0 || _plan.AlreadyIssuedCount > 0) && !_plan.AlreadyArchived;

        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public ICommand CheckCommand { get; }
        public ICommand RunCommand { get; }
        public ICommand OpenSelectedCommand { get; }
        public ICommand ExportAllCommand { get; }

        public Action RequestClose { get; set; }

        // -- pre-run check ----------------------------------------------------
        private void Check()
        {
            if (_company == null) return;

            HasResults = false;
            ResultRows.Clear();
            _result = null;

            _plan = _batch.Plan(_company.Id, _selectedYear, _selectedMonth);
            PlanRows.Clear();
            BuildLoanPanel();
            foreach (BatchEmployeeCheck c in _plan.Employees)
            {
                string reason = OptiPaie.Desktop.Localization.ServiceText.Show(c.Reason) ?? string.Empty; // one language
                if (c.BelowFloor && c.ProjectedNet.HasValue)
                    reason = Join(reason, string.Format(Fr, L("Batch_RowBelowFloor"), c.ProjectedNet.Value.ToString("N2", Fr)));

                PlanRows.Add(new BatchCheckRow
                {
                    EmployeeName = c.EmployeeName,
                    StatusLabel = c.AlreadyIssued ? L("Batch_IssuedStatus") : SeverityLabel(FloorOnly(c) ? BatchCheckSeverity.Warning : c.Severity),
                    StatusKind = c.AlreadyIssued ? "pending" : SeverityKind(FloorOnly(c) ? BatchCheckSeverity.Warning : c.Severity),
                    Reason = reason,
                    RecoveryText = c.RecoveryDue > 0m
                        ? (c.Capped ? c.RecoveryWithheld.ToString("N0", Fr) + " / " + c.RecoveryText : c.RecoveryText)
                        : string.Empty,
                    NetText = c.RecoveryDue > 0m && c.ProjectedNet.HasValue
                        ? (c.Capped || c.BelowFloor ? "⚠ " : string.Empty) + c.ProjectedNet.Value.ToString("N2", Fr)
                        : string.Empty
                });
            }

            HasPlan = true;
            // 1.50.0: the loans and advances are in their own panel (ticked boxes), not in this line.
            string summary = string.Format(Fr, L("Batch_PlanSummary"), _plan.TotalActive, _plan.Ready, _plan.Blocked);
            if (_plan.BelowFloorCount > 0)
            {
                List<string> who = _plan.Employees.Where(e => e.WillProcess && e.BelowFloor).Select(e => e.EmployeeName).ToList();
                summary += "  ·  " + string.Format(Fr, L("Batch_RecoveryBelowFloorNames"), _plan.BelowFloorCount,
                    string.Join(", ", who.Take(3)) + (who.Count > 3 ? " …" : string.Empty));
            }

            if (_plan.AlreadyIssuedCount > 0)
                summary = string.Format(Fr, L("Batch_IssuedBanner"), PeriodName(), _plan.AlreadyIssuedCount) + "  ·  " + summary;

            StatusMessage = _plan.AlreadyArchived ? L("Batch_AlreadyArchived") : summary;

            RaiseSummary();
        }

        private static string Join(string a, string b) => string.IsNullOrEmpty(a) ? b : a + "  ·  " + b;

        // -- 1.50.0: the loans panel ---------------------------------------------------------------
        private void BuildLoanPanel()
        {
            LoanRows.Clear();
            _netBefore.Clear();
            foreach (BatchEmployeeCheck c in _plan.Employees.Where(e => e.WillProcess && !e.AlreadyIssued && e.LoanDues.Count > 0))
            {
                _netBefore[c.EmployeeId] = c.NetBeforeRecovery;
                // Advances first, then loans (the order the minimum kept by the worker serves them).
                foreach (LoanDue d in c.LoanDues.OrderBy(x => x.Type == Core.Enums.LoanType.Advance ? 0 : 1))
                {
                    bool advance = d.Type == Core.Enums.LoanType.Advance;
                    LoanRows.Add(new LoanPanelRow
                    {
                        LoanId = d.LoanId,
                        EmployeeId = c.EmployeeId,
                        EmployeeName = c.EmployeeName,
                        IsAdvance = advance,
                        TypeLabel = advance ? L("Batch_LoanAdvance") : L("Batch_LoanLoan"),
                        InstallmentNo = d.InstallmentNo,
                        InstallmentCount = Math.Max(d.InstallmentNo, d.InstallmentCount),
                        Due = d.Deferred ? d.WouldBeDue : d.Due,
                        InitiallyPostponed = d.Deferred,
                        IsChecked = !d.Deferred,
                        Changed = RecomputeLoanPanel
                    });
                }
            }

            RecomputeLoanPanel();
            Raise(nameof(ShowLoanPanel));
            Raise(nameof(LoanPanelCountText));
        }

        /// <summary>
        /// The panel's figures, live: per employee, what the ticked lines ask, limited by the minimum
        /// the worker keeps (the same rule the payslip applies), served advances first.
        /// </summary>
        private void RecomputeLoanPanel()
        {
            decimal total = 0m;
            foreach (IGrouping<long, LoanPanelRow> g in LoanRows.GroupBy(r => r.EmployeeId))
            {
                decimal asked = g.Where(r => r.IsChecked).Sum(r => r.Due);
                decimal? before = _netBefore.TryGetValue(g.Key, out decimal? nb) ? nb : null;
                decimal room = asked;
                if (before.HasValue)
                {
                    decimal keep = before.Value > 0m ? _services.Loans.MinimumKept(_company.Id, before.Value) : 0m;
                    room = Math.Min(asked, Math.Max(0m, before.Value - keep));
                }

                decimal left = room;
                foreach (LoanPanelRow r in g)
                {
                    if (!r.IsChecked)
                    {
                        r.IsMuted = true;
                        r.StepText = L("Batch_LoanPostponed");
                        r.AmountText = 0m.ToString("N2", Fr);
                        r.SecondLabel = L("Batch_LoanCarried");
                        r.SecondValue = r.Due.ToString("N2", Fr);
                        continue;
                    }

                    decimal take = Math.Min(r.Due, left);
                    left -= take;
                    total += take;
                    r.IsMuted = false;
                    r.AmountText = take.ToString("N2", Fr);
                    if (take < r.Due)
                    {
                        r.StepText = L("Batch_LoanCapped");
                        r.SecondLabel = L("Batch_LoanCarried");
                        r.SecondValue = (r.Due - take).ToString("N2", Fr);
                    }
                    else
                    {
                        r.StepText = string.Format(Fr, L("Batch_LoanStep"), r.InstallmentNo, r.InstallmentCount);
                        r.SecondLabel = before.HasValue ? L("Batch_LoanNetAfter") : string.Empty;
                        r.SecondValue = before.HasValue ? (before.Value - room).ToString("N2", Fr) : string.Empty;
                    }
                }
            }

            LoanPanelTotalText = string.Format(Fr, L("Batch_LoanPanelTotal"), total.ToString("N2", Fr));
        }

        /// <summary>Writes the boxes the user changed (unticked = postponed) just before the run.</summary>
        private bool ApplyLoanPanel()
        {
            foreach (LoanPanelRow r in LoanRows.Where(x => x.IsChecked == x.InitiallyPostponed))
            {
                OptiPaie.Core.Primitives.Result done = _services.Loans.SetDeferral(r.LoanId, _selectedYear, _selectedMonth, !r.IsChecked);
                if (done.IsFailure)
                {
                    Dialogs.Error(string.Format(Fr, L("Batch_LoanDeferralFailed"), r.EmployeeName, done.Error));
                    return false;
                }
            }

            return true;
        }

        // The month in the screen's language (the Arabic messages read « أجور décembre 2026 »).
        private string PeriodName() => OptiPaie.Desktop.Localization.UiMonths.Name(_selectedMonth, Fr.DateTimeFormat.GetMonthName(_selectedMonth)) + " " + _selectedYear;

        /// <summary>
        /// The reason a payslip was not made, in the user's language (0048). A known code gets its
        /// plain sentence; anything else keeps the program's own message - never a bare red number.
        /// </summary>
        private static string Reason(BatchEmployeeResult r)
        {
            if (!string.IsNullOrEmpty(r.Code))
            {
                string key = "Batch_Reason_" + r.Code;
                string text = L(key);
                if (!string.IsNullOrEmpty(text) && text != key)
                {
                    // A sanity block keeps its details (which line, which amount) after the sentence.
                    return r.Code == OptiPaie.Core.Constants.PayrollErrorCodes.SanityBlocked && !string.IsNullOrEmpty(r.Message)
                        ? text + "  —  " + OptiPaie.Desktop.Localization.ServiceText.Show(r.Message).Replace(Environment.NewLine, " ")
                        : text;
                }
            }

            return string.IsNullOrEmpty(r.Message) ? OptiPaie.Desktop.Localization.TranslationSource.Instance["Batch_Reason_Unknown"] : OptiPaie.Desktop.Localization.ServiceText.Show(r.Message);
        }

        // -- run --------------------------------------------------------------
        private async Task RunAsync()
        {
            if (!CanRun) return;

            // Payroll shows the truth before it runs — but only when there is truth worth seeing.
            // Stop for the review only if at least one employee has something that changes a payslip
            // (unjustified absence or a half day) or is missing attendance. When the whole month is
            // clean, run straight through, exactly as before — no table of zeros — and say below that
            // the attendance check happened and found nothing.
            System.Collections.Generic.IReadOnlyList<Core.Dtos.PayrollReviewRow> review =
                _batch.BuildReview(_company.Id, _selectedYear, _selectedMonth);
            int noteworthy = review.Count(r => r.Noteworthy);
            int noData = review.Count(r => r.NoAttendance);
            bool reviewed = OptiPaie.Core.Payroll.PayrollReviewPolicy.NeedsReview(review);
            if (reviewed)
            {
                var reviewVm = new PayrollReviewViewModel(L("Review_TitleBatch"), review);
                var reviewWin = new OptiPaie.Desktop.Views.PayrollReviewWindow
                {
                    DataContext = reviewVm, Owner = System.Windows.Application.Current.MainWindow
                };
                App.ApplyFlowDirection(reviewWin);
                reviewVm.RequestClose = ok => { try { reviewWin.DialogResult = ok; } catch { reviewWin.Close(); } };
                if (reviewWin.ShowDialog() != true) { StatusMessage = OptiPaie.Desktop.Localization.ServiceText.Show("Émission annulée."); return; }
                _services.Audit.Record("PayrollRun", 0, OptiPaie.Core.Auditing.AuditAction.Approved,
                    "Paie du mois (lot) émise après revue : " + review.Count + " employé(s), " + noteworthy + " à vérifier, " + noData + " sans pointage.");
            }

            // 0048: a month already issued is said in words BEFORE running, with the choice to redo it.
            bool regenerate = false;
            if (_plan.AlreadyIssuedCount > 0)
            {
                regenerate = Dialogs.Confirm(string.Format(Fr, L("Batch_RedoConfirm").Replace("\\n", Environment.NewLine),
                    PeriodName(), _plan.AlreadyIssuedCount, _plan.Ready));
                if (!regenerate && _plan.Ready == 0)
                {
                    StatusMessage = L("Batch_NothingToDo");
                    return;
                }
            }

            // 1.52.0: a contract that ends this month is paid up to its end date; the user confirms the
            // list ONCE, and the exit is recorded at that date after the run (leave stops accruing there).
            System.Collections.Generic.IReadOnlyList<BatchEmployeeCheck> ends = _plan.ContractEndsToConfirm;
            if (ends.Count > 0)
            {
                string list = string.Join(Environment.NewLine, ends.Select(e => "• " + e.EmployeeName + " — "
                    + e.ContractEndDate.Value.ToString("dd/MM/yyyy", Fr)
                    + (string.IsNullOrEmpty(e.ContractEndDaysText) ? string.Empty : "  (" + e.ContractEndDaysText + ")")));
                if (!Dialogs.Confirm(string.Format(Fr, L("Batch_ContractEndsConfirm").Replace("\n", Environment.NewLine), ends.Count, list)))
                {
                    StatusMessage = L("Batch_ContractEndsCancelled");
                    return;
                }
            }

            // 1.50.0: the boxes unticked in the panel are postponed now - one write per change, no dialog.
            if (!ApplyLoanPanel()) { Check(); return; }

            IsRunning = true;
            HasResults = false;
            ProgressTotal = _plan.TotalActive;
            ProgressDone = 0;
            StatusMessage = L("Batch_Processing");

            long companyId = _company.Id;
            int year = _selectedYear, month = _selectedMonth;

            var progress = new Progress<BatchProgress>(p =>
            {
                ProgressTotal = p.Total;
                ProgressDone = p.Done;
                if (!string.IsNullOrEmpty(p.CurrentEmployee)) StatusMessage = L("Batch_Processing") + " " + p.CurrentEmployee;
            });

            BatchPayrollResult result;
            try
            {
                result = await Task.Run(() => _batch.Run(companyId, year, month, progress, regenerate));
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Batch payroll run", ex);
                Dialogs.ErrorWithLog("Le traitement de la paie a échoué. فشلت معالجة الأجور.", ex);
                IsRunning = false;
                return;
            }

            _result = result;

            // 1.52.0: the confirmed contract ends - the exit is written once the month is paid.
            foreach (BatchEmployeeCheck e in ends)
            {
                bool paid = result.Results.Any(r => r.EmployeeId == e.EmployeeId && r.Outcome == BatchOutcome.Succeeded);
                if (!paid || !e.EndingContractId.HasValue) continue;
                OptiPaie.Core.Primitives.Result done = _batch.ConfirmContractEnd(e.EndingContractId.Value, e.ContractEndDate.Value);
                if (done.IsFailure) _services.Logger?.Error("Fin de contrat " + e.EmployeeName + " : " + done.Error);
            }

            ResultRows.Clear();
            foreach (BatchEmployeeResult r in result.Results)
            {
                ResultRows.Add(new BatchResultRow
                {
                    PayslipId = r.PayslipId,
                    EmployeeId = r.EmployeeId,
                    EmployeeName = r.EmployeeName,
                    StatusLabel = OutcomeLabel(r.Outcome),
                    StatusKind = r.Code == BatchPayrollService.AlreadyIssuedCode ? "pending" : OutcomeKind(r.Outcome),
                    Message = r.Outcome == BatchOutcome.Succeeded ? Paid(r) : Reason(r),
                    NetText = r.Outcome == BatchOutcome.Succeeded ? r.Net.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—"
                });
            }

            IsRunning = false;
            HasResults = true;
            Raise(nameof(ShowLoanPanel));
            // Every payslip not made is named with its reason in the grid; here, the reasons counted.
            string reasons = string.Join("  ·  ", result.Results
                .Where(x => x.Outcome != BatchOutcome.Succeeded)
                .GroupBy(Reason)
                .Select(g => g.Count() + " × " + g.Key));
            StatusMessage = string.Format(Fr, L("Batch_ResultCounts"),
                result.Succeeded, result.Skipped, result.Failed)
                + (string.IsNullOrEmpty(reasons) ? string.Empty : "  ·  " + string.Format(Fr, L("Batch_ResultReasons"), reasons))
                + (reviewed ? string.Empty : "  ·  " + L("Payroll_AttendanceChecked"));
            RaiseResults();
        }

        /// <summary>The note of a payslip that was made; 1.65.0: says when the French name is written in Arabic letters.</summary>
        private static string Paid(BatchEmployeeResult r)
        {
            string note = OptiPaie.Desktop.Localization.ServiceText.Show(r.Message);
            if (r.EmployeeName == null || !r.EmployeeName.Any(c => c >= '\u0600' && c <= '\u06FF')) return note;
            return (string.IsNullOrEmpty(note) ? string.Empty : note + "  ·  ")
                + string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["Payroll_ArabicNameOnPayslip"], r.EmployeeName);
        }

        // -- drill-in ---------------------------------------------------------
        private void OpenSelected()
        {
            if (_selectedResult == null || !_selectedResult.CanOpen) return;

            Payslip payslip = _services.Archive.GetPayslip(_selectedResult.PayslipId);
            if (payslip == null) { Dialogs.Error(OptiPaie.Desktop.Localization.TranslationSource.Instance["Archive_PayslipMissing"]); return; }

            Employee employee = _services.Employees.Get(_selectedResult.EmployeeId);
            FichePaieModel model = _fiche.FromPayslip(
                _company, employee, payslip, _services.Localization.IsRightToLeft, _selectedYear, _selectedMonth);

            try { _fiche.Preview(model); }
            catch (Exception ex) { Dialogs.ErrorWithLog("Impossible d'ouvrir la fiche. تعذّر فتح الكشف.", ex); }
        }

        // -- batch export -----------------------------------------------------
        private void ExportAll()
        {
            if (_result == null || _result.Succeeded == 0) return;

            var dialog = new SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                Filter = "Document PDF (*.pdf)|*.pdf",
                FileName = string.Format(Fr, "Paie_{0}_{1:0000}-{2:00}.pdf",
                    Slug(_company.NameFr), _selectedYear, _selectedMonth)
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                var models = new List<FichePaieModel>();
                foreach (BatchResultRow row in ResultRows.Where(r => r.CanOpen))
                {
                    Payslip payslip = _services.Archive.GetPayslip(row.PayslipId);
                    if (payslip == null) continue;
                    Employee employee = _services.Employees.Get(row.EmployeeId);
                    models.Add(_fiche.FromPayslip(_company, employee, payslip, _services.Localization.IsRightToLeft, _selectedYear, _selectedMonth));
                }

                // One combined PDF: each payslip appends its own page(s) to the container. If one payslip
                // cannot be produced, the others are still exported and the failed ones are named.
                PayslipRender.BatchResult exported = PayslipRender.ExportBatch(models, dialog.FileName);

                foreach (PayslipRenderException failed in exported.Failed)
                {
                    _services.Logger.Error("Batch payslip export — " + failed.Employee + " " + failed.Period, failed.InnerException ?? failed);
                    try { CrashLog.Fatal("Batch payslip export — " + failed.Employee + " " + failed.Period, failed.InnerException ?? failed); } catch { }
                }

                if (exported.Failed.Count == 0)
                {
                    Dialogs.Info(exported.Exported + " bulletin(s) exporté(s) dans un seul PDF.");
                }
                else
                {
                    string names = string.Join(Environment.NewLine, exported.Failed.Select(f => "  • " + f.Employee + " (" + f.Period + ")"));
                    Dialogs.Info(OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft
                        ? "صُدِّر " + exported.Exported + " كشف. تعذّر إنتاج " + exported.Failed.Count + " كشف:" + Environment.NewLine + names
                          + Environment.NewLine + "سُجّلت التفاصيل التقنية: أرسلها إلى الدعم."
                        : exported.Exported + " bulletin(s) exporté(s). " + exported.Failed.Count + " fiche(s) n'ont pas pu être produites :"
                          + Environment.NewLine + names + Environment.NewLine + "Les détails techniques ont été enregistrés : transmettez-les au support.");
                }

                if (exported.Exported > 0)
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
                    catch { /* opening is best-effort */ }
                }
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Batch payslip export", ex);
                Dialogs.ErrorWithLog("Impossible d'exporter les bulletins. تعذّر تصدير الكشوف.", ex);
            }
        }

        // -- helpers ----------------------------------------------------------
        private void RaiseSummary()
        {
            Raise(nameof(TotalText)); Raise(nameof(ReadyText)); Raise(nameof(BlockedText));
            Raise(nameof(WarningsText)); Raise(nameof(AlreadyArchived)); Raise(nameof(CanRun));
        }

        private void RaiseResults()
        {
            Raise(nameof(SucceededText)); Raise(nameof(SkippedText)); Raise(nameof(FailedText)); Raise(nameof(IsComplete));
        }

        private static string SeverityKind(BatchCheckSeverity s) =>
            s == BatchCheckSeverity.Ok ? "success" : s == BatchCheckSeverity.Warning ? "pending" : "danger";

        private string SeverityLabel(BatchCheckSeverity s) =>
            s == BatchCheckSeverity.Ok ? L("Batch_Ready") : s == BatchCheckSeverity.Warning ? L("Batch_Warning") : L("Batch_Blocked");

        private static string OutcomeKind(BatchOutcome o) =>
            o == BatchOutcome.Succeeded ? "success" : o == BatchOutcome.Skipped ? "neutral" : "danger";

        private string OutcomeLabel(BatchOutcome o) =>
            o == BatchOutcome.Succeeded ? L("Batch_Succeeded") : o == BatchOutcome.Skipped ? L("Batch_Skipped") : L("Batch_Failed");

        private static string Slug(string s) =>
            string.IsNullOrWhiteSpace(s) ? "entreprise" : new string(s.Where(ch => char.IsLetterOrDigit(ch)).ToArray());

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];
    }
}
