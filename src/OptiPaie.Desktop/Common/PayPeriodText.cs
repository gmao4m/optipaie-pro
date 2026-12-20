using System;
using System.Globalization;
using OptiPaie.Core.Payroll;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.Desktop.Common
{
    /// <summary>1.67.0: the days a pay month covers, in words. Nothing at all for a company on the calendar month.</summary>
    public static class PayPeriodText
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public static PayWindow Of(AppServices services, long? companyId, int year, int month) =>
            companyId.HasValue && services.PayPeriods != null ? services.PayPeriods.GetWindow(companyId.Value, year, month) : PayWindow.Calendar(year, month);

        /// <summary>The pay month a day belongs to (year, month).</summary>
        public static DateTime MonthOf(AppServices services, long? companyId, DateTime day)
        {
            if (!companyId.HasValue || services.PayPeriods == null) return new DateTime(day.Year, day.Month, 1);
            PayWindow w = services.PayPeriods.GetWindowOfDay(companyId.Value, day);
            return new DateTime(w.Year, w.Month, 1);
        }

        public static string Day(DateTime d) => d.ToString("dd/MM/yyyy", Fr);

        /// <summary>« Période : 15/11/2026 – 14/12/2026 », or empty for a calendar month.</summary>
        public static string Line(PayWindow w) =>
            w == null || w.IsCalendarMonth ? string.Empty : string.Format(Fr, TranslationSource.Instance["Period_Line"], Day(w.From), Day(w.To));

        /// <summary>The same, after the name of a month.</summary>
        public static string Suffix(PayWindow w) => w == null || w.IsCalendarMonth ? string.Empty : "  ·  " + Line(w);
    }
}
