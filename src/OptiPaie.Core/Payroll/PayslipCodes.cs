using System;

namespace OptiPaie.Core.Payroll
{
    /// <summary>
    /// The two automatic loan-recovery lines of a payslip (1.48). An advance on salary is printed as
    /// what it is — « Retenue sur avance » — and a loan instalment as « Remboursement prêt ». Every
    /// place that recognises a recovery line (loan schedule, correction, deletion) matches BOTH.
    /// </summary>
    public static class LoanLines
    {
        public const string LoanLabel = "Remboursement prêt";
        public const string AdvanceLabel = "Retenue sur avance";

        public static bool IsAdvance(string labelFr) => string.Equals(labelFr, AdvanceLabel, StringComparison.Ordinal);

        /// <summary>True for an automatic loan or advance recovery line.</summary>
        public static bool IsRecovery(string labelFr) =>
            string.Equals(labelFr, LoanLabel, StringComparison.Ordinal) ||
            string.Equals(labelFr, AdvanceLabel, StringComparison.Ordinal);
    }

    /// <summary>
    /// The code printed in the payslip's Code column (1.48): stable per rubrique, month after month.
    ///   1000 base salary · 1xxx a catalogue gain (1000 + element id) · 2xxx a catalogue deduction
    ///   19xx paid hours · 2900 loan · 2901 advance · 3001 CNAS · 3002 IRG · 3003 CACOBATPH.
    /// A free line typed on the worksheet has no code.
    /// </summary>
    public static class PayslipCodes
    {
        public const string Cnas = "3001";
        public const string Irg = "3002";
        public const string Cacobatph = "3003";

        public static string For(long? elementId, string labelFr, bool gain, bool isBase)
        {
            if (isBase) return "1000";
            if (elementId.HasValue && elementId.Value > 0)
                return ((gain ? 1000L : 2000L) + elementId.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string l = labelFr ?? string.Empty;
            if (string.Equals(l, LoanLines.LoanLabel, StringComparison.Ordinal)) return "2900";
            if (string.Equals(l, LoanLines.AdvanceLabel, StringComparison.Ordinal)) return "2901";
            if (l.StartsWith("Heures supplémentaires", StringComparison.Ordinal)) return "1901";
            if (l.StartsWith("Heures sup. de nuit", StringComparison.Ordinal)) return "1902";
            if (l.StartsWith("Jour de repos travaillé", StringComparison.Ordinal)) return "1903";
            if (l.StartsWith("Jour férié travaillé", StringComparison.Ordinal)) return "1904";
            return string.Empty;
        }
    }
}
