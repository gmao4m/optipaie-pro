using System.Collections.Generic;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.Dtos
{
    /// <summary>The company block printed at the top of every month-close document.</summary>
    public sealed class MonthCloseCompany
    {
        public long Id { get; set; }
        public string NameFr { get; set; }
        public string NameAr { get; set; }
        public string AddressFr { get; set; }
        public string AddressAr { get; set; }
        public string Nif { get; set; }
        public string Nis { get; set; }
        public string Rc { get; set; }
        public string CnasEmployerNumber { get; set; }
        public string Bank { get; set; }
        public string BankAccount { get; set; }
    }

    /// <summary>One line of a payslip, as saved (never recalculated).</summary>
    public sealed class JournalLine
    {
        public string LabelFr { get; set; }
        public string LabelAr { get; set; }
        public ElementType ElementType { get; set; }
        public decimal? Base { get; set; }
        public decimal? Rate { get; set; }
        public decimal? Quantity { get; set; }
        public decimal? UnitPrice { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>One employee in the livre de paie: the saved payslip's totals (month) or their sum (year).</summary>
    public sealed class JournalRow
    {
        public long EmployeeId { get; set; }
        public long PayslipId { get; set; }
        public string Matricule { get; set; }
        public string Name { get; set; }
        public string Nss { get; set; }
        public string Function { get; set; }
        public decimal WorkedDays { get; set; }
        public decimal? WorkableDays { get; set; }
        public int Payslips { get; set; }
        public decimal Brut { get; set; }
        public decimal Cotisable { get; set; }
        public decimal CnasEmployee { get; set; }
        public decimal CnasEmployer { get; set; }
        public decimal Imposable { get; set; }
        public decimal Irg { get; set; }
        public decimal OtherDeductions { get; set; }
        public decimal Net { get; set; }
        public List<JournalLine> Lines { get; } = new List<JournalLine>();
    }

    /// <summary>The month (or year) total of one rubrique.</summary>
    public sealed class JournalElementTotal
    {
        public string LabelFr { get; set; }
        public string LabelAr { get; set; }
        public ElementType ElementType { get; set; }
        public int Employees { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>The totals of one month inside a yearly view.</summary>
    public sealed class JournalMonthTotal
    {
        public int Month { get; set; }
        public int Payslips { get; set; }
        public decimal Brut { get; set; }
        public decimal Cotisable { get; set; }
        public decimal CnasEmployee { get; set; }
        public decimal CnasEmployer { get; set; }
        public decimal Imposable { get; set; }
        public decimal Irg { get; set; }
        public decimal OtherDeductions { get; set; }
        public decimal Net { get; set; }
    }

    /// <summary>
    /// The livre de paie for a month (Month set) or a year (Month null), built ONLY from the payslips saved
    /// for that period (active versions; a corrected payslip counts once, as corrected). Nothing is
    /// recalculated. <see cref="Reconciled"/> is false when a saved payslip does not add up — then the
    /// program shows the problems and refuses to print a wrong page.
    /// </summary>
    public sealed class PayrollJournal
    {
        public MonthCloseCompany Company { get; set; }
        public int Year { get; set; }
        public int? Month { get; set; }
        public List<JournalRow> Rows { get; } = new List<JournalRow>();
        public List<JournalElementTotal> ElementTotals { get; } = new List<JournalElementTotal>();
        public List<JournalMonthTotal> MonthTotals { get; } = new List<JournalMonthTotal>();
        public JournalMonthTotal Totals { get; set; } = new JournalMonthTotal();

        /// <summary>Independent check: the same totals summed straight from the stored payslips.</summary>
        public JournalMonthTotal StoredTotals { get; set; } = new JournalMonthTotal();

        public List<PayrollNotice> Problems { get; } = new List<PayrollNotice>();
        public bool Reconciled => Problems.Count == 0;

        /// <summary>1.52.0: things to do that do NOT stop the book (a leaver without his end-of-service paper).</summary>
        public List<PayrollNotice> Warnings { get; } = new List<PayrollNotice>();
        public bool IsEmpty => Rows.Count == 0;

        /// <summary>1.63.0: payslips « sans contrat » left out of this book (setting « Livre de paie »).</summary>
        public int ExcludedWithoutContract { get; set; }
    }

    /// <summary>IRG and social contributions of one employee for the period.</summary>
    public sealed class TaxRow
    {
        public long EmployeeId { get; set; }
        public string Matricule { get; set; }
        public string Name { get; set; }
        public string Nss { get; set; }
        public string NationalId { get; set; }
        public decimal Brut { get; set; }
        public decimal Cotisable { get; set; }
        public decimal CnasEmployee { get; set; }
        public decimal CnasEmployer { get; set; }
        public decimal Imposable { get; set; }
        public decimal Irg { get; set; }
    }

    /// <summary>
    /// The month's (or year's) tax and contribution totals, from the saved payslips: the IRG withheld on
    /// salaries (the figure carried to the G50 — or, for a year, per employee for the annual statement) and
    /// the CNAS employee / employer contributions, checked against the CNAS declaration (DAC).
    /// </summary>
    public sealed class TaxTotals
    {
        public MonthCloseCompany Company { get; set; }
        public int Year { get; set; }
        public int? Month { get; set; }
        public List<TaxRow> Rows { get; } = new List<TaxRow>();
        public TaxRow Totals { get; set; } = new TaxRow();
        public decimal CnasEmployeeRate { get; set; }
        public decimal CnasEmployerRate { get; set; }

        /// <summary>The CNAS declaration's own totals for the same months (assiette, employee, employer).</summary>
        public decimal DacAssiette { get; set; }
        public decimal DacCnasEmployee { get; set; }
        public decimal DacCnasEmployer { get; set; }
        public bool DacChecked { get; set; }

        public List<PayrollNotice> Problems { get; } = new List<PayrollNotice>();
        public bool Reconciled => Problems.Count == 0;
        public bool IsEmpty => Rows.Count == 0;

        /// <summary>
        /// 1.63.0: payslips of employees « sans contrat » left OUT of these totals (they feed the G50 and the
        /// CNAS payment): the totals are those of the other payslips only. Shown as a plain note, never blocking.
        /// </summary>
        public int ExcludedWithoutContract { get; set; }
        public List<PayrollNotice> Notes { get; } = new List<PayrollNotice>();
    }

    /// <summary>How an employee is paid this month.</summary>
    public enum PaymentChannel
    {
        Bank = 1,
        Ccp = 2,
        Cash = 3,
        Cheque = 4
    }

    public sealed class PaymentRow
    {
        public long EmployeeId { get; set; }
        public string Matricule { get; set; }
        public string Name { get; set; }
        /// <summary>The 20-digit RIB / RIP (digits only), or empty for cash and cheque.</summary>
        public string Account { get; set; }
        /// <summary>The bank code (first 3 digits of the RIB), e.g. 001; "007" = Algérie Poste (CCP).</summary>
        public string BankCode { get; set; }
        public decimal Net { get; set; }
    }

    public sealed class PaymentList
    {
        public PaymentChannel Channel { get; set; }
        public List<PaymentRow> Rows { get; } = new List<PaymentRow>();
        public decimal Total { get; set; }
        public int Count => Rows.Count;
    }

    /// <summary>
    /// The month's payment lists — bank transfer, CCP, cash, cheque — from the saved payslips' net to pay.
    /// An employee who should be paid by transfer but has no valid 20-digit account is NOT dropped: he is
    /// named in <see cref="Problems"/> (and kept out of the transfer file).
    /// </summary>
    public sealed class PaymentLists
    {
        public MonthCloseCompany Company { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public Dictionary<PaymentChannel, PaymentList> Lists { get; } = new Dictionary<PaymentChannel, PaymentList>();
        public List<PayrollNotice> Problems { get; } = new List<PayrollNotice>();

        /// <summary>1.63.0: information that does not stop the lists (employees « sans contrat » left out by the setting).</summary>
        public List<PayrollNotice> Notes { get; } = new List<PayrollNotice>();
        public int ExcludedWithoutContract { get; set; }

        /// <summary>The net of the people named in <see cref="Problems"/> (to be paid another way).</summary>
        public decimal UnassignedNet { get; set; }

        /// <summary>Sum of every saved payslip's net for the month — the lists + unassigned must equal it.</summary>
        public decimal PayslipsNet { get; set; }
        public bool IsEmpty => PayslipsNet == 0m && Problems.Count == 0 && Lists.Count == 0;

        public PaymentList Get(PaymentChannel c) => Lists.TryGetValue(c, out PaymentList l) ? l : new PaymentList { Channel = c };
    }
}
