using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;

namespace OptiPaie.Services
{
    /// <summary>
    /// The month-end papers — livre de paie, IRG / CNAS totals, payment lists — built ONLY from the payslips
    /// already saved. Read-only: no payslip is recalculated, no record is written. Only ACTIVE payslips count
    /// (a corrected payslip counts once, as corrected; a cancelled one not at all), exactly like the archive
    /// and the CNAS declaration.
    /// <para>
    /// Every document is checked before it can be printed: each saved payslip must add up (its gain lines =
    /// its brut; brut − CNAS − IRG − its deduction lines = its net) and the document's totals must equal the
    /// same totals summed straight from the stored payslips. Anything else is reported by name, in French and
    /// Arabic, and the page is not printed.
    /// </para>
    /// </summary>
    public sealed class MonthCloseService : IMonthCloseService
    {
        private const decimal Tolerance = 0.005m;
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly ICnasDeclarationService _cnas;

        public MonthCloseService(IUnitOfWorkFactory unitOfWorkFactory, ICnasDeclarationService cnas = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _cnas = cnas;
        }

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public WithoutContractRules Rules { get; set; } = WithoutContractRules.Defaults;

        /// <summary>1.63.0: the payslips « sans contrat » are taken out (setting off) - BEFORE any total, so the totals are
        /// those of the others alone - with one line naming how many people that is.</summary>
        private static List<Slip> LeaveOutWithoutContract(List<Slip> all, bool keep, List<PayrollNotice> notes, string whatFr, string whatAr, out int excluded)
        {
            excluded = 0;
            if (keep) return all;
            List<Slip> kept = all.Where(s => !s.Payslip.WithoutContract).ToList();
            excluded = all.Count - kept.Count;
            if (excluded > 0)
            {
                int people = all.Where(s => s.Payslip.WithoutContract).Select(s => s.Payslip.EmployeeId).Distinct().Count();
                notes.Add(new PayrollNotice(
                    people + " employé(s) sans contrat ne sont pas dans " + whatFr + " (Paramètres → Employés sans contrat).",
                    people + " موظف(ين) بدون عقد غير موجودين في " + whatAr + " (الإعدادات ← الموظفون بدون عقد)."));
            }
            return kept;
        }

        // ============================================================== leavers (1.52.0)

        /// <summary>The audit kind written when an end-of-service paper is produced.</summary>
        public const string ExitPaperEntity = "ExitPaper";

        public IReadOnlyList<(long EmployeeId, string Name, DateTime ExitDate)> GetLeaversWithoutPaper(long companyId, DateTime from, DateTime to)
        {
            var list = new List<(long, string, DateTime)>();
            if (companyId <= 0) return list;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                foreach (Employee e in uow.Employees.GetByCompany(companyId, true))
                {
                    if (e.IsDeleted || !e.ExitDate.HasValue) continue;
                    DateTime exit = e.ExitDate.Value.Date;
                    if (exit < from.Date || exit > to.Date) continue;

                    // Produced = the paper was printed (1.52.0 records it), or - before that - its loans were
                    // closed by it (the end-of-service settlement movement only that paper writes).
                    bool printed = uow.Audit.GetForEntity(ExitPaperEntity, e.Id).Any();
                    if (!printed)
                    {
                        printed = uow.Loans.GetByEmployee(e.Id)
                            .Any(l => uow.Loans.GetMovements(l.Id).Any(m => m.Kind == LoanMovementKind.ExitSettlement));
                    }
                    if (!printed) list.Add((e.Id, (e.LastNameFr + " " + e.FirstNameFr).Trim(), exit));
                }
            }
            return list.OrderBy(x => x.Item3).ThenBy(x => x.Item2).ToList();
        }

        // ============================================================== periods

        public IReadOnlyList<(int Year, int Month)> GetClosedMonths(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.PayrollRuns.Search(companyId, null, null)
                    .Where(r => uow.Payslips.GetByRun(r.Id).Any(p => p.Status == PayslipStatus.Active))
                    .Select(r => (r.PeriodYear, r.PeriodMonth))
                    .Distinct()
                    .OrderByDescending(p => p.PeriodYear).ThenByDescending(p => p.PeriodMonth)
                    .ToList();
            }
        }

        // ============================================================== reading the saved payslips

        private sealed class Slip
        {
            public Payslip Payslip;
            public Employee Employee;
            public int Month;
            public List<PayrollDetail> Lines;
        }

        private static List<Slip> Load(IUnitOfWork uow, long companyId, int year, int? month)
        {
            var slips = new List<Slip>();
            // 1.73.0 SPEED: the company's employees in one read (was one read per payslip's employee); a removed
            // employee (in the bin) is still read on its own below, exactly as before.
            var employees = uow.Employees.GetByCompany(companyId, true).ToDictionary(x => x.Id);
            foreach (PayrollRun run in uow.PayrollRuns.Search(companyId, year, month)
                         .Where(r => r.CompanyId == companyId && r.PeriodYear == year && (!month.HasValue || r.PeriodMonth == month.Value))
                         .OrderBy(r => r.PeriodMonth))
            {
                // 1.64.0 (speed): the run's lines in one read, not one read per payslip.
                IReadOnlyDictionary<long, List<PayrollDetail>> lines = uow.PayrollDetails.GetByRun(run.Id);
                foreach (Payslip p in uow.Payslips.GetByRun(run.Id).Where(x => x.Status == PayslipStatus.Active))
                {
                    if (!employees.TryGetValue(p.EmployeeId, out Employee e))
                    {
                        e = uow.Employees.GetById(p.EmployeeId);
                        employees[p.EmployeeId] = e;
                    }

                    slips.Add(new Slip
                    {
                        Payslip = p,
                        Employee = e,
                        Month = run.PeriodMonth,
                        Lines = lines.TryGetValue(p.Id, out List<PayrollDetail> own)
                            ? own.OrderBy(d => d.DisplayOrder).ThenBy(d => d.Id).ToList()
                            : new List<PayrollDetail>()
                    });
                }
            }

            return slips
                .OrderBy(s => s.Employee == null ? "" : (s.Employee.LastNameFr + " " + s.Employee.FirstNameFr).Trim(), StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(s => s.Month)
                .ToList();
        }

        private static MonthCloseCompany CompanyOf(IUnitOfWork uow, long companyId)
        {
            Company c = uow.Companies.GetById(companyId);
            if (c == null) return new MonthCloseCompany { Id = companyId };
            return new MonthCloseCompany
            {
                Id = c.Id,
                NameFr = c.NameFr,
                NameAr = c.NameAr,
                AddressFr = c.AddressFr,
                AddressAr = c.AddressAr,
                Nif = c.Nif,
                Nis = c.Nis,
                Rc = c.Rc,
                CnasEmployerNumber = c.CnasEmployerNumber,
                Bank = c.Bank,
                BankAccount = c.BankAccount
            };
        }

        private static string NameOf(Slip s) =>
            s.Employee == null ? "#" + s.Payslip.EmployeeId : (s.Employee.LastNameFr + " " + s.Employee.FirstNameFr).Trim();

        private static string Matricule(long employeeId) => employeeId.ToString("0000", Fr);

        private static string Period(int year, int? month) =>
            month.HasValue ? month.Value.ToString("00", Fr) + "/" + year.ToString(Fr) : year.ToString(Fr);

        /// <summary>1.64.0: a deduction already inside the gross (the unpaid-absence line).</summary>
        private static bool InsideGross(PayrollDetail l) =>
            OptiPaie.Core.Payroll.AbsenceLine.Is(l.ElementId, l.LabelFr, l.ElementType);

        /// <summary>1.64.0: the deductions taken from the gross to reach the net (not the absence, already inside the gross).</summary>
        private static decimal DeductionsFromGross(IEnumerable<PayrollDetail> lines) =>
            lines.Where(l => l.ElementType == ElementType.Deduction && !InsideGross(l)).Sum(l => l.Amount);

        /// <summary>Every saved payslip must add up; a payslip that does not is named, and the page is refused.</summary>
        private static void CheckPayslip(Slip s, List<PayrollNotice> problems)
        {
            Payslip p = s.Payslip;
            // 1.64.0: the unpaid-absence line (1.52) is a deduction INSIDE the gross: the gross is the gains
            // minus it, and it is not one of the deductions taken from the gross to reach the net.
            decimal gains = s.Lines.Where(l => l.ElementType == ElementType.Gain).Sum(l => l.Amount)
                            - s.Lines.Where(InsideGross).Sum(l => l.Amount);
            decimal deductions = DeductionsFromGross(s.Lines);
            decimal gap1 = gains - p.SalaireBrut;
            decimal gap2 = p.SalaireBrut - p.CnasEmployee - p.Irg - deductions - p.NetSalaire;
            if (Math.Abs(gap1) > Tolerance || Math.Abs(gap2) > Tolerance)
            {
                string who = NameOf(s);
                problems.Add(new PayrollNotice(
                    "Le bulletin de " + who + " (" + s.Month.ToString("00", Fr) + ") ne s'additionne pas (écart "
                        + (Math.Abs(gap1) > Tolerance ? gap1 : gap2).ToString("N2", Fr) + " DA) : corrigez-le dans l'archive avant d'imprimer.",
                    "كشف " + who + " (" + s.Month.ToString("00", Fr) + ") غير متوازن (فارق "
                        + (Math.Abs(gap1) > Tolerance ? gap1 : gap2).ToString("N2", Fr) + " دج): صحّحه من الأرشيف قبل الطباعة."));
            }
        }

        private static void Add(JournalMonthTotal t, Payslip p)
        {
            t.Payslips++;
            t.Brut += p.SalaireBrut;
            t.Cotisable += p.BaseCotisable;
            t.CnasEmployee += p.CnasEmployee;
            t.CnasEmployer += p.CnasEmployer;
            t.Imposable += p.BaseImposable;
            t.Irg += p.Irg;
            t.Net += p.NetSalaire;
        }

        // ============================================================== 1. livre de paie

        public PayrollJournal BuildJournal(long companyId, int year, int? month)
        {
            var journal = new PayrollJournal { Year = year, Month = month };
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                journal.Company = CompanyOf(uow, companyId);
                List<Slip> slips = LeaveOutWithoutContract(Load(uow, companyId, year, month), Rules.InLedger, journal.Warnings,
                    "le livre de paie", "دفتر الأجور", out int leftOut);
                journal.ExcludedWithoutContract = leftOut;

                var rows = new Dictionary<long, JournalRow>();
                var elements = new Dictionary<string, JournalElementTotal>();
                var elementEmployees = new Dictionary<string, HashSet<long>>();
                var months = new SortedDictionary<int, JournalMonthTotal>();

                foreach (Slip s in slips)
                {
                    Payslip p = s.Payslip;
                    CheckPayslip(s, journal.Problems);
                    decimal deductions = DeductionsFromGross(s.Lines);

                    // independent total, straight from the stored payslip columns
                    Add(journal.StoredTotals, p);
                    journal.StoredTotals.OtherDeductions += deductions;

                    if (!rows.TryGetValue(p.EmployeeId, out JournalRow row))
                    {
                        row = new JournalRow
                        {
                            EmployeeId = p.EmployeeId,
                            PayslipId = p.Id,
                            Matricule = Matricule(p.EmployeeId),
                            Name = NameOf(s),
                            Nss = s.Employee?.Nss,
                            Function = s.Employee?.Poste
                        };
                        rows[p.EmployeeId] = row;
                    }

                    row.Payslips++;
                    row.WorkedDays += p.WorkedDays;
                    if (month.HasValue) row.WorkableDays = p.WorkableDays;
                    row.Brut += p.SalaireBrut;
                    row.Cotisable += p.BaseCotisable;
                    row.CnasEmployee += p.CnasEmployee;
                    row.CnasEmployer += p.CnasEmployer;
                    row.Imposable += p.BaseImposable;
                    row.Irg += p.Irg;
                    row.OtherDeductions += deductions;
                    row.Net += p.NetSalaire;

                    foreach (PayrollDetail d in s.Lines)
                    {
                        if (month.HasValue)
                        {
                            row.Lines.Add(new JournalLine
                            {
                                LabelFr = d.LabelFr, LabelAr = d.LabelAr, ElementType = d.ElementType,
                                Base = d.Base, Rate = d.Rate, Quantity = d.Quantity, UnitPrice = d.UnitPrice, Amount = d.Amount
                            });
                        }

                        string key = (int)d.ElementType + "|" + (d.LabelFr ?? string.Empty);
                        if (!elements.TryGetValue(key, out JournalElementTotal et))
                        {
                            et = new JournalElementTotal { LabelFr = d.LabelFr, LabelAr = d.LabelAr, ElementType = d.ElementType };
                            elements[key] = et;
                            elementEmployees[key] = new HashSet<long>();
                        }
                        et.Amount += d.Amount;
                        elementEmployees[key].Add(p.EmployeeId);
                    }

                    if (!months.TryGetValue(s.Month, out JournalMonthTotal mt))
                    {
                        mt = new JournalMonthTotal { Month = s.Month };
                        months[s.Month] = mt;
                    }
                    Add(mt, p);
                    mt.OtherDeductions += deductions;
                }

                journal.Rows.AddRange(rows.Values);
                foreach (KeyValuePair<string, JournalElementTotal> kv in elements)
                {
                    kv.Value.Employees = elementEmployees[kv.Key].Count;
                }
                journal.ElementTotals.AddRange(elements.Values
                    .OrderBy(e => e.ElementType == ElementType.Gain ? 0 : 1)
                    .ThenBy(e => string.Equals(e.LabelFr, "Salaire de base", StringComparison.Ordinal) ? 0 : 1)
                    .ThenBy(e => e.LabelFr, StringComparer.CurrentCultureIgnoreCase));
                journal.MonthTotals.AddRange(months.Values);

                // The journal's own totals (from its rows) — must equal the stored totals to the centime.
                var t = new JournalMonthTotal { Month = month ?? 0 };
                foreach (JournalRow r in journal.Rows)
                {
                    t.Payslips += r.Payslips; t.Brut += r.Brut; t.Cotisable += r.Cotisable; t.CnasEmployee += r.CnasEmployee;
                    t.CnasEmployer += r.CnasEmployer; t.Imposable += r.Imposable; t.Irg += r.Irg; t.OtherDeductions += r.OtherDeductions; t.Net += r.Net;
                }
                journal.Totals = t;

                decimal elementGains = journal.ElementTotals.Where(e => e.ElementType == ElementType.Gain).Sum(e => e.Amount)
                    - journal.ElementTotals.Where(e => e.ElementType == ElementType.Deduction
                        && string.Equals(e.LabelFr, OptiPaie.Core.Payroll.AbsenceLine.LabelFr, StringComparison.Ordinal)).Sum(e => e.Amount);
                if (!Same(t, journal.StoredTotals) || Math.Abs(elementGains - t.Brut) > Tolerance)
                {
                    journal.Problems.Add(new PayrollNotice(
                        "Les totaux du livre de paie ne correspondent pas aux bulletins enregistrés : le livre n'est pas imprimé.",
                        "مجاميع دفتر الأجور لا تطابق الكشوف المسجّلة: لم يُطبع الدفتر."));
                }
            }

            // 1.52.0: a person who left in this period and never got his end-of-service paper.
            DateTime from = new DateTime(year, month ?? 1, 1);
            DateTime to = month.HasValue ? from.AddMonths(1).AddDays(-1) : new DateTime(year, 12, 31);
            foreach ((long _, string name, DateTime exit) in GetLeaversWithoutPaper(companyId, from, to))
            {
                string d = exit.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("fr-FR"));
                journal.Warnings.Add(new PayrollNotice(
                    name + " est parti le " + d + " : son solde de tout compte n'a pas été établi (Congés → Solde de tout compte).",
                    name + " غادر يوم " + d + ": لم تُعدّ تصفية حسابه النهائية (العطل ← تصفية الحساب)."));
            }

            return journal;
        }

        private static bool Same(JournalMonthTotal a, JournalMonthTotal b) =>
            a.Payslips == b.Payslips
            && Math.Abs(a.Brut - b.Brut) <= Tolerance && Math.Abs(a.Cotisable - b.Cotisable) <= Tolerance
            && Math.Abs(a.CnasEmployee - b.CnasEmployee) <= Tolerance && Math.Abs(a.CnasEmployer - b.CnasEmployer) <= Tolerance
            && Math.Abs(a.Imposable - b.Imposable) <= Tolerance && Math.Abs(a.Irg - b.Irg) <= Tolerance
            && Math.Abs(a.OtherDeductions - b.OtherDeductions) <= Tolerance && Math.Abs(a.Net - b.Net) <= Tolerance;

        // ============================================================== 2. IRG and CNAS totals

        public TaxTotals BuildTaxTotals(long companyId, int year, int? month)
        {
            var totals = new TaxTotals { Year = year, Month = month };
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                totals.Company = CompanyOf(uow, companyId);
                List<Slip> all = Load(uow, companyId, year, month);
                // 1.63.0: these totals feed the G50 and the CNAS payment - a payslip « sans contrat » is left
                // OUT (not counted with a zero), so every total is that of the declared payslips alone.
                List<Slip> slips = all.Where(s => !s.Payslip.WithoutContract).ToList();
                totals.ExcludedWithoutContract = all.Count - slips.Count;
                if (totals.ExcludedWithoutContract > 0)
                {
                    int people = all.Where(s => s.Payslip.WithoutContract).Select(s => s.Payslip.EmployeeId).Distinct().Count();
                    totals.Notes.Add(new PayrollNotice(
                        people + " employé(s) sans contrat ne sont pas compris dans ces totaux.",
                        people + " موظف(ين) بدون عقد غير محسوبين في هذه المجاميع."));
                }
                var rows = new Dictionary<long, TaxRow>();
                var t = new TaxRow();
                var months = new SortedSet<int>();

                foreach (Slip s in slips)
                {
                    Payslip p = s.Payslip;
                    CheckPayslip(s, totals.Problems);
                    months.Add(s.Month);
                    if (!rows.TryGetValue(p.EmployeeId, out TaxRow r))
                    {
                        r = new TaxRow
                        {
                            EmployeeId = p.EmployeeId,
                            Matricule = Matricule(p.EmployeeId),
                            Name = NameOf(s),
                            Nss = s.Employee?.Nss,
                            NationalId = s.Employee?.NationalId
                        };
                        rows[p.EmployeeId] = r;
                    }

                    r.Brut += p.SalaireBrut; r.Cotisable += p.BaseCotisable; r.CnasEmployee += p.CnasEmployee;
                    r.CnasEmployer += p.CnasEmployer; r.Imposable += p.BaseImposable; r.Irg += p.Irg;
                    t.Brut += p.SalaireBrut; t.Cotisable += p.BaseCotisable; t.CnasEmployee += p.CnasEmployee;
                    t.CnasEmployer += p.CnasEmployer; t.Imposable += p.BaseImposable; t.Irg += p.Irg;
                    totals.CnasEmployeeRate = p.CnasEmployeeRateUsed;
                    totals.CnasEmployerRate = p.CnasEmployerRateUsed;
                }

                totals.Rows.AddRange(rows.Values);
                totals.Totals = t;

                // The contributions must reconcile with the CNAS declaration the program already produces.
                if (_cnas != null && months.Count > 0)
                {
                    try
                    {
                        CnasDacReport dac = _cnas.BuildDac(companyId, year, months.ToList());
                        totals.DacChecked = true;
                        totals.DacAssiette = dac.Assiette;
                        totals.DacCnasEmployee = dac.FrozenCnasEmployee;
                        totals.DacCnasEmployer = dac.FrozenCnasEmployer;
                        if (Math.Abs(dac.Assiette - t.Cotisable) > Tolerance
                            || Math.Abs(dac.FrozenCnasEmployee - t.CnasEmployee) > Tolerance
                            || Math.Abs(dac.FrozenCnasEmployer - t.CnasEmployer) > Tolerance)
                        {
                            totals.Problems.Add(new PayrollNotice(
                                "Les cotisations ne correspondent pas à la déclaration CNAS (DAC) de la même période : vérifiez les bulletins avant de déclarer.",
                                "الاشتراكات لا تطابق تصريح الضمان الاجتماعي (DAC) لنفس الفترة: راجع الكشوف قبل التصريح."));
                        }
                    }
                    catch (Exception)
                    {
                        totals.DacChecked = false; // the DAC could not be built (e.g. permission) — the payslip totals still stand
                    }
                }
            }

            return totals;
        }

        // ============================================================== 3. payment lists

        /// <summary>Keeps the digits of a RIB / RIP ("001 00123 0123456789 12" → "00100123012345678912").</summary>
        public static string Digits(string rib)
        {
            if (string.IsNullOrWhiteSpace(rib)) return string.Empty;
            var sb = new StringBuilder(rib.Length);
            foreach (char ch in rib) if (ch >= '0' && ch <= '9') sb.Append(ch);
            return sb.ToString();
        }

        public PaymentLists BuildPaymentLists(long companyId, int year, int month)
        {
            var result = new PaymentLists { Year = year, Month = month };
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                result.Company = CompanyOf(uow, companyId);
                List<Slip> slips = LeaveOutWithoutContract(Load(uow, companyId, year, month), Rules.InPaymentLists, result.Notes,
                    "les listes de paiement", "قوائم الدفع", out int leftOut);
                result.ExcludedWithoutContract = leftOut;
                foreach (Slip s in slips)
                {
                    Payslip p = s.Payslip;
                    result.PayslipsNet += p.NetSalaire;
                    string who = NameOf(s);
                    if (p.NetSalaire <= 0m)
                    {
                        result.Problems.Add(new PayrollNotice(
                            who + " : net à payer nul ou négatif (" + p.NetSalaire.ToString("N2", Fr) + " DA) — rien à verser.",
                            who + ": صافي الأجر معدوم أو سالب (" + p.NetSalaire.ToString("N2", Fr) + " دج) — لا شيء يُدفع."));
                        result.UnassignedNet += p.NetSalaire;
                        continue;
                    }

                    PaymentMode mode = s.Employee?.PaymentMode ?? PaymentMode.BankTransfer;
                    var row = new PaymentRow { EmployeeId = p.EmployeeId, Matricule = Matricule(p.EmployeeId), Name = who, Net = p.NetSalaire };
                    PaymentChannel channel;
                    if (mode == PaymentMode.Cash) channel = PaymentChannel.Cash;
                    else if (mode == PaymentMode.Cheque) channel = PaymentChannel.Cheque;
                    else
                    {
                        string digits = Digits(s.Employee?.Rib);
                        if (digits.Length == 0)
                        {
                            result.Problems.Add(new PayrollNotice(
                                who + " est payé par virement mais n'a pas de RIB : complétez sa fiche ou payez-le autrement (" + p.NetSalaire.ToString("N2", Fr) + " DA).",
                                who + " يُدفع له بالتحويل لكن ليس له رقم حساب: أكمل ملفه أو ادفع له بطريقة أخرى (" + p.NetSalaire.ToString("N2", Fr) + " دج)."));
                            result.UnassignedNet += p.NetSalaire;
                            continue;
                        }

                        if (digits.Length != 20)
                        {
                            result.Problems.Add(new PayrollNotice(
                                who + " : RIB incomplet (" + digits.Length + " chiffres au lieu de 20) — exclu du fichier de virement (" + p.NetSalaire.ToString("N2", Fr) + " DA).",
                                who + ": رقم الحساب ناقص (" + digits.Length + " رقمًا بدل 20) — مستبعد من ملف التحويل (" + p.NetSalaire.ToString("N2", Fr) + " دج)."));
                            result.UnassignedNet += p.NetSalaire;
                            continue;
                        }

                        row.Account = digits;
                        row.BankCode = digits.Substring(0, 3);
                        // Algérie Poste's bank code is 007: a 20-digit RIP starting 007 is a CCP account.
                        channel = row.BankCode == "007" ? PaymentChannel.Ccp : PaymentChannel.Bank;
                    }

                    if (!result.Lists.TryGetValue(channel, out PaymentList list))
                    {
                        list = new PaymentList { Channel = channel };
                        result.Lists[channel] = list;
                    }
                    list.Rows.Add(row);
                    list.Total += row.Net;
                }

                foreach (PaymentList l in result.Lists.Values)
                {
                    List<PaymentRow> sorted = l.Rows
                        .OrderBy(r => r.BankCode ?? string.Empty)
                        .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                    l.Rows.Clear();
                    l.Rows.AddRange(sorted);
                }
            }

            return result;
        }

        // ============================================================== exports

        public void ExportJournalXlsx(PayrollJournal j, string path, bool arabic)
        {
            if (!j.Reconciled) throw new InvalidOperationException("journal not reconciled");
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "الملخص" : "Récapitulatif");
                if (arabic) ws.RightToLeft = true;
                Title(ws, arabic ? "دفتر الأجور" : "Livre de paie", j.Company, Period(j.Year, j.Month));
                string[] head = arabic
                    ? new[] { "الرقم", "الاسم واللقب", "الأيام", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة على الدخل", "اقتطاعات أخرى", "الصافي" }
                    : new[] { "Matricule", "Nom et prénom", "Jours", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG", "Autres retenues", "Net à payer" };
                int r = Header(ws, 5, head);
                foreach (JournalRow row in j.Rows)
                {
                    Cells(ws, r++, row.Matricule, row.Name, row.WorkedDays, row.Brut, row.Cotisable, row.CnasEmployee, row.CnasEmployer, row.Imposable, row.Irg, row.OtherDeductions, row.Net);
                }
                Cells(ws, r, arabic ? "المجموع" : "TOTAL", j.Totals.Payslips + (arabic ? " كشف" : " bulletin(s)"), null,
                    j.Totals.Brut, j.Totals.Cotisable, j.Totals.CnasEmployee, j.Totals.CnasEmployer, j.Totals.Imposable, j.Totals.Irg, j.Totals.OtherDeductions, j.Totals.Net);
                ws.Row(r).Style.Font.Bold = true;
                Finish(ws, 4);

                IXLWorksheet we = wb.Worksheets.Add(arabic ? "حسب العنصر" : "Par rubrique");
                if (arabic) we.RightToLeft = true;
                Title(we, arabic ? "المجاميع حسب العنصر" : "Totaux par rubrique", j.Company, Period(j.Year, j.Month));
                r = Header(we, 5, arabic ? new[] { "العنصر", "النوع", "عدد الموظفين", "المبلغ" } : new[] { "Rubrique", "Nature", "Salariés", "Montant" });
                foreach (JournalElementTotal e in j.ElementTotals)
                {
                    Cells(we, r++, Label(e.LabelFr, e.LabelAr, arabic),
                        e.ElementType == ElementType.Gain ? (arabic ? "استحقاق" : "Gain") : (arabic ? "اقتطاع" : "Retenue"), e.Employees, e.Amount);
                }
                Finish(we, 4);

                if (j.Month.HasValue)
                {
                    IXLWorksheet wd = wb.Worksheets.Add(arabic ? "التفصيل" : "Détail");
                    if (arabic) wd.RightToLeft = true;
                    Title(wd, arabic ? "التفصيل حسب الموظف" : "Détail par salarié", j.Company, Period(j.Year, j.Month));
                    r = Header(wd, 5, arabic ? new[] { "الرقم", "الاسم واللقب", "العنصر", "الأساس", "النسبة", "استحقاق", "اقتطاع" }
                        : new[] { "Matricule", "Nom et prénom", "Rubrique", "Base", "Taux", "Gain", "Retenue" });
                    foreach (JournalRow row in j.Rows)
                    {
                        foreach (JournalLine l in row.Lines)
                        {
                            object b = l.Base ?? l.Quantity;
                            object rate = l.Rate.HasValue ? (object)(l.Rate.Value * 100m) : l.UnitPrice;
                            bool gain = l.ElementType == ElementType.Gain;
                            Cells(wd, r++, row.Matricule, row.Name, Label(l.LabelFr, l.LabelAr, arabic), b, rate, gain ? (object)l.Amount : null, gain ? null : (object)l.Amount);
                        }
                    }
                    Finish(wd, 4);
                }
                else
                {
                    IXLWorksheet wm = wb.Worksheets.Add(arabic ? "حسب الشهر" : "Par mois");
                    if (arabic) wm.RightToLeft = true;
                    Title(wm, arabic ? "المجاميع حسب الشهر" : "Totaux par mois", j.Company, Period(j.Year, null));
                    r = Header(wm, 5, arabic ? new[] { "الشهر", "الكشوف", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة على الدخل", "اقتطاعات أخرى", "الصافي" }
                        : new[] { "Mois", "Bulletins", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG", "Autres retenues", "Net à payer" });
                    foreach (JournalMonthTotal m in j.MonthTotals)
                    {
                        Cells(wm, r++, m.Month.ToString("00", Fr) + "/" + j.Year, m.Payslips, m.Brut, m.Cotisable, m.CnasEmployee, m.CnasEmployer, m.Imposable, m.Irg, m.OtherDeductions, m.Net);
                    }
                    Finish(wm, 4);
                }

                wb.SaveAs(path);
            }
        }

        public void ExportTaxXlsx(TaxTotals t, string path, bool arabic)
        {
            if (!t.Reconciled) throw new InvalidOperationException("tax totals not reconciled");
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "الضريبة والاشتراكات" : "IRG et CNAS");
                if (arabic) ws.RightToLeft = true;
                Title(ws, arabic ? "الضريبة على الدخل والاشتراكات" : "IRG retenu et cotisations sociales", t.Company, Period(t.Year, t.Month));
                int r = Header(ws, 5, arabic
                    ? new[] { "الرقم", "الاسم واللقب", "رقم الضمان الاجتماعي", "رقم التعريف الوطني", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة المقتطعة" }
                    : new[] { "Matricule", "Nom et prénom", "N° Sécurité sociale", "NIN", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG retenu" });
                foreach (TaxRow row in t.Rows)
                {
                    Cells(ws, r++, row.Matricule, row.Name, row.Nss, row.NationalId, row.Brut, row.Cotisable, row.CnasEmployee, row.CnasEmployer, row.Imposable, row.Irg);
                }
                Cells(ws, r, arabic ? "المجموع" : "TOTAL", t.Rows.Count + (arabic ? " موظف" : " salarié(s)"), null, null,
                    t.Totals.Brut, t.Totals.Cotisable, t.Totals.CnasEmployee, t.Totals.CnasEmployer, t.Totals.Imposable, t.Totals.Irg);
                ws.Row(r).Style.Font.Bold = true;
                Finish(ws, 4);
                wb.SaveAs(path);
            }
        }

        public void ExportPaymentsXlsx(PaymentLists lists, PaymentChannel channel, string path, bool arabic)
        {
            PaymentList l = lists.Get(channel);
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "قائمة الدفع" : "Liste");
                if (arabic) ws.RightToLeft = true;
                Title(ws, ChannelTitle(channel, arabic), lists.Company, Period(lists.Year, lists.Month));
                bool account = channel == PaymentChannel.Bank || channel == PaymentChannel.Ccp;
                int r = Header(ws, 5, account
                    ? (arabic ? new[] { "الرقم", "الاسم واللقب", "رمز البنك", "رقم الحساب (20 رقمًا)", "المبلغ" } : new[] { "N°", "Nom et prénom", "Code banque", "RIB (20 chiffres)", "Montant" })
                    : (arabic ? new[] { "الرقم", "الاسم واللقب", "المبلغ", "الإمضاء" } : new[] { "N°", "Nom et prénom", "Montant", "Émargement" }));
                int n = 0;
                foreach (PaymentRow row in l.Rows)
                {
                    n++;
                    if (account)
                    {
                        Cells(ws, r, n, row.Name, row.BankCode, row.Account, row.Net);
                        ws.Cell(r, 4).SetValue(row.Account);            // text: the leading zeros of a RIB are kept
                        ws.Cell(r, 4).Style.NumberFormat.Format = "@";
                        ws.Cell(r, 3).SetValue(row.BankCode);
                        ws.Cell(r, 3).Style.NumberFormat.Format = "@";
                    }
                    else
                    {
                        Cells(ws, r, n, row.Name, row.Net, null);
                    }
                    r++;
                }
                if (account) Cells(ws, r, null, arabic ? "المجموع" : "TOTAL", null, l.Count + (arabic ? " موظف" : " salarié(s)"), l.Total);
                else Cells(ws, r, null, arabic ? "المجموع" : "TOTAL", l.Total, null);
                ws.Row(r).Style.Font.Bold = true;
                Finish(ws, 4);
                wb.SaveAs(path);
            }
        }

        public void ExportPaymentsCsv(PaymentLists lists, PaymentChannel channel, string path)
        {
            PaymentList l = lists.Get(channel);
            var sb = new StringBuilder();
            sb.AppendLine("N°;Nom et prénom;RIB;Montant");
            int n = 0;
            foreach (PaymentRow row in l.Rows)
            {
                n++;
                sb.Append(n.ToString(CultureInfo.InvariantCulture)).Append(';')
                  .Append((row.Name ?? string.Empty).Replace(";", " ")).Append(';')
                  .Append(row.Account ?? string.Empty).Append(';')
                  .Append(row.Net.ToString("0.00", CultureInfo.InvariantCulture)).AppendLine();
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        // ----------------------------------------------------------------- excel helpers

        public static string ChannelTitle(PaymentChannel c, bool arabic)
        {
            switch (c)
            {
                case PaymentChannel.Ccp: return arabic ? "قائمة التحويل إلى الحسابات البريدية الجارية" : "Liste de virement CCP";
                case PaymentChannel.Cash: return arabic ? "قائمة الدفع نقدًا" : "État des paiements en espèces";
                case PaymentChannel.Cheque: return arabic ? "قائمة الدفع بالصك" : "État des paiements par chèque";
                default: return arabic ? "أمر تحويل جماعي" : "Ordre de virement collectif";
            }
        }

        private static string Label(string fr, string ar, bool arabic) => arabic && !string.IsNullOrWhiteSpace(ar) ? ar : fr;

        private static void Title(IXLWorksheet ws, string title, MonthCloseCompany c, string period)
        {
            ws.Cell(1, 1).Value = title + " — " + period;
            ws.Cell(1, 1).Style.Font.Bold = true;
            ws.Cell(1, 1).Style.Font.FontSize = 14;
            ws.Cell(2, 1).Value = c?.NameFr ?? string.Empty;
            ws.Cell(3, 1).Value = "NIF " + (c?.Nif ?? "—") + "   ·   CNAS " + (c?.CnasEmployerNumber ?? "—");
        }

        private static int Header(IXLWorksheet ws, int row, string[] head)
        {
            for (int i = 0; i < head.Length; i++)
            {
                ws.Cell(row, i + 1).Value = head[i];
                ws.Cell(row, i + 1).Style.Font.Bold = true;
                ws.Cell(row, i + 1).Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EDF2");
            }
            return row + 1;
        }

        private static void Cells(IXLWorksheet ws, int row, params object[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                object v = values[i];
                IXLCell cell = ws.Cell(row, i + 1);
                if (v == null) continue;
                if (v is decimal d) { cell.Value = d; cell.Style.NumberFormat.Format = "#,##0.00"; }
                else if (v is int n) cell.Value = n;
                else cell.Value = Convert.ToString(v, CultureInfo.InvariantCulture);
            }
        }

        private static void Finish(IXLWorksheet ws, int headerRow)
        {
            ws.Columns().AdjustToContents();
            ws.SheetView.FreezeRows(headerRow + 1);
        }
    }
}
