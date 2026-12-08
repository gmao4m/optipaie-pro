using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// 1.59.0 - an advance or loan said in words, the same way on every screen: « échéance 2 sur 3 »,
    /// « sera retenu sur la paie de janvier 2027 », « reste dû : 10 000,00 ». Read from the loan's
    /// schedule (ILoanService.GetSchedule), never recomputed here.
    /// </summary>
    public static class LoanPlan
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly string[] MonthsAr = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        /// <summary>« janvier 2027 » / « جانفي 2027 ».</summary>
        public static string MonthName(int year, int month)
        {
            if (month < 1 || month > 12) return month.ToString("00", CultureInfo.InvariantCulture) + "/" + year;
            string name = OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft
                ? MonthsAr[month - 1]
                : Fr.DateTimeFormat.GetMonthName(month);
            return name + " " + year.ToString(CultureInfo.InvariantCulture);
        }

        public static string Money(decimal value) => value.ToString("N2", Fr);

        /// <summary>The next instalment still to withhold, or null when nothing is left.</summary>
        public static LoanScheduleLine Next(IReadOnlyList<LoanScheduleLine> schedule) =>
            schedule?.FirstOrDefault(l => !l.Done && !l.Deferred);

        /// <summary>How many instalments in all (withheld + to come).</summary>
        public static int Count(IReadOnlyList<LoanScheduleLine> schedule) =>
            schedule == null ? 0 : schedule.Where(l => !l.Deferred).Select(l => l.InstallmentNo).DefaultIfEmpty(0).Max();

        /// <summary>« échéance 2 sur 3 ».</summary>
        public static string InstalmentOf(int no, int count) => string.Format(L("LoanPlan_InstalmentOf"), no, count);

        /// <summary>« sera retenu sur la paie de janvier 2027 ».</summary>
        public static string WillBeWithheld(int year, int month) => string.Format(L("LoanPlan_WillBeWithheld"), MonthName(year, month));

        /// <summary>« reste dû : 10 000,00 ».</summary>
        public static string StillOwed(decimal amount) => string.Format(L("LoanPlan_StillOwed"), Money(amount));

        /// <summary>The state of one month of the schedule, in words.</summary>
        public static string State(LoanScheduleLine l)
        {
            if (l.Deferred) return L("LoanPlan_StateDeferred");
            if (l.Done) return L(l.ByHand ? "LoanPlan_StateByHand" : "LoanPlan_StateWithheld");
            return L("LoanPlan_StateToCome");
        }
    }
}
