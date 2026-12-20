using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Security;

namespace OptiPaie.Services
{
    /// <summary>
    /// The per-company work calendar + the workable-days / proration maths. Additive; never touches
    /// the payroll engine. The default basis (<see cref="ProrationBasis.MonthDays"/>) reproduces the
    /// product's historical proration exactly, so an untouched company is unchanged.
    /// </summary>
    public sealed class WorkCalendarService : IWorkCalendarService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IHolidayService _holidays;
        private readonly IAccessContext _access;

        public WorkCalendarService(
            IUnitOfWorkFactory unitOfWorkFactory,
            IHolidayService holidays,
            IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _holidays = Guard.AgainstNull(holidays, nameof(holidays));
            _access = access;
        }

        public CompanyWorkCalendar GetSettings(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.WorkCalendar.GetByCompany(companyId)
                    ?? new CompanyWorkCalendar { CompanyId = companyId }; // defaults = today's behaviour
            }
        }

        public Result SaveSettings(CompanyWorkCalendar calendar)
        {
            AccessPolicy.Require(_access, Permission.ManageAttendance);
            if (calendar == null || calendar.CompanyId <= 0)
            {
                return Result.Fail("Entreprise manquante.", "WorkCalendar_CompanyRequired");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.WorkCalendar.Upsert(calendar);
                return Result.Ok();
            }
        }

        public int GetWorkableDays(long employeeId, int year, int month)
        {
            if (!ValidPeriod(year, month)) return 0;

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee e = uow.Employees.GetById(employeeId);
                if (e == null || e.IsDeleted) return 0;

                CompanyWorkCalendar settings = uow.WorkCalendar.GetByCompany(e.CompanyId)
                    ?? new CompanyWorkCalendar { CompanyId = e.CompanyId };

                PayWindow window = PayWindows.Of(uow, e.CompanyId, year, month);
                DateTime monthStart = window.From;
                DateTime monthEnd = window.To;

                DateTime start = e.HireDate.Date > monthStart ? e.HireDate.Date : monthStart;
                DateTime end = EmploymentWindow.LastDay(e,
                    EmploymentWindow.ContractEndInMonth(uow.Contracts.GetByEmployee(employeeId), monthStart, monthEnd), monthEnd);

                HashSet<DateTime> holidays = HolidaysBetween(e.CompanyId, window.From, window.To);

                int count = 0;
                for (DateTime d = start; d <= end; d = d.AddDays(1))
                {
                    // The employee's own pattern overrides the company calendar when set (a guard who
                    // works Fri/Sat), otherwise the company calendar decides. His days due are HIS.
                    if (e.WorksOn(d.DayOfWeek, settings) && !holidays.Contains(d.Date))
                    {
                        count++;
                    }
                }

                return count;
            }
        }

        public decimal Denominator(ProrationBasis basis, int year, int month, int workableDays)
        {
            switch (basis)
            {
                case ProrationBasis.FixedThirtieths:
                    return 30m;
                case ProrationBasis.WorkingDays:
                    return workableDays;
                default: // MonthDays — today's behaviour
                    return ValidPeriod(year, month) ? DateTime.DaysInMonth(year, month) : 0m;
            }
        }

        public decimal Deduction(decimal baseSalary, decimal absentDays, decimal denominator)
        {
            if (denominator <= 0m || baseSalary <= 0m || absentDays <= 0m) return 0m;
            return Math.Round(baseSalary * absentDays / denominator, 2, MidpointRounding.AwayFromZero);
        }

        public ProrationExample BuildExample(long employeeId, int year, int month, decimal absentDays)
        {
            AccessPolicy.Require(_access, Permission.ViewSalary); // the example reveals the salary
            if (absentDays < 0m) absentDays = 0m;

            Employee e;
            int monthDays = 0;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                e = uow.Employees.GetById(employeeId);
                if (e != null && ValidPeriod(year, month)) monthDays = PayWindows.Of(uow, e.CompanyId, year, month).FullDays;
            }
            if (e == null) return null;

            int workableDays = GetWorkableDays(employeeId, year, month);

            var rows = new List<ProrationExampleRow>();
            foreach (ProrationBasis basis in new[] { ProrationBasis.MonthDays, ProrationBasis.FixedThirtieths, ProrationBasis.WorkingDays })
            {
                decimal denom = basis == ProrationBasis.MonthDays ? monthDays : Denominator(basis, year, month, workableDays);
                rows.Add(new ProrationExampleRow
                {
                    Basis = basis,
                    Denominator = denom,
                    Deduction = Deduction(e.BaseSalary, absentDays, denom),
                    IsCurrentDefault = basis == ProrationBasis.MonthDays
                });
            }

            return new ProrationExample
            {
                EmployeeName = (e.FirstNameFr + " " + e.LastNameFr).Trim(),
                BaseSalary = e.BaseSalary,
                AbsentDays = absentDays,
                Year = year,
                Month = month,
                MonthDays = monthDays,
                WorkableDays = workableDays,
                Rows = rows
            };
        }

        public ProrationResult ResolveForPayroll(long companyId, long employeeId, int year, int month,
            AttendanceSummary summary, bool attendanceEnabled)
        {
            CompanyWorkCalendar settings = GetSettings(companyId);
            ProrationBasis basis = settings.ProrationBasis;

            bool hasAttendance = attendanceEnabled && summary != null && summary.RecordedDays > 0m;
            decimal deduct = hasAttendance ? summary.DeductibleAbsenceDays : 0m;

            // A hire after the 1st or an exit before the month's end is paid ITS days only — under the
            // company's own basis, never a second rule. A full month takes the historical path below,
            // byte-for-byte unchanged.
            Employee employee = null;
            DateTime? contractEnd = null;
            PayWindow window = ValidPeriod(year, month) ? PayWindow.Calendar(year, month) : null;
            if (ValidPeriod(year, month))
            {
                using (IUnitOfWork uow = _unitOfWorkFactory.Create())
                {
                    window = PayWindows.Of(uow, companyId, year, month); // 1.67.0: the days this pay month covers
                    employee = uow.Employees.GetById(employeeId);
                    // 1.52.0: a contract that ends inside the month ends the pay there, under the same
                    // partial-month rule as an exit (a CDD ending on the 24th of a 31-day month = 24/31).
                    if (employee != null)
                    {
                        contractEnd = EmploymentWindow.ContractEndInMonth(uow.Contracts.GetByEmployee(employeeId),
                            window.From, window.To);
                    }
                }
            }

            if (employee != null && (TryEmploymentWindow(employee, window, contractEnd, out DateTime from, out DateTime to) || window.IsShort || window.IsLong))
            {
                return PartialMonth(employee, settings, basis, window, from, to, deduct, hasAttendance);
            }

            // Divisor per basis. GetWorkableDays is only needed for the WorkingDays basis (a per-employee
            // query), so the default path (MonthDays) stays a pure calendar calculation — exactly today.
            int workableCalendar = basis == ProrationBasis.WorkingDays ? GetWorkableDays(employeeId, year, month) : 0;
            decimal divisor = basis == ProrationBasis.MonthDays && window != null ? window.FullDays : Denominator(basis, year, month, workableCalendar);

            decimal workedDays = Math.Max(0m, divisor - deduct);

            return new ProrationResult
            {
                WorkedDays = workedDays,
                WorkableDays = divisor,
                Basis = basis,
                Divisor = divisor,
                DeductibleDays = deduct,
                HasAttendance = hasAttendance,
                Window = window,
                EmployedFrom = window?.From,
                EmployedTo = window?.To
            };
        }

        public ISet<DateTime> GetHolidayDates(long companyId, int year, int month)
        {
            if (!ValidPeriod(year, month)) return new HashSet<DateTime>();
            PayWindow window;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) window = PayWindows.Of(uow, companyId, year, month);
            return HolidaysBetween(companyId, window.From, window.To);
        }

        public ISet<DateTime> GetHolidayDates(long companyId, DateTime from, DateTime to) => HolidaysBetween(companyId, from.Date, to.Date);

        /// <summary>
        /// True when the employee started after the 1st or left before the last day of the month; then
        /// <paramref name="from"/>..<paramref name="to"/> is the part of the month they were employed.
        /// </summary>
        internal static bool TryEmploymentWindow(Employee e, int year, int month, out DateTime from, out DateTime to)
        {
            return TryEmploymentWindow(e, PayWindow.Calendar(year, month), null, out from, out to);
        }

        /// <summary>The same, also ending the window on the day the contract cover runs out (1.52.0).</summary>
        internal static bool TryEmploymentWindow(Employee e, PayWindow window, DateTime? contractEnd, out DateTime from, out DateTime to)
        {
            DateTime monthStart = window.From;
            DateTime monthEnd = window.To;
            from = e.HireDate.Date > monthStart ? e.HireDate.Date : monthStart;
            to = EmploymentWindow.LastDay(e, contractEnd, monthEnd);
            return from > monthStart || to < monthEnd;
        }

        /// <summary>
        /// The days of a partial month under the company's basis. The divisor is the FULL month's
        /// (31, 30 or the month's working days); the worked days are only those of the employment
        /// window, minus any recorded unpaid absence:
        ///   month days  → worked = calendar days employed            (hired 08/01 → 24 / 31)
        ///   thirtieths  → worked = 30 − calendar days not employed   (hired 08/01 → 23 / 30)
        ///   working days→ worked = working days inside the window    (hired 08/01 → its working days / the month's)
        /// 1.67.0: the first period after a change of « Période de paie » is shorter or longer than a full one. Shorter:
        /// the same rule, its days / a full period. Longer: the full period, and the days beyond it in
        /// <see cref="ProrationResult.ExtraDays"/>, paid at the same daily rate on a line of their own.
        /// </summary>
        private ProrationResult PartialMonth(Employee e, CompanyWorkCalendar settings, ProrationBasis basis,
            PayWindow window, DateTime from, DateTime to, decimal deduct, bool hasAttendance)
        {
            DateTime monthStart = window.FullFrom;
            DateTime monthEnd = window.To;
            DateTime employedFrom = from;
            decimal extra = 0m;
            if (window.IsLong && from <= window.ExtraTo)
            {
                DateTime extraTo = to < window.ExtraTo ? to : window.ExtraTo;
                if (extraTo >= from)
                    extra = basis == ProrationBasis.WorkingDays
                        ? CountWorkable(e, settings, from, extraTo, HolidaysBetween(e.CompanyId, window.From, window.To))
                        : (extraTo - from).Days + 1;
                from = window.FullFrom;
            }

            decimal divisor;
            decimal employed;
            switch (basis)
            {
                case ProrationBasis.FixedThirtieths:
                    divisor = 30m;
                    int notEmployed = (from - monthStart).Days + (monthEnd - to).Days;
                    employed = Math.Min(30m, Math.Max(0m, 30m - notEmployed));
                    // 1.67.0: a first short period counts its own days (01/12-14/12 = 14/30, never 30 - 16 = 13 or 15).
                    if (window.IsShort) employed = to >= from ? Math.Min(30m, (to - from).Days + 1) : 0m;
                    break;
                case ProrationBasis.WorkingDays:
                    HashSet<DateTime> holidays = HolidaysBetween(e.CompanyId, monthStart, monthEnd);
                    divisor = CountWorkable(e, settings, monthStart, monthEnd, holidays);
                    employed = CountWorkable(e, settings, from, to, holidays);
                    break;
                default:
                    divisor = window.FullDays;
                    employed = to >= from ? (to - from).Days + 1 : 0;
                    break;
            }

            if (to < from) employed = 0m;

            // Days beyond a full period are « extra » only once the full period itself is filled; what an absence
            // takes is taken from the days actually there.
            decimal all = employed + extra;
            employed = Math.Min(divisor, all);
            extra = all - employed;
            decimal worked = employed - deduct;
            if (worked < 0m) { extra = Math.Max(0m, extra + worked); worked = 0m; }

            return new ProrationResult
            {
                WorkedDays = worked,
                WorkableDays = divisor,
                Basis = basis,
                Divisor = divisor,
                DeductibleDays = deduct,
                HasAttendance = hasAttendance,
                IsPartialMonth = true,
                ExtraDays = extra,
                Window = window,
                EmployedFrom = employedFrom,
                EmployedTo = to
            };
        }

        private static int CountWorkable(Employee e, CompanyWorkCalendar settings, DateTime start, DateTime end, HashSet<DateTime> holidays)
        {
            int count = 0;
            for (DateTime d = start; d <= end; d = d.AddDays(1))
            {
                if (e.WorksOn(d.DayOfWeek, settings) && !holidays.Contains(d.Date)) count++;
            }
            return count;
        }

        private HashSet<DateTime> HolidaysBetween(long companyId, DateTime from, DateTime to)
        {
            var set = new HashSet<DateTime>();
            for (int year = from.Year; year <= to.Year; year++) AddHolidays(set, companyId, year, from, to);
            return set;
        }

        private void AddHolidays(HashSet<DateTime> set, long companyId, int year, DateTime from, DateTime to)
        {
            // Stored holidays (national + company) for the year, kept to the period.
            foreach (Holiday h in _holidays.GetForYear(companyId, year))
            {
                if (h.HolidayDate.Date >= from && h.HolidayDate.Date <= to)
                {
                    set.Add(h.HolidayDate.Date);
                }
            }
            // Fixed civil national holidays — a safety net so workable days exclude them even when the
            // year was never pre-filled (same fixed dates the Holidays feature knows: 1 & 12 Jan, 1 May,
            // 5 Jul, 1 Nov). Religious holidays move each year and must be entered, so they are not here.
            foreach ((int m, int d) in new[] { (1, 1), (1, 12), (5, 1), (7, 5), (11, 1) })
            {
                var day = new DateTime(year, m, d);
                if (day >= from && day <= to) set.Add(day);
            }
        }

        private static bool ValidPeriod(int year, int month) =>
            year >= 2000 && year <= 2100 && month >= 1 && month <= 12;
    }
}
