using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// The guided payroll flow: choose company → employee → period, the worksheet loads
    /// automatically, totals recompute live, and the Fiche de Paie is one click away.
    /// The engine and its services are used unchanged.
    /// </summary>
    public sealed class PayrollViewModel : ObservableObject, IActivable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly FicheService _fiche = new FicheService();

        private Company _selectedCompany;
        private Employee _selectedEmployee;
        private int _selectedMonth = DateTime.Now.Month;
        private int _selectedYear = DateTime.Now.Year;
        private PayrollElement _selectedCatalog;
        private string _status = string.Empty;
        private string _attendanceNote;
        private bool _recomputing;
        private bool _loading;

        private PayrollResult _lastResult;
        private PayrollGenerationRequest _lastRequest;
        private string _standingNotes;

        /// <summary>Recovery days the month's rest-day / holiday work earns instead of pay (company option).</summary>
        private decimal _recoveryDays;
        private bool _userEdited;   // true once the user touched the worksheet (never thrown away by a refresh)

        public PayrollViewModel(AppServices services)
        {
            _services = services;
            _fiche.Access = services.Authorization; // payslip print/export follows the role

            Companies = new ObservableCollection<Company>();
            Employees = new ObservableCollection<Employee>();
            Catalog = new ObservableCollection<PayrollElement>();
            Lines = new ObservableCollection<PayrollLineVM>();

            // 1.72.0 audit: it used to do nothing, silently, when no element was chosen; now it waits (greyed) for one.
            AddElementCommand = new RelayCommand(AddElement, () => SelectedEmployee != null && SelectedCatalogElement != null);
            RemoveLineCommand = new RelayCommand(p => RemoveLine(p as PayrollLineVM));
            SaveCommand = new RelayCommand(Save);
            PreviewCommand = new RelayCommand(() => WithFiche(m => _fiche.Preview(m)));
            PrintCommand = new RelayCommand(() => WithFiche(m => _fiche.Print(m)));
            ExportPdfCommand = new RelayCommand(ExportPdf);
            ResetCommand = new RelayCommand(LoadWorksheet);
            ManageItemsCommand = new RelayCommand(ManageItems);
            BatchCommand = new RelayCommand(OpenBatch);
            PrimesCommand = new RelayCommand(OpenPrimes);
            MonthCloseCommand = new RelayCommand(OpenMonthClose);
            OpenLoanCommand = new RelayCommand(p => OpenLoan(p as PayrollLineVM));
        }

        /// <summary>1.59.0: the advance line of the worksheet opens the advance with its whole schedule.</summary>
        public ICommand OpenLoanCommand { get; }

        private void OpenLoan(PayrollLineVM line)
        {
            if (line == null || line.LoanId <= 0) return;
            string name = SelectedEmployee == null ? string.Empty : (SelectedEmployee.LastNameFr + " " + SelectedEmployee.FirstNameFr).Trim();
            var vm = new LoanDetailViewModel(_services, line.LoanId, name);
            var window = new OptiPaie.Desktop.Views.LoanDetailWindow { DataContext = vm, Owner = System.Windows.Application.Current.MainWindow };
            OptiPaie.Desktop.App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();

            // A repayment by hand changes what this month withholds.
            ReloadLoanLines();
            Recompute();
        }

        /// <summary>
        /// 1.59.0 « Calculer sa paie » from the advances list: this employee's worksheet for that month,
        /// with the advance line inside, ready to preview and print. Nothing is saved here.
        /// </summary>
        public bool OpenFor(long employeeId, int year, int month, long loanId)
        {
            Employee target = Employees.FirstOrDefault(e => e.Id == employeeId);
            if (target == null) return false;

            if (!Years.Contains(year)) { Years.Add(year); Years.Sort(); Raise(nameof(Years)); }
            _selectedYear = year;
            _selectedMonth = month;
            Raise(nameof(SelectedYear));
            Raise(nameof(SelectedMonth));

            if (ReferenceEquals(target, _selectedEmployee)) LoadWorksheet();
            else SelectedEmployee = target;

            PayrollLineVM line = Lines.FirstOrDefault(l => l.IsLoan && l.LoanId == loanId);
            Status = line != null
                ? string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["LoanPlan_InPayslip"],
                    LoanPlan.MonthName(year, month), LoanPlan.Money(line.Amount))
                : string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["LoanPlan_NotInPayslip"], LoanPlan.MonthName(year, month));
            return true;
        }

        /// <summary>« Clôture du mois »: the month-end papers from the payslips already saved (read-only).</summary>
        private void OpenMonthClose()
        {
            if (SelectedCompany == null)
            {
                Dialogs.Info("Sélectionnez d'abord une entreprise.");
                return;
            }

            Dialogs.ShowMonthClose(new MonthCloseViewModel(_services, SelectedCompany.Id));
        }

        /// <summary>
        /// Opens « Primes fixes »: the primes each employee receives every month. On close the worksheet
        /// reloads, so a prime just given appears at once.
        /// </summary>
        private void OpenPrimes()
        {
            if (SelectedCompany == null)
            {
                Dialogs.Info("Sélectionnez d'abord une entreprise.");
                return;
            }

            Dialogs.ShowStandingPrimes(new StandingPrimesViewModel(_services, SelectedCompany.Id));
            LoadWorksheet();
        }

        /// <summary>
        /// Opens the company-wide "run the whole month" dialog. This does not touch the
        /// single-employee worksheet or calculation path in any way — it launches a separate
        /// orchestration that loops this same per-employee run for every active employee.
        /// </summary>
        private void OpenBatch()
        {
            if (SelectedCompany == null)
            {
                Dialogs.Info("Sélectionnez d'abord une entreprise.");
                return;
            }

            Dialogs.ShowBatchPayroll(new BatchPayrollViewModel(_services));
        }

        public ObservableCollection<Company> Companies { get; }
        public ObservableCollection<Employee> Employees { get; }
        public ObservableCollection<PayrollElement> Catalog { get; }
        public ObservableCollection<PayrollLineVM> Lines { get; }

        /// <summary>
        /// What the Attendance module contributed to this calculation, or null when the
        /// module is locked or the month has no pointage. Shown in the worksheet so the
        /// figures are never a black box.
        /// </summary>
        public string AttendanceNote
        {
            get => _attendanceNote;
            private set => Set(ref _attendanceNote, value);
        }

        public List<EnumOption> Months { get; } = BuildMonths();
        public List<int> Years { get; } = BuildYears();

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) { ReloadEmployees(); Raise(nameof(PeriodDates)); } }
        }

        public Employee SelectedEmployee
        {
            get => _selectedEmployee;
            set { if (Set(ref _selectedEmployee, value)) LoadWorksheet(); }
        }

        public int SelectedMonth
        {
            get => _selectedMonth;
            set { if (Set(ref _selectedMonth, value)) MonthChanged(); }
        }

        public int SelectedYear
        {
            get => _selectedYear;
            set { if (Set(ref _selectedYear, value)) MonthChanged(); }
        }

        public PayrollElement SelectedCatalogElement
        {
            get => _selectedCatalog;
            set => Set(ref _selectedCatalog, value);
        }

        public bool HasEmployee => _selectedEmployee != null;

        public string Status
        {
            get => _status;
            private set => Set(ref _status, value);
        }

        // Totals (formatted for display).
        private PayrollTotals _totals = new PayrollTotals(0, 0, 0, 0, 0, 0, 0, 0, 0);
        private decimal _totalGains;
        private decimal _totalRetenues;
        private decimal _lissage;

        public string GrossText => Money(_totals.SalaireBrut);
        public string CotisableText => Money(_totals.BaseCotisable);
        public string CnasText => Money(_totals.CnasEmployee);
        public string ImposableText => Money(_totals.BaseImposable);
        public string AbattementText => Money(_totals.Abattement);
        public string IrgText => Money(_totals.Irg);
        public string NetText => Money(_totals.NetSalaire);
        public string TotalGainsText => Money(_totalGains);
        public string TotalRetenuesText => Money(_totalRetenues);
        public string LissageText => Money(_lissage);
        public bool HasLissage => _lissage != 0m;

        public ICommand AddElementCommand { get; }
        public ICommand RemoveLineCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand PreviewCommand { get; }
        public ICommand PrintCommand { get; }
        public ICommand ExportPdfCommand { get; }
        public ICommand ResetCommand { get; }
        public ICommand ManageItemsCommand { get; }
        public ICommand BatchCommand { get; }
        public ICommand PrimesCommand { get; }
        public ICommand MonthCloseCommand { get; }

        /// <summary>The role may run/save payroll (hides Batch, Add line and Save).</summary>
        public bool CanEditPayroll => Composition.ScreenAccess.CanEdit(_services, "payroll");

        /// <summary>The role may print/export a payslip (hides Print and Export PDF).</summary>
        public bool CanExportPayslips => Composition.ScreenAccess.CanExport(_services, "payroll");

        public void OnActivated()
        {
            Catalog.Clear();
            foreach (PayrollElement el in _services.PayrollElements.GetAll(false))
            {
                Catalog.Add(el);
            }

            // The active company comes from the single global selector in the header
            // (its setter reloads this company's employees — payroll logic is unchanged).
            Company before = SelectedCompany;
            SelectedCompany = _services.CompanyContext.Active;

            // Coming back to the same company: refresh an UNTOUCHED worksheet, so primes given or hours
            // entered meanwhile appear at once. A worksheet the user edited is never thrown away.
            if (ReferenceEquals(before, SelectedCompany) && SelectedEmployee != null && !_userEdited)
            {
                LoadWorksheet();
            }
        }

        private void ReloadEmployees()
        {
            Employees.Clear();
            if (SelectedCompany != null)
            {
                foreach (Employee e in _services.Employees.GetByCompany(SelectedCompany.Id, false))
                {
                    Employees.Add(e);
                }
            }

            SelectedEmployee = Employees.FirstOrDefault();
        }

        /// <summary>
        /// The automatic loan/advance lines of the SELECTED month: one line per loan or advance (0048),
        /// oldest first — the same lines as the month run. Called when the worksheet loads AND when the
        /// month or year changes (1.49.0): a line belongs to its month, and keeping December's line
        /// on an October payslip withheld a month the employee had already repaid in cash.
        /// </summary>
        private void AddLoanLines()
        {
            if (SelectedEmployee == null || !_services.LicenseGate.IsEnabled(ModuleKeys.Loans)) return;
            foreach (OptiPaie.Core.Dtos.LoanDue due in _services.Loans.GetMonthlyDue(SelectedEmployee.Id, SelectedYear, SelectedMonth))
            {
                if (due.Due <= 0m) continue;
                int count = LoanPlan.Count(_services.Loans.GetSchedule(due.LoanId));
                Lines.Add(new PayrollLineVM(Recompute)
                {
                    IsManual = true,
                    IsLoan = true,
                    LoanId = due.LoanId,
                    LoanLinkText = (due.InstallmentNo > 0 && count > 0 ? LoanPlan.InstalmentOf(due.InstallmentNo, Math.Max(count, due.InstallmentNo)) + "  ·  " : string.Empty)
                        + OptiPaie.Desktop.Localization.TranslationSource.Instance["LoanPlan_SeeAdvance"],
                    IsGain = false,
                    Rubrique = due.Type == LoanType.Advance
                        ? OptiPaie.Core.Payroll.LoanLines.AdvanceLabel
                        : OptiPaie.Core.Payroll.LoanLines.LoanLabel,
                    Base = FmtBase(due.Due)
                });
            }
        }

        /// <summary>The period changed: the loan lines are replaced by the new month's (other lines kept).</summary>
        /// <summary>1.67.0: the days this month pays, « Période : … », only for a company with its own period.</summary>
        public string PeriodDates => SelectedCompany == null ? string.Empty : PayPeriodText.Line(PayPeriodText.Of(_services, SelectedCompany.Id, SelectedYear, SelectedMonth));

        private void MonthChanged()
        {
            Raise(nameof(PeriodDates));
            // Where the period changes, so do the days in more and the standing lines: the sheet is read again.
            if (SelectedCompany != null && _services.PayPeriods != null && _services.PayPeriods.GetChoice(SelectedCompany.Id).FromYear > 0)
            {
                LoadWorksheet();
                return;
            }
            ReloadLoanLines();
            Recompute();
        }

        private void ReloadLoanLines()
        {
            if (SelectedEmployee == null) return;
            foreach (PayrollLineVM l in Lines.Where(x => x.IsLoan).ToList()) Lines.Remove(l);
            AddLoanLines();
        }

        private void LoadWorksheet()
        {
            _loading = true;
            Lines.Clear();
            Raise(nameof(HasEmployee));

            if (SelectedEmployee == null)
            {
                _loading = false;
                _lastResult = null;
                UpdateTotals(new PayrollTotals(0, 0, 0, 0, 0, 0, 0, 0, 0));
                Status = T("Payroll_PickEmployee");
                return;
            }

            Lines.Add(new PayrollLineVM(Recompute)
            {
                IsBaseSalary = true,
                IsGain = true,
                Rubrique = T("Payroll_BaseSalaryRow"), // display only: the base row is sent as the base, never as a line
                Base = FmtBase(SelectedEmployee.BaseSalary)
            });

            // Standing primes + paid hours — the SAME resolution the month run uses (BatchPayrollService),
            // each line carrying the exact entry the month run would send.
            _standingNotes = null;
            _recoveryDays = 0m;
            if (_services.StandingPay != null && SelectedCompany != null)
            {
                ProrationResult pr = ResolveDays(out _, out _, out _, out _);
                StandingPayResolution standing = _services.StandingPay.Resolve(
                    SelectedCompany.Id, SelectedEmployee, SelectedYear, SelectedMonth, pr,
                    _services.LicenseGate.IsEnabled(ModuleKeys.Attendance));
                foreach (StandingPayLine s in standing.Lines)
                {
                    var line = new PayrollLineVM(Recompute)
                    {
                        ElementId = s.ElementId,
                        IsGain = s.IsGain,
                        IsManual = s.Kind == StandingLineKind.Hours,
                        Rubrique = s.LabelFr, RubriqueAr = s.LabelAr,
                        Base = FmtBase(s.DisplayBase),
                        Taux = s.DisplayTaux
                    };
                    line.StandingEntry = s.Entry; // last: setting Base/Taux above would clear it
                    Lines.Add(line);
                }

                if (standing.Notices.Count > 0)
                {
                    _standingNotes = string.Join(Environment.NewLine, standing.Notices.Select(n => _services.Localization.IsRightToLeft && !string.IsNullOrEmpty(n.Ar) ? n.Ar : n.Fr));
                }
                _recoveryDays = standing.RecoveryDaysEarned;
            }
            else
            {
                foreach (EmployeeElement assignment in _services.Employees.GetElements(SelectedEmployee.Id))
                {
                    if (!assignment.IsActive)
                    {
                        continue;
                    }

                    PayrollElement el = _services.PayrollElements.Get(assignment.ElementId);
                    if (el == null || el.IsDeleted || !el.IsEnabled)
                    {
                        continue;
                    }

                    Lines.Add(new PayrollLineVM(Recompute)
                    {
                        ElementId = el.Id,
                        IsGain = el.ElementType == ElementType.Gain,
                        Rubrique = el.NameFr, RubriqueAr = el.NameAr,
                        Base = FmtBase(assignment.Amount ?? el.DefaultAmount ?? 0m)
                    });
                }
            }

            // Loans integration — automatic, input only. When the Loans module is
            // licensed and the employee has an instalment due this period, it appears as
            // a deduction line. Removing the line before saving skips the recovery for
            // the month; the loan schedule itself is only touched when payroll is saved.
            AddLoanLines();

            _loading = false;
            Recompute();
            _userEdited = false;
        }

        private void AddElement()
        {
            if (SelectedEmployee == null || SelectedCatalogElement == null)
            {
                return;
            }

            PayrollElement el = SelectedCatalogElement;
            Lines.Add(new PayrollLineVM(Recompute)
            {
                ElementId = el.Id,
                IsGain = el.ElementType == ElementType.Gain,
                Rubrique = el.NameFr, RubriqueAr = el.NameAr,
                Base = FmtBase(el.DefaultAmount ?? 0m)
            });

            Recompute();
        }

        private void ManageItems()
        {
            Dialogs.ShowPayrollItemsManager(new PayrollItemsViewModel(_services));

            PayrollElement keep = SelectedCatalogElement;
            Catalog.Clear();
            foreach (PayrollElement el in _services.PayrollElements.GetAll(false))
            {
                Catalog.Add(el);
            }

            if (keep != null)
            {
                foreach (PayrollElement el in Catalog)
                {
                    if (el.Id == keep.Id)
                    {
                        SelectedCatalogElement = el;
                        break;
                    }
                }
            }
        }

        private void RemoveLine(PayrollLineVM line)
        {
            if (line == null || line.IsBaseSalary)
            {
                return;
            }

            Lines.Remove(line);
            Recompute();
        }

        private void Recompute()
        {
            if (_loading || _recomputing || SelectedEmployee == null || SelectedCompany == null)
            {
                return;
            }

            _recomputing = true;
            _userEdited = true;
            try
            {
                // A negative « Base » would be silently ignored by the engine (it falls back to the
                // stored salary). Surface the rejection instead of computing on a different number.
                PayrollLineVM baseLine = Lines.FirstOrDefault(l => l.IsBaseSalary);
                if (baseLine != null && baseLine.Amount < 0m)
                {
                    Status = T("Payroll_NegativeBase");
                    return; // keep the previous valid result
                }

                _lastRequest = BuildRequest();
                _lastResult = _services.Payroll.Preview(_lastRequest);

                if (_lastResult == null || !_lastResult.IsSuccess)
                {
                    PayrollMessage error = _lastResult?.Errors.FirstOrDefault();
                    Status = error != null ? OptiPaie.Desktop.Localization.ServiceText.Show(error.Text) : T("Payroll_CalcFailed");
                    return;
                }

                // Reflect the engine's exact per-line amounts back into the worksheet display, so
                // the grid, the totals and the fiche all show the SAME (prorated) figures. Display
                // only — the engine inputs (raw Base×Taux) are untouched.
                ApplyEngineAmountsToLines(_lastResult);
                UpdateTotals(_lastResult.Totals);
                Status = T("Payroll_CalcUpToDate");
            }
            finally
            {
                _recomputing = false;
            }
        }

        /// <summary>
        /// Copies each engine-computed line amount back onto its worksheet line, so an absence-prorated
        /// base (and any percentage element computed on that prorated base) is shown exactly as the
        /// engine calculated it — never the raw, un-prorated Base×Taux. Manual and fixed-amount lines
        /// are not prorated, so their display already equals the engine amount and is left untouched.
        /// </summary>
        private void ApplyEngineAmountsToLines(PayrollResult result)
        {
            foreach (PayrollLineVM line in Lines)
            {
                decimal? engine = null;
                if (line.IsBaseSalary)
                {
                    engine = result.Lines
                        .FirstOrDefault(l => l.ElementId == null && l.DisplayOrder == 0 && l.ElementType == ElementType.Gain)
                        ?.Amount;
                }
                else if (!line.IsManual && line.ElementId > 0)
                {
                    engine = result.Lines.FirstOrDefault(l => l.ElementId == line.ElementId)?.Amount;
                }

                line.SetEngineAmount(engine);
            }
        }

        private PayrollGenerationRequest BuildRequest()
        {
            decimal? baseOverride = null;
            var elements = new List<PayrollElementEntry>();

            foreach (PayrollLineVM line in Lines)
            {
                if (line.IsBaseSalary)
                {
                    baseOverride = line.Amount;
                    continue;
                }

                // An untouched automatic line (standing prime / paid hours) sends exactly what the month
                // run sends; an edited one is this month's override (Base x Taux, like any line).
                if (line.StandingEntry != null)
                {
                    elements.Add(line.StandingEntry);
                    continue;
                }

                var entry = new PayrollElementEntry
                {
                    ElementId = line.IsManual ? 0 : line.ElementId,
                    LineAmount = line.Amount,
                    IsManual = line.IsManual,
                    ManualLabel = line.Rubrique,
                    ManualType = line.IsGain ? ElementType.Gain : ElementType.Deduction
                };
                // Keep « Base × Taux » on the saved payslip so a reprint shows it as the accountant typed
                // it (24 000 × 15 %, 200 × 13). Display only: the amount stays LineAmount (FixedAmount).
                PayrollLineVM.DisplayFactors(line.Base, line.Taux, out decimal? qty, out decimal? rate, out decimal? unit);
                if (qty.HasValue)
                {
                    entry.Quantity = qty;
                    entry.Rate = rate;
                    entry.UnitPrice = unit;
                }
                elements.Add(entry);
            }

            // Attendance integration — automatic, no import/export. When the Attendance
            // module is licensed AND the period has recorded days, absences reduce the
            // worked days and the recorded hours feed hour-based elements. Without
            // records the behaviour is byte-for-byte the previous one. This only changes
            // the ENGINE INPUTS: no formula, rate or legal rule is touched.
            AttendanceNote = null;
            ProrationResult days = ResolveDays(out decimal workedDays, out decimal workableDays, out decimal workedHours,
                out AttendanceSummary summary);
            if (summary != null && summary.RecordedDays > 0)
            {
                AttendanceNote = string.Format(T("Payroll_AttendanceStrip"), summary.AbsentDays, summary.HalfDays,
                    summary.WorkedHours.ToString("0.##", Fr), summary.OvertimeHours.ToString("0.##", Fr));
            }

            if (days != null && days.IsPartialMonth && days.EmployedFrom.HasValue && days.EmployedTo.HasValue)
            {
                string note = string.Format(T(
                    PayPeriodText.Of(_services, SelectedCompany?.Id, SelectedYear, SelectedMonth) is var w && w.IsShort && days.EmployedFrom.Value.Date == w.From && days.EmployedTo.Value.Date == w.To
                        ? "Payroll_PassageMonth" : "Payroll_PartialMonth"), days.EmployedFrom.Value.ToString("dd/MM", Fr),
                    days.EmployedTo.Value.ToString("dd/MM", Fr), workedDays.ToString("0.##", Fr), workableDays.ToString("0.##", Fr));
                AttendanceNote = string.IsNullOrEmpty(AttendanceNote) ? note : AttendanceNote + Environment.NewLine + note;
            }

            if (!string.IsNullOrEmpty(_standingNotes))
            {
                AttendanceNote = string.IsNullOrEmpty(AttendanceNote) ? _standingNotes : AttendanceNote + Environment.NewLine + _standingNotes;
            }

            // 1.63.0: an employee « sans contrat » this month - said once, in plain words, on the payroll screen.
            if (SelectedEmployee != null && EmployeeContractKind.IsWithoutContract(
                    _services.Employees.GetContractKinds(SelectedEmployee.Id), SelectedYear, SelectedMonth))
            {
                string kindNote = T("Payroll_WithoutContractNote");
                AttendanceNote = string.IsNullOrEmpty(AttendanceNote) ? kindNote : AttendanceNote + Environment.NewLine + kindNote;
            }

            return new PayrollGenerationRequest
            {
                CompanyId = SelectedCompany.Id,
                EmployeeId = SelectedEmployee.Id,
                Year = SelectedYear,
                Month = SelectedMonth,
                WorkedDays = workedDays,
                WorkableDays = workableDays,
                UnpaidAbsenceDays = days?.DeductibleDays ?? 0m,
                WorkedHours = workedHours,
                BaseSalaryOverride = baseOverride,
                Elements = elements,
                RecoveryDaysEarned = _recoveryDays
            };
        }

        private void UpdateTotals(PayrollTotals totals)
        {
            _totals = totals;

            // TOTAL GAINS / TOTAL RETENUES come straight from the engine — never re-summed from the
            // editable worksheet (which carries the full, un-prorated base). By construction the
            // engine's gross IS the sum of its gain lines, and total deductions = gross − net, so the
            // on-screen NET is exactly TOTAL GAINS − TOTAL RETENUES and equals the fiche, the archived
            // bulletin and the CNAS base, to the centime.
            _totalGains = totals.SalaireBrut;
            _totalRetenues = totals.SalaireBrut - totals.NetSalaire;

            _lissage = 0m;
            if (_lastResult != null)
            {
                foreach (PayrollCalculationStep step in _lastResult.Trace)
                {
                    if (step.Key == "LISSAGE")
                    {
                        _lissage = step.Amount;
                    }
                }
            }

            Raise(nameof(GrossText));
            Raise(nameof(CotisableText));
            Raise(nameof(CnasText));
            Raise(nameof(ImposableText));
            Raise(nameof(AbattementText));
            Raise(nameof(IrgText));
            Raise(nameof(NetText));
            Raise(nameof(TotalGainsText));
            Raise(nameof(TotalRetenuesText));
            Raise(nameof(LissageText));
            Raise(nameof(HasLissage));
        }

        private void Save()
        {
            if (!EnsureComputed())
            {
                return;
            }

            // Payroll shows the truth before it runs — but only when there is truth worth seeing.
            // If nothing on the attendance would change this payslip (no unjustified absence, no
            // half day) and attendance is on file, the review is a table of zeros: run straight
            // through, exactly as before, and simply note below that the check happened.
            Core.Dtos.PayrollReviewRow reviewRow =
                _services.Batch.BuildReviewRow(SelectedCompany.Id, SelectedEmployee.Id, SelectedYear, SelectedMonth);
            bool reviewed = OptiPaie.Core.Payroll.PayrollReviewPolicy.NeedsReview(new[] { reviewRow });
            if (reviewed)
            {
                var reviewVm = new PayrollReviewViewModel(T("Review_Title"), new[] { reviewRow });
                var reviewWin = new OptiPaie.Desktop.Views.PayrollReviewWindow
                {
                    DataContext = reviewVm, Owner = System.Windows.Application.Current.MainWindow
                };
                App.ApplyFlowDirection(reviewWin);
                reviewVm.RequestClose = ok => { try { reviewWin.DialogResult = ok; } catch { reviewWin.Close(); } };
                if (reviewWin.ShowDialog() != true) { Status = T("Payroll_IssueCancelled"); return; }
                _services.Audit.Record("Payslip", 0, OptiPaie.Core.Auditing.AuditAction.Approved,
                    "Paie émise après revue : " + reviewRow.Employee + " (" + reviewRow.Basis + ", ÷" + reviewRow.Divisor + ").");
            }

            // PART 2 — the pre-issue guard. If the payslip tripped any sanity rule, the
            // user must deliberately acknowledge a bilingual warning before it is issued;
            // the acknowledgement is recorded in the audit log by the service. A clean
            // payslip goes straight through.
            PayslipSanityReport sanity = _services.Payroll.Inspect(_lastRequest);
            bool acknowledged = false;
            if (sanity.HasWarnings)
            {
                string msg = OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft
                    ? "أثار هذا الكشف " + sanity.Warnings.Count + " تنبيه(ات) للمراقبة:" + Environment.NewLine
                      + sanity.SummaryAr + Environment.NewLine + Environment.NewLine + "أتريد إصداره رغم ذلك؟"
                    : "Ce bulletin a déclenché " + sanity.Warnings.Count + " alerte(s) de contrôle :" + Environment.NewLine
                      + sanity.SummaryFr + Environment.NewLine + Environment.NewLine + "Émettre quand même ?";
                if (!Dialogs.Confirm(msg))
                {
                    Status = T("Payroll_IssueCancelled");
                    return;
                }
                acknowledged = true;
            }

            Result<long> result = _services.Payroll.Generate(_lastRequest, acknowledged);
            if (!result.IsSuccess)
            {
                Dialogs.Error(result.Error);
                return;
            }

            // The payslip is archived — now, and only now, record the loan recovery so
            // the instalment shown on this payslip is deducted from the balance exactly
            // once. Recording is idempotent per period, so re-saving is safe. The payroll
            // engine is untouched: this runs entirely in the Loans module.
            string loanNote = RecordLoanRecovery(result.Value);

            // When the run went straight through (nothing worth reviewing), tell the user the
            // attendance check still happened and found nothing to flag.
            Status = reviewed
                ? OptiPaie.Desktop.Localization.TranslationSource.Instance["Payroll_SavedStatus"]
                : OptiPaie.Desktop.Localization.TranslationSource.Instance["Payroll_SavedStatus"] + "  ·  " + OptiPaie.Desktop.Localization.TranslationSource.Instance["Payroll_AttendanceChecked"];
            Dialogs.Info(OptiPaie.Desktop.Localization.TranslationSource.Instance["Payroll_SavedDialog"] + loanNote
                + (SelectedEmployee != null && SelectedEmployee.FrenchNameIsArabic() ? Environment.NewLine + string.Format(T("Payroll_ArabicNameOnPayslip"), SelectedEmployee) : string.Empty));
        }

        /// <summary>
        /// Records this period's loan recovery when the worksheet still carries the
        /// automatic "Remboursement prêt" line. Returns a short note for the dialog, or
        /// an empty string when nothing was recorded.
        /// </summary>
        private string RecordLoanRecovery(long payslipId)
        {
            if (!_services.LicenseGate.IsEnabled(ModuleKeys.Loans)) return string.Empty;
            if (!Lines.Any(l => l.IsLoan)) return string.Empty;

            // Credit the loan schedule EXACTLY what the payslip deducted for loan recovery — the loan
            // line as it appears on the fiche (the engine result), not the theoretical instalment. If
            // the accountant edited or zeroed the line, the loan follows. Falls back to the worksheet
            // amount if the engine result is momentarily unavailable.
            decimal withheld = _lastResult != null
                ? _lastResult.Lines
                    .Where(l => l.ElementType == ElementType.Deduction &&
                                OptiPaie.Core.Payroll.LoanLines.IsRecovery(l.LabelFr))
                    .Sum(l => l.Amount)
                : Lines.Where(l => l.IsLoan).Sum(l => l.Amount);

            decimal advance = _lastResult != null
                ? _lastResult.Lines.Where(l => l.ElementType == ElementType.Deduction && OptiPaie.Core.Payroll.LoanLines.IsAdvance(l.LabelFr)).Sum(l => l.Amount)
                : Lines.Where(l => l.IsLoan && OptiPaie.Core.Payroll.LoanLines.IsAdvance(l.Rubrique)).Sum(l => l.Amount);
            // Normally already recorded inside the payslip's own transaction (0048); this call is then a
            // no-op and only covers a payroll service without the recorder wired.
            _services.Loans.RecordPayrollDeductionsByKind(SelectedEmployee.Id, SelectedYear, SelectedMonth, withheld - advance, advance, payslipId);

            System.Collections.Generic.IReadOnlyList<OptiPaie.Core.Dtos.PayslipLoanLine> lines = _services.Loans.GetPayslipLines(payslipId);
            decimal taken = lines.Sum(l => l.Withheld);
            decimal postponed = lines.Sum(l => l.Postponed);
            if (taken <= 0m && postponed <= 0m) return string.Empty;

            bool ar = OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft;
            string note = Environment.NewLine + (ar ? "سُجِّل تسديد القرض: " + taken.ToString("N2", Fr) + " دج."
                                                    : "Remboursement de prêt enregistré : " + taken.ToString("N2", Fr) + " DA.");
            if (postponed > 0m) note += Environment.NewLine + (ar ? "الصافي غير كافٍ: أُجِّل " + postponed.ToString("N2", Fr) + " دج إلى الشهر القادم."
                                                                         : "Net insuffisant : " + postponed.ToString("N2", Fr) + " DA reportés au mois suivant.");
            return note;
        }

        private void ExportPdf()
        {
            WithFiche(model =>
            {
                var dialog = new SaveFileDialog
                { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                    Filter = "PDF (*.pdf)|*.pdf",
                    FileName = "fiche_paie_" + SelectedMonth.ToString("00", Fr) + "_" + SelectedYear + ".pdf"
                };

                if (dialog.ShowDialog() == true)
                {
                    _fiche.ExportPdf(model, dialog.FileName);
                    Dialogs.Info("Le PDF a été enregistré.");
                }
            });
        }

        private void WithFiche(Action<FichePaieModel> action)
        {
            if (!EnsureComputed())
            {
                return;
            }

            // Build the fiche from the ENGINE RESULT — the exact prorated per-line amounts the engine
            // computed — never from the editable worksheet lines (which carry the FULL, un-prorated
            // base). The fiche therefore no longer recomposes SALAIRE BRUT from the displayed lines:
            // its brut and net are the engine's, so the printed net equals the on-screen net, the
            // archived bulletin and the CNAS base, to the centime. This is the SAME builder the
            // archive uses (FromPayslip), so live preview and archive are identical.
            // The month's leave lines exactly as the saved payslip will freeze them.
            List<PayslipLeaveDay> leave = new List<PayslipLeaveDay>();
            try
            {
                leave.AddRange(_services.Leave.GetMonthLeave(SelectedEmployee.Id, SelectedYear, SelectedMonth));
                decimal baseSalary = _lastRequest.BaseSalaryOverride ?? SelectedEmployee.BaseSalary;
                OptiPaie.Services.PayslipLeaveLines.ApplyWithheld(leave, baseSalary, _lastRequest.WorkedDays,
                    _lastRequest.WorkableDays, OptiPaie.Services.PayslipLeaveLines.BaseLineAmount(_lastResult));
                if (_lastRequest.RecoveryDaysEarned > 0m)
                    leave.Add(new PayslipLeaveDay { Kind = PayslipLeaveDay.KindRecoveryEarned, LabelFr = OptiPaie.Services.PayslipLeaveLines.RecoveryFr,
                        LabelAr = OptiPaie.Services.PayslipLeaveLines.RecoveryAr, Days = _lastRequest.RecoveryDaysEarned });
            }
            catch (Exception ex) { _services.Logger?.Warn("Congés du mois (aperçu) : " + ex.Message); }

            FichePaieModel model = _fiche.FromResult(
                SelectedCompany, SelectedEmployee, SelectedYear, SelectedMonth,
                _lastResult, _services.Localization.IsRightToLeft, _lastRequest.WorkedDays,
                _services.ConfigurationService.GetCnasEmployeeRate(), _lastRequest.WorkableDays, leave);
            OptiPaie.Core.Payroll.PayWindow window = PayPeriodText.Of(_services, SelectedCompany.Id, SelectedYear, SelectedMonth);
            if (!window.IsCalendarMonth) { model.CoversFrom = window.From; model.CoversTo = window.To; }

            try
            {
                action(model);
            }
            catch (Exception ex)
            {
                Dialogs.ErrorWithLog("Impossible de produire la fiche de paie. تعذّر إنشاء كشف الراتب.", ex);
            }
        }

        private bool EnsureComputed()
        {
            if (SelectedEmployee == null)
            {
                Dialogs.Error("Sélectionnez un employé.");
                return false;
            }

            // A negative base is only parked by the live Recompute (which keeps the last VALID result);
            // block Save/export too so nothing is archived or printed on a stale base while the grid shows it.
            PayrollLineVM baseLine = Lines.FirstOrDefault(l => l.IsBaseSalary);
            if (baseLine != null && baseLine.Amount < 0m)
            {
                Status = T("Payroll_NegativeBase");
                Dialogs.Error("Le salaire de base ne peut pas être négatif. لا يمكن أن يكون الأجر القاعدي سالبًا.");
                return false;
            }

            if (_lastResult == null || !_lastResult.IsSuccess)
            {
                Recompute();
            }

            return _lastResult != null && _lastResult.IsSuccess;
        }

        private static string Money(decimal v) => v.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;

        /// <summary>Seeds the editable Base cell as clean 2-decimal text (the user may re-type it
        /// afterwards with a comma or a dot — <see cref="PayrollLineVM.BaseValue"/> parses both).</summary>
        private static string FmtBase(decimal v) => v.ToString("0.00", Fr);

        /// <summary>
        /// The month's worked / workable days and hours — mirrors BatchPayrollService.ResolveDays: with
        /// attendance, the company's basis, absences and the hire / exit dates; without attendance, the
        /// full month as before EXCEPT a hire or exit inside the month (paid its real days).
        /// </summary>
        private ProrationResult ResolveDays(out decimal workedDays, out decimal workableDays, out decimal workedHours,
            out AttendanceSummary summary)
        {
            decimal monthDays = PayPeriodText.Of(_services, SelectedCompany?.Id, SelectedYear, SelectedMonth).FullDays;
            workedDays = monthDays;
            workableDays = monthDays;
            workedHours = 0m;
            summary = null;
            ProrationResult pr = null;
            if (SelectedEmployee == null || SelectedCompany == null) return null;

            if (_services.LicenseGate.IsEnabled(ModuleKeys.Attendance))
            {
                summary = _services.Attendance.GetMonthlySummary(SelectedEmployee.Id, SelectedYear, SelectedMonth);
                if (summary != null && summary.RecordedDays > 0) workedHours = summary.WorkedHours;

                // The company's proration basis drives worked/workable days (default = today).
                pr = _services.WorkCalendar.ResolveForPayroll(
                    SelectedCompany.Id, SelectedEmployee.Id, SelectedYear, SelectedMonth, summary, true);
                workedDays = pr.WorkedDays;
                workableDays = pr.WorkableDays;
            }
            else if (_services.WorkCalendar != null)
            {
                ProrationResult p = _services.WorkCalendar.ResolveForPayroll(
                    SelectedCompany.Id, SelectedEmployee.Id, SelectedYear, SelectedMonth, null, false);
                if (p.IsPartialMonth)
                {
                    pr = p;
                    workedDays = p.WorkedDays;
                    workableDays = p.WorkableDays;
                }
            }

            return pr ?? new ProrationResult { WorkedDays = workedDays, WorkableDays = workableDays, Divisor = workableDays };
        }

        private static List<EnumOption> BuildMonths()
        {
            var list = new List<EnumOption>();
            for (int m = 1; m <= 12; m++)
            {
                string name = Fr.DateTimeFormat.GetMonthName(m);
                name = char.ToUpper(name[0], Fr) + name.Substring(1);
                list.Add(new EnumOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, name)));
            }

            return list;
        }

        private static List<int> BuildYears()
        {
            int now = DateTime.Now.Year;
            var list = new List<int>();
            for (int y = now - 4; y <= now + 1; y++)
            {
                list.Add(y);
            }

            return list;
        }

        /// <summary>1.64.0: the screen's own words in the screen's language.</summary>
        private static string T(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];
    }
}
