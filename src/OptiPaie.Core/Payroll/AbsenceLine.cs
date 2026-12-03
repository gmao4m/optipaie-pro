using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Payroll
{
    /// <summary>
    /// 1.52.0: the payslip line « Absence non rémunérée »: the unpaid days and their amount, under a base
    /// salary line that keeps the full base. It is a deduction INSIDE the gross (it lowers the gross, the
    /// CNAS base and the taxable base exactly as the old prorated base did), so the net is unchanged.
    /// One place names it, so every reader (payslip, correction, leave lines) recognises it.
    /// </summary>
    public static class AbsenceLine
    {
        public const string LabelFr = "Absence non rémunérée";
        public const string LabelAr = "غياب غير مدفوع الأجر";

        /// <summary>True for the absence line: no catalogue element, a deduction, this label.</summary>
        public static bool Is(long? elementId, string labelFr, ElementType type)
        {
            return (!elementId.HasValue || elementId.Value == 0)
                   && type == ElementType.Deduction
                   && string.Equals(labelFr, LabelFr, System.StringComparison.Ordinal);
        }
    }
}
