using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NUnit.Framework;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.65.0 — PERMANENT, release-failing: no refusal and no message box in French on an Arabic program.
    ///
    /// ArabicScreensCheck reads the screens as they open; a refusal only appears when something goes wrong. So this
    /// test reads the program's SOURCE: every message given to Fail(…), Dialogs.…(…), MessageBox.Show(…), or written to
    /// a Reason / Status / StatusMessage, is passed through ServiceText as the program does. A French one that has no
    /// Arabic fails the release, and the test names the file and the line. Not read: the audit journal and the log
    /// files (never shown), the papers (French by rule), a message chosen by a condition (« a ? b : c »).
    /// </summary>
    [TestFixture]
    public sealed class ServiceTextTests
    {
        private static readonly Regex Call = new Regex(
            @"(?:\bFail(?:<[^>(]+>)?|\bDialogs\.(?:Error|Info|Confirm|Busy|ErrorWithLog|Warn\w*|Ask\w*)|\bMessageBox\.Show)\(\s*(?=[$@""(\w])"
            + @"|\b(?:Reason|StatusMessage|Status|AlertText|ErrorMessage)\s*=\s*(?=[$@""])", RegexOptions.Compiled);

        [Test]
        public void Every_message_has_its_Arabic()
        {
            string src = SourceRoot();
            var missing = new List<string>();
            int read = 0;
            foreach (string file in Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                string rel = file.Substring(src.Length + 1).Replace('\\', '/');
                if (Regex.IsMatch(rel, @"/(obj|bin|Documents)/|^OptiPaie\.(App|Reporting|Admin)|DemoData|CrashLog|ServiceText")) continue;
                string text = File.ReadAllText(file);
                foreach (Match m in Call.Matches(text))
                {
                    string message = FirstArgument(text, m.Index + m.Length);
                    if (message == null || !Words(message)) continue;
                    read++;
                    string shown = ServiceText.In(message, true);
                    if (!Regex.IsMatch(shown, "[\u0600-\u06FF]"))
                        missing.Add(rel + ":" + (text.Take(m.Index).Count(c => c == '\n') + 1) + "  " + message);
                }
            }
            TestContext.Progress.WriteLine("messages read in the source: " + read + ", without Arabic: " + missing.Count);
            Assert.That(read, Is.GreaterThan(200), "the source was read");
            Assert.That(missing, Is.Empty, "French message with no Arabic (add it to ServiceText.Arabic.cs):" + Environment.NewLine + string.Join(Environment.NewLine, missing));
        }

        /// <summary>A key written in a screen or in code that is in no dictionary shows its own name to the customer.</summary>
        [Test]
        public void Every_key_exists_in_both_languages()
        {
            string src = SourceRoot();
            HashSet<string> Keys(string f) => new HashSet<string>(Regex.Matches(File.ReadAllText(Path.Combine(src, "OptiPaie.Localization", "Resources", f)), "<data name=\"([^\"]+)\"")
                .Cast<Match>().Select(m => m.Groups[1].Value));
            HashSet<string> fr = Keys("Strings.resx"), ar = Keys("Strings.ar.resx");
            Assert.That(fr.Except(ar).Concat(ar.Except(fr)), Is.Empty, "in one language only");

            var missing = new List<string>();
            foreach (string file in Directory.GetFiles(Path.Combine(src, "OptiPaie.Desktop"), "*.*", SearchOption.AllDirectories)
                .Where(f => (f.EndsWith(".xaml") || f.EndsWith(".cs")) && !f.Contains("\\obj\\") && !f.Contains("\\bin\\")))
            {
                foreach (Match m in Regex.Matches(File.ReadAllText(file), @"loc:Loc (?:Key=)?([A-Za-z0-9_]+)|(?:\bL|\bT|Instance)[\(\[]""([A-Za-z][A-Za-z0-9]*_[A-Za-z0-9_]+)""[\)\]]"))
                {
                    string key = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                    if (!fr.Contains(key)) missing.Add(Path.GetFileName(file) + ": " + key);
                }
            }
            Assert.That(missing.Distinct(), Is.Empty);
        }

        [TestCase("Employé introuvable. / الموظف غير موجود.", true, "الموظف غير موجود.")]
        [TestCase("Employé introuvable. / الموظف غير موجود.", false, "Employé introuvable.")]
        [TestCase("C:\\Dossier\\paie.pdf", true, "C:\\Dossier\\paie.pdf")]
        [TestCase("Le bulletin de بوزيدي محمد est enregistré.", false, "Le bulletin de بوزيدي محمد est enregistré.")]
        public void One_language_at_a_time(string message, bool arabic, string expected)
        {
            Assert.That(ServiceText.In(message, arabic), Is.EqualTo(expected));
        }

        private static string SourceRoot()
        {
            for (var d = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "OptiPaie.sln"))) return Path.Combine(d.FullName, "src");
            throw new DirectoryNotFoundException("OptiPaie.sln");
        }

        private static bool Words(string s) =>
            !Regex.IsMatch(s, "^[A-Za-z]+_[A-Za-z0-9_]+$") && Regex.Matches(s, @"[A-Za-zÀ-ÿ]{2,}").Count >= 2 && Regex.IsMatch(s, "[a-zà-ÿ]{3,}");

        /// <summary>The message as it would read: the literals joined, every computed part replaced by « 12 ». Null when no literal.</summary>
        private static string FirstArgument(string t, int i)
        {
            var sb = new StringBuilder();
            bool literal = false;
            while (i < t.Length)
            {
                while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
                Match q = Regex.Match(t.Substring(i, Math.Min(3, t.Length - i)), "^([$@]{0,2})\"");
                if (q.Success)
                {
                    literal = true;
                    bool verbatim = q.Groups[1].Value.Contains("@"), holes = q.Groups[1].Value.Contains("$");
                    i += q.Length;
                    int depth = 0;
                    for (; i < t.Length; i++)
                    {
                        char c = t[i];
                        if (holes && c == '{' && depth == 0 && t[i + 1] == '{') { sb.Append('{'); i++; continue; }
                        if (holes && c == '{') { if (depth++ == 0) sb.Append("12"); continue; }
                        if (holes && c == '}' && depth > 0) { depth--; continue; }
                        if (depth > 0) continue;
                        if (c == '"') { if (verbatim && t[i + 1] == '"') { sb.Append('"'); i++; continue; } break; }
                        if (c == '\\' && !verbatim) { i++; sb.Append(t[i] == 'n' ? '\n' : t[i] == 'r' ? ' ' : t[i]); continue; }
                        sb.Append(c);
                    }
                    i++;
                }
                else
                {
                    int depth = 0;
                    for (; i < t.Length; i++)
                    {
                        char c = t[i];
                        if (c == '"') { for (i++; i < t.Length && t[i] != '"'; i++) if (t[i] == '\\') i++; continue; }
                        if (c == '(' || c == '[' || c == '{') depth++;
                        else if (c == ')' || c == ']' || c == '}') { if (depth-- == 0) break; }
                        else if (depth == 0 && (c == '+' || c == ',' || c == ';' || c == '?')) break;
                    }
                    if (i < t.Length && t[i] == '?') return null; // chosen by a condition
                    sb.Append("12");
                }
                while (i < t.Length && char.IsWhiteSpace(t[i])) i++;
                if (i >= t.Length || t[i] != '+') break;
                i++;
            }
            return literal ? sb.ToString() : null;
        }
    }
}
