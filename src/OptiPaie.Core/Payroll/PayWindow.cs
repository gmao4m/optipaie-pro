using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Payroll
{
    /// <summary>
    /// 1.67.0: the days ONE payslip pays. (Year, Month) is the calendar month it is declared in - every declaration,
    /// the livre de paie and the month close work on it. <see cref="From"/>..<see cref="To"/> are the days it covers.
    /// <para>
    /// The windows of a company always touch: each one starts the day after the previous one ends. So when the company
    /// changes its period, the first new payslip is shorter (or longer) than usual and no day is paid twice or lost.
    /// <see cref="FullFrom"/>..<see cref="To"/> is the usual full period ending the same day: the salary is divided by IT.
    /// </para>
    /// </summary>
    public sealed class PayWindow
    {
        public PayWindow(int year, int month, DateTime from, DateTime to, DateTime fullFrom, bool calendar)
        {
            Year = year; Month = month; From = from; To = to; FullFrom = fullFrom; IsCalendarMonth = calendar;
        }

        public int Year { get; }
        public int Month { get; }
        public DateTime From { get; }
        public DateTime To { get; }
        public DateTime FullFrom { get; }

        /// <summary>The 1st to the last day of (Year, Month): everything is exactly as before 1.67.0.</summary>
        public bool IsCalendarMonth { get; }

        public int Days => (To - From).Days + 1;
        public int FullDays => (To - FullFrom).Days + 1;

        /// <summary>The first payslip after a change, with fewer days than a full period.</summary>
        public bool IsShort => From > FullFrom;

        /// <summary>The first payslip after a change, with a full period AND the days before it (<see cref="ExtraFrom"/>..<see cref="ExtraTo"/>).</summary>
        public bool IsLong => From < FullFrom;
        public DateTime ExtraFrom => From;
        public DateTime ExtraTo => FullFrom.AddDays(-1);
        public int ExtraDays => IsLong ? (FullFrom - From).Days : 0;

        public bool Contains(DateTime day) => day.Date >= From && day.Date <= To;

        public static PayWindow Calendar(int year, int month)
        {
            var first = new DateTime(year, month, 1);
            return new PayWindow(year, month, first, first.AddMonths(1).AddDays(-1), first, true);
        }

        /// <summary>The window of the payslip declared in (year, month), under the company's rules.</summary>
        public static PayWindow Of(IEnumerable<PayPeriodRule> rules, int year, int month)
        {
            List<PayPeriodRule> list = rules?.Where(r => r != null).OrderBy(r => r.FromYear * 12 + r.FromMonth).ToList();
            if (list == null || list.Count == 0) return Calendar(year, month);

            PayPeriodRule rule = RuleOf(list, year, month);
            Usual(rule, year, month, out DateTime fullFrom, out DateTime to);
            DateTime from = fullFrom;
            if (rule != null && rule.FromYear == year && rule.FromMonth == month)
            {
                // The first month of a rule takes over exactly where the previous period stopped.
                DateTime before = new DateTime(year, month, 1).AddMonths(-1);
                from = Of(list, before.Year, before.Month).To.AddDays(1);
            }
            bool calendar = fullFrom.Day == 1 && fullFrom.Month == month && from == fullFrom;
            return new PayWindow(year, month, from, to, fullFrom, calendar);
        }

        /// <summary>The month whose payslip pays this day.</summary>
        public static PayWindow OfDay(IEnumerable<PayPeriodRule> rules, DateTime day)
        {
            List<PayPeriodRule> list = rules?.ToList();
            if (list == null || list.Count == 0) return Calendar(day.Year, day.Month);
            var month = new DateTime(day.Year, day.Month, 1);
            for (int i = -2; i <= 2; i++)
            {
                DateTime m = month.AddMonths(i);
                PayWindow w = Of(list, m.Year, m.Month);
                if (w.Contains(day)) return w;
            }
            return Calendar(day.Year, day.Month);
        }

        /// <summary>The rule in force for a month, or null (calendar month).</summary>
        public static PayPeriodRule RuleOf(IEnumerable<PayPeriodRule> rules, int year, int month) =>
            rules?.Where(r => r.FromYear * 12 + r.FromMonth <= year * 12 + month).OrderByDescending(r => r.FromYear * 12 + r.FromMonth).FirstOrDefault();

        /// <summary>The full period of a month under one rule, without looking at what came before.</summary>
        public static void Usual(PayPeriodRule rule, int year, int month, out DateTime from, out DateTime to)
        {
            var first = new DateTime(year, month, 1);
            int day = rule == null ? 1 : rule.StartDay;
            from = day <= 1 ? first : rule.InStartMonth ? first.AddDays(day - 1) : first.AddMonths(-1).AddDays(day - 1);
            to = from.AddMonths(1).AddDays(-1);
        }
    }
}
