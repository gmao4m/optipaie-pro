using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services
{
    /// <summary>
    /// Attendance module orchestration. Owns ALL attendance business rules so every
    /// screen and the payroll integration agree:
    ///   • one record per employee per day (upsert, never duplicated);
    ///   • worked hours  = check-out − check-in;
    ///   • late minutes  = arrival beyond (standard start + tolerance);
    ///   • overtime      = worked hours beyond the standard day;
    ///   • non-worked statuses (absent/leave/holiday/rest) zero the derived values.
    /// Reads employees from the SHARED repository — attendance never copies employee data.
    /// </summary>
    public sealed class AttendanceService : IAttendanceService
    {
        private const string KeyStart = "Attendance.StandardStart";
        private const string KeyHours = "Attendance.StandardHours";
        private const string KeyTolerance = "Attendance.LateToleranceMinutes";

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public AttendanceService(IUnitOfWorkFactory unitOfWorkFactory, OptiPaie.Core.Security.IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _access = access;
        }

        private void RequireAttendance() =>
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.ManageAttendance);

        public Result<long> Save(AttendanceRecord record)
        {
            Result<long> r = SaveCore(record);
            if (r.IsSuccess && record != null) NoteHandEdits(new[] { (record.EmployeeId, record.WorkDate.Date, StatusWord(record.Status) + (string.IsNullOrWhiteSpace(record.CheckIn) ? string.Empty : " " + record.CheckIn)) });
            return r;
        }

        private Result<long> SaveCore(AttendanceRecord record)
        {
            RequireAttendance();
            if (record == null)
            {
                return Result.Fail<long>("Aucune donnée de pointage.", "Attendance_Required");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AttendanceSettings settings = ReadSettings(uow);
                Result validation = Validate(uow, record);
                if (validation.IsFailure)
                {
                    return Result.Fail<long>(validation.Error, validation.ErrorCode);
                }

                Apply(record, settings);

                AttendanceRecord existing = uow.Attendance.GetByEmployeeAndDate(record.EmployeeId, record.WorkDate);
                if (existing == null)
                {
                    return Result.Ok(uow.Attendance.Insert(record));
                }

                record.Id = existing.Id;
                record.CreatedAtUtc = existing.CreatedAtUtc;
                // Attendance is a per-cell matrix: the edited record is reconstructed from the cell,
                // not loaded with a version the UI carries back. Feed the just-read version so a
                // normal single-user edit never false-conflicts. The RowVersion column exists (added
                // in 0037) and the repository enforces it, but attendance stays last-write-per-cell by
                // design (the matrix path uses Upsert). See docs/multiuser concurrency notes.
                record.RowVersion = existing.RowVersion;
                uow.Attendance.Update(record);
                return Result.Ok(record.Id);
            }
        }

        public Result SaveMany(IEnumerable<AttendanceRecord> records)
        {
            RequireAttendance();
            List<AttendanceRecord> list = (records ?? Enumerable.Empty<AttendanceRecord>()).ToList();
            if (list.Count == 0)
            {
                return Result.Ok();
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AttendanceSettings settings = ReadSettings(uow);

                foreach (AttendanceRecord record in list)
                {
                    Result validation = Validate(uow, record);
                    if (validation.IsFailure)
                    {
                        return validation;
                    }
                }

                uow.BeginTransaction();
                try
                {
                    foreach (AttendanceRecord record in list)
                    {
                        Apply(record, settings);
                        // UPSERT on the (EmployeeId, WorkDate) partial unique index — no point-SELECT per record.
                        uow.Attendance.Upsert(record);
                    }

                    uow.Commit();
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        public Result SetDayHours(long employeeId, DateTime workDate, decimal hours, decimal nightHours, bool specialDay)
        {
            Result r = SetDayHoursCore(employeeId, workDate, hours, nightHours, specialDay);
            if (r.IsSuccess) NoteHandEdits(new[] { (employeeId, workDate.Date, "heures " + hours.ToString("0.##", CultureInfo.InvariantCulture) + " h") });
            return r;
        }

        private Result SetDayHoursCore(long employeeId, DateTime workDate, decimal hours, decimal nightHours, bool specialDay)
        {
            RequireAttendance();
            if (employeeId <= 0)
            {
                return Result.Fail("Employé manquant. / الموظف غير محدد.", "Attendance_Required");
            }

            if (hours < 0m || hours > 24m || nightHours < 0m)
            {
                return Result.Fail(
                    "Nombre d'heures invalide (de 0 à 24). / عدد الساعات غير صالح (من 0 إلى 24).",
                    "Attendance_HoursInvalid");
            }

            decimal night = Math.Min(nightHours, hours);
            DateTime day = workDate.Date;

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AttendanceSettings settings = ReadSettings(uow);
                AttendanceRecord rec = uow.Attendance.GetByEmployeeAndDate(employeeId, day);

                if (rec != null && rec.Notes != null && rec.Notes.StartsWith("[Congé]", StringComparison.Ordinal))
                {
                    return Result.Fail(
                        "Ce jour est un congé approuvé : aucune heure ne peut y être saisie. / هذا اليوم عطلة معتمدة: لا يمكن تسجيل ساعات فيه.",
                        "Attendance_LeaveLinkedHours");
                }

                if (hours == 0m)
                {
                    if (rec == null) return Result.Ok();
                    bool hoursOnly = specialDay
                        ? rec.Status == AttendanceStatus.RestWorked
                        : rec.Status == AttendanceStatus.Present && string.IsNullOrWhiteSpace(rec.CheckIn);
                    if (hoursOnly)
                    {
                        uow.Attendance.SoftDelete(rec.Id);
                        return Result.Ok();
                    }

                    rec.OvertimeHours = 0m;
                    rec.NightHours = null;
                    uow.Attendance.Upsert(rec);
                    return Result.Ok();
                }

                AttendanceRecord r = rec ?? new AttendanceRecord { EmployeeId = employeeId, WorkDate = day, Status = AttendanceStatus.Present };
                if (specialDay)
                {
                    r.Status = AttendanceStatus.RestWorked;
                    r.CheckIn = null;
                    r.CheckOut = null;
                    r.LateMinutes = 0;
                    r.WorkedHours = hours;
                    r.OvertimeHours = 0m;
                    r.NightHours = null;
                }
                else
                {
                    bool worked = r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.Late
                                  || r.Status == AttendanceStatus.Mission;
                    if (!worked)
                    {
                        return Result.Fail(
                            "Heures supplémentaires impossibles : l'employé n'a pas travaillé ce jour-là. / لا يمكن تسجيل ساعات إضافية: الموظف لم يعمل في هذا اليوم.",
                            "Attendance_HoursNotWorked");
                    }

                    if (string.IsNullOrWhiteSpace(r.CheckIn))
                    {
                        r.WorkedHours = settings.StandardHours + hours;
                    }

                    r.OvertimeHours = hours;
                    r.NightHours = night > 0m ? night : (decimal?)null;
                }

                uow.Attendance.Upsert(r);
                return Result.Ok();
            }
        }

        public PaidHours GetPaidHours(long employeeId, int year, int month, ISet<DateTime> holidays)
        {
            var paid = new PaidHours();
            if (year < 2000 || year > 2100 || month < 1 || month > 12) return paid;

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayWindow window = PayWindows.OfEmployee(uow, employeeId, year, month);
                AttendanceSettings settings = ReadSettings(uow);
                foreach (AttendanceRecord r in uow.Attendance.GetByEmployeeRange(employeeId, window.From, window.To))
                {
                    if (r.IsDeleted) continue;

                    if (r.Status == AttendanceStatus.RestWorked)
                    {
                        // Marked worked on a rest day / holiday without hours = one standard day.
                        decimal h = r.WorkedHours > 0m ? r.WorkedHours : settings.StandardHours;
                        if (holidays != null && holidays.Contains(r.WorkDate.Date)) paid.HolidayHours += h;
                        else paid.RestDayHours += h;
                    }
                    else if ((r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.Late
                              || r.Status == AttendanceStatus.Mission) && r.OvertimeHours > 0m)
                    {
                        decimal n = Math.Min(Math.Max(0m, r.NightHours ?? 0m), r.OvertimeHours);
                        paid.NightOvertimeHours += n;
                        paid.OvertimeHours += r.OvertimeHours - n;
                    }
                }
            }

            return paid;
        }

        public Result SetDayStatus(long employeeId, DateTime workDate, AttendanceStatus status)
        {
            RequireAttendance();
            return SetDayStatusBulk(new[] { new AttendanceDayStatus(employeeId, workDate, status) });
        }

        public Result SetDayStatusBulk(IEnumerable<AttendanceDayStatus> entries)
        {
            var list = (entries ?? Enumerable.Empty<AttendanceDayStatus>()).ToList();
            Result r = SetDayStatusBulkCore(list);
            if (r.IsSuccess) NoteHandEdits(list.Where(e => e != null && e.EmployeeId > 0).Select(e => (e.EmployeeId, e.WorkDate.Date, StatusWord(e.Status))));
            return r;
        }

        private Result SetDayStatusBulkCore(IEnumerable<AttendanceDayStatus> entries)
        {
            RequireAttendance();
            List<AttendanceDayStatus> list = (entries ?? Enumerable.Empty<AttendanceDayStatus>())
                .Where(e => e != null && e.EmployeeId > 0)
                .ToList();
            if (list.Count == 0)
            {
                return Result.Ok();
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AttendanceSettings settings = ReadSettings(uow);
                DateTime today = DateTime.Today;

                uow.BeginTransaction();
                try
                {
                    foreach (AttendanceDayStatus entry in list)
                    {
                        DateTime day = entry.WorkDate.Date;
                        if (day > today)
                        {
                            // A matrix never records the future; silently skip such cells.
                            continue;
                        }

                        var record = new AttendanceRecord { EmployeeId = entry.EmployeeId, WorkDate = day, Status = entry.Status };
                        ApplyStatusOnly(record, settings);
                        // UPSERT on the (EmployeeId, WorkDate) partial unique index — no point-SELECT per cell.
                        uow.Attendance.Upsert(record);
                    }

                    uow.Commit();
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        public IReadOnlyList<AttendanceRecord> GetCompanyMonth(long companyId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayWindow window = PayWindows.Of(uow, companyId, year, month);
                return uow.Attendance.GetByCompanyRange(companyId, window.From, window.To).ToList();
            }
        }

        public IReadOnlyList<AttendanceRecord> GetEmployeeMonth(long employeeId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayWindow window = PayWindows.OfEmployee(uow, employeeId, year, month);
                return uow.Attendance.GetByEmployeeRange(employeeId, window.From, window.To).ToList();
            }
        }

        public Result Delete(long id)
        {
            RequireAttendance();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.Attendance.SoftDelete(id);
                return Result.Ok();
            }
        }

        /// <summary>
        /// Erases a day for one employee — the "gomme" of the matrix. Soft-deletes the record so a
        /// mispaint can be corrected (non-destructive). Idempotent when there is nothing to erase. A day
        /// synced from an approved leave is refused: it must be undone from the Leave module so the two
        /// never drift apart.
        /// </summary>
        public Result ClearDay(long employeeId, DateTime workDate)
        {
            Result r = ClearDayCore(employeeId, workDate);
            if (r.IsSuccess) NoteHandEdits(new[] { (employeeId, workDate.Date, "effacé") });
            return r;
        }

        private Result ClearDayCore(long employeeId, DateTime workDate)
        {
            RequireAttendance();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AttendanceRecord rec = uow.Attendance.GetByEmployeeAndDate(employeeId, workDate.Date);
                if (rec == null) return Result.Ok(); // nothing recorded that day — nothing to erase

                if (rec.Notes != null && rec.Notes.StartsWith("[Congé]", StringComparison.Ordinal))
                {
                    return Result.Fail(
                        "Ce jour provient d'un congé approuvé — annulez-le dans le module Congés. / هذا اليوم مرتبط بعطلة معتمدة — ألغِها من وحدة العطل.",
                        "Attendance_LeaveLinkedClear");
                }

                uow.Attendance.SoftDelete(rec.Id);
                return Result.Ok();
            }
        }

        /// <summary>
        /// Erases many days in ONE transaction (the matrix "gomme" over a column or a month-selection).
        /// Loads the involved records in a single query, protects any day synced from an approved leave
        /// (never deleted here), then soft-deletes the rest atomically — all-or-nothing. Replaces the
        /// old per-cell loop that opened a separate transaction per cell and could stop half-done.
        /// Only EmployeeId + WorkDate of each entry are used.
        /// </summary>
        public Result ClearDayBulk(IEnumerable<AttendanceDayStatus> entries)
        {
            var list = (entries ?? Enumerable.Empty<AttendanceDayStatus>()).ToList();
            Result r = ClearDayBulkCore(list);
            if (r.IsSuccess) NoteHandEdits(list.Where(e => e != null && e.EmployeeId > 0).Select(e => (e.EmployeeId, e.WorkDate.Date, "effacé")));
            return r;
        }

        private Result ClearDayBulkCore(IEnumerable<AttendanceDayStatus> entries)
        {
            RequireAttendance();
            List<AttendanceDayStatus> list = (entries ?? Enumerable.Empty<AttendanceDayStatus>())
                .Where(e => e != null && e.EmployeeId > 0).ToList();
            if (list.Count == 0) return Result.Ok();

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                List<long> empIds = list.Select(e => e.EmployeeId).Distinct().ToList();
                DateTime min = list.Min(e => e.WorkDate.Date);
                DateTime max = list.Max(e => e.WorkDate.Date);

                var wanted = new HashSet<string>(list.Select(e => Key(e.EmployeeId, e.WorkDate.Date)));
                var toDelete = new List<long>();

                foreach (AttendanceRecord rec in uow.Attendance.GetByEmployeesAndDateRange(empIds, min, max))
                {
                    if (!wanted.Contains(Key(rec.EmployeeId, rec.WorkDate.Date))) continue;
                    // A day synced from an approved leave is undone from the Leave module, never here.
                    if (rec.Notes != null && rec.Notes.StartsWith("[Congé]", StringComparison.Ordinal)) continue;
                    toDelete.Add(rec.Id);
                }

                if (toDelete.Count == 0) return Result.Ok();

                uow.BeginTransaction();
                try
                {
                    uow.Attendance.SoftDeleteMany(toDelete);
                    uow.Commit();
                    return Result.Ok();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }
        }

        private static string Key(long employeeId, DateTime day) =>
            employeeId.ToString(CultureInfo.InvariantCulture) + "|" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public AttendanceRecord Get(long employeeId, DateTime workDate)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Attendance.GetByEmployeeAndDate(employeeId, workDate);
            }
        }

        public IReadOnlyList<AttendanceRecord> GetCompanyDay(long companyId, DateTime workDate)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Attendance.GetByCompanyRange(companyId, workDate.Date, workDate.Date).ToList();
            }
        }

        public AttendanceSummary GetMonthlySummary(long employeeId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee employee = uow.Employees.GetById(employeeId);
                PayWindow window = employee != null ? PayWindows.Of(uow, employee.CompanyId, year, month) : PayWindow.Calendar(year, month);
                List<AttendanceRecord> records =
                    uow.Attendance.GetByEmployeeRange(employeeId, window.From, window.To).ToList();
                CompanyWorkCalendar calendar = employee != null ? CalendarOf(uow, employee.CompanyId) : null;
                ISet<DateTime> holidays = employee != null ? HolidaysOf(uow, employee.CompanyId, window) : null;
                AttendanceSummary summary = Summarise(records, year, month, OffDay(employee, calendar, holidays));
                summary.EmployeeId = employeeId;
                summary.PeriodDays = window.Days;
                if (employee != null)
                {
                    AddUntouchedPresence(uow, summary, employee, records, window, calendar, holidays);
                }
                return summary;
            }
        }

        public IReadOnlyList<AttendanceSummary> GetCompanyMonthlySummary(long companyId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayWindow window = PayWindows.Of(uow, companyId, year, month);
                List<AttendanceRecord> records =
                    uow.Attendance.GetByCompanyRange(companyId, window.From, window.To).ToList();

                var byEmployee = records.GroupBy(r => r.EmployeeId).ToDictionary(g => g.Key, g => g.ToList());
                var result = new List<AttendanceSummary>();
                CompanyWorkCalendar calendar = CalendarOf(uow, companyId);
                ISet<DateTime> holidays = HolidaysOf(uow, companyId, window);

                // 1.52.0: everyone employed at some point in the month - a person who left on the 28th
                // still has 27 days to show; nobody hired after the month or gone before it.
                foreach (Employee employee in uow.Employees.GetByCompany(companyId, true)
                             .Where(e => EmploymentWindow.IsEmployedDuring(e, window.From, window.To)))
                {
                    List<AttendanceRecord> forEmployee = byEmployee.TryGetValue(employee.Id, out var rows)
                        ? rows
                        : new List<AttendanceRecord>();

                    AttendanceSummary summary = Summarise(forEmployee, year, month, OffDay(employee, calendar, holidays));
                    summary.EmployeeId = employee.Id;
                    summary.PeriodDays = window.Days;
                    summary.EmployeeName = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
                    AddUntouchedPresence(uow, summary, employee, forEmployee, window, calendar, holidays);
                    result.Add(summary);
                }

                return result;
            }
        }

        public AttendanceSettings GetSettings()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return ReadSettings(uow);
            }
        }

        public Result SaveSettings(AttendanceSettings settings)
        {
            RequireAttendance();
            if (settings == null)
            {
                return Result.Fail("Paramètres manquants.", "Attendance_SettingsRequired");
            }

            if (!TryParseTime(settings.StandardStart, out _))
            {
                return Result.Fail("Heure de début invalide (format HH:mm).", "Attendance_StartInvalid");
            }

            if (settings.StandardHours <= 0m || settings.StandardHours > 24m)
            {
                return Result.Fail("Nombre d'heures standard invalide.", "Attendance_HoursInvalid");
            }

            if (settings.LateToleranceMinutes < 0 || settings.LateToleranceMinutes > 240)
            {
                return Result.Fail("Tolérance de retard invalide.", "Attendance_ToleranceInvalid");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.AppSettings.Upsert(KeyStart, settings.StandardStart);
                uow.AppSettings.Upsert(KeyHours, settings.StandardHours.ToString(CultureInfo.InvariantCulture));
                uow.AppSettings.Upsert(KeyTolerance, settings.LateToleranceMinutes.ToString(CultureInfo.InvariantCulture));
                return Result.Ok();
            }
        }

        // -- internals ---------------------------------------------------------

        private static Result Validate(IUnitOfWork uow, AttendanceRecord record)
        {
            if (record == null)
            {
                return Result.Fail("Aucune donnée de pointage.", "Attendance_Required");
            }

            if (record.EmployeeId <= 0 || !uow.Employees.ExistsById(record.EmployeeId))
            {
                return Result.Fail("Employé introuvable.", "Attendance_EmployeeNotFound");
            }

            if (record.WorkDate == default(DateTime))
            {
                return Result.Fail("La date est obligatoire.", "Attendance_DateRequired");
            }

            if (record.WorkDate.Date > DateTime.Today)
            {
                return Result.Fail("La date de pointage ne peut pas être dans le futur.", "Attendance_FutureDate");
            }

            bool worked = IsWorked(record.Status);

            if (!string.IsNullOrWhiteSpace(record.CheckIn) && !TryParseTime(record.CheckIn, out _))
            {
                return Result.Fail("Heure d'arrivée invalide (format HH:mm).", "Attendance_CheckInInvalid");
            }

            if (!string.IsNullOrWhiteSpace(record.CheckOut) && !TryParseTime(record.CheckOut, out _))
            {
                return Result.Fail("Heure de sortie invalide (format HH:mm).", "Attendance_CheckOutInvalid");
            }

            if (worked && string.IsNullOrWhiteSpace(record.CheckIn))
            {
                return Result.Fail("L'heure d'arrivée est obligatoire pour un jour travaillé.", "Attendance_CheckInRequired");
            }

            if (TryParseTime(record.CheckIn, out TimeSpan inTime) &&
                TryParseTime(record.CheckOut, out TimeSpan outTime) &&
                outTime < inTime)
            {
                return Result.Fail("L'heure de sortie doit suivre l'heure d'arrivée.", "Attendance_CheckOutBeforeCheckIn");
            }

            return Result.Ok();
        }

        /// <summary>A status that counts as a worked, paid day.</summary>
        private static bool IsWorked(AttendanceStatus status)
        {
            return status == AttendanceStatus.Present
                || status == AttendanceStatus.Late
                || status == AttendanceStatus.Mission;
        }

        /// <summary>
        /// Fast status-only application (matrix / bulk). A worked status counts as one
        /// standard day; everything else carries no hours. Times are cleared — precise
        /// hour entry is done through <see cref="Save"/> in the employee detail view.
        /// </summary>
        private static void ApplyStatusOnly(AttendanceRecord record, AttendanceSettings settings)
        {
            record.WorkDate = record.WorkDate.Date;
            record.CheckIn = null;
            record.CheckOut = null;
            record.LateMinutes = 0;
            record.OvertimeHours = 0m;
            record.WorkedHours = IsWorked(record.Status) ? settings.StandardHours : 0m;

            // A manual matrix entry OVERRIDES any synced leave for this day: drop the "[Congé]" marker
            // so the day is detached from the leave. Otherwise a later leave cancellation (which finds
            // its days by that marker) would delete this manually-set day, and the two would drift.
            if (record.Notes != null && record.Notes.StartsWith("[Congé]", StringComparison.Ordinal))
            {
                record.Notes = null;
            }
        }

        /// <summary>Recomputes the derived values and normalises the status.</summary>
        private static void Apply(AttendanceRecord record, AttendanceSettings settings)
        {
            record.WorkDate = record.WorkDate.Date;

            // Mission keeps its status (worked, paid) but is not time-tracked here.
            if (record.Status == AttendanceStatus.Mission)
            {
                record.WorkedHours = settings.StandardHours;
                record.CheckIn = null;
                record.CheckOut = null;
                record.LateMinutes = 0;
                record.OvertimeHours = 0m;
                return;
            }

            bool worked = record.Status == AttendanceStatus.Present || record.Status == AttendanceStatus.Late;
            if (!worked)
            {
                record.CheckIn = null;
                record.CheckOut = null;
                record.WorkedHours = 0m;
                record.LateMinutes = 0;
                record.OvertimeHours = 0m;
                return;
            }

            decimal hours = 0m;
            if (TryParseTime(record.CheckIn, out TimeSpan inTime) &&
                TryParseTime(record.CheckOut, out TimeSpan outTime) && outTime > inTime)
            {
                hours = Math.Round((decimal)(outTime - inTime).TotalHours, 2, MidpointRounding.AwayFromZero);
            }

            record.WorkedHours = hours;
            record.OvertimeHours = hours > settings.StandardHours
                ? Math.Round(hours - settings.StandardHours, 2, MidpointRounding.AwayFromZero)
                : 0m;

            int late = 0;
            if (TryParseTime(record.CheckIn, out TimeSpan arrival) &&
                TryParseTime(settings.StandardStart, out TimeSpan start))
            {
                // 1.71.0 — the same rule as the device: late only past the tolerance, then counted from the start
                // (08:00 + 15 min tolerance: 08:40 is 40 min late). Until 1.70.0: (arrival - start) - tolerance.
                double minutes = (arrival - start).TotalMinutes;
                if (minutes > settings.LateToleranceMinutes) late = (int)Math.Ceiling(minutes);
            }

            record.LateMinutes = late;

            // A worked day with lateness is reported as "Retard" — one consistent rule.
            record.Status = late > 0 ? AttendanceStatus.Late : AttendanceStatus.Present;
        }

        /// <summary>
        /// 1.52.0: a working day nobody touched is a day PRESENT - the daily screen saves « Présent » by
        /// removing the exception, so an employee marked present every day has no rows at all. Counts the
        /// employee's expected days of the month (employed that day, on his schedule, not a holiday) up to
        /// today that carry no record, and adds them to <see cref="AttendanceSummary.PresentDays"/>. Never a
        /// day before the hire date or after the exit (or the contract end). Pay is not read from here:
        /// <see cref="AttendanceSummary.RecordedDays"/> and the absence counters are unchanged.
        /// </summary>
        private static void AddUntouchedPresence(IUnitOfWork uow, AttendanceSummary summary, Employee employee,
            IEnumerable<AttendanceRecord> records, PayWindow window, CompanyWorkCalendar calendar, ISet<DateTime> holidays)
        {
            DateTime from = window.From;
            DateTime monthEnd = window.To;
            DateTime to = DateTime.Today < monthEnd ? DateTime.Today : monthEnd;
            if (to < from || employee.HireDate.Date > to) return;

            DateTime? contractEnd = EmploymentWindow.ContractEndInMonth(uow.Contracts.GetByEmployee(employee.Id), from, monthEnd);
            var touched = new HashSet<DateTime>(records.Select(r => r.WorkDate.Date));
            int untouched = EmploymentWindow.ExpectedDays(employee, calendar, holidays, from, to, contractEnd)
                .Count(d => !touched.Contains(d));
            summary.UntouchedPresentDays = untouched;
            summary.PresentDays += untouched;
        }

        private static CompanyWorkCalendar CalendarOf(IUnitOfWork uow, long companyId)
        {
            return uow.WorkCalendar.GetByCompany(companyId) ?? new CompanyWorkCalendar { CompanyId = companyId };
        }

        /// <summary>The month's public holidays: the ones entered for the company plus the fixed civil ones.</summary>
        internal static ISet<DateTime> HolidaysOf(IUnitOfWork uow, long companyId, PayWindow window)
        {
            DateTime from = window.From;
            DateTime to = window.To;
            var set = new HashSet<DateTime>(uow.Holidays.GetForCompanyRange(companyId, from, to).Select(h => h.HolidayDate.Date));
            for (int y = from.Year; y <= to.Year; y++)
                foreach (DateTime d in EmploymentWindow.FixedHolidays(y))
                    if (window.Contains(d)) set.Add(d);
            return set;
        }

        /// <summary>
        /// 1.59.0: the days this employee does NOT work - a rest day of HIS week (his own pattern, else the
        /// company's) or a public holiday. Null when the employee is unknown (nothing is reclassified).
        /// </summary>
        private static Func<DateTime, bool> OffDay(Employee employee, CompanyWorkCalendar calendar, ISet<DateTime> holidays)
        {
            if (employee == null || calendar == null) return null;
            return d => (holidays != null && holidays.Contains(d.Date)) || !employee.WorksOn(d.DayOfWeek, calendar);
        }

        /// <summary>
        /// True when an absence typed by hand lies on a day the employee does not work: he never loses pay for a
        /// day that is not his working day. A day written by an approved leave (« [Congé] ») keeps its own rule
        /// (a CNAS leave counts calendar days), so it is never reclassified here.
        /// </summary>
        internal static bool IsOffDayAbsence(AttendanceRecord r, Func<DateTime, bool> offDay)
        {
            if (offDay == null || r == null) return false;
            if (r.Status != AttendanceStatus.Absent && r.Status != AttendanceStatus.HalfDay) return false;
            if (r.Notes != null && r.Notes.StartsWith("[Congé]", StringComparison.Ordinal)) return false;
            return offDay(r.WorkDate.Date);
        }

        private static AttendanceSummary Summarise(IEnumerable<AttendanceRecord> records, int year, int month, Func<DateTime, bool> offDay = null)
        {
            var summary = new AttendanceSummary { Year = year, Month = month };

            foreach (AttendanceRecord r in records)
            {
                summary.RecordedDays++;
                if (IsOffDayAbsence(r, offDay))
                {
                    // Not his working day: shown as rest, never an absence, never a deduction.
                    summary.RestDays++;
                    summary.OffDayAbsencesIgnored++;
                    continue;
                }
                if (r.Status == AttendanceStatus.RestWorked
                    || (r.Status == AttendanceStatus.Present && r.OvertimeHours > 0m && string.IsNullOrWhiteSpace(r.CheckIn)))
                {
                    summary.HoursOnlyDays++;
                }
                summary.WorkedHours += r.WorkedHours;
                summary.OvertimeHours += r.OvertimeHours;
                summary.LateMinutes += r.LateMinutes;
                if (r.Status == AttendanceStatus.Late) summary.LateCount++; // matrix-painted 'R' days have LateMinutes=0 but Status=Late

                switch (r.Status)
                {
                    case AttendanceStatus.Present: summary.PresentDays++; break;
                    case AttendanceStatus.Late: summary.PresentDays++; break;
                    case AttendanceStatus.Mission: summary.PresentDays++; break;
                    case AttendanceStatus.Absent: summary.AbsentDays++; break;              // unjustified → deducts
                    case AttendanceStatus.Leave: summary.LeaveDays++; break;
                    case AttendanceStatus.Holiday: summary.HolidayDays++; break;
                    case AttendanceStatus.Rest: summary.RestDays++; break;
                    case AttendanceStatus.JustifiedAbsence: summary.JustifiedAbsenceDays++; break; // does NOT deduct
                    case AttendanceStatus.HalfDay: summary.HalfDays++; break;                // deducts 0.5
                    case AttendanceStatus.RestWorked: summary.RestWorkedDays++; break;       // paid, no deduct
                }
            }

            return summary;
        }

        private static AttendanceSettings ReadSettings(IUnitOfWork uow)
        {
            var settings = new AttendanceSettings();

            AppSetting start = uow.AppSettings.Get(KeyStart);
            if (start != null && TryParseTime(start.SettingValue, out _))
            {
                settings.StandardStart = start.SettingValue;
            }

            AppSetting hours = uow.AppSettings.Get(KeyHours);
            if (hours != null && decimal.TryParse(hours.SettingValue, NumberStyles.Number,
                    CultureInfo.InvariantCulture, out decimal h) && h > 0m && h <= 24m)
            {
                settings.StandardHours = h;
            }

            AppSetting tolerance = uow.AppSettings.Get(KeyTolerance);
            if (tolerance != null && int.TryParse(tolerance.SettingValue, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out int t) && t >= 0)
            {
                settings.LateToleranceMinutes = t;
            }

            return settings;
        }

        private static bool TryParseTime(string value, out TimeSpan time)
        {
            time = TimeSpan.Zero;
            if (string.IsNullOrWhiteSpace(value)) return false;
            return TimeSpan.TryParseExact(value.Trim(), new[] { @"hh\:mm", @"h\:mm" },
                CultureInfo.InvariantCulture, out time);
        }

        private static DateTime FirstDay(int year, int month) => new DateTime(year, month, 1);
        private static DateTime LastDay(DateTime firstDay) => firstDay.AddMonths(1).AddDays(-1);

        // ------------------------------------------------------------------ 1.73.0: who changed a device day

        /// <summary>Optional: the audit journal (wired by the composition root). A day the fingerprint device had written and a
        /// person then changed gets one line « dd/MM/yyyy modifié à la main : … » with who did it, so the device window can
        /// show « corrigé par X le … » beside the device's own value. Best-effort: never blocks or fails a save.</summary>
        public OptiPaie.Core.Auditing.IAuditSink Audit { get; set; } = OptiPaie.Core.Auditing.NullAuditSink.Instance;

        public const string HandEditEntity = "AttendanceDay";

        private void NoteHandEdits(IEnumerable<(long Employee, DateTime Day, string What)> days)
        {
            try
            {
                var list = (days ?? Enumerable.Empty<(long, DateTime, string)>()).ToList();
                if (list.Count == 0 || Audit == null || Audit is OptiPaie.Core.Auditing.NullAuditSink) return;
                IReadOnlyList<OptiPaie.Core.TimeClock.WrittenDay> written;
                using (IUnitOfWork uow = _unitOfWorkFactory.Create())
                {
                    written = uow.TimeClock.GetWrittenDays(list.Select(d => d.Employee).Distinct().ToList(), list.Min(d => d.Day), list.Max(d => d.Day));
                }
                if (written == null || written.Count == 0) return;
                var byDevice = new HashSet<(long, DateTime)>(written.Select(w => (w.EmployeeId, w.WorkDate.Date)));
                foreach (var d in list.Where(d => byDevice.Contains((d.Employee, d.Day))).Take(500))
                {
                    Audit.Record(HandEditEntity, d.Employee, OptiPaie.Core.Auditing.AuditAction.Updated,
                        d.Day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " modifié à la main : " + d.What);
                }
            }
            catch (Exception) { /* the journal line is advisory */ }
        }

        private static string StatusWord(AttendanceStatus s)
        {
            switch (s)
            {
                case AttendanceStatus.Present: return "Présent";
                case AttendanceStatus.Absent: return "Absent";
                default: return s.ToString();
            }
        }
    }
}
