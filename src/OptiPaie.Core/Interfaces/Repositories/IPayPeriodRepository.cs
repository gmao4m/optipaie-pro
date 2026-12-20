using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>« Période de paie » of each company (1.67.0).</summary>
    public interface IPayPeriodRepository
    {
        /// <summary>The company's rules, oldest first. Empty = calendar months.</summary>
        IReadOnlyList<PayPeriodRule> GetRules(long companyId);

        /// <summary>Removes the rules that start in or after a month (never one a saved payslip used: the service checks).</summary>
        void DeleteFrom(long companyId, int year, int month);

        void Insert(PayPeriodRule rule);
    }
}
