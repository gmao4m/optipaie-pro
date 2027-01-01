using System;
using System.Globalization;
using OptiPaie.Common.Text;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// 1.73.0 — the ONE header and the ONE signature block of the house style, the same as the month-end papers:
    /// the company (name in green, address, NIF / NIS / RC / CNAS) on one side, the paper's title and period on the
    /// other, a thin green line under both; and at the end « Établi le … — Cachet et signature ». Layout only.
    /// </summary>
    public static class HouseHeader
    {
        public static MonthCloseCompany From(Company c) => LeaveReportLayout.Company(c);

        /// <summary>The company block on one side; <paramref name="right"/> draws the title and period on the other.</summary>
        public static void Block(ColumnDescriptor col, MonthCloseCompany c, bool arabic, Action<ColumnDescriptor> right)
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
                            t.Span(id.Item1 + " " + id.Item2.Replace(" ", "\u00A0") + "    ").FontSize(8).FontColor(MonthCloseLayout.Ink);
                        }
                    });
                });
                row.ConstantItem(330).Column(right);
            });
            col.Item().PaddingTop(6).PaddingBottom(4).LineHorizontal(1).LineColor(MonthCloseLayout.Accent);
        }

        /// <summary>« Établi le 01/01/2027 » and a box for the stamp and signature, kept whole at the end of the paper.</summary>
        public static void Signature(IContainer c, bool arabic)
        {
            string day = HouseFooter.Today().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            c.ShowEntire().PaddingTop(18).AlignRight().Width(230).Column(col =>
            {
                col.Item().Row(r =>
                {
                    // the word and the date as two runs: no mixed text on an Arabic page
                    if (arabic) { r.AutoItem().Text(day).FontSize(9).SemiBold().FontColor(MonthCloseLayout.Ink); r.ConstantItem(5); r.AutoItem().Text("حرّر في").FontSize(9).FontColor(MonthCloseLayout.Muted); }
                    else { r.AutoItem().Text("Établi le").FontSize(9).FontColor(MonthCloseLayout.Muted); r.ConstantItem(5); r.AutoItem().Text(day).FontSize(9).SemiBold().FontColor(MonthCloseLayout.Ink); }
                });
                col.Item().PaddingTop(4).Border(0.5f).BorderColor(MonthCloseLayout.Line).Height(58).Padding(5)
                   .Text(arabic ? "الختم والإمضاء" : "Cachet et signature").FontSize(8).FontColor(MonthCloseLayout.Muted);
            });
        }
    }
}
