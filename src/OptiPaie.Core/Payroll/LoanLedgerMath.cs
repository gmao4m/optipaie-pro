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

        // -- an instalment postponed by the employer (1.50.0) ----------------------------------------
        // Recorded as a « Postponed » movement of the month it leaves (no payslip, never a balance
        // effect): the month asks nothing, and the amount is carried to the next month exactly like a
        // carry created by the minimum the worker keeps. Undoing it writes the opposite amount.

        /// <summary>Note of the movement that postpones one month's instalment to the next month.</summary>
        public const string DeferralNote = "Échéance reportée au mois suivant (décision de l'employeur)";

        /// <summary>Note of the movement that undoes such a postponement.</summary>
        public const string DeferralUndoNote = "Report de l'échéance annulé (décision de l'employeur)";

        /// <summary>Note of the zero-amount marker linking a postponed month to its payslip (payslip box).</summary>
        public const string DeferralPayslipNote = "Échéance reportée sur ce bulletin";

        /// <summary>True for the movement that postpones (or un-postpones) a month by the employer's decision.</summary>
        public static bool IsDeferral(LoanMovement m) =>
            m != null && m.Kind == LoanMovementKind.Postponed && !m.PayslipId.HasValue && m.Note != null
            && (m.Note.StartsWith(DeferralNote, StringComparison.Ordinal) || m.Note.StartsWith(DeferralUndoNote, StringComparison.Ordinal));

        /// <summary>True for the payslip marker of a postponed month.</summary>
        public static bool IsDeferralMarker(LoanMovement m) =>
            m != null && m.Kind == LoanMovementKind.Postponed && m.Amount == 0m && m.Note != null
            && m.Note.StartsWith(DeferralPayslipNote, StringComparison.Ordinal);

        /// <summary>The amount postponed by the employer for the month (0 when the month is not postponed).</summary>
        public static decimal DeferredFor(IEnumerable<LoanMovement> movements, int year, int month)
        {
            decimal amount = 0m;
            int live = 0;
            if (movements == null) return 0m;
            foreach (LoanMovement m in movements)
            {
                if (!IsDeferral(m) || m.Year != year || m.Month != month) continue;
                if (m.Note.StartsWith(DeferralUndoNote, StringComparison.Ordinal)) { live--; amount += m.Amount; }
                else { live++; amount += m.Amount; }
            }

            return live > 0 ? Math.Max(0m, amount) : 0m;
        }

        /// <summary>True when the employer postponed the month's instalment.</summary>
        public static bool IsDeferred(IEnumerable<LoanMovement> movements, int year, int month)
        {
            int live = 0;
            if (movements == null) return false;
            foreach (LoanMovement m in movements)
            {
                if (!IsDeferral(m) || m.Year != year || m.Month != month) continue;
                live += m.Note.StartsWith(DeferralUndoNote, StringComparison.Ordinal) ? -1 : 1;
            }

            return live > 0;
        }

        /// <summary>1.51.0: what an OLDER program withheld on a payslip after the upgrade without recording
        /// it on the loan (e.g. a month already repaid by hand) - credited from the payslip itself.</summary>
        public const string UnrecordedPayslipNote = "Retenu sur un bulletin d'une ancienne version, sans être enregistré";

        public static bool IsUnrecordedPayslipDeduction(LoanMovement m) =>
            m != null && m.Kind == LoanMovementKind.Deducted && m.Note != null
            && m.Note.StartsWith(UnrecordedPayslipNote, StringComparison.Ordinal);

        /// <summary>Number of instalments still to take for <paramref name="remaining"/> at <paramref name="installment"/> a month.</summary>
        public static int InstallmentsLeft(decimal remaining, decimal installment)
        {
            if (remaining <= 0m || installment <= 0m) return 0;
            return (int)Math.Ceiling(remaining / installment);
        }
    }
}
