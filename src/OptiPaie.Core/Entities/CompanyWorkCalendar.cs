using System;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// A company's work calendar: which weekdays are work days, the half-day definition, the
    /// rate for work performed on a rest day or holiday, and the proration basis. All defaults
    /// reproduce the product's current behaviour, so an untouched company is unchanged.
    /// Holidays are NOT here — they reuse the existing <see cref="Holiday"/> calendar.
    /// </summary>
    public sealed class CompanyWorkCalendar
    {
        public long CompanyId { get; set; }

        // Weekly pattern — Algerian default is Sun–Thu work, Fri–Sat rest.
        public bool WorkMon { get; set; } = true;
        public bool WorkTue { get; set; } = true;
        public bool WorkWed { get; set; } = true;
        public bool WorkThu { get; set; } = true;
        public bool WorkFri { get; set; } = false;
        public bool WorkSat { get; set; } = false;
        public bool WorkSun { get; set; } = true;

        /// <summary>Hours that count as a half day (default 4).</summary>
        public decimal HalfDayHours { get; set; } = 4m;

        /// <summary>Pay multiplier for work performed on a rest day or holiday (default 1 = no premium, today's behaviour).</summary>
        public decimal RestDayRate { get; set; } = 1m;

        /// <summary>How a partial month is prorated. Default <see cref="ProrationBasis.MonthDays"/> = today.</summary>
        public ProrationBasis ProrationBasis { get; set; } = ProrationBasis.MonthDays;

        // ---- Overtime and special-day rates (ONE place). Null = the shipped default. ----------------

        /// <summary>Shipped default: overtime on a normal day, +50 % (Loi 90-11 art. 32 minimum).</summary>
        public const decimal DefaultOvertimePercent = 50m;
        /// <summary>Shipped default: overtime worked at night, +75 %.</summary>
        public const decimal DefaultNightOvertimePercent = 75m;
        /// <summary>Shipped default: hours worked on the weekly rest day, +100 %.</summary>
        public const decimal DefaultRestDayPercent = 100m;
        /// <summary>Shipped default: hours worked on a public holiday, +100 %.</summary>
        public const decimal DefaultHolidayPercent = 100m;
        /// <summary>Shipped default: legal monthly hours (40 h x 52 / 12) - the hourly rate's divisor.</summary>
        public const decimal DefaultMonthlyHours = 173.33m;

        public decimal? OvertimePercent { get; set; }
        public decimal? NightOvertimePercent { get; set; }
        public decimal? RestDayPercent { get; set; }
        public decimal? HolidayPercent { get; set; }
        public decimal? MonthlyHours { get; set; }

        public decimal EffectiveOvertimePercent => Valid(OvertimePercent) ?? DefaultOvertimePercent;
        public decimal EffectiveNightOvertimePercent => Valid(NightOvertimePercent) ?? DefaultNightOvertimePercent;

        /// <summary>The rest-day rate. An older explicit "taux jour de repos/ferie" above 1 (e.g. 2 = x2) is honoured.</summary>
        public decimal EffectiveRestDayPercent => Valid(RestDayPercent) ?? (RestDayRate > 1m ? (RestDayRate - 1m) * 100m : DefaultRestDayPercent);
        public decimal EffectiveHolidayPercent => Valid(HolidayPercent) ?? (RestDayRate > 1m ? (RestDayRate - 1m) * 100m : DefaultHolidayPercent);
        public decimal EffectiveMonthlyHours => MonthlyHours.HasValue && MonthlyHours.Value > 0m && MonthlyHours.Value <= 400m ? MonthlyHours.Value : DefaultMonthlyHours;

        /// <summary>A stored rate is used only when it is a sane percentage (0-400); anything else = the default.</summary>
        private static decimal? Valid(decimal? percent) =>
            percent.HasValue && percent.Value >= 0m && percent.Value <= 400m ? percent : (decimal?)null;

        public DateTime? CreatedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }

        /// <summary>True when the given weekday is a work day under this pattern.</summary>
        public bool IsWorkDay(DayOfWeek day)
        {
            switch (day)
            {
                case DayOfWeek.Monday: return WorkMon;
                case DayOfWeek.Tuesday: return WorkTue;
                case DayOfWeek.Wednesday: return WorkWed;
                case DayOfWeek.Thursday: return WorkThu;
                case DayOfWeek.Friday: return WorkFri;
                case DayOfWeek.Saturday: return WorkSat;
                default: return WorkSun;
            }
        }
    }
}
