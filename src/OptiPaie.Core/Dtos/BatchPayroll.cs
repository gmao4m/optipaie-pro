using System.Collections.Generic;
using System.Linq;

namespace OptiPaie.Core.Dtos
{
    /// <summary>How serious a pre-run finding is for one employee.</summary>
    public enum BatchCheckSeverity
    {
        /// <summary>No problem — the employee will be processed.</summary>
        Ok = 0,

        /// <summary>Processed, but something may distort the result (e.g. no attendance).</summary>
        Warning = 1,

        /// <summary>Cannot be processed safely — skipped, never silently paid wrong.</summary>
        Blocking = 2
    }

    /// <summary>One employee's readiness for a batch run.</summary>
    public sealed class BatchEmployeeCheck
    {
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public BatchCheckSeverity Severity { get; set; }

        /// <summary>Why it is blocked or warned; empty when Ok.</summary>
        public string Reason { get; set; } = string.Empty;

        /// <summary>True unless the finding is blocking.</summary>
        public bool WillProcess => Severity != BatchCheckSeverity.Blocking;

        /// <summary>A live payslip already exists for this employee and month (0048): the run keeps it
        /// unless the user explicitly asks to redo it.</summary>
        public bool AlreadyIssued { get; set; }

        /// <summary>The existing payslip's id when <see cref="AlreadyIssued"/>.</summary>
        public long IssuedPayslipId { get; set; }

        // -- loans and advances this month (0048), shown BEFORE the run ------------

        /// <summary>What the loans and advances ask of this month (instalments + carries).</summary>
        public decimal RecoveryDue { get; set; }

        /// <summary>What the payslip will actually withhold (less than due when the net is too low).</summary>
        public decimal RecoveryWithheld { get; set; }

        /// <summary>The net the payslip will show, recovery included (null when not projected).</summary>
        public decimal? ProjectedNet { get; set; }

        /// <summary>The net could not take every instalment: the rest is carried to next month.</summary>
        public bool Capped { get; set; }

        /// <summary>The net after the deductions falls below the floor (the SNMG).</summary>
        public bool BelowFloor { get; set; }

        /// <summary>The deductions in words: « Avance 10 000 + Prêt 2/3 10 000 ».</summary>
        public string RecoveryText { get; set; } = string.Empty;

        /// <summary>The net before any loan/advance deduction (null when not projected) — 1.50.0 panel.</summary>
        public decimal? NetBeforeRecovery { get; set; }

        /// <summary>Every loan/advance this month concerns, postponed ones included — 1.50.0 panel.</summary>
        public IReadOnlyList<LoanDue> LoanDues { get; set; } = new List<LoanDue>();

        // -- 1.52.0: a contract that ends this month ------------------------------------------------

        /// <summary>The day the employee's contract ends inside this month (null when it does not).</summary>
        public System.DateTime? ContractEndDate { get; set; }

        /// <summary>The contract that ends (its exit is recorded at that date once the user confirms).</summary>
        public long? EndingContractId { get; set; }

        /// <summary>True when the exit date is not written yet: the run asks the user to confirm it.</summary>
        public bool ContractEndToConfirm { get; set; }

        /// <summary>The days paid for that month under the company's rule (« 24 / 31 »).</summary>
        public string ContractEndDaysText { get; set; } = string.Empty;
    }

    /// <summary>
    /// The pre-run plan: every active employee of the company with its readiness, so the
    /// user sees problems BEFORE running, not after.
    /// </summary>
    public sealed class BatchPayrollPlan
    {
        public long CompanyId { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public bool AlreadyArchived { get; set; }

        /// <summary>1.67.0: the days this pay month covers (« Période de paie »).</summary>
        public OptiPaie.Core.Payroll.PayWindow Window { get; set; }
        public IReadOnlyList<BatchEmployeeCheck> Employees { get; set; } = new List<BatchEmployeeCheck>();

        public int TotalActive => Employees.Count;

        /// <summary>Will get a NEW payslip (not blocked, not already issued).</summary>
        public int Ready => Employees.Count(e => e.WillProcess && !e.AlreadyIssued);

        /// <summary>Already have a payslip for this month (0048).</summary>
        public int AlreadyIssuedCount => Employees.Count(e => e.AlreadyIssued);
        public int Blocked => Employees.Count(e => e.Severity == BatchCheckSeverity.Blocking);
        public int Warnings => Employees.Count(e => e.Severity == BatchCheckSeverity.Warning);

        /// <summary>1.52.0: the contracts that end this month and whose exit is not recorded yet.</summary>
        public IReadOnlyList<BatchEmployeeCheck> ContractEndsToConfirm => Employees.Where(e => e.ContractEndToConfirm).ToList();

        /// <summary>The floor used for the « net below » flag (the SNMG), 0 when unknown.</summary>
        public decimal NetFloor { get; set; }

        public int RecoveryEmployees => Employees.Count(e => e.WillProcess && e.RecoveryDue > 0m);
        public decimal RecoveryTotal => Employees.Where(e => e.WillProcess).Sum(e => e.RecoveryWithheld);
        public int CappedCount => Employees.Count(e => e.WillProcess && e.Capped);
        public int BelowFloorCount => Employees.Count(e => e.WillProcess && e.BelowFloor);
    }

    /// <summary>What happened to one employee in a completed batch run.</summary>
    public enum BatchOutcome
    {
        Succeeded = 0,
        Skipped = 1,
        Failed = 2
    }

    public sealed class BatchEmployeeResult
    {
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public BatchOutcome Outcome { get; set; }

        /// <summary>Reason for a skip/failure, or a warning note on a success; empty otherwise.</summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>The reason's code (e.g. Payroll_DuplicatePayroll) so the screen can say it in the user's language.</summary>
        public string Code { get; set; } = string.Empty;

        /// <summary>The archived payslip id (0 when not generated).</summary>
        public long PayslipId { get; set; }

        public decimal Net { get; set; }
    }

    /// <summary>
    /// The result of a batch run — one shared payroll run record for the period, with a
    /// per-employee outcome so a partial failure is never mistaken for a complete run.
    /// </summary>
    public sealed class BatchPayrollResult
    {
        public long CompanyId { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }

        /// <summary>The single PayrollRun the payslips were archived into (0 if none created).</summary>
        public long RunId { get; set; }

        public IReadOnlyList<BatchEmployeeResult> Results { get; set; } = new List<BatchEmployeeResult>();

        public int Succeeded => Results.Count(r => r.Outcome == BatchOutcome.Succeeded);
        public int Skipped => Results.Count(r => r.Outcome == BatchOutcome.Skipped);
        public int Failed => Results.Count(r => r.Outcome == BatchOutcome.Failed);
        public bool IsComplete => Failed == 0 && Skipped == 0;
    }

    /// <summary>Progress tick during a run, so the UI never freezes without feedback.</summary>
    public sealed class BatchProgress
    {
        public int Done { get; set; }
        public int Total { get; set; }
        public string CurrentEmployee { get; set; } = string.Empty;
    }
}
