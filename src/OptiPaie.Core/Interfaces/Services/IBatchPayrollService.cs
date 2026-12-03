using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Company-wide ("run the whole month") payroll orchestration. This is a thin loop ON
    /// TOP of the existing, tested per-employee path: for each active employee it builds the
    /// same <see cref="PayrollGenerationRequest"/> the single-employee worksheet builds
    /// (base salary + assigned elements + automatic attendance worked-days + automatic loan
    /// deduction) and calls the SAME <see cref="IPayrollService.Generate"/>. It never
    /// contains or duplicates any IRG/CNAS/lissage/abattement calculation — those live only
    /// in the engine, reached through Generate. If a batch figure ever differs from running
    /// that employee individually, the bug is here, not in the engine.
    /// </summary>
    public interface IBatchPayrollService
    {
        /// <summary>
        /// Pre-run inspection: every active employee of the company with its readiness
        /// (blocking issues like a missing salary or no active contract; warnings like no
        /// attendance recorded for the period). No side effects.
        /// </summary>
        BatchPayrollPlan Plan(long companyId, int year, int month);

        /// <summary>
        /// Processes every ready active employee, archiving all payslips into the one shared
        /// PayrollRun for the period. Blocking employees are skipped (never silently paid
        /// wrong); each outcome is reported. Reports progress as it goes.
        /// </summary>
        BatchPayrollResult Run(long companyId, int year, int month, IProgress<BatchProgress> progress = null);

        /// <summary>
        /// Same as <see cref="Run(long,int,int,IProgress{BatchProgress})"/>; with
        /// <paramref name="regenerateIssued"/> the employees who already have a payslip this month get it
        /// redone (the old one is cancelled, kept in the Archive, its loan deductions given back first);
        /// without it they are skipped with a plain reason (0048).
        /// </summary>
        BatchPayrollResult Run(long companyId, int year, int month, IProgress<BatchProgress> progress, bool regenerateIssued);

        /// <summary>
        /// Builds the payroll request for one employee EXACTLY as the single-employee
        /// worksheet does (same inputs). Exposed so the orchestration can be verified against
        /// the single path field-for-field.
        /// </summary>
        PayrollGenerationRequest BuildRequest(long companyId, long employeeId, int year, int month,
            IReadOnlyDictionary<long, AttendanceSummary> attendanceCache = null);

        /// <summary>
        /// The pre-run review the user confirms before any payslip is issued: per employee, the days
        /// due, worked, absent, leave, half days, the deduction, and the basis/divisor used. A missing
        /// attendance is flagged plainly (never a silent full month). No side effects.
        /// </summary>
        IReadOnlyList<PayrollReviewRow> BuildReview(long companyId, int year, int month);

        /// <summary>The single-employee review row (same computation as <see cref="BuildReview"/>).</summary>
        PayrollReviewRow BuildReviewRow(long companyId, long employeeId, int year, int month,
            AttendanceSummary summary = null);

        /// <summary>1.52.0: records, at its end date, the exit of a contract that ended this month - once
        /// the user confirmed the line the run listed (see BatchEmployeeCheck.ContractEndToConfirm).</summary>
        Result ConfirmContractEnd(long contractId, System.DateTime endDate);
    }
}
