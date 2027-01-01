using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Dtos;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// A generic report document (A4 landscape) that renders any <see cref="ReportTable"/> —
    /// title, subtitle and a bordered table with numeric columns right-aligned. Built with
    /// the same QuestPDF engine as the payslip.
    /// 1.65.0: printed in Arabic, right to left, when the program runs in Arabic (the caller passes the table
    /// already translated by <see cref="Localization.ReportArabic.Table"/>, the same words as the screen).
    /// </summary>
    public sealed class ReportDocument
    {
        private readonly ReportTable _table;
        private readonly HashSet<int> _numeric;
        private readonly bool _ar;
        private readonly OptiPaie.Core.Dtos.MonthCloseCompany _company;

        /// <param name="company">1.73.0: when given, the paper carries the house header (company, identifiers, green line)
        /// and the signature block, like the month-end papers.</param>
        public ReportDocument(ReportTable table, bool arabic = false, OptiPaie.Core.Entities.Company company = null)
        {
            _table = table;
            _company = company == null ? null : OptiPaie.Services.Documents.HouseHeader.From(company);
            _numeric = new HashSet<int>(table.NumericColumns ?? new List<int>());
            _ar = arabic;
        }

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
                page.Margin(24);
                page.DefaultTextStyle(t => t.FontFamily(PdfFonts.Sans).FontSize(8.5f));

                page.Header().Column(col =>
                {
                    if (_company != null)
                    {
                        OptiPaie.Services.Documents.HouseHeader.Block(col, _company, false, right =>
                        {
                            right.Item().AlignRight().Text(_table.Title ?? string.Empty).FontSize(14).Bold().FontColor("#1E2A33");
                            if (!string.IsNullOrWhiteSpace(_table.Subtitle))
                                right.Item().AlignRight().Text(_table.Subtitle).FontSize(9).FontColor("#0B5D3B").SemiBold();
                        });
                        return;
                    }
                    col.Item().Text(_table.Title ?? string.Empty).FontSize(14).SemiBold();
                    if (!string.IsNullOrWhiteSpace(_table.Subtitle))
                        col.Item().Text(_table.Subtitle).FontSize(9).FontColor("#555");
                });

                page.Content().PaddingTop(10).Column(body => { body.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        for (int i = 0; i < _table.Columns.Count; i++)
                        {
                            // First column a bit wider (usually a name/label).
                            c.RelativeColumn(i == 0 ? 2.4f : 1.4f);
                        }
                    });

                    table.Header(h =>
                    {
                        for (int i = 0; i < _table.Columns.Count; i++)
                        {
                            var cell = h.Cell().Element(Head);
                            (_numeric.Contains(i) ? cell.AlignRight() : cell).Text(_table.Columns[i]);
                        }
                    });

                    foreach (var row in _table.Rows)
                    {
                        for (int i = 0; i < _table.Columns.Count; i++)
                        {
                            string value = i < row.Count ? row[i] : string.Empty;
                            var cell = table.Cell().Element(Body);
                            (_numeric.Contains(i) ? cell.AlignRight() : cell).Text(value);
                        }
                    }
                });
                    if (_company != null) body.Item().Element(c => OptiPaie.Services.Documents.HouseHeader.Signature(c, false));
                });

                page.Footer().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        /// <summary>The same sheet in Arabic: right to left, Arabic face, every mixed text as separate runs.</summary>
        private void ComposeArabic(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(24);
                ArabicPdf.Page(page);
                page.DefaultTextStyle(t => t.FontFamily(ArabicPdf.Font).FontSize(8.5f));

                page.Header().Column(col =>
                {
                    if (_company != null)
                    {
                        OptiPaie.Services.Documents.HouseHeader.Block(col, _company, true, right =>
                        {
                            ArabicPdf.Text(right.Item(), _table.Title, s => s.FontSize(14).Bold().FontColor("#1E2A33"));
                            if (!string.IsNullOrWhiteSpace(_table.Subtitle))
                                ArabicPdf.Text(right.Item(), _table.Subtitle, s => s.FontSize(9).SemiBold().FontColor("#0B5D3B"));
                        });
                        return;
                    }
                    ArabicPdf.Text(col.Item(), _table.Title, s => s.FontSize(14).SemiBold());
                    if (!string.IsNullOrWhiteSpace(_table.Subtitle))
                        ArabicPdf.Text(col.Item(), _table.Subtitle, s => s.FontSize(9).FontColor("#555"));
                });

                page.Content().PaddingTop(10).Column(body => { body.Item().Table(table =>
                {
                    table.ColumnsDefinition(c =>
                    {
                        for (int i = 0; i < _table.Columns.Count; i++) c.RelativeColumn(i == 0 ? 2.4f : 1.4f);
                    });

                    table.Header(h =>
                    {
                        for (int i = 0; i < _table.Columns.Count; i++)
                        {
                            var cell = h.Cell().Element(Head);
                            ArabicPdf.Text(_numeric.Contains(i) ? cell.AlignLeft() : cell, _table.Columns[i]);
                        }
                    });

                    foreach (var row in _table.Rows)
                    {
                        for (int i = 0; i < _table.Columns.Count; i++)
                        {
                            string value = i < row.Count ? row[i] : string.Empty;
                            var cell = table.Cell().Element(Body);
                            // A right-to-left table: the figures line up on the left edge of their column.
                            ArabicPdf.Text(_numeric.Contains(i) ? cell.AlignLeft() : cell, value);
                        }
                    }
                });
                    if (_company != null) body.Item().Element(c => OptiPaie.Services.Documents.HouseHeader.Signature(c, true));
                });

                // « OptiPaie PRO — 1 / 2 »: the product name and the page numbers, laid left to right as before.
                page.Footer().ContentFromLeftToRight().Element(OptiPaie.Services.Documents.HouseFooter.Footer);   // 1.73.0: the house footer (date · OptiPaie PRO · page / pages)
            });
        }

        private static IContainer Head(IContainer c) =>
            c.Background("#E8EDF2").Border(0.5f).BorderColor("#8A94A2").Padding(4).DefaultTextStyle(t => t.SemiBold());

        private static IContainer Body(IContainer c) =>
            c.Border(0.5f).BorderColor("#C9D2DC").Padding(3);
    }
}
