using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>Opening leave balances and the per-payslip leave lines (migration 0047).</summary>
    public interface ILeaveExtrasRepository
    {
        /// <summary>The live opening-balance row of an employee, or null.</summary>
        LeaveOpeningBalance GetOpening(long employeeId);

        /// <summary>Every live opening-balance row of a company's employees.</summary>
        IEnumerable<LeaveOpeningBalance> GetOpeningsByCompany(long companyId);

        /// <summary>Inserts or replaces the employee's live row (the previous one is soft-deleted, never erased).</summary>
        void UpsertOpening(LeaveOpeningBalance row);

        void InsertPayslipLeave(PayslipLeaveDay row);

        IEnumerable<PayslipLeaveDay> GetPayslipLeave(long payslipId);

        /// <summary>Recovery days earned on the employee's ACTIVE payslips (Kind = 2).</summary>
        decimal GetRecoveryEarned(long employeeId);
    }
}
