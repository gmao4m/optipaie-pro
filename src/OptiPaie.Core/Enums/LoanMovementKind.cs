namespace OptiPaie.Core.Enums
{
    /// <summary>
    /// One movement of the loan/advance ledger (migration 0048). The ledger is append-only: nothing
    /// is ever edited or removed; an undo is a new movement. The balance is computed from it
    /// (see <see cref="OptiPaie.Core.Payroll.LoanLedgerMath"/>).
    /// Effect on what the employee still owes:
    ///   Granted +, Adjusted ± (signed amount), Deducted −, ManualRepayment −,
    ///   Reversed + (a payslip deduction undone with its payslip), ManualRemoved + (a hand repayment
    ///   removed), ExitSettlement − (taken from the end-of-service amount), Cancelled − (the rest
    ///   written off), Postponed 0 and Settled 0 (information only).
    /// </summary>
    public enum LoanMovementKind
    {
        /// <summary>The loan or advance was granted (amount = principal).</summary>
        Granted = 1,

        /// <summary>An instalment withheld on a payslip (amount = what the payslip withheld).</summary>
        Deducted = 2,

        /// <summary>Part of the month's instalment NOT withheld because the net would have gone
        /// negative; it stays owed and is taken in the following months (amount = the part postponed).</summary>
        Postponed = 3,

        /// <summary>A payslip deduction undone because its payslip was deleted or corrected.</summary>
        Reversed = 4,

        /// <summary>The amount granted was changed (amount = new − old, signed).</summary>
        Adjusted = 5,

        /// <summary>The rest was written off when the loan was cancelled (amount = rest).</summary>
        Cancelled = 6,

        /// <summary>The loan reached zero (information).</summary>
        Settled = 7,

        /// <summary>A repayment the employee made by hand, outside the payslip (amount = paid).</summary>
        ManualRepayment = 8,

        /// <summary>A hand repayment removed (amount = the repayment removed).</summary>
        ManualRemoved = 9,

        /// <summary>Withheld from the leaver's end-of-service amount (solde de tout compte).</summary>
        ExitSettlement = 10
    }
}
