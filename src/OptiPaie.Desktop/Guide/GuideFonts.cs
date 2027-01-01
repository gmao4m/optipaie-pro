namespace GuideBook
{
    /// <summary>1.73.0: inside the program, the guide book uses the program's own embedded document fonts.</summary>
    public static class Fonts
    {
        public const string Family = "IBM Plex Sans Arabic";
        public static void Register() => OptiPaie.Desktop.Documents.PdfFonts.Register();
    }
}
