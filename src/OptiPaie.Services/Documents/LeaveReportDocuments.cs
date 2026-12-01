using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ClosedXML.Excel;
using OptiPaie.Common.Text;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// The leave reports (1.48), in French or Arabic: balances of everyone at a date, leave taken over a
    /// period (by employee and by department), and the « attestation de solde de congé » of one employee.
    /// Same rules as the month-end documents: every Arabic text and every number in its OWN element, an
    /// Arabic value with digits fixed once, and only figures the program stands behind.
    /// </summary>
    internal static class LeaveReportLayout
    {
        public static string Date(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        /// <summary>« Au 30/11/2026 » / « في 30/11/2026 »: the word and the date as two runs.</summary>
        public static void DateLine(ColumnDescriptor col, bool ar, string fr, string arWord, DateTime date, DateTime? to = null)
        {
            // Pieces in reading order; an Arabic page lays them out right to left (the PDF library has no
            // bidi), so « من 01/01/2026 إلى 30/11/2026 » reads in the right order from the right edge.
            var pieces = new List<(string Text, bool Value)> { (ar ? arWord : fr, false), (Date(date), true) };
            if (to.HasValue) { pieces.Add((ar ? "إلى" : "au", false)); pieces.Add((Date(to.Value), true)); }
            if (ar) pieces.Reverse();
            IContainer line = col.Item().PaddingTop(4);
            if (ar) line = line.AlignRight();
            line.Row(row =>
            {
                for (int i = 0; i < pieces.Count; i++)
                {
                    if (i > 0) row.ConstantItem(5);
                    TextSpanDescriptor t = row.AutoItem().Text(pieces[i].Text).FontSize(9.5f);
                    if (pieces[i].Value) t.SemiBold().FontColor(MonthCloseLayout.Ink); else t.FontColor(MonthCloseLayout.Muted);
                }
            });
        }

        /// <summary>
        /// Company block + title. Unlike the landscape month-end header, the identifiers are ONE text
        /// with spans so they wrap on a narrow (portrait) page instead of overflowing it.
        /// </summary>
        public static void Header(ColumnDescriptor col, MonthCloseCompany c, string title, bool arabic)
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    string name = arabic && !string.IsNullOrWhiteSpace(c?.NameAr) ? ArabicText.FixRtlDigits(c.NameAr) : c?.NameFr;
                    left.Item().Text(name ?? string.Empty).FontSize(13).SemiBold().FontColor(MonthCloseLayout.Accent);
                    string address = arabic && !string.IsNullOrWhiteSpace(c?.AddressAr) ? ArabicText.FixRtlDigits(c.AddressAr) : c?.AddressFr;
                    if (!string.IsNullOrWhiteSpace(address)) left.Item().Text(address).FontSize(8.5f).FontColor(MonthCloseLayout.Muted);
                    left.Item().PaddingTop(2).Text(t =>
                    {
                        foreach (var id in new[] { ("NIF", c?.Nif), ("NIS", c?.Nis), ("RC", c?.Rc), ("CNAS", c?.CnasEmployerNumber) })
                        {
                            if (string.IsNullOrWhiteSpace(id.Item2)) continue;
                            // Label and value in ONE run joined by non-breaking spaces: a line breaks only between identifiers.
                            t.Span(id.Item1 + " " + id.Item2.Replace(" ", " ") + "    ").FontSize(8).FontColor(MonthCloseLayout.Ink);
                        }
                    });
                });
                row.ConstantItem(210).AlignRight().Text(title).FontSize(14).Bold().FontColor(MonthCloseLayout.Ink);
            });
            col.Item().PaddingTop(6).LineHorizontal(1).LineColor(MonthCloseLayout.Accent);
        }

        public static MonthCloseCompany Company(Company c) => c == null ? new MonthCloseCompany() : new MonthCloseCompany
        {
            Id = c.Id, NameFr = c.NameFr, NameAr = c.NameAr, AddressFr = c.AddressFr, AddressAr = c.AddressAr,
            Nif = c.Nif, Nis = c.Nis, Rc = c.Rc, CnasEmployerNumber = c.CnasEmployerNumber
        };

        public static string Category(PaymentCategory c, bool ar)
        {
            switch (c)
            {
                case PaymentCategory.EmployerPaid: return ar ? "مدفوعة من صاحب العمل" : "Payé par l'employeur";
                case PaymentCategory.SocialSecurity: return ar ? "الضمان الاجتماعي" : "CNAS";
                default: return ar ? "غير مدفوعة" : "Non payé";
            }
        }
    }

    /// <summary>SOLDES DE CONGÉS — every employee, at a date.</summary>
    public sealed class LeaveBalancesReportDocument : IDocument
    {
        private readonly MonthCloseCompany _company;
        private readonly DateTime _asOf;
        private readonly IReadOnlyList<LeaveBalance> _rows;
        private readonly bool _ar;

        public LeaveBalancesReportDocument(Company company, DateTime asOf, IReadOnlyList<LeaveBalance> rows, bool arabic)
        {
            _company = LeaveReportLayout.Company(company);
            _asOf = asOf.Date;
            _rows = rows ?? new List<LeaveBalance>();
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, true);
                page.Header().Column(col =>
                {
                    LeaveReportLayout.Header(col, _company, MonthCloseLayout.L(ar, "SOLDES DE CONGÉS", "أرصدة العطل"), ar);
                    LeaveReportLayout.DateLine(col, ar, "Situation au", "الوضعية في", _asOf);
                });
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().PaddingTop(8).Element(Table);
            });
        }

        private void Table(IContainer c)
        {
            string[] head = _ar
                ? new[] { "الاسم واللقب", "المصلحة", "المتبقي من السنوات السابقة", "حق السنة", "المكتسب إلى التاريخ", "المأخوذ", "المبرمج", "الرصيد المتاح" }
                : new[] { "Nom et prénom", "Service", "Reliquat", "Droit de l'année", "Acquis à la date", "Pris", "Planifié", "Disponible" };
            c.Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(2.6f); cd.RelativeColumn(1.6f);
                    for (int i = 0; i < 6; i++) cd.RelativeColumn(1.05f);
                });
                t.Header(h =>
                {
                    for (int i = 0; i < head.Length; i++)
                    {
                        if (i >= 2) MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                        else MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                    }
                });
                foreach (LeaveBalance b in _rows)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), b.EmployeeName);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), b.Department ?? string.Empty);
                    foreach (decimal v in new[] { b.Carried, b.Entitlement, b.EarnedToDate, b.TakenToDate, b.Booked, b.Available })
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.D(v));
                }
                MonthCloseLayout.Text(t.Cell().ColumnSpan(2).Element(MonthCloseLayout.TotalCell),
                    MonthCloseLayout.L(_ar, "TOTAL (" + _rows.Count + " salariés)", "المجموع"), true);
                foreach (decimal v in new[] { _rows.Sum(x => x.Carried), _rows.Sum(x => x.Entitlement), _rows.Sum(x => x.EarnedToDate),
                                              _rows.Sum(x => x.TakenToDate), _rows.Sum(x => x.Booked), _rows.Sum(x => x.Available) })
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.D(v), true);
            });
        }
    }

    /// <summary>CONGÉS PRIS — over a period, by employee and by department.</summary>
    public sealed class LeaveTakenReportDocument : IDocument
    {
        private readonly MonthCloseCompany _company;
        private readonly DateTime _from, _to;
        private readonly IReadOnlyList<LeaveTakenRow> _rows;
        private readonly bool _ar;

        public LeaveTakenReportDocument(Company company, DateTime from, DateTime to, IReadOnlyList<LeaveTakenRow> rows, bool arabic)
        {
            _company = LeaveReportLayout.Company(company);
            _from = from.Date; _to = to.Date;
            _rows = rows ?? new List<LeaveTakenRow>();
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, false);
                page.Header().Column(col =>
                {
                    LeaveReportLayout.Header(col, _company, MonthCloseLayout.L(ar, "CONGÉS PRIS", "العطل المأخوذة"), ar);
                    LeaveReportLayout.DateLine(col, ar, "Du", "من", _from, _to);
                });
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().Column(col =>
                {
                    MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Par salarié", "حسب الموظف"));
                    col.Item().Element(ByEmployee);
                    MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Par service", "حسب المصلحة"));
                    col.Item().Element(ByDepartment);
                });
            });
        }

        private string Type(LeaveTakenRow r) => _ar && !string.IsNullOrWhiteSpace(r.TypeLabelAr) ? r.TypeLabelAr : r.TypeLabelFr;
        private string Dept(string d) => string.IsNullOrWhiteSpace(d) ? MonthCloseLayout.L(_ar, "Sans service", "بدون مصلحة") : d;

        private void ByEmployee(IContainer c)
        {
            c.Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(2.6f); cd.RelativeColumn(1.8f); cd.RelativeColumn(2.6f); cd.RelativeColumn(1.6f); cd.RelativeColumn(0.8f); });
                t.Header(h =>
                {
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Nom et prénom", "الاسم واللقب"), true, 7.5f);
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Service", "المصلحة"), true, 7.5f);
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Type de congé", "نوع العطلة"), true, 7.5f);
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Prise en charge", "التكفل"), true, 7.5f);
                    MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Jours", "الأيام"), true, 7.5f);
                });
                foreach (LeaveTakenRow r in _rows)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.EmployeeName);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), Dept(r.Department));
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), Type(r));
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), LeaveReportLayout.Category(r.Category, _ar));
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.D(r.Days));
                }
                MonthCloseLayout.Text(t.Cell().ColumnSpan(4).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "TOTAL", "المجموع"), true);
                MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.D(_rows.Sum(x => x.Days)), true);
            });
        }

        private void ByDepartment(IContainer c)
        {
            var groups = _rows.GroupBy(r => new { D = Dept(r.Department), T = Type(r) })
                .Select(g => new { g.Key.D, g.Key.T, Employees = g.Select(x => x.EmployeeId).Distinct().Count(), Days = g.Sum(x => x.Days) })
                .OrderBy(x => x.D).ThenBy(x => x.T).ToList();
            c.Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(2.2f); cd.RelativeColumn(2.8f); cd.RelativeColumn(1f); cd.RelativeColumn(0.9f); });
                t.Header(h =>
                {
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Service", "المصلحة"), true, 7.5f);
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Type de congé", "نوع العطلة"), true, 7.5f);
                    MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Salariés", "الموظفون"), true, 7.5f);
                    MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Jours", "الأيام"), true, 7.5f);
                });
                foreach (var g in groups)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), g.D);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), g.T);
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), g.Employees.ToString(CultureInfo.InvariantCulture));
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.D(g.Days));
                }
                MonthCloseLayout.Text(t.Cell().ColumnSpan(3).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "TOTAL", "المجموع"), true);
                MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.D(groups.Sum(x => x.Days)), true);
            });
        }
    }

    /// <summary>ATTESTATION DE SOLDE DE CONGÉ — one employee, at a date, in French or Arabic.</summary>
    public sealed class LeaveBalanceAttestationDocument : IDocument
    {
        private readonly MonthCloseCompany _company;
        private readonly Employee _employee;
        private readonly LeaveBalance _b;
        private readonly bool _ar;

        public LeaveBalanceAttestationDocument(Company company, Employee employee, LeaveBalance balance, bool arabic)
        {
            _company = LeaveReportLayout.Company(company);
            _employee = employee ?? new Employee();
            _b = balance ?? new LeaveBalance();
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, false);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontFamily(DocumentFonts.Arabic).FontSize(10.5f));
                page.Header().Column(col =>
                {
                    LeaveReportLayout.Header(col, _company, MonthCloseLayout.L(ar, "ATTESTATION DE SOLDE DE CONGÉ", "شهادة رصيد العطلة"), ar);
                });
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().PaddingTop(18).Column(col =>
                {
                    col.Spacing(7);
                    Para(col, MonthCloseLayout.L(ar, "Nous soussignés attestons que :", "نشهد نحن الموقّعين أدناه أن :"));
                    Field(col, "Nom et prénom", "الاسم واللقب", Name());
                    Field(col, "Fonction", "الوظيفة", Function());
                    Field(col, "Date de recrutement", "تاريخ التوظيف", LeaveReportLayout.Date(_employee.HireDate));
                    col.Item().PaddingTop(6).Element(c => Para(c, MonthCloseLayout.L(ar, "dispose du solde de congé annuel suivant :", "يتوفر على رصيد العطلة السنوية التالي :")));
                    col.Item().PaddingTop(4).Border(0.6f).BorderColor(MonthCloseLayout.Line).Padding(10).Column(card =>
                    {
                        card.Spacing(6);
                        if (_b.Carried != 0m)
                            Amount(card, _b.FromOpening ? "Solde d'ouverture" : "Reliquat des années précédentes",
                                _b.FromOpening ? "الرصيد الافتتاحي" : "المتبقي من السنوات السابقة", _b.Carried);
                        Amount(card, "Droit de l'année " + _b.Year.ToString(CultureInfo.InvariantCulture), "حق السنة", _b.Entitlement);
                        Amount(card, "Acquis au " + LeaveReportLayout.Date(_b.AsOf), "المكتسب إلى التاريخ", _b.EarnedToDate);
                        Amount(card, "Jours pris", "الأيام المأخوذة", _b.TakenToDate);
                        if (_b.Booked != 0m) Amount(card, "Jours planifiés", "الأيام المبرمجة", _b.Booked);
                        card.Item().LineHorizontal(0.6f).LineColor(MonthCloseLayout.Accent);
                        Amount(card, "Solde disponible", "الرصيد المتاح", _b.Available, true);
                    });
                    LeaveReportLayout.DateLine(col, ar, "Situation arrêtée au", "الوضعية محددة في", _b.AsOf);
                    Para(col, MonthCloseLayout.L(ar, "La présente attestation est délivrée pour servir et valoir ce que de droit.",
                        "سُلّمت هذه الشهادة للمعني(ة) بالأمر قصد استعمالها عند الحاجة."));
                    IContainer sigBox = col.Item().PaddingTop(36);
                    sigBox = ar ? sigBox.AlignLeft() : sigBox.AlignRight();
                    sigBox.Width(200).Column(sig =>
                    {
                        sig.Item().Height(40);
                        sig.Item().BorderTop(0.6f).BorderColor(MonthCloseLayout.Line).PaddingTop(3).AlignCenter()
                            .Text(MonthCloseLayout.L(ar, "Signature et cachet", "التوقيع والختم")).FontSize(9).FontColor(MonthCloseLayout.Muted);
                    });
                });
            });
        }

        /// <summary>A paragraph in the page's language: right-aligned in Arabic.</summary>
        private void Para(ColumnDescriptor col, string text) => col.Item().Element(c => Para(c, text));

        private void Para(IContainer c, string text)
        {
            if (_ar) c.AlignRight().Text(text); else c.Text(text);
        }

        private string Name()
        {
            if (_ar && !string.IsNullOrWhiteSpace(_employee.LastNameAr)) return (_employee.LastNameAr + " " + _employee.FirstNameAr).Trim();
            return (_employee.LastNameFr + " " + _employee.FirstNameFr).Trim();
        }

        private string Function() => string.IsNullOrWhiteSpace(_employee.Poste) ? "—" : _employee.Poste;

        /// <summary>Label (in the page's language) and value, each in its own element.</summary>
        private void Field(ColumnDescriptor col, string fr, string ar, string value)
        {
            col.Item().Row(row =>
            {
                if (_ar)
                {
                    // Arabic: the label on the right, its value to its left (read right to left).
                    row.RelativeItem().AlignRight().Element(x => MonthCloseLayout.Text(x, value, false, 10.5f));
                    row.ConstantItem(12);
                    row.ConstantItem(140).AlignRight().Text(ar + " :").SemiBold();
                    return;
                }
                row.ConstantItem(150).Text(fr + " :").SemiBold();
                row.RelativeItem().Element(x => MonthCloseLayout.Text(x, value, false, 10.5f));
            });
        }

        private void Amount(ColumnDescriptor col, string fr, string ar, decimal days, bool strong = false)
        {
            col.Item().Row(row =>
            {
                if (_ar)
                {
                    // « 30 يوم » reads right to left: the unit on the left of the number, the label on the right.
                    row.ConstantItem(30).Text("يوم").FontColor(MonthCloseLayout.Muted);
                    TextSpanDescriptor va = row.ConstantItem(50).Text(MonthCloseLayout.D(days));
                    if (strong) va.SemiBold();
                    TextSpanDescriptor la = row.RelativeItem().AlignRight().Text(ar);
                    if (strong) la.SemiBold();
                    return;
                }
                TextSpanDescriptor l = row.RelativeItem().Text(fr);
                if (strong) l.SemiBold();
                TextSpanDescriptor v = row.ConstantItem(60).AlignRight().Text(MonthCloseLayout.D(days));
                if (strong) v.SemiBold();
                row.ConstantItem(6);
                row.ConstantItem(36).Text("jours").FontColor(MonthCloseLayout.Muted);
            });
        }
    }

    /// <summary>Excel exports of the two leave reports (Arabic sheets run right to left).</summary>
    public static class LeaveReportExcel
    {
        public static void SaveBalances(string path, Company company, DateTime asOf, IReadOnlyList<LeaveBalance> rows, bool arabic)
        {
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "أرصدة العطل" : "Soldes de congés");
                if (arabic) ws.RightToLeft = true;
                ws.Cell(1, 1).Value = (arabic && !string.IsNullOrWhiteSpace(company?.NameAr) ? company.NameAr : company?.NameFr) ?? string.Empty;
                ws.Cell(2, 1).Value = (arabic ? "الوضعية في " : "Situation au ") + asOf.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string[] head = arabic
                    ? new[] { "الاسم واللقب", "المصلحة", "المتبقي من السنوات السابقة", "حق السنة", "المكتسب إلى التاريخ", "المأخوذ", "المبرمج", "الرصيد المتاح" }
                    : new[] { "Nom et prénom", "Service", "Reliquat", "Droit de l'année", "Acquis à la date", "Pris", "Planifié", "Disponible" };
                for (int i = 0; i < head.Length; i++) ws.Cell(4, i + 1).Value = head[i];
                int r = 5;
                foreach (LeaveBalance b in rows)
                {
                    ws.Cell(r, 1).Value = b.EmployeeName;
                    ws.Cell(r, 2).Value = b.Department ?? string.Empty;
                    decimal[] v = { b.Carried, b.Entitlement, b.EarnedToDate, b.TakenToDate, b.Booked, b.Available };
                    for (int i = 0; i < v.Length; i++) ws.Cell(r, 3 + i).Value = v[i];
                    r++;
                }
                ws.Row(4).Style.Font.Bold = true;
                ws.Columns().AdjustToContents();
                wb.SaveAs(path);
            }
        }

        public static void SaveTaken(string path, Company company, DateTime from, DateTime to, IReadOnlyList<LeaveTakenRow> rows, bool arabic)
        {
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "العطل المأخوذة" : "Congés pris");
                if (arabic) ws.RightToLeft = true;
                ws.Cell(1, 1).Value = (arabic && !string.IsNullOrWhiteSpace(company?.NameAr) ? company.NameAr : company?.NameFr) ?? string.Empty;
                ws.Cell(2, 1).Value = (arabic ? "من " : "Du ") + from.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)
                    + (arabic ? " إلى " : " au ") + to.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                string[] head = arabic
                    ? new[] { "الاسم واللقب", "المصلحة", "نوع العطلة", "التكفل", "الأيام" }
                    : new[] { "Nom et prénom", "Service", "Type de congé", "Prise en charge", "Jours" };
                for (int i = 0; i < head.Length; i++) ws.Cell(4, i + 1).Value = head[i];
                int r = 5;
                foreach (LeaveTakenRow x in rows)
                {
                    ws.Cell(r, 1).Value = x.EmployeeName;
                    ws.Cell(r, 2).Value = x.Department ?? string.Empty;
                    ws.Cell(r, 3).Value = arabic && !string.IsNullOrWhiteSpace(x.TypeLabelAr) ? x.TypeLabelAr : x.TypeLabelFr;
                    ws.Cell(r, 4).Value = LeaveReportLayout.Category(x.Category, arabic);
                    ws.Cell(r, 5).Value = x.Days;
                    r++;
                }
                ws.Row(4).Style.Font.Bold = true;
                ws.Columns().AdjustToContents();
                wb.SaveAs(path);
            }
        }
    }
}
