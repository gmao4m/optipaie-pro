using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Desktop.Localization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    // ---- shared models ----------------------------------------------------

    public sealed class AttendanceSheetModel
    {
        public string CompanyName { get; set; }
        public string PeriodLabel { get; set; }
        /// <summary>1.65.0: the period as numbers, for the Arabic print (month name and year as separate runs).</summary>
        public int Year { get; set; }
        public int Month { get; set; }
        public int Days { get; set; }
        /// <summary>1.67.0: the day of the first column (null = the 1st of the month).</summary>
        public System.DateTime? FirstDay { get; set; }
        public string PeriodDates { get; set; }
        public string DayName(int d) => (FirstDay.HasValue ? FirstDay.Value.AddDays(d - 1).Day : d).ToString(CultureInfo.InvariantCulture);
        public List<AttendanceSheetRow> Rows { get; set; } = new List<AttendanceSheetRow>();
        public List<(string Letter, string Label)> Legend { get; set; } = new List<(string, string)>();
    }

    public sealed class AttendanceSheetRow
    {
        public string Name { get; set; }
        public string[] Day { get; set; } // Day[0] = day 1 …
    }

    public sealed class AttendanceSummaryModel
    {
        public string CompanyName { get; set; }
        public string PeriodLabel { get; set; }
        /// <summary>1.65.0: the period as numbers, for the Arabic print (month name and year as separate runs).</summary>
        public int Year { get; set; }
        public int Month { get; set; }
        public string PeriodDates { get; set; }
        public List<AttendanceSummaryRow> Rows { get; set; } = new List<AttendanceSummaryRow>();
        public AttendanceSummaryRow Totals { get; set; } = new AttendanceSummaryRow();
    }

    public sealed class AttendanceSummaryRow
    {
        public string Name { get; set; }
        public decimal DaysDue { get; set; }
        public decimal Worked { get; set; }
        public decimal Absent { get; set; }
        public decimal Leave { get; set; }
        public decimal Half { get; set; }
        public int Late { get; set; }
        public decimal Deduction { get; set; }
    }

    // ---- 1 · company monthly attendance SHEET (employees × days) ----------

    /// <summary>The month sheet a company files and posts: employees down, days across, one letter per
    /// day, with a legend. Landscape A4; QuestPDF paginates (~one page per 25 employees).</summary>
    public sealed class AttendanceSheetDocument
    {
        private readonly AttendanceSheetModel _m;
        private readonly bool _ar;
        public AttendanceSheetDocument(AttendanceSheetModel m, bool arabic = false) { _m = m; _ar = arabic; }

        /// <summary>The legend printed under the sheet, in the program language (the letters match the cells).</summary>
        public static List<(string Letter, string Label)> Legend(bool arabic) => arabic
            ? new List<(string, string)>
            {
                ("ح", "حاضر"),
                ("غ", "غائب"),
                ("ب", "غياب مبرَّر"),
                ("ع", "عطلة"),
                ("½", "نصف يوم"),
                ("ت", "متأخر"),
                ("م", "مهمة"),
                ("ش", "عمل يوم راحة"),
            }
            // French legend, as printed before 1.65.0.
            : new List<(string, string)>
            {
                ("P", "Présent"),
                ("A", "Absent"),
                ("J", "Absence justifiée"),
                ("C", "Congé"),
                ("½", "Demi-journée"),
                ("R", "Retard"),
                ("M", "Mission"),
                ("T", "Repos travaillé"),
            };

        public void Compose(IDocumentContainer container)
        {
            if (_ar)
            {
                ComposeArabic(container);
                return;
            }

            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(20);
                page.DefaultTextStyle(t => t.FontSize(7.5f));

                page.Header().Column(col =>
                {
                    col.Item().Text(_m.CompanyName ?? string.Empty).FontSize(13).SemiBold();
                    col.Item().Text("Feuille de présence   ·   " + _m.PeriodLabel).FontSize(9);
                });

                page.Content().PaddingTop(8).Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(5);
                            for (int d = 0; d < _m.Days; d++) c.RelativeColumn(1);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Element(Head).Text("Employé");
                            for (int d = 1; d <= _m.Days; d++) h.Cell().Element(Head).AlignCenter().Text(_m.DayName(d));
                        });

                        foreach (AttendanceSheetRow r in _m.Rows)
                        {
                            table.Cell().Element(Body).Text(r.Name ?? string.Empty);
                            for (int d = 0; d < _m.Days; d++)
                                table.Cell().Element(Body).AlignCenter().Text(d < r.Day.Length ? r.Day[d] : string.Empty);
                        }
                    });

                    col.Item().PaddingTop(8).Text(t =>
                    {
                        t.Span("Légende :  ").SemiBold();
                        t.Span(string.Join("    ", _m.Legend.Select(l => l.Letter + " = " + l.Label)));
                    });
                });

                page.Footer().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        /// <summary>The sheet in Arabic: right to left (day 1 next to the names, on the right), Arabic face.</summary>
        private void ComposeArabic(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(20);
                ArabicPdf.Page(page);
                page.DefaultTextStyle(t => t.FontFamily(ArabicPdf.Font).FontSize(7.5f));

                page.Header().Column(col =>
                {
                    ArabicPdf.Text(col.Item(), _m.CompanyName, s => s.FontSize(13).SemiBold());
                    col.Item().Element(c => AttendanceArabic.TitleLine(c, "ورقة الحضور", _m.Month, _m.Year, 9, _m.PeriodDates));
                });

                page.Content().PaddingTop(8).Column(col =>
                {
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(c =>
                        {
                            c.RelativeColumn(5);
                            for (int d = 0; d < _m.Days; d++) c.RelativeColumn(1);
                        });

                        table.Header(h =>
                        {
                            h.Cell().Element(Head).Text("الموظف");
                            for (int d = 1; d <= _m.Days; d++) h.Cell().Element(Head).AlignCenter().Text(_m.DayName(d));
                        });

                        foreach (AttendanceSheetRow r in _m.Rows)
                        {
                            ArabicPdf.Text(table.Cell().Element(Body), r.Name);
                            for (int d = 0; d < _m.Days; d++)
                                table.Cell().Element(Body).AlignCenter().Text(d < r.Day.Length ? r.Day[d] ?? string.Empty : string.Empty);
                        }
                    });

                    col.Item().PaddingTop(8).Text(t =>
                    {
                        t.Span("المفتاح :").SemiBold();
                        foreach ((string letter, string label) in _m.Legend)
                        {
                            t.Span("    ");
                            ArabicPdf.Spans(t, letter + " = " + label);
                        }
                    });
                });

                page.Footer().ContentFromLeftToRight().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        private static IContainer Head(IContainer c) =>
            c.Background("#E8EDF2").Border(0.4f).BorderColor("#8A94A2").Padding(2).DefaultTextStyle(t => t.SemiBold());
        private static IContainer Body(IContainer c) => c.Border(0.4f).BorderColor("#C9D2DC").Padding(2);
    }

    /// <summary>1.65.0: the pieces the three attendance prints share in Arabic.</summary>
    internal static class AttendanceArabic
    {
        /// <summary>« ورقة الحضور · جانفي 2026 »: the title, the month and the year, each its own run.</summary>
        public static void TitleLine(IContainer c, string title, int month, int year, float size, string dates = null)
        {
            c.Text(t =>
            {
                t.Span(title).FontSize(size);
                t.Span("   ·   ").FontSize(size);
                t.Span(UiMonths.ArabicName(month)).FontSize(size);
                t.Span(" ").FontSize(size);
                t.Span(year.ToString(CultureInfo.InvariantCulture)).FontSize(size);
                // 1.67.0: « · من 15/12/2026 إلى 14/01/2027 », each date its own run between two words, so the first one is read first.
                string[] days = (dates ?? string.Empty).Trim(' ', '·').Split('–');
                if (days.Length == 2)
                    foreach (string run in new[] { "   ·   ", "من", " ", days[0].Trim(), " ", "إلى", " ", days[1].Trim() })
                        t.Span(run).FontSize(size);
            });
        }
    }

    // ---- 2 · per-employee monthly SUMMARY ---------------------------------

    /// <summary>Per-employee monthly summary: days due, worked, absent, on leave, half days, late, and
    /// the resulting deduction — the same figures payroll uses.</summary>
    public sealed class AttendanceSummaryDocument
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AttendanceSummaryModel _m;
        private readonly bool _ar;
        public AttendanceSummaryDocument(AttendanceSummaryModel m, bool arabic = false) { _m = m; _ar = arabic; }

        public void Compose(IDocumentContainer container)
        {
            if (_ar)
            {
                ComposeArabic(container);
                return;
            }

            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                page.DefaultTextStyle(t => t.FontSize(9));

                page.Header().Column(col =>
                {
                    col.Item().Text(_m.CompanyName ?? string.Empty).FontSize(14).SemiBold();
                    col.Item().Text("Récapitulatif de présence   ·   " + _m.PeriodLabel).FontSize(10);
                });

                page.Content().PaddingTop(10).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(3.4f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f);
                        c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.6f);
                    });
                    table.Header(h =>
                    {
                        h.Cell().Element(Head).Text("Employé");
                        h.Cell().Element(Head).AlignCenter().Text("Jours dus");
                        h.Cell().Element(Head).AlignCenter().Text("Travaillés");
                        h.Cell().Element(Head).AlignCenter().Text("Absents");
                        h.Cell().Element(Head).AlignCenter().Text("Congé");
                        h.Cell().Element(Head).AlignCenter().Text("Demi");
                        h.Cell().Element(Head).AlignCenter().Text("Retards");
                        h.Cell().Element(Head).AlignRight().Text("Retenue");
                    });

                    foreach (AttendanceSummaryRow r in _m.Rows) Row(table, r, false);
                    Row(table, _m.Totals, true);
                });

                page.Footer().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        /// <summary>The per-employee summary in Arabic: right to left, Arabic face, Arabic columns.</summary>
        private void ComposeArabic(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                ArabicPdf.Page(page);
                page.DefaultTextStyle(t => t.FontFamily(ArabicPdf.Font).FontSize(9));

                page.Header().Column(col =>
                {
                    ArabicPdf.Text(col.Item(), _m.CompanyName, s => s.FontSize(14).SemiBold());
                    col.Item().Element(c => AttendanceArabic.TitleLine(c, "ملخّص الحضور لكل موظف", _m.Month, _m.Year, 10, _m.PeriodDates));
                });

                page.Content().PaddingTop(10).Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        c.RelativeColumn(3.4f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f);
                        c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.2f); c.RelativeColumn(1.6f);
                    });
                    table.Header(h =>
                    {
                        h.Cell().Element(Head).Text("الموظف");
                        h.Cell().Element(Head).AlignCenter().Text("الأيام المستحقة");
                        h.Cell().Element(Head).AlignCenter().Text("أيام العمل");
                        h.Cell().Element(Head).AlignCenter().Text("الغيابات");
                        h.Cell().Element(Head).AlignCenter().Text("العطلة");
                        h.Cell().Element(Head).AlignCenter().Text("نصف يوم");
                        h.Cell().Element(Head).AlignCenter().Text("التأخيرات");
                        h.Cell().Element(Head).AlignLeft().Text("الاقتطاع");
                    });

                    foreach (AttendanceSummaryRow r in _m.Rows) RowArabic(table, r, false);
                    RowArabic(table, _m.Totals, true);
                });

                page.Footer().ContentFromLeftToRight().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        private static void RowArabic(TableDescriptor table, AttendanceSummaryRow r, bool total)
        {
            System.Func<IContainer, IContainer> cell = total ? (System.Func<IContainer, IContainer>)Tot : Body;
            ArabicPdf.Text(table.Cell().Element(cell), total ? "المجموع" : r.Name);
            table.Cell().Element(cell).AlignCenter().Text(Num(r.DaysDue));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Worked));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Absent));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Leave));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Half));
            table.Cell().Element(cell).AlignCenter().Text(r.Late.ToString(CultureInfo.InvariantCulture));
            table.Cell().Element(cell).AlignLeft().Text(r.Deduction.ToString("N2", Fr));
        }

        private static void Row(TableDescriptor table, AttendanceSummaryRow r, bool total)
        {
            System.Func<IContainer, IContainer> cell = total ? (System.Func<IContainer, IContainer>)Tot : Body;
            table.Cell().Element(cell).Text(total ? "TOTAL" : (r.Name ?? string.Empty));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.DaysDue));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Worked));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Absent));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Leave));
            table.Cell().Element(cell).AlignCenter().Text(Num(r.Half));
            table.Cell().Element(cell).AlignCenter().Text(r.Late.ToString());
            table.Cell().Element(cell).AlignRight().Text(r.Deduction.ToString("N2", Fr));
        }

        private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
        private static IContainer Head(IContainer c) =>
            c.Background("#E8EDF2").Border(0.5f).BorderColor("#8A94A2").Padding(4).DefaultTextStyle(t => t.SemiBold());
        private static IContainer Body(IContainer c) => c.Border(0.5f).BorderColor("#C9D2DC").Padding(4);
        private static IContainer Tot(IContainer c) =>
            c.Background("#F2F5F8").Border(0.5f).BorderColor("#8A94A2").Padding(4).DefaultTextStyle(t => t.SemiBold());
    }

    // ---- 3 · period SUMMARY for the whole company (totals) ----------------

    /// <summary>Whole-company totals for the period: the same figures, totalled onto one page.</summary>
    public sealed class AttendancePeriodSummaryDocument
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AttendanceSummaryModel _m;
        private readonly bool _ar;
        public AttendancePeriodSummaryDocument(AttendanceSummaryModel m, bool arabic = false) { _m = m; _ar = arabic; }

        public void Compose(IDocumentContainer container)
        {
            if (_ar)
            {
                ComposeArabic(container);
                return;
            }

            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                page.DefaultTextStyle(t => t.FontSize(11));

                page.Header().Column(col =>
                {
                    col.Item().Text(_m.CompanyName ?? string.Empty).FontSize(15).SemiBold();
                    col.Item().Text("Synthèse de présence   ·   " + _m.PeriodLabel).FontSize(11);
                });

                page.Content().PaddingTop(18).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text("Effectif : " + _m.Rows.Count + " employé(s)").SemiBold();
                    Line(col, "Jours dus (total)", Num(_m.Totals.DaysDue));
                    Line(col, "Jours travaillés", Num(_m.Totals.Worked));
                    Line(col, "Absences injustifiées", Num(_m.Totals.Absent));
                    Line(col, "Congé / absence justifiée", Num(_m.Totals.Leave));
                    Line(col, "Demi-journées", Num(_m.Totals.Half));
                    Line(col, "Retards", _m.Totals.Late.ToString());
                    col.Item().PaddingTop(6).BorderTop(1).BorderColor("#8A94A2").PaddingTop(8).Row(r =>
                    {
                        r.RelativeItem().Text("Retenue totale (DA)").FontSize(13).SemiBold();
                        r.ConstantItem(160).AlignRight().Text(_m.Totals.Deduction.ToString("N2", Fr)).FontSize(13).SemiBold().FontColor("#B23B3B");
                    });
                });

                page.Footer().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        /// <summary>The period totals in Arabic: the label on the right, its figure on the left, each its own element.</summary>
        private void ComposeArabic(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(32);
                ArabicPdf.Page(page);
                page.DefaultTextStyle(t => t.FontFamily(ArabicPdf.Font).FontSize(11));

                page.Header().Column(col =>
                {
                    ArabicPdf.Text(col.Item(), _m.CompanyName, s => s.FontSize(15).SemiBold());
                    col.Item().Element(c => AttendanceArabic.TitleLine(c, "حوصلة الحضور", _m.Month, _m.Year, 11, _m.PeriodDates));
                });

                page.Content().PaddingTop(18).Column(col =>
                {
                    col.Spacing(8);
                    col.Item().Text(t =>
                    {
                        t.Span("التعداد :").SemiBold();
                        t.Span(" ").SemiBold();
                        t.Span(_m.Rows.Count.ToString(CultureInfo.InvariantCulture)).SemiBold();
                        t.Span(" ").SemiBold();
                        t.Span("موظف").SemiBold();
                    });
                    LineArabic(col, "مجموع الأيام المستحقة", Num(_m.Totals.DaysDue));
                    LineArabic(col, "أيام العمل", Num(_m.Totals.Worked));
                    LineArabic(col, "الغيابات غير المبرَّرة", Num(_m.Totals.Absent));
                    LineArabic(col, "عطلة / غياب مبرَّر", Num(_m.Totals.Leave));
                    LineArabic(col, "أنصاف الأيام", Num(_m.Totals.Half));
                    LineArabic(col, "التأخيرات", _m.Totals.Late.ToString(CultureInfo.InvariantCulture));
                    col.Item().PaddingTop(6).BorderTop(1).BorderColor("#8A94A2").PaddingTop(8).Row(r =>
                    {
                        r.RelativeItem().Text("مجموع الاقتطاع (دج)").FontSize(13).SemiBold();
                        r.ConstantItem(160).AlignLeft().Text(_m.Totals.Deduction.ToString("N2", Fr)).FontSize(13).SemiBold().FontColor("#B23B3B");
                    });
                });

                page.Footer().ContentFromLeftToRight().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        private static void LineArabic(ColumnDescriptor col, string label, string value) =>
            col.Item().Row(r =>
            {
                r.RelativeItem().Text(label);
                r.ConstantItem(160).AlignLeft().Text(value).SemiBold();
            });

        private static void Line(ColumnDescriptor col, string label, string value) =>
            col.Item().Row(r =>
            {
                r.RelativeItem().Text(label);
                r.ConstantItem(160).AlignRight().Text(value).SemiBold();
            });

        private static string Num(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
    }
}
