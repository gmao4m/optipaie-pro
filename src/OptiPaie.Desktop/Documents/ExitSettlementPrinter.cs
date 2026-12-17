using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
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

        /// <summary>
        /// 1.53.0 - the items the leaver has not returned, each with its value and a tick « déduire sa
        /// valeur » that is OFF by default: deducting is the user's choice, item by item, never automatic.
        /// Returns an empty list when he holds nothing, null when the user cancels.
        /// </summary>
        public static IReadOnlyList<ExitEquipmentLine> AskEquipment(AppServices services, long employeeId)
        {
            IReadOnlyList<AssetAssignmentSummary> held = services.Assets.GetHeldByEmployee(employeeId);
            var lines = (held ?? new List<AssetAssignmentSummary>())
                .Select(a => new ExitEquipmentLine { Name = a.AssetName, Since = a.AssignedDate, Value = a.PurchaseValue, Deduct = false })
                .ToList();
            if (lines.Count == 0) return lines;

            var fr = CultureInfo.GetCultureInfo("fr-FR");
            Func<string, string> L = k => services.Localization.GetString(k);
            var win = new Window
            {
                Title = L("Exit_Equipment_Title"),
                Width = 540,
                SizeToContent = SizeToContent.Height,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = Application.Current?.MainWindow
            };
            win.SetResourceReference(Control.BackgroundProperty, "Canvas");
            var panel = new StackPanel { Margin = new Thickness(22) };
            var title = new TextBlock { Text = L("Exit_Equipment_Title"), FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
            var hint = new TextBlock { Text = L("Exit_Equipment_Hint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextMuted");
            panel.Children.Add(title);
            panel.Children.Add(hint);
            foreach (ExitEquipmentLine line in lines)
            {
                ExitEquipmentLine item = line;
                var cb = new CheckBox
                {
                    IsChecked = false,
                    Margin = new Thickness(0, 4, 0, 4),
                    Content = string.Format(fr, L("Exit_Equipment_Item"), item.Name, item.Since.ToString("dd/MM/yyyy", fr), item.Value.ToString("N2", fr))
                };
                cb.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
                cb.Checked += (s, e) => item.Deduct = true;
                cb.Unchecked += (s, e) => item.Deduct = false;
                panel.Children.Add(cb);
            }
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var cancel = new Button { Content = L("Common_Cancel"), IsCancel = true, MinWidth = 100, Height = 36, Margin = new Thickness(0, 0, 8, 0) };
            var ok = new Button { Content = L("Exit_Equipment_Continue"), IsDefault = true, MinWidth = 140, Height = 36 };
            try { cancel.Style = (Style)Application.Current.FindResource("SecondaryButton"); ok.Style = (Style)Application.Current.FindResource("PrimaryButton"); } catch { /* cosmetic */ }
            ok.Click += (s, e) => win.DialogResult = true;
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            panel.Children.Add(buttons);
            win.Content = panel;
            App.ApplyFlowDirection(win);
            return win.ShowDialog() == true ? lines : null;
        }

        public static void Print(AppServices services, long employeeId, string companyName)
        {
            // 1.63.0: an employee « sans contrat » at his exit: the paper is the simple pay sheet, or none at all
            // when the setting « Solde de tout compte » (Paramètres → Employés sans contrat) is off.
            Employee who = services.Employees.Get(employeeId);
            bool withoutContract = who != null && OptiPaie.Services.WithoutContractRules.IsWithoutContractNow(services.Employees.GetContractKinds(employeeId), who);
            if (withoutContract && !(services.WithoutContractRules ?? OptiPaie.Services.WithoutContractRules.Defaults).ExitSettlementAllowed)
            {
                Dialogs.Info("Cet employé est sans contrat : pas de solde de tout compte (Paramètres → Employés sans contrat).\n" +
                             "هذا الموظف بدون عقد: لا تصفية حساب نهائية (الإعدادات ← الموظفون بدون عقد).");
                return;
            }

            // 1.53.0: unreturned items first - listed, and deducted only where the user ticks.
            IReadOnlyList<ExitEquipmentLine> equipment = AskEquipment(services, employeeId);
            if (equipment == null) return;

            Employee emp = services.Employees.Get(employeeId);
            DateTime exit = emp != null && emp.ExitDate.HasValue ? emp.ExitDate.Value : DateTime.Today;
            FinalSettlement s = services.Leave.ComputeFinalSettlement(employeeId, exit);
            string name = emp != null ? (emp.LastNameFr + "_" + emp.FirstNameFr).Replace(' ', '_') : "employe";

            var dialog = new Microsoft.Win32.SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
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
                // The end-of-service paper LEAVES the company (the employee signs it, an inspector may read it):
                // like the payslip it is always French, whatever language the program runs in.
                bool arabic = false;
                string company = companyName;
                if (emp != null)
                {
                    Company c = services.Companies.Get(emp.CompanyId);
                    if (c != null && !string.IsNullOrWhiteSpace(c.NameFr)) company = c.NameFr;
                }

                if (withoutContract)
                {
                    Company co = emp != null ? services.Companies.Get(emp.CompanyId) : null;
                    string address = co == null ? null : (arabic && !string.IsNullOrWhiteSpace(co.AddressAr) ? co.AddressAr : co.AddressFr);
                    PaySheetModel sheet = PaySheetModel.ExitSettlement(s, emp, company, address, loans, equipment, arabic);
                    Document.Create(new PaySheetDocument(sheet).Compose).GeneratePdf(dialog.FileName);
                }
                else
                {
                    var paper = new LeaveSettlementDocument(s, company, loans, arabic, NoticeOfExit(services, employeeId)) { Equipment = equipment };
                    Document.Create(paper.Compose).GeneratePdf(dialog.FileName);
                }
                List<ExitEquipmentLine> ticked = equipment.Where(x => x.Deduct).ToList();
                if (ticked.Count > 0)
                {
                    LeaveSettlementDocument.EquipmentSplit(s.Amount, loans != null ? loans.Withheld : 0m, equipment,
                        out decimal tickedValue, out decimal taken, out decimal stillOwed);
                    services.Audit?.Record("ExitEquipment", employeeId, OptiPaie.Core.Auditing.AuditAction.Updated,
                        "Matériel non rendu retenu sur le solde (choix de l'utilisateur) : " + string.Join(", ", ticked.Select(x => x.Name))
                        + " · valeur " + tickedValue.ToString("0.00", CultureInfo.InvariantCulture) + " DA, retenu " + taken.ToString("0.00", CultureInfo.InvariantCulture)
                        + " DA, reste dû " + stillOwed.ToString("0.00", CultureInfo.InvariantCulture) + " DA");
                }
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
