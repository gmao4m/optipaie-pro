using System;
using System.Collections.Generic;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>The paid hours of one employee for one month, by rate category (from attendance).</summary>
    public sealed class PaidHours
    {
        /// <summary>Overtime on a normal working day, worked during the day.</summary>
        public decimal OvertimeHours { get; set; }

        /// <summary>Overtime on a normal working day, worked at night.</summary>
        public decimal NightOvertimeHours { get; set; }

        /// <summary>Hours worked on the weekly rest day.</summary>
        public decimal RestDayHours { get; set; }

        /// <summary>Hours worked on a public holiday.</summary>
        public decimal HolidayHours { get; set; }

        public bool IsEmpty => OvertimeHours <= 0m && NightOvertimeHours <= 0m && RestDayHours <= 0m && HolidayHours <= 0m;
    }

    /// <summary>A plain sentence, in French and Arabic, naming the employee and the reason.</summary>
    public sealed class PayrollNotice
    {
        public PayrollNotice(string fr, string ar)
        {
            Fr = fr ?? string.Empty;
            Ar = ar ?? string.Empty;
        }

        public string Fr { get; }
        public string Ar { get; }

        /// <summary>Both languages on one line: "French · Arabic".</summary>
        public string Both => string.IsNullOrEmpty(Ar) ? Fr : Fr + " · " + Ar;

        public override string ToString() => Both;
    }

    /// <summary>What a resolved line is, so the worksheet can present it (never used by the engine).</summary>
    public enum StandingLineKind
    {
        /// <summary>A prime set on the employee that comes back every month.</summary>
        Standing = 1,

        /// <summary>Paid hours from attendance (overtime, night, rest day, holiday).</summary>
        Hours = 2
    }

    /// <summary>One line the payroll adds by itself this month, with what the worksheet shows for it.</summary>
    public sealed class StandingPayLine
    {
        public StandingLineKind Kind { get; set; }

        /// <summary>The exact entry the engine receives (the month run and the worksheet send the same).</summary>
        public PayrollElementEntry Entry { get; set; }

        public long ElementId { get; set; }
        public string LabelFr { get; set; }
        public string LabelAr { get; set; }
        public bool IsGain { get; set; }

        /// <summary>The worksheet "Base" column (amount, base salary, days or hours).</summary>
        public decimal DisplayBase { get; set; }

        /// <summary>The worksheet "Taux" column ("15%", "161.29", "461.56" or empty).</summary>
        public string DisplayTaux { get; set; }
    }

    /// <summary>Everything the payroll adds by itself for one employee and month, plus what it could not apply.</summary>
    public sealed class StandingPayResolution
    {
        public List<StandingPayLine> Lines { get; } = new List<StandingPayLine>();
        public List<PayrollNotice> Notices { get; } = new List<PayrollNotice>();

        /// <summary>Rest-day / holiday days compensated by recovery instead of pay (company option).</summary>
        public decimal RecoveryDaysEarned { get; set; }
    }

    /// <summary>One prime of the catalog, as listed on the "Primes" screen.</summary>
    public sealed class StandingElementSummary
    {
        public long ElementId { get; set; }
        public string NameFr { get; set; }
        public string NameAr { get; set; }
        public int AssignedCount { get; set; }
        public bool Prorates { get; set; }
        public bool ProratesByDefault { get; set; }
        public ElementPeriodicity Periodicity { get; set; }
    }

    /// <summary>One employee on the "Primes" screen for the selected prime.</summary>
    public sealed class StandingAssignmentRow
    {
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public string Department { get; set; }
        public decimal BaseSalary { get; set; }

        /// <summary>The standing assignment of the selected prime, or null when the employee does not have it.</summary>
        public long? AssignmentId { get; set; }
        public StandingValueMode? Mode { get; set; }
        public decimal? Amount { get; set; }
        public decimal? Percent { get; set; }
        public DateTime? StartMonth { get; set; }
        public DateTime? EndMonth { get; set; }
    }

    /// <summary>A value typed by the user: "5000" (DA) or "15%" (of the base salary).</summary>
    public sealed class StandingValue
    {
        public StandingValueMode Mode { get; set; }
        public decimal Value { get; set; }
    }
}
