using System.Collections.Generic;
using System.Linq;
using ClosedXML.Excel;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Services.Documents
{
    /// <summary>1.50.0 — « Avances et prêts » exported to an Excel workbook: the three figures, then
    /// the table with real numbers (not text), so the totals can be checked in Excel.</summary>
    public static class LoanMonthReportExport
    {
        public static void ToXlsx(LoanMonthReport r, IReadOnlyList<LoanMonthReportRow> rows, bool arabic, string path)
        {
            rows = rows ?? r.Rows;
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "التسبيقات والقروض" : "Avances et prêts");
                ws.RightToLeft = arabic;
                string period = LoanMonthReportDocument.MonthName(r.Month, arabic) + " " + r.Year;
                ws.Cell(1, 1).Value = (arabic ? (r.CompanyNameAr ?? r.CompanyName) : r.CompanyName) ?? string.Empty;
                ws.Cell(2, 1).Value = (arabic ? "التسبيقات والقروض — " : "Avances et prêts — ") + period;
                ws.Cell(1, 1).Style.Font.Bold = true;
                ws.Cell(2, 1).Style.Font.Bold = true;

                ws.Cell(4, 1).Value = arabic ? "تسبيقات وقروض يبدأ اقتطاعها هذا الشهر" : "Avances et prêts dont la première retenue est ce mois-ci";
                ws.Cell(4, 2).Value = r.GrantedThisMonth;
                ws.Cell(5, 1).Value = arabic ? "مجموع المسدَّد هذا الشهر" : "Total remboursé ce mois";
                ws.Cell(5, 2).Value = r.RepaidThisMonth;
                ws.Cell(6, 1).Value = arabic ? "مجموع الباقي" : "Total encore dû";
                ws.Cell(6, 2).Value = r.OwedToday;

                string[] heads = arabic
                    ? new[] { "الموظّف", "الممنوح", "المسدَّد", "الباقي", "شهر القسط القادم", "القسط القادم" }
                    : new[] { "Employé", "Accordé", "Remboursé", "Reste dû", "Prochaine échéance (mois)", "Prochaine échéance (montant)" };
                for (int i = 0; i < heads.Length; i++) { ws.Cell(8, i + 1).Value = heads[i]; ws.Cell(8, i + 1).Style.Font.Bold = true; }

                int line = 9;
                foreach (LoanMonthReportRow x in rows)
                {
                    ws.Cell(line, 1).Value = x.EmployeeName ?? string.Empty;
                    ws.Cell(line, 2).Value = x.Granted;
                    ws.Cell(line, 3).Value = x.Repaid;
                    ws.Cell(line, 4).Value = x.Owed;
                    ws.Cell(line, 5).Value = x.NextYear.HasValue ? x.NextMonth.Value.ToString("00") + "/" + x.NextYear.Value : string.Empty;
                    if (x.NextYear.HasValue) ws.Cell(line, 6).Value = x.NextAmount;
                    line++;
                }

                ws.Cell(line, 1).Value = arabic ? "المجموع" : "Total";
                ws.Cell(line, 2).Value = rows.Sum(x => x.Granted);
                ws.Cell(line, 3).Value = rows.Sum(x => x.Repaid);
                ws.Cell(line, 4).Value = rows.Sum(x => x.Owed);
                ws.Row(line).Style.Font.Bold = true;

                ws.Range(4, 2, line, 6).Style.NumberFormat.Format = "# ##0.00";
                ws.Columns().AdjustToContents();
                wb.SaveAs(path);
            }
        }
    }
}
