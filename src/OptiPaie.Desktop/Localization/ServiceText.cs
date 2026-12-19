using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.65.0: one language per message. The services answer in French, or in both languages at once; every message box
    /// and status line passes here and shows only the language of the program. An Arabic screen never shows a French
    /// sentence. What is not a sentence (a path, a name, a technical detail) is left exactly as it is.
    /// (The owner's rescue windows do not pass here: they stay in both languages, by the owner's decision.)
    /// </summary>
    public static partial class ServiceText
    {
        public static string Show(string message) => In(message, TranslationSource.Instance.IsRightToLeft);

        public static string In(string message, bool arabic)
        {
            if (string.IsNullOrWhiteSpace(message)) return message;
            if (arabic && Whole(message.Trim()) is string whole) return whole;

            string[] lines = message.Replace("\r\n", "\n").Split('\n');
            bool twoLanguages = lines.Any(l => IsArabic(l)) && lines.Any(l => IsFrench(l) && !IsArabic(l));
            var kept = new List<string>();
            foreach (string line in lines)
            {
                string one = OneSide(line, arabic);
                if (arabic && !IsArabic(one)) one = Whole(one.Trim()) ?? one;
                // a sentence of the other language, when this message says the same thing in both
                if (twoLanguages && (arabic ? IsFrench(one) && !IsArabic(one) : IsArabicSentence(one))) continue;
                kept.Add(one);
            }
            return string.Join(Environment.NewLine, kept).Trim();
        }

        /// <summary>The Arabic of a whole French message, or null when it is not one of ours.</summary>
        private static string Whole(string fr)
        {
            fr = fr.Replace('\u2019', '\'');
            if (Exact.TryGetValue(fr, out string ar)) return ar;
            foreach ((Regex pattern, string arabic) in Patterns)
                if (pattern.IsMatch(fr)) return pattern.Replace(fr, arabic).Replace(" ()", string.Empty);
            return null;
        }

        private static readonly string[] Separators = { " / ", " · " };

        /// <summary>« français / عربي », « عربي / français », « Français. عربي. » → the asked side of the line.</summary>
        private static string OneSide(string line, bool arabic)
        {
            if (!IsArabic(line) || !IsFrench(line)) return line;
            foreach (string sep in Separators)
                for (int i = line.IndexOf(sep, StringComparison.Ordinal); i > 0; i = line.IndexOf(sep, i + 1, StringComparison.Ordinal))
                {
                    string a = line.Substring(0, i), b = line.Substring(i + sep.Length);
                    if (IsArabic(a) == IsArabic(b)) continue;
                    return IsArabic(a) == arabic ? a : b;
                }
            Match m = SentenceThenArabic.Match(line);
            return m.Success ? (arabic ? m.Groups[2].Value : m.Groups[1].Value) : line;
        }

        private static readonly Regex SentenceThenArabic = new Regex(@"^([^\u0600-\u06FF]+[.!?])\s+([\u0600-\u06FF].*)$");
        private static readonly Regex ArabicLetter = new Regex(@"[\u0600-\u06FF]");
        private static readonly Regex FrenchSentence = new Regex(
            @"\b(le|la|les|des|du|de|une|un|est|sont|pour|avec|dans|sur|pas|ce|cet|cette|votre|vous|à|au|en|ne|et|ou|par)\b|[ldn]['’]\p{L}", RegexOptions.IgnoreCase);

        private static bool IsArabic(string s) => ArabicLetter.IsMatch(s);
        /// <summary>A sentence, not a name: an employee typed in Arabic is never dropped from a French message.</summary>
        private static bool IsArabicSentence(string s) => !IsFrench(s) && Regex.IsMatch(s, @"[.:!؟؛]\s*$") && Regex.Matches(s, @"[\u0600-\u06FF]+").Count >= 3;
        private static bool IsFrench(string s) => Regex.Matches(s, @"[A-Za-zÀ-ÿ]{2,}").Count >= 2 && FrenchSentence.IsMatch(s)
                                                  || Regex.IsMatch(s, @"^\s*[A-ZÀ-Ý][a-zà-ÿ]+ [a-zà-ÿ]+.*[.:!?]\s*$");
    }
}
