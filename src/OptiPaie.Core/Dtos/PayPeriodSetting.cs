using System;
using System.Collections.Generic;
using OptiPaie.Core.Payroll;

namespace OptiPaie.Core.Dtos
{
    /// <summary>« Période de paie » as the user chooses it (1.67.0).</summary>
    public sealed class PayPeriodChoice
    {
        /// <summary>1 = calendar month; 15 = from the 15th to the 14th of the next month.</summary>
        public int StartDay { get; set; } = 1;

        /// <summary>The payslip is declared in the month its period starts in (else the month it ends in).</summary>
        public bool InStartMonth { get; set; }

        /// <summary>The first month paid the new way.</summary>
        public int FromYear { get; set; }
        public int FromMonth { get; set; }

        public bool IsCalendar => StartDay <= 1;
    }

    public sealed class PayPeriodStart
    {
        public int Year { get; set; }
        public int Month { get; set; }

        /// <summary>This month already has saved payslips: choosing it is refused in words.</summary>
        public bool AlreadyPaid { get; set; }

        /// <summary>No payslip was ever saved: the new period simply applies, with no month in between.</summary>
        public bool FromTheStart { get; set; }
    }

    /// <summary>What a change of period does, shown before it is saved.</summary>
    public sealed class PayPeriodSwitch
    {
        /// <summary>Null = allowed.</summary>
        public PayrollNotice Refusal { get; set; }

        public PayWindow Last { get; set; }
        public bool LastPaid { get; set; }
        public PayWindow First { get; set; }
        public PayWindow Next { get; set; }
        public bool FromTheStart { get; set; }

        /// <summary>Months before the change that still have to be paid, the old way.</summary>
        public List<PayWindow> StillToPay { get; } = new List<PayWindow>();

        /// <summary>Counted day by day over the three periods: every day is in exactly one of them.</summary>
        public int DaysCounted { get; set; }
        public int DaysTwice { get; set; }
        public int DaysMissing { get; set; }
    }
}
