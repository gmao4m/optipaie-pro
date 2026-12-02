using System;
using System.Collections.Generic;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Payroll
{
    /// <summary>The totals of one loan (or of many), computed from the ledger and nothing else.</summary>
    public sealed class LoanLedgerTotals
    {
        /// <summary>Granted plus every adjustment of the amount granted.</summary>
        public decimal Granted { get; set; }

        /// <summary>Withheld on payslips, net of the deductions undone with their payslip.</summary>
        public decimal DeductedOnPayslips { get; set; }

        /// <summary>Repaid by hand, net of the hand repayments removed.</summary>
        public decimal RepaidByHand { get; set; }

        /// <summary>Withheld from a leaver's end-of-service amount.</summary>
        public decimal TakenAtExit { get; set; }

        /// <summary>The rest written off when a loan was cancelled.</summary>
        public decimal WrittenOff { get; set; }

        /// <summary>Instalment parts postponed because the net would have gone negative (information).</summary>
        public decimal Postponed { get; set; }

        /// <summary>Everything recovered: payslips + by hand + end-of-service amount.</summary>
        public decimal Recovered => DeductedOnPayslips + RepaidByHand + TakenAtExit;

        /// <summary>What the employee still owes: Granted − Recovered − WrittenOff.</summary>
        public decimal Remaining => Granted - Recovered - WrittenOff;
    }

    /// <summary>
    /// The one balance calculation of the loan ledger. Every screen, report and payroll decision reads
    /// the balance through here, so the balance can never drift away from the movements.
    /// </summary>
    public static class LoanLedgerMath
    {
        public static LoanLedgerTotals Totals(IEnumerable<LoanMovement> movements)
        {
            var t = new LoanLedgerTotals();
            if (movements == null) return t;
            foreach (LoanMovement m in movements)
            {
                switch (m.Kind)
                {
                    case LoanMovementKind.Granted: t.Granted += m.Amount; break;
                    case LoanMovementKind.Adjusted: t.Granted += m.Amount; break;
                    case LoanMovementKind.Deducted: t.DeductedOnPayslips += m.Amount; break;
                    case LoanMovementKind.Reversed: t.DeductedOnPayslips -= m.Amount; break;
                    case LoanMovementKind.ManualRepayment: t.RepaidByHand += m.Amount; break;
                    case LoanMovementKind.ManualRemoved: t.RepaidByHand -= m.Amount; break;
                    case LoanMovementKind.ExitSettlement: t.TakenAtExit += m.Amount; break;
                    case LoanMovementKind.Cancelled: t.WrittenOff += m.Amount; break;
                    case LoanMovementKind.Postponed: t.Postponed += m.Amount; break;
                }
            }

            return t;
        }

        /// <summary>The effect of one movement on what is still owed (+ owes more, − owes less).</summary>
        public static decimal Effect(LoanMovement m)
        {
            switch (m.Kind)
            {
                case LoanMovementKind.Granted:
                case LoanMovementKind.Adjusted:
                case LoanMovementKind.Reversed:
                case LoanMovementKind.ManualRemoved:
                    return m.Amount;
                case LoanMovementKind.Deducted:
                case LoanMovementKind.ManualRepayment:
                case LoanMovementKind.ExitSettlement:
                case LoanMovementKind.Cancelled:
                    return -m.Amount;
                default:
                    return 0m;
            }
        }

        /// <summary>Number of instalments still to take for <paramref name="remaining"/> at <paramref name="installment"/> a month.</summary>
        public static int InstallmentsLeft(decimal remaining, decimal installment)
        {
            if (remaining <= 0m || installment <= 0m) return 0;
            return (int)Math.Ceiling(remaining / installment);
        }
    }
}
