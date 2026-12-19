using System;
using System.Text;
using System.Text.RegularExpressions;

namespace OptiPaie.Core.Licensing
{
    /// <summary>
    /// 1.66.0: the keys a customer may type in the box of « Utilisateurs en ligne ». An online key starts with the word
    /// ONLINE and has three groups of five (ONLINE-XXXXX-XXXXX-XXXXX); a licence key starts with PAY and has three groups of
    /// four. Spaces, dashes and lower case never matter. The server applies the same rule (_shared/keys.ts).
    /// </summary>
    public static class OnlineKey
    {
        private static readonly Regex Online = new Regex("^ONLINE([0-9A-Z]{5})([0-9A-Z]{5})([0-9A-Z]{5})$", RegexOptions.CultureInvariant);
        private static readonly Regex Grouped = new Regex("^(MOD)?([A-Z]{3})([0-9A-Z]{4})([0-9A-Z]{4})([0-9A-Z]{4})$", RegexOptions.CultureInvariant);

        /// <summary>The key as the server knows it; an unknown shape is only trimmed and put in capitals.</summary>
        public static string Canonical(string typed)
        {
            string raw = (typed ?? string.Empty).ToUpperInvariant(), s = Bare(raw);
            Match m = Online.Match(s);
            if (m.Success) return "ONLINE-" + m.Groups[1].Value + "-" + m.Groups[2].Value + "-" + m.Groups[3].Value;
            m = Grouped.Match(s);
            if (m.Success) return (m.Groups[1].Success ? "MOD-" : string.Empty) + m.Groups[2].Value + "-" + m.Groups[3].Value + "-" + m.Groups[4].Value + "-" + m.Groups[5].Value;
            return raw.Trim();
        }

        /// <summary>His LICENCE key (PAY-…, or an offline code OFF-…) typed in this box by mistake.</summary>
        public static bool IsLicenceKey(string typed)
        {
            string s = Bare((typed ?? string.Empty).ToUpperInvariant());
            return s.Length == 15 && s.StartsWith("PAY", StringComparison.Ordinal) || s.StartsWith("OFF", StringComparison.Ordinal) && s.Length >= 11;
        }

        private static string Bare(string s)
        {
            var b = new StringBuilder(s.Length);
            foreach (char c in s) if (c >= '0' && c <= '9' || c >= 'A' && c <= 'Z') b.Append(c);
            return b.ToString();
        }
    }
}
