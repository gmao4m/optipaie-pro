using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop.Documents;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// Small in-memory data for the six internal documents that follow the program language (the
    /// « Rapports » sheet, the three attendance PDFs, the loan ledger, the team leave balances, the
    /// employee dossier and the performance report). No database, no data folder.
    /// </summary>
    internal static class InternalDocumentSamples
    {
        public static void RegisterFonts()
        {
            if (Application.Current == null)
            {
                var app = new OptiPaie.Desktop.App();
                typeof(OptiPaie.Desktop.App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            typeof(OptiPaie.Desktop.App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        }

        public static byte[] Pdf(Action<IDocumentContainer> compose) => Document.Create(compose).GeneratePdf();

        public static string Text(byte[] pdf)
        {
            var sb = new StringBuilder();
            using (var doc = UglyToad.PdfPig.PdfDocument.Open(pdf))
                foreach (UglyToad.PdfPig.Content.Page page in doc.GetPages())
                    foreach (var w in page.GetWords()) sb.Append(w.Text).Append(' ');
            return sb.ToString();
        }

        public static ReportTable Report() => new ReportTable
        {
            Title = "Effectif — roster",
            Subtitle = "SARL Atlas · 2 employé(s) actif(s)",
            Columns = new List<string> { "N°", "Employé", "Département", "Poste", "Contrat", "Embauche", "Salaire de base" },
            Rows = new List<IReadOnlyList<string>>
            {
                new List<string> { "1", "BENALI Karim", "Production", "Soudeur", "CDI", "01/03/2020", "45 000,00" },
                new List<string> { "2", "HADDAD Nadia", "Administration", "Comptable", "CDD", "15/09/2023", "52 500,00" },
                new List<string> { "", "TOTAL", "", "", "", "", "97 500,00" },
            },
            NumericColumns = new List<int> { 0, 6 }
        };

        public static AttendanceSheetModel Sheet() => new AttendanceSheetModel
        {
            CompanyName = "SARL Atlas",
            PeriodLabel = "janvier 2026",
            Days = 31,
            Rows = new List<AttendanceSheetRow>
            {
                new AttendanceSheetRow { Name = "BENALI Karim", Day = Enumerable.Range(1, 31).Select(d => d % 7 == 5 ? "" : d == 3 ? "A" : "P").ToArray() },
                new AttendanceSheetRow { Name = "HADDAD Nadia", Day = Enumerable.Range(1, 31).Select(d => d % 7 == 5 ? "" : d == 9 ? "C" : "P").ToArray() },
            },
            Legend = new List<(string, string)>
            {
                ("P", "Présent"), ("A", "Absent"), ("J", "Absence justifiée"), ("C", "Congé"),
                ("½", "Demi-journée"), ("R", "Retard"), ("M", "Mission"), ("T", "Repos travaillé"),
            }
        };

        public static AttendanceSummaryModel Summary()
        {
            var m = new AttendanceSummaryModel { CompanyName = "SARL Atlas", PeriodLabel = "janvier 2026" };
            m.Rows.Add(new AttendanceSummaryRow { Name = "BENALI Karim", DaysDue = 22, Worked = 21, Absent = 1, Leave = 0, Half = 0, Late = 2, Deduction = 2045.45m });
            m.Rows.Add(new AttendanceSummaryRow { Name = "HADDAD Nadia", DaysDue = 22, Worked = 20.5m, Absent = 0, Leave = 1, Half = 1, Late = 0, Deduction = 0m });
            m.Totals = new AttendanceSummaryRow { DaysDue = 44, Worked = 41.5m, Absent = 1, Leave = 1, Half = 1, Late = 2, Deduction = 2045.45m };
            return m;
        }

        public static LoanLedgerReport Ledger() => new LoanLedgerReport
        {
            CompanyId = 1,
            CompanyName = "SARL Atlas",
            FromYear = 2026, FromMonth = 1, ToYear = 2026, ToMonth = 12,
            Lines = new List<LoanLedgerLine>
            {
                new LoanLedgerLine { LoanId = 11, EmployeeName = "BENALI Karim", Type = LoanType.Loan, Status = LoanStatus.Active, Lent = 60000m, RecoveredInPeriod = 10000m, RecoveredTotal = 20000m, Remaining = 40000m, IsLate = true, MissedInstallments = 2 },
                new LoanLedgerLine { LoanId = 12, EmployeeName = "HADDAD Nadia", Type = LoanType.Advance, Status = LoanStatus.Settled, Lent = 15000m, RecoveredInPeriod = 15000m, RecoveredTotal = 15000m, Remaining = 0m },
            },
            TotalLent = 75000m, TotalRecoveredInPeriod = 25000m, TotalRecovered = 35000m, TotalRemaining = 40000m, LateCount = 1
        };

        public static LeaveBalanceReportModel LeaveBalances() => new LeaveBalanceReportModel
        {
            CompanyName = "SARL Atlas",
            Year = 2026,
            Rows = new List<LeaveBalance>
            {
                new LeaveBalance { EmployeeId = 1, EmployeeName = "BENALI Karim", Year = 2026, Entitlement = 30, Taken = 12, Pending = 3, Available = 15, OtherLeaveDays = 2, UnpaidDays = 0 },
                new LeaveBalance { EmployeeId = 2, EmployeeName = "HADDAD Nadia", Year = 2026, Entitlement = 30, Taken = 5.5m, Pending = 0, Available = 24.5m, OtherLeaveDays = 0, UnpaidDays = 1 },
            }
        };

        public static EmployeeDossier Dossier() => new EmployeeDossier
        {
            CompanyName = "SARL Atlas",
            FullName = "BENALI Karim",
            Poste = "Soudeur",
            Department = "Production",
            Matricule = "M-0042",
            HireDate = "01/03/2020",
            ContractType = "CDI",
            Status = "Actif",
            AttendancePeriod = "décembre 2026",
            Present = "20", Absent = "1", Late = "2", OnLeave = "0",
            LeaveEntitlement = "30", LeaveTaken = "12", LeaveRemaining = "18", LeavePending = "0",
            LatestScore = "78 / 100 (Bon)",
            Contracts = new List<string[]> { new[] { "CDI", "Soudeur", "45 000,00", "01/03/2020 → —", "Actif" } },
            Payslips = new List<string[]> { new[] { "novembre 2026", "41 230,50" } },
            Leave = new List<string[]>(),
            Loans = new List<string[]> { new[] { "60 000,00", "5 000,00", "40 000,00", "En cours" } },
            Assets = new List<string[]>(),
            Training = new List<string[]>(),
            Goals = new List<string[]> { new[] { "Évaluation 2026", "78 / 100", "Bon" } },
            Career = new List<string[]>()
        };

        public static PerformanceReportModel Performance() => new PerformanceReportModel
        {
            Title = "Rapport général",
            Subtitle = "2 employé(s) évalué(s) sur 3",
            CompanyName = "SARL Atlas",
            AverageText = "74,5 / 100",
            BestText = "Meilleur : BENALI Karim (82)",
            Columns = new[] { "#", "Employé", "Département", "Note", "Appréciation" },
            Rows = new List<string[]>
            {
                new[] { "1", "BENALI Karim", "Production", "82", "Très bien" },
                new[] { "2", "HADDAD Nadia", "Administration", "67", "Bien" },
            }
        };
    }
}
