using System.Collections.Generic;
using OptiPaie.Core.Entities;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>One printed line of the Fiche de Paie (pre-formatted strings + amounts).</summary>
    public sealed class FicheLineModel
    {
        public string Code { get; set; }
        public string Label { get; set; }
        public string BaseText { get; set; }
        public string TauxText { get; set; }
        public decimal? Gain { get; set; }
        public decimal? Retenue { get; set; }

        /// <summary>Contributory line (printed with the contributory gains, before the others).</summary>
        public bool IsCnas { get; set; }

        /// <summary>The engine's base-salary line (always printed first).</summary>
        public bool IsBase { get; set; }

        /// <summary>1.52.0: the « Absence non rémunérée » line - printed right under the base salary, in the
        /// Retenue column, above SALAIRE BRUT (it comes out of the gross).</summary>
        public bool IsAbsence { get; set; }
    }

    /// <summary>One line of the « Congés et absences du mois » block (1.48). Display only.</summary>
    public sealed class FicheLeaveLine
    {
        public string Label { get; set; }
        public string DaysText { get; set; }
        public string PayerText { get; set; }
        public decimal? Withheld { get; set; }
    }

    /// <summary>One line of the « Prêts et avances » block (0048): what this payslip did to one loan. Display only.</summary>
    public sealed class FicheLoanLine
    {
        /// <summary>« Avance sur salaire » / « Prêt ».</summary>
        public string Label { get; set; }

        /// <summary>« 2 / 3 » — the instalment number and the schedule's length; empty when unknown.</summary>
        public string InstallmentText { get; set; }

        public decimal Withheld { get; set; }

        /// <summary>Not withheld because the net could not take it, carried to the next month.</summary>
        public decimal Postponed { get; set; }

        /// <summary>Still owed after this payslip.</summary>
        public decimal? Remaining { get; set; }
    }

    /// <summary>
    /// Everything the Fiche de Paie document needs to render, gathered from a payroll
    /// result or an archived payslip. The document itself computes nothing.
    /// </summary>
    public sealed class FichePaieModel
    {
        public Company Company { get; set; }
        public Employee Employee { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }

        /// <summary>1.67.0: the days this payslip pays, when they are not the calendar month; <see cref="Year"/>/<see cref="Month"/> stay the month it is declared in.</summary>
        public System.DateTime? CoversFrom { get; set; }
        public System.DateTime? CoversTo { get; set; }
        public bool IsArabic { get; set; }

        /// <summary>
        /// Whether the payslip was computed WITH the legal deductions (IRG/CNAS). Taken from the SAVED
        /// payslip on any reprint, never from the current setting. When false, the CNAS / IRG /
        /// CACOBATPH rows and their bases are omitted and the table closes up.
        /// </summary>
        public bool LegalDeductionsApplied { get; set; } = true;

        /// <summary>
        /// 1.63.0: the payslip of an employee « sans contrat » (frozen on the saved payslip). It is printed as
        /// the simple pay sheet (<see cref="OptiPaie.Services.Documents.PaySheetDocument"/>), never as a
        /// bulletin full of zero CNAS / IRG lines.
        /// </summary>
        public bool WithoutContract { get; set; }

        public decimal SalaireBrut { get; set; }
        public decimal BaseCotisable { get; set; }
        public decimal CnasEmployee { get; set; }

        /// <summary>The CNAS employee rate actually used (fraction, e.g. 0.09) — shown as the fiche's taux
        /// so « Base × taux » always matches the amount, even if the legal rate is ever configured != 9 %.</summary>
        public decimal CnasEmployeeRate { get; set; }
        public decimal BaseImposable { get; set; }
        public decimal IrgBrut { get; set; }
        public decimal Abattement { get; set; }
        public decimal Irg { get; set; }
        public decimal Lissage { get; set; }
        public decimal NetSalaire { get; set; }
        public decimal WorkedDays { get; set; }

        /// <summary>The month's days the pay was prorated against; null = not known (payslips before 1.46).</summary>
        public decimal? WorkableDays { get; set; }

        /// <summary>When set, a bilingual "bulletin rectificatif" badge is printed under the header to
        /// signal this is a corrected version replacing an earlier one. Null on an ordinary bulletin.
        /// The text is a single resource string resolved by the caller (one-value edit).</summary>
        public string RevisionMark { get; set; }

        public List<FicheLineModel> Lines { get; set; } = new List<FicheLineModel>();

        /// <summary>The month's leave, frozen with the payslip (empty on payslips saved before 1.48).</summary>
        public List<FicheLeaveLine> LeaveLines { get; set; } = new List<FicheLeaveLine>();

        /// <summary>« Prêts et avances » (0048): one line per loan this payslip touched. Empty = no block.</summary>
        public List<FicheLoanLine> LoanLines { get; set; } = new List<FicheLoanLine>();
    }
}
