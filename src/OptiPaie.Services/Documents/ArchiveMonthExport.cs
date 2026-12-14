using System.Collections.Generic;
using System.Linq;
using ClosedXML.Excel;

namespace OptiPaie.Services.Documents
{
    /// <summary>One payslip line of the Archive export (amounts exactly as saved on the payslip).</summary>
    public sealed class ArchiveExportRow
    {
        public string EmployeeName { get; set; }
        public string Nss { get; set; }
        public string Period { get; set; }
        public decimal Brut { get; set; }
        public decimal CnasEmployee { get; set; }
        public decimal Irg { get; set; }
        public decimal Net { get; set; }
    }

    /// <summary>
    /// 1.64.0 — the Archive's payslips exported to Excel: one line per payslip with real numbers (not text) and a
    /// total line, so the month can be checked or sent to the accountant. Read only: nothing is computed again.
    /// </summary>
    public static class ArchiveMonthExport
    {
        public static void ToXlsx(string companyName, string periodTitle, IReadOnlyList<ArchiveExportRow> rows, bool arabic, string path)
        {
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.Worksheets.Add(arabic ? "كشوف الرواتب" : "Bulletins");
                ws.RightToLeft = arabic;
                ws.Cell(1, 1).Value = companyName ?? string.Empty;
                ws.Cell(2, 1).Value = (arabic ? "كشوف الرواتب — " : "Bulletins de paie — ") + periodTitle;
                ws.Cell(1, 1).Style.Font.Bold = true;
                ws.Cell(2, 1).Style.Font.Bold = true;

                string[] heads = arabic
                    ? new[] { "الموظّف", "رقم الضمان الاجتماعي", "الشهر", "الأجر الإجمالي", "CNAS الأجير", "IRG", "الصافي" }
                    : new[] { "Employé", "N° SS", "Mois", "Brut", "CNAS salarié", "IRG", "Net" };
                for (int i = 0; i < heads.Length; i++) { ws.Cell(4, i + 1).Value = heads[i]; ws.Cell(4, i + 1).Style.Font.Bold = true; }

                int line = 5;
                foreach (ArchiveExportRow x in rows)
                {
                    ws.Cell(line, 1).Value = x.EmployeeName ?? string.Empty;
                    ws.Cell(line, 2).Value = x.Nss ?? string.Empty;
                    ws.Cell(line, 3).Value = x.Period ?? string.Empty;
                    ws.Cell(line, 4).Value = x.Brut;
                    ws.Cell(line, 5).Value = x.CnasEmployee;
                    ws.Cell(line, 6).Value = x.Irg;
                    ws.Cell(line, 7).Value = x.Net;
                    line++;
                }

                ws.Cell(line, 1).Value = arabic ? "المجموع" : "Total";
                ws.Cell(line, 3).Value = rows.Count + (arabic ? " كشف" : " bulletin(s)");
                // The total line is a formula over the lines above, so it stays right if a line is edited in Excel.
                for (int c = 4; c <= 7; c++)
                    ws.Cell(line, c).FormulaA1 = rows.Count == 0 ? "0"
                        : "SUM(" + ws.Cell(5, c).Address.ToStringRelative() + ":" + ws.Cell(line - 1, c).Address.ToStringRelative() + ")";
                ws.Row(line).Style.Font.Bold = true;

                ws.Range(5, 4, line, 7).Style.NumberFormat.Format = "#,##0.00";
                ws.Range(1, 1, line, 7).Style.Font.FontName = "Arial";
                ws.Columns().AdjustToContents();
                wb.SaveAs(path);
            }
        }
    }
}
