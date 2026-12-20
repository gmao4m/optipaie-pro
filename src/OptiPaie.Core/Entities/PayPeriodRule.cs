using System;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// 1.67.0 « Période de paie »: how a company's pay months are cut, from a month, forward only. A company with no
    /// rule pays by calendar month.
    /// </summary>
    public sealed class PayPeriodRule : EntityBase
    {
        public long CompanyId { get; set; }
        public int FromYear { get; set; }
        public int FromMonth { get; set; }

        /// <summary>1 = the calendar month; 15 = from the 15th to the 14th of the next month (2 to 28).</summary>
        public int StartDay { get; set; } = 1;

        /// <summary>False = the payslip belongs to the month its period ENDS in (default); true = to the month it STARTS in.</summary>
        public bool InStartMonth { get; set; }

        public string CreatedBy { get; set; }
    }
}
