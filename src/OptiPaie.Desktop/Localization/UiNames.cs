using System;
using OptiPaie.Core.Entities;

namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.65.0: day names and pay items in the program's language, for the SCREENS. The payslip and every other
    /// paper that leaves the company keep the French names (owner's rule of 2026-12-19).
    /// </summary>
    public static class UiNames
    {
        private static readonly string[] Days = { "الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
        private static readonly string[] ShortDays = { "ح", "ن", "ث", "ر", "خ", "ج", "س" };

        private static bool Arabic => TranslationSource.Instance.IsRightToLeft;

        /// <summary>The day's full name; <paramref name="french"/> when the screen is not in Arabic.</summary>
        public static string Day(DayOfWeek day, string french) => Arabic ? Days[(int)day] : french;

        /// <summary>The day's one-letter Arabic mark (a narrow column); <paramref name="french"/> otherwise.</summary>
        public static string ShortDay(DayOfWeek day, string french) => Arabic ? ShortDays[(int)day] : french;

        /// <summary>A full date: « samedi 19 décembre 2026 » / « السبت 19 ديسمبر 2026 ».</summary>
        public static string FullDate(DateTime d) => Arabic
            ? Days[(int)d.DayOfWeek] + " " + d.Day + " " + UiMonths.ArabicName(d.Month) + " " + d.Year
            : d.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));

        /// <summary>A pay item on screen: its Arabic name when the program is in Arabic and one was written.</summary>
        public static string Item(string nameFr, string nameAr) =>
            Arabic && !string.IsNullOrWhiteSpace(nameAr) ? nameAr.Trim() : nameFr;

        public static string Item(PayrollElement element) => element == null ? string.Empty : Item(element.NameFr, element.NameAr);
    }
}
