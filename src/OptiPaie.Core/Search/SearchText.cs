using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace OptiPaie.Core.Search
{
    /// <summary>
    /// 1.73.0 — how the global search reads what people really type: no accents, any case, extra spaces, a partial
    /// name, names in any order, Arabic letter variants, and the same name written in Arabic or in French
    /// (a consonant « skeleton » both spellings share: « Mohamed » and « محمد » both give « md »).
    /// Pure functions: no database, no screen.
    /// </summary>
    public static class SearchText
    {
        /// <summary>Lower case, no accents, no Arabic vowel marks, Arabic letter variants unified, punctuation to spaces,
        /// single spaces; Latin sounds written several ways brought to one (dj→j, ou→u, ph→f, y→i, doubled letters once).</summary>
        public static string Fold(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return string.Empty;
            string d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var b = new StringBuilder(d.Length);
            foreach (char c0 in d)
            {
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c0);
                if (cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.SpacingCombiningMark || cat == UnicodeCategory.EnclosingMark) continue;
                char c = c0;
                switch (c)
                {
                    case 'أ': case 'إ': case 'آ': case 'ٱ': c = 'ا'; break;
                    case 'ة': c = 'ه'; break;
                    case 'ى': c = 'ي'; break;
                    case 'ؤ': c = 'و'; break;
                    case 'ئ': c = 'ي'; break;
                    case 'ـ': continue; // tatweel
                    case 'œ': b.Append("oe"); continue;
                    case 'æ': b.Append("ae"); continue;
                }
                if (char.IsLetterOrDigit(c)) b.Append(c);
                else b.Append(' ');
            }
            string t = b.ToString().Normalize(NormalizationForm.FormC);
            t = Latin(t);
            return string.Join(" ", t.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        }

        private static string Latin(string t)
        {
            // one spelling for the sounds French-written Algerian names write several ways
            t = t.Replace("dj", "j").Replace("ou", "u").Replace("ph", "f").Replace('y', 'i');
            // a doubled letter once (« Mohammed » = « Mohamed »); a longer run is kept as typed (« zzzz » stays nonsense)
            var b = new StringBuilder(t.Length);
            for (int i = 0; i < t.Length;)
            {
                char c = t[i]; int run = 1;
                while (i + run < t.Length && t[i + run] == c) run++;
                b.Append(c, run == 2 && c >= 'a' && c <= 'z' ? 1 : run);
                i += run;
            }
            return b.ToString();
        }

        /// <summary>The consonants a name keeps in both alphabets, for « بن علي » to find « BENALI ». Empty when too short to mean anything.</summary>
        public static string Skeleton(string folded)
        {
            if (string.IsNullOrEmpty(folded)) return string.Empty;
            string t = folded.Replace(" ", string.Empty)
                             .Replace("ch", "\u0001").Replace("sh", "\u0001").Replace("kh", "k").Replace("gh", "g").Replace("th", "t").Replace("q", "k");
            var b = new StringBuilder(t.Length);
            foreach (char c in t)
            {
                char m = Consonant(c);
                if (m == '\0') continue;
                if (b.Length > 0 && b[b.Length - 1] == m) continue;
                b.Append(m);
            }
            return b.Length >= 2 ? b.ToString() : string.Empty;
        }

        private static char Consonant(char c)
        {
            switch (c)
            {
                case '\u0001': return 'S'; // ch / sh = ش
                // Latin: vowels and the weak letters go
                case 'a': case 'e': case 'i': case 'o': case 'u': case 'h': case 'w': return '\0';
                case 'c': case 'k': return 'k';
                case 'x': return 'k';
                case 'v': return 'f';
                case 'p': return 'b';
                // Arabic
                case 'ا': case 'و': case 'ي': case 'ع': case 'ء': case 'ه': case 'ح': return '\0';
                case 'ب': return 'b';
                case 'ت': case 'ث': case 'ط': return 't';
                case 'ج': return 'j';
                case 'خ': case 'ق': case 'ك': return 'k';
                case 'د': case 'ذ': case 'ض': return 'd';
                case 'ر': return 'r';
                case 'ز': case 'ظ': return 'z';
                case 'س': case 'ص': return 's';
                case 'ش': return 'S';
                case 'غ': return 'g';
                case 'ف': return 'f';
                case 'ل': return 'l';
                case 'م': return 'm';
                case 'ن': return 'n';
            }
            if (c >= 'a' && c <= 'z') return c;
            if (char.IsDigit(c)) return c;
            return '\0';
        }

        /// <summary>The words of a folded query (order does not matter).</summary>
        public static string[] Words(string folded) =>
            string.IsNullOrEmpty(folded) ? new string[0] : folded.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Digits only (« 00 1234 567 » → « 001234567 »), for social-security and identity numbers.</summary>
        public static string Digits(string s) => s == null ? string.Empty : new string(s.Where(char.IsDigit).ToArray());

        /// <summary>
        /// How well <paramref name="words"/> match a text made of several names (already folded). 0 = no match.
        /// Every word must be found; a word at the start of a name scores more than one inside it.
        /// </summary>
        public static int Score(string[] words, string foldedTarget)
        {
            if (words.Length == 0 || string.IsNullOrEmpty(foldedTarget)) return 0;
            string compact = foldedTarget.Replace(" ", string.Empty);
            int score = 0;
            foreach (string w in words)
            {
                int i = (" " + foldedTarget).IndexOf(" " + w, StringComparison.Ordinal);
                if (i >= 0) { score += 10 + w.Length; continue; }
                // inside a name only for 2 letters or more (one letter matches only the start of a name)
                if ((w.Length >= 2 && foldedTarget.IndexOf(w, StringComparison.Ordinal) >= 0) || (w.Length >= 3 && compact.IndexOf(w, StringComparison.Ordinal) >= 0)) { score += 4 + w.Length; continue; }
                return 0;
            }
            return score;
        }
    }
}
