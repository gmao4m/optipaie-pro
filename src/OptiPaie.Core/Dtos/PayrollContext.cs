using System.Collections.Generic;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// The complete, self-contained input for one payslip calculation. Built by
    /// services so the engine needs no database or configuration access. Mutable by
    /// design: it is assembled field-by-field before being handed to the engine.
    /// </summary>
    public sealed class PayrollContext
    {
        /// <summary>The payroll period being computed.</summary>
        public PayrollPeriod Period { get; set; }

        /// <summary>The employee's monthly base salary.</summary>
        public decimal BaseSalary { get; set; }

        /// <summary>Days actually worked (for proration of hires/exits/absences).</summary>
        public decimal WorkedDays { get; set; }

        /// <summary>Workable days in the period (the proration denominator).</summary>
        public decimal WorkableDays { get; set; }

        /// <summary>Hours worked (for hour-based elements).</summary>
        public decimal WorkedHours { get; set; }

        /// <summary>
        /// 1.52.0: of the days NOT worked (<see cref="WorkableDays"/> − <see cref="WorkedDays"/>), how many
        /// are unpaid absence. The engine then prints the base salary for the days employed and the absence
        /// as its own line, instead of one prorated base line. The net is the same to the centime. 0 = the
        /// old single prorated line (a hire or exit inside the month is not an absence).
        /// </summary>
        public decimal UnpaidAbsenceDays { get; set; }

        /// <summary>
        /// 1.52.0: an absence amount already known (a saved payslip being corrected feeds its frozen
        /// absence line back). When &gt; 0 it is taken as is, from a base given for the full days.
        /// </summary>
        public decimal UnpaidAbsenceAmount { get; set; }

        /// <summary>The legal/configurable values and rounding policy for this calculation.</summary>
        public LegalSnapshot Legal { get; set; }

        /// <summary>The resolved payroll elements applied this month.</summary>
        public IList<PayrollElementInput> Elements { get; set; } = new List<PayrollElementInput>();

        /// <summary>
        /// Whether the legal deduction rules (CNAS employee + employer, IRG, IRG lissage) run.
        /// Default TRUE = today's behaviour, unchanged to the centime. When false the engine SKIPS
        /// those rules (a gate around them — no formula changes): CNAS and IRG stay 0 and the net is
        /// the gross minus only the user-entered deductions (advances, instalments…).
        /// </summary>
        public bool ApplyLegalDeductions { get; set; } = true;

        /// <summary>
        /// 1.63.0: the employee is « sans contrat » for this month. The service then also sets
        /// <see cref="ApplyLegalDeductions"/> to false (no CNAS, no IRG); the engine reads only that flag.
        /// </summary>
        public bool WithoutContract { get; set; }
    }
}
