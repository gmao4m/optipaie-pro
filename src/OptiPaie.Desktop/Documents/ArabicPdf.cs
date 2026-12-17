using System;
using System.Collections.Generic;
using System.Text;
using OptiPaie.Common.Text;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// 1.65.0: the shared rules for an internal document printed in Arabic (the program runs in Arabic).
    /// QuestPDF 2022.12 has no bidi: inside a text element that holds Arabic it reverses every Latin letter
    /// and every digit. So an Arabic page runs right to left (<c>ContentFromRightToLeft</c>: the table columns
    /// and the row items are mirrored, the text sits on the right), uses the embedded Arabic face, and every
    /// mixed text is written as separate spans: Arabic words in one span, a number / a date / a Latin name in
    /// its own span, a lone punctuation mark in its own span. The spans of a right-to-left page are laid from
    /// the right, so the line reads in the right order without any reversed digit or letter.
    /// </summary>
    public static class ArabicPdf
    {
        /// <summary>The embedded Arabic face (it also carries the Latin letters and the digits).</summary>
        public const string Font = DocumentFonts.Arabic;

        /// <summary>A right-to-left page in the Arabic face.</summary>
        public static void Page(PageDescriptor page)
        {
            DocumentFonts.EnsureRegistered();
            page.ContentFromRightToLeft();
        }

        /// <summary>The Arabic spelling when it is filled, otherwise the French one.</summary>
        public static string Pick(string arabic, string french) => string.IsNullOrWhiteSpace(arabic) ? french : arabic;

        /// <summary>« LAST First » in Arabic when the Arabic last name is filled, otherwise in French.</summary>
        public static string FullName(string lastAr, string firstAr, string lastFr, string firstFr) =>
            !string.IsNullOrWhiteSpace(lastAr)
                ? ((lastAr ?? string.Empty) + " " + (firstAr ?? string.Empty)).Trim()
                : ((lastFr ?? string.Empty) + " " + (firstFr ?? string.Empty)).Trim();

        /// <summary>
        /// The text cut into its runs, in reading order: Arabic words together, Latin / digit words together,
        /// a token made of punctuation only on its own. Spaces between runs are dropped (the spans carry them).
        /// </summary>
        public static List<string> Segments(string text)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(text)) return result;
            var current = new StringBuilder();
            int currentKind = -1;
            foreach (string token in text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int kind = Kind(token);
                if (current.Length > 0 && (kind != currentKind || kind == 2))
                {
                    result.Add(current.ToString());
                    current.Clear();
                }
                if (current.Length > 0) current.Append(' ');
                current.Append(token);
                currentKind = kind;
            }
            if (current.Length > 0) result.Add(current.ToString());
            return result;
        }

        /// <summary>0 = holds Arabic letters, 1 = Latin letters or digits, 2 = punctuation only.</summary>
        private static int Kind(string token)
        {
            if (ArabicText.ContainsArabic(token)) return 0;
            foreach (char c in token) if (char.IsLetterOrDigit(c)) return 1;
            return 2;
        }

        /// <summary>
        /// Writes <paramref name="text"/> into a text element as one span per run (see <see cref="Segments"/>),
        /// each styled by <paramref name="style"/>. A text without Arabic is a single span, as before.
        /// </summary>
        public static void Spans(TextDescriptor t, string text, Action<TextSpanDescriptor> style = null)
        {
            List<string> segments = Segments(text);
            for (int i = 0; i < segments.Count; i++)
            {
                // The space is a span of its own: inside a left-to-right run on a right-to-left line a
                // trailing space would sit on the wrong side of the number.
                if (i > 0)
                {
                    TextSpanDescriptor gap = t.Span(" ");
                    style?.Invoke(gap);
                }
                string s = segments[i];
                TextSpanDescriptor span = t.Span(ArabicText.ContainsArabic(s) ? ArabicText.FixRtlDigits(s) : s);
                style?.Invoke(span);
            }
        }

        /// <summary>A text element in the container, written with <see cref="Spans"/>.</summary>
        public static void Text(IContainer c, string text, Action<TextSpanDescriptor> style = null) =>
            c.Text(t => Spans(t, text ?? string.Empty, style));
    }
}
