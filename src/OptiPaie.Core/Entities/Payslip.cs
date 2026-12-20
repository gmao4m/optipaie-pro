using System;
using System.Collections.Generic;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// One employee's computed bulletin de paie within a <see cref="PayrollRun"/>.
    /// Stores the frozen statutory totals and the rates/engine version used, so an
    /// archived payslip remains reproducible after the law changes.
    /// </summary>
    public sealed class Payslip : EntityBase
    {
        /// <summary>Foreign key to the parent run.</summary>
        public long RunId { get; set; }

        /// <summary>Foreign key to the employee.</summary>
        public long EmployeeId { get; set; }

        /// <summary>Salaire Brut — sum of all gains.</summary>
        public decimal SalaireBrut { get; set; }

        /// <summary>Base Cotisable — sum of CNAS-applicable gains.</summary>
        public decimal BaseCotisable { get; set; }

        /// <summary>CNAS employee contribution (retenue salariale).</summary>
        public decimal CnasEmployee { get; set; }

        /// <summary>CNAS employer contribution (charge patronale). Stored for future DAS; not part of net.</summary>
        public decimal CnasEmployer { get; set; }

        /// <summary>Base Imposable — taxable base after CNAS deduction.</summary>
        public decimal BaseImposable { get; set; }

        /// <summary>IRG before abattement (gross tax from the barème). Stored for transparency.</summary>
        public decimal IrgBrut { get; set; }

        /// <summary>Abattement applied to the IRG (40%, clamped 1 000–1 500/month).</summary>
        public decimal Abattement { get; set; }

        /// <summary>Final IRG after exemption/smoothing rules.</summary>
        public decimal Irg { get; set; }

        /// <summary>Net salary to pay (Salaire Net à Payer).</summary>
        public decimal NetSalaire { get; set; }

        /// <summary>The CNAS employee rate used at generation time (legal traceability).</summary>
        public decimal CnasEmployeeRateUsed { get; set; }

        /// <summary>The CNAS employer rate used at generation time (legal traceability).</summary>
        public decimal CnasEmployerRateUsed { get; set; }

        /// <summary>Worked days used in the calculation (for proration traceability).</summary>
        public decimal WorkedDays { get; set; }

        /// <summary>Worked hours used in the calculation.</summary>
        public decimal WorkedHours { get; set; }

        /// <summary>
        /// The month's days the pay was prorated against (31, 30 or the working days) - printed as
        /// "24 / 31". Null on every payslip saved before 1.46 (they print exactly as before).
        /// </summary>
        public decimal? WorkableDays { get; set; }

        /// <summary>1.67.0: the days this payslip pays, frozen when it is saved. Null = the whole calendar month
        /// (a company on calendar months, and every payslip saved before 1.67.0).</summary>
        public DateTime? CoversFrom { get; set; }

        /// <summary>The last day this payslip pays; see <see cref="CoversFrom"/>.</summary>
        public DateTime? CoversTo { get; set; }

        /// <summary>Version of the payroll engine that produced this payslip.</summary>
        public string EngineVersion { get; set; }

        /// <summary>UTC timestamp when the payslip was generated.</summary>
        public DateTime GeneratedAtUtc { get; set; }

        /// <summary>
        /// Lifecycle state (migration 0036). Defaults to <see cref="PayslipStatus.Active"/> —
        /// the only state read by declarations, the archive and every downstream artifact.
        /// Superseded/Cancelled rows are kept for audit and excluded from the active view.
        /// </summary>
        public PayslipStatus Status { get; set; } = PayslipStatus.Active;

        /// <summary>When this is a corrected version, the id of the original payslip it replaces;
        /// otherwise null. Drives the bilingual "bulletin rectificatif" reprint mark.</summary>
        public long? SupersedesPayslipId { get; set; }

        /// <summary>Mandatory typed reason captured when the payslip was corrected or cancelled.</summary>
        public string RevisionReason { get; set; }

        /// <summary>Who performed the correction/cancellation (session user or owner), for audit.</summary>
        public string RevisedByUser { get; set; }

        /// <summary>UTC timestamp of the correction/cancellation, or null when never revised.</summary>
        public DateTime? RevisedAtUtc { get; set; }

        /// <summary>
        /// Whether THIS payslip was computed with the legal deductions (CNAS/IRG), frozen at the
        /// moment it was calculated (migration 0044 back-fills every pre-existing payslip with true).
        /// Printing, reprinting, exporting or reopening a saved payslip reads THIS flag — never the
        /// current setting — so a payslip always reprints exactly as it was paid.
        /// </summary>
        public bool LegalDeductionsApplied { get; set; } = true;

        /// <summary>
        /// 1.63.0: THIS payslip was calculated for an employee « sans contrat » (no CNAS, no IRG, out of every
        /// official declaration), frozen at calculation time (migration 0053: 0 for every older payslip).
        /// Reprints, declarations and totals read THIS, never the employee's current kind.
        /// </summary>
        public bool WithoutContract { get; set; }

        /// <summary>
        /// The detail lines making up this payslip. Populated by services; not mapped by Dapper.
        /// </summary>
        public IList<PayrollDetail> Details { get; set; } = new List<PayrollDetail>();

        /// <summary>The month's leave lines frozen with this payslip (0047); empty on older payslips.
        /// Display only — never part of a figure.</summary>
        public IList<PayslipLeaveDay> LeaveDays { get; set; } = new List<PayslipLeaveDay>();

        /// <summary>What this payslip did to each loan and advance (0048), from the ledger: instalment
        /// number, withheld, postponed, still owed. Empty on payslips recorded before 0048.
        /// Display only — never part of a figure.</summary>
        public IList<OptiPaie.Core.Dtos.PayslipLoanLine> LoanLines { get; set; } = new List<OptiPaie.Core.Dtos.PayslipLoanLine>();
    }
}
