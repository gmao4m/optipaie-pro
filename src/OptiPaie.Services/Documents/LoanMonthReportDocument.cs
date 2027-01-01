using System.Globalization;
using System.Linq;
using OptiPaie.Core.Dtos;
using QuestPDF.Drawing;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// 1.50.0 — « Avances et prêts du mois », printed in ONE language (French or Arabic) through the
    /// same rule as the payslip and the end-of-service paper: every Arabic text sits alone in its own
    /// element, every amount in its own element, nothing mixed (QuestPDF 2022.12 has no bidi). Three
    /// figures on top, then one table; the table's totals are the three figures.
    /// </summary>
    public sealed class LoanMonthReportDocument : IDocument
    {
        private static readonly NumberFormatInfo Num = new NumberFormatInfo { NumberGroupSeparator = " ", NumberDecimalSeparator = ",", NumberDecimalDigits = 2 };

        private static readonly string[] MonthsFr = { "janvier", "février", "mars", "avril", "mai", "juin", "juillet", "août", "septembre", "octobre", "novembre", "décembre" };
        private static readonly string[] MonthsAr = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        private readonly LoanMonthReport _r;
        private readonly bool _ar;
        private readonly System.Collections.Generic.IReadOnlyList<LoanMonthReportRow> _rows;

        /// <param name="rows">The rows to print (the screen's filter); null = every row.</param>
        public LoanMonthReportDocument(LoanMonthReport report, bool arabic, System.Collections.Generic.IReadOnlyList<LoanMonthReportRow> rows = null)
        {
            _r = report;
            _ar = arabic;
            _rows = rows ?? report.Rows;
        }

        public DocumentMetadata GetMetadata() => DocumentMetadata.Default;

        public static string Money(decimal v) => v.ToString("N2", Num);

        public static string MonthName(int month, bool arabic) => arabic ? MonthsAr[month - 1] : MonthsFr[month - 1];

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(10.5f));

                page.Header().Column(col =>
                {
                    string company = _ar && !string.IsNullOrWhiteSpace(_r.CompanyNameAr) ? _r.CompanyNameAr : _r.CompanyName ?? string.Empty;
                    Aligned(col.Item(), LeaveDoc.Value(company)).FontSize(13).SemiBold();
                    col.Item().PaddingTop(6).AlignCenter().Text(_ar ? "التسبيقات والقروض" : "Avances et prêts").FontSize(15).Bold();
                    // The period: month name and year in two separate elements (never mixed).
                    col.Item().AlignCenter().Row(row =>
                    {
                        if (_ar)
                        {
                            row.AutoItem().Text(_r.Year.ToString(CultureInfo.InvariantCulture)).FontSize(11);
                            row.AutoItem().PaddingLeft(4).Text(MonthName(_r.Month, true)).FontSize(11);
                        }
                        else
                        {
                            row.AutoItem().Text(MonthName(_r.Month, false) + " " + _r.Year).FontSize(11);
                        }
                    });
                });

                page.Content().PaddingTop(16).Column(col =>
                {
                    col.Spacing(12);

                    // The three figures, each alone in its own box.
                    col.Item().Row(row =>
                    {
                        row.Spacing(10);
                        var boxes = new[]
                        {
                            new { Fr = "Avances et prêts dont la première retenue est ce mois-ci", Ar = "تسبيقات وقروض يبدأ اقتطاعها هذا الشهر", V = _r.GrantedThisMonth },
                            new { Fr = "Total remboursé ce mois", Ar = "مجموع المسدَّد هذا الشهر", V = _r.RepaidThisMonth },
                            new { Fr = "Total encore dû", Ar = "مجموع الباقي", V = _r.OwedToday }
                        };
                        foreach (var b in _ar ? boxes.Reverse() : boxes)
                        {
                            row.RelativeItem().Border(1).BorderColor(Colors.Grey.Lighten2).Padding(10).Column(c =>
                            {
                                Aligned(c.Item(), _ar ? b.Ar : b.Fr).FontSize(9.5f).FontColor(Colors.Grey.Darken2);
                                Aligned(c.Item().PaddingTop(4), Money(b.V)).FontSize(17).Bold();
                            });
                        }
                    });

                    // One table.
                    col.Item().Table(t =>
                    {
                        string[] heads = _ar
                            ? new[] { "القسط القادم", "الباقي", "المسدَّد", "الممنوح", "الموظّف" }
                            : new[] { "Employé", "Accordé", "Remboursé", "Reste dû", "Prochaine échéance" };
                        t.ColumnsDefinition(c =>
                        {
                            if (_ar) { c.RelativeColumn(1.6f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(2f); }
                            else { c.RelativeColumn(2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.6f); }
                        });

                        foreach (string h in heads)
                            Aligned(t.Cell().Background(Colors.Grey.Lighten3).Padding(5), h).SemiBold();

                        foreach (LoanMonthReportRow r in _rows)
                        {
                            string next = r.NextYear.HasValue ? r.NextMonth.Value.ToString("00") + "/" + r.NextYear.Value + "  ·  " + Money(r.NextAmount) : "—";
                            string[] cells = { r.EmployeeName ?? string.Empty, Money(r.Granted), Money(r.Repaid), Money(r.Owed), next };
                            if (_ar) cells = cells.Reverse().ToArray();
                            foreach (string v in cells)
                                Aligned(t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten2).Padding(5), LeaveDoc.Value(v));
                        }

                        // The totals: the three figures, column by column.
                        string[] total = { _ar ? "المجموع" : "Total", Money(_rows.Sum(x => x.Granted)), Money(_rows.Sum(x => x.Repaid)), Money(_rows.Sum(x => x.Owed)), string.Empty };
                        if (_ar) total = total.Reverse().ToArray();
                        foreach (string v in total)
                            Aligned(t.Cell().BorderTop(1).Padding(5), v).Bold();
                    });

                    // Where the month's repayments came from (one line per source, each alone).
                    col.Item().PaddingTop(4).Column(c =>
                    {
                        Pair(c, "Retenu sur les bulletins de paie", "المقتطع من كشوف الأجور", _r.RepaidOnPayslips);
                        Pair(c, "Remboursé en espèces", "المسدَّد نقدًا", _r.RepaidByHand);
                        Pair(c, "Retenu sur un solde de tout compte", "المقتطع من تصفية كلّ الحسابات", _r.RepaidAtExit);
                    });
                    col.Item().Element(c => HouseHeader.Signature(c, _ar));   // 1.73.0: the house signature block
                });

                page.Footer().Element(HouseFooter.Footer);   // 1.72.0: house footer
            });
        }

        private TextSpanDescriptor Aligned(IContainer c, string text) => _ar ? c.AlignRight().Text(text ?? string.Empty) : c.Text(text ?? string.Empty);

        private void Pair(ColumnDescriptor col, string fr, string ar, decimal value)
        {
            col.Item().Row(row =>
            {
                if (_ar)
                {
                    row.RelativeItem().AlignRight().PaddingRight(8).Text(Money(value));
                    row.AutoItem().AlignRight().Text(ar + " :");
                }
                else
                {
                    row.AutoItem().Text(fr + " :");
                    row.RelativeItem().PaddingLeft(8).Text(Money(value));
                }
            });
        }
    }
}
