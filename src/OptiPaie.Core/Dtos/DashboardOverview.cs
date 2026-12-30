using System;
using System.Collections.Generic;

namespace OptiPaie.Core.Dtos
{
    /// <summary>
    /// The complete dashboard payload for one company, built in a SINGLE service call so the
    /// view-model issues one off-thread request instead of a dozen. Everything is language-neutral
    /// (raw numbers, dates, employee names and localization keys); the view-model formats and
    /// localizes. Read-only aggregation — the payroll engine is never involved.
    /// </summary>
    public sealed class DashboardOverview
    {
        public DateTime AsOf { get; set; }
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }

        /// <summary>
        /// False for a role without ViewSalary: the money-valued cards (payroll mass, average salary,
        /// payroll evolution, loan outstanding) are not computed and must be HIDDEN by the UI — never
        /// shown as zero. The non-money indicators (headcount, attendance, expiries, counts) stay.
        /// </summary>
        public bool ShowSalaryFigures { get; set; } = true;

        // ── payroll (base salary mass, never the engine) — only when ShowSalaryFigures ──
        public decimal MasseSalariale { get; set; }
        public decimal SalaireMoyen { get; set; }

        /// <summary>Reconstructed base-salary mass for each of the last 6 months (oldest first). Empty
        /// when the role may not see pay.</summary>
        public IReadOnlyList<MonthlyMass> MasseTrend { get; set; } = new List<MonthlyMass>();

        /// <summary>1.72.0 — the current month, day 1 to today, for the attendance chart.</summary>
        public IReadOnlyList<DailyPresence> AttendanceMonth { get; set; } = new List<DailyPresence>();

        // ── module KPIs ──
        public int ActiveContracts { get; set; }
        public int ContractsExpiringSoon { get; set; }
        public int PendingLeave { get; set; }
        public int ActiveLoans { get; set; }
        public decimal LoanOutstanding { get; set; }
        public int PresentToday { get; set; }
        public int OnLeaveToday { get; set; }
        public int OnMissionToday { get; set; }

        /// <summary>True when at least one attendance record exists for today — so the UI can tell a
        /// real "0 present" (a day off / nobody in) from "no attendance entered yet".</summary>
        public bool AttendanceRecordedToday { get; set; }
        public int OpenPostings { get; set; }
        public int Candidates { get; set; }
        public int AssetsAssigned { get; set; }
        public int TrainingUpcoming { get; set; }

        /// <summary>Workforce (effectif) analytics — headcount, age, flow figures and every distribution.</summary>
        public WorkforceAnalytics Workforce { get; set; } = new WorkforceAnalytics();

        /// <summary>Everything waiting for a decision (leave to approve, interviews to schedule).</summary>
        public IReadOnlyList<ApprovalItem> Approvals { get; set; } = new List<ApprovalItem>();

        /// <summary>Upcoming, dated items (contract expiries within the window), soonest first.</summary>
        public IReadOnlyList<DeadlineItem> Deadlines { get; set; } = new List<DeadlineItem>();

        // ── 1.52.0: the payroll figures come from the SAVED PAYSLIPS of one month, never from today's
        //    base salaries. MasseSalariale = their gross, SalaireMoyen = gross ÷ payslips, MasseTrend =
        //    the six months up to that month (each from its own payslips). ──

        /// <summary>The month the payroll figures describe.</summary>
        public int PayrollYear { get; set; }
        public int PayrollMonth { get; set; }

        /// <summary>The saved payslips of that month (0 = the month is not calculated yet).</summary>
        public int PayslipCount { get; set; }

        /// <summary>Their total net (money: only when <see cref="ShowSalaryFigures"/>).</summary>
        public decimal PayrollNet { get; set; }

        /// <summary>Every month that has saved payslips, most recent first (the month selector).</summary>
        public IReadOnlyList<MonthKey> PayrollMonths { get; set; } = new List<MonthKey>();

        /// <summary>1.52.0: what is going on right now, most urgent first, at most six; only lines that
        /// have something to say (never a zero). Language-neutral: the view-model words them.</summary>
        public IReadOnlyList<PulseItem> Pulse { get; set; } = new List<PulseItem>();

        /// <summary>1.52.0: nobody is expected at work today (a rest day or a public holiday).</summary>
        public bool NobodyExpectedToday { get; set; }
    }

    /// <summary>A calendar month.</summary>
    public sealed class MonthKey
    {
        public MonthKey(int year, int month) { Year = year; Month = month; }
        public int Year { get; }
        public int Month { get; }
    }

    /// <summary>
    /// 1.52.0: one line of « what is going on » on the main screen: a kind, its count (and amount / month
    /// when it has one) and the screen that deals with it. Kinds, most urgent first:
    /// leaverNoPaper, payrollMissing, contractsEnding, pendingLeave, advances, payrollDone.
    /// </summary>
    public sealed class PulseItem
    {
        public const string LeaverNoPaper = "leaverNoPaper";
        public const string PayrollMissing = "payrollMissing";
        public const string ContractsEnding = "contractsEnding";
        public const string PendingLeave = "pendingLeave";
        public const string Advances = "advances";
        public const string PayrollDone = "payrollDone";
        public const string EquipmentNotReturned = "equipmentNotReturned";
        public const string TrainingExpiring = "trainingExpiring";

        public string Kind { get; set; }
        public int Count { get; set; }
        public decimal Amount { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public string ModuleKey { get; set; }
        public int Rank { get; set; }
    }

    /// <summary>1.72.0 — one day of the current month on the dashboard's attendance chart.</summary>
    public sealed class DailyPresence
    {
        public DateTime Day { get; set; }
        /// <summary>People expected at work that day (employed, on their schedule, not a holiday).</summary>
        public int Expected { get; set; }
        /// <summary>Of those, present (an untouched expected day counts present, as everywhere since 1.52.0).</summary>
        public int Present { get; set; }
    }

    /// <summary>Base-salary mass reconstructed for one calendar month.</summary>
    public sealed class MonthlyMass
    {
        public int Year { get; set; }
        public int Month { get; set; }
        public decimal Amount { get; set; }
    }
}
