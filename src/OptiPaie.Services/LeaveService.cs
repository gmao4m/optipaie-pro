using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Logging;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Common.Constants;
using OptiPaie.Core.Primitives;
using WeekendConfig = OptiPaie.Core.Certificates.WeekendConfig;

namespace OptiPaie.Services
{
    /// <summary>
    /// Leave module orchestration. Owns ALL leave rules so every screen and the payroll chain agree.
    /// Every regulatory option is a company setting that DEFAULTS to the historical behaviour, so an
    /// existing database opens and computes exactly as before; a company opts in to the legal rule.
    /// Approving writes the days into Attendance (the payroll engine is never touched).
    /// </summary>
    public sealed class LeaveService : ILeaveService
    {
        private const string KeyDaysPerMonth = "Leave.DaysPerMonth";
        private const string KeyAnnualCap = "Leave.AnnualCap";
        private const string KeyExcludeRest = "Leave.ExcludeRestDays";
        private const string KeyWeekendDays = "Leave.WeekendDays";
        private const string KeyMaternityDays = "Leave.MaternityDays";
        // Per-company regulatory flags (suffixed with the company id); absent = historical default.
        private const string KeyExcludeHolidays = "Leave.ExcludeHolidays";
        private const string KeyCalendarCount = "Leave.CalendarDayCount";
        private const string KeyRefJulyJune = "Leave.ReferenceJulyToJune";
        private const string KeyAccrualExclUnpaid = "Leave.AccrualExcludesUnpaid";
        private const string KeyStrictCnas = "Leave.StrictCnasTreatment";
        private const string KeyFirstMonthRule = "Leave.FirstMonthRuleArt44";
        // 1.48 (batch three), per company.
        private const string KeyCarryOverCap = "Leave.CarryOverCap";
        private const string KeySouthExtra = "Leave.SouthExtraDays";
        private const string KeyRestWorkRecovery = "Leave.RestWorkAsRecovery";

        /// <summary>Code of the « Congé de récupération » type (migration 0035).</summary>
        internal const string RecoveryCode = "RECOVERY";

        /// <summary>Marks the attendance rows this module owns, so it only removes its own.</summary>
        private const string AttendanceMarker = "[Congé]";

        private static readonly ISet<DateTime> NoHolidays = new HashSet<DateTime>();

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public LeaveService(IUnitOfWorkFactory unitOfWorkFactory, OptiPaie.Core.Security.IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _access = access;
        }

        private void RequireLeave() =>
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageLeave);

        /// <summary>Optional audit sink (no-op unless wired by composition). Records lifecycle changes.</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        /// <summary>Optional logger — every refusal is written here (never a silent failure).</summary>
        public ILogger Logger { get; set; }

        // ---- resolved-per-operation context (settings + holidays + configurable types) ----
        private sealed class Ctx
        {
            public LeaveSettings Settings;
            public ISet<DateTime> Holidays;
            public Dictionary<long, LeaveTypeDefinition> Types;
        }

        public Result<long> Save(LeaveRequest request)
        {
            RequireLeave();
            if (request == null)
            {
                return Fail<long>("Aucune demande de congé.", "Leave_Required");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                long companyId = CompanyOf(uow, request.EmployeeId);
                Ctx ctx = BuildCtx(uow, companyId, request.StartDate, request.EndDate);

                if (request.Id > 0)
                {
                    LeaveRequest existing = uow.Leave.GetById(request.Id);
                    if (existing == null)
                    {
                        return Fail<long>("Demande introuvable.", "Leave_NotFound");
                    }

                    if (existing.Status != LeaveStatus.Pending)
                    {
                        return Fail<long>("Seule une demande en attente ou un brouillon peut être modifié.", "Leave_NotEditable");
                    }

                    request.CreatedAtUtc = existing.CreatedAtUtc;
                }

                request.Status = LeaveStatus.Pending;

                Result validation = Validate(uow, request);
                if (validation.IsFailure)
                {
                    return Fail<long>(validation.Error, validation.ErrorCode);
                }

                request.StartDate = request.StartDate.Date;
                request.EndDate = request.EndDate.Date;
                request.Days = CountFor(request, request.StartDate, request.EndDate, ctx);

                if (request.Days <= 0m)
                {
                    return Fail<long>("La période ne contient aucun jour décompté (repos/fériés uniquement).", "Leave_NoWorkingDay");
                }

                if (!request.IsDraft)
                {
                    Result balance = ValidateAnnualBalance(uow, request, ctx);
                    if (balance.IsFailure)
                    {
                        return Fail<long>(balance.Error, balance.ErrorCode);
                    }

                    Result once = ValidateOncePerCareer(uow, request, ctx);
                    if (once.IsFailure) return Fail<long>(once.Error, once.ErrorCode);
                }

                if (request.Id > 0)
                {
                    try
                    {
                        uow.Leave.Update(request);
                    }
                    catch (ConcurrencyException)
                    {
                        return Result.Fail<long>(ConcurrencyException.UserMessage, ErrorCodes.Concurrency);
                    }
                    Audit.Record("Leave", request.Id, AuditAction.Updated, "Demande de congé modifiée");
                    return Result.Ok(request.Id);
                }

                long newId = uow.Leave.Insert(request);
                Audit.Record("Leave", newId, AuditAction.Created,
                    request.IsDraft ? "Brouillon de congé créé" : "Demande de congé créée",
                    null, request.IsDraft ? "Brouillon" : "En attente");
                return Result.Ok(newId);
            }
        }

        public Result Submit(long id)
        {
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Fail("Demande introuvable.", "Leave_NotFound");
                if (request.Status != LeaveStatus.Pending) return Fail("Seul un brouillon peut être soumis.", "Leave_NotDraft");
                if (!request.IsDraft) return Result.Ok(); // already submitted — idempotent

                Ctx ctx = BuildCtx(uow, CompanyOf(uow, request.EmployeeId), request.StartDate, request.EndDate);
                request.IsDraft = false;

                Result validation = Validate(uow, request);
                if (validation.IsFailure) return Fail(validation.Error, validation.ErrorCode);

                Result balance = ValidateAnnualBalance(uow, request, ctx);
                if (balance.IsFailure) return Fail(balance.Error, balance.ErrorCode);

                Result once = ValidateOncePerCareer(uow, request, ctx);
                if (once.IsFailure) return Fail(once.Error, once.ErrorCode);

                request.UpdatedAtUtc = DateTime.UtcNow;
                uow.Leave.Update(request);
                Audit.Record("Leave", id, AuditAction.StatusChanged, "Congé soumis", "Brouillon", "En attente");
                return Result.Ok();
            }
        }

        public Result ReturnToDraft(long id, string note)
        {
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Fail("Demande introuvable.", "Leave_NotFound");
                if (request.Status != LeaveStatus.Pending || request.IsDraft)
                    return Fail("Seule une demande en attente peut être renvoyée en brouillon.", "Leave_NotPending");

                request.IsDraft = true;
                request.DecisionNote = note;
                request.UpdatedAtUtc = DateTime.UtcNow;
                uow.Leave.Update(request);
                Audit.Record("Leave", id, AuditAction.Returned, "Congé renvoyé pour correction", "En attente", "Brouillon");
                return Result.Ok();
            }
        }

        public Result Approve(long id, string note)
        {
            OptiPaie.Core.Online.SectionGuard.Check(OptiPaie.Core.Security.Permission.ManageAttendance); // it writes the days there
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Fail("Demande introuvable.", "Leave_NotFound");
                if (request.Status == LeaveStatus.Approved) return Result.Ok();
                if (request.Status != LeaveStatus.Pending || request.IsDraft)
                    return Fail(request.IsDraft ? "Ce brouillon doit d'abord être soumis." : "Seule une demande en attente peut être approuvée.", "Leave_NotPending");

                Ctx ctx = BuildCtx(uow, CompanyOf(uow, request.EmployeeId), request.StartDate, request.EndDate);

                Result approvalBalance = ValidateAnnualBalance(uow, request, ctx);
                if (approvalBalance.IsFailure) return Fail(approvalBalance.Error, approvalBalance.ErrorCode);

                Result onceApprove = ValidateOncePerCareer(uow, request, ctx);
                if (onceApprove.IsFailure) return Fail(onceApprove.Error, onceApprove.ErrorCode);

                uow.BeginTransaction();
                try
                {
                    request.Status = LeaveStatus.Approved;
                    request.DecisionNote = note;
                    request.DecidedAtUtc = DateTime.UtcNow;
                    uow.Leave.Update(request);

                    WriteAttendance(uow, request, ctx);

                    uow.Commit();
                    Audit.Record("Leave", id, AuditAction.Approved, "Congé approuvé", "En attente", "Approuvé");
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        public Result Reject(long id, string note)
        {
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Fail("Demande introuvable.", "Leave_NotFound");
                if (request.Status != LeaveStatus.Pending || request.IsDraft)
                    return Fail("Seule une demande en attente peut être refusée.", "Leave_NotPending");
                if (string.IsNullOrWhiteSpace(note))
                    return Fail("Un motif de refus est obligatoire.", "Leave_ReasonRequired");

                request.Status = LeaveStatus.Rejected;
                request.DecisionNote = note;
                request.DecidedAtUtc = DateTime.UtcNow;
                uow.Leave.Update(request);
                Audit.Record("Leave", id, AuditAction.Rejected, "Congé refusé", "En attente", "Refusé");
                return Result.Ok();
            }
        }

        public Result Cancel(long id, string note)
        {
            OptiPaie.Core.Online.SectionGuard.Check(OptiPaie.Core.Security.Permission.ManageAttendance); // it removes the days there
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Fail("Demande introuvable.", "Leave_NotFound");
                if (request.Status == LeaveStatus.Cancelled) return Result.Ok();
                if (request.Status != LeaveStatus.Approved)
                    return Fail("Seul un congé approuvé peut être annulé (utilisez Refuser ou Renvoyer pour une demande en attente).", "Leave_NotCancellable");
                if (string.IsNullOrWhiteSpace(note))
                    return Fail("Un motif d'annulation est obligatoire.", "Leave_ReasonRequired");

                uow.BeginTransaction();
                try
                {
                    request.Status = LeaveStatus.Cancelled;
                    request.DecisionNote = note;
                    request.DecidedAtUtc = DateTime.UtcNow;
                    uow.Leave.Update(request);
                    RemoveAttendance(uow, request);
                    uow.Commit();
                    Audit.Record("Leave", id, AuditAction.StatusChanged, "Congé annulé", "Approuvé", "Annulé");
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        public Result Delete(long id)
        {
            RequireLeave();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                LeaveRequest request = uow.Leave.GetById(id);
                if (request == null) return Result.Ok();

                LeaveStatus previous = request.Status;
                uow.BeginTransaction();
                try
                {
                    if (request.Status == LeaveStatus.Approved) RemoveAttendance(uow, request);
                    uow.Leave.SoftDelete(id);
                    uow.Commit();
                    Audit.Record("Leave", id, AuditAction.Deleted, "Demande de congé supprimée", previous.ToString(), "Supprimé");
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        public LeaveRequest Get(long id)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return uow.Leave.GetById(id);
        }

        public IReadOnlyList<LeaveRequest> GetByEmployee(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return uow.Leave.GetByEmployee(employeeId).ToList();
        }

        public IReadOnlyList<LeaveRequest> GetByCompanyYear(long companyId, int year)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
                return uow.Leave.GetByCompanyRange(companyId, FirstOfYear(year), LastOfYear(year)).ToList();
        }

        public LeaveBalance GetBalance(long employeeId, int year) => GetBalanceAsOf(employeeId, DefaultAsOf(year));

        public IReadOnlyList<LeaveBalance> GetCompanyBalances(long companyId, int year) => GetCompanyBalancesAsOf(companyId, DefaultAsOf(year));

        /// <summary>
        /// THE balance of one employee, at a date. Every screen, report, attestation and check reads
        /// this one calculation, so they can never show different numbers.
        /// </summary>
        public LeaveBalance GetBalanceAsOf(long employeeId, DateTime asOf)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(employeeId);
                long companyId = employee != null ? employee.CompanyId : 0L;
                int year = asOf.Year;
                Ctx ctx = BuildCtx(uow, companyId, FirstOfYear(year - 30), LastOfYear(year + 1));
                Book book = BuildBook(uow, companyId);
                List<LeaveRequest> requests = uow.Leave.GetByEmployee(employeeId).ToList();
                decimal recovery = employee != null ? uow.LeaveExtras.GetRecoveryEarned(employeeId) : 0m;

                LeaveBalance balance = ComputeBalance(employee, requests, year, asOf.Date, ctx, book, 0L, recovery);
                balance.EmployeeId = employeeId;
                if (employee != null)
                {
                    balance.EmployeeName = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
                    balance.Department = employee.Department;
                }
                return balance;
            }
        }

        public IReadOnlyList<LeaveBalance> GetCompanyBalancesAsOf(long companyId, DateTime asOf)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                int year = asOf.Year;
                Ctx ctx = BuildCtx(uow, companyId, FirstOfYear(year - 30), LastOfYear(year + 1));
                Book book = BuildBook(uow, companyId);
                var byEmployee = book.AllRequests.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());

                var result = new List<LeaveBalance>();
                foreach (Employee employee in uow.Employees.GetByCompany(companyId))
                {
                    List<LeaveRequest> forEmployee = byEmployee.TryGetValue(employee.Id, out var rows) ? rows : new List<LeaveRequest>();
                    decimal recovery = uow.LeaveExtras.GetRecoveryEarned(employee.Id);
                    LeaveBalance balance = ComputeBalance(employee, forEmployee, year, asOf.Date, ctx, book, 0L, recovery);
                    balance.EmployeeId = employee.Id;
                    balance.EmployeeName = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
                    balance.Department = employee.Department;
                    result.Add(balance);
                }

                return result;
            }
        }

        /// <summary>The month's leave of one employee, as payroll sees it (days per type, who pays,
        /// whether the salary is suspended). The payslip freezes these lines when it is saved.</summary>
        public IReadOnlyList<PayslipLeaveDay> GetMonthLeave(long employeeId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return MonthLeave(uow, employeeId, year, month);
        }

        /// <summary>Leave taken (approved) between two dates, per employee and type.</summary>
        public IReadOnlyList<LeaveTakenRow> GetLeaveTaken(long companyId, DateTime from, DateTime to)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Ctx ctx = BuildCtx(uow, companyId, from, to);
                Dictionary<long, Employee> employees = uow.Employees.GetByCompany(companyId).ToDictionary(e => e.Id);
                var rows = new Dictionary<string, LeaveTakenRow>();
                foreach (LeaveRequest r in uow.Leave.GetByCompanyRange(companyId, from.Date, to.Date))
                {
                    if (r.Status != LeaveStatus.Approved || r.IsDraft) continue;
                    decimal days = CountFor(r, Max(r.StartDate, from.Date), Min(r.EndDate, to.Date), ctx);
                    if (days <= 0m) continue;
                    employees.TryGetValue(r.EmployeeId, out Employee e);
                    LabelsOf(r, ctx, out string fr, out string ar);
                    string key = r.EmployeeId.ToString(CultureInfo.InvariantCulture) + "|" + fr + "|" + (int)EffectiveCategory(uow, r, ctx);
                    if (!rows.TryGetValue(key, out LeaveTakenRow row))
                    {
                        row = new LeaveTakenRow
                        {
                            EmployeeId = r.EmployeeId,
                            EmployeeName = e == null ? "#" + r.EmployeeId : (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                            Department = e?.Department,
                            TypeLabelFr = fr,
                            TypeLabelAr = ar,
                            Category = EffectiveCategory(uow, r, ctx)
                        };
                        rows[key] = row;
                    }
                    row.Days += days;
                }
                return rows.Values.OrderBy(x => x.Department ?? string.Empty).ThenBy(x => x.EmployeeName).ThenBy(x => x.TypeLabelFr).ToList();
            }
        }

        // ---------------------------------------------------------------- opening balances

        public IReadOnlyList<LeaveOpeningRow> GetOpeningBalances(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Dictionary<long, LeaveOpeningBalance> openings = uow.LeaveExtras.GetOpeningsByCompany(companyId)
                    .GroupBy(o => o.EmployeeId).ToDictionary(g => g.Key, g => g.Last());
                var rows = new List<LeaveOpeningRow>();
                foreach (Employee e in uow.Employees.GetByCompany(companyId, false).OrderBy(x => x.LastNameFr).ThenBy(x => x.FirstNameFr))
                {
                    openings.TryGetValue(e.Id, out LeaveOpeningBalance o);
                    rows.Add(new LeaveOpeningRow
                    {
                        EmployeeId = e.Id,
                        EmployeeName = (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                        HireDate = e.HireDate,
                        AsOfDate = o != null && o.HasOpening ? o.AsOfDate : null,
                        Days = o != null && o.HasOpening ? o.Days : null,
                        SouthExtraDays = o?.SouthExtraDays
                    });
                }
                return rows;
            }
        }

        /// <summary>
        /// Saves the opening balances of many employees in ONE transaction, all as of the same date.
        /// A refused row names the employee and the reason (French and Arabic) and nothing is written.
        /// The previous row of an employee is kept (soft-deleted), never erased.
        /// </summary>
        public Result SaveOpeningBalances(long companyId, DateTime asOf, IEnumerable<LeaveOpeningInput> rows)
        {
            RequireLeave();
            if (rows == null) return Result.Ok();
            DateTime date = asOf.Date;

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Dictionary<long, LeaveOpeningBalance> existing = uow.LeaveExtras.GetOpeningsByCompany(companyId)
                    .GroupBy(o => o.EmployeeId).ToDictionary(g => g.Key, g => g.Last());
                var toWrite = new List<LeaveOpeningBalance>();

                foreach (LeaveOpeningInput row in rows)
                {
                    Employee e = uow.Employees.GetById(row.EmployeeId);
                    if (e == null || e.CompanyId != companyId) continue;
                    string who = (e.LastNameFr + " " + e.FirstNameFr).Trim();

                    if (row.Days.HasValue && (row.Days.Value < 0m || row.Days.Value > 365m))
                        return Fail(Both(who + " : le solde doit être entre 0 et 365 jours.", who + " : يجب أن يكون الرصيد بين 0 و 365 يومًا."), "Leave_OpeningInvalid");
                    if (row.SouthExtraDays.HasValue && (row.SouthExtraDays.Value < 0m || row.SouthExtraDays.Value > 60m))
                        return Fail(Both(who + " : les jours du Sud doivent être entre 0 et 60.", who + " : يجب أن تكون أيام الجنوب بين 0 و 60."), "Leave_OpeningInvalid");
                    if (row.Days.HasValue && e.HireDate.Date > date)
                        return Fail(Both(who + " : recruté après la date du solde (" + date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ").",
                            who + " : تاريخ التوظيف بعد تاريخ الرصيد."), "Leave_OpeningBeforeHire");

                    existing.TryGetValue(e.Id, out LeaveOpeningBalance old);
                    bool same = old != null
                        && old.Days == row.Days && old.SouthExtraDays == row.SouthExtraDays
                        && (!row.Days.HasValue || (old.AsOfDate.HasValue && old.AsOfDate.Value.Date == date));
                    bool nothing = old == null && !row.Days.HasValue && !row.SouthExtraDays.HasValue;
                    if (same || nothing) continue;

                    toWrite.Add(new LeaveOpeningBalance
                    {
                        EmployeeId = e.Id,
                        AsOfDate = row.Days.HasValue ? date : (DateTime?)null,
                        Days = row.Days,
                        SouthExtraDays = row.SouthExtraDays
                    });
                }

                if (toWrite.Count == 0) return Result.Ok();

                uow.BeginTransaction();
                try
                {
                    foreach (LeaveOpeningBalance o in toWrite) uow.LeaveExtras.UpsertOpening(o);
                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                Audit.Record("Leave", companyId, AuditAction.Updated,
                    "Soldes de congé d'ouverture enregistrés (" + toWrite.Count.ToString(CultureInfo.InvariantCulture) + ") au "
                    + date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
                return Result.Ok();
            }
        }

        public decimal CountDays(DateTime start, DateTime end)
        {
            // Company-agnostic quick count (week-end per global settings, no holidays). Preview() is the
            // employee-accurate one (it applies holidays and the company's options).
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                var ctx = new Ctx { Settings = ReadSettings(uow, 0), Holidays = NoHolidays, Types = new Dictionary<long, LeaveTypeDefinition>() };
                return Count(start, end, ctx);
            }
        }

        public LeavePreview Preview(LeaveRequest request)
        {
            var preview = new LeavePreview();
            if (request == null) { preview.Reason = "Aucune demande."; preview.ReasonCode = "Leave_Required"; return preview; }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                long companyId = CompanyOf(uow, request.EmployeeId);
                Ctx ctx = BuildCtx(uow, companyId, request.StartDate, request.EndDate);

                preview.Category = EffectiveCategory(uow, request, ctx);
                preview.DecrementsBalance = ResolveDecrements(request, ctx);
                preview.Days = CountFor(request, request.StartDate.Date, request.EndDate.Date, ctx);

                LeaveBalance before = GetBalanceInternal(uow, request.EmployeeId, request.StartDate.Year, ctx, request.Id);
                preview.AvailableBefore = before.Available;
                preview.AvailableAfter = preview.DecrementsBalance ? before.Available - preview.Days : before.Available;

                // Blocking checks, most specific first, each with its precise reason.
                Result validation = Validate(uow, request);
                if (validation.IsFailure) { preview.Ok = false; preview.Reason = validation.Error; preview.ReasonCode = validation.ErrorCode; return preview; }
                if (preview.Days <= 0m) { preview.Ok = false; preview.Reason = "La période ne contient aucun jour décompté."; preview.ReasonCode = "Leave_NoWorkingDay"; return preview; }
                Result balance = ValidateAnnualBalance(uow, request, ctx);
                if (balance.IsFailure) { preview.Ok = false; preview.Reason = balance.Error; preview.ReasonCode = balance.ErrorCode; return preview; }

                preview.Ok = true;
                return preview;
            }
        }

        public IReadOnlyList<AccrualMonth> GetAccrualDetail(long employeeId, int year)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(employeeId);
                long companyId = employee != null ? employee.CompanyId : 0L;
                Ctx ctx = BuildCtx(uow, companyId, FirstOfYear(year), LastOfYear(year));
                List<LeaveRequest> requests = uow.Leave.GetByEmployeeRange(employeeId, FirstOfYear(year), LastOfYear(year)).ToList();
                return AccrualMonths(employee, year, ctx, requests);
            }
        }

        public FinalSettlement ComputeFinalSettlement(long employeeId, DateTime exitDate)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(employeeId);
                long companyId = employee != null ? employee.CompanyId : 0L;
                int year = exitDate.Year;
                Ctx ctx = BuildCtx(uow, companyId, FirstOfYear(year), LastOfYear(year));
                List<LeaveRequest> requests = uow.Leave.GetByEmployeeRange(employeeId, FirstOfYear(year), LastOfYear(year)).ToList();

                // Acquired up to the exit date (prorata), minus annual days already taken this year.
                Employee toExit = employee;
                if (toExit != null && (!toExit.ExitDate.HasValue || toExit.ExitDate.Value.Date > exitDate.Date))
                {
                    // evaluate accrual as if the contract ends on exitDate
                    toExit = CloneWithExit(employee, exitDate);
                }

                // The same balance as every screen: reliquat (or opening balance) + this year's right up
                // to the exit date (southern days included) − the days already taken this year.
                Ctx full = BuildCtx(uow, companyId, FirstOfYear(year - 30), LastOfYear(year + 1));
                Book book = BuildBook(uow, companyId);
                List<LeaveRequest> all = uow.Leave.GetByEmployee(employeeId).ToList();
                LeaveBalance b = toExit == null ? new LeaveBalance()
                    : ComputeBalance(toExit, all, year, LastOfYear(year), full, book, 0L, 0m);
                decimal acquired = b.Carried + b.Entitlement;
                decimal taken = b.Taken;

                decimal remaining = acquired - taken;
                if (remaining < 0m) remaining = 0m;

                decimal monthly = employee != null ? employee.BaseSalary : 0m;
                decimal daily = monthly / 30m; // usage courant : salaire mensuel / 30
                return new FinalSettlement
                {
                    EmployeeId = employeeId,
                    EmployeeName = employee != null ? (employee.LastNameFr + " " + employee.FirstNameFr).Trim() : string.Empty,
                    ExitDate = exitDate.Date,
                    Acquired = acquired,
                    Taken = taken,
                    RemainingDays = remaining,
                    MonthlySalary = monthly,
                    DailyRate = daily,
                    Amount = decimal.Round(remaining * daily, 2, MidpointRounding.AwayFromZero),
                    ShowSalary = OptiPaie.Core.Security.SalaryVisibility.CanSee(_access)
                };
            }
        }

        public IReadOnlyList<LeaveTypeDefinition> GetTypes(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
                return uow.LeaveTypes.GetForCompany(companyId).Where(t => t.IsActive).ToList();
        }

        public LeaveSettings GetSettings()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return ReadSettings(uow, 0);
        }

        public LeaveSettings GetSettings(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return ReadSettings(uow, companyId);
        }

        public Result SaveSettings(LeaveSettings settings) => SaveSettings(0, settings);

        public Result SaveSettings(long companyId, LeaveSettings settings)
        {
            RequireLeave();
            if (settings == null) return Fail("Paramètres manquants.", "Leave_SettingsRequired");
            if (settings.DaysPerMonth <= 0m || settings.DaysPerMonth > 10m) return Fail("Jours acquis par mois invalide.", "Leave_DaysPerMonthInvalid");
            if (settings.AnnualCap <= 0m || settings.AnnualCap > 365m) return Fail("Plafond annuel invalide.", "Leave_CapInvalid");

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                // Historical, global parameters (unchanged).
                uow.AppSettings.Upsert(KeyDaysPerMonth, settings.DaysPerMonth.ToString(CultureInfo.InvariantCulture));
                uow.AppSettings.Upsert(KeyAnnualCap, settings.AnnualCap.ToString(CultureInfo.InvariantCulture));
                uow.AppSettings.Upsert(KeyExcludeRest, settings.ExcludeRestDays ? "1" : "0");
                uow.AppSettings.Upsert(KeyMaternityDays, settings.MaternityDays.ToString(CultureInfo.InvariantCulture));

                ISet<DayOfWeek> weekendDays = settings.WeekendDays != null && settings.WeekendDays.Count > 0
                    ? settings.WeekendDays : new HashSet<DayOfWeek> { DayOfWeek.Friday, DayOfWeek.Saturday };
                uow.AppSettings.Upsert(KeyWeekendDays, new WeekendConfig(weekendDays).ToStorageString());

                // Per-company regulatory flags.
                uow.AppSettings.Upsert(Scoped(KeyExcludeHolidays, companyId), settings.ExcludeHolidays ? "1" : "0");
                uow.AppSettings.Upsert(Scoped(KeyCalendarCount, companyId), settings.CalendarDayCount ? "1" : "0");
                uow.AppSettings.Upsert(Scoped(KeyRefJulyJune, companyId), settings.ReferenceJulyToJune ? "1" : "0");
                uow.AppSettings.Upsert(Scoped(KeyAccrualExclUnpaid, companyId), settings.AccrualExcludesUnpaid ? "1" : "0");
                uow.AppSettings.Upsert(Scoped(KeyStrictCnas, companyId), settings.StrictCnasTreatment ? "1" : "0");
                uow.AppSettings.Upsert(Scoped(KeyFirstMonthRule, companyId), settings.FirstMonthRuleArt44 ? "1" : "0");

                if (companyId > 0)
                {
                    decimal cap = Math.Max(0m, Math.Min(365m, settings.CarryOverCap));
                    decimal south = Math.Max(0m, Math.Min(60m, settings.SouthExtraDays));
                    uow.AppSettings.Upsert(Scoped(KeyCarryOverCap, companyId), cap.ToString(CultureInfo.InvariantCulture));
                    uow.AppSettings.Upsert(Scoped(KeySouthExtra, companyId), south.ToString(CultureInfo.InvariantCulture));
                    uow.AppSettings.Upsert(Scoped(KeyRestWorkRecovery, companyId), settings.RestWorkAsRecovery ? "1" : "0");
                }

                return Result.Ok();
            }
        }

        // ================================================================ cross-module synchronisation

        private void WriteAttendance(IUnitOfWork uow, LeaveRequest request, Ctx ctx)
        {
            PaymentCategory category = ResolveCategory(request, ctx);
            // A day is "suspended" (Absent → payroll deducts) for unpaid leave, and — ONLY if the company
            // opted in — for CNAS-paid leave. Default: CNAS behaves like employer-paid (salary maintained).
            bool suspend = category == PaymentCategory.Unpaid
                           || (category == PaymentCategory.SocialSecurity && ctx.Settings.StrictCnasTreatment);
            AttendanceStatus status = suspend ? AttendanceStatus.Absent : AttendanceStatus.Leave;

            string note = AttendanceMarker + " " + TypeLabelOf(request, ctx);

            foreach (DateTime day in EachDayOf(request, request.StartDate, request.EndDate, ctx))
            {
                AttendanceRecord existing = uow.Attendance.GetByEmployeeAndDate(request.EmployeeId, day);
                if (existing != null)
                {
                    existing.Status = status;
                    existing.CheckIn = null;
                    existing.CheckOut = null;
                    existing.WorkedHours = 0m;
                    existing.LateMinutes = 0;
                    existing.OvertimeHours = 0m;
                    existing.Notes = note;
                    uow.Attendance.Update(existing);
                    continue;
                }

                uow.Attendance.Insert(new AttendanceRecord
                {
                    EmployeeId = request.EmployeeId,
                    WorkDate = day,
                    Status = status,
                    WorkedHours = 0m,
                    LateMinutes = 0,
                    OvertimeHours = 0m,
                    Notes = note
                });
            }
        }

        private static void RemoveAttendance(IUnitOfWork uow, LeaveRequest request)
        {
            List<AttendanceRecord> days = uow.Attendance
                .GetByEmployeeRange(request.EmployeeId, request.StartDate, request.EndDate).ToList();

            foreach (AttendanceRecord day in days)
            {
                if (day.Notes != null && day.Notes.StartsWith(AttendanceMarker, StringComparison.Ordinal))
                {
                    uow.Attendance.SoftDelete(day.Id);
                }
            }
        }

        // ================================================================ internals

        /// <summary>A type flagged OncePerCareer (e.g. le Hadj) can be taken only once — refuse a second
        /// live request of the same configurable type (best-effort within this database).</summary>
        private static Result ValidateOncePerCareer(IUnitOfWork uow, LeaveRequest request, Ctx ctx)
        {
            if (!request.LeaveTypeId.HasValue || ctx.Types == null) return Result.Ok();
            if (!ctx.Types.TryGetValue(request.LeaveTypeId.Value, out LeaveTypeDefinition def) || !def.OncePerCareer) return Result.Ok();

            foreach (LeaveRequest other in uow.Leave.GetByEmployee(request.EmployeeId))
            {
                if (other.Id == request.Id) continue;
                if (other.IsDraft) continue;
                if (other.Status == LeaveStatus.Rejected || other.Status == LeaveStatus.Cancelled) continue;
                if (other.LeaveTypeId == request.LeaveTypeId)
                    return Result.Fail("Ce type de congé ne peut être pris qu'une seule fois dans la carrière ; il l'a déjà été.", "Leave_OncePerCareer");
            }
            return Result.Ok();
        }

        private static Result Validate(IUnitOfWork uow, LeaveRequest request)
        {
            if (request.EmployeeId <= 0) return Result.Fail("Employé introuvable.", "Leave_EmployeeNotFound");

            Employee employee = uow.Employees.GetById(request.EmployeeId);
            if (employee == null) return Result.Fail("Employé introuvable.", "Leave_EmployeeNotFound");

            if (request.StartDate == default(DateTime) || request.EndDate == default(DateTime))
                return Result.Fail("Les dates de début et de fin sont obligatoires.", "Leave_DatesRequired");
            if (request.EndDate.Date < request.StartDate.Date)
                return Result.Fail("La date de fin doit suivre la date de début.", "Leave_EndBeforeStart");
            if ((request.EndDate.Date - request.StartDate.Date).TotalDays > 365)
                return Result.Fail("La période ne peut pas dépasser une année.", "Leave_RangeTooLong");

            if (employee.HireDate.Date > request.StartDate.Date)
                return Result.Fail("L'employé n'est pas encore recruté à la date de début du congé.", "Leave_EmployeeInactive");
            if (employee.ExitDate.HasValue && employee.ExitDate.Value.Date < request.StartDate.Date)
                return Result.Fail("L'employé a quitté l'entreprise avant la date de début du congé.", "Leave_EmployeeInactive");

            if (!request.IsDraft)
            {
                IEnumerable<LeaveRequest> overlapping =
                    uow.Leave.GetByEmployeeRange(request.EmployeeId, request.StartDate.Date, request.EndDate.Date);

                foreach (LeaveRequest other in overlapping)
                {
                    if (other.Id == request.Id) continue;
                    if (other.Status == LeaveStatus.Rejected || other.Status == LeaveStatus.Cancelled) continue;
                    if (other.IsDraft) continue;

                    return Result.Fail(
                        "Une autre demande couvre déjà cette période (" +
                        other.StartDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " – " +
                        other.EndDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + ").",
                        "Leave_Overlap");
                }
            }

            return Result.Ok();
        }

        private static Result ValidateAnnualBalance(IUnitOfWork uow, LeaveRequest request, Ctx ctx)
        {
            Employee employee = uow.Employees.GetById(request.EmployeeId);
            string who = employee == null ? string.Empty : (employee.LastNameFr + " " + employee.FirstNameFr).Trim() + " : ";

            if (IsRecovery(request, ctx)) return ValidateRecovery(uow, request, ctx, employee, who);
            if (!ResolveDecrements(request, ctx)) return Result.Ok();

            long companyId = employee != null ? employee.CompanyId : 0L;
            Ctx full = BuildCtx(uow, companyId, FirstOfYear(request.StartDate.Year - 30), LastOfYear(request.EndDate.Year + 1));
            Book book = BuildBook(uow, companyId);
            List<LeaveRequest> all = uow.Leave.GetByEmployee(request.EmployeeId).ToList();

            for (int year = request.StartDate.Year; year <= request.EndDate.Year; year++)
            {
                decimal requestedInYear = CountFor(request, Max(request.StartDate.Date, FirstOfYear(year)), Min(request.EndDate.Date, LastOfYear(year)), ctx);
                if (requestedInYear <= 0m) continue;

                LeaveBalance balance = ComputeBalance(employee, all, year, LastOfYear(year), full, book, request.Id, 0m);

                if (requestedInYear > balance.Available)
                {
                    string y = year.ToString(CultureInfo.InvariantCulture);
                    return Result.Fail(Both(
                        who + "Solde de congé annuel insuffisant pour " + y + " : demandé " + Fmt(requestedInYear) + " j, disponible " + Fmt(balance.Available) + " j.",
                        who + "رصيد العطلة السنوية غير كافٍ لسنة " + y + ": المطلوب " + Fmt(requestedInYear) + " يوم، المتاح " + Fmt(balance.Available) + " يوم."),
                        "Leave_InsufficientBalance");
                }
            }

            return Result.Ok();
        }

        /// <summary>
        /// A recovery day is granted only against recovery days EARNED (rest-day / holiday work the
        /// payroll compensated by rest instead of pay). Paid hours never earn a recovery day, so the
        /// same hours can never be both paid and given back as rest.
        /// </summary>
        private static Result ValidateRecovery(IUnitOfWork uow, LeaveRequest request, Ctx ctx, Employee employee, string who)
        {
            decimal requested = CountFor(request, request.StartDate.Date, request.EndDate.Date, ctx);
            decimal earned = uow.LeaveExtras.GetRecoveryEarned(request.EmployeeId);
            decimal used = RecoveryUsed(uow.Leave.GetByEmployee(request.EmployeeId), ctx, request.Id);
            decimal available = earned - used;
            if (requested <= available) return Result.Ok();

            bool recoveryMode = employee != null && ctx.Settings.RestWorkAsRecovery;
            if (!recoveryMode && earned <= 0m)
            {
                return Result.Fail(Both(
                    who + "aucun jour de récupération acquis. Dans cette société, le travail des jours de repos et fériés est payé ; "
                        + "pour le compenser par des jours de repos, choisissez « Récupération » dans Congés → Paramètres.",
                    who + "لا توجد أيام استرجاع مكتسبة. في هذه المؤسسة يُدفع العمل في أيام الراحة والعطل؛ "
                        + "لتعويضه بأيام راحة اختر « الاسترجاع » في العطل ← الإعدادات."),
                    "Leave_NoRecoveryCredit");
            }

            return Result.Fail(Both(
                who + "jours de récupération insuffisants : demandé " + Fmt(requested) + " j, acquis " + Fmt(earned) + " j, déjà accordés " + Fmt(used) + " j.",
                who + "أيام الاسترجاع غير كافية: المطلوب " + Fmt(requested) + " يوم، المكتسب " + Fmt(earned) + " يوم، الممنوح " + Fmt(used) + " يوم."),
                "Leave_NoRecoveryCredit");
        }

        private static decimal Count(DateTime start, DateTime end, Ctx ctx)
        {
            int days = 0;
            foreach (DateTime unused in EachLeaveDay(start, end, ctx)) days++;
            return days;
        }

        private static IEnumerable<DateTime> EachLeaveDay(DateTime start, DateTime end, Ctx ctx)
        {
            LeaveSettings s = ctx.Settings;
            bool excludeWeekend = s.ExcludeRestDays && !s.CalendarDayCount;

            for (DateTime day = start.Date; day <= end.Date; day = day.AddDays(1))
            {
                if (excludeWeekend && IsRestDay(day, s)) continue;
                if (s.ExcludeHolidays && ctx.Holidays != null && ctx.Holidays.Contains(day.Date)) continue;
                yield return day;
            }
        }

        private static bool IsRestDay(DateTime day, LeaveSettings settings)
        {
            ISet<DayOfWeek> weekend = settings.WeekendDays;
            if (weekend == null || weekend.Count == 0)
                return day.DayOfWeek == DayOfWeek.Friday || day.DayOfWeek == DayOfWeek.Saturday;
            return weekend.Contains(day.DayOfWeek);
        }

        // ================================================================ the balance (one calculation)

        /// <summary>Company-wide facts the balance needs: opening balances, the first year the company
        /// recorded leave in the program (reliquat is only carried from years the program knows), and
        /// every request (for company listings).</summary>
        private sealed class Book
        {
            public Dictionary<long, LeaveOpeningBalance> Openings = new Dictionary<long, LeaveOpeningBalance>();
            public int TrackingYear = int.MaxValue;
            public List<LeaveRequest> AllRequests = new List<LeaveRequest>();
        }

        private static Book BuildBook(IUnitOfWork uow, long companyId)
        {
            var book = new Book();
            if (companyId <= 0) return book;
            foreach (LeaveOpeningBalance o in uow.LeaveExtras.GetOpeningsByCompany(companyId)) book.Openings[o.EmployeeId] = o;
            book.AllRequests = uow.Leave.GetByCompanyRange(companyId, new DateTime(1990, 1, 1), new DateTime(2100, 12, 31)).ToList();

            // Years before the company started recording ANNUAL leave in the program are unknown: nothing
            // is carried from them (no phantom reliquat). The first live annual-leave request, or the
            // first opening balance, starts the book (a sick or unpaid request alone does not).
            var types = uow.LeaveTypes.GetForCompany(companyId).ToDictionary(t => t.Id);
            foreach (LeaveRequest r in book.AllRequests)
            {
                if (r.IsDraft || r.Status == LeaveStatus.Rejected || r.Status == LeaveStatus.Cancelled) continue;
                if (!OptiPaie.Core.Leave.LeaveTypeResolver.Decrements(r.LeaveTypeId, r.Type, types)) continue;
                book.TrackingYear = Math.Min(book.TrackingYear, r.StartDate.Year);
            }
            foreach (LeaveOpeningBalance o in book.Openings.Values)
            {
                if (o.HasOpening) book.TrackingYear = Math.Min(book.TrackingYear, o.AsOfDate.Value.AddDays(1).Year);
            }
            return book;
        }

        /// <summary>
        /// The leave position of one employee for <paramref name="year"/>, given at <paramref name="asOf"/>:
        ///   Carried   = reliquat of the previous years (each year end capped by the company's carry-over
        ///               limit), or the opening balance typed for this year;
        ///   Entitlement = this year's right (2,5 days per month + the southern days), months after the
        ///               opening date only;
        ///   Available = Carried + Entitlement − taken − pending (what a request is checked against).
        /// <paramref name="excludeId"/> leaves one request out (the one being checked).
        /// </summary>
        private static LeaveBalance ComputeBalance(Employee employee, List<LeaveRequest> all, int year, DateTime asOf,
            Ctx ctx, Book book, long excludeId, decimal recoveryEarned)
        {
            var balance = new LeaveBalance { Year = year, AsOf = asOf.Date, Entitlement = 0m };
            if (employee == null) return balance;

            List<LeaveRequest> reqs = excludeId > 0 ? all.Where(r => r.Id != excludeId).ToList() : all;
            LeaveSettings s = ctx.Settings;

            book.Openings.TryGetValue(employee.Id, out LeaveOpeningBalance opening);
            decimal extra = opening?.SouthExtraDays ?? s.SouthExtraDays;
            DateTime? after = opening != null && opening.HasOpening ? opening.AsOfDate.Value.Date : (DateTime?)null;

            int anchor = after.HasValue
                ? after.Value.AddDays(1).Year
                : (book.TrackingYear == int.MaxValue ? int.MaxValue : Math.Max(employee.HireDate.Year, book.TrackingYear));

            decimal carried = 0m;
            if (year >= anchor)
            {
                carried = after.HasValue ? opening.Days.Value : 0m;
                for (int y = anchor; y < year; y++)
                {
                    DateTime? cut = after.HasValue && y == anchor ? after : null;
                    decimal remaining = carried + YearRight(employee, y, ctx, reqs, extra, cut, out decimal _) - YearTaken(reqs, y, ctx, cut);
                    carried = Math.Max(0m, Math.Min(s.CarryOverCap, remaining));
                }
                balance.FromOpening = after.HasValue && year == anchor;
                balance.OpeningDate = balance.FromOpening ? after : null;
            }

            DateTime? yearCut = after.HasValue && year == anchor ? after : null;
            balance.Carried = carried;
            balance.Entitlement = YearRight(employee, year, ctx, reqs, extra, yearCut, out decimal southPart);
            balance.SouthExtra = southPart;
            balance.EarnedToDate = EarnedTo(employee, year, asOf, ctx, reqs, extra, yearCut);

            DateTime yearStart = yearCut.HasValue ? yearCut.Value.AddDays(1) : FirstOfYear(year);
            foreach (LeaveRequest request in reqs)
            {
                DateTime from = Max(request.StartDate, yearStart), to = Min(request.EndDate, LastOfYear(year));
                decimal days = CountFor(request, from, to, ctx);
                if (days <= 0m) continue;

                if (request.Status == LeaveStatus.Pending)
                {
                    if (!request.IsDraft && ResolveDecrements(request, ctx)) { balance.Pending += days; balance.Booked += days; }
                    continue;
                }

                if (request.Status != LeaveStatus.Approved) continue;

                if (ResolveDecrements(request, ctx))
                {
                    balance.Taken += days;
                    decimal past = to <= asOf ? days : (from > asOf ? 0m : CountFor(request, from, asOf, ctx));
                    balance.TakenToDate += past;
                    balance.Booked += days - past;
                }
                else
                {
                    balance.OtherLeaveDays += days;
                    if (ResolveCategory(request, ctx) == PaymentCategory.Unpaid) balance.UnpaidDays += days;
                }
            }

            balance.Remaining = balance.Carried + balance.Entitlement - balance.Taken;
            balance.Available = balance.Remaining - balance.Pending;
            balance.RecoveryEarned = recoveryEarned;
            balance.RecoveryUsed = RecoveryUsed(all, ctx, excludeId);
            return balance;
        }

        /// <summary>The year's right: the months counted (company rule) × 2,5 capped, plus the southern
        /// days pro rata of the same months. With an opening date, only the months after it count.</summary>
        private static decimal YearRight(Employee employee, int year, Ctx ctx, List<LeaveRequest> reqs, decimal extra, DateTime? after, out decimal southPart)
        {
            Employee e = after.HasValue ? CloneWith(employee, after.Value.AddDays(1), employee.ExitDate) : employee;
            if (e.ExitDate.HasValue && e.ExitDate.Value.Date < e.HireDate.Date) { southPart = 0m; return 0m; }
            decimal right = Entitlement(e, year, ctx, reqs);
            southPart = 0m;
            if (extra > 0m)
            {
                decimal months = ctx.Settings.DaysPerMonth > 0m ? right / ctx.Settings.DaysPerMonth : 0m;
                if (right >= ctx.Settings.AnnualCap) months = 12m;
                southPart = decimal.Round(Math.Min(12m, months) * extra / 12m, 2, MidpointRounding.AwayFromZero);
            }
            return right + southPart;
        }

        /// <summary>Approved annual-leave days of a year (after the opening date in its year).</summary>
        private static decimal YearTaken(List<LeaveRequest> reqs, int year, Ctx ctx, DateTime? after)
        {
            DateTime yearStart = after.HasValue ? after.Value.AddDays(1) : FirstOfYear(year);
            decimal taken = 0m;
            foreach (LeaveRequest r in reqs)
            {
                if (r.Status != LeaveStatus.Approved || r.IsDraft || !ResolveDecrements(r, ctx)) continue;
                taken += CountFor(r, Max(r.StartDate, yearStart), Min(r.EndDate, LastOfYear(year)), ctx);
            }
            return taken;
        }

        /// <summary>Days earned so far in the year: the months COMPLETED by the date (the month in
        /// progress is earned at its end), under the same rule as the annual right.</summary>
        private static decimal EarnedTo(Employee employee, int year, DateTime asOf, Ctx ctx, List<LeaveRequest> reqs, decimal extra, DateTime? after)
        {
            if (asOf.Year > year) asOf = LastOfYear(year);
            if (asOf.Year < year) return 0m;
            DateTime monthEnd = new DateTime(asOf.Year, asOf.Month, DateTime.DaysInMonth(asOf.Year, asOf.Month));
            DateTime cutoff = asOf.Date == monthEnd ? monthEnd : new DateTime(asOf.Year, asOf.Month, 1).AddDays(-1);
            DateTime start = after.HasValue ? after.Value.AddDays(1) : employee.HireDate.Date;
            DateTime? exit = employee.ExitDate.HasValue && employee.ExitDate.Value.Date < cutoff ? employee.ExitDate.Value.Date : cutoff;
            if (exit.Value < start || exit.Value.Year < year) return 0m;
            Employee clone = CloneWith(employee, after.HasValue ? start : employee.HireDate, exit);
            return YearRight(clone, year, ctx, reqs, extra, null, out decimal _);
        }

        private static Employee CloneWith(Employee e, DateTime hire, DateTime? exit)
        {
            return new Employee
            {
                Id = e.Id, CompanyId = e.CompanyId, HireDate = hire, ExitDate = exit,
                BaseSalary = e.BaseSalary, LastNameFr = e.LastNameFr, FirstNameFr = e.FirstNameFr, Department = e.Department
            };
        }

        /// <summary>The year a balance is given at by default: today in the current year, else the year end.</summary>
        private static DateTime DefaultAsOf(int year) =>
            year == DateTime.Today.Year ? DateTime.Today : LastOfYear(year);

        private static bool IsRecovery(LeaveRequest r, Ctx ctx) =>
            r.LeaveTypeId.HasValue && ctx.Types != null && ctx.Types.TryGetValue(r.LeaveTypeId.Value, out LeaveTypeDefinition def)
            && string.Equals(def.Code, RecoveryCode, StringComparison.OrdinalIgnoreCase);

        /// <summary>Recovery days granted (approved) or engaged (pending, not draft).</summary>
        private static decimal RecoveryUsed(IEnumerable<LeaveRequest> requests, Ctx ctx, long excludeId)
        {
            decimal used = 0m;
            foreach (LeaveRequest r in requests)
            {
                if (r.Id == excludeId && excludeId > 0) continue;
                if (r.IsDraft || (r.Status != LeaveStatus.Approved && r.Status != LeaveStatus.Pending)) continue;
                if (!IsRecovery(r, ctx)) continue;
                used += CountFor(r, r.StartDate, r.EndDate, ctx);
            }
            return used;
        }

        // ================================================================ the month's leave, for the payslip

        /// <summary>
        /// The approved leave of one employee inside a month, grouped by type: days, who pays, and
        /// whether the salary is suspended for those days (unpaid, or CNAS when the company applies the
        /// legal rule). The payroll freezes these lines with the payslip; they never enter a figure.
        /// </summary>
        internal static List<PayslipLeaveDay> MonthLeave(IUnitOfWork uow, long employeeId, int year, int month)
        {
            var lines = new List<PayslipLeaveDay>();
            if (year < 2000 || year > 2100 || month < 1 || month > 12) return lines;
            Employee employee = uow.Employees.GetById(employeeId);
            if (employee == null) return lines;

            OptiPaie.Core.Payroll.PayWindow window = PayWindows.Of(uow, employee.CompanyId, year, month); // 1.67.0: the days the payslip covers
            DateTime mStart = window.From;
            DateTime mEnd = window.To;
            Ctx ctx = BuildCtx(uow, employee.CompanyId, mStart.AddMonths(-13), mEnd.AddMonths(13));
            var byLabel = new Dictionary<string, PayslipLeaveDay>();

            foreach (LeaveRequest r in uow.Leave.GetByEmployeeRange(employeeId, mStart, mEnd).OrderBy(x => x.StartDate))
            {
                if (r.Status != LeaveStatus.Approved || r.IsDraft) continue;
                decimal days = CountFor(r, Max(r.StartDate, mStart), Min(r.EndDate, mEnd), ctx);
                if (days <= 0m) continue;

                PaymentCategory category = EffectiveCategory(uow, r, ctx);
                bool suspended = category == PaymentCategory.Unpaid || category == PaymentCategory.SocialSecurity;
                LabelsOf(r, ctx, out string fr, out string ar);
                string key = fr + "|" + (int)category + "|" + suspended;
                if (!byLabel.TryGetValue(key, out PayslipLeaveDay line))
                {
                    line = new PayslipLeaveDay
                    {
                        Kind = PayslipLeaveDay.KindLeave,
                        LeaveTypeId = r.LeaveTypeId,
                        LabelFr = fr,
                        LabelAr = ar,
                        Category = (int)category,
                        WithheldAmount = suspended ? 0m : (decimal?)null
                    };
                    byLabel[key] = line;
                    lines.Add(line);
                }
                line.Days += days;
            }
            return lines;
        }

        /// <summary>
        /// WHO ACTUALLY PAYS this request — what every label shows. A type configured « CNAS » only means
        /// the CNAS where the salary is (or was) really withheld:
        ///   • approved: read from the days its approval wrote into attendance (Absent = withheld = CNAS,
        ///     Leave = salary kept = the employer), so an old record keeps showing what happened even if
        ///     the company changes its option later;
        ///   • otherwise: the company's rule in force (CNAS rule on = CNAS, off = the employer).
        /// </summary>
        private static PaymentCategory EffectiveCategory(IUnitOfWork uow, LeaveRequest r, Ctx ctx)
        {
            PaymentCategory configured = ResolveCategory(r, ctx);
            if (configured != PaymentCategory.SocialSecurity) return configured;

            if (r.Status == LeaveStatus.Approved && !r.IsDraft)
            {
                bool withheld = false, kept = false;
                foreach (AttendanceRecord a in uow.Attendance.GetByEmployeeRange(r.EmployeeId, r.StartDate.Date, r.EndDate.Date))
                {
                    if (a.Notes == null || !a.Notes.StartsWith(AttendanceMarker, StringComparison.Ordinal)) continue;
                    if (a.Status == AttendanceStatus.Absent) withheld = true;
                    else if (a.Status == AttendanceStatus.Leave) kept = true;
                }
                if (withheld) return PaymentCategory.SocialSecurity;
                if (kept) return PaymentCategory.EmployerPaid;
            }

            return ctx.Settings.StrictCnasTreatment ? PaymentCategory.SocialSecurity : PaymentCategory.EmployerPaid;
        }

        /// <summary>Who actually pays each request of a company's year (the list badges and the decision PDF).</summary>
        public IReadOnlyDictionary<long, PaymentCategory> GetEffectivePayers(long companyId, int year)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Ctx ctx = BuildCtx(uow, companyId, FirstOfYear(year), LastOfYear(year));
                var map = new Dictionary<long, PaymentCategory>();
                foreach (LeaveRequest r in uow.Leave.GetByCompanyRange(companyId, FirstOfYear(year), LastOfYear(year)))
                    map[r.Id] = EffectiveCategory(uow, r, ctx);
                return map;
            }
        }

        private static void LabelsOf(LeaveRequest r, Ctx ctx, out string fr, out string ar)
        {
            if (r.LeaveTypeId.HasValue && ctx.Types != null && ctx.Types.TryGetValue(r.LeaveTypeId.Value, out var def))
            {
                fr = string.IsNullOrWhiteSpace(def.LabelFr) ? (def.LabelAr ?? TypeLabel(r.Type)) : def.LabelFr;
                ar = string.IsNullOrWhiteSpace(def.LabelAr) ? TypeLabelAr(r.Type) : def.LabelAr;
                return;
            }
            fr = TypeLabel(r.Type);
            ar = TypeLabelAr(r.Type);
        }

        internal static string TypeLabelAr(LeaveType type)
        {
            switch (type)
            {
                case LeaveType.Annual: return "عطلة سنوية";
                case LeaveType.Sick: return "عطلة مرضية";
                case LeaveType.Unpaid: return "عطلة بدون أجر";
                case LeaveType.Maternity: return "عطلة أمومة";
                case LeaveType.Special: return "عطلة استثنائية";
                default: return "عطلة";
            }
        }

        // ================================================================ day counting per request

        /// <summary>Sick and maternity leave (paid by the CNAS) run in calendar days, like the medical
        /// certificate; every other type follows the company's counting rule.</summary>
        private static bool CalendarFor(LeaveRequest r, Ctx ctx) => ResolveCategory(r, ctx) == PaymentCategory.SocialSecurity;

        private static IEnumerable<DateTime> EachDayOf(LeaveRequest r, DateTime start, DateTime end, Ctx ctx)
        {
            if (!CalendarFor(r, ctx)) return EachLeaveDay(start, end, ctx);
            return EachCalendarDay(start, end);
        }

        private static IEnumerable<DateTime> EachCalendarDay(DateTime start, DateTime end)
        {
            for (DateTime day = start.Date; day <= end.Date; day = day.AddDays(1)) yield return day;
        }

        private static decimal CountFor(LeaveRequest r, DateTime start, DateTime end, Ctx ctx)
        {
            if (end.Date < start.Date) return 0m;
            int days = 0;
            foreach (DateTime unused in EachDayOf(r, start, end, ctx)) days++;
            return days;
        }

        /// <summary>A French line and its Arabic line, each whole (never one mixed run).</summary>
        private static string Both(string fr, string ar) => fr + Environment.NewLine + ar;

        /// <summary>
        /// 2,5 days per month worked, capped at 30 (loi 90-11 art. 41). When the company opts in,
        /// months dominated by unpaid leave do not accrue (art. 46). Default OFF → the historical
        /// formula, byte-identical to before.
        /// </summary>
        private static decimal Entitlement(Employee employee, int year, Ctx ctx, IEnumerable<LeaveRequest> requests)
        {
            LeaveSettings s = ctx.Settings;

            if (s.AccrualExcludesUnpaid)
            {
                decimal sum = AccrualMonths(employee, year, ctx, requests as List<LeaveRequest> ?? requests.ToList())
                    .Sum(a => a.Accrued);
                return sum > s.AnnualCap ? s.AnnualCap : sum;
            }

            // Historical formula (default): months of presence in the reference window × 2,5, capped.
            DateTime windowStart = s.ReferenceJulyToJune ? new DateTime(year - 1, 7, 1) : FirstOfYear(year);
            DateTime windowEnd = s.ReferenceJulyToJune ? new DateTime(year, 6, 30) : LastOfYear(year);

            DateTime from = Max(employee.HireDate.Date, windowStart);
            DateTime to = employee.ExitDate.HasValue ? Min(employee.ExitDate.Value.Date, windowEnd) : windowEnd;
            if (to < from) return 0m;

            // Default OFF → the historical day-of-month heuristic (byte-identical). ON → loi 90-11
            // art. 44 : the first partial month of recruitment counts only with >15 jours ouvrables.
            int months = s.FirstMonthRuleArt44
                ? MonthsWithArt44(employee.HireDate.Date, from, to, windowStart, s)
                : LegacyMonthCount(from, to);
            if (months < 0) months = 0;
            if (months > 12) months = 12;

            decimal earned = months * s.DaysPerMonth;
            return earned > s.AnnualCap ? s.AnnualCap : earned;
        }

        /// <summary>Historical month count: the month span, plus one more when the end day reaches the start day.</summary>
        private static int LegacyMonthCount(DateTime from, DateTime to)
            => ((to.Year - from.Year) * 12) + to.Month - from.Month + (to.Day >= from.Day ? 1 : 0);

        /// <summary>
        /// loi 90-11 art. 44 : « la période supérieure à quinze jours ouvrables du premier mois de
        /// recrutement équivaut à un (1) mois de travail ». The first partial month of recruitment
        /// (hired after the 1st, within the window) counts as a full month ONLY when it holds more than
        /// 15 working days (jours ouvrables = excluding the company's weekly rest days); 15 or fewer →
        /// it accrues nothing. Every other calendar month present in the window counts once.
        /// </summary>
        private static int MonthsWithArt44(DateTime hire, DateTime from, DateTime to, DateTime windowStart, LeaveSettings s)
        {
            int months = 0;
            for (DateTime m = new DateTime(from.Year, from.Month, 1); m <= to; m = m.AddMonths(1))
            {
                DateTime monthStart = Max(m, from);
                DateTime monthEnd = Min(new DateTime(m.Year, m.Month, DateTime.DaysInMonth(m.Year, m.Month)), to);

                bool isFirstRecruitMonth = m.Year == hire.Year && m.Month == hire.Month && hire.Day > 1 && hire >= windowStart;
                if (isFirstRecruitMonth)
                {
                    if (WorkingDayCount(monthStart, monthEnd, s) > 15) months++;
                }
                else
                {
                    months++;
                }
            }
            return months;
        }

        /// <summary>Working days (jours ouvrables) in [start, end] — calendar days minus the company's weekly rest days.</summary>
        private static int WorkingDayCount(DateTime start, DateTime end, LeaveSettings s)
        {
            int n = 0;
            for (DateTime d = start.Date; d <= end.Date; d = d.AddDays(1))
                if (!IsRestDay(d, s)) n++;
            return n;
        }

        /// <summary>Month-by-month accrual view (informative). Unpaid-dominated months show 0 when the option is on.</summary>
        private static IReadOnlyList<AccrualMonth> AccrualMonths(Employee employee, int year, Ctx ctx, List<LeaveRequest> requests)
        {
            var list = new List<AccrualMonth>();
            if (employee == null) return list;

            LeaveSettings s = ctx.Settings;
            for (int m = 1; m <= 12; m++)
            {
                DateTime mStart = new DateTime(year, m, 1);
                DateTime mEnd = mStart.AddMonths(1).AddDays(-1);

                bool present = employee.HireDate.Date <= mEnd && (!employee.ExitDate.HasValue || employee.ExitDate.Value.Date >= mStart);

                decimal unpaidDays = 0m;
                foreach (LeaveRequest r in requests)
                {
                    if (r.Status != LeaveStatus.Approved) continue;
                    if (ResolveCategory(r, ctx) != PaymentCategory.Unpaid) continue;
                    unpaidDays += Count(Max(r.StartDate, mStart), Min(r.EndDate, mEnd), ctx);
                }

                decimal monthWorking = Count(mStart, mEnd, ctx);
                bool unpaidDominated = s.AccrualExcludesUnpaid && monthWorking > 0m && unpaidDays >= monthWorking / 2m;
                // The same first-month rule as the balance (art. 44): a partial recruitment month with
                // 15 working days or fewer earns nothing, so this detail always adds up to the balance.
                bool firstMonthOut = s.FirstMonthRuleArt44 && present
                    && employee.HireDate.Year == year && employee.HireDate.Month == m && employee.HireDate.Day > 1
                    && WorkingDayCount(employee.HireDate.Date, mEnd, s) <= 15;
                decimal accrued = present && !unpaidDominated && !firstMonthOut ? s.DaysPerMonth : 0m;

                list.Add(new AccrualMonth { Month = m, Present = present, UnpaidDays = unpaidDays, Accrued = accrued });
            }

            return list;
        }

        // ---- policy resolution (configurable type, else legacy) ----

        private static bool ResolveDecrements(LeaveRequest r, Ctx ctx)
            => OptiPaie.Core.Leave.LeaveTypeResolver.Decrements(r.LeaveTypeId, r.Type, ctx.Types);

        private static PaymentCategory ResolveCategory(LeaveRequest r, Ctx ctx)
            => OptiPaie.Core.Leave.LeaveTypeResolver.Category(r.LeaveTypeId, r.Type, ctx.Types);

        private static string TypeLabelOf(LeaveRequest r, Ctx ctx)
        {
            if (r.LeaveTypeId.HasValue && ctx.Types != null && ctx.Types.TryGetValue(r.LeaveTypeId.Value, out var def))
                return string.IsNullOrWhiteSpace(def.LabelFr) ? def.LabelAr : def.LabelFr;
            return TypeLabel(r.Type);
        }

        // ---- context building ----

        private static Ctx BuildCtx(IUnitOfWork uow, long companyId, DateTime from, DateTime to)
        {
            LeaveSettings settings = ReadSettings(uow, companyId);
            Dictionary<long, LeaveTypeDefinition> types = uow.LeaveTypes.GetForCompany(companyId).ToDictionary(t => t.Id);
            ISet<DateTime> holidays = settings.ExcludeHolidays ? BuildHolidaySet(uow, companyId, from, to) : NoHolidays;
            return new Ctx { Settings = settings, Holidays = holidays, Types = types };
        }

        private LeaveBalance GetBalanceInternal(IUnitOfWork uow, long employeeId, int year, Ctx ctx, long excludeId = 0L)
        {
            Employee employee = uow.Employees.GetById(employeeId);
            long companyId = employee != null ? employee.CompanyId : 0L;
            Ctx full = BuildCtx(uow, companyId, FirstOfYear(year - 30), LastOfYear(year + 1));
            Book book = BuildBook(uow, companyId);
            List<LeaveRequest> requests = uow.Leave.GetByEmployee(employeeId).ToList();
            decimal recovery = employee != null ? uow.LeaveExtras.GetRecoveryEarned(employeeId) : 0m;
            LeaveBalance balance = ComputeBalance(employee, requests, year, DefaultAsOf(year), full, book, excludeId, recovery);
            balance.EmployeeId = employeeId;
            return balance;
        }

        private static ISet<DateTime> BuildHolidaySet(IUnitOfWork uow, long companyId, DateTime from, DateTime to)
        {
            var set = new HashSet<DateTime>();
            for (int y = from.Year; y <= to.Year; y++)
            {
                foreach (DateTime d in FixedCivilHolidays(y))
                    if (d.Date >= from.Date && d.Date <= to.Date) set.Add(d.Date);
            }
            foreach (Holiday h in uow.Holidays.GetForCompanyRange(companyId, from, to)) set.Add(h.HolidayDate.Date);
            return set;
        }

        /// <summary>The five fixed-date Algerian civil holidays of a year (always excluded when the option is on).</summary>
        internal static IEnumerable<DateTime> FixedCivilHolidays(int year)
        {
            yield return new DateTime(year, 1, 1);   // Nouvel An
            yield return new DateTime(year, 1, 12);  // Yennayer
            yield return new DateTime(year, 5, 1);   // Fête du travail
            yield return new DateTime(year, 7, 5);   // Indépendance
            yield return new DateTime(year, 11, 1);  // Anniversaire de la Révolution
        }

        private static LeaveSettings ReadSettings(IUnitOfWork uow, long companyId)
        {
            var settings = new LeaveSettings();

            AppSetting perMonth = uow.AppSettings.Get(KeyDaysPerMonth);
            if (perMonth != null && decimal.TryParse(perMonth.SettingValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) && d > 0m && d <= 10m)
                settings.DaysPerMonth = d;

            AppSetting cap = uow.AppSettings.Get(KeyAnnualCap);
            if (cap != null && decimal.TryParse(cap.SettingValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal c) && c > 0m && c <= 365m)
                settings.AnnualCap = c;

            AppSetting exclude = uow.AppSettings.Get(KeyExcludeRest);
            if (exclude != null) settings.ExcludeRestDays = exclude.SettingValue != "0";

            AppSetting maternity = uow.AppSettings.Get(KeyMaternityDays);
            if (maternity != null && decimal.TryParse(maternity.SettingValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal mat) && mat > 0m && mat <= 400m)
                settings.MaternityDays = mat;

            AppSetting weekend = uow.AppSettings.Get(KeyWeekendDays);
            if (weekend != null && !string.IsNullOrWhiteSpace(weekend.SettingValue))
            {
                try { settings.WeekendDays = new HashSet<DayOfWeek>(WeekendConfig.FromStorageString(weekend.SettingValue).WeekendDays); }
                catch { /* malformed → keep default */ }
            }

            if (companyId > 0)
            {
                settings.ExcludeHolidays = Flag(uow, Scoped(KeyExcludeHolidays, companyId));
                settings.CalendarDayCount = Flag(uow, Scoped(KeyCalendarCount, companyId));
                settings.ReferenceJulyToJune = Flag(uow, Scoped(KeyRefJulyJune, companyId));
                settings.AccrualExcludesUnpaid = Flag(uow, Scoped(KeyAccrualExclUnpaid, companyId));
                settings.StrictCnasTreatment = Flag(uow, Scoped(KeyStrictCnas, companyId));
                settings.FirstMonthRuleArt44 = Flag(uow, Scoped(KeyFirstMonthRule, companyId));
                settings.CarryOverCap = Number(uow, Scoped(KeyCarryOverCap, companyId), 30m, 0m, 365m);
                settings.SouthExtraDays = Number(uow, Scoped(KeySouthExtra, companyId), 0m, 0m, 60m);
                settings.RestWorkAsRecovery = Flag(uow, Scoped(KeyRestWorkRecovery, companyId));
            }

            return settings;
        }

        private static decimal Number(IUnitOfWork uow, string key, decimal fallback, decimal min, decimal max)
        {
            AppSetting s = uow.AppSettings.Get(key);
            if (s != null && decimal.TryParse(s.SettingValue, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v) && v >= min && v <= max)
                return v;
            return fallback;
        }

        /// <summary>Whether the company compensates rest-day / holiday work by recovery days (read by the payroll).</summary>
        internal static bool RestWorkAsRecovery(IUnitOfWork uow, long companyId) =>
            companyId > 0 && Flag(uow, Scoped(KeyRestWorkRecovery, companyId));

        private static bool Flag(IUnitOfWork uow, string key)
        {
            AppSetting s = uow.AppSettings.Get(key);
            return s != null && s.SettingValue == "1";
        }

        private static string Scoped(string baseKey, long companyId) => baseKey + "." + companyId.ToString(CultureInfo.InvariantCulture);

        private static Employee CloneWithExit(Employee e, DateTime exit)
        {
            return new Employee
            {
                Id = e.Id, CompanyId = e.CompanyId, HireDate = e.HireDate, ExitDate = exit,
                BaseSalary = e.BaseSalary, LastNameFr = e.LastNameFr, FirstNameFr = e.FirstNameFr
            };
        }

        internal static string TypeLabel(LeaveType type)
        {
            switch (type)
            {
                case LeaveType.Annual: return "Congé annuel";
                case LeaveType.Sick: return "Congé maladie";
                case LeaveType.Unpaid: return "Congé sans solde";
                case LeaveType.Maternity: return "Congé maternité";
                case LeaveType.Special: return "Congé exceptionnel";
                default: return "Congé";
            }
        }

        // ---- refusal helpers: return the Result AND log it (never a silent failure) ----

        private Result Fail(string message, string code)
        {
            Logger?.Warn("Congé refusé [" + code + "] : " + message);
            return Result.Fail(message, code);
        }

        private Result<T> Fail<T>(string message, string code)
        {
            Logger?.Warn("Congé refusé [" + code + "] : " + message);
            return Result.Fail<T>(message, code);
        }

        private static string Fmt(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);
        private static long CompanyOf(IUnitOfWork uow, long employeeId)
        {
            Employee e = uow.Employees.GetById(employeeId);
            return e != null ? e.CompanyId : 0L;
        }

        private static DateTime FirstOfYear(int year) => new DateTime(year, 1, 1);
        private static DateTime LastOfYear(int year) => new DateTime(year, 12, 31);
        private static DateTime Max(DateTime a, DateTime b) => a > b ? a : b;
        private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;
    }
}
