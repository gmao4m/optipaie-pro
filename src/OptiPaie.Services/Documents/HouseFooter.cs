using System;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    /// <summary>
    /// 1.72.0 — the ONE footer of the house style: « 30/12/2026 · OptiPaie PRO · 1 / 3 », small and grey.
    /// Digits and the product name only, so it reads the same on a French or an Arabic page (no bidi mix).
    /// Layout only: it never touches a figure.
    /// </summary>
    public static class HouseFooter
    {
        private const string Grey = "#9AA3AB";

        /// <summary>The print date, fixed per process call so every page of one PDF carries the same day.</summary>
        public static Func<DateTime> Today { get; set; } = () => DateTime.Today;

        public static void Footer(IContainer c) => Footer(c, null);

        /// <summary>Same footer with a name in front (the company), for single-page papers that showed it.</summary>
        public static void Footer(IContainer c, string lead)
        {
            string day = Today().ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture);
            c.AlignCenter().Text(t =>
            {
                if (!string.IsNullOrWhiteSpace(lead)) t.Span(lead.Trim() + "  ·  ").FontSize(7.5f).FontColor(Grey);
                t.Span(day + "  ·  OptiPaie PRO  ·  ").FontSize(7.5f).FontColor(Grey);
                t.CurrentPageNumber().FontSize(7.5f).FontColor(Grey);
                t.Span(" / ").FontSize(7.5f).FontColor(Grey);
                t.TotalPages().FontSize(7.5f).FontColor(Grey);
            });
        }
    }
}
