using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// The resolved proration for one employee/month under the company's basis: the worked and
    /// workable days the engine receives, the basis and divisor used (for the review table), and the
    /// days that reduce pay. For the default basis (<see cref="ProrationBasis.MonthDays"/>) this
    /// reproduces the product's historical computation exactly.
    /// </summary>
    public sealed class ProrationResult
    {
        public decimal WorkedDays { get; set; }
        public decimal WorkableDays { get; set; }
        public ProrationBasis Basis { get; set; }

        /// <summary>The divisor the deduction uses (= WorkableDays): month days, 30, or workable days.</summary>
        public decimal Divisor { get; set; }

        /// <summary>Days that reduce pay = unjustified absence + half of the half-days. Nothing else.</summary>
        public decimal DeductibleDays { get; set; }

        /// <summary>False when the employee has no attendance record for the month (then full month, said plainly).</summary>
        public bool HasAttendance { get; set; }

        /// <summary>True when the employee was hired after the 1st or left before the month's last day.</summary>
        public bool IsPartialMonth { get; set; }

        /// <summary>1.67.0: days beyond a full period, in the first period after a change of « Période de paie »; paid at
        /// the same daily rate on a line of their own. 0 in every other month.</summary>
        public decimal ExtraDays { get; set; }

        /// <summary>1.67.0: the days this pay month covers (the calendar month unless the company chose otherwise).</summary>
        public OptiPaie.Core.Payroll.PayWindow Window { get; set; }

        /// <summary>First day employed in the month (the 1st for a full month).</summary>
        public System.DateTime? EmployedFrom { get; set; }

        /// <summary>Last day employed in the month (the last day for a full month).</summary>
        public System.DateTime? EmployedTo { get; set; }
    }
}
