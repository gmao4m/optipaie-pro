using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.64.0 - THE RELEASE SPEED CHECK (study 3, A8). Builds a 100-employee company with a year of use (the
    /// study-3 builder: payslips, attendance every day, leave, advances, loans, contracts, documents), opens the
    /// real main window, and times the main actions twice (median) with the number of database requests each
    /// sends. Compared with Speed\speed-baseline.csv (the last release, measured on the GitHub runner):
    ///   - a screen that froze (no answer for 20 s)                                  -> FAIL
    ///   - an action sending more than 25 % (+20) more database requests             -> FAIL (a new "one read per row")
    ///   - an action more than 1.5 x slower AND more than 0.5 s slower                -> FAIL ("significantly slower")
    /// A release that fails here does not ship unless the owner is told in the first line and accepts it
    /// (then SPEED_CHECK_ACCEPT=1 lets it pass, the report still says what got slower).
    /// The report (speed-report.md) goes to the test folder and to the GitHub job summary.
    /// A baseline line "UNSET" means: measure and report only (first run on a new machine).
    ///
    /// 1.66.0 - SECONDS ARE ONLY COMPARED WITH SECONDS OF THE SAME KIND OF MACHINE. speed-baseline.csv was measured on the
    /// GitHub runner, so its seconds are judged there only (GITHUB_ACTIONS). On any other PC this test still refuses a frozen
    /// screen and more database requests (the same on every machine), shows the seconds and does not judge them: there,
    /// tools\speed-check.ps1 measures the last published release and this one in turn, on that PC, in the same hour.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Category("SpeedCheck")]
    public sealed class SpeedCheckTests
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary>The actions the check keeps (the ones customers do every month).</summary>
        private static readonly string[] Main =
        {
            "main window (shell) shown", "open: dashboard", "open: employee list", "search employee by name (typed letter by letter: B,BE,BEN,BENA)",
            "open: attendance (this month + today)", "open: leave", "open: advances & loans", "open: archive", "open: reports",
            "open: CNAS declarations", "open one employee's card", "attendance: save one day (one employee absent today)",
            "payroll: open the « whole month » window (plan of December)", "payroll: run the whole month for everyone (December)",
            "open one payslip (archive « › »: data + PDF)", "batch printing: all payslips of November in one PDF",
            "close the month (November: journal + totals + payment lists)", "livre de paie, whole year 2026",
            "add one new employee (form → save)", "import 50 employees from Excel (read + preview + import)"
        };

        [Test]
        public void Main_actions_at_100_employees_are_not_slower_than_the_last_release()
        {
            string root = Path.Combine(Path.GetTempPath(), "optipaie-speedcheck-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            string here = TestContext.CurrentContext.TestDirectory;
            string sizeLine = Study3Companies.BuildCompany(root, 100);
            TestContext.Progress.WriteLine(sizeLine);

            List<string> rows = new Study3Timing().Collect(root, Path.Combine(here, "Study3Data", "import-50.xlsx"), new[] { 100 }, 2, null, false);
            var now = new Dictionary<string, (double Seconds, int Queries, bool Froze)>();
            foreach (IGrouping<string, string[]> g in rows.Skip(1).Select(Split).Where(r => r[0] == "100").GroupBy(r => r[2]))
            {
                bool froze = g.Any(r => r[3] == "FROZE" || (r.Length > 6 && r[6] == "STALL"));
                List<double> ms = g.Where(r => double.TryParse(r[3], NumberStyles.Float, Inv, out _)).Select(r => double.Parse(r[3], Inv)).OrderBy(x => x).ToList();
                double median = ms.Count == 0 ? 0 : ms.Count % 2 == 1 ? ms[ms.Count / 2] : (ms[ms.Count / 2 - 1] + ms[ms.Count / 2]) / 2;
                int queries = g.Select(r => int.TryParse(r[4], out int q) ? q : 0).FirstOrDefault();
                now[g.Key] = (median / 1000.0, queries, froze);
            }

            var baseline = new Dictionary<string, (double Seconds, int Queries)>();
            string basePath = Path.Combine(here, "Speed", "speed-baseline.csv");
            bool unset = !File.Exists(basePath) || File.ReadAllText(basePath).Contains("UNSET");
            if (!unset)
                foreach (string[] r in File.ReadAllLines(basePath).Skip(1).Where(l => l.Trim().Length > 0).Select(Split))
                    baseline[r[0]] = (double.Parse(r[1], Inv), int.Parse(r[2], Inv));

            bool sameMachine = string.Equals(Environment.GetEnvironmentVariable("GITHUB_ACTIONS"), "true", StringComparison.OrdinalIgnoreCase);
            var problems = new List<string>();
            var report = new StringBuilder();
            report.AppendLine("## OptiPaie speed check - 100 employees, one year of use (" + sizeLine + ")");
            report.AppendLine();
            report.AppendLine("| action | seconds now | seconds last release | requests now | requests last release | verdict |");
            report.AppendLine("|---|---:|---:|---:|---:|---|");
            var csv = new List<string> { "action,seconds,queries" };
            foreach (string action in Main)
            {
                if (!now.TryGetValue(action, out var n)) { problems.Add("not measured: " + action); continue; }
                csv.Add("\"" + action + "\"," + n.Seconds.ToString("0.000", Inv) + "," + n.Queries.ToString(Inv));
                string verdict = "ok";
                bool hasBase = baseline.TryGetValue(action, out var b);
                if (n.Froze) verdict = "FROZE";
                else if (hasBase && n.Queries > b.Queries * 1.25 + 20) verdict = "MORE REQUESTS";
                else if (hasBase && sameMachine && n.Seconds > b.Seconds * 1.5 && n.Seconds > b.Seconds + 0.5) verdict = "SLOWER";
                if (verdict != "ok") problems.Add(verdict + ": " + action + " - " + n.Seconds.ToString("0.00", Inv) + " s / " + n.Queries + " requests" +
                                                  (hasBase ? " (last release " + b.Seconds.ToString("0.00", Inv) + " s / " + b.Queries + ")" : ""));
                report.AppendLine("| " + action + " | " + n.Seconds.ToString("0.00", Inv) + " | " + (hasBase ? b.Seconds.ToString("0.00", Inv) : "-") +
                                  " | " + n.Queries + " | " + (hasBase ? b.Queries.ToString(Inv) : "-") + " | " + verdict + " |");
            }

            if (Study3Timing.AnyStall) problems.Add("FROZE: a screen did not answer for 20 s during the check");
            report.AppendLine();
            if (!sameMachine) report.AppendLine("(This PC is not the GitHub runner the reference seconds come from: freezes and requests are judged here, seconds are not. To judge them: tools\\speed-check.ps1)");
            report.AppendLine(problems.Count == 0 ? (sameMachine ? "**Verdict: not slower than the last release.**" : "**Verdict: no freeze, no more requests than the last release.**") : "**Verdict: " + problems.Count + " problem(s):**");
            foreach (string p in problems) report.AppendLine("- " + p);
            if (unset) report.AppendLine("- (no baseline yet on this machine: measured and reported only - commit speed-now.csv as Speed/speed-baseline.csv)");

            File.WriteAllText(Path.Combine(here, "speed-report.md"), report.ToString());
            File.WriteAllLines(Path.Combine(here, "speed-now.csv"), csv);
            string summary = Environment.GetEnvironmentVariable("GITHUB_STEP_SUMMARY");
            if (!string.IsNullOrEmpty(summary)) File.AppendAllText(summary, report.ToString());
            TestContext.Progress.WriteLine(report.ToString());

            if (unset || Environment.GetEnvironmentVariable("SPEED_CHECK_ACCEPT") == "1") return;
            Assert.That(problems, Is.Empty, "The release is slower than the last one - tell the owner in the FIRST LINE before shipping:\n" + string.Join("\n", problems));
        }

        private static string[] Split(string line)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            bool quoted = false;
            foreach (char c in line)
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (c == ',' && !quoted) { parts.Add(cur.ToString()); cur.Clear(); continue; }
                cur.Append(c);
            }
            parts.Add(cur.ToString());
            return parts.ToArray();
        }
    }
}
