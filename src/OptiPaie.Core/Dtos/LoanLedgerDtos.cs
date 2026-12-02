using System.Collections.Generic;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>One month of a loan's schedule: already withheld (from the ledger) or still to come (projected).</summary>
    public sealed class LoanScheduleLine
    {
        public int Year { get; set; }
        public int Month { get; set; }

        /// <summary>1 = first instalment.</summary>
        public int InstallmentNo { get; set; }

        /// <summary>Withheld (done) or planned (to come).</summary>
        public decimal Amount { get; set; }

        /// <summary>Part of that month's instalment postponed (done months only).</summary>
        public decimal Postponed { get; set; }

        /// <summary>What remains owed after this month.</summary>
        public decimal BalanceAfter { get; set; }

        /// <summary>True when the month is already recorded (withheld on a payslip or repaid by hand).</summary>
        public bool Done { get; set; }

        /// <summary>True when the month was repaid by hand rather than withheld on the payslip.</summary>
        public bool ByHand { get; set; }

        /// <summary>True when the employer postponed this month's instalment to the next month (1.50.0).</summary>
        public bool Deferred { get; set; }
    }

    /// <summary>What ONE payslip did to ONE loan — printed in the payslip's « Prêts et avances » box.</summary>
    public sealed class PayslipLoanLine
    {
        public long LoanId { get; set; }
        public LoanType Type { get; set; }
        public int? InstallmentNo { get; set; }
        public int? InstallmentCount { get; set; }
        public decimal Withheld { get; set; }

        /// <summary>Part of the month's instalment not withheld (net would have gone negative), carried to the next month.</summary>
        public decimal Postponed { get; set; }

        /// <summary>Owed after this payslip.</summary>
        public decimal? BalanceAfter { get; set; }

        /// <summary>The employer postponed this month's instalment to the next month (1.50.0).</summary>
        public bool Deferred { get; set; }
    }

    /// <summary>
    /// 1.51.0 — the result of comparing the loan ledger with the repayment rows the payslips left
    /// (what an OLDER program writes when it is used again after an upgrade).
    /// </summary>
    public sealed class LedgerRepairResult
    {
        /// <summary>Ledger lines added (or that would be added, when only checking).</summary>
        public int Fixes { get; set; }

        /// <summary>Loans concerned.</summary>
        public int LoansConcerned { get; set; }

        /// <summary>What is still owed over the loans concerned, before and after the repair.</summary>
        public decimal OwedBefore { get; set; }
        public decimal OwedAfter { get; set; }

        /// <summary>One line per fix, for the journal (never shown as such on screen).</summary>
        public System.Collections.Generic.List<string> Lines { get; set; } = new System.Collections.Generic.List<string>();

        public bool Applied { get; set; }
    }

    /// <summary>What one loan asks of one month's payroll (before the cap).</summary>
    public sealed class LoanDue
    {
        public long LoanId { get; set; }
        public LoanType Type { get; set; }
        public decimal Installment { get; set; }

        /// <summary>Carried from a month where the net could not take it all.</summary>
        public decimal Carry { get; set; }

        /// <summary>Instalment + carry, capped at what is still owed.</summary>
        public decimal Due { get; set; }

        public decimal Outstanding { get; set; }

        /// <summary>The number this deduction will have (1 = first).</summary>
        public int InstallmentNo { get; set; }

        /// <summary>True when the month was already repaid by hand: nothing is withheld on the payslip.</summary>
        public bool RepaidByHand { get; set; }

        /// <summary>True when the employer postponed this month's instalment to the next month (1.50.0):
        /// <see cref="Due"/> is 0 and <see cref="WouldBeDue"/> says what the month would have asked.</summary>
        public bool Deferred { get; set; }

        /// <summary>What the month asks when it is NOT postponed (equals <see cref="Due"/> otherwise).</summary>
        public decimal WouldBeDue { get; set; }

        /// <summary>Total number of instalments as of this month (for « échéance 2 / 5 »).</summary>
        public int InstallmentCount { get; set; }

        public long EmployeeId { get; set; }
    }

    /// <summary>What the end-of-service document did to the leaver's loans and advances.</summary>
    public sealed class ExitLoanSettlement
    {
        /// <summary>Still owed before the end-of-service amount was used.</summary>
        public decimal OutstandingBefore { get; set; }

        /// <summary>Taken from the end-of-service amount.</summary>
        public decimal Withheld { get; set; }

        /// <summary>Not covered by the end-of-service amount: the loan is closed, the rest is owed by the employee outside payroll.</summary>
        public decimal NotCovered { get; set; }

        /// <summary>True when this settlement had already been recorded (a reprint): nothing new was written.</summary>
        public bool AlreadyRecorded { get; set; }

        public List<ExitLoanLine> Lines { get; } = new List<ExitLoanLine>();
    }

    public sealed class ExitLoanLine
    {
        public long LoanId { get; set; }
        public LoanType Type { get; set; }
        public decimal Outstanding { get; set; }
        public decimal Withheld { get; set; }
        public decimal NotCovered { get; set; }
    }

    /// <summary>The proof that the ledger, the repayment lock rows and the payslips agree, loan by loan and payslip by payslip.</summary>
    public sealed class LoanLedgerCheck
    {
        public decimal TotalGranted { get; set; }
        public decimal TotalDeductedOnPayslips { get; set; }
        public decimal TotalRepaidByHand { get; set; }
        public decimal TotalTakenAtExit { get; set; }
        public decimal TotalWrittenOff { get; set; }
        public decimal TotalRemaining { get; set; }

        /// <summary>Sum of every « Remboursement prêt » / « Retenue sur avance » line of the company's live payslips.</summary>
        public decimal TotalOnLivePayslips { get; set; }

        /// <summary>One line per disagreement, in plain words. Empty = everything closes to the dinar.</summary>
        public List<string> Problems { get; } = new List<string>();

        public bool Closes => Problems.Count == 0;
    }
}
