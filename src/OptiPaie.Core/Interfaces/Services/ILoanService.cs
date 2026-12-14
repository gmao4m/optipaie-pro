using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Loan / salary-advance operations. Owns the balance and instalment rules and the
    /// payroll integration: the amount due for a period is exposed for the payslip, and
    /// a payroll run records the recovery so a loan is repaid exactly once per month.
    /// </summary>
    public interface ILoanService
    {
        /// <summary>Creates or updates a loan (limited edits once it has repayments).</summary>
        Result<long> Save(Loan loan);

        /// <summary>Suspends, resumes or cancels a loan.</summary>
        Result SetStatus(long id, Core.Enums.LoanStatus status);

        /// <summary>Soft-deletes a loan and its repayments.</summary>
        Result Delete(long id);

        Loan Get(long id);

        LoanSummary GetSummary(long loanId);

        /// <summary>Loans of one employee with their derived positions.</summary>
        IReadOnlyList<LoanSummary> GetByEmployee(long employeeId);

        /// <summary>Loans of a whole company with their derived positions.</summary>
        IReadOnlyList<LoanSummary> GetByCompany(long companyId);

        /// <summary>1.64.0 (speed): every loan of the company with its position, repayments and schedule, in four reads.</summary>
        IReadOnlyList<LoanBookRow> GetCompanyBook(long companyId);

        /// <summary>Active-loan count and total outstanding of a company, in one aggregate query
        /// (for the dashboard — no per-loan repayment lookups).</summary>
        LoanPortfolio GetActivePortfolio(long companyId);

        /// <summary>
        /// Builds a printable loan ledger over a period for one employee (<paramref name="employeeId"/>
        /// set) or the whole company: principal lent, recovered within the window, recovered all-time,
        /// still outstanding, and which loans are late. Every figure is derived from the recorded
        /// repayments. Company-isolated.
        /// </summary>
        LoanLedgerReport BuildLedger(long companyId, long? employeeId, int fromYear, int fromMonth, int toYear, int toMonth);

        /// <summary>Recorded and manual repayments of one loan, oldest first.</summary>
        IReadOnlyList<LoanRepayment> GetRepayments(long loanId);

        /// <summary>Records a manual repayment (outside a payroll run).</summary>
        Result AddManualRepayment(long loanId, int year, int month, decimal amount);

        /// <summary>The employer postpones (true) or no longer postpones (false) one month's instalment (1.50.0).</summary>
        Result SetDeferral(long loanId, int year, int month, bool deferred);

        /// <summary>The month in three figures and one table (1.50.0): granted, repaid, still owed.</summary>
        LoanMonthReport BuildMonthReport(long companyId, int year, int month);

        /// <summary>
        /// 1.51.0 — brings the loan ledger back in line with the repayment rows (what an older program
        /// wrote after an upgrade). <paramref name="apply"/> false = only count what is missing.
        /// <paramref name="employeeId"/> null = every loan of every company.
        /// </summary>
        LedgerRepairResult RepairLedger(bool apply, long? employeeId = null);

        /// <summary>Checks the ledger and repairs it only when something is missing (1.51.0).</summary>
        LedgerRepairResult EnsureLedgerInLine(long? employeeId = null);

        /// <summary>1.64.0 (speed): checks the WHOLE ledger once (same check as <see cref="EnsureLedgerInLine"/>)
        /// and, until disposed, skips the per-employee re-checks a payroll run or plan makes for every employee
        /// (each re-read every past payslip of that employee). Nested holds check only once.</summary>
        System.IDisposable HoldLedgerInLine();

        /// <summary>Removes a repayment and reopens the loan if it was settled.</summary>
        Result RemoveRepayment(long repaymentId);

        /// <summary>
        /// Total loan instalment to deduct on one employee's payslip for a period.
        /// Reproducible: if a period was already recorded, its recorded amount is
        /// returned; otherwise the scheduled instalment (capped at the balance).
        /// Read-only — records nothing.
        /// </summary>
        decimal GetMonthlyDeduction(long employeeId, int year, int month);

        /// <summary>The part of the month's deduction that recovers advances on salary (1.48).</summary>
        decimal GetMonthlyAdvanceDeduction(long employeeId, int year, int month);

        /// <summary>Records the month's recovery, each line credited to its own kind (loan / advance).</summary>
        Result<decimal> RecordPayrollDeductionsByKind(long employeeId, int year, int month, decimal loanWithheld, decimal advanceWithheld, long payslipId);

        /// <summary>The same split inside an existing unit of work (payslip correction).</summary>
        decimal ApplyPayrollRepaymentByKind(IUnitOfWork uow, long employeeId, int year, int month, decimal loanWithheld, decimal advanceWithheld, long payslipId);

        /// <summary>
        /// Records the period's recovery for every active loan of the employee, once.
        /// Idempotent per period and safe to call after each payroll generation.
        /// Returns the total recovered.
        /// </summary>
        Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month);

        /// <summary>
        /// Records the period's recovery from the amount ACTUALLY withheld on the payslip
        /// (<paramref name="actualWithheld"/>) rather than the theoretical instalment — so the loan
        /// schedule is credited exactly what the payslip deducted, even when the accountant edited
        /// (or zeroed) the recovery line. The amount is distributed across the employee's active
        /// loans in order, each capped at its outstanding balance. Idempotent per period.
        /// </summary>
        Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month, decimal actualWithheld);

        /// <summary>
        /// Same as the <paramref name="actualWithheld"/> overload, plus the id of the payslip that
        /// deducted the recovery — each repayment it records is hard-linked to that bulletin (0042),
        /// so "which payslip deducted this instalment?" is answerable from the data.
        /// </summary>
        Result<decimal> RecordPayrollDeductions(long employeeId, int year, int month, decimal actualWithheld, long payslipId);

        /// <summary>Amount an employee still owes across every active loan.</summary>
        decimal GetOutstanding(long employeeId);

        /// <summary>
        /// Reverses the payroll-recorded recovery for one employee and period, ENLISTING in the
        /// caller's transaction (<paramref name="uow"/>): the payroll (non-manual) repayment rows of
        /// that period are soft-deleted and each affected loan's status is reconciled (a settled loan
        /// reopens). Manual repayments are never touched. Performs no commit/rollback — the caller's
        /// unit of work owns atomicity, so the payslip status change and this reversal succeed or fail
        /// together. Used by payslip correction/cancellation.
        /// </summary>
        void ReversePayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month);

        /// <summary>
        /// (Re)applies the period's recovery for one employee from the amount actually withheld
        /// (<paramref name="withheld"/>), ENLISTING in the caller's transaction — the same distribution
        /// and idempotency as <see cref="RecordPayrollDeductions(long,int,int,decimal)"/> but with no
        /// commit, so it participates in the caller's atomic operation. Returns the total applied.
        /// Used by payslip correction (re-apply after reversal) and restore.
        /// </summary>
        decimal ApplyPayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month, decimal withheld);

        /// <summary>
        /// Same as the overload above, plus the id of the payslip being (re)applied, so the restored
        /// or corrected repayment carries its bulletin link. Enlists in the caller's transaction.
        /// </summary>
        decimal ApplyPayrollRepayment(IUnitOfWork uow, long employeeId, int year, int month, decimal withheld, long payslipId);

        // -- ledger (0048) -------------------------------------------------------

        /// <summary>Every movement of one loan, oldest first (granted, deducted, postponed, reversed…).</summary>
        IReadOnlyList<LoanMovement> GetMovements(long loanId);

        /// <summary>The loan's schedule: months already withheld (from the ledger) then the months still to come.</summary>
        IReadOnlyList<LoanScheduleLine> GetSchedule(long loanId);

        /// <summary>The schedule a loan WOULD have if saved now (the dialog shows it before saving).</summary>
        IReadOnlyList<LoanScheduleLine> ProjectSchedule(decimal principal, decimal installment, int startYear, int startMonth);

        /// <summary>What each of the employee's loans asks of this month's payroll (before the cap).</summary>
        IReadOnlyList<LoanDue> GetMonthlyDue(long employeeId, int year, int month);

        /// <summary>What one payslip did to each loan (its « Prêts et avances » box).</summary>
        IReadOnlyList<PayslipLoanLine> GetPayslipLines(long payslipId);

        /// <summary>Proves the ledger, the repayment rows and the live payslips agree, to the dinar.</summary>
        LoanLedgerCheck CheckCompany(long companyId);

        /// <summary>
        /// The leaver's end-of-service: every loan/advance still owed is taken from the end-of-service
        /// amount (<paramref name="available"/>), up to that amount, and the loans are closed - settled
        /// when covered, closed with the rest named as owed outside payroll when not. Recorded once:
        /// a reprint returns the recorded figures and writes nothing.
        /// </summary>
        ExitLoanSettlement SettleForExit(long employeeId, System.DateTime exitDate, decimal available);

        /// <summary>The company's « minimum que l'employé garde toujours » (default: one third of the net).</summary>
        RecoveryFloor GetRecoveryFloor(long companyId);

        /// <summary>Saves it: a percentage (0 to 100, excluded) and an optional floor in dinars (0 or more).</summary>
        Result SaveRecoveryFloor(long companyId, decimal percent, decimal? minimumAmount);

        /// <summary>How much of <paramref name="netBeforeRecovery"/> the worker keeps under the company's setting.</summary>
        decimal MinimumKept(long companyId, decimal netBeforeRecovery);
    }
}
