using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services
{
    /// <summary>
    /// Company-wide payroll run. Pure orchestration: it assembles, per employee, the SAME
    /// request the single-employee worksheet builds and calls the SAME
    /// <see cref="IPayrollService.Generate"/> in a loop. No engine logic lives here.
    /// <para>
    /// The request assembly in <see cref="BuildRequest"/> is a deliberate, field-for-field
    /// mirror of <c>PayrollViewModel.LoadWorksheet</c> + <c>PayrollViewModel.BuildRequest</c>
    /// (base salary → BaseSalaryOverride; active assigned elements; automatic loan deduction;
    /// attendance worked-days). Any divergence is a bug here and is caught by the
    /// batch-equals-single verification test.
    /// </para>
    /// </summary>
    public sealed class BatchPayrollService : IBatchPayrollService
    {
        private const string LoanLineLabel = "Remboursement prêt";

        private readonly IEmployeeService _employees;
        private readonly IPayrollElementService _elements;
        private readonly ILoanService _loans;
        private readonly IAttendanceService _attendance;
        private readonly IPayrollService _payroll;
        private readonly IContractService _contracts;
        private readonly IArchiveService _archive;
        private readonly Func<string, bool> _isModuleEnabled;
        private readonly OptiPaie.Core.Security.IAccessContext _access;
        private readonly IWorkCalendarService _workCalendar;
        private readonly IStandingPayService _standingPay;

        public BatchPayrollService(
            IEmployeeService employees,
            IPayrollElementService elements,
            ILoanService loans,
            IAttendanceService attendance,
            IPayrollService payroll,
            IContractService contracts,
            IArchiveService archive,
            Func<string, bool> isModuleEnabled,
            OptiPaie.Core.Security.IAccessContext access = null,
            IWorkCalendarService workCalendar = null,
            IStandingPayService standingPay = null)
        {
            _employees = Guard.AgainstNull(employees, nameof(employees));
            _elements = Guard.AgainstNull(elements, nameof(elements));
            _loans = Guard.AgainstNull(loans, nameof(loans));
            _attendance = Guard.AgainstNull(attendance, nameof(attendance));
            _payroll = Guard.AgainstNull(payroll, nameof(payroll));
            _contracts = Guard.AgainstNull(contracts, nameof(contracts));
            _archive = Guard.AgainstNull(archive, nameof(archive));
            _isModuleEnabled = isModuleEnabled ?? (_ => true);
            _access = access;
            _workCalendar = workCalendar; // null = historical behaviour (MonthDays, today)
            _standingPay = standingPay;   // null = historical behaviour (fixed amounts only, no paid hours)
        }

        // ------------------------------------------------------------------ plan

        public BatchPayrollPlan Plan(long companyId, int year, int month)
        {
            // 1.64.0 (speed): the loan ledger is checked once for the plan, not once per employee.
            using (OptiPaie.Core.Primitives.SettingsReadScope.Begin())
            using (_isModuleEnabled(ModuleKeys.Loans) ? _loans.HoldLedgerInLine() : null)
            {
                return PlanHeld(companyId, year, month);
            }
        }

        private BatchPayrollPlan PlanHeld(long companyId, int year, int month)
        {
            OptiPaie.Core.Payroll.PayWindow window = WindowOf(companyId, year, month);
            DateTime firstOfMonth = window.From;
            DateTime endOfMonth = window.To;

            var checks = new List<BatchEmployeeCheck>();
            Dictionary<long, long> issued = IssuedPayslips(companyId, year, month);
            // Date-aware population: an employee is on this run if they were employed AT ANY POINT in
            // the month — including a departing employee for their LAST month (exit date within the
            // month). A résiliation that takes effect on the 30th no longer silently drops the whole
            // month's salary. Employees who left before the month, or are disabled without an exit
            // date, are excluded. (Termination itself is unchanged; eligibility is driven by dates.)
            foreach (Employee emp in _employees.GetByCompany(companyId, true)
                         .Where(e => EmployedInPeriod(e, firstOfMonth, endOfMonth))
                         .OrderBy(e => e.LastNameFr))
            {
                var check = new BatchEmployeeCheck { EmployeeId = emp.Id, EmployeeName = Name(emp) };

                if (emp.BaseSalary <= 0m)
                {
                    check.Severity = BatchCheckSeverity.Blocking;
                    check.Reason = "Non payé : le salaire de base est vide. Complétez la fiche de l'employé. · لم يُدفع: الأجر القاعدي فارغ. أكمل ملف الموظف.";
                }
                // 1.63.0: an employee « sans contrat » this month has, by definition, no contract to activate.
                else if (!HadContractInPeriod(_contracts.GetByEmployee(emp.Id), firstOfMonth, endOfMonth)
                         && !EmployeeContractKind.IsWithoutContract(_employees.GetContractKinds(emp.Id), year, month))
                {
                    check.Severity = BatchCheckSeverity.Blocking;
                    check.Reason = "Non payé : aucun contrat actif ce mois-ci. Activez son contrat dans Contrats. · لم يُدفع: لا يوجد عقد ساري هذا الشهر. فعّل عقده في العقود.";
                }
                else
                {
                    // 1.52.0: no « Aucune présence saisie » warning any more - a working day nobody touched
                    // IS a day present (« Présent » is saved by removing the exception), so nothing is missing.
                    check.Severity = BatchCheckSeverity.Ok;
                }

                // 1.52.0: a contract that ends inside the month - paid up to that day (the same partial-month
                // rule as an exit), listed here so the user confirms it before the run records the exit.
                if (check.Severity != BatchCheckSeverity.Blocking)
                {
                    DescribeContractEnd(companyId, emp, check, year, month, firstOfMonth, endOfMonth);
                }

                if (issued.TryGetValue(emp.Id, out long issuedId))
                {
                    // 0048: never refuse in silence - the month is already issued for this person.
                    check.AlreadyIssued = true;
                    check.IssuedPayslipId = issuedId;
                    check.Reason = string.IsNullOrEmpty(check.Reason)
                        ? AlreadyIssuedReason
                        : AlreadyIssuedReason + "  |  " + check.Reason;
                }
                else if (check.WillProcess)
                {
                    ProjectRecovery(companyId, check, year, month);
                }

                checks.Add(check);
            }

            return new BatchPayrollPlan
            {
                CompanyId = companyId,
                Year = year,
                Month = month,
                AlreadyArchived = IsPeriodArchived(companyId, year, month),
                Employees = checks,
                NetFloor = SafeFloor(),
                Window = window
            };
        }

        /// <summary>1.67.0: the days a pay month covers (« Période de paie »); null = every company on calendar months.</summary>
        public Func<long, int, int, OptiPaie.Core.Payroll.PayWindow> PayWindowOf { get; set; }

        private OptiPaie.Core.Payroll.PayWindow WindowOf(long companyId, int year, int month) =>
            PayWindowOf?.Invoke(companyId, year, month) ?? OptiPaie.Core.Payroll.PayWindow.Calendar(year, month);

        public const string AlreadyIssuedCode = "Batch_AlreadyIssued";

        private static readonly System.Globalization.CultureInfo Fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");

        private void DescribeContractEnd(long companyId, Employee emp, BatchEmployeeCheck check, int year, int month,
            DateTime firstOfMonth, DateTime endOfMonth)
        {
            IReadOnlyList<OptiPaie.Core.Dtos.ContractSummary> contracts = _contracts.GetByEmployee(emp.Id);
            DateTime? end = OptiPaie.Core.Payroll.EmploymentWindow.ContractEndInMonth(
                contracts.Select(c => (c.Status, c.StartDate, c.EndDate)), firstOfMonth, endOfMonth);
            if (!end.HasValue) return;

            OptiPaie.Core.Dtos.ContractSummary ending = contracts
                .Where(c => c.Status != ContractStatus.Draft && c.EndDate.HasValue && c.EndDate.Value.Date == end.Value.Date)
                .OrderByDescending(c => c.StartDate).FirstOrDefault();
            check.ContractEndDate = end.Value.Date;
            check.EndingContractId = ending?.ContractId;
            check.ContractEndToConfirm = ending != null && ending.Status == ContractStatus.Active
                && (!emp.ExitDate.HasValue || emp.ExitDate.Value.Date > end.Value.Date);

            string days = string.Empty;
            if (_workCalendar != null)
            {
                ProrationResult p = _workCalendar.ResolveForPayroll(companyId, emp.Id, year, month, null, false);
                days = (p.WorkedDays + p.ExtraDays).ToString("0.##", Fr) + " / " + p.WorkableDays.ToString("0.##", Fr);
            }
            check.ContractEndDaysText = days;

            string date = end.Value.ToString("dd/MM/yyyy", Fr);
            string line = string.IsNullOrEmpty(days)
                ? "Fin de contrat le " + date + " · ينتهي العقد يوم " + date
                : "Fin de contrat le " + date + " : payé " + days + " jours · ينتهي العقد يوم " + date + ": يُدفع " + days + " يومًا";
            if (check.Severity == BatchCheckSeverity.Ok) check.Severity = BatchCheckSeverity.Warning;
            check.Reason = string.IsNullOrEmpty(check.Reason) ? line : check.Reason + "  |  " + line;
        }

        /// <summary>
        /// 1.52.0: records the exit of a contract that ended this month, at its end date, once the user has
        /// confirmed it - the same termination as the Contrats screen (exit date written, so leave stops
        /// accruing and the employee leaves the next month's run).
        /// </summary>
        public Result ConfirmContractEnd(long contractId, DateTime endDate)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.RunPayroll);
            return _contracts.Terminate(contractId, endDate.Date, "Fin de contrat · انتهاء العقد");
        }

        private const string AlreadyIssuedReason =
            "Bulletin déjà émis pour ce mois · كشف الراتب صادر مسبقًا لهذا الشهر";

        /// <summary>Employee id → live payslip id for the period (0048).</summary>
        private Dictionary<long, long> IssuedPayslips(long companyId, int year, int month)
        {
            var map = new Dictionary<long, long>();
            try
            {
                foreach (PayrollRun run in _archive.SearchRuns(companyId, year, month))
                {
                    PayrollRun full = _archive.GetRun(run.Id);
                    if (full?.Payslips == null) continue;
                    foreach (Payslip p in full.Payslips)
                        if (p.Status == PayslipStatus.Active && !map.ContainsKey(p.EmployeeId)) map[p.EmployeeId] = p.Id;
                }
            }
            catch (Exception)
            {
                // The plan never fails on this; the payroll service still refuses a duplicate.
            }

            return map;
        }

        /// <summary>Cancels one payslip with a reason (wired to the payslip revision service) - used
        /// only when the user explicitly asks to redo a month already issued.</summary>
        public Func<long, string, Result> CancelPayslip { get; set; }

        /// <summary>The floor for the « net below » flag (the SNMG); null provider = no flag.</summary>
        public Func<decimal> NetFloor { get; set; }

        private decimal SafeFloor()
        {
            try { return NetFloor != null ? NetFloor() : 0m; }
            catch (Exception) { return 0m; }
        }

        /// <summary>
        /// Before the run (0048): every loan/advance deduction this month will take for the employee,
        /// and the net the payslip will show with it — calculated exactly as the run will (same
        /// request, same engine, same cap). Only employees with something due are calculated.
        /// </summary>
        private void ProjectRecovery(long companyId, BatchEmployeeCheck check, int year, int month)
        {
            if (!_isModuleEnabled(ModuleKeys.Loans)) return;
            IReadOnlyList<LoanDue> all = _loans.GetMonthlyDue(check.EmployeeId, year, month);
            IReadOnlyList<LoanDue> dues = all.Where(d => d.Due > 0m && !d.RepaidByHand).ToList();
            // 1.50.0: the panel also lists the months the employer postponed (so they can be ticked again).
            check.LoanDues = all.Where(d => (d.Due > 0m && !d.RepaidByHand) || d.Deferred).ToList();
            if (check.LoanDues.Count == 0) return;

            if (dues.Count == 0)
            {
                // Everything postponed: the net before deductions is the net itself.
                try
                {
                    PayrollGenerationRequest r0 = BuildRequest(companyId, check.EmployeeId, year, month);
                    PayrollResult p0 = r0 == null ? null : _payroll.Preview(r0);
                    if (p0 != null && p0.IsSuccess) check.NetBeforeRecovery = p0.Totals.NetSalaire;
                }
                catch (Exception)
                {
                    // A projection must never block the plan.
                }

                return;
            }

            check.RecoveryDue = dues.Sum(d => d.Due);
            check.RecoveryText = string.Join(" + ", dues.Select(d =>
                (d.Type == LoanType.Advance ? "Avance " : "Prêt ")
                + (d.InstallmentNo > 0 ? d.InstallmentNo + "/" + (d.InstallmentNo - 1 + LoanLedgerMath.InstallmentsLeft(d.Outstanding, d.Installment)) + " " : string.Empty)
                + d.Due.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))));

            try
            {
                PayrollGenerationRequest request = BuildRequest(companyId, check.EmployeeId, year, month);
                if (request == null) return;
                PayrollResult preview = _payroll.Preview(request);
                if (preview == null || !preview.IsSuccess) return;

                check.ProjectedNet = preview.Totals.NetSalaire;
                check.RecoveryWithheld = preview.Lines
                    .Where(l => l.ElementType == ElementType.Deduction && LoanLines.IsRecovery(l.LabelFr))
                    .Sum(l => l.Amount);
                check.Capped = check.RecoveryWithheld < check.RecoveryDue;
                check.NetBeforeRecovery = preview.Totals.NetSalaire + check.RecoveryWithheld;
                decimal floor = SafeFloor();
                check.BelowFloor = floor > 0m && preview.Totals.NetSalaire < floor;
            }
            catch (Exception)
            {
                // A projection must never block the plan: the run itself decides.
            }
        }

        // ------------------------------------------------------------------ run

        /// <summary>1.68.0: the month-lease check for this instance (tests); null = <see cref="OptiPaie.Core.Online.SectionGuard.MonthAllowed"/>.</summary>
        public Func<long, int, int, OptiPaie.Core.Online.SectionBusyException> MonthCheck { get; set; }

        public BatchPayrollResult Run(long companyId, int year, int month, IProgress<BatchProgress> progress = null)
        {
            return Run(companyId, year, month, progress, false);
        }

        public BatchPayrollResult Run(long companyId, int year, int month, IProgress<BatchProgress> progress, bool regenerateIssued)
        {
            // The batch run is a first-class WRITE entry point (it persists a payslip per employee),
            // so it is guarded in its own right — not merely "transitively" via the services it calls.
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.RunPayroll);

            // 1.68.0: one PC per month (the month lease). Asked before anything is calculated: the refusal names the holder.
            OptiPaie.Core.Online.SectionBusyException notHere = (MonthCheck ?? OptiPaie.Core.Online.SectionGuard.MonthAllowed)?.Invoke(companyId, year, month);
            if (notHere != null) throw notHere;

            // 1.54.0: a few seconds alone on attendance, leave and advances (nothing at all when the online option is off).
            using (OptiPaie.Core.Online.IMonthRunHold hold = OptiPaie.Core.Online.SectionGuard.BeginMonthRun?.Invoke())
            {
                BatchPayrollResult result = RunMonth(companyId, year, month, progress, regenerateIssued);
                hold?.Complete();
                return result;
            }
        }

        private BatchPayrollResult RunMonth(long companyId, int year, int month, IProgress<BatchProgress> progress, bool regenerateIssued)
        {
            // 1.51.0: no month is run on a loan ledger an older program left behind - it is put back in
            // line first, from the repayment rows of the payslips that are actually there.
            // 1.64.0 (speed): checked once here for the whole run, not again for every employee.
            using (OptiPaie.Core.Primitives.SettingsReadScope.Begin())
            using (_isModuleEnabled(ModuleKeys.Loans) ? _loans.HoldLedgerInLine() : null)
            {
                return RunMonthHeld(companyId, year, month, progress, regenerateIssued);
            }
        }

        private BatchPayrollResult RunMonthHeld(long companyId, int year, int month, IProgress<BatchProgress> progress, bool regenerateIssued)
        {

            BatchPayrollPlan plan = Plan(companyId, year, month);
            var results = new List<BatchEmployeeResult>();
            int total = plan.Employees.Count;
            int done = 0;

            // Prefetch the whole company's attendance for the month in ONE query (no per-employee N+1).
            IReadOnlyDictionary<long, AttendanceSummary> attendanceCache =
                _isModuleEnabled(ModuleKeys.Attendance)
                    ? _attendance.GetCompanyMonthlySummary(companyId, year, month)
                        .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.First())
                    : null;

            foreach (BatchEmployeeCheck check in plan.Employees)
            {
                progress?.Report(new BatchProgress { Done = done, Total = total, CurrentEmployee = check.EmployeeName });

                var r = new BatchEmployeeResult { EmployeeId = check.EmployeeId, EmployeeName = check.EmployeeName };

                // 0048: a month already issued for this person is either kept (said in words) or, when
                // the user asked to redo it, its payslip is cancelled first (loan deductions given back
                // in the same step) and then made again.
                string issuedProblem = null;
                if (check.Severity != BatchCheckSeverity.Blocking && check.AlreadyIssued && regenerateIssued)
                {
                    if (CancelPayslip == null)
                    {
                        issuedProblem = AlreadyIssuedReason;
                    }
                    else
                    {
                        Result cancelled = CancelPayslip(check.IssuedPayslipId, "Refait par « Traiter tout le mois »");
                        if (cancelled.IsFailure) { issuedProblem = cancelled.Error; r.Code = cancelled.ErrorCode ?? string.Empty; }
                    }
                }

                if (check.Severity == BatchCheckSeverity.Blocking)
                {
                    // Never silently produce a wrong payslip — skip and report.
                    r.Outcome = BatchOutcome.Skipped;
                    r.Message = check.Reason;
                    r.Code = "Batch_Blocked";
                }
                else if (check.AlreadyIssued && !regenerateIssued)
                {
                    // Kept as issued, said in words - never a red « failed » with no sentence.
                    r.Outcome = BatchOutcome.Skipped;
                    r.PayslipId = check.IssuedPayslipId;
                    r.Net = NetOf(check.IssuedPayslipId);
                    r.Message = AlreadyIssuedReason;
                    r.Code = AlreadyIssuedCode;
                }
                else if (issuedProblem != null)
                {
                    r.Outcome = BatchOutcome.Failed;
                    r.Message = issuedProblem;
                    if (string.IsNullOrEmpty(r.Code)) r.Code = AlreadyIssuedCode;
                }
                else
                {
                    PayrollGenerationRequest request = BuildRequest(companyId, check.EmployeeId, year, month, attendanceCache);
                    Result<long> generated = _payroll.Generate(request);

                    if (generated.IsSuccess)
                    {
                        r.Outcome = BatchOutcome.Succeeded;
                        r.PayslipId = generated.Value;
                        r.Net = NetOf(generated.Value);
                        r.Message = check.Severity == BatchCheckSeverity.Warning ? check.Reason : string.Empty;
                        if (request.Notices.Count > 0)
                        {
                            string notes = string.Join("  |  ", request.Notices.Select(n => n.Both));
                            r.Message = string.IsNullOrEmpty(r.Message) ? notes : r.Message + "  |  " + notes;
                        }

                        // Record the loan recovery exactly as the single-employee Save does: credit the
                        // loan the ENGINE-ROUNDED amount actually withheld on the archived fiche, not the
                        // theoretical instalment (keeps batch == single; only READS the computed amount).
                        if (_isModuleEnabled(ModuleKeys.Loans))
                        {
                            Payslip archived = _archive.GetPayslip(generated.Value);
                            List<PayrollDetail> recovery = archived == null ? new List<PayrollDetail>() : archived.Details
                                .Where(d => d.ElementType == ElementType.Deduction && LoanLines.IsRecovery(d.LabelFr)).ToList();
                            decimal advance = recovery.Where(d => LoanLines.IsAdvance(d.LabelFr)).Sum(d => d.Amount);
                            decimal loan = recovery.Sum(d => d.Amount) - advance;
                            _loans.RecordPayrollDeductionsByKind(check.EmployeeId, year, month, loan, advance, generated.Value);
                        }
                    }
                    else
                    {
                        r.Outcome = BatchOutcome.Failed;
                        r.Message = generated.Error;
                        r.Code = generated.ErrorCode ?? string.Empty;
                    }
                }

                results.Add(r);
                done++;
            }

            progress?.Report(new BatchProgress { Done = done, Total = total, CurrentEmployee = string.Empty });

            return new BatchPayrollResult
            {
                CompanyId = companyId,
                Year = year,
                Month = month,
                RunId = RunIdFor(companyId, year, month),
                Results = results
            };
        }

        // ------------------------------------------------------- request assembly

        public PayrollGenerationRequest BuildRequest(long companyId, long employeeId, int year, int month,
            IReadOnlyDictionary<long, AttendanceSummary> attendanceCache = null)
        {
            Employee employee = _employees.Get(employeeId);
            if (employee == null)
            {
                return null;
            }

            var elements = new List<PayrollElementEntry>();
            var notices = new List<PayrollNotice>();
            decimal recoveryDays = 0m;

            // Days first: the standing primes that follow the days need them.
            ResolveDays(companyId, employeeId, year, month, attendanceCache,
                out decimal workedDays, out decimal workableDays, out decimal workedHours, out ProrationResult proration);

            if (_standingPay != null)
            {
                // Standing primes + paid hours — the SAME resolution the worksheet loads (PayrollViewModel).
                StandingPayResolution standing = _standingPay.Resolve(companyId, employee, year, month,
                    proration, _isModuleEnabled(ModuleKeys.Attendance));
                foreach (StandingPayLine line in standing.Lines) elements.Add(line.Entry);
                notices.AddRange(standing.Notices);
                recoveryDays = standing.RecoveryDaysEarned;
            }
            else
            {
                // Historical path (no standing-pay service wired): fixed amounts only.
                foreach (EmployeeElement assignment in _employees.GetElements(employeeId))
                {
                    if (!assignment.IsActive)
                    {
                        continue;
                    }

                    PayrollElement el = _elements.Get(assignment.ElementId);
                    if (el == null || el.IsDeleted || !el.IsEnabled)
                    {
                        continue;
                    }

                    bool isGain = el.ElementType == ElementType.Gain;
                    elements.Add(new PayrollElementEntry
                    {
                        ElementId = el.Id,
                        LineAmount = assignment.Amount ?? el.DefaultAmount ?? 0m,
                        IsManual = false,
                        ManualLabel = el.NameFr,
                        ManualType = isGain ? ElementType.Gain : ElementType.Deduction
                    });
                }
            }

            // Automatic loan deduction — mirrors PayrollViewModel.LoadWorksheet. ONE line per loan or
            // advance (0048), oldest first, so a worker with two advances reads two lines; the payslip's
            // « Prêts et avances » box gives each one its instalment number and balance.
            if (_isModuleEnabled(ModuleKeys.Loans))
            {
                foreach (LoanDue due in _loans.GetMonthlyDue(employeeId, year, month))
                {
                    if (due.Due <= 0m) continue;
                    bool advance = due.Type == LoanType.Advance;
                    elements.Add(new PayrollElementEntry
                    {
                        ElementId = 0,
                        LineAmount = due.Due,
                        IsManual = true,
                        ManualLabel = advance ? LoanLines.AdvanceLabel : LoanLines.LoanLabel,
                        ManualLabelAr = advance ? "استرجاع تسبيق على الأجر" : null,
                        ManualType = ElementType.Deduction
                    });
                }
            }

            var request = new PayrollGenerationRequest
            {
                CompanyId = companyId,
                EmployeeId = employeeId,
                Year = year,
                Month = month,
                WorkedDays = workedDays,
                WorkableDays = workableDays,
                UnpaidAbsenceDays = proration?.DeductibleDays ?? 0m,
                WorkedHours = workedHours,
                BaseSalaryOverride = employee.BaseSalary,
                Elements = elements,
                RecoveryDaysEarned = recoveryDays
            };
            foreach (PayrollNotice n in notices) request.Notices.Add(n);
            return request;
        }

        /// <summary>
        /// The month's worked / workable days and hours — mirrors PayrollViewModel.BuildRequest. With
        /// attendance: the company's basis, absences and (new) the hire / exit dates. Without attendance:
        /// the full month as before, EXCEPT a hire or exit inside the month, which is paid its real days.
        /// </summary>
        private void ResolveDays(long companyId, long employeeId, int year, int month,
            IReadOnlyDictionary<long, AttendanceSummary> attendanceCache,
            out decimal workedDays, out decimal workableDays, out decimal workedHours, out ProrationResult proration)
        {
            decimal monthDays = WindowOf(companyId, year, month).FullDays;
            workedDays = monthDays;
            workableDays = monthDays;
            workedHours = 0m;
            proration = null;

            if (_isModuleEnabled(ModuleKeys.Attendance))
            {
                // One company-wide summary (passed in by Run) instead of a per-employee query — same
                // Summarise logic, identical figures, no N+1. Falls back to the single query when no
                // cache is supplied (the single-employee callers / tests).
                AttendanceSummary summary = null;
                if (attendanceCache == null) summary = _attendance.GetMonthlySummary(employeeId, year, month);
                else attendanceCache.TryGetValue(employeeId, out summary);

                if (summary != null && summary.RecordedDays > 0) workedHours = summary.WorkedHours;

                if (_workCalendar != null)
                {
                    // The company's proration basis drives worked/workable days. Default basis
                    // (MonthDays) reproduces the historical computation exactly for a full month.
                    proration = _workCalendar.ResolveForPayroll(companyId, employeeId, year, month, summary, true);
                    workedDays = proration.WorkedDays;
                    workableDays = proration.WorkableDays;
                }
                else if (summary != null && summary.RecordedDays > 0)
                {
                    workedDays = Math.Max(0m, monthDays - summary.AbsentDays); // historical fallback (no calendar wired)
                }
            }
            else if (_workCalendar != null)
            {
                ProrationResult p = _workCalendar.ResolveForPayroll(companyId, employeeId, year, month, null, false);
                if (p.IsPartialMonth)
                {
                    proration = p;
                    workedDays = p.WorkedDays;
                    workableDays = p.WorkableDays;
                }
            }

            if (proration == null)
            {
                proration = new ProrationResult { WorkedDays = workedDays, WorkableDays = workableDays, Divisor = workableDays };
            }
        }

        public IReadOnlyList<PayrollReviewRow> BuildReview(long companyId, int year, int month)
        {
            BatchPayrollPlan plan = Plan(companyId, year, month);
            IReadOnlyDictionary<long, AttendanceSummary> cache = _isModuleEnabled(ModuleKeys.Attendance)
                ? _attendance.GetCompanyMonthlySummary(companyId, year, month)
                    .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.First())
                : null;

            var rows = new List<PayrollReviewRow>();
            foreach (BatchEmployeeCheck check in plan.Employees)
            {
                AttendanceSummary summary = null;
                cache?.TryGetValue(check.EmployeeId, out summary);
                rows.Add(BuildReviewRow(companyId, check.EmployeeId, year, month, summary));
            }
            return rows;
        }

        public PayrollReviewRow BuildReviewRow(long companyId, long employeeId, int year, int month, AttendanceSummary summary = null)
        {
            Employee e = _employees.Get(employeeId);
            bool attEnabled = _isModuleEnabled(ModuleKeys.Attendance);
            if (attEnabled && summary == null) summary = _attendance.GetMonthlySummary(employeeId, year, month);
            int monthDays = WindowOf(companyId, year, month).FullDays;

            OptiPaie.Core.Enums.ProrationBasis basis;
            decimal divisor, worked, deductDays, extra = 0m;
            if (_workCalendar != null)
            {
                ProrationResult pr = _workCalendar.ResolveForPayroll(companyId, employeeId, year, month, summary, attEnabled);
                basis = pr.Basis; divisor = pr.WorkableDays; worked = pr.WorkedDays; deductDays = pr.DeductibleDays; extra = pr.ExtraDays;
            }
            else
            {
                basis = OptiPaie.Core.Enums.ProrationBasis.MonthDays;
                divisor = monthDays;
                bool has0 = attEnabled && summary != null && summary.RecordedDays > 0m;
                deductDays = has0 ? summary.DeductibleAbsenceDays : 0m;
                worked = Math.Max(0m, divisor - deductDays);
            }

            decimal baseSalary = e?.BaseSalary ?? 0m;
            decimal deduction = divisor > 0m ? Math.Round(baseSalary * deductDays / divisor, 2, MidpointRounding.AwayFromZero) : 0m;
            // 1.52.0: never « sans pointage » - an untouched working day is a day present.
            bool noAtt = false;
            bool recorded = attEnabled && summary != null && summary.RecordedDays > 0m;

            return new PayrollReviewRow
            {
                EmployeeId = employeeId,
                Employee = e == null ? "#" + employeeId : (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                DaysDue = divisor + extra,
                Worked = worked + extra,
                Absent = summary?.AbsentDays ?? 0m,
                Leave = (summary?.LeaveDays ?? 0m) + (summary?.JustifiedAbsenceDays ?? 0m),
                Half = summary?.HalfDays ?? 0m,
                Deduction = deduction,
                Basis = basis,
                Divisor = divisor,
                NoAttendance = noAtt,
                HoursOnly = recorded && summary.HoursOnlyDays >= summary.RecordedDays
            };
        }

        // ------------------------------------------------------------------ helpers

        private bool IsPeriodArchived(long companyId, int year, int month)
        {
            PayrollRun run = _archive.SearchRuns(companyId, year, month).FirstOrDefault();
            return run != null && run.RunStatus == RunStatus.Archived;
        }

        private long RunIdFor(long companyId, int year, int month)
        {
            PayrollRun run = _archive.SearchRuns(companyId, year, month).FirstOrDefault();
            return run != null ? run.Id : 0L;
        }

        private decimal NetOf(long payslipId)
        {
            Payslip p = _archive.GetPayslip(payslipId);
            return p != null ? p.NetSalaire : 0m;
        }

        private static string Name(Employee e) => (e.LastNameFr + " " + e.FirstNameFr).Trim();

        /// <summary>True if the employee was employed at any point during [start, end]: hired on or
        /// before the month end, and either still employed (no exit date, and active) or their exit
        /// date falls on or after the month start (so their final month is still paid).</summary>
        private static bool EmployedInPeriod(Employee e, DateTime start, DateTime end)
        {
            if (e.HireDate.Date > end) return false;                       // not yet hired this month
            if (e.ExitDate.HasValue) return e.ExitDate.Value.Date >= start; // paid up to and incl. exit month
            return e.IsActive;                                             // no exit → only if active
        }

        /// <summary>True if the employee had a real (non-draft) contract in force at any point during
        /// [start, end] — including a contract terminated within the month (its end date on/after the
        /// month start). Drives the batch's "a contract covers this month" gate by dates, not by the
        /// contract's current stored status.</summary>
        private static bool HadContractInPeriod(IEnumerable<OptiPaie.Core.Dtos.ContractSummary> contracts, DateTime start, DateTime end)
        {
            return contracts.Any(c =>
                c.Status != ContractStatus.Draft &&
                c.StartDate.Date <= end &&
                (!c.EndDate.HasValue || c.EndDate.Value.Date >= start));
        }
    }
}
