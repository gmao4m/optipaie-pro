using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>One line of the simple pay sheet: a label and its amount.</summary>
    public sealed class PaySheetLine
    {
        public PaySheetLine() { }

        public PaySheetLine(string label, decimal amount)
        {
            Label = label;
            Amount = amount;
        }

        public string Label { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>Everything the simple pay sheet prints, already in the sheet's language. It computes nothing.</summary>
    public sealed class PaySheetModel
    {
        public bool IsArabic { get; set; }
        public string CompanyName { get; set; }
        public string CompanyAddress { get; set; }
        public string EmployeeName { get; set; }
        public string Matricule { get; set; }
        public string Poste { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        /// <summary>1.67.0: « 15/11/2026 – 14/12/2026 » when the sheet pays a period that is not the calendar month.</summary>
        public string PeriodDates { get; set; }

        /// <summary>« 24 / 31 », or empty when the month's divisor is not known.</summary>
        public string DaysText { get; set; }

        /// <summary>What he earned, line by line (base salary first).</summary>
        public List<PaySheetLine> Earned { get; } = new List<PaySheetLine>();

        /// <summary>His own deductions, one by one (absence, advance, loan, anything entered).</summary>
        public List<PaySheetLine> Deductions { get; } = new List<PaySheetLine>();

        /// <summary>What he receives: the payslip's own net, as calculated and saved.</summary>
        public decimal Net { get; set; }

        /// <summary>1.63.0: the title in the green bar; null = « RELEVÉ DE PAIE » / « كشف الأجر » (the end-of-service paper sets its own).</summary>
        public string TitleFr { get; set; }
        public string TitleAr { get; set; }

        /// <summary>1.63.0: extra lines printed under the net (e.g. « Date de sortie »); none by default.</summary>
        public List<PaySheetLine> Facts { get; } = new List<PaySheetLine>();

        /// <summary>« Bulletin rectificatif » mark of a corrected payslip; null otherwise.</summary>
        public string RevisionMark { get; set; }

        public decimal TotalEarned => Earned.Sum(l => l.Amount);
        public decimal TotalDeductions => Deductions.Sum(l => l.Amount);

        /// <summary>
        /// 1.63.0 - the solde de tout compte of an employee « sans contrat », on the simple pay sheet (owner's decision):
        /// earned = the leave indemnity due; deductions = the loans/advances and the unreturned items withheld (exactly
        /// what the official paper withholds, the same split); net = what he receives. Nothing is computed differently.
        /// </summary>
        public static PaySheetModel ExitSettlement(OptiPaie.Core.Dtos.FinalSettlement s, OptiPaie.Core.Entities.Employee e,
            string companyName, string companyAddress, OptiPaie.Core.Dtos.ExitLoanSettlement loans,
            IReadOnlyList<OptiPaie.Core.Dtos.ExitEquipmentLine> equipment, bool arabic)
        {
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            System.DateTime exit = s.ExitDate;
            var m = new PaySheetModel
            {
                IsArabic = arabic,
                CompanyName = companyName ?? string.Empty,
                CompanyAddress = companyAddress ?? string.Empty,
                EmployeeName = e == null ? (s.EmployeeName ?? string.Empty)
                    : arabic && !string.IsNullOrWhiteSpace(e.LastNameAr) ? (e.LastNameAr + " " + e.FirstNameAr).Trim()
                    : (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                Matricule = e == null || e.Id <= 0 ? null : e.Id.ToString("0000", fr),
                Poste = e?.Poste,
                Year = exit.Year,
                Month = exit.Month,
                TitleFr = "SOLDE DE TOUT COMPTE",
                TitleAr = "تصفية الحساب النهائية"
            };

            m.Earned.Add(new PaySheetLine(arabic ? "تعويض العطلة المستحقّ"
                : "Indemnité de congé due (" + s.RemainingDays.ToString("0.##", fr) + " j)", s.Amount));

            decimal withheld = loans != null && loans.Lines.Count > 0 ? loans.Withheld : 0m;
            if (withheld > 0m) m.Deductions.Add(new PaySheetLine(arabic ? "القروض والتسبيقات المقتطعة" : "Prêts et avances retenus", withheld));
            LeaveSettlementDocument.EquipmentSplit(s.Amount, withheld, equipment, out decimal ticked, out decimal taken, out decimal owed);
            if (taken > 0m) m.Deductions.Add(new PaySheetLine(arabic ? "العتاد غير المُرجَع المقتطع" : "Matériel non rendu retenu", taken));
            m.Net = s.Amount - withheld - taken;

            string date = exit.ToString("dd/MM/yyyy", fr);
            m.Facts.Add(new PaySheetLine((arabic ? "تاريخ المغادرة: " : "Date de sortie : ") + date, 0m));
            if (loans != null && loans.NotCovered > 0m)
                m.Facts.Add(new PaySheetLine((arabic ? "الباقي على الموظّف خارج الأجر (قروض): " : "Reste dû par l'employé, hors paie (prêts) : ")
                    + loans.NotCovered.ToString("N2", fr).Replace('\u202F', '\u00A0') + " DA", 0m));
            if (owed > 0m)
                m.Facts.Add(new PaySheetLine((arabic ? "الباقي عن العتاد خارج الأجر: " : "Reste dû pour le matériel, hors paie : ")
                    + owed.ToString("N2", fr).Replace('\u202F', '\u00A0') + " DA", 0m));
            return m;
        }
    }

    /// <summary>
    /// 1.63.0 - the SIMPLE PAY SHEET of an employee « sans contrat » (A4, one page), printed instead of the
    /// bulletin de paie: a bulletin full of zero CNAS / IRG lines looks broken. His name, the period, what he
    /// earned, his deductions one by one, what he receives, and the signature lines. French or Arabic.
    ///
    /// Arabic: QuestPDF 2022.12 has no bidi - every Arabic text and every number sits in its own element,
    /// and an Arabic value holding digits goes through FixRtlDigits once (see LeaveDoc). Presentation only:
    /// every figure comes from the saved payslip.
    /// </summary>
    public sealed class PaySheetDocument
    {
        private const string Green = "#0E3B2C";
        private const string Gold = "#E3B341";
        private const string Ink = "#182B26";
        private const string Muted = "#5B6B66";
        private const string Divider = "#E4E1DA";
        private const string Soft = "#F5F4F0";
        private const string White = "#FFFFFF";

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly string[] ArMonths =
            { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        private readonly PaySheetModel _m;

        public PaySheetDocument(PaySheetModel model)
        {
            _m = model;
        }

        private bool Ar => _m.IsArabic;
        private string T(string fr, string ar) => Ar ? ar : fr;

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(30);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(10).FontColor(Ink));
                page.Content().Column(col =>
                {
                    col.Item().Element(Header);
                    col.Item().PaddingTop(12).Element(Identity);
                    col.Item().PaddingTop(14).Element(c => Block(c, T("Ce qu'il a gagné", "ما كسبه"), _m.Earned, T("Total gagné", "مجموع ما كسبه"), _m.TotalEarned));
                    col.Item().PaddingTop(10).Element(c => Block(c, T("Ses retenues", "اقتطاعاته"), _m.Deductions, T("Total des retenues", "مجموع الاقتطاعات"), _m.TotalDeductions));
                    col.Item().PaddingTop(12).Element(NetBar);
                    col.Item().PaddingTop(8).Element(Note);
                    col.Item().PaddingTop(28).Element(Signatures);
                });
            });
        }

        private void Header(IContainer c)
        {
            c.Column(col =>
            {
                col.Item().Element(x => Aligned(x).Text(LeaveDoc.Value(_m.CompanyName)).FontSize(15).Bold().FontColor(Green));
                if (!string.IsNullOrWhiteSpace(_m.CompanyAddress))
                    col.Item().Element(x => Aligned(x).Text(LeaveDoc.Value(_m.CompanyAddress)).FontSize(9).FontColor(Muted));

                col.Item().PaddingTop(10).Background(Green).PaddingVertical(8).PaddingHorizontal(14).Row(row =>
                {
                    if (Ar)
                    {
                        row.AutoItem().AlignMiddle().Text(PeriodNumber()).FontSize(11).Bold().FontColor(Gold);
                        row.AutoItem().PaddingLeft(6).AlignMiddle().Text(ArMonth()).FontSize(11).Bold().FontColor(Gold);
                        row.RelativeItem().AlignMiddle().AlignRight().Text(string.IsNullOrWhiteSpace(_m.TitleAr) ? "كشف الأجر" : _m.TitleAr).FontSize(14).Bold().FontColor(White);
                    }
                    else
                    {
                        row.RelativeItem().AlignMiddle().Text(string.IsNullOrWhiteSpace(_m.TitleFr) ? "RELEVÉ DE PAIE" : _m.TitleFr).FontSize(14).Bold().FontColor(White);
                        row.AutoItem().AlignMiddle().Text("Période  ").FontSize(9).FontColor("#CDEADF");
                        row.AutoItem().AlignMiddle().Text(FrMonth()).FontSize(11).Bold().FontColor(Gold);
                    }
                });

                if (!string.IsNullOrEmpty(_m.PeriodDates))
                    col.Item().Background(Soft).PaddingTop(4).PaddingHorizontal(14)
                        .Element(x => Aligned(x).Text(T("Période : " + _m.PeriodDates, "الفترة: " + _m.PeriodDates)).FontSize(9.5f).SemiBold().FontColor(Green));

                col.Item().Background(Soft).PaddingVertical(4).PaddingHorizontal(14)
                    .Element(x => Aligned(x).Text(T("Employé sans contrat", "موظف بدون عقد")).FontSize(9.5f).SemiBold().FontColor(Green));

                if (!string.IsNullOrWhiteSpace(_m.RevisionMark))
                    col.Item().PaddingTop(4).Background(Gold).PaddingVertical(3).PaddingHorizontal(12)
                        .Element(x => Aligned(x).Text(LeaveDoc.Value(_m.RevisionMark)).FontSize(9).Bold().FontColor(Green));
            });
        }

        private void Identity(IContainer c)
        {
            c.Border(0.75f).BorderColor(Divider).Padding(8).Column(col =>
            {
                Pair(col, T("Nom et prénom", "الاسم واللقب"), _m.EmployeeName);
                Pair(col, T("Matricule", "الرقم"), _m.Matricule);
                if (!string.IsNullOrWhiteSpace(_m.Poste)) Pair(col, T("Fonction", "الوظيفة"), _m.Poste);
                if (!string.IsNullOrWhiteSpace(_m.DaysText)) Pair(col, T("Jours travaillés", "أيام العمل"), _m.DaysText);
            });
        }

        /// <summary>A label and its value, each in its own element (never mixed in one text).</summary>
        private void Pair(ColumnDescriptor col, string label, string value)
        {
            col.Item().PaddingVertical(2).Row(row =>
            {
                if (Ar)
                {
                    row.RelativeItem().AlignRight().PaddingRight(8).Text(LeaveDoc.Value(Dash(value))).FontSize(10);
                    row.ConstantItem(110).AlignRight().Text(label).SemiBold().FontColor(Muted);
                }
                else
                {
                    row.ConstantItem(110).Text(label).SemiBold().FontColor(Muted);
                    row.RelativeItem().PaddingLeft(8).Text(LeaveDoc.Value(Dash(value))).FontSize(10);
                }
            });
        }

        private void Block(IContainer c, string title, List<PaySheetLine> lines, string totalLabel, decimal total)
        {
            c.Border(0.6f).BorderColor(Divider).Column(col =>
            {
                col.Item().Background(Soft).PaddingVertical(5).PaddingHorizontal(10)
                    .Element(x => Aligned(x).Text(title).FontSize(10).Bold().FontColor(Green));
                if (lines.Count == 0)
                    col.Item().PaddingVertical(5).PaddingHorizontal(10).Element(x => Aligned(x).Text(T("Aucune", "لا شيء")).FontColor(Muted));
                foreach (PaySheetLine l in lines)
                    col.Item().BorderBottom(0.5f).BorderColor(Divider).PaddingVertical(4).PaddingHorizontal(10)
                        .Element(x => AmountRow(x, l.Label, l.Amount, false));
                col.Item().PaddingVertical(5).PaddingHorizontal(10).Element(x => AmountRow(x, totalLabel, total, true));
            });
        }

        private void AmountRow(IContainer c, string label, decimal amount, bool strong)
        {
            c.Row(row =>
            {
                if (Ar)
                {
                    // The number and « دج » in their own elements: digits inside an Arabic text come out reversed.
                    row.ConstantItem(130).AlignLeft().Row(r =>
                    {
                        var a = r.AutoItem().Text(Money(amount));
                        if (strong) a.Bold();
                        r.AutoItem().PaddingLeft(4).Text("دج");
                    });
                    var l = row.RelativeItem().AlignRight().Text(LeaveDoc.Value(label));
                    if (strong) l.Bold();
                }
                else
                {
                    var l = row.RelativeItem().Text(label ?? string.Empty);
                    if (strong) l.Bold();
                    var a = row.ConstantItem(130).AlignRight().Text(Money(amount) + " DA");
                    if (strong) a.Bold();
                }
            });
        }

        private void NetBar(IContainer c)
        {
            c.Background(Green).PaddingVertical(11).PaddingHorizontal(16).Row(row =>
            {
                if (Ar)
                {
                    row.AutoItem().AlignMiddle().Text(Money(_m.Net)).FontSize(17).Bold().FontColor(White);
                    row.AutoItem().PaddingLeft(6).AlignMiddle().Text("دج").FontSize(13).Bold().FontColor(White);
                    row.RelativeItem().AlignMiddle().AlignRight().Text("ما يتقاضاه").FontSize(14).Bold().FontColor(White);
                }
                else
                {
                    row.RelativeItem().AlignMiddle().Text("NET À PAYER").FontSize(14).Bold().FontColor(White);
                    row.AutoItem().AlignMiddle().Text(Money(_m.Net) + " DA").FontSize(17).Bold().FontColor(White);
                }
            });
        }

        private void Note(IContainer c)
        {
            if (_m.Facts.Count > 0)
            {
                c.Column(col =>
                {
                    foreach (PaySheetLine f in _m.Facts)
                        col.Item().Element(x => Aligned(x).Text(LeaveDoc.Value(f.Label)).FontSize(9).FontColor(Ink));
                    col.Item().PaddingTop(4).Element(x => Aligned(x).Text(T(
                        "Aucune cotisation sociale et aucun impôt sur le revenu ne sont calculés pour cet employé.",
                        "لا تُحسب لهذا الموظف أي اشتراكات اجتماعية ولا ضريبة على الدخل.")).FontSize(8.5f).FontColor(Muted));
                });
                return;
            }

            Aligned(c).Text(T(
                "Aucune cotisation sociale et aucun impôt sur le revenu ne sont calculés pour cet employé.",
                "لا تُحسب لهذا الموظف أي اشتراكات اجتماعية ولا ضريبة على الدخل.")).FontSize(8.5f).FontColor(Muted);
        }

        private void Signatures(IContainer c)
        {
            c.Row(row =>
            {
                row.RelativeItem().Element(x => SignatureBox(x, T("Signature de l'employeur", "إمضاء صاحب العمل")));
                row.ConstantItem(60);
                row.RelativeItem().Element(x => SignatureBox(x, T("Signature de l'employé (reçu)", "إمضاء الموظف (استلمت)")));
            });
        }

        private static void SignatureBox(IContainer c, string label)
        {
            c.Column(col =>
            {
                col.Item().Height(48);
                col.Item().BorderTop(0.75f).BorderColor(Muted).PaddingTop(4).AlignCenter().Text(label).FontSize(9).FontColor(Muted);
            });
        }

        private IContainer Aligned(IContainer c) => Ar ? c.AlignRight() : c;

        // A plain no-break space between thousands: the bold face has no glyph for fr-FR's narrow one.
        private static readonly System.Globalization.NumberFormatInfo Amounts = new System.Globalization.NumberFormatInfo
        {
            NumberGroupSeparator = " ", NumberDecimalSeparator = ",", NumberGroupSizes = new[] { 3 }, NumberDecimalDigits = 2
        };

        private static string Money(decimal v) => v.ToString("N2", Amounts);
        private static string Dash(string v) => string.IsNullOrWhiteSpace(v) ? "—" : v;

        private string PeriodNumber() => _m.Year.ToString(CultureInfo.InvariantCulture);
        private string ArMonth() => _m.Month >= 1 && _m.Month <= 12 ? ArMonths[_m.Month - 1] : _m.Month.ToString("00", CultureInfo.InvariantCulture);

        private string FrMonth()
        {
            if (_m.Month < 1 || _m.Month > 12) return _m.Month.ToString("00", CultureInfo.InvariantCulture) + "/" + _m.Year;
            string month = Fr.DateTimeFormat.GetMonthName(_m.Month);
            return char.ToUpper(month[0], Fr) + month.Substring(1) + " " + _m.Year;
        }
    }
}
