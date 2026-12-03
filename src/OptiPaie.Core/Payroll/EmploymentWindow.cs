using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Payroll
{
    /// <summary>
    /// 1.52.0: ONE answer to « was this person employed on that day? », shared by the pay, the
    /// attendance counts, the attendance screen and the dashboard so they never disagree.
    ///
    /// Employed = on or after the hire date, on or before the exit date, and - when every contract has
    /// an end date - on or before the day the last contract ends. A CDD that ends on the 24th therefore
    /// ends the pay on the 24th even before anyone confirms the exit; the month run then asks the user to
    /// confirm it, which writes the exit date (so leave stops accruing too).
    /// </summary>
    public static class EmploymentWindow
    {
        /// <summary>
        /// The day, INSIDE the month and before its last day, on which the employee's contract cover
        /// runs out - or null when a contract covers the whole rest of the month (open-ended, ends on or
        /// after the last day, or a renewal follows), when no contract is in force at all (the month run
        /// already refuses that case on its own), or when the last contract ended before the month.
        /// </summary>
        public static DateTime? ContractEndInMonth(IEnumerable<(ContractStatus Status, DateTime Start, DateTime? End)> contracts,
            DateTime monthStart, DateTime monthEnd)
        {
            if (contracts == null) return null;
            var live = contracts.Where(c => c.Status != ContractStatus.Draft && c.Start.Date <= monthEnd.Date).ToList();
            if (live.Count == 0) return null;
            if (live.Any(c => !c.End.HasValue || c.End.Value.Date >= monthEnd.Date)) return null;

            DateTime last = live.Max(c => c.End.Value.Date);
            return last >= monthStart.Date && last < monthEnd.Date ? last : (DateTime?)null;
        }

        /// <summary>The same, read from contract entities.</summary>
        public static DateTime? ContractEndInMonth(IEnumerable<EmploymentContract> contracts, DateTime monthStart, DateTime monthEnd)
        {
            return ContractEndInMonth(contracts?.Where(c => c != null && !c.IsDeleted)
                .Select(c => (c.Status, c.StartDate, c.EndDate)), monthStart, monthEnd);
        }

        /// <summary>The last day the employee is employed in [from, to]: the exit date or the contract
        /// end, whichever comes first; <paramref name="to"/> when neither falls inside.</summary>
        public static DateTime LastDay(Employee e, DateTime? contractEnd, DateTime to)
        {
            DateTime last = to.Date;
            if (e?.ExitDate != null && e.ExitDate.Value.Date < last) last = e.ExitDate.Value.Date;
            if (contractEnd.HasValue && contractEnd.Value.Date < last) last = contractEnd.Value.Date;
            return last;
        }

        /// <summary>True when the employee is employed on <paramref name="day"/> (hire, exit and, when
        /// given, the contract end). A person disabled without an exit date is treated as gone.</summary>
        public static bool IsEmployedOn(Employee e, DateTime day, DateTime? contractEnd = null)
        {
            if (e == null || e.IsDeleted) return false;
            DateTime d = day.Date;
            if (e.HireDate.Date > d) return false;
            if (e.ExitDate.HasValue) { if (e.ExitDate.Value.Date < d) return false; }
            else if (!e.IsActive) return false;
            if (contractEnd.HasValue && contractEnd.Value.Date < d) return false;
            return true;
        }

        /// <summary>True when the employee is employed on at least one day of [from, to].</summary>
        public static bool IsEmployedDuring(Employee e, DateTime from, DateTime to)
        {
            if (e == null || e.IsDeleted) return false;
            if (e.HireDate.Date > to.Date) return false;
            if (e.ExitDate.HasValue) return e.ExitDate.Value.Date >= from.Date;
            return e.IsActive;
        }

        /// <summary>
        /// The days in [from, to] on which the employee is EXPECTED at work: employed that day, on his
        /// own weekly pattern (else the company calendar), and not a public holiday. This is where « a
        /// working day nobody touched counts as present » gets its days - nothing before the hire date,
        /// nothing after the exit, nothing on a rest day or a holiday.
        /// </summary>
        public static List<DateTime> ExpectedDays(Employee e, CompanyWorkCalendar calendar, ISet<DateTime> holidays,
            DateTime from, DateTime to, DateTime? contractEnd = null)
        {
            var days = new List<DateTime>();
            if (e == null) return days;
            for (DateTime d = from.Date; d <= to.Date; d = d.AddDays(1))
            {
                if (!IsEmployedOn(e, d, contractEnd)) continue;
                if (calendar != null && !e.WorksOn(d.DayOfWeek, calendar)) continue;
                if (holidays != null && holidays.Contains(d)) continue;
                days.Add(d);
            }
            return days;
        }

        /// <summary>The fixed civil public holidays (1 and 12 January, 1 May, 5 July, 1 November): the same
        /// safety net the work calendar uses when the year's holidays were never entered.</summary>
        public static IEnumerable<DateTime> FixedHolidays(int year)
        {
            yield return new DateTime(year, 1, 1);
            yield return new DateTime(year, 1, 12);
            yield return new DateTime(year, 5, 1);
            yield return new DateTime(year, 7, 5);
            yield return new DateTime(year, 11, 1);
        }
    }
}
