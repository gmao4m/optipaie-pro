using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Text;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Enums;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// Shared layout of the month-end documents (livre de paie, IRG/CNAS totals, payment lists), in French or
    /// Arabic. QuestPDF 2022.12 has no bidi, so the Arabic rules of this project apply strictly:
    /// every Arabic text and every number sits in its OWN text element (never one mixed run), any Arabic
    /// value that may hold digits goes through <see cref="ArabicText.FixRtlDigits"/> once, and only the
    /// figures the program stands behind are printed — nothing internal or uncertain.
    /// </summary>
    internal static class MonthCloseLayout
    {
        public static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public const string Ink = "#1E2A33";
        public const string Muted = "#5B6670";
        public const string Line = "#C9D2DC";
        public const string HeadFill = "#E3EEE8";
        public const string TotalFill = "#F1F4F2";
        public const string Accent = "#0B5D3B";

        public static string M(decimal v) => v.ToString("N2", Fr);
        public static string D(decimal v) => v.ToString("0.##", Fr);

        public static string MonthName(int month, bool arabic)
        {
            if (!arabic) return Fr.TextInfo.ToTitleCase(Fr.DateTimeFormat.GetMonthName(month));
            string[] ar = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };
            return ar[month - 1];
        }

        /// <summary>Company block + title + period, each in its own element (no mixed run).</summary>
        public static void Header(ColumnDescriptor col, MonthCloseCompany c, string title, int year, int? month, bool arabic)
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    string name = arabic && !string.IsNullOrWhiteSpace(c?.NameAr) ? ArabicText.FixRtlDigits(c.NameAr) : c?.NameFr;
                    left.Item().Text(name ?? string.Empty).FontSize(13).SemiBold().FontColor(Accent);
                    string address = arabic && !string.IsNullOrWhiteSpace(c?.AddressAr) ? ArabicText.FixRtlDigits(c.AddressAr) : c?.AddressFr;
                    if (!string.IsNullOrWhiteSpace(address)) left.Item().Text(address).FontSize(8.5f).FontColor(Muted);
                    left.Item().PaddingTop(2).Row(ids =>
                    {
                        Id(ids, "NIF", c?.Nif);
                        Id(ids, "NIS", c?.Nis);
                        Id(ids, "RC", c?.Rc);
                        Id(ids, "CNAS", c?.CnasEmployerNumber);
                    });
                });
                row.ConstantItem(320).AlignRight().Column(right =>
                {
                    right.Item().AlignRight().Text(title).FontSize(15).Bold().FontColor(Ink);
                    right.Item().AlignRight().Row(p =>
                    {
                        if (month.HasValue)
                        {
                            p.AutoItem().Text(MonthName(month.Value, arabic)).FontSize(11).SemiBold().FontColor(Accent);
                            p.ConstantItem(5);
                        }
                        p.AutoItem().Text(year.ToString(CultureInfo.InvariantCulture)).FontSize(11).SemiBold().FontColor(Accent);
                    });
                });
            });
            col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Accent);
        }

        private static void Id(RowDescriptor row, string label, string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            row.AutoItem().Text(label + " ").FontSize(8).FontColor(Muted);
            row.AutoItem().PaddingRight(10).Text(value).FontSize(8).FontColor(Ink);
        }

        public static void Footer(IContainer c)
        {
            c.AlignCenter().Text(t =>
            {
                t.Span("OptiPaie PRO   ").FontSize(7.5f).FontColor("#9AA3AB");
                t.CurrentPageNumber().FontSize(7.5f).FontColor("#9AA3AB");
                t.Span(" / ").FontSize(7.5f).FontColor("#9AA3AB");
                t.TotalPages().FontSize(7.5f).FontColor("#9AA3AB");
            });
        }

        public static void SectionTitle(ColumnDescriptor col, string text)
        {
            col.Item().PaddingTop(12).PaddingBottom(4).Text(text).FontSize(11).SemiBold().FontColor(Accent);
        }

        public static IContainer Head(IContainer c) =>
            c.Background(HeadFill).Border(0.5f).BorderColor("#9FB5A8").PaddingVertical(3).PaddingHorizontal(4);

        public static IContainer Cell(IContainer c) =>
            c.BorderBottom(0.5f).BorderColor(Line).PaddingVertical(2.5f).PaddingHorizontal(4);

        public static IContainer TotalCell(IContainer c) =>
            c.Background(TotalFill).BorderTop(1).BorderColor(Accent).PaddingVertical(3).PaddingHorizontal(4);

        /// <summary>A text cell: one value, one run. Arabic text may wrap; an Arabic value with digits is fixed once.</summary>
        public static void Text(IContainer c, string text, bool bold = false, float size = 8f)
        {
            string s = text ?? string.Empty;
            if (SplitArabicSuffix(s, out string arabic, out string suffix))
            {
                // "عمل يوم الراحة +100 %": the rate is its own left-to-right run, the words their own run —
                // exactly as on the payslip, so no number or sign is ever reordered.
                c.Row(row =>
                {
                    TextSpanDescriptor a = row.AutoItem().Text(suffix).FontSize(size).FontColor(Ink);
                    if (bold) a.SemiBold();
                    row.ConstantItem(4);
                    TextSpanDescriptor b = row.RelativeItem().Text(arabic).FontSize(size).FontColor(Ink);
                    if (bold) b.SemiBold();
                });
                return;
            }

            if (ArabicText.ContainsArabic(s)) s = ArabicText.FixRtlDigits(s);
            TextSpanDescriptor span = c.Text(s).FontSize(size).FontColor(Ink);
            if (bold) span.SemiBold();
        }

        /// <summary>"عمل يوم الراحة +100 %" → ("عمل يوم الراحة", "+100 %"): Arabic words, then a short trailing part with a digit.</summary>
        public static bool SplitArabicSuffix(string text, out string arabic, out string suffix)
        {
            arabic = suffix = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            int last = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= '\u0600' && ch <= '\u06FF') last = i;
            }
            if (last < 0 || last == text.Length - 1) return false;
            string tail = text.Substring(last + 1).Trim();
            bool hasDigit = false;
            foreach (char ch in tail) if (char.IsDigit(ch)) { hasDigit = true; break; }
            if (!hasDigit || tail.Length > 16) return false;
            arabic = text.Substring(0, last + 1).Trim();
            suffix = tail;
            return true;
        }

        public static void Num(IContainer c, string text, bool bold = false, float size = 8f)
        {
            TextSpanDescriptor span = c.AlignRight().Text(text ?? string.Empty).FontSize(size).FontColor(Ink);
            if (bold) span.SemiBold();
        }

        public static string L(bool arabic, string fr, string ar) => arabic ? ar : fr;

        public static string Label(JournalLine l, bool arabic) => arabic && !string.IsNullOrWhiteSpace(l.LabelAr) ? l.LabelAr : l.LabelFr;
        public static string Label(JournalElementTotal l, bool arabic) => arabic && !string.IsNullOrWhiteSpace(l.LabelAr) ? l.LabelAr : l.LabelFr;

        public static void Page(PageDescriptor page, bool landscape)
        {
            DocumentFonts.EnsureRegistered();
            page.Size(landscape ? PageSizes.A4.Landscape() : PageSizes.A4);
            page.Margin(26);
            page.DefaultTextStyle(t => t.FontFamily(DocumentFonts.Arabic).FontSize(8.5f));
        }
    }

    /// <summary>LE LIVRE DE PAIE — the month (every employee, every element) or the year (per employee, per month).</summary>
    public sealed class PayrollJournalDocument : IDocument
    {
        private readonly PayrollJournal _j;
        private readonly bool _ar;

        public PayrollJournalDocument(PayrollJournal journal, bool arabic)
        {
            _j = journal ?? throw new ArgumentNullException(nameof(journal));
            if (!_j.Reconciled) throw new InvalidOperationException("Le livre de paie ne se réconcilie pas : impression refusée.");
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, true);
                page.Header().Column(col => MonthCloseLayout.Header(col, _j.Company,
                    _j.Month.HasValue ? MonthCloseLayout.L(ar, "LIVRE DE PAIE", "دفتر الأجور") : MonthCloseLayout.L(ar, "LIVRE DE PAIE ANNUEL", "دفتر الأجور السنوي"),
                    _j.Year, _j.Month, ar));
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().Column(col =>
                {
                    MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Récapitulatif par salarié", "الملخص حسب الموظف"));
                    col.Item().Element(Summary);
                    MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Totaux par rubrique", "المجاميع حسب العنصر"));
                    col.Item().Element(ElementTotals);
                    if (_j.Month.HasValue)
                    {
                        MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Détail par salarié", "التفصيل حسب الموظف"));
                        foreach (JournalRow r in _j.Rows)
                        {
                            col.Item().EnsureSpace(260).PaddingBottom(8).Element(c => Detail(c, r));
                        }
                    }
                    else
                    {
                        MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Totaux par mois", "المجاميع حسب الشهر"));
                        col.Item().Element(MonthTotals);
                    }
                });
            });
        }

        private string[] SummaryHead() => _ar
            ? new[] { "الرقم", "الاسم واللقب", "الأيام", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة", "اقتطاعات أخرى", "الصافي" }
            : new[] { "Matricule", "Nom et prénom", "Jours", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG", "Autres retenues", "Net à payer" };

        private void Summary(IContainer c)
        {
            string[] head = SummaryHead();
            c.Table(t =>
            {
                t.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(46); cd.RelativeColumn(2.4f); cd.ConstantColumn(36);
                    for (int i = 0; i < 8; i++) cd.RelativeColumn(1.15f);
                });
                t.Header(h =>
                {
                    for (int i = 0; i < head.Length; i++)
                    {
                        if (i >= 2) MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                        else MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                    }
                });
                foreach (JournalRow r in _j.Rows)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Matricule);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Name);
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.D(r.WorkedDays));
                    foreach (decimal v in new[] { r.Brut, r.Cotisable, r.CnasEmployee, r.CnasEmployer, r.Imposable, r.Irg, r.OtherDeductions, r.Net })
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.M(v));
                }
                JournalMonthTotal s = _j.Totals;
                MonthCloseLayout.Text(t.Cell().ColumnSpan(2).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "TOTAL", "المجموع"), true);
                t.Cell().Element(MonthCloseLayout.TotalCell);
                foreach (decimal v in new[] { s.Brut, s.Cotisable, s.CnasEmployee, s.CnasEmployer, s.Imposable, s.Irg, s.OtherDeductions, s.Net })
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(v), true);
            });
        }

        private void ElementTotals(IContainer c)
        {
            c.Width(520).Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(3f); cd.RelativeColumn(1.1f); cd.RelativeColumn(0.9f); cd.RelativeColumn(1.4f); });
                t.Header(h =>
                {
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Rubrique", "العنصر"), true, 7.5f);
                    MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Nature", "النوع"), true, 7.5f);
                    MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Salariés", "الموظفون"), true, 7.5f);
                    MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(_ar, "Montant", "المبلغ"), true, 7.5f);
                });
                foreach (JournalElementTotal e in _j.ElementTotals)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.Label(e, _ar));
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), e.ElementType == ElementType.Gain
                        ? MonthCloseLayout.L(_ar, "Gain", "استحقاق") : MonthCloseLayout.L(_ar, "Retenue", "اقتطاع"));
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), e.Employees.ToString(CultureInfo.InvariantCulture));
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.M(e.Amount));
                }
                void Total(string fr, string ar, decimal v)
                {
                    MonthCloseLayout.Text(t.Cell().ColumnSpan(3).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, fr, ar), true);
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(v), true);
                }
                Total("Total brut (gains)", "مجموع الإجمالي", _j.Totals.Brut);
                Total("Retenue CNAS salarié", "اشتراك العامل", _j.Totals.CnasEmployee);
                Total("IRG retenu", "الضريبة على الدخل المقتطعة", _j.Totals.Irg);
                Total("Autres retenues", "اقتطاعات أخرى", _j.Totals.OtherDeductions);
                Total("Net à payer", "الصافي للدفع", _j.Totals.Net);
                Total("CNAS employeur", "اشتراك صاحب العمل", _j.Totals.CnasEmployer);
            });
        }

        private void Detail(IContainer c, JournalRow r)
        {
            c.Border(0.5f).BorderColor(MonthCloseLayout.Line).Column(col =>
            {
                col.Item().Background(MonthCloseLayout.TotalFill).Padding(4).Row(row =>
                {
                    row.ConstantItem(48).Text(r.Matricule).SemiBold().FontSize(8.5f);
                    row.RelativeItem(2).Element(x => MonthCloseLayout.Text(x, r.Name, true, 8.5f));
                    row.RelativeItem(2).Element(x => MonthCloseLayout.Text(x, r.Function));
                    row.AutoItem().PaddingRight(4).Text(MonthCloseLayout.L(_ar, "Jours", "الأيام")).FontSize(7.5f).FontColor(MonthCloseLayout.Muted);
                    row.AutoItem().Text(MonthCloseLayout.D(r.WorkedDays) + (r.WorkableDays.HasValue ? " / " + MonthCloseLayout.D(r.WorkableDays.Value) : string.Empty)).FontSize(8);
                });
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cd => { cd.RelativeColumn(3.2f); cd.RelativeColumn(1.1f); cd.RelativeColumn(1f); cd.RelativeColumn(1.2f); cd.RelativeColumn(1.2f); });
                    t.Header(h =>
                    {
                        MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, "Rubrique", "العنصر"), true, 7f);
                        MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, "Base", "الأساس"), true, 7f);
                        MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, "Taux", "النسبة"), true, 7f);
                        MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, "Gain", "استحقاق"), true, 7f);
                        MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, "Retenue", "اقتطاع"), true, 7f);
                    });
                    foreach (JournalLine l in r.Lines)
                    {
                        bool gain = l.ElementType == ElementType.Gain;
                        MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.Label(l, _ar));
                        string b = l.Base.HasValue ? MonthCloseLayout.M(l.Base.Value) : l.Quantity.HasValue ? MonthCloseLayout.D(l.Quantity.Value) : string.Empty;
                        string rate = l.Rate.HasValue ? MonthCloseLayout.D(l.Rate.Value * 100m) + " %" : l.UnitPrice.HasValue ? MonthCloseLayout.M(l.UnitPrice.Value) : string.Empty;
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), b);
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), rate);
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), gain ? MonthCloseLayout.M(l.Amount) : string.Empty);
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), gain ? string.Empty : MonthCloseLayout.M(l.Amount));
                    }
                    void Row(string fr, string ar, decimal? gain, decimal? ret)
                    {
                        MonthCloseLayout.Text(t.Cell().ColumnSpan(3).Element(MonthCloseLayout.Cell), MonthCloseLayout.L(_ar, fr, ar));
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), gain.HasValue ? MonthCloseLayout.M(gain.Value) : string.Empty);
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), ret.HasValue ? MonthCloseLayout.M(ret.Value) : string.Empty);
                    }
                    Row("Retenue CNAS", "اشتراك الضمان الاجتماعي", null, r.CnasEmployee);
                    Row("IRG", "الضريبة على الدخل", null, r.Irg);
                    MonthCloseLayout.Text(t.Cell().ColumnSpan(3).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "Brut  ·  Net à payer", "الإجمالي  ·  الصافي"), true);
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(r.Brut), true);
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(r.Net), true);
                });
            });
        }

        private void MonthTotals(IContainer c)
        {
            string[] head = _ar
                ? new[] { "الشهر", "الكشوف", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة", "اقتطاعات أخرى", "الصافي" }
                : new[] { "Mois", "Bulletins", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG", "Autres retenues", "Net à payer" };
            c.Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.RelativeColumn(1.3f); cd.ConstantColumn(46); for (int i = 0; i < 8; i++) cd.RelativeColumn(1.15f); });
                t.Header(h =>
                {
                    for (int i = 0; i < head.Length; i++)
                    {
                        if (i >= 1) MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                        else MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                    }
                });
                foreach (JournalMonthTotal m in _j.MonthTotals)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.MonthName(m.Month, _ar));
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), m.Payslips.ToString(CultureInfo.InvariantCulture));
                    foreach (decimal v in new[] { m.Brut, m.Cotisable, m.CnasEmployee, m.CnasEmployer, m.Imposable, m.Irg, m.OtherDeductions, m.Net })
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.M(v));
                }
                JournalMonthTotal s = _j.Totals;
                MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "TOTAL", "المجموع"), true);
                MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), s.Payslips.ToString(CultureInfo.InvariantCulture), true);
                foreach (decimal v in new[] { s.Brut, s.Cotisable, s.CnasEmployee, s.CnasEmployer, s.Imposable, s.Irg, s.OtherDeductions, s.Net })
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(v), true);
            });
        }
    }

    /// <summary>IRG withheld (the G50 figure) and social contributions, month or year.</summary>
    public sealed class TaxTotalsDocument : IDocument
    {
        private readonly TaxTotals _t;
        private readonly bool _ar;

        public TaxTotalsDocument(TaxTotals totals, bool arabic)
        {
            _t = totals ?? throw new ArgumentNullException(nameof(totals));
            if (!_t.Reconciled) throw new InvalidOperationException("Les totaux ne se réconcilient pas : impression refusée.");
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, true);
                page.Header().Column(col => MonthCloseLayout.Header(col, _t.Company,
                    MonthCloseLayout.L(ar, "IRG ET COTISATIONS", "الضريبة والاشتراكات"), _t.Year, _t.Month, ar));
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().Column(col =>
                {
                    col.Item().PaddingTop(10).Row(row =>
                    {
                        row.RelativeItem().Element(c => Box(c,
                            MonthCloseLayout.L(ar, "IRG retenu sur traitements et salaires", "الضريبة على الدخل المقتطعة من الأجور"),
                            _t.Month.HasValue ? MonthCloseLayout.L(ar, "Montant à déclarer et verser (G50)", "المبلغ الواجب التصريح به ودفعه") : MonthCloseLayout.L(ar, "Total de l'année", "مجموع السنة"),
                            new[] { (MonthCloseLayout.L(ar, "Base imposable", "الوعاء الخاضع للضريبة"), _t.Totals.Imposable), (MonthCloseLayout.L(ar, "IRG retenu", "الضريبة المقتطعة"), _t.Totals.Irg) }));
                        row.ConstantItem(14);
                        row.RelativeItem().Element(c => Box(c,
                            MonthCloseLayout.L(ar, "Cotisations de sécurité sociale (CNAS)", "اشتراكات الضمان الاجتماعي"),
                            MonthCloseLayout.L(ar, "Montant à verser à la CNAS", "المبلغ الواجب دفعه للضمان الاجتماعي"),
                            new[]
                            {
                                (MonthCloseLayout.L(ar, "Assiette cotisable", "الوعاء الخاضع للاشتراك"), _t.Totals.Cotisable),
                                (MonthCloseLayout.L(ar, "Part salariale", "حصة العامل"), _t.Totals.CnasEmployee),
                                (MonthCloseLayout.L(ar, "Part patronale", "حصة صاحب العمل"), _t.Totals.CnasEmployer),
                                (MonthCloseLayout.L(ar, "Total", "المجموع"), _t.Totals.CnasEmployee + _t.Totals.CnasEmployer)
                            }));
                    });

                    MonthCloseLayout.SectionTitle(col, MonthCloseLayout.L(ar, "Détail par salarié", "التفصيل حسب الموظف"));
                    col.Item().Element(Table);
                });
            });
        }

        private static void Box(IContainer c, string title, string subtitle, (string, decimal)[] lines)
        {
            c.Border(1).BorderColor(MonthCloseLayout.Accent).Padding(8).Column(col =>
            {
                col.Item().Element(x => MonthCloseLayout.Text(x, title, true, 9.5f));
                col.Item().PaddingBottom(4).Element(x => MonthCloseLayout.Text(x, subtitle, false, 7.5f));
                for (int i = 0; i < lines.Length; i++)
                {
                    bool last = i == lines.Length - 1;
                    col.Item().PaddingTop(2).Row(r =>
                    {
                        r.RelativeItem().Element(x => MonthCloseLayout.Text(x, lines[i].Item1, last, 8.5f));
                        r.ConstantItem(110).Element(x => MonthCloseLayout.Num(x, MonthCloseLayout.M(lines[i].Item2), last, last ? 11f : 8.5f));
                    });
                }
            });
        }

        private void Table(IContainer c)
        {
            string[] head = _ar
                ? new[] { "الرقم", "الاسم واللقب", "رقم الضمان الاجتماعي", "الإجمالي", "الخاضع للاشتراك", "اشتراك العامل", "اشتراك صاحب العمل", "الخاضع للضريبة", "الضريبة المقتطعة" }
                : new[] { "Matricule", "Nom et prénom", "N° Sécurité sociale", "Brut", "Cotisable", "CNAS salarié", "CNAS employeur", "Imposable", "IRG retenu" };
            c.Table(t =>
            {
                t.ColumnsDefinition(cd => { cd.ConstantColumn(46); cd.RelativeColumn(2.2f); cd.RelativeColumn(1.3f); for (int i = 0; i < 6; i++) cd.RelativeColumn(1.1f); });
                t.Header(h =>
                {
                    for (int i = 0; i < head.Length; i++)
                    {
                        if (i >= 3) MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                        else MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), head[i], true, 7.5f);
                    }
                });
                foreach (TaxRow r in _t.Rows)
                {
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Matricule);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Name);
                    MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Nss);
                    foreach (decimal v in new[] { r.Brut, r.Cotisable, r.CnasEmployee, r.CnasEmployer, r.Imposable, r.Irg })
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.M(v));
                }
                MonthCloseLayout.Text(t.Cell().ColumnSpan(2).Element(MonthCloseLayout.TotalCell), MonthCloseLayout.L(_ar, "TOTAL", "المجموع"), true);
                t.Cell().Element(MonthCloseLayout.TotalCell);
                foreach (decimal v in new[] { _t.Totals.Brut, _t.Totals.Cotisable, _t.Totals.CnasEmployee, _t.Totals.CnasEmployer, _t.Totals.Imposable, _t.Totals.Irg })
                    MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(v), true);
            });
        }
    }

    /// <summary>One payment list of the month: bank transfer order, CCP list, cash or cheque state.</summary>
    public sealed class PaymentListDocument : IDocument
    {
        private readonly PaymentLists _lists;
        private readonly PaymentChannel _channel;
        private readonly bool _ar;

        public PaymentListDocument(PaymentLists lists, PaymentChannel channel, bool arabic)
        {
            _lists = lists ?? throw new ArgumentNullException(nameof(lists));
            _channel = channel;
            _ar = arabic;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public static string FormatRib(string digits)
        {
            if (string.IsNullOrEmpty(digits) || digits.Length != 20) return digits ?? string.Empty;
            return digits.Substring(0, 3) + " " + digits.Substring(3, 5) + " " + digits.Substring(8, 10) + " " + digits.Substring(18, 2);
        }

        public void Compose(IDocumentContainer container)
        {
            bool ar = _ar;
            PaymentList list = _lists.Get(_channel);
            bool account = _channel == PaymentChannel.Bank || _channel == PaymentChannel.Ccp;
            container.Page(page =>
            {
                MonthCloseLayout.Page(page, false);
                page.Header().Column(col => MonthCloseLayout.Header(col, _lists.Company, MonthCloseService.ChannelTitle(_channel, ar).ToUpperInvariant(),
                    _lists.Year, _lists.Month, ar));
                page.Footer().Element(MonthCloseLayout.Footer);
                page.Content().Column(col =>
                {
                    if (account && !string.IsNullOrWhiteSpace(_lists.Company?.BankAccount))
                    {
                        col.Item().PaddingTop(8).Row(r =>
                        {
                            r.AutoItem().PaddingRight(6).Element(x => MonthCloseLayout.Text(x, MonthCloseLayout.L(ar, "Compte à débiter", "الحساب المدين"), true, 9));
                            r.AutoItem().Text(FormatRib(MonthCloseService.Digits(_lists.Company.BankAccount))).FontSize(9);
                            if (!string.IsNullOrWhiteSpace(_lists.Company.Bank))
                            {
                                r.AutoItem().PaddingLeft(8).Element(x => MonthCloseLayout.Text(x, _lists.Company.Bank, false, 9));
                            }
                        });
                    }

                    col.Item().PaddingTop(10).Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            cd.ConstantColumn(26); cd.ConstantColumn(48); cd.RelativeColumn(2.6f);
                            if (account) { cd.ConstantColumn(40); cd.RelativeColumn(2.2f); }
                            cd.RelativeColumn(1.3f);
                            if (!account) cd.RelativeColumn(1.6f);
                        });
                        t.Header(h =>
                        {
                            MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), "N°", true, 7.5f);
                            MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(ar, "Matricule", "الرقم"), true, 7.5f);
                            MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(ar, "Nom et prénom", "الاسم واللقب"), true, 7.5f);
                            if (account)
                            {
                                MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(ar, "Banque", "البنك"), true, 7.5f);
                                MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), _channel == PaymentChannel.Ccp ? "RIP" : "RIB", true, 7.5f);
                            }
                            MonthCloseLayout.Num(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(ar, "Montant", "المبلغ"), true, 7.5f);
                            if (!account) MonthCloseLayout.Text(h.Cell().Element(MonthCloseLayout.Head), MonthCloseLayout.L(ar, "Émargement", "الإمضاء"), true, 7.5f);
                        });
                        int n = 0;
                        foreach (PaymentRow r in list.Rows)
                        {
                            n++;
                            MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), n.ToString(CultureInfo.InvariantCulture));
                            MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Matricule);
                            MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.Name);
                            if (account)
                            {
                                MonthCloseLayout.Text(t.Cell().Element(MonthCloseLayout.Cell), r.BankCode);
                                t.Cell().Element(MonthCloseLayout.Cell).Text(FormatRib(r.Account)).FontSize(8).FontColor(MonthCloseLayout.Ink);
                            }
                            MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.Cell), MonthCloseLayout.M(r.Net));
                            if (!account) t.Cell().Element(c => c.BorderBottom(0.5f).BorderLeft(0.5f).BorderColor(MonthCloseLayout.Line).MinHeight(26));
                        }
                        int span = account ? 5 : 3;
                        MonthCloseLayout.Text(t.Cell().ColumnSpan((uint)span).Element(MonthCloseLayout.TotalCell),
                            MonthCloseLayout.L(ar, "TOTAL", "المجموع"), true, 9);
                        MonthCloseLayout.Num(t.Cell().Element(MonthCloseLayout.TotalCell), MonthCloseLayout.M(list.Total), true, 9);
                        if (!account) t.Cell().Element(MonthCloseLayout.TotalCell);
                    });

                    col.Item().PaddingTop(6).Row(r =>
                    {
                        r.AutoItem().PaddingRight(6).Element(x => MonthCloseLayout.Text(x, MonthCloseLayout.L(ar, "Nombre de bénéficiaires", "عدد المستفيدين"), false, 8.5f));
                        r.AutoItem().Text(list.Count.ToString(CultureInfo.InvariantCulture)).FontSize(8.5f).SemiBold();
                    });

                    col.Item().PaddingTop(28).Row(r =>
                    {
                        r.RelativeItem().Element(x => MonthCloseLayout.Text(x, MonthCloseLayout.L(ar, "Fait à ………………………  le ………………………", "حرّر بـ ………………………  في ………………………"), false, 9));
                        r.RelativeItem().AlignRight().Element(x => MonthCloseLayout.Text(x, MonthCloseLayout.L(ar, "Cachet et signature", "الختم والإمضاء"), true, 9));
                    });
                });
            });
        }
    }
}
