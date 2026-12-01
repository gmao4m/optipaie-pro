using System;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// An employee's starting leave position, typed once when a company starts using the program
    /// (migration 0047). <see cref="Days"/> is the remaining annual leave at the END of
    /// <see cref="AsOfDate"/>; from the next day on the program accrues on top of it.
    /// <see cref="SouthExtraDays"/> overrides the company's southern-wilaya extra days for this employee.
    /// </summary>
    public sealed class LeaveOpeningBalance : EntityBase
    {
        public long EmployeeId { get; set; }
        public DateTime? AsOfDate { get; set; }
        public decimal? Days { get; set; }
        public decimal? SouthExtraDays { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public bool IsDeleted { get; set; }

        /// <summary>True when the row carries an opening balance (not only a southern override).</summary>
        public bool HasOpening => AsOfDate.HasValue && Days.HasValue;
    }

    /// <summary>
    /// What the month's leave did to one payslip, frozen when the payslip is saved (migration 0047).
    /// Display data only: it never enters any payslip figure.
    /// </summary>
    public sealed class PayslipLeaveDay : EntityBase
    {
        public const int KindLeave = 1;
        public const int KindRecoveryEarned = 2;

        public long PayslipId { get; set; }
        public int Kind { get; set; } = KindLeave;
        public long? LeaveTypeId { get; set; }
        public string LabelFr { get; set; }
        public string LabelAr { get; set; }

        /// <summary>Who pays (1 employer, 2 CNAS, 3 unpaid); null for a recovery credit.</summary>
        public int? Category { get; set; }

        public decimal Days { get; set; }

        /// <summary>The part of the base salary the engine withheld for these days (unpaid, or CNAS
        /// when the company suspends the salary). Null / 0 = salary maintained.</summary>
        public decimal? WithheldAmount { get; set; }
    }
}
