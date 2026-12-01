using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Leave module operations. Owns the day counting, the overlap rules and the
    /// balance calculation, and keeps the Attendance module in sync automatically:
    /// approving a request writes its days as attendance, cancelling removes them.
    /// </summary>
    public interface ILeaveService
    {
        /// <summary>
        /// Creates or updates a request while it is still editable (a Brouillon draft or a
        /// pending request). Set <see cref="LeaveRequest.IsDraft"/> to save a draft; leave it
        /// false to submit straight away (En attente).
        /// </summary>
        Result<long> Save(LeaveRequest request);

        /// <summary>Submits a draft for a decision: Brouillon → En attente (reserves the balance).</summary>
        Result Submit(long id);

        /// <summary>Sends a submitted request back to draft for correction: En attente → Brouillon.</summary>
        Result ReturnToDraft(long id, string note);

        /// <summary>
        /// Approves a request and writes its days into attendance (paid types as
        /// "Congé", unpaid as "Absent" so payroll deducts them).
        /// </summary>
        Result Approve(long id, string note);

        /// <summary>Rejects a pending request. Consumes nothing.</summary>
        Result Reject(long id, string note);

        /// <summary>Cancels an approved request and removes the attendance days again.</summary>
        Result Cancel(long id, string note);

        /// <summary>Soft-deletes a request (and its attendance days when approved).</summary>
        Result Delete(long id);

        LeaveRequest Get(long id);

        /// <summary>Every request of one employee, most recent first.</summary>
        IReadOnlyList<LeaveRequest> GetByEmployee(long employeeId);

        /// <summary>Requests of a company overlapping the given year.</summary>
        IReadOnlyList<LeaveRequest> GetByCompanyYear(long companyId, int year);

        /// <summary>Annual-leave position of one employee for a year.</summary>
        LeaveBalance GetBalance(long employeeId, int year);

        /// <summary>Annual-leave position of every employee of a company.</summary>
        IReadOnlyList<LeaveBalance> GetCompanyBalances(long companyId, int year);

        /// <summary>Leave days counted between two dates, rest days excluded.</summary>
        decimal CountDays(DateTime start, DateTime end);

        LeaveSettings GetSettings();

        Result SaveSettings(LeaveSettings settings);

        /// <summary>Company-scoped settings (regulatory options); falls back to the historical defaults when unset.</summary>
        LeaveSettings GetSettings(long companyId);

        /// <summary>Saves company-scoped settings.</summary>
        Result SaveSettings(long companyId, LeaveSettings settings);

        /// <summary>Active configurable leave types visible to a company (its own + global defaults).</summary>
        IReadOnlyList<LeaveTypeDefinition> GetTypes(long companyId);

        /// <summary>
        /// Live preview of a request before it is saved: days actually counted (week-end + holidays per
        /// settings), payment category, balance before/after, and any blocking reason with its Arabic-ready code.
        /// </summary>
        LeavePreview Preview(LeaveRequest request);

        /// <summary>Month-by-month annual-leave accrual detail for one employee in a year.</summary>
        IReadOnlyList<AccrualMonth> GetAccrualDetail(long employeeId, int year);

        /// <summary>Reliquat de congé (solde de tout compte) owed to an employee leaving on a given date.</summary>
        FinalSettlement ComputeFinalSettlement(long employeeId, DateTime exitDate);

        /// <summary>THE balance of one employee at a date (reliquat, opening balance, southern days,
        /// earned to date, recovery credit). Every screen, report and check reads this one calculation.</summary>
        LeaveBalance GetBalanceAsOf(long employeeId, DateTime asOf);

        /// <summary>The same balance for every employee of a company, at a date.</summary>
        IReadOnlyList<LeaveBalance> GetCompanyBalancesAsOf(long companyId, DateTime asOf);

        /// <summary>The month's approved leave of one employee, as the payslip shows it.</summary>
        IReadOnlyList<PayslipLeaveDay> GetMonthLeave(long employeeId, int year, int month);

        /// <summary>Approved leave between two dates, per employee and type (with the department).</summary>
        IReadOnlyList<LeaveTakenRow> GetLeaveTaken(long companyId, DateTime from, DateTime to);

        /// <summary>Who ACTUALLY pays each request of a company's year (approved: as written into attendance;
        /// otherwise: the company's rule in force). Every leave label reads this.</summary>
        IReadOnlyDictionary<long, PaymentCategory> GetEffectivePayers(long companyId, int year);

        /// <summary>The opening-balance screen rows (every active employee of the company).</summary>
        IReadOnlyList<LeaveOpeningRow> GetOpeningBalances(long companyId);

        /// <summary>Saves many opening balances in one transaction, all as of the same date.</summary>
        Result SaveOpeningBalances(long companyId, DateTime asOf, IEnumerable<LeaveOpeningInput> rows);
    }
}
