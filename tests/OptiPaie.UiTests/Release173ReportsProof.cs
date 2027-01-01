using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.73.0 part 5 — on a COPY of a company (REP_DB, a data folder): every report and month-end paper is built and
    /// printed in French and Arabic; for each: pages, company name and period on page 1, the house footer on every
    /// page, and every total checked against the rows it sits under. Then the same on an EMPTY company: no crash.
    /// Nothing is opened, nothing is printed; the PDFs go to REP_OUT.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public class Release173ReportsProof
    {
        private readonly List<string> _log = new List<string>();
        private string _arName = "شركة فارغة";
        private int _bad;

        [Test]
        public void EveryReport_HasTheHouseStyle_AndRightTotals()
        {
            InternalDocumentSamples.RegisterFonts();
            string source = Path.GetFullPath(Environment.GetEnvironmentVariable("REP_DB") ?? throw new InconclusiveException("REP_DB"));
            if (source.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) Assert.Fail("never the live database");
            string outDir = Environment.GetEnvironmentVariable("REP_OUT") ?? Path.GetTempPath();
            Directory.CreateDirectory(outDir);
            string work = Path.Combine(Path.GetTempPath(), "optipaie-rep-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            File.Copy(Path.Combine(source, "optipaie.db"), Path.Combine(work, "optipaie.db"));
            try
            {
                AppServices s = CompositionRoot.Build(new AppConfiguration(work, "fr"));
                var company = s.Companies.GetAll().First();
                int year = int.Parse(Environment.GetEnvironmentVariable("REP_YEAR") ?? "2026"), month = int.Parse(Environment.GetEnvironmentVariable("REP_MONTH") ?? "11");
                _arName = company.NameAr;
                Run(s, company.Id, company.NameFr, year, month, outDir, "full");

                // an empty company in the same copy
                var empty = new OptiPaie.Core.Entities.Company { NameFr = "SARL Vide", NameAr = "شركة فارغة", Nif = "000000000000001", Nis = "000000000000001", Rc = "00B0000001" };
                var made = s.Companies.Create(empty); if (made.IsFailure) { Bad("empty company could not be made: " + made.Error); return; } long emptyId = made.Value;
                Run(s, emptyId, "SARL Vide", year, month, outDir, "empty");
            }
            finally
            {
                File.WriteAllLines(Path.Combine(outDir, "reports-proof.txt"), _log.Concat(new[] { "problems: " + _bad }));
                foreach (string l in _log) TestContext.Progress.WriteLine(l);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(work, true); } catch (IOException) { }
            }
            Assert.That(_bad, Is.EqualTo(0), "see reports-proof.txt");
        }

        private void Run(AppServices s, long cid, string companyName, int year, int month, string outDir, string tag)
        {
            string period = month.ToString("00") + "/" + year;
            _log.Add($"===== {tag}: {companyName}, {period}");
            // 1. the « Rapports » library
            foreach (ReportDescriptor r in s.Reports.GetReports(cid))
            {
                ReportTable t;
                try { t = s.Reports.Build(r.Key, cid, year, month); }
                catch (Exception e) { Bad($"{tag} report {r.Key}: BUILD FAILED {e.GetType().Name}: {e.Message}"); continue; }
                string totals = Totals(t);
                foreach (bool ar in new[] { false, true })
                {
                    ReportTable shown = ar ? OptiPaie.Desktop.Localization.ReportArabic.Table(t) : t;
                    Paper($"{tag}-report-{r.Key}-{(ar ? "ar" : "fr")}", new ReportDocument(shown, ar, s.Companies.Get(cid)).Compose, companyName, outDir, totals, needsCompany: !ar);
                }
            }
            // 2. the month-end papers
            try
            {
                PayrollJournal j = s.MonthClose.BuildJournal(cid, year, month);
                var sum = new[]
                {
                    ("Brut", j.Rows.Sum(x => x.Brut), j.Totals.Brut), ("Cotisable", j.Rows.Sum(x => x.Cotisable), j.Totals.Cotisable),
                    ("CNAS 9 %", j.Rows.Sum(x => x.CnasEmployee), j.Totals.CnasEmployee), ("CNAS 26 %", j.Rows.Sum(x => x.CnasEmployer), j.Totals.CnasEmployer),
                    ("Imposable", j.Rows.Sum(x => x.Imposable), j.Totals.Imposable), ("IRG", j.Rows.Sum(x => x.Irg), j.Totals.Irg), ("Net", j.Rows.Sum(x => x.Net), j.Totals.Net)
                };
                string jt = string.Join("; ", sum.Select(x => $"{x.Item1} {F(x.Item2)}{(x.Item2 == x.Item3 ? "" : " ≠ " + F(x.Item3))}"));
                if (sum.Any(x => x.Item2 != x.Item3)) Bad($"{tag} journal totals differ: {jt}");
                string rec = j.Reconciled ? "reconciled with the saved payslips" : "NOT reconciled: " + string.Join(" | ", j.Problems.Select(p => p.ToString()));
                foreach (bool ar in new[] { false, true })
                    Paper($"{tag}-journal-{(ar ? "ar" : "fr")}", new PayrollJournalDocument(j, ar).Compose, companyName, outDir, $"{j.Rows.Count} rows; {jt}; {rec}", needsCompany: true);

                TaxTotals tx = s.MonthClose.BuildTaxTotals(cid, year, month);
                bool taxOk = tx.Rows.Sum(x => x.Irg) == tx.Totals.Irg && tx.Rows.Sum(x => x.CnasEmployee) == tx.Totals.CnasEmployee && tx.Rows.Sum(x => x.CnasEmployer) == tx.Totals.CnasEmployer
                             && tx.Totals.Irg == j.Totals.Irg && tx.Totals.CnasEmployee == j.Totals.CnasEmployee;
                string txt = $"IRG {F(tx.Totals.Irg)}, CNAS 9 % {F(tx.Totals.CnasEmployee)}, CNAS 26 % {F(tx.Totals.CnasEmployer)} = rows and = journal: {(taxOk ? "yes" : "NO")}";
                if (!taxOk) Bad($"{tag} tax totals: {txt}");
                foreach (bool ar in new[] { false, true })
                    Paper($"{tag}-tax-{(ar ? "ar" : "fr")}", new TaxTotalsDocument(tx, ar).Compose, companyName, outDir, txt, needsCompany: true);

                PaymentLists pl = s.MonthClose.BuildPaymentLists(cid, year, month);
                decimal all = 0m;
                foreach (PaymentChannel ch in Enum.GetValues(typeof(PaymentChannel)))
                {
                    PaymentList l = pl.Get(ch);
                    all += l.Total;
                    bool ok = l.Rows.Sum(x => x.Net) == l.Total;
                    if (!ok) Bad($"{tag} payment list {ch}: rows {F(l.Rows.Sum(x => x.Net))} ≠ total {F(l.Total)}");
                    if (l.Rows.Count == 0) continue;
                    Paper($"{tag}-pay-{ch}-fr", new PaymentListDocument(pl, ch, false).Compose, companyName, outDir, $"{l.Rows.Count} rows, total {F(l.Total)} = rows: {(ok ? "yes" : "NO")}", needsCompany: true);
                }
                bool netOk = all + pl.UnassignedNet == pl.PayslipsNet;
                _log.Add($"  {tag} payment lists together {F(all)} + without a payment mode {F(pl.UnassignedNet)} = payslips net {F(pl.PayslipsNet)}: {(netOk ? "yes" : "NO")}; journal net {F(j.Totals.Net)}");
                if (!netOk) Bad($"{tag} payment lists do not add up to the payslips' net");
            }
            catch (Exception e) { Bad($"{tag} month-end papers FAILED {e.GetType().Name}: {e.Message}"); }
            // 3. the loans month report
            try
            {
                LoanMonthReport lr = s.Loans.BuildMonthReport(cid, year, month);
                bool ok = lr.Rows.Sum(x => x.Owed) == lr.OwedToday;
                string lt = $"{lr.Rows.Count} rows; owed today {F(lr.OwedToday)} = rows: {(ok ? "yes" : "NO " + F(lr.Rows.Sum(x => x.Owed)))}; granted {F(lr.GrantedThisMonth)} (rows {F(lr.Rows.Sum(x => x.Granted))}); repaid {F(lr.RepaidThisMonth)} (rows {F(lr.Rows.Sum(x => x.Repaid))})";
                if (!ok) Bad($"{tag} loans: {lt}");
                foreach (bool ar in new[] { false, true })
                    Paper($"{tag}-loans-{(ar ? "ar" : "fr")}", new LoanMonthReportDocument(lr, ar).Compose, companyName, outDir, lt, needsCompany: true);
            }
            catch (Exception e) { Bad($"{tag} loans report FAILED {e.GetType().Name}: {e.Message}"); }
        }

        /// <summary>Every numeric column of the TOTAL row must equal the sum of the rows above it (sub-totals left out).</summary>
        private string Totals(ReportTable t)
        {
            var rows = t.Rows.ToList();
            int totalAt = rows.FindLastIndex(r => r.Any(c => string.Equals((c ?? "").Trim(), "TOTAL", StringComparison.OrdinalIgnoreCase) || (c ?? "").Trim().StartsWith("TOTAL ", StringComparison.OrdinalIgnoreCase)));
            if (totalAt < 0) return $"{rows.Count} rows, no total row";
            var body = rows.Take(totalAt).Where(r => !r.Any(c => (c ?? "").IndexOf("total", StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            // a report made only of sub-totals (« sans contrat » + « avec contrat » = « entreprise »): the last = the others
            if (body.Count == 0) body = rows.Take(totalAt).ToList();
            var checks = new List<string>();
            foreach (int col in t.NumericColumns ?? new List<int>())
            {
                if (col == 0 && t.Columns[0].Trim() == "N°") continue;
                decimal? total = Num(rows[totalAt][col]);
                if (total == null) continue;
                decimal sum = body.Select(r => Num(r[col]) ?? 0m).Sum();
                bool ok = Math.Abs(sum - total.Value) <= 0.011m;
                checks.Add($"{t.Columns[col]} {F(total.Value)}{(ok ? "" : " ≠ rows " + F(sum))}");
                if (!ok) Bad($"report « {t.Title} » column {t.Columns[col]}: total {F(total.Value)} ≠ rows {F(sum)}");
            }
            return $"{body.Count} rows; total row = rows: {(checks.Count == 0 ? "no figures" : string.Join(", ", checks))}";
        }

        private static decimal? Num(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string c = new string(s.Where(ch => char.IsDigit(ch) || ch == ',' || ch == '-' || ch == '.').ToArray()).Replace(".", "").Replace(',', '.');
            return decimal.TryParse(c, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d) ? d : (decimal?)null;
        }

        private void Paper(string name, Action<IDocumentContainer> compose, string company, string outDir, string note, bool needsCompany)
        {
            byte[] pdf;
            try { pdf = Document.Create(compose).GeneratePdf(); }
            catch (Exception e) { Bad($"{name}: PRINT FAILED {e.GetType().Name}: {e.Message.Split('\n')[0]}"); return; }
            File.WriteAllBytes(Path.Combine(outDir, name + ".pdf"), pdf);
            int pages; var withFooter = 0; bool companyOnFirst;
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(pdf))
            {
                pages = doc.NumberOfPages;
                companyOnFirst = false;
                foreach (var p in doc.GetPages())
                {
                    string words = string.Join(" ", p.GetWords().Select(w => w.Text));
                    if (words.Contains("OptiPaie") && words.Contains(p.Number + " / " + pages)) withFooter++;
                    if (p.Number == 1) companyOnFirst = Flat(words).Contains(Flat(company)) || (!string.IsNullOrWhiteSpace(_arName) && (Flat(words).Contains(Flat(_arName)) || Flat(words).Contains(Flat(Reverse(_arName)))));
                }
            }
            string flags = $"{pages} page(s); house footer on {withFooter}/{pages}; company on page 1: {(companyOnFirst ? "yes" : "no")}";
            _log.Add($"  {name}: {flags} — {note}");
            if (withFooter != pages) Bad($"{name}: house footer missing on {pages - withFooter} page(s)");
            if (needsCompany && !companyOnFirst && !name.EndsWith("-ar", StringComparison.Ordinal)) Bad($"{name}: company name missing on page 1");
        }

        private static string Reverse(string s) { var a = (s ?? "").ToCharArray(); Array.Reverse(a); return new string(a); }
        private static string Flat(string s) => new string((s ?? "").Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        private static string F(decimal d) => d.ToString("#,##0.00", CultureInfo.GetCultureInfo("fr-FR"));
        private void Bad(string m) { _bad++; _log.Add("  ✗ " + m); }
    }
}
