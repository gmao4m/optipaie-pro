using System.Collections.Generic;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>1.70.0 — what goes on the one-page evaluation sheet (always French: it goes in the employee's file).</summary>
    public sealed class QuickEvaluationSheetModel
    {
        public string CompanyName { get; set; }
        public string EmployeeName { get; set; }
        /// <summary>The Arabic form of the name, printed beside it only when the employee has no French form.</summary>
        public string EmployeeNameArabic { get; set; }
        public string Poste { get; set; }
        public string Department { get; set; }
        public string PeriodName { get; set; }
        public string DateText { get; set; }
        public List<string[]> Lines { get; set; } = new List<string[]>(); // criterion, mark « 4 / 5 », word
        public string TotalText { get; set; }
        public string VerdictText { get; set; }
        public string RankText { get; set; }
        public string ChangeText { get; set; }
    }

    /// <summary>1.70.0 — the evaluation sheet: employee, period, the criteria with their marks and words, the total,
    /// the verdict, and the signature lines. One A4 page, in French.</summary>
    public sealed class QuickEvaluationSheetDocument
    {
        private const string Navy = "#0E3B2C";
        private const string Ink = "#182B26";
        private const string Muted = "#5B6B66";
        private const string HeadFill = "#F2F1EC";
        private const string Line = "#D9DCE1";

        private readonly QuickEvaluationSheetModel _m;

        public QuickEvaluationSheetDocument(QuickEvaluationSheetModel model) { _m = model; }

        public void Compose(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontFamily(PdfFonts.Sans).FontSize(10).FontColor(Ink));

                page.Header().Column(head =>
                {
                    head.Item().Text(_m.CompanyName ?? string.Empty).FontColor(Muted).FontSize(10);
                    head.Item().PaddingTop(4).Text("Fiche d'évaluation").FontColor(Navy).FontSize(20).SemiBold();
                    head.Item().PaddingTop(2).Text("Période : " + (_m.PeriodName ?? string.Empty) + "    ·    Date : " + (_m.DateText ?? string.Empty)).FontColor(Muted);
                    head.Item().PaddingTop(10).LineHorizontal(1).LineColor(Line);
                });

                page.Content().PaddingTop(14).Column(col =>
                {
                    col.Spacing(10);
                    col.Item().Table(t =>
                    {
                        t.ColumnsDefinition(c => { c.ConstantColumn(110); c.RelativeColumn(); });
                        Info(t, "Employé", _m.EmployeeName, _m.EmployeeNameArabic);
                        Info(t, "Poste", _m.Poste, null);
                        Info(t, "Service", _m.Department, null);
                    });

                    col.Item().PaddingTop(6).Table(t =>
                    {
                        t.ColumnsDefinition(c => { c.RelativeColumn(3); c.ConstantColumn(70); c.RelativeColumn(2); });
                        t.Header(h =>
                        {
                            foreach (string head in new[] { "Critère", "Note", "Appréciation" })
                                h.Cell().Background(HeadFill).BorderBottom(1).BorderColor(Line).Padding(6).Text(head).SemiBold();
                        });
                        foreach (string[] l in _m.Lines)
                        {
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(6).Text(l[0]);
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(6).AlignCenter().Text(l[1]);
                            t.Cell().BorderBottom(0.5f).BorderColor(Line).Padding(6).Text(l[2]);
                        }
                    });

                    col.Item().PaddingTop(6).Background(HeadFill).Padding(10).Column(r =>
                    {
                        r.Item().Text(_m.TotalText ?? string.Empty).FontSize(13).SemiBold().FontColor(Navy);
                        r.Item().PaddingTop(3).Text(_m.VerdictText ?? string.Empty).FontSize(11);
                        if (!string.IsNullOrEmpty(_m.RankText)) r.Item().PaddingTop(3).Text(_m.RankText).FontColor(Muted);
                        if (!string.IsNullOrEmpty(_m.ChangeText)) r.Item().PaddingTop(2).Text(_m.ChangeText).FontColor(Muted);
                    });

                    col.Item().PaddingTop(10).Text("Observations :").SemiBold();
                    col.Item().Height(60).Border(0.5f).BorderColor(Line);

                    col.Item().PaddingTop(24).Row(row =>
                    {
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("Signature de l'employé").SemiBold();
                            c.Item().PaddingTop(40).LineHorizontal(0.5f).LineColor(Muted);
                        });
                        row.ConstantItem(40);
                        row.RelativeItem().Column(c =>
                        {
                            c.Item().Text("Signature du responsable").SemiBold();
                            c.Item().PaddingTop(40).LineHorizontal(0.5f).LineColor(Muted);
                        });
                    });
                });

                page.Footer().AlignCenter().Text("Notes : 1 Faible · 2 Passable · 3 Bien · 4 Très bien · 5 Excellent").FontSize(8).FontColor(Muted);
            });
        }

        private static void Info(TableDescriptor t, string label, string value, string arabic)
        {
            t.Cell().PaddingVertical(3).Text(label).FontColor(Muted);
            // QuestPDF does not mix Arabic and Latin on one line well: the Arabic form is printed alone, in its face.
            if (string.IsNullOrWhiteSpace(value) && !string.IsNullOrWhiteSpace(arabic))
                t.Cell().PaddingVertical(3).AlignLeft().Text(arabic).FontFamily(PdfFonts.SansArabic).SemiBold();
            else
                t.Cell().PaddingVertical(3).Text(string.IsNullOrWhiteSpace(value) ? "—" : value).SemiBold();
        }
    }
}
