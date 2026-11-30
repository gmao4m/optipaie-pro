using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Attendance module operations. All calculations (worked hours, lateness,
    /// overtime) are derived here from the configured settings, so every screen and
    /// the payroll integration see identical values.
    /// </summary>
    public interface IAttendanceService
    {
        /// <summary>
        /// Creates or updates the day of one employee (one record per employee/day)
        /// and recomputes the derived hours, lateness and overtime.
        /// </summary>
        Result<long> Save(AttendanceRecord record);

        /// <summary>Saves a whole day for several employees atomically.</summary>
        Result SaveMany(IEnumerable<AttendanceRecord> records);

        /// <summary>
        /// Fast status-only entry for the matrix: sets one employee's status on one day
        /// without requiring check-in/out times. Worked statuses (Present/Late/Mission)
        /// count as a standard day; non-worked statuses carry no hours. Auto-save friendly.
        /// </summary>
        Result SetDayStatus(long employeeId, DateTime workDate, AttendanceStatus status);

        /// <summary>
        /// Records the hours a person worked beyond the normal day. On a rest day or a public holiday
        /// (<paramref name="specialDay"/>) the day becomes "worked rest/holiday" with these hours; on a
        /// normal day they are overtime, <paramref name="nightHours"/> of which were worked at night.
        /// 0 hours removes the entry. The payroll pays them at the company's rates.
        /// </summary>
        Result SetDayHours(long employeeId, DateTime workDate, decimal hours, decimal nightHours, bool specialDay);

        /// <summary>
        /// The month's paid hours by rate category: overtime (day / night) on normal days, hours on the
        /// weekly rest day, hours on a public holiday (<paramref name="holidays"/>). A rest/holiday day
        /// marked worked without hours counts as one standard day.
        /// </summary>
        PaidHours GetPaidHours(long employeeId, int year, int month, System.Collections.Generic.ISet<DateTime> holidays);

        /// <summary>Applies many status-only entries atomically (bulk matrix operations).</summary>
        Result SetDayStatusBulk(IEnumerable<AttendanceDayStatus> entries);

        /// <summary>Every attendance record of a company for a whole month (matrix source).</summary>
        IReadOnlyList<AttendanceRecord> GetCompanyMonth(long companyId, int year, int month);

        /// <summary>Every attendance record of one employee for a whole month (detail calendar).</summary>
        IReadOnlyList<AttendanceRecord> GetEmployeeMonth(long employeeId, int year, int month);

        /// <summary>Removes a record (soft delete).</summary>
        Result Delete(long id);

        /// <summary>Erases one employee's day (the matrix "gomme") — soft-deletes the record; idempotent;
        /// refuses a day synced from an approved leave.</summary>
        Result ClearDay(long employeeId, DateTime workDate);

        /// <summary>Erases many days in a single all-or-nothing transaction (bulk "gomme"); days synced
        /// from an approved leave are protected (never deleted here). Only EmployeeId + WorkDate are used.</summary>
        Result ClearDayBulk(IEnumerable<AttendanceDayStatus> entries);

        /// <summary>The record of one employee on one day, or null.</summary>
        AttendanceRecord Get(long employeeId, DateTime workDate);

        /// <summary>Every record of a company on one day.</summary>
        IReadOnlyList<AttendanceRecord> GetCompanyDay(long companyId, DateTime workDate);

        /// <summary>Monthly totals for one employee — consumed by payroll.</summary>
        AttendanceSummary GetMonthlySummary(long employeeId, int year, int month);

        /// <summary>Monthly totals for every employee of a company.</summary>
        IReadOnlyList<AttendanceSummary> GetCompanyMonthlySummary(long companyId, int year, int month);

        /// <summary>Current module settings (start time, standard hours, tolerance).</summary>
        AttendanceSettings GetSettings();

        /// <summary>Persists the module settings.</summary>
        Result SaveSettings(AttendanceSettings settings);
    }
}
