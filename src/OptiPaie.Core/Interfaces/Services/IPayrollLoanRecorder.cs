using OptiPaie.Core.Interfaces.Repositories;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Records a payslip's loan and advance deductions INSIDE the payslip's own transaction, so a
    /// payslip and its loan record are saved together or not at all — a crash between the two can
    /// never leave money withheld from a worker with no trace in the loan, nor a loan credited
    /// with no payslip behind it.
    /// </summary>
    public interface IPayrollLoanRecorder
    {
        /// <param name="loanWithheld">The payslip's « Remboursement prêt » amount.</param>
        /// <param name="advanceWithheld">The payslip's « Retenue sur avance » amount.</param>
        /// <param name="netCapped">True when the deductions were reduced so the net does not go negative:
        /// the part not withheld is then recorded as postponed and carried to the next month.</param>
        /// <returns>The amount recorded on the loans. Less than what the payslip withholds means some
        /// of it has no loan to receive it (a month already repaid in cash, a settled loan): the
        /// payroll service then refuses the payslip rather than withhold money with no record.</returns>
        decimal RecordForPayslip(IUnitOfWork uow, long employeeId, int year, int month, long payslipId,
            decimal loanWithheld, decimal advanceWithheld, bool netCapped);
    }
}
