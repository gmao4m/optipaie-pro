using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Constants;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Interfaces.Engine;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;
using OptiPaie.PayrollEngine;

namespace OptiPaie.Services
{
    /// <summary>
    /// Orchestrates payroll generation: builds the engine context from stored
    /// employee/element/configuration data, runs the pure engine and persists the
    /// run, payslip and details in a single transaction. It contains no payroll
    /// calculation — all maths live in the engine.
    /// </summary>
    public sealed class PayrollService : IPayrollService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IConfigurationService _configurationService;
        private readonly IPayrollEngine _engine;
        private readonly OptiPaie.Core.Security.IAccessContext _access;
        private readonly IPayslipSanityService _sanity;
        private readonly IAuditSink _audit;

        public PayrollService(
            IUnitOfWorkFactory unitOfWorkFactory,
            IConfigurationService configurationService,
            IPayrollEngine engine,
            OptiPaie.Core.Security.IAccessContext access = null,
            IPayslipSanityService sanity = null,
            IAuditSink audit = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _configurationService = Guard.AgainstNull(configurationService, nameof(configurationService));
            _engine = Guard.AgainstNull(engine, nameof(engine));
            _access = access;
            _sanity = sanity ?? new PayslipSanityService();
            _audit = audit ?? NullAuditSink.Instance;
        }

        /// <summary>
        /// Records each payslip's loan and advance deductions inside the payslip's OWN transaction
        /// (null = not wired: the caller records them afterwards, as before 0048).
        /// </summary>
        public IPayrollLoanRecorder LoanRecorder { get; set; }

        /// <summary>
        /// « Minimum que l'employé garde toujours » (1.49.0): the loan/advance deductions stop at the
        /// floor it gives; the rest is carried. Null = the 0048 rule only (never a negative net).
        /// </summary>
        public IRecoveryFloorProvider RecoveryFloor { get; set; }

        public PayrollResult Preview(PayrollGenerationRequest request)
        {
            BuildOutcome outcome = BuildContext(request);
            if (outcome.Failure != null) return outcome.Failure;
            PayrollResult result = Calculate(outcome.Context);
            if (TryCapRecoveries(request, result, out _, out PayrollResult capped, addNotice: false))
            {
                return capped;
            }

            return result;
        }

        public Result<long> Generate(PayrollGenerationRequest request)
        {
            return Generate(request, acknowledgeWarnings: false);
        }

        public Result<long> Generate(PayrollGenerationRequest request, bool acknowledgeWarnings)
        {
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.RunPayroll);
            BuildOutcome outcome = BuildContext(request);
            if (outcome.Failure != null)
            {
                return ToFailure(outcome.Failure);
            }

            PayrollResult result = Calculate(outcome.Context);
            bool netCapped = false;
            if (TryCapRecoveries(request, result, out BuildOutcome cappedOutcome, out PayrollResult cappedResult, addNotice: true))
            {
                // The loan/advance recovery was reduced so the worker keeps his minimum (1.49.0; and
                // never a negative net, 0048); the rest is recorded as postponed and carried.
                outcome = cappedOutcome;
                result = cappedResult;
                netCapped = true;
            }

            if (!result.IsSuccess)
            {
                return ToFailure(result);
            }

            // PART 2 — the pre-issue guard. A suspicious payslip is never issued in
            // silence: generation is blocked until the operator deliberately acknowledges,
            // and the acknowledgement is audited. The engine's numbers are untouched.
            PayslipSanityReport report = _sanity.Inspect(result, outcome.Snapshot.Snmg, IsFullTime(outcome.Context));
            if (report.HasWarnings && !acknowledgeWarnings)
            {
                return Result.Fail<long>(
                    "Paie suspecte, émission bloquée :" + Environment.NewLine + report.SummaryFr + Environment.NewLine
                        + "كشف مشكوك فيه، تم إيقاف الإصدار:" + Environment.NewLine + report.SummaryAr,
                    PayrollErrorCodes.SanityBlocked);
            }

            Result<long> persisted = Persist(request, outcome, result, netCapped);
            if (persisted.IsSuccess && report.HasWarnings && acknowledgeWarnings)
            {
                _audit.Record(
                    "Payslip", persisted.Value, AuditAction.Approved,
                    "Paie émise malgré " + report.Warnings.Count + " alerte(s) de contrôle / أُصدِرت الأجرة رغم "
                        + report.Warnings.Count + " تنبيه(ات) للمراقبة",
                    null, report.CodeList);
            }

            return persisted;
        }

        public PayslipSanityReport Inspect(PayrollGenerationRequest request)
        {
            BuildOutcome outcome = BuildContext(request);
            if (outcome.Failure != null)
            {
                return PayslipSanityReport.Clean;
            }

            PayrollResult result = Calculate(outcome.Context);
            if (!result.IsSuccess)
            {
                return PayslipSanityReport.Clean;
            }

            return _sanity.Inspect(result, outcome.Snapshot.Snmg, IsFullTime(outcome.Context));
        }

        private static bool IsFullTime(PayrollContext context)
        {
            return context.WorkableDays > 0m && context.WorkedDays >= context.WorkableDays;
        }

        // -- Context building & pre-checks ---------------------------------------

        private BuildOutcome BuildContext(PayrollGenerationRequest request)
        {
            if (request == null)
            {
                return BuildOutcome.Fail(PayrollErrorCodes.RequestMissing, "La requête de paie est absente.");
            }

            if (!TryCreatePeriod(request.Year, request.Month, out PayrollPeriod period))
            {
                return BuildOutcome.Fail(PayrollErrorCodes.PeriodInvalid, "La période de paie est invalide.");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(request.EmployeeId);
                if (employee == null || employee.IsDeleted)
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.EmployeeNotFound, "Employé introuvable.");
                }

                if (employee.CompanyId != request.CompanyId || !uow.Companies.ExistsById(request.CompanyId))
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.CompanyNotFound, "Entreprise introuvable.");
                }

                OptiPaie.Core.Payroll.PayWindow window = PayWindows.Of(uow, request.CompanyId, request.Year, request.Month);
                if (window.From > DateTime.Today)
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.PeriodFuture, "Impossible de générer une paie pour une période future.");
                }

                if (!IsActiveInPeriod(employee, window))
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.EmployeeNotActive, "L'employé n'était pas en activité durant cette période.");
                }

                LegalSnapshot snapshot = _configurationService.GetLegalSnapshot();
                ResolveWorkedDays(request, employee, window, out decimal workedDays, out decimal workableDays);
                IList<PayrollElementInput> elements = ResolveElements(request, uow);

                // The worksheet may override the base salary for this month; null keeps
                // the stored value. This is an input only — no formula/rate changes.
                decimal baseSalary = request.BaseSalaryOverride.HasValue && request.BaseSalaryOverride.Value >= 0m
                    ? request.BaseSalaryOverride.Value
                    : employee.BaseSalary;

                var context = new PayrollContext
                {
                    Period = period,
                    BaseSalary = baseSalary,
                    WorkedDays = workedDays,
                    WorkableDays = workableDays,
                    WorkedHours = request.WorkedHours,
                    // 1.52.0: the unpaid absence gets its own line (display split only; same net).
                    UnpaidAbsenceDays = request.UnpaidAbsenceDays,
                    UnpaidAbsenceAmount = request.UnpaidAbsenceAmount,
                    Legal = snapshot,
                    Elements = elements,
                    // The IRG/CNAS setting decides only the NEXT calculation (read fail-safe: anything
                    // but an explicit OFF is ON). A saved payslip keeps the flag it was computed with.
                    ApplyLegalDeductions = _configurationService.GetLegalDeductionsEnabled()
                };

                // 1.63.0: an employee « sans contrat » for this month gets no CNAS (employee and employer)
                // and no IRG - the same engine gate as the IRG/CNAS setting, nothing else changes (time,
                // absences, advances, loans, the user's own lines). An employee with no row stays « avec
                // contrat », so every existing employee is calculated exactly as before.
                if (EmployeeContractKind.IsWithoutContract(uow.Employees.GetContractKinds(employee.Id), period.Year, period.Month))
                {
                    context.WithoutContract = true;
                    context.ApplyLegalDeductions = false;
                }

                return BuildOutcome.Ok(context, snapshot);
            }
        }

        /// <summary>The engine's calculation, with the month's « sans contrat » mark carried to the result.</summary>
        private PayrollResult Calculate(PayrollContext context)
        {
            PayrollResult result = _engine.Calculate(context);
            if (result != null) result.WithoutContract = context.WithoutContract;
            return result;
        }

        private static bool IsActiveInPeriod(Employee employee, OptiPaie.Core.Payroll.PayWindow window)
        {
            DateTime periodStart = window.From;
            DateTime periodEnd = window.To;

            bool hiredBeforeEnd = employee.HireDate.Date <= periodEnd;
            bool notLeftBeforeStart = !employee.ExitDate.HasValue || employee.ExitDate.Value.Date >= periodStart;

            return hiredBeforeEnd && notLeftBeforeStart;
        }

        private static void ResolveWorkedDays(
            PayrollGenerationRequest request,
            Employee employee,
            OptiPaie.Core.Payroll.PayWindow window,
            out decimal workedDays,
            out decimal workableDays)
        {
            if (request.WorkableDays > 0m)
            {
                workableDays = request.WorkableDays;
                workedDays = request.WorkedDays;
                return;
            }

            workableDays = window.FullDays;

            DateTime periodStart = window.From;
            DateTime periodEnd = window.To;
            DateTime start = employee.HireDate.Date > periodStart ? employee.HireDate.Date : periodStart;
            DateTime end = employee.ExitDate.HasValue && employee.ExitDate.Value.Date < periodEnd
                ? employee.ExitDate.Value.Date
                : periodEnd;

            int days = (end - start).Days + 1;
            if (days < 0)
            {
                days = 0;
            }
            else if (days > window.FullDays)
            {
                days = window.FullDays;
            }

            workedDays = days;
        }

        private static IList<PayrollElementInput> ResolveElements(PayrollGenerationRequest request, IUnitOfWork uow)
        {
            IEnumerable<PayrollElementEntry> entries = request.Elements != null && request.Elements.Count > 0
                ? request.Elements
                : BuildEntriesFromAssignments(request.EmployeeId, uow);

            var inputs = new List<PayrollElementInput>();

            foreach (PayrollElementEntry entry in entries)
            {
                // Free (non-catalog) element created directly on the worksheet: a fixed
                // amount with the standard tax treatment for its nature.
                if (entry.IsManual)
                {
                    bool isGain = entry.ManualType == ElementType.Gain;
                    inputs.Add(new PayrollElementInput
                    {
                        ElementId = 0,
                        LabelFr = string.IsNullOrWhiteSpace(entry.ManualLabel) ? "Élément" : entry.ManualLabel,
                        LabelAr = !string.IsNullOrWhiteSpace(entry.ManualLabelAr) ? entry.ManualLabelAr
                            : string.IsNullOrWhiteSpace(entry.ManualLabel) ? "عنصر" : entry.ManualLabel,
                        ElementType = entry.ManualType,
                        CalculationMethod = CalculationMethod.FixedAmount,
                        Amount = entry.LineAmount ?? 0m,
                        // Shown on the payslip (e.g. 8 h x 461,56, or 24 000 x 15 %). The amount stays the fixed LineAmount.
                        Quantity = entry.Quantity,
                        UnitPrice = entry.UnitPrice,
                        Rate = entry.Rate,
                        IsCnasApplicable = isGain,
                        IsIrgApplicable = isGain,
                        CnasFactor = isGain ? 1m : 0m,
                        IrgFactor = isGain ? 1m : 0m,
                        IsIncludedInGross = isGain,
                        Periodicity = ElementPeriodicity.Monthly,
                        DisplayOrder = 0
                    });
                    continue;
                }

                PayrollElement element = uow.PayrollElements.GetById(entry.ElementId);
                if (element == null || element.IsDeleted || !element.IsEnabled)
                {
                    continue;
                }

                // Legal treatment read from the element: a partial percent overrides
                // the yes/no flag; null percent keeps the flag's 100 %/0 % behaviour.
                decimal cnasFactor = element.CnasPercent.HasValue
                    ? ClampFactor(element.CnasPercent.Value / 100m)
                    : (element.IsCnasApplicable ? 1m : 0m);
                decimal irgFactor = element.IrgPercent.HasValue
                    ? ClampFactor(element.IrgPercent.Value / 100m)
                    : (element.IsIrgApplicable ? 1m : 0m);

                var input = new PayrollElementInput
                {
                    ElementId = element.Id,
                    LabelFr = element.NameFr,
                    LabelAr = element.NameAr,
                    ElementType = element.ElementType,
                    // When the worksheet supplies the evaluated amount (Base × Taux),
                    // use it directly as a fixed amount — keeps the element's CNAS/IRG
                    // treatment while honouring exactly what the accountant sees.
                    CalculationMethod = entry.LineAmount.HasValue ? CalculationMethod.FixedAmount
                        : entry.MethodOverride ?? element.CalculationMethod,
                    // A percentage given on the employee (method override) is a percentage of the base salary.
                    CalculationBase = !entry.LineAmount.HasValue && UsesBase(entry.MethodOverride)
                        ? (element.CalculationBase ?? CalculationBase.SalaireDeBase)
                        : element.CalculationBase,
                    Amount = entry.LineAmount ?? entry.Amount ?? element.DefaultAmount,
                    Rate = entry.Rate ?? element.DefaultRate,
                    Quantity = entry.Quantity ?? element.DefaultQuantity,
                    UnitPrice = entry.UnitPrice ?? element.DefaultUnitPrice,
                    IsCnasApplicable = cnasFactor > 0m,
                    IsIrgApplicable = irgFactor > 0m,
                    CnasFactor = cnasFactor,
                    IrgFactor = irgFactor,
                    IsIncludedInGross = element.IsIncludedInGross,
                    ExemptionCeiling = element.ExemptionCeiling,
                    Periodicity = element.Periodicity,
                    DisplayOrder = element.DisplayOrder
                };

                if (entry.LineAmount.HasValue == false && element.IncludedInLissage)
                {
                    int months = entry.LissageMonths ?? PeriodicityMonths(element.Periodicity);
                    IEnumerable<decimal> referenceBases = entry.LissageReferenceBases ?? Enumerable.Empty<decimal>();
                    input.Lissage = new LissageInput(months, referenceBases);
                }

                inputs.Add(input);
            }

            return inputs;
        }

        private static IEnumerable<PayrollElementEntry> BuildEntriesFromAssignments(long employeeId, IUnitOfWork uow)
        {
            foreach (EmployeeElement assignment in uow.EmployeeElements.GetByEmployee(employeeId, activeOnly: true))
            {
                // Only assignments written before 1.46 (Mode null) are read here, exactly as before. A
                // standing prime (1.46+) is resolved by StandingPayService — with its months, its mode
                // (a percentage is stored as 15, not 0.15) and its proration — and sent explicitly by the
                // month run / worksheet. Reading it here would apply it outside its months or 100× too big.
                if (assignment.Mode.HasValue)
                {
                    continue;
                }

                yield return new PayrollElementEntry
                {
                    ElementId = assignment.ElementId,
                    Amount = assignment.Amount,
                    Rate = assignment.Rate,
                    Quantity = assignment.Quantity,
                    UnitPrice = assignment.UnitPrice
                };
            }
        }

        private static bool UsesBase(CalculationMethod? method) =>
            method == CalculationMethod.Percentage || method == CalculationMethod.BaseRate;

        private static decimal ClampFactor(decimal value)
        {
            if (value < 0m) return 0m;
            if (value > 1m) return 1m;
            return value;
        }

        private static int PeriodicityMonths(ElementPeriodicity periodicity)
        {
            switch (periodicity)
            {
                case ElementPeriodicity.Quarterly:
                    return 3;
                case ElementPeriodicity.Annual:
                    return 12;
                default:
                    return 1;
            }
        }

        // -- Persistence ----------------------------------------------------------

        private Result<long> Persist(PayrollGenerationRequest request, BuildOutcome outcome, PayrollResult result, bool netCapped)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.BeginTransaction();
                try
                {
                    PayrollRun run = uow.PayrollRuns.GetByCompanyAndPeriod(request.CompanyId, request.Year, request.Month);

                    if (run != null && run.RunStatus == RunStatus.Archived)
                    {
                        uow.Rollback();
                        return Result.Fail<long>("La paie de cette période est déjà archivée.", PayrollErrorCodes.DuplicatePayroll);
                    }

                    if (run == null)
                    {
                        run = new PayrollRun
                        {
                            CompanyId = request.CompanyId,
                            PeriodYear = request.Year,
                            PeriodMonth = request.Month,
                            RunStatus = RunStatus.Generated,
                            GeneratedAtUtc = DateTime.UtcNow,
                            EngineVersion = result.EngineVersion
                        };
                        uow.PayrollRuns.Insert(run);
                    }
                    else
                    {
                        // 1.64.0 (speed): one indexed read, not the whole month's payslips for every employee saved
                        // (with 200 employees the month run read 189 x 189 payslips - grew faster than the headcount).
                        bool alreadyHasPayslip = uow.Payslips.HasActiveInRun(run.Id, request.EmployeeId);

                        if (alreadyHasPayslip)
                        {
                            uow.Rollback();
                            return Result.Fail<long>(
                                "Une paie existe déjà pour cet employé sur cette période.",
                                PayrollErrorCodes.DuplicatePayroll);
                        }

                        run.RunStatus = RunStatus.Generated;
                        run.GeneratedAtUtc = DateTime.UtcNow;
                        run.EngineVersion = result.EngineVersion;
                        uow.PayrollRuns.Update(run);
                    }

                    Payslip payslip = PayslipFactory.BuildPayslip(
                        run.Id,
                        request.EmployeeId,
                        result,
                        outcome.Snapshot.CnasEmployeeRate,
                        outcome.Snapshot.CnasEmployerRate,
                        outcome.Context.WorkedDays,
                        outcome.Context.WorkedHours);
                    payslip.WorkableDays = outcome.Context.WorkableDays > 0m ? outcome.Context.WorkableDays : (decimal?)null;
                    // 1.67.0: the days it pays, frozen with it (nothing is written for a calendar month).
                    OptiPaie.Core.Payroll.PayWindow window = PayWindows.Of(uow, request.CompanyId, request.Year, request.Month);
                    if (!window.IsCalendarMonth) { payslip.CoversFrom = window.From; payslip.CoversTo = window.To; }
                    uow.Payslips.Insert(payslip);

                    foreach (PayrollLineResult line in result.Lines)
                    {
                        uow.PayrollDetails.Insert(PayslipFactory.BuildDetail(payslip.Id, line));
                    }

                    // The month's leave (and any recovery credit) frozen with the payslip — display rows
                    // only, never part of a figure; same transaction, so they exist iff the payslip does.
                    // A failure here must never cost the payslip itself: the lines are display data.
                    List<PayslipLeaveDay> leaveLines;
                    try { leaveLines = PayslipLeaveLines.Build(uow, request, result, outcome.Context); }
                    catch (Exception) { leaveLines = new List<PayslipLeaveDay>(); }
                    foreach (PayslipLeaveDay leave in leaveLines)
                    {
                        leave.PayslipId = payslip.Id;
                        uow.LeaveExtras.InsertPayslipLeave(leave);
                    }

                    // The loan/advance deductions are recorded in the SAME transaction as the payslip:
                    // both are saved or neither is - a crash can never leave money withheld from a
                    // worker with no trace on the loan (0048). A failure here cancels the payslip.
                    if (LoanRecorder != null)
                    {
                        decimal advanceWithheld = result.Lines
                            .Where(l => l.ElementType == ElementType.Deduction && LoanLines.IsAdvance(l.LabelFr))
                            .Sum(l => l.Amount);
                        decimal recoveryWithheld = result.Lines
                            .Where(l => l.ElementType == ElementType.Deduction && LoanLines.IsRecovery(l.LabelFr))
                            .Sum(l => l.Amount);
                        if (recoveryWithheld > 0m || netCapped)
                        {
                            decimal recorded = LoanRecorder.RecordForPayslip(uow, request.EmployeeId, request.Year, request.Month, payslip.Id,
                                recoveryWithheld - advanceWithheld, advanceWithheld, netCapped);
                            if (recorded < recoveryWithheld)
                            {
                                // 1.49.0: never withhold loan money that no loan receives (a month already
                                // repaid in cash, a loan already settled): the payslip is refused, in words.
                                uow.Rollback();
                                var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
                                return Result.Fail<long>(
                                    "Ce bulletin retient " + recoveryWithheld.ToString("N2", fr) + " DA de prêt ou d'avance, mais seulement "
                                    + recorded.ToString("N2", fr) + " DA sont dus sur les prêts pour " + request.Month.ToString("00") + "/" + request.Year
                                    + " (mois déjà remboursé à la main, ou prêt déjà soldé). Rechargez l'employé pour reprendre les lignes du mois. "
                                    + "· يقتطع هذا الكشف مبلغ قرض/تسبيق غير مستحقّ لهذا الشهر؛ أعد تحميل الموظّف.",
                                    PayrollErrorCodes.RecoveryUnmatched);
                            }
                        }
                    }

                    uow.Commit();
                    return Result.Ok(payslip.Id);
                }
                catch (Exception)
                {
                    uow.Rollback();
                    return Result.Fail<long>("Erreur lors de l'enregistrement de la paie.", PayrollErrorCodes.PersistFailed);
                }
            }
        }

        // -- The cap: never a negative net (0048) ----------------------------------

        private static bool IsRecoveryEntry(PayrollElementEntry e)
        {
            return e != null && e.IsManual && e.ManualType == ElementType.Deduction && LoanLines.IsRecovery(e.ManualLabel);
        }

        /// <summary>
        /// The loan/advance recovery stops where the worker keeps his minimum:
        ///   • 1.49.0: the company's « minimum que l'employé garde toujours » (default one third of the
        ///     net before loans), when <see cref="RecoveryFloor"/> is wired;
        ///   • 0048: in any case, never a negative net (the engine refuses one).
        /// The recovery is reduced (advances first, then loans), the payslip is calculated again, and
        /// the rest stays owed (carried). The engine is not touched: it calculates the payslip with
        /// smaller recovery lines. Those lines are net deductions only (they enter neither the CNAS nor
        /// the IRG base), so nothing else on the payslip changes. Returns false (nothing to change, or
        /// the engine's own refusal kept) when the recovery already fits or there is none.
        /// </summary>
        private bool TryCapRecoveries(PayrollGenerationRequest request, PayrollResult first, out BuildOutcome cappedOutcome, out PayrollResult cappedResult, bool addNotice)
        {
            cappedOutcome = null;
            cappedResult = null;
            if (request?.Elements == null || first == null) return false;

            List<PayrollElementEntry> recovery = request.Elements.Where(IsRecoveryEntry).ToList();
            if (recovery.Count == 0) return false;
            decimal wantedTotal = recovery.Sum(e => e.LineAmount ?? e.Amount ?? 0m);

            bool negative = !first.IsSuccess && first.Errors.Any(e => e.Code == PayrollErrorCodes.NetNegative);
            if (!first.IsSuccess && !negative) return false;          // another refusal: not ours to change
            if (first.IsSuccess && RecoveryFloor == null) return false; // 0048 rule only: a positive net is fine

            // The net BEFORE the loans: recovery lines are net-only deductions, so it is the net plus
            // what they take (exact), or - when the engine refused - a calculation without them.
            decimal netBefore;
            List<PayrollElementEntry> others = request.Elements.Where(e => !IsRecoveryEntry(e)).ToList();
            if (first.IsSuccess)
            {
                netBefore = first.Totals.NetSalaire + first.Lines
                    .Where(l => l.ElementType == ElementType.Deduction && LoanLines.IsRecovery(l.LabelFr)).Sum(l => l.Amount);
            }
            else
            {
                BuildOutcome withoutOutcome = BuildContext(CloneRequest(request, others));
                if (withoutOutcome.Failure != null) return false;
                PayrollResult without = Calculate(withoutOutcome.Context);
                if (!without.IsSuccess) return false;
                netBefore = without.Totals.NetSalaire;
            }

            decimal keep = RecoveryFloor != null ? Math.Max(0m, RecoveryFloor.MinimumKept(request.CompanyId, netBefore)) : 0m;
            decimal available = Math.Max(0m, netBefore - keep);
            if (first.IsSuccess && wantedTotal <= available) return false; // fits: the payslip stays exactly as calculated
            decimal postponed = 0m;
            var kept = new List<PayrollElementEntry>();
            foreach (PayrollElementEntry e in recovery.OrderBy(x => LoanLines.IsAdvance(x.ManualLabel) ? 0 : 1))
            {
                decimal wanted = e.LineAmount ?? e.Amount ?? 0m;
                decimal take = Math.Min(wanted, available);
                available -= take;
                postponed += wanted - take;
                if (take > 0m) kept.Add(WithAmount(e, take));
            }

            BuildOutcome capOutcome = BuildContext(CloneRequest(request, others.Concat(kept)));
            if (capOutcome.Failure != null) return false;
            PayrollResult capped = Calculate(capOutcome.Context);
            if (!capped.IsSuccess) return false;

            if (addNotice)
            {
                var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
                string amount = postponed.ToString("N2", fr);
                string keptText = keep.ToString("N2", fr);
                request.Notices.Add(keep > 0m
                    ? new PayrollNotice(
                        "Minimum garanti : l'employé garde " + keptText + " DA ; retenue prêt/avance limitée, " + amount + " DA reportés au mois suivant",
                        "الحدّ الأدنى المضمون: يحتفظ الموظّف بـ " + keptText + " دج؛ خُفِّض اقتطاع القرض/التسبيق، و" + amount + " دج مؤجّلة إلى الشهر الموالي")
                    : new PayrollNotice(
                        "Net insuffisant : retenue prêt/avance limitée, " + amount + " DA reportés au mois suivant",
                        "الصافي غير كافٍ: خُفِّض اقتطاع القرض/التسبيق، و" + amount + " دج مؤجّلة إلى الشهر الموالي"));
            }

            cappedOutcome = capOutcome;
            cappedResult = capped;
            return true;
        }

        private static PayrollGenerationRequest CloneRequest(PayrollGenerationRequest r, IEnumerable<PayrollElementEntry> elements)
        {
            return new PayrollGenerationRequest
            {
                CompanyId = r.CompanyId,
                EmployeeId = r.EmployeeId,
                Year = r.Year,
                Month = r.Month,
                WorkedDays = r.WorkedDays,
                WorkableDays = r.WorkableDays,
                UnpaidAbsenceDays = r.UnpaidAbsenceDays,
                UnpaidAbsenceAmount = r.UnpaidAbsenceAmount,
                WorkedHours = r.WorkedHours,
                BaseSalaryOverride = r.BaseSalaryOverride,
                Elements = elements.ToList(),
                RecoveryDaysEarned = r.RecoveryDaysEarned
            };
        }

        private static PayrollElementEntry WithAmount(PayrollElementEntry e, decimal amount)
        {
            return new PayrollElementEntry
            {
                ElementId = e.ElementId,
                Amount = e.LineAmount.HasValue ? e.Amount : amount,
                Rate = e.Rate,
                Quantity = e.Quantity,
                UnitPrice = e.UnitPrice,
                LissageMonths = e.LissageMonths,
                LissageReferenceBases = e.LissageReferenceBases,
                LineAmount = e.LineAmount.HasValue ? amount : e.LineAmount,
                IsManual = e.IsManual,
                ManualLabel = e.ManualLabel,
                ManualType = e.ManualType,
                ManualLabelAr = e.ManualLabelAr,
                MethodOverride = e.MethodOverride
            };
        }

        // -- Helpers --------------------------------------------------------------

        private static bool TryCreatePeriod(int year, int month, out PayrollPeriod period)
        {
            if (year >= 2000 && year <= 2100 && month >= 1 && month <= 12)
            {
                period = new PayrollPeriod(year, month);
                return true;
            }

            period = default(PayrollPeriod);
            return false;
        }

        private static Result<long> ToFailure(PayrollResult result)
        {
            PayrollMessage error = result.Errors.FirstOrDefault();
            return error != null
                ? Result.Fail<long>(error.Text, error.Code)
                : Result.Fail<long>("Échec du calcul de la paie.", PayrollErrorCodes.ContextMissing);
        }

        /// <summary>Internal carrier for the build step: either a failure or a ready context.</summary>
        private sealed class BuildOutcome
        {
            private BuildOutcome()
            {
            }

            public PayrollResult Failure { get; private set; }
            public PayrollContext Context { get; private set; }
            public LegalSnapshot Snapshot { get; private set; }

            public static BuildOutcome Ok(PayrollContext context, LegalSnapshot snapshot)
            {
                return new BuildOutcome { Context = context, Snapshot = snapshot };
            }

            public static BuildOutcome Fail(string code, string text)
            {
                var message = PayrollMessage.Error(code, text);
                return new BuildOutcome
                {
                    Failure = PayrollResult.Failed(
                        new[] { message },
                        EngineVersion.Version,
                        string.Empty,
                        EngineVersion.CalculationVersion)
                };
            }
        }
    }
}
