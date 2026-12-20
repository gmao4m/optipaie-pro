using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;

namespace OptiPaie.Services
{
    /// <summary>
    /// Primes that come back every month, and the hours the month pays by itself.
    /// <para>
    /// <see cref="Resolve"/> is the single place that turns an employee's standing primes and the
    /// hours recorded in attendance into payroll ENTRIES. It computes no pay: a percentage is handed to
    /// the engine as a percentage of the base (the engine prorates the base), a fixed prime that follows
    /// the days is handed as "worked days × daily rate", and paid hours as "hours × hourly rate × the
    /// company's multiplier". The month run and the single worksheet both call it, so they always send
    /// the engine the same thing.
    /// </para>
    /// <para>
    /// An assignment written before 1.46 (<see cref="EmployeeElement.Mode"/> null) is sent exactly as
    /// before: a fixed amount, never prorated, never limited by months.
    /// </para>
    /// </summary>
    public sealed class StandingPayService : IStandingPayService
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IAttendanceService _attendance;
        private readonly IWorkCalendarService _workCalendar;
        private readonly IAccessContext _access;

        public StandingPayService(
            IUnitOfWorkFactory unitOfWorkFactory,
            IAttendanceService attendance,
            IWorkCalendarService workCalendar,
            IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _attendance = attendance;
            _workCalendar = workCalendar;
            _access = access;
        }

        // ================================================================ the "Primes" screen

        public IReadOnlyList<StandingElementSummary> GetPrimes(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                HashSet<long> companyEmployees = new HashSet<long>(
                    uow.Employees.GetByCompany(companyId, false).Where(e => !e.IsDeleted).Select(e => e.Id));

                var list = new List<StandingElementSummary>();
                foreach (PayrollElement el in uow.PayrollElements.GetAll(false)
                             .Where(e => !e.IsDeleted && e.IsEnabled && e.ElementType == ElementType.Gain
                                         && e.Periodicity == ElementPeriodicity.Monthly)
                             .OrderBy(e => e.DisplayOrder).ThenBy(e => e.NameFr, StringComparer.CurrentCultureIgnoreCase))
                {
                    int count = uow.EmployeeElements.GetByElement(el.Id)
                        .Count(a => a.IsActive && companyEmployees.Contains(a.EmployeeId));
                    list.Add(new StandingElementSummary
                    {
                        ElementId = el.Id,
                        NameFr = el.NameFr,
                        NameAr = string.IsNullOrWhiteSpace(el.NameAr) ? el.NameFr : el.NameAr,
                        AssignedCount = count,
                        Prorates = el.Prorates,
                        ProratesByDefault = el.ProratesByDefault,
                        Periodicity = el.Periodicity
                    });
                }

                return list;
            }
        }

        public IReadOnlyList<StandingAssignmentRow> GetAssignments(long companyId, long elementId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Dictionary<long, EmployeeElement> byEmployee = uow.EmployeeElements.GetByElement(elementId)
                    .Where(a => a.IsActive)
                    .GroupBy(a => a.EmployeeId)
                    .ToDictionary(g => g.Key, g => g.First());

                return uow.Employees.GetByCompany(companyId, false)
                    .Where(e => !e.IsDeleted)
                    .OrderBy(e => (e.LastNameFr + " " + e.FirstNameFr).Trim(), StringComparer.CurrentCultureIgnoreCase)
                    .Select(e =>
                    {
                        byEmployee.TryGetValue(e.Id, out EmployeeElement a);
                        StandingValueMode? mode = a == null ? (StandingValueMode?)null : (a.Mode ?? StandingValueMode.Amount);
                        return new StandingAssignmentRow
                        {
                            EmployeeId = e.Id,
                            EmployeeName = (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                            Department = e.Department,
                            BaseSalary = e.BaseSalary,
                            AssignmentId = a?.Id,
                            Mode = mode,
                            Amount = mode == StandingValueMode.Amount ? (a.Amount ?? 0m) : (decimal?)null,
                            Percent = mode == StandingValueMode.PercentOfBase ? a.Rate : null,
                            StartMonth = a?.StartMonth,
                            EndMonth = a?.EndMonth
                        };
                    })
                    .ToList();
            }
        }

        public Result Assign(long elementId, IEnumerable<long> employeeIds, StandingValue value, DateTime? startMonth, DateTime? endMonth)
        {
            AccessPolicy.Require(_access, Permission.ManagePayrollElements);
            List<long> ids = (employeeIds ?? Enumerable.Empty<long>()).Where(i => i > 0).Distinct().ToList();
            if (ids.Count == 0)
            {
                return Result.Fail("Cochez au moins un employé. / حدّد موظفًا واحدًا على الأقل.", "Standing_NoEmployee");
            }

            if (value == null || value.Value <= 0m || (value.Mode == StandingValueMode.PercentOfBase && value.Value > 100m))
            {
                return Result.Fail(
                    "Saisissez un montant (ex. 5000) ou un pourcentage du salaire de base (ex. 15%). / أدخل مبلغًا (مثلًا 5000) أو نسبة من الأجر القاعدي (مثلًا 15%).",
                    "Standing_ValueInvalid");
            }

            DateTime? start = FirstOfMonth(startMonth);
            DateTime? end = FirstOfMonth(endMonth);
            if (start.HasValue && end.HasValue && end.Value < start.Value)
            {
                return Result.Fail(
                    "Le mois de fin précède le mois de début. / شهر النهاية يسبق شهر البداية.",
                    "Standing_MonthsInvalid");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayrollElement el = uow.PayrollElements.GetById(elementId);
                if (el == null || el.IsDeleted || !el.IsEnabled || el.ElementType != ElementType.Gain)
                {
                    return Result.Fail("Cette prime n'est plus disponible dans le catalogue. / هذه المنحة لم تعد متوفرة في القائمة.", "Standing_ElementInvalid");
                }

                uow.BeginTransaction();
                try
                {
                    foreach (long employeeId in ids)
                    {
                        Employee e = uow.Employees.GetById(employeeId);
                        if (e == null || e.IsDeleted)
                        {
                            uow.Rollback();
                            return Result.Fail("Employé introuvable. / الموظف غير موجود.", "Standing_EmployeeInvalid");
                        }

                        EmployeeElement a = uow.EmployeeElements.GetByEmployeeAndElement(employeeId, elementId);
                        bool isNew = a == null;
                        if (isNew) a = new EmployeeElement { EmployeeId = employeeId, ElementId = elementId };

                        a.Mode = value.Mode;
                        a.Amount = value.Mode == StandingValueMode.Amount ? value.Value : (decimal?)null;
                        a.Rate = value.Mode == StandingValueMode.PercentOfBase ? value.Value : (decimal?)null;
                        a.Quantity = null;
                        a.UnitPrice = null;
                        a.StartMonth = start;
                        a.EndMonth = end;
                        a.IsActive = true;

                        if (isNew) uow.EmployeeElements.Insert(a);
                        else uow.EmployeeElements.Update(a);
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

        public Result Unassign(long elementId, IEnumerable<long> employeeIds)
        {
            AccessPolicy.Require(_access, Permission.ManagePayrollElements);
            List<long> ids = (employeeIds ?? Enumerable.Empty<long>()).Where(i => i > 0).Distinct().ToList();
            if (ids.Count == 0) return Result.Ok();

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.BeginTransaction();
                try
                {
                    foreach (long employeeId in ids)
                    {
                        EmployeeElement a = uow.EmployeeElements.GetByEmployeeAndElement(employeeId, elementId);
                        if (a == null || !a.IsActive) continue;
                        // Stopped, not erased: the row stays (history), the payroll no longer applies it.
                        a.IsActive = false;
                        uow.EmployeeElements.Update(a);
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

        public Result SetProration(long elementId, bool? prorate)
        {
            AccessPolicy.Require(_access, Permission.ManagePayrollElements);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayrollElement el = uow.PayrollElements.GetById(elementId);
                if (el == null || el.IsDeleted)
                {
                    return Result.Fail("Rubrique introuvable. / البند غير موجود.", "Standing_ElementInvalid");
                }

                uow.PayrollElements.SetProrateWithDays(elementId, prorate);
                return Result.Ok();
            }
        }

        public bool TryParseValue(string text, out StandingValue value)
        {
            value = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            string s = text.Trim();
            bool percent = s.EndsWith("%", StringComparison.Ordinal);
            if (percent) s = s.Substring(0, s.Length - 1);
            if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(s, out decimal number) || number <= 0m) return false;
            if (percent && number > 100m) return false;
            value = new StandingValue
            {
                Mode = percent ? StandingValueMode.PercentOfBase : StandingValueMode.Amount,
                Value = number
            };
            return true;
        }

        // ================================================================ the payroll

        public StandingPayResolution Resolve(long companyId, Employee employee, int year, int month, ProrationResult proration, bool hoursEnabled)
        {
            var res = new StandingPayResolution();
            if (employee == null || year < 2000 || year > 2100 || month < 1 || month > 12) return res;

            string who = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                foreach (EmployeeElement a in uow.EmployeeElements.GetByEmployee(employee.Id, activeOnly: true))
                {
                    if (!a.IsActive) continue;

                    PayrollElement el = uow.PayrollElements.GetById(a.ElementId);
                    bool usable = el != null && !el.IsDeleted && el.IsEnabled;

                    if (a.Mode == null)
                    {
                        // Written before 1.46: exactly the historical behaviour (fixed amount, no proration).
                        if (!usable)
                        {
                            res.Notices.Add(Disabled(el, a.ElementId, who));
                            continue;
                        }

                        decimal legacy = a.Amount ?? el.DefaultAmount ?? 0m;
                        res.Lines.Add(new StandingPayLine
                        {
                            Kind = StandingLineKind.Standing,
                            ElementId = el.Id,
                            LabelFr = el.NameFr,
                            LabelAr = el.NameAr,
                            IsGain = el.ElementType == ElementType.Gain,
                            DisplayBase = legacy,
                            DisplayTaux = string.Empty,
                            Entry = new PayrollElementEntry
                            {
                                ElementId = el.Id,
                                LineAmount = legacy,
                                IsManual = false,
                                ManualLabel = el.NameFr,
                                ManualType = el.ElementType == ElementType.Gain ? ElementType.Gain : ElementType.Deduction
                            }
                        });
                        continue;
                    }

                    if (!a.AppliesTo(year, month)) continue;

                    if (!usable)
                    {
                        res.Notices.Add(Disabled(el, a.ElementId, who));
                        continue;
                    }

                    StandingPayLine line = ResolveStanding(a, el, employee, proration, who, res);
                    if (line != null) res.Lines.Add(line);
                }
            }

            AddExtraDays(employee, proration, res);

            if (hoursEnabled && _attendance != null && _workCalendar != null)
            {
                AddHours(companyId, employee, year, month, who, res);
            }

            return res;
        }

        private static StandingPayLine ResolveStanding(EmployeeElement a, PayrollElement el, Employee employee,
            ProrationResult pr, string who, StandingPayResolution res)
        {
            var line = new StandingPayLine
            {
                Kind = StandingLineKind.Standing,
                ElementId = el.Id,
                LabelFr = el.NameFr,
                LabelAr = string.IsNullOrWhiteSpace(el.NameAr) ? el.NameFr : el.NameAr,
                IsGain = true
            };

            if (a.Mode == StandingValueMode.PercentOfBase)
            {
                decimal pct = a.Rate ?? 0m;
                if (pct <= 0m)
                {
                    res.Notices.Add(new PayrollNotice(
                        "La prime « " + el.NameFr + " » de " + who + " n'a pas été versée : son pourcentage est vide.",
                        "لم تُصرف منحة « " + line.LabelAr + " » لـ " + who + ": النسبة فارغة."));
                    return null;
                }

                if (pr != null && pr.ExtraDays > 0m && pr.WorkableDays > 0m)
                {
                    // 1.67.0: a longer first period - the percentage also follows the days beyond the full one.
                    decimal dailyPrime = Math.Round(employee.BaseSalary * pct / 100m / pr.WorkableDays, 2, MidpointRounding.AwayFromZero);
                    line.DisplayBase = pr.WorkedDays + pr.ExtraDays;
                    line.DisplayTaux = dailyPrime.ToString("0.##", Fr);
                    line.Entry = new PayrollElementEntry
                    {
                        ElementId = el.Id, MethodOverride = CalculationMethod.QuantityUnitPrice,
                        Quantity = pr.WorkedDays + pr.ExtraDays, UnitPrice = dailyPrime
                    };
                    return line;
                }

                // A percentage of the base: the engine applies it to the month's (prorated) base salary.
                line.DisplayBase = employee.BaseSalary;
                line.DisplayTaux = pct.ToString("0.##", Fr) + "%";
                line.Entry = new PayrollElementEntry
                {
                    ElementId = el.Id,
                    MethodOverride = CalculationMethod.Percentage,
                    Rate = pct / 100m
                };
                return line;
            }

            decimal amount = a.Amount ?? 0m;
            if (amount <= 0m)
            {
                res.Notices.Add(new PayrollNotice(
                    "La prime « " + el.NameFr + " » de " + who + " n'a pas été versée : son montant est vide.",
                    "لم تُصرف منحة « " + line.LabelAr + " » لـ " + who + ": المبلغ فارغ."));
                return null;
            }

            bool partial = pr != null && pr.WorkableDays > 0m && (pr.WorkedDays < pr.WorkableDays || pr.ExtraDays > 0m);
            if (el.Prorates && partial)
            {
                // Follows the days: worked days × daily rate (rounded to the centime, as printed).
                decimal daily = Math.Round(amount / pr.WorkableDays, 2, MidpointRounding.AwayFromZero);
                line.DisplayBase = pr.WorkedDays + pr.ExtraDays;
                line.DisplayTaux = daily.ToString("0.##", Fr);
                line.Entry = new PayrollElementEntry
                {
                    ElementId = el.Id,
                    MethodOverride = CalculationMethod.QuantityUnitPrice,
                    Quantity = pr.WorkedDays + pr.ExtraDays,
                    UnitPrice = daily
                };
                return line;
            }

            line.DisplayBase = amount;
            line.DisplayTaux = string.Empty;
            line.Entry = new PayrollElementEntry
            {
                ElementId = el.Id,
                LineAmount = amount,
                IsManual = false,
                ManualLabel = el.NameFr,
                ManualType = ElementType.Gain
            };
            return line;
        }

        public const string ExtraDaysFr = "Jours en plus (changement de période)";
        public const string ExtraDaysAr = "أيام إضافية (تغيير فترة الأجر)";

        /// <summary>1.67.0: the first period after a change of « Période de paie » can hold more days than a full one. Those
        /// days are paid here, once, at the period's own daily rate: days x (base / days of a full period).</summary>
        private static void AddExtraDays(Employee employee, ProrationResult pr, StandingPayResolution res)
        {
            if (pr == null || pr.ExtraDays <= 0m || pr.WorkableDays <= 0m || employee.BaseSalary <= 0m) return;
            decimal daily = Math.Round(employee.BaseSalary / pr.WorkableDays, 2, MidpointRounding.AwayFromZero);
            res.Lines.Add(new StandingPayLine
            {
                Kind = StandingLineKind.Hours,
                ElementId = 0,
                LabelFr = ExtraDaysFr,
                LabelAr = ExtraDaysAr,
                IsGain = true,
                DisplayBase = pr.ExtraDays,
                DisplayTaux = daily.ToString("0.##", Fr),
                Entry = new PayrollElementEntry
                {
                    ElementId = 0,
                    IsManual = true,
                    ManualType = ElementType.Gain,
                    ManualLabel = ExtraDaysFr,
                    ManualLabelAr = ExtraDaysAr,
                    LineAmount = pr.ExtraDays * daily,
                    Quantity = pr.ExtraDays,
                    UnitPrice = daily
                }
            });
        }

        private void AddHours(long companyId, Employee employee, int year, int month, string who, StandingPayResolution res)
        {
            PaidHours hours = _attendance.GetPaidHours(employee.Id, year, month, _workCalendar.GetHolidayDates(companyId, year, month));
            if (hours == null || hours.IsEmpty) return;

            if (employee.BaseSalary <= 0m)
            {
                res.Notices.Add(new PayrollNotice(
                    "Les heures de " + who + " n'ont pas été payées : son salaire de base est vide.",
                    "لم تُدفع ساعات " + who + ": أجره القاعدي فارغ."));
                return;
            }

            CompanyWorkCalendar cal = _workCalendar.GetSettings(companyId);
            decimal hourly = Math.Round(employee.BaseSalary / cal.EffectiveMonthlyHours, 2, MidpointRounding.AwayFromZero);

            AddHourLine(res, hours.OvertimeHours, hourly, cal.EffectiveOvertimePercent, "Heures supplémentaires", "ساعات إضافية");
            AddHourLine(res, hours.NightOvertimeHours, hourly, cal.EffectiveNightOvertimePercent, "Heures sup. de nuit", "ساعات إضافية ليلية");
            bool recovery;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) recovery = LeaveService.RestWorkAsRecovery(uow, companyId);
            if (recovery)
            {
                // The company gives days off for rest-day / holiday work: those hours are NOT paid, they
                // become recovery days (one standard day per day's hours). Never both for the same hours.
                decimal special = hours.RestDayHours + hours.HolidayHours;
                decimal dayHours = _attendance.GetSettings().StandardHours;
                if (dayHours <= 0m) dayHours = 8m;
                decimal days = Math.Round(special / dayHours, 2, MidpointRounding.AwayFromZero);
                if (days > 0m)
                {
                    res.RecoveryDaysEarned = days;
                    string d = days.ToString("0.##", Fr);
                    res.Notices.Add(new PayrollNotice(
                        "Travail des jours de repos / fériés de " + who + " : " + special.ToString("0.##", Fr) + " h compensées par " + d + " j de récupération (non payées).",
                        "عمل أيام الراحة والعطل لـ " + who + ": " + special.ToString("0.##", Fr) + " سا تُعوَّض بـ " + d + " يوم استرجاع (غير مدفوعة)."));
                }
                return;
            }

            AddHourLine(res, hours.RestDayHours, hourly, cal.EffectiveRestDayPercent, "Jour de repos travaillé", "عمل يوم الراحة");
            AddHourLine(res, hours.HolidayHours, hourly, cal.EffectiveHolidayPercent, "Jour férié travaillé", "عمل يوم العطلة");
        }

        private static void AddHourLine(StandingPayResolution res, decimal hours, decimal hourly, decimal percent, string fr, string ar)
        {
            if (hours <= 0m) return;

            decimal multiplier = (100m + percent) / 100m;
            decimal unit = Math.Round(hourly * multiplier, 2, MidpointRounding.AwayFromZero);
            string pct = "+" + percent.ToString("0.##", Fr) + " %";

            res.Lines.Add(new StandingPayLine
            {
                Kind = StandingLineKind.Hours,
                ElementId = 0,
                LabelFr = fr + " " + pct,
                // The rate stays in the Arabic label; the payslip prints the Arabic words and the "+100 %"
                // as SEPARATE text runs (FichePaieDocument), so the PDF never reverses the number.
                LabelAr = ar + " " + pct,
                IsGain = true,
                DisplayBase = hours,
                DisplayTaux = unit.ToString("0.##", Fr),
                Entry = new PayrollElementEntry
                {
                    ElementId = 0,
                    IsManual = true,
                    ManualType = ElementType.Gain,
                    ManualLabel = fr + " " + pct,
                    ManualLabelAr = ar + " " + pct,
                    // hours × (hourly rate × multiplier), the rate rounded to the centime as printed.
                    LineAmount = hours * unit,
                    Quantity = hours,
                    UnitPrice = unit
                }
            });
        }

        private static PayrollNotice Disabled(PayrollElement el, long elementId, string who)
        {
            string fr = el?.NameFr ?? ("#" + elementId);
            string ar = string.IsNullOrWhiteSpace(el?.NameAr) ? fr : el.NameAr;
            return new PayrollNotice(
                "La prime « " + fr + " » de " + who + " n'a pas été versée : la rubrique est désactivée ou supprimée du catalogue.",
                "لم تُصرف منحة « " + ar + " » لـ " + who + ": البند معطّل أو محذوف من القائمة.");
        }

        private static DateTime? FirstOfMonth(DateTime? d) =>
            d.HasValue ? new DateTime(d.Value.Year, d.Value.Month, 1) : (DateTime?)null;
    }
}
