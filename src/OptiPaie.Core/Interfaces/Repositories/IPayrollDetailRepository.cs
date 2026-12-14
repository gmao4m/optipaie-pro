using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>Persistence operations for <see cref="PayrollDetail"/> lines.</summary>
    public interface IPayrollDetailRepository
    {
        /// <summary>Returns the detail lines of a payslip, in display order.</summary>
        IEnumerable<PayrollDetail> GetByPayslip(long payslipId);

        /// <summary>1.64.0 (speed): the lines of every payslip of one payroll run in ONE read, grouped by
        /// payslip id, each list in the same display order as <see cref="GetByPayslip"/>.</summary>
        IReadOnlyDictionary<long, List<PayrollDetail>> GetByRun(long runId);

        /// <summary>1.64.0 (speed): the lines of every payslip of one employee in ONE read, grouped by payslip id.</summary>
        IReadOnlyDictionary<long, List<PayrollDetail>> GetByEmployee(long employeeId);

        /// <summary>Inserts a detail line and returns its new id.</summary>
        long Insert(PayrollDetail detail);

        /// <summary>Deletes all detail lines of a payslip.</summary>
        void DeleteByPayslip(long payslipId);
    }
}
