using System;

namespace OptiPaie.Desktop.Common
{
    /// <summary>
    /// Where every « Enregistrer » window of the program opens: the user's Documents folder. Windows
    /// otherwise reopens the last folder any program used, so a printed payslip could land in a USB key
    /// or a download folder without the user noticing (guide-book fault 13). The user can still pick
    /// any other folder in the window.
    /// </summary>
    public static class SaveFolder
    {
        public static string Default
        {
            get
            {
                try { return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments); }
                catch (Exception) { return string.Empty; }
            }
        }
    }
}
