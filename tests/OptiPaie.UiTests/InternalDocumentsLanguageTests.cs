using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.65.0 — the owner's rule: a printed document that stays inside the company follows the program
    /// language. For each of the six internal documents (the « Rapports » sheet + CSV, the three attendance
    /// PDFs, the loan ledger, the team leave balances + CSV, the employee dossier, the performance report):
    /// it renders in French and in Arabic from small in-memory data; the Arabic print embeds the Arabic
    /// face; and none of the French program words it used to print is left in the Arabic one. No database,
    /// no data folder.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class InternalDocumentsLanguageTests
    {
        private static readonly Company Co = new Company { Id = 1, NameFr = "SARL Atlas", NameAr = "شركة أطلس" };

        [OneTimeSetUp]
        public void Fonts() => InternalDocumentSamples.RegisterFonts();

        // ---- helpers -------------------------------------------------------------------------------

        private static bool EmbedsArabicFont(byte[] pdf) => Encoding.ASCII.GetString(pdf).Contains("PlexSansArabic");

        private static void AssertArabic(byte[] pdf, params string[] frenchWords)
        {
            Assert.That(pdf, Is.Not.Null.And.Not.Empty);
            Assert.That(EmbedsArabicFont(pdf), Is.True, "the Arabic print must embed the Arabic face");
            // the product name in the house footer (« 01/01/2027 · OptiPaie PRO · 1 / 2 ») is a name, not a French word
            string text = InternalDocumentSamples.Text(pdf).Replace("OptiPaie PRO", "");
            var left = frenchWords.Where(w => text.IndexOf(w, StringComparison.Ordinal) >= 0).ToList();
            Assert.That(left, Is.Empty, "French program words left in the Arabic print: " + string.Join(", ", left) + "\n" + text);
        }

        private static void AssertFrench(byte[] pdf, params string[] frenchWords)
        {
            Assert.That(pdf, Is.Not.Null.And.Not.Empty);
            string text = InternalDocumentSamples.Text(pdf);
            foreach (string w in frenchWords) Assert.That(text, Does.Contain(w), "the French print keeps its words");
        }

        private static Dictionary<long, string> ArabicNames() => new Dictionary<long, string> { [1] = "بن علي كريم", [2] = "حداد نادية" };

        // ---- 1 · « Rapports » sheet + CSV ----------------------------------------------------------

        [Test]
        public void Report_Pdf_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new ReportDocument(InternalDocumentSamples.Report()).Compose),
                "Effectif", "Employé", "Département", "Embauche", "TOTAL");

            ReportTable ar = ReportsViewModel.ForExport(InternalDocumentSamples.Report(), true, Co);
            Assert.That(ar.Subtitle, Does.StartWith("شركة أطلس"), "the company's Arabic name replaces the French one");
            Assert.That(ar.Columns, Has.None.EqualTo("Employé"));
            AssertArabic(InternalDocumentSamples.Pdf(new ReportDocument(ar, true).Compose),
                "Effectif", "roster", "Employé", "Département", "Poste", "Contrat", "Embauche", "Salaire", "TOTAL", "Total",
                "actif", "SARL Atlas", "CDI", "CDD");
        }

        [Test]
        public void Report_Csv_Has_Arabic_Headers_In_Arabic_And_The_Same_French_Headers_Otherwise()
        {
            string fr = ReportsViewModel.Csv(ReportsViewModel.ForExport(InternalDocumentSamples.Report(), false, Co));
            Assert.That(fr.Split('\n')[0].TrimEnd('\r'), Is.EqualTo("N°;Employé;Département;Poste;Contrat;Embauche;Salaire de base"));

            string ar = ReportsViewModel.Csv(ReportsViewModel.ForExport(InternalDocumentSamples.Report(), true, Co));
            string head = ar.Split('\n')[0].TrimEnd('\r');
            Assert.That(head, Is.EqualTo("الرقم;الموظف;القسم;المنصب;العقد;التوظيف;الأجر القاعدي"));
            Assert.That(ar, Does.Contain("المجموع").And.Not.Contain("TOTAL").And.Not.Contain(";CDI;"));
        }

        [Test]
        public void Cacobatph_Declarations_Stay_French()
        {
            Assert.That(ReportsViewModel.PrintsInArabic(OptiPaie.Services.ReportService.DasCacobatph, true), Is.False);
            Assert.That(ReportsViewModel.PrintsInArabic(OptiPaie.Services.ReportService.DacCacobatph, true), Is.False);
            Assert.That(ReportsViewModel.PrintsInArabic(OptiPaie.Services.ReportService.Headcount, true), Is.True);
            Assert.That(ReportsViewModel.PrintsInArabic(OptiPaie.Services.ReportService.Headcount, false), Is.False);
            ReportTable t = InternalDocumentSamples.Report();
            Assert.That(ReportsViewModel.ForExport(t, false, Co), Is.SameAs(t), "French = the table as built");
        }

        // ---- 2 · attendance: sheet, per-employee summary, period totals ----------------------------

        private static AttendanceSheetModel ArabicSheet()
        {
            AttendanceSheetModel m = InternalDocumentSamples.Sheet();
            m.CompanyName = ArabicPdf.Pick(Co.NameAr, Co.NameFr);
            m.Year = 2026; m.Month = 1;
            m.Legend = AttendanceSheetDocument.Legend(true);
            var letters = new Dictionary<string, string> { ["P"] = "ح", ["A"] = "غ", ["C"] = "ع" };
            m.Rows[0].Name = "بن علي كريم";
            m.Rows[1].Name = "حداد نادية";
            foreach (AttendanceSheetRow r in m.Rows) r.Day = r.Day.Select(d => letters.TryGetValue(d, out string a) ? a : d).ToArray();
            return m;
        }

        private static AttendanceSummaryModel ArabicSummary()
        {
            AttendanceSummaryModel m = InternalDocumentSamples.Summary();
            m.CompanyName = Co.NameAr; m.Year = 2026; m.Month = 1;
            m.Rows[0].Name = "بن علي كريم";
            m.Rows[1].Name = "حداد نادية";
            return m;
        }

        private static readonly string[] FrenchMonths =
            { "janvier", "Janvier", "février", "décembre", "Décembre" };

        [Test]
        public void Attendance_Sheet_French_And_Arabic()
        {
            Assert.That(AttendanceSheetDocument.Legend(false).Select(l => l.Label),
                Is.EqualTo(new[] { "Présent", "Absent", "Absence justifiée", "Congé", "Demi-journée", "Retard", "Mission", "Repos travaillé" }),
                "the French legend is the one printed before");
            AssertFrench(InternalDocumentSamples.Pdf(new AttendanceSheetDocument(InternalDocumentSamples.Sheet()).Compose),
                "Feuille", "présence", "Employé", "Légende", "Présent", "janvier");
            AssertArabic(InternalDocumentSamples.Pdf(new AttendanceSheetDocument(ArabicSheet(), true).Compose),
                FrenchMonths.Concat(new[] { "Feuille", "présence", "Employé", "Légende", "Présent", "Absent", "Congé", "Demi", "Retard",
                    "Mission", "Repos", "SARL" }).ToArray());
            Assert.That(AttendanceSheetDocument.Legend(true).SelectMany(l => new[] { l.Letter, l.Label }).Any(s => s.Any(c => c >= 'A' && c <= 'z')),
                Is.False, "the Arabic legend holds no Latin letter");
        }

        [Test]
        public void Attendance_Summary_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new AttendanceSummaryDocument(InternalDocumentSamples.Summary()).Compose),
                "Récapitulatif", "Employé", "Jours", "Travaillés", "Retenue", "TOTAL");
            AssertArabic(InternalDocumentSamples.Pdf(new AttendanceSummaryDocument(ArabicSummary(), true).Compose),
                FrenchMonths.Concat(new[] { "Récapitulatif", "présence", "Employé", "Jours", "Travaillés", "Absents", "Congé", "Demi",
                    "Retards", "Retenue", "TOTAL", "SARL", "BENALI" }).ToArray());
        }

        [Test]
        public void Attendance_Period_Totals_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new AttendancePeriodSummaryDocument(InternalDocumentSamples.Summary()).Compose),
                "Synthèse", "Effectif", "Retenue", "(DA)");
            AssertArabic(InternalDocumentSamples.Pdf(new AttendancePeriodSummaryDocument(ArabicSummary(), true).Compose),
                FrenchMonths.Concat(new[] { "Synthèse", "présence", "Effectif", "employé", "Jours", "travaillés", "Absences", "Congé",
                    "Demi", "Retards", "Retenue", "DA", "SARL" }).ToArray());
        }

        [Test]
        public void Arabic_Month_Names_Are_The_Algerian_Ones()
        {
            Assert.That(Enumerable.Range(1, 12).Select(UiMonths.ArabicName), Is.EqualTo(new[]
                { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" }));
        }

        // ---- 3 · loan ledger -----------------------------------------------------------------------

        [Test]
        public void Loan_Ledger_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new LoanLedgerDocument(InternalDocumentSamples.Ledger()).Compose),
                "État", "Employé", "Prêté", "Restant", "TOTAL", "retard");

            LoanLedgerReport ar = LoanLedgerDocument.WithArabicNames(InternalDocumentSamples.Ledger(), Co.NameAr, null,
                loanId => loanId == 11 ? "بن علي كريم" : "حداد نادية");
            Assert.That(ar.CompanyName, Is.EqualTo("شركة أطلس"));
            Assert.That(ar.Lines.Select(l => l.EmployeeName), Is.EqualTo(new[] { "بن علي كريم", "حداد نادية" }));
            Assert.That(ar.TotalLent, Is.EqualTo(75000m), "figures untouched");
            AssertArabic(InternalDocumentSamples.Pdf(new LoanLedgerDocument(ar, true).Compose),
                FrenchMonths.Concat(new[] { "État", "prêts", "avances", "Toute", "entreprise", "Employé", "Type", "Prêté", "Recouvré",
                    "Restant", "TOTAL", "Avance", "Prêt", "cours", "Soldé", "retard", "échéance", "SARL", "BENALI" }).ToArray());
        }

        // ---- 4 · team leave balances + CSV ---------------------------------------------------------

        [Test]
        public void Leave_Balances_Pdf_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new LeaveBalanceReportDocument(InternalDocumentSamples.LeaveBalances()).Compose),
                "Soldes", "Employé", "Droit", "Restant", "Sans");

            LeaveBalanceReportModel m = InternalDocumentSamples.LeaveBalances();
            m.CompanyName = Co.NameAr;
            m.Names = ArabicNames();
            Assert.That(m.NameOf(m.Rows[0]), Is.EqualTo("بن علي كريم"));
            AssertArabic(InternalDocumentSamples.Pdf(new LeaveBalanceReportDocument(m, true).Compose),
                "Soldes", "congés", "Employé", "Droit", "Pris", "attente", "Restant", "Autres", "Sans", "solde", "SARL", "BENALI");
        }

        [Test]
        public void Leave_Balances_Csv_French_Unchanged_And_Arabic_Headers()
        {
            List<LeaveBalance> rows = InternalDocumentSamples.LeaveBalances().Rows;
            string fr = LeaveBalancesViewModel.Csv(rows, false);
            Assert.That(fr, Is.EqualTo(
                "Employé;Droit annuel;Pris;En attente;Restant;Autres congés;Sans solde" + Environment.NewLine +
                "BENALI Karim;30;12;3;15;2;0" + Environment.NewLine +
                "HADDAD Nadia;30;5.5;0;24.5;0;1" + Environment.NewLine), "the French CSV is the one exported before");

            string ar = LeaveBalancesViewModel.Csv(rows, true, ArabicNames());
            string[] lines = ar.Split(new[] { Environment.NewLine }, StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines[0], Is.EqualTo("الموظف;الحق السنوي;المأخوذة;قيد الانتظار;المتبقي;عطل أخرى;بدون أجر"));
            Assert.That(lines[1], Is.EqualTo("بن علي كريم;30;12;3;15;2;0"));
            Assert.That(ar, Does.Not.Contain("Employé").And.Not.Contain("BENALI"));
        }

        // ---- 5 · employee dossier ------------------------------------------------------------------

        [Test]
        public void Employee_Dossier_French_And_Arabic()
        {
            AssertFrench(InternalDocumentSamples.Pdf(new EmployeeDossierDocument(InternalDocumentSamples.Dossier()).Compose),
                "DOSSIER", "Matricule", "Contrats", "Aucune");

            EmployeeDossier d = InternalDocumentSamples.Dossier();
            // What the profile screen gives in Arabic (its own labels) + the Arabic names.
            d.CompanyName = Co.NameAr; d.FullName = "بن علي كريم"; d.Poste = "لحّام"; d.Department = "الإنتاج";
            d.ContractType = "عقد غير محدد المدة"; d.Status = "نشط"; d.AttendancePeriod = "ديسمبر 2026"; d.LatestScore = "78 / 100 (جيد)";
            d.Contracts = new List<string[]> { new[] { "عقد غير محدد المدة", "لحّام", "45 000,00", "01/03/2020 → —", "ساري" } };
            d.Payslips = new List<string[]> { new[] { "نوفمبر 2026", "41 230,50" } };
            d.Loans = new List<string[]> { new[] { "60 000,00", "5 000,00", "40 000,00", "جارٍ" } };
            d.Goals = new List<string[]> { new[] { "تقييم 2026", "78 / 100", "جيد" } };
            AssertArabic(InternalDocumentSamples.Pdf(new EmployeeDossierDocument(d, true).Compose),
                FrenchMonths.Concat(new[] { "DOSSIER", "Dossier", "EMPLOYÉ", "employé", "Matricule", "Embauche", "Contrat", "Présence",
                    "Présents", "Absents", "Retards", "Congés", "Droit", "Pris", "Restant", "attente", "Dernière", "évaluation", "Aucune",
                    "Paie", "bulletins", "Prêts", "avances", "Matériel", "Formation", "Objectifs", "Parcours", "carrière", "Statut",
                    "Période", "Montant", "page", "SARL", "BENALI" }).ToArray());
        }

        // ---- 6 · performance report ----------------------------------------------------------------

        [Test]
        public void Performance_Report_French_And_Arabic_Uses_The_Arabic_Face()
        {
            byte[] fr = InternalDocumentSamples.Pdf(new PerformanceReportDocument(InternalDocumentSamples.Performance()).Compose);
            AssertFrench(fr, "Moyenne", "Rapport", "Employé");

            var m = new PerformanceReportModel
            {
                Title = "التقرير العام",
                Subtitle = "2 موظف مقيَّم من 3",
                CompanyName = Co.NameAr,
                AverageText = "74,5 / 100",
                BestText = "الأفضل : بن علي كريم (82)",
                Columns = new[] { "#", "الموظف", "القسم", "العلامة", "التقدير" },
                Rows = new List<string[]> { new[] { "1", "بن علي كريم", "الإنتاج", "82", "جيد جدا" } }
            };
            AssertArabic(InternalDocumentSamples.Pdf(new PerformanceReportDocument(m, true).Compose), "Moyenne", "SARL", "Employé");
        }

        // ---- the run splitter every Arabic print relies on ---------------------------------------

        [Test]
        public void Mixed_Text_Is_Cut_Into_Arabic_Latin_And_Punctuation_Runs()
        {
            Assert.That(ArabicPdf.Segments("شركة أطلس · 2 موظف نشط"), Is.EqualTo(new[] { "شركة أطلس", "·", "2", "موظف نشط" }));
            Assert.That(ArabicPdf.Segments("المجموع: 97 500,00 دج"), Is.EqualTo(new[] { "المجموع:", "97 500,00", "دج" }));
            Assert.That(ArabicPdf.Segments("BENALI Karim"), Is.EqualTo(new[] { "BENALI Karim" }));
            Assert.That(ArabicPdf.Segments("متأخّر (2)"), Is.EqualTo(new[] { "متأخّر", "(2)" }));
            Assert.That(ArabicPdf.Segments(""), Is.Empty);
            Assert.That(ArabicPdf.FullName("", null, "BENALI", "Karim"), Is.EqualTo("BENALI Karim"), "no Arabic name → the French one");
            Assert.That(ArabicPdf.FullName("بن علي", "كريم", "BENALI", "Karim"), Is.EqualTo("بن علي كريم"));
        }
    }
}
