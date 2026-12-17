using System.Collections.Generic;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>Flat, pre-formatted data for a performance report PDF (already localised).</summary>
    public sealed class PerformanceReportModel
    {
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string CompanyName { get; set; }
        public string AverageText { get; set; }
        public string BestText { get; set; }
        public string[] Columns { get; set; } = new string[0];
        public List<string[]> Rows { get; set; } = new List<string[]>();
    }

    /// <summary>A performance/evaluation report PDF (A4). Renders the already-aggregated model;
    /// it computes nothing.</summary>
    public sealed class PerformanceReportDocument
    {
        private const string Navy = "#0E3B2C";
        private const string Teal = "#057A55";
        private const string Ink = "#182B26";
        private const string Muted = "#5B6B66";
        private const string HeadFill = "#F2F1EC";
        private const string Line = "#D9DCE1";

        private readonly PerformanceReportModel _m;
        private readonly bool _ar;

        /// <param name="arabic">1.65.0: the program runs in Arabic — the page runs right to left in the embedded
        /// Arabic face (the Latin-only face printed the Arabic labels as empty boxes).</param>
        public PerformanceReportDocument(PerformanceReportModel model, bool arabic = false) { _m = model; _ar = arabic; }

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
                page.DefaultTextStyle(t => t.FontFamily(PdfFonts.Sans).FontSize(9).FontColor(Ink));

                page.Header().Column(head =>
                {
                    if (!string.IsNullOrEmpty(_m.CompanyName))
                        head.Item().Text(_m.CompanyName).FontColor(Muted).FontSize(10);
                    head.Item().Text(_m.Title ?? string.Empty).FontColor(Navy).FontSize(18).SemiBold();
                    if (!string.IsNullOrEmpty(_m.Subtitle))
                        head.Item().PaddingTop(2).Text(_m.Subtitle).FontColor(Muted);
                });

                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(10);

                    if (!string.IsNullOrEmpty(_m.AverageText) || !string.IsNullOrEmpty(_m.BestText))
                    {
                        col.Item().Row(row =>
                        {
                            if (!string.IsNullOrEmpty(_m.AverageText))
                                row.RelativeItem().Background(HeadFill).Padding(8)
                                    .Text(text => { text.Span("Moyenne : ").FontColor(Muted); text.Span(_m.AverageText).SemiBold().FontColor(Teal); });
                            if (!string.IsNullOrEmpty(_m.BestText))
                                row.RelativeItem().PaddingLeft(8).Background(HeadFill).Padding(8)
                                    .Text(_m.BestText).FontColor(Ink);
                        });
                    }

                    if (_m.Columns.Length > 0)
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                for (int i = 0; i < _m.Columns.Length; i++)
                                {
                                    if (i == 1) columns.RelativeColumn(3);
                                    else columns.RelativeColumn();
                                }
                            });
                            table.Header(header =>
                            {
                                foreach (string c in _m.Columns)
                                    header.Cell().Background(Navy).Padding(6).Text(text => text.Span(c ?? string.Empty).FontColor("#FFFFFF").SemiBold());
                            });
                            foreach (string[] r in _m.Rows)
                                foreach (string cell in r)
                                    table.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(6).Text(cell ?? string.Empty);
                        });
                    }
                });

                page.Footer().AlignRight().Text(text =>
                {
                    text.Span("OptiPaie PRO — ").FontColor(Muted).FontSize(8);
                    text.CurrentPageNumber().FontColor(Muted).FontSize(8);
                    text.Span(" / ").FontColor(Muted).FontSize(8);
                    text.TotalPages().FontColor(Muted).FontSize(8);
                });
            });
        }

        /// <summary>The same report in Arabic: right to left, Arabic face, every mixed text as separate runs.</summary>
        private void ComposeArabic(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(28);
                ArabicPdf.Page(page);
                page.DefaultTextStyle(t => t.FontFamily(ArabicPdf.Font).FontSize(9).FontColor(Ink));

                page.Header().Column(head =>
                {
                    if (!string.IsNullOrEmpty(_m.CompanyName))
                        ArabicPdf.Text(head.Item(), _m.CompanyName, s => s.FontColor(Muted).FontSize(10));
                    ArabicPdf.Text(head.Item(), _m.Title ?? string.Empty, s => s.FontColor(Navy).FontSize(18).SemiBold());
                    if (!string.IsNullOrEmpty(_m.Subtitle))
                        ArabicPdf.Text(head.Item().PaddingTop(2), _m.Subtitle, s => s.FontColor(Muted));
                });

                page.Content().PaddingTop(12).Column(col =>
                {
                    col.Spacing(10);

                    if (!string.IsNullOrEmpty(_m.AverageText) || !string.IsNullOrEmpty(_m.BestText))
                    {
                        col.Item().Row(row =>
                        {
                            if (!string.IsNullOrEmpty(_m.AverageText))
                                row.RelativeItem().Background(HeadFill).Padding(8).Text(text =>
                                {
                                    text.Span("المعدل :").FontColor(Muted);
                                    text.Span(" ");
                                    ArabicPdf.Spans(text, _m.AverageText, s => s.SemiBold().FontColor(Teal));
                                });
                            if (!string.IsNullOrEmpty(_m.BestText))
                                ArabicPdf.Text(row.RelativeItem().PaddingRight(8).Background(HeadFill).Padding(8), _m.BestText, s => s.FontColor(Ink));
                        });
                    }

                    if (_m.Columns.Length > 0)
                    {
                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                for (int i = 0; i < _m.Columns.Length; i++)
                                {
                                    if (i == 1) columns.RelativeColumn(3);
                                    else columns.RelativeColumn();
                                }
                            });
                            table.Header(header =>
                            {
                                foreach (string c in _m.Columns)
                                    ArabicPdf.Text(header.Cell().Background(Navy).Padding(6), c ?? string.Empty, s => s.FontColor("#FFFFFF").SemiBold());
                            });
                            foreach (string[] r in _m.Rows)
                                foreach (string cell in r)
                                    ArabicPdf.Text(table.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(6), cell ?? string.Empty);
                        });
                    }
                });

                page.Footer().ContentFromLeftToRight().AlignRight().Text(text =>
                {
                    text.Span("OptiPaie PRO — ").FontColor(Muted).FontSize(8);
                    text.CurrentPageNumber().FontColor(Muted).FontSize(8);
                    text.Span(" / ").FontColor(Muted).FontSize(8);
                    text.TotalPages().FontColor(Muted).FontSize(8);
                });
            });
        }
    }
}
