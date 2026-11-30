namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// Assignment of a <see cref="PayrollElement"/> to an <see cref="Employee"/>,
    /// with employee-specific values that override the element defaults.
    /// </summary>
    public sealed class EmployeeElement : EntityBase
    {
        /// <summary>Foreign key to the employee.</summary>
        public long EmployeeId { get; set; }

        /// <summary>Foreign key to the payroll element.</summary>
        public long ElementId { get; set; }

        /// <summary>Overriding fixed amount. Null falls back to the element default.</summary>
        public decimal? Amount { get; set; }

        /// <summary>Overriding rate/percentage. Null falls back to the element default.</summary>
        public decimal? Rate { get; set; }

        /// <summary>Overriding quantity. Null falls back to the element default.</summary>
        public decimal? Quantity { get; set; }

        /// <summary>Overriding unit price. Null falls back to the element default.</summary>
        public decimal? UnitPrice { get; set; }

        /// <summary>Whether this assignment is currently active.</summary>
        public bool IsActive { get; set; }

        /// <summary>
        /// How the standing value is read. Null = an assignment written before 1.46 (paid exactly as
        /// before: <see cref="Amount"/> as a fixed amount, never prorated). Set on every new assignment.
        /// </summary>
        public OptiPaie.Core.Enums.StandingValueMode? Mode { get; set; }

        /// <summary>First month it applies (first day of that month). Null = from the start.</summary>
        public System.DateTime? StartMonth { get; set; }

        /// <summary>Last month it applies (first day of that month). Null = no end.</summary>
        public System.DateTime? EndMonth { get; set; }

        public System.DateTime? UpdatedAtUtc { get; set; }

        /// <summary>True when the assignment applies to the given month (start/end months inclusive).</summary>
        public bool AppliesTo(int year, int month)
        {
            var m = new System.DateTime(year, month, 1);
            if (StartMonth.HasValue && m < new System.DateTime(StartMonth.Value.Year, StartMonth.Value.Month, 1)) return false;
            if (EndMonth.HasValue && m > new System.DateTime(EndMonth.Value.Year, EndMonth.Value.Month, 1)) return false;
            return true;
        }
    }
}
