using System;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// One line of the loan/advance ledger (migration 0048) — granted, deducted, postponed, reversed,
    /// adjusted, cancelled, settled, repaid by hand. Append-only: a movement is never edited or deleted.
    /// The balance of a loan is computed from its movements, never stored.
    /// </summary>
    public sealed class LoanMovement
    {
        public long Id { get; set; }

        public long LoanId { get; set; }

        public long EmployeeId { get; set; }

        public LoanMovementKind Kind { get; set; }

        /// <summary>The payroll period the movement belongs to (null when it has none, e.g. an edit).</summary>
        public int? Year { get; set; }

        public int? Month { get; set; }

        /// <summary>Always positive, except <see cref="LoanMovementKind.Adjusted"/> (new − old).</summary>
        public decimal Amount { get; set; }

        /// <summary>The payslip the movement belongs to (deducted, postponed, reversed).</summary>
        public long? PayslipId { get; set; }

        /// <summary>For a deduction: its number in the loan's schedule (1 = first). Null for history taken over.</summary>
        public int? InstallmentNo { get; set; }

        /// <summary>For a deduction: the number of instalments the schedule had at that moment (taken + still to take).</summary>
        public int? InstallmentCount { get; set; }

        /// <summary>What the employee still owed right after this movement. Null for history taken over.</summary>
        public decimal? BalanceAfter { get; set; }

        public string Note { get; set; }

        public DateTime CreatedAtUtc { get; set; }
    }
}
