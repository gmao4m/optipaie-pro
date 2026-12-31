using System;
using System.Windows.Input;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.Common
{
    /// <summary>
    /// 1.72.0 — lets two screens that do one job show the same tab bar (« Prêts & avances » | « Suivi des avances »,
    /// « Déclarations CNAS » | « ATS / DRT »). Each tab simply opens the existing menu entry through the shell's own
    /// navigation, with its own role check. The menu itself is not touched.
    /// </summary>
    public static class ShellNav
    {
        /// <summary>Set by the shell: opens a menu entry by its key (same path as a click in the menu).</summary>
        public static Action<string> Navigate { get; set; }

        /// <summary>Set by the shell: whether the current role may open that entry (same rule that shows it in the menu).</summary>
        public static Func<string, bool> CanOpen { get; set; }

        public static ICommand Go { get; } = new RelayCommand(p => Navigate?.Invoke(p as string));

        public static bool LoansAllowed => Allowed("loans");
        public static bool LoansReportAllowed => Allowed("loansreport");
        public static bool CnasAllowed => Allowed("cnas");
        public static bool AttestationsAllowed => Allowed("attestations");

        // Read while the screen is built. A failed role read must never stop the screen from opening: the tab is
        // only a shortcut, and the shell's own Navigate still checks the role before it opens anything.
        private static bool Allowed(string key)
        {
            try { return CanOpen?.Invoke(key) ?? true; }
            catch (Exception) { return true; }
        }
    }
}
