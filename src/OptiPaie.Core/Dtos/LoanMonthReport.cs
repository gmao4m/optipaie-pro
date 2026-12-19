using System;
using System.Collections.Generic;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// 1.50.0 — the month's loans and advances in three figures and one table. Every figure is the
    /// total of its column: <see cref="GrantedThisMonth"/> = Σ rows.Granted, <see cref="RepaidThisMonth"/>
    /// = Σ rows.Repaid, <see cref="OwedToday"/> = Σ rows.Owed (the whole company, all rows).
    /// </summary>
    public sealed class LoanMonthReport
    {
        public long CompanyId { get; set; }
        public string CompanyName { get; set; }
        public string CompanyNameAr { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public DateTime AsOf { get; set; }

        /// <summary>1. Advances and loans whose FIRST DEDUCTION is this month (amount granted, changes of amount included).</summary>
        public decimal GrantedThisMonth { get; set; }

        /// <summary>2. Repaid this month: payslips + cash + end-of-service amounts.</summary>
        public decimal RepaidThisMonth => RepaidOnPayslips + RepaidByHand + RepaidAtExit;

        public decimal RepaidOnPayslips { get; set; }
        public decimal RepaidByHand { get; set; }
        public decimal RepaidAtExit { get; set; }

        /// <summary>3. Still owed today by the whole company.</summary>
        public decimal OwedToday { get; set; }

        public List<LoanMonthReportRow> Rows { get; set; } = new List<LoanMonthReportRow>();
    }

    /// <summary>One employee in the report (all of the employee's loans and advances together).</summary>
    public sealed class LoanMonthReportRow
    {
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public decimal Granted { get; set; }
        public decimal Repaid { get; set; }
        public decimal Owed { get; set; }
        public int? NextYear { get; set; }
        public int? NextMonth { get; set; }
        public decimal NextAmount { get; set; }

        /// <summary>Still something owed (the « open » filter); otherwise « closed ».</summary>
        public bool IsOpen => Owed > 0m;
    }
}
