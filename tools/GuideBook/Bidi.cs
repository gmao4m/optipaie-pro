using System.Text;
using OptiPaie.Common.Text;

namespace GuideBook
{
    /// <summary>
    /// Prepares text for QuestPDF 2022.12, which shapes Arabic correctly but has no real Unicode bidi:
    /// inside a right-to-left paragraph it reverses every left-to-right run (French words, digits).
    /// For a string that contains Arabic, each maximal left-to-right run (Latin letters, digits and the
    /// spaces / punctuation BETWEEN them) is pre-reversed, so the engine's reversal restores it.
    /// A string with no Arabic is returned unchanged. Guillemets and brackets need nothing: the engine
    /// mirrors them itself (measured on the rendered pixels). Same idea as ArabicText.FixRtlDigits, extended
    /// to French words.
    /// </summary>
    public static class Bidi
    {
        public static string Rtl(string s)
        {
            if (!ArabicText.ContainsArabic(s)) return s;
            var sb = new StringBuilder(s.Length);
            int i = 0;
            while (i < s.Length)
            {
                if (IsStrongLtr(s[i]))
                {
                    // extend the run over LTR chars and over neutrals that are followed by more LTR
                    int j = i + 1, lastStrong = i;
                    while (j < s.Length)
                    {
                        if (IsStrongLtr(s[j])) { lastStrong = j; j++; continue; }
                        if (IsInnerNeutral(s[j])) { j++; continue; }
                        break;
                    }
                    int end = lastStrong + 1;
                    // keep a closing % or ) glued to a number inside the run
                    // reversed, and its spaces made non-breaking so a line can never split the run
                    // (a split would print the second half of the French words on the first line)
                    for (int k = end - 1; k >= i; k--) sb.Append(s[k] == ' ' ? '\u00A0' : s[k]);
                    i = end;
                }
                else { sb.Append(s[i]); i++; }
            }
            return sb.ToString();
        }

        private static bool IsStrongLtr(char c) =>
            (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') ||
            (c >= 'À' && c <= 'ɏ' && c != '×' && c != '÷');

        private static bool IsInnerNeutral(char c) =>
            c == ' ' || c == '.' || c == ',' || c == '/' || c == '-' || c == ':' || c == '\'' || c == '’' ||
            c == '\u00A0' || c == '\u202F' || c == '+' || c == '%';
    }
}
