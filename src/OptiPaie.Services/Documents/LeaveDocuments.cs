using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Dtos;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// Shared rendering helpers for the bilingual (French + Arabic) leave documents.
    ///
    /// QuestPDF 2022.12 has no real Unicode bidi: it picks ONE base direction per paragraph
    /// (from the first strong character) and reverses the other-direction runs. A paragraph that
    /// mixes French and a multi-word Arabic run therefore comes out with one side reversed.
    /// The rule here is simple and robust: never mix a multi-word Arabic run with Latin in the
    /// SAME text. Titles are split into a French line + a pure-Arabic line, and every field value
    /// (which may itself be an Arabic name) is a SEPARATE text element that gets its own base
    /// direction. The label prefix keeps a single Arabic word ("الموظف"), which renders correctly.
    ///
    /// The font is the bundled IBM Plex Sans Arabic (registered at app start) — it carries BOTH
    /// Latin and Arabic glyphs and is embedded in the PDF, so nothing depends on the client's
    /// installed fonts and no glyph ever falls back to "□"/"????".
    /// </summary>
    internal static class LeaveDoc
    {
        public const string Font = "IBM Plex Sans Arabic";

        /// <summary>A centred bilingual title as two stacked, single-language lines.</summary>
        public static void Title(ColumnDescriptor col, string fr, string ar, float size)
        {
            col.Item().PaddingTop(6).AlignCenter().Text(fr).FontSize(size).Bold();
            col.Item().AlignCenter().Text(ar).FontSize(size).Bold();
        }

        /// <summary>
        /// One bilingual info line, printed the way the payslip prints Arabic: NOTHING is mixed in
        /// one text element. "Français / عربي :" is split into the French label (left), the value
        /// (its own element, middle) and the Arabic label (its own pure-Arabic element, right).
        /// QuestPDF 2022.12 has no bidi: a French label and an Arabic word in the same element
        /// printed the Arabic letters reversed - every old line of the leave papers did.
        /// </summary>
        public static void Line(ColumnDescriptor col, string label, string value, float valueSize = 0f)
        {
            SplitLabel(label, out string fr, out string ar);
            col.Item().Row(row =>
            {
                row.AutoItem().Text(fr + " :").SemiBold();
                var span = row.RelativeItem().PaddingHorizontal(8).Text(Value(value));
                if (valueSize > 0f) span.FontSize(valueSize);
                if (!string.IsNullOrEmpty(ar)) row.AutoItem().AlignRight().Text(ar + " :").SemiBold();
            });
        }

        /// <summary>A French-only line: label left, value right after it.</summary>
        public static void LineFr(ColumnDescriptor col, string label, string value, float valueSize = 0f)
        {
            col.Item().Row(row =>
            {
                row.AutoItem().Text(label + " :").SemiBold();
                var span = row.RelativeItem().PaddingLeft(8).Text(Value(value));
                if (valueSize > 0f) span.FontSize(valueSize);
            });
        }

        /// <summary>An Arabic-only line, right to left: the Arabic label on the RIGHT (its own
        /// pure-Arabic element), the value to its left in its own element, right-aligned.</summary>
        public static void LineAr(ColumnDescriptor col, string label, string value, float valueSize = 0f)
        {
            col.Item().Row(row =>
            {
                var span = row.RelativeItem().PaddingRight(8).AlignRight().Text(Value(value));
                if (valueSize > 0f) span.FontSize(valueSize);
                row.AutoItem().AlignRight().Text(label + " :").SemiBold();
            });
        }

        /// <summary>A value alone in its element: an Arabic value has its digit runs pre-reversed
        /// (the engine reverses digits inside Arabic); a Latin or numeric value is printed as is.</summary>
        public static string Value(string value)
        {
            string v = value ?? string.Empty;
            return OptiPaie.Common.Text.ArabicText.ContainsArabic(v) ? OptiPaie.Common.Text.ArabicText.FixRtlDigits(v) : v;
        }

        private static void SplitLabel(string label, out string fr, out string ar)
        {
            string l = (label ?? string.Empty).Trim();
            if (l.EndsWith(":", StringComparison.Ordinal)) l = l.Substring(0, l.Length - 1).Trim();
            int i = l.IndexOf(" / ", StringComparison.Ordinal);
            if (i > 0 && OptiPaie.Common.Text.ArabicText.ContainsArabic(l.Substring(i + 3)))
            {
                fr = l.Substring(0, i).Trim();
                ar = l.Substring(i + 3).Trim();
            }
            else
            {
                fr = l;
                ar = null;
            }
        }

        /// <summary>A right-aligned pair of single-language lines (French then Arabic).</summary>
        public static void RightPair(ColumnDescriptor col, string fr, string ar)
        {
            col.Item().AlignRight().Text(fr);
            col.Item().AlignRight().Text(ar);
        }
    }

    /// <summary>Data for a leave decision (قرار عطلة).</summary>
    public sealed class LeaveDecisionModel
    {
        public string CompanyName { get; set; }
        public string CompanyNameAr { get; set; }
        public string EmployeeName { get; set; }
        public string EmployeeNameAr { get; set; }
        public string TypeLabel { get; set; }
        public string PaymentLabel { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public decimal Days { get; set; }
        public DateTime DecisionDate { get; set; }
    }

    /// <summary>Décision de congé — قرار عطلة (A4). It stays in the company: the program's language, one language only
    /// (owner's rule of 2026-12-19). The type and the payment labels come already in that language.</summary>
    public sealed class LeaveDecisionDocument
    {
        private readonly LeaveDecisionModel _m;
        private readonly bool _ar;
        public LeaveDecisionDocument(LeaveDecisionModel model, bool arabic = false) { _m = model; _ar = arabic; }

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(11));

                page.Header().Column(col =>
                {
                    string company = _ar && !string.IsNullOrWhiteSpace(_m.CompanyNameAr) ? _m.CompanyNameAr : _m.CompanyName;
                    (_ar ? col.Item().AlignRight() : col.Item()).Text(LeaveDoc.Value(company)).FontSize(14).SemiBold();
                    col.Item().PaddingTop(6).AlignCenter().Text(_ar ? "قرار عطلة" : "Décision de congé").FontSize(16).Bold();
                });

                page.Content().PaddingTop(24).Column(col =>
                {
                    col.Spacing(10);
                    Line(col, "Employé", "الموظف", _ar && !string.IsNullOrWhiteSpace(_m.EmployeeNameAr) ? _m.EmployeeNameAr : _m.EmployeeName);
                    Line(col, "Type", "النوع", _m.TypeLabel);
                    Line(col, "Paiement", "الأجر", _m.PaymentLabel);
                    Line(col, "Du", "من", D(_m.StartDate));
                    Line(col, "Au", "إلى", D(_m.EndDate));
                    Line(col, "Jours décomptés", "عدد الأيام", Num(_m.Days));
                    col.Item().PaddingTop(20);
                    Line(col, "Décision", "القرار", _ar ? "مقبول" : "ACCORDÉE");
                    col.Item().PaddingTop(30);
                    Line(col, "Fait le", "حُرّر في", D(_m.DecisionDate));
                    col.Item().PaddingTop(20).AlignRight().Text(_ar ? "التوقيع والختم" : "Signature et cachet").SemiBold();
                });

                page.Footer().Element(HouseFooter.Footer);   // 1.72.0: house footer
            });
        }

        private void Line(ColumnDescriptor col, string fr, string ar, string value)
        {
            if (_ar) LeaveDoc.LineAr(col, ar, value); else LeaveDoc.LineFr(col, fr, value);
        }

        private static string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>Data for a leave-balance certificate (شهادة رصيد العطل).</summary>
    public sealed class LeaveBalanceCertificateModel
    {
        public string CompanyName { get; set; }
        public string EmployeeName { get; set; }
        public int Year { get; set; }
        public decimal Entitlement { get; set; }
        public decimal Taken { get; set; }
        public decimal Pending { get; set; }
        public decimal Available { get; set; }
    }

    /// <summary>Attestation de solde de congé — شهادة رصيد العطل (A4).</summary>
    public sealed class LeaveBalanceCertificateDocument
    {
        private readonly LeaveBalanceCertificateModel _m;
        public LeaveBalanceCertificateDocument(LeaveBalanceCertificateModel model) { _m = model; }

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(11));

                page.Header().Column(col =>
                {
                    col.Item().Text(_m.CompanyName ?? string.Empty).FontSize(14).SemiBold();
                    LeaveDoc.Title(col, "Attestation de solde de congé", "شهادة رصيد العطل", 15);
                });

                page.Content().PaddingTop(24).Column(col =>
                {
                    col.Spacing(10);
                    LeaveDoc.Line(col, "Employé / الموظف :", _m.EmployeeName);
                    LeaveDoc.Line(col, "Année / السنة :", _m.Year.ToString(CultureInfo.InvariantCulture));
                    col.Item().PaddingTop(10);
                    LeaveDoc.Line(col, "Droit acquis / المكتسب :", Num(_m.Entitlement) + " jours");
                    LeaveDoc.Line(col, "Consommé / المستهلك :", Num(_m.Taken) + " jours");
                    LeaveDoc.Line(col, "Réservé / المحجوز :", Num(_m.Pending) + " jours");
                    LeaveDoc.Line(col, "Disponible / المتاح :", Num(_m.Available) + " jours", 13f);
                    col.Item().PaddingTop(40);
                    LeaveDoc.RightPair(col, "Signature et cachet", "التوقيع والختم");
                });

                page.Footer().Element(HouseFooter.Footer);   // 1.72.0: house footer
            });
        }

        private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Solde de tout compte — the leaver's end-of-service paper (A4): the leave owed and, since 0048,
    /// the loans and advances closed on it. A person signs it, so it is printed in ONE language at a
    /// time, French or Arabic (the program's language), like the payslip - never French and Arabic
    /// mixed in one text element (QuestPDF 2022.12 has no bidi and reversed the Arabic).
    /// </summary>
    public sealed class LeaveSettlementDocument
    {
        private readonly FinalSettlement _s;
        private readonly string _companyName;
        private readonly ExitLoanSettlement _loans;
        private readonly bool _arabic;
        private readonly int? _noticeDays;

        /// <summary>1.53.0: the items the leaver has not returned, each with its value and the user's tick
        /// (« déduire » / not). Null or empty = no equipment section. Never deducted automatically.</summary>
        public IReadOnlyList<ExitEquipmentLine> Equipment { get; set; }

        /// <summary>What the ticked items take from the amount left after the loans, and what stays owed.</summary>
        public static void EquipmentSplit(decimal amount, decimal loansWithheld, IReadOnlyList<ExitEquipmentLine> equipment,
            out decimal ticked, out decimal taken, out decimal owed)
        {
            ticked = equipment == null ? 0m : equipment.Where(e => e.Deduct).Sum(e => e.Value);
            decimal left = Math.Max(0m, amount - loansWithheld);
            taken = Math.Min(ticked, left);
            owed = ticked - taken;
        }

        public LeaveSettlementDocument(FinalSettlement settlement, string companyName) : this(settlement, companyName, null, false) { }

        public LeaveSettlementDocument(FinalSettlement settlement, string companyName, ExitLoanSettlement loans) : this(settlement, companyName, loans, false) { }

        /// <param name="loans">The leaver's loans and advances closed on this document (0048); null or empty = no loan section.</param>
        /// <param name="arabic">True = the Arabic version (right to left), false = the French version.</param>
        public LeaveSettlementDocument(FinalSettlement settlement, string companyName, ExitLoanSettlement loans, bool arabic)
            : this(settlement, companyName, loans, arabic, null) { }

        /// <param name="noticeDays">« Préavis (jours) » of this exit (1.50.0); null = not filled = the line is not printed at all.</param>
        public LeaveSettlementDocument(FinalSettlement settlement, string companyName, ExitLoanSettlement loans, bool arabic, int? noticeDays)
        {
            _s = settlement; _companyName = companyName; _loans = loans; _arabic = arabic; _noticeDays = noticeDays;
        }

        private void L(ColumnDescriptor col, string fr, string ar, string value, float size = 0f)
        {
            if (_arabic) LeaveDoc.LineAr(col, ar, value, size);
            else LeaveDoc.LineFr(col, fr, value, size);
        }

        private void Heading(ColumnDescriptor col, string fr, string ar, float size)
        {
            var t = _arabic ? col.Item().PaddingTop(6).AlignCenter().Text(ar) : col.Item().PaddingTop(6).AlignCenter().Text(fr);
            t.FontSize(size).Bold();
        }

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            bool ar = _arabic;
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(11));

                page.Header().Column(col =>
                {
                    var company = ar ? col.Item().AlignRight().Text(LeaveDoc.Value(_companyName)) : col.Item().Text(_companyName ?? string.Empty);
                    company.FontSize(14).SemiBold();
                    Heading(col, "Solde de tout compte", "تصفية كلّ الحسابات", 15);
                    Heading(col, "Reliquat de congé, prêts et avances", "رصيد العطل والقروض والتسبيقات", 11);
                });

                page.Content().PaddingTop(20).Column(col =>
                {
                    col.Spacing(9);
                    L(col, "Employé", "الموظّف", _s.EmployeeName);
                    L(col, "Date de sortie", "تاريخ المغادرة", D(_s.ExitDate));
                    // 1.50.0: printed ONLY when filled - empty means no line at all (no dash, no zero).
                    if (_noticeDays.HasValue)
                        L(col, "Préavis (jours)", "مهلة الإشعار (أيام)", _noticeDays.Value.ToString(CultureInfo.InvariantCulture));
                    col.Item().PaddingTop(8);
                    Heading(col, "Congé", "العطلة", 12);
                    L(col, "Droit acquis au prorata (jours)", "الحقّ المكتسب بالتناسب (أيام)", Num(_s.Acquired));
                    L(col, "Déjà pris (jours)", "المأخوذ (أيام)", Num(_s.Taken));
                    L(col, "Jours dus (jours)", "الأيام المستحقّة (أيام)", Num(_s.RemainingDays));
                    L(col, "Salaire mensuel", "الأجر الشهري", Pay(_s.MonthlySalary));
                    L(col, "Taux journalier", "الأجر اليومي", Pay(_s.DailyRate));
                    L(col, "Indemnité de congé due", "تعويض العطلة المستحقّ", Pay(_s.Amount), 13f);
                    decimal loansTaken = _loans != null && _loans.Lines.Count > 0 ? _loans.Withheld : 0m;
                    EquipmentSplit(_s.Amount, loansTaken, Equipment, out decimal eqTicked, out decimal eqTaken, out decimal eqOwed);
                    if (_loans != null && _loans.Lines.Count > 0)
                    {
                        // 0048: the leaver's loans and advances are closed HERE - taken from the
                        // end-of-service amount, up to it; any rest is named as owed outside payroll.
                        col.Item().PaddingTop(8);
                        Heading(col, "Prêts et avances", "القروض والتسبيقات", 12);
                        foreach (ExitLoanLine l in _loans.Lines)
                        {
                            bool advance = l.Type == OptiPaie.Core.Enums.LoanType.Advance;
                            L(col, advance ? "Avance sur salaire, reste dû" : "Prêt, reste dû",
                                advance ? "تسبيق على الأجر، الباقي" : "قرض، الباقي", Money(l.Outstanding));
                        }

                        L(col, "Retenu sur le solde", "المقتطع من التصفية", Money(_loans.Withheld));
                        if (_loans.NotCovered > 0m)
                            L(col, "Reste dû par l'employé, hors paie", "الباقي على الموظّف خارج الأجر", Money(_loans.NotCovered));
                        L(col, "Prêts et avances", "القروض والتسبيقات",
                            ar ? (_loans.NotCovered > 0m ? "مغلقة، الباقي يُسترجع خارج الأجر" : "مسدّدة")
                               : (_loans.NotCovered > 0m ? "Clôturés, reste à recouvrer" : "Soldés"));
                    }
                    if (Equipment != null && Equipment.Count > 0)
                    {
                        // 1.53.0: every item not returned, with its value; deducted ONLY where the user ticked it.
                        col.Item().PaddingTop(8);
                        Heading(col, "Matériel non rendu", "العتاد غير المُرجَع", 12);
                        foreach (ExitEquipmentLine e in Equipment)
                        {
                            if (ar)
                            {
                                // Three elements, each in ONE script: amount | item name | status (right to left).
                                ExitEquipmentLine item = e;
                                col.Item().Row(row =>
                                {
                                    row.RelativeItem().PaddingRight(8).AlignRight().Text(Money(item.Value));
                                    row.AutoItem().PaddingRight(8).AlignRight().Text(item.Deduct ? "مقتطع" : "غير مقتطع");
                                    row.AutoItem().AlignRight().Text(LeaveDoc.Value(item.Name) + " :").SemiBold();
                                });
                            }
                            else LeaveDoc.LineFr(col, e.Name + " (depuis le " + D(e.Since) + ")", Money(e.Value) + (e.Deduct ? "  (retenu)" : "  (non retenu)"));
                        }
                        L(col, "Valeur du matériel non rendu", "قيمة العتاد غير المُرجَع", Money(Equipment.Sum(e => e.Value)));
                        if (eqTicked > 0m)
                        {
                            L(col, "Matériel retenu sur le solde", "العتاد المقتطع من التصفية", Money(eqTaken));
                            if (eqOwed > 0m)
                                L(col, "Reste dû pour le matériel, hors paie", "الباقي عن العتاد خارج الأجر", Money(eqOwed));
                        }
                    }
                    col.Item().PaddingTop(6);
                    if (loansTaken > 0m || eqTaken > 0m)
                        L(col, "Net à payer au titre du solde", "الصافي الواجب دفعه", Money(Math.Max(0m, _s.Amount - loansTaken - eqTaken)), 14f);
                    else if (_loans != null && _loans.Lines.Count > 0)
                        L(col, "Net à payer au titre du solde", "الصافي الواجب دفعه", Money(Math.Max(0m, _s.Amount - _loans.Withheld)), 14f);
                    else
                        L(col, "Net à payer au titre du solde", "الصافي الواجب دفعه", Pay(_s.Amount), 14f);

                    col.Item().PaddingTop(36).Row(row =>
                    {
                        if (ar)
                        {
                            row.RelativeItem().AlignLeft().Text("توقيع الموظّف").SemiBold();
                            row.RelativeItem().AlignRight().Text("التوقيع والختم").SemiBold();
                        }
                        else
                        {
                            row.RelativeItem().AlignLeft().Text("Signature de l'employé").SemiBold();
                            row.RelativeItem().AlignRight().Text("Signature et cachet").SemiBold();
                        }
                    });
                });

                page.Footer().Element(HouseFooter.Footer);   // 1.72.0: house footer
            });
        }

        private static string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
        private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        private static string Money(decimal v) => v.ToString("0.00", CultureInfo.InvariantCulture) + " DA";

        private string Pay(decimal v) => PayText(v, _s.ShowSalary);

        /// <summary>The EXACT salary-derived string drawn on the settlement — the figure, or the
        /// masked placeholder for a role without ViewSalary. Public for the salary-exposure sweep.</summary>
        public static string PayText(decimal v, bool showSalary) =>
            OptiPaie.Core.Security.SalaryVisibility.Text(v, showSalary, CultureInfo.InvariantCulture, "0.##");
    }
}
