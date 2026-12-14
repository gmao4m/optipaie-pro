namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.64.0: ONE currency word per language on the screens - « DA » in French, « دج » in Arabic (the Arabic texts
    /// already said « دج »; the amounts built in code said « DA »). Printed documents keep their own wording.
    /// </summary>
    public static class UiMoney
    {
        public static string Da => TranslationSource.Instance.IsRightToLeft ? "دج" : "DA";
    }

    /// <summary>
    /// 1.64.0: the arrow between two values (from → to) on a line that follows the screen's direction: « → » in
    /// French, « ← » in Arabic, so it always points from the first value read to the next one.
    /// Lines forced left-to-right (some date ranges) keep « → ».
    /// </summary>
    public static class UiArrow
    {
        public static string Between => TranslationSource.Instance.IsRightToLeft ? " ← " : " → ";
    }
}
