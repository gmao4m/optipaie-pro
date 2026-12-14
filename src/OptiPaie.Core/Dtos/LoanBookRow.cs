using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// 1.64.0 (speed): one loan of the « Prêts &amp; avances » screen with everything the screen shows —
    /// the loan, its position, its repayments and its schedule — read for the whole company at once.
    /// Each part is exactly what <c>Get</c>, <c>GetSummary</c>, <c>GetRepayments</c> and <c>GetSchedule</c> return.
    /// </summary>
    public sealed class LoanBookRow
    {
        public Loan Loan { get; set; }
        public LoanSummary Summary { get; set; }
        public IReadOnlyList<LoanRepayment> Repayments { get; set; }
        public IReadOnlyList<LoanScheduleLine> Schedule { get; set; }
    }
}
