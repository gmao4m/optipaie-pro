using System;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Builds the executive dashboard snapshot by aggregating every HR module. Purely
    /// read-only; it consumes the other services and never modifies data or payroll.
    /// </summary>
    public interface IDashboardService
    {
        /// <summary>
        /// Aggregates the snapshot for ONE company. <paramref name="companyId"/> is MANDATORY
        /// (throws for &lt;= 0) — the dashboard is strictly single-company, never an all-companies
        /// total. <paramref name="expiryWindowDays"/> is the horizon for "expiring soon".
        /// </summary>
        DashboardSnapshot Build(long companyId, int expiryWindowDays = 30);

        /// <summary>
        /// The complete dashboard payload for ONE company in a single call (<paramref name="companyId"/>
        /// MANDATORY, throws for &lt;= 0): payroll mass + trend, every module KPI, the workforce
        /// analytics and the approval/deadline queues. Computed from one employee load plus SQL
        /// aggregates (no N+1); designed to run off the UI thread. Flow figures span
        /// [<paramref name="periodStart"/>, <paramref name="periodEnd"/>]; state figures are at today.
        /// </summary>
        DashboardOverview BuildOverview(long companyId, DateTime periodStart, DateTime periodEnd, int expiryWindowDays = 30, RetirementPolicy retirement = null);

        /// <summary>
        /// 1.52.0: the same board for ONE MONTH: the payroll figures come from that month's saved payslips
        /// (null = the latest month that has any), the flow figures cover that month, and the « what is going
        /// on » lines are filled.
        /// </summary>
        DashboardOverview BuildMonth(long companyId, int? year, int? month, int expiryWindowDays = 30, RetirementPolicy retirement = null);

        /// <summary>
        /// Workforce (effectif) analytics for ONE company (<paramref name="companyId"/> MANDATORY, throws
        /// for &lt;= 0). State figures are at today; entries/exits/turnover span
        /// [<paramref name="periodStart"/>, <paramref name="periodEnd"/>]. Read-only; never touches payroll.
        /// </summary>
        WorkforceAnalytics BuildWorkforce(long companyId, DateTime periodStart, DateTime periodEnd);
    }
}
