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

        public static bool LoansAllowed => CanOpen?.Invoke("loans") ?? true;
        public static bool LoansReportAllowed => CanOpen?.Invoke("loansreport") ?? true;
        public static bool CnasAllowed => CanOpen?.Invoke("cnas") ?? true;
        public static bool AttestationsAllowed => CanOpen?.Invoke("attestations") ?? true;
    }
}
