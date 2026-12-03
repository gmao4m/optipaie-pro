using System;
using System.Linq;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// The leaver's end-of-service paper (« Reliquat de congé (solde de tout compte) ») with the loans
    /// and advances still owed (0048). For an employee who has LEFT (exit date set), producing the paper
    /// closes the loans there: what is owed is taken from the end-of-service amount, up to it, and any
    /// rest is named as owed outside payroll. Recorded once - a reprint shows the same figures and
    /// writes nothing. One helper, so the Leave screen and the contract termination print the same paper.
    /// </summary>
    public static class ExitSettlementPrinter
    {
        /// <summary>The notice of the employee's exit (1.50.0): the one on the contract that ended last;
        /// null when not filled (the paper then has no notice line at all).</summary>
        public static int? NoticeOfExit(AppServices services, long employeeId)
        {
            ContractSummary last = services.Contracts.GetByEmployee(employeeId)
                .Where(c => c.Status == OptiPaie.Core.Enums.ContractStatus.Terminated)
                .OrderByDescending(c => c.EndDate ?? DateTime.MinValue)
                .FirstOrDefault();
            return last != null ? services.Contracts.Get(last.ContractId)?.NoticeDays : null;
        }

        public static void Print(AppServices services, long employeeId, string companyName)
        {
            Employee emp = services.Employees.Get(employeeId);
            DateTime exit = emp != null && emp.ExitDate.HasValue ? emp.ExitDate.Value : DateTime.Today;
            FinalSettlement s = services.Leave.ComputeFinalSettlement(employeeId, exit);
            string name = emp != null ? (emp.LastNameFr + "_" + emp.FirstNameFr).Replace(' ', '_') : "employe";

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Document PDF (*.pdf)|*.pdf",
                FileName = "Solde_de_tout_compte_" + name + ".pdf"
            };
            if (dialog.ShowDialog() != true) return;

            try
            {
                // Loans are closed only for an employee who has actually left.
                ExitLoanSettlement loans = emp != null && emp.ExitDate.HasValue
                    ? services.Loans.SettleForExit(employeeId, exit, s.Amount)
                    : null;
                bool arabic = services.Localization != null && services.Localization.IsRightToLeft;
                string company = companyName;
                if (arabic && emp != null)
                {
                    Company c = services.Companies.Get(emp.CompanyId);
                    if (c != null && !string.IsNullOrWhiteSpace(c.NameAr)) company = c.NameAr;
                }

                Document.Create(new LeaveSettlementDocument(s, company, loans, arabic, NoticeOfExit(services, employeeId)).Compose).GeneratePdf(dialog.FileName);
                // 1.52.0: remember that this leaver's paper exists - the month close and the main screen
                // stop asking for it.
                services.Audit?.Record(OptiPaie.Services.MonthCloseService.ExitPaperEntity, employeeId,
                    OptiPaie.Core.Auditing.AuditAction.Created, "Solde de tout compte établi · أُعدّت تصفية الحساب النهائية");
                // A paper a person signs: say where it is and ASK before opening it.
                if (Dialogs.Confirm("Solde de tout compte enregistré :\n" + dialog.FileName + "\n\nL'ouvrir maintenant ? · فتح الوثيقة الآن؟"))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
                    catch { Dialogs.Info(dialog.FileName); }
                }
            }
            catch (Exception ex)
            {
                services.Logger?.Error("Solde de tout compte", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }
    }
}
