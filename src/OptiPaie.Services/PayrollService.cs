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

        public PayrollResult Preview(PayrollGenerationRequest request)
        {
            BuildOutcome outcome = BuildContext(request);
            if (outcome.Failure != null) return outcome.Failure;
            PayrollResult result = _engine.Calculate(outcome.Context);
            if (!result.IsSuccess && TryCapRecoveries(request, result, out _, out PayrollResult capped, addNotice: false))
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

            PayrollResult result = _engine.Calculate(outcome.Context);
            bool netCapped = false;
            if (!result.IsSuccess && TryCapRecoveries(request, result, out BuildOutcome cappedOutcome, out PayrollResult cappedResult, addNotice: true))
            {
                // Never a negative net: the loan/advance recovery was reduced to what the net could
                // take; the rest is recorded as postponed and carried to the next month (0048).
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
                    "Paie suspecte, émission bloquée :" + Environment.NewLine + report.SummaryFr,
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

            PayrollResult result = _engine.Calculate(outcome.Context);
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

                if (period > PayrollPeriod.FromDate(DateTime.Today))
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.PeriodFuture, "Impossible de générer une paie pour une période future.");
                }

                if (!IsActiveInPeriod(employee, period))
                {
                    return BuildOutcome.Fail(PayrollErrorCodes.EmployeeNotActive, "L'employé n'était pas en activité durant cette période.");
                }

                LegalSnapshot snapshot = _configurationService.GetLegalSnapshot();
                ResolveWorkedDays(request, employee, period, out decimal workedDays, out decimal workableDays);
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
                    Legal = snapshot,
                    Elements = elements,
                    // The IRG/CNAS setting decides only the NEXT calculation (read fail-safe: anything
                    // but an explicit OFF is ON). A saved payslip keeps the flag it was computed with.
                    ApplyLegalDeductions = _configurationService.GetLegalDeductionsEnabled()
                };

                return BuildOutcome.Ok(context, snapshot);
            }
        }

        private static bool IsActiveInPeriod(Employee employee, PayrollPeriod period)
        {
            DateTime periodStart = period.FirstDay;
            DateTime periodEnd = period.LastDay;

            bool hiredBeforeEnd = employee.HireDate.Date <= periodEnd;
            bool notLeftBeforeStart = !employee.ExitDate.HasValue || employee.ExitDate.Value.Date >= periodStart;

            return hiredBeforeEnd && notLeftBeforeStart;
        }

        private static void ResolveWorkedDays(
            PayrollGenerationRequest request,
            Employee employee,
            PayrollPeriod period,
            out decimal workedDays,
            out decimal workableDays)
        {
            if (request.WorkableDays > 0m)
            {
                workableDays = request.WorkableDays;
                workedDays = request.WorkedDays;
                return;
            }

            workableDays = period.DaysInMonth;

            DateTime periodStart = period.FirstDay;
            DateTime periodEnd = period.LastDay;
            DateTime start = employee.HireDate.Date > periodStart ? employee.HireDate.Date : periodStart;
            DateTime end = employee.ExitDate.HasValue && employee.ExitDate.Value.Date < periodEnd
                ? employee.ExitDate.Value.Date
                : periodEnd;

            int days = (end - start).Days + 1;
            if (days < 0)
            {
                days = 0;
            }
            else if (days > period.DaysInMonth)
            {
                days = period.DaysInMonth;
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
                        bool alreadyHasPayslip = uow.Payslips.GetByRun(run.Id)
                            .Any(p => p.EmployeeId == request.EmployeeId);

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
                            LoanRecorder.RecordForPayslip(uow, request.EmployeeId, request.Year, request.Month, payslip.Id,
                                recoveryWithheld - advanceWithheld, advanceWithheld, netCapped);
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
        /// When the engine refuses a payslip because the net would be negative AND the payslip carries
        /// loan/advance recovery lines, the recovery is reduced to what the net can take (advances
        /// first, then loans), the payslip is calculated again, and the rest stays owed. The engine is
        /// not touched: it simply calculates the payslip with smaller recovery lines. Those lines are
        /// net deductions only (they enter neither the CNAS nor the IRG base), so nothing else on the
        /// payslip changes. Returns false (keeping the engine's refusal) when the net is negative even
        /// with no recovery at all.
        /// </summary>
        private bool TryCapRecoveries(PayrollGenerationRequest request, PayrollResult failed, out BuildOutcome cappedOutcome, out PayrollResult cappedResult, bool addNotice)
        {
            cappedOutcome = null;
            cappedResult = null;
            if (request?.Elements == null || failed == null) return false;
            if (!failed.Errors.Any(e => e.Code == PayrollErrorCodes.NetNegative)) return false;

            List<PayrollElementEntry> recovery = request.Elements.Where(IsRecoveryEntry).ToList();
            if (recovery.Count == 0) return false;
            List<PayrollElementEntry> others = request.Elements.Where(e => !IsRecoveryEntry(e)).ToList();

            BuildOutcome withoutOutcome = BuildContext(CloneRequest(request, others));
            if (withoutOutcome.Failure != null) return false;
            PayrollResult without = _engine.Calculate(withoutOutcome.Context);
            if (!without.IsSuccess) return false;

            decimal available = Math.Max(0m, without.Totals.NetSalaire);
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
            PayrollResult capped = _engine.Calculate(capOutcome.Context);
            if (!capped.IsSuccess) return false;

            if (addNotice)
            {
                string amount = postponed.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
                request.Notices.Add(new PayrollNotice(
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
