namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.61.2: the month names of the on-screen month lists. In Arabic they are the Algerian names
    /// (as on Algerian calendars and pay slips); in French the screen keeps the name it already had.
    /// Printed documents are not concerned: they keep their own wording.
    /// </summary>
    public static class UiMonths
    {
        private static readonly string[] Arabic =
            { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        /// <summary>The month's name for the current screen language; <paramref name="french"/> when the screen is not in Arabic.</summary>
        public static string Name(int month, string french) =>
            TranslationSource.Instance.IsRightToLeft && month >= 1 && month <= 12 ? Arabic[month - 1] : french;
    }
}
