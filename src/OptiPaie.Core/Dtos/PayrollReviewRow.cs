using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// One row of the pre-run review the user confirms before any payslip is issued: what the
    /// attendance means for this employee's pay this month, and the basis/divisor used. "Only
    /// unjustified absence (and half of a half-day) reduces pay" is exactly what <see cref="Deduction"/>
    /// reflects. A company with no attendance for the employee shows <see cref="NoAttendance"/> plainly.
    /// </summary>
    public sealed class PayrollReviewRow
    {
        public long EmployeeId { get; set; }
        public string Employee { get; set; }

        /// <summary>Days due = the divisor (month days, 30, or the calendar's workable days).</summary>
        public decimal DaysDue { get; set; }

        public decimal Worked { get; set; }

        /// <summary>Unjustified absence days (reduce pay).</summary>
        public decimal Absent { get; set; }

        /// <summary>Approved leave + justified absence (do NOT reduce pay).</summary>
        public decimal Leave { get; set; }

        /// <summary>Half days (each reduces pay by 0.5).</summary>
        public decimal Half { get; set; }

        /// <summary>The pay reduction = base × (unjustified absence + half of the half-days) ÷ divisor.</summary>
        public decimal Deduction { get; set; }

        public ProrationBasis Basis { get; set; }
        public decimal Divisor { get; set; }

        /// <summary>True when the employee has NO attendance record this month (full month, said plainly, not silently).</summary>
        public bool NoAttendance { get; set; }

        /// <summary>
        /// The employee's only records this month are hours entries (overtime / a rest day or holiday
        /// worked, 1.46). That is not "the company keeps attendance": it never triggers the review on
        /// its own, so entering a guard's Friday does not add a confirmation step to the month run.
        /// </summary>
        public bool HoursOnly { get; set; }

        /// <summary>
        /// True when this row is worth stopping the run for: a number would actually change the
        /// payslip (unjustified absence or a half day → a deduction), or attendance is missing for
        /// the employee. A clean, fully-present month is NOT noteworthy — the run goes straight
        /// through rather than showing a table of zeros.
        /// </summary>
        public bool Noteworthy => NoAttendance || Absent > 0m || Half > 0m || Deduction > 0m;
    }
}
