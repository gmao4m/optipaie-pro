using System;
using System.Diagnostics;

namespace OptiPaie.Desktop.Common
{
    /// <summary>
    /// 1.72.0 — the ONE place where the program hands a file (a PDF, an Excel file, a folder, a web page) to Windows
    /// to open or print. Same behaviour as before at every call site (UseShellExecute, errors thrown to the caller).
    /// <see cref="Hook"/> lets a test record the request instead of opening anything, so a test that presses every
    /// button never opens a PDF in the owner's viewer and never sends a page to the printer.
    /// </summary>
    public static class ShellOpen
    {
        /// <summary>Tests only: when set, called instead of Windows; the file is not opened.</summary>
        public static Action<string, string> Hook { get; set; }

        public static void Start(string path, string verb = null)
        {
            if (Hook != null) { Hook(path, verb); return; }
            var info = new ProcessStartInfo(path) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(verb)) info.Verb = verb;
            Process.Start(info);
        }
    }
}
