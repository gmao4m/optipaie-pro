using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Resources;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// 1.53.0 - prints the papers of the three sections that used to be islands: the attestation de
    /// formation, the evaluation sheet (both one PDF with a French page and an Arabic page) and the
    /// personnel register (in the program's language). Like every paper a person signs: the user picks
    /// where to save it, then is ASKED before it is opened - nothing is opened or saved on its own.
    /// </summary>
    public static class HrPrinters
    {
        private static readonly ResourceManager Res =
            new ResourceManager("OptiPaie.Localization.Resources.Strings", typeof(OptiPaie.Localization.LocalizationService).Assembly);

        /// <summary>A resource string in a GIVEN language, whatever the program's language.</summary>
        public static string In(string lang, string key)
        {
            try { return Res.GetString(key, CultureInfo.GetCultureInfo(lang)) ?? key; } catch { return key; }
        }

        public static void PrintTrainingAttestation(AppServices services, long employeeId, TrainingHistoryItem t)
        {
            Employee e = services.Employees.Get(employeeId);
            if (e == null || t == null) return;
            // The paper certifies the person FOLLOWED the training: never for someone only enrolled, or who failed.
            if (t.Result != OptiPaie.Core.Enums.TrainingResult.Completed)
            {
                Dialogs.Error(services.Localization.GetString("Training_AttestationNotDone"));
                return;
            }
            Company c = services.Companies.Get(e.CompanyId);
            string resultKey = "Enum_TrainingResult_" + t.Result;
            var model = new TrainingAttestationModel
            {
                CompanyName = c?.NameFr,
                CompanyNameAr = c?.NameAr,
                EmployeeName = (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                EmployeeNameAr = (e.LastNameAr + " " + e.FirstNameAr).Trim(),
                Poste = e.Poste,
                Title = t.Title,
                Provider = t.Provider,
                StartDate = t.StartDate,
                EndDate = t.EndDate,
                ResultFr = In("fr", resultKey),
                ResultAr = In("ar", resultKey),
                CertificateRef = t.CertificateRef,
                ExpiryDate = t.ExpiryDate,
                IssueDate = DateTime.Today
            };
            Save(services, "Attestation_formation_" + Safe(e.LastNameFr + "_" + e.FirstNameFr),
                path => Document.Create(new TrainingAttestationDocument(model).Compose).GeneratePdf(path),
                "TrainingAttestation", employeeId, "Attestation de formation imprimée : " + t.Title);
        }

        public static void PrintEvaluationSheet(AppServices services, long evaluationId)
        {
            EvaluationDetail d = services.Performance.GetEvaluationDetail(evaluationId);
            if (d == null || d.Evaluation == null) return;
            Employee e = services.Employees.Get(d.Evaluation.EmployeeId);
            Company c = e != null ? services.Companies.Get(e.CompanyId) : null;
            string bandKey = "Enum_Band_" + d.Band;
            var model = new EvaluationSheetModel
            {
                CompanyName = c?.NameFr,
                CompanyNameAr = c?.NameAr,
                EmployeeName = d.EmployeeName,
                EmployeeNameAr = e == null ? null : (e.LastNameAr + " " + e.FirstNameAr).Trim(),
                Department = d.Evaluation.Department ?? e?.Department,
                Poste = e?.Poste,
                PeriodName = d.PeriodName,
                EvaluatedDate = d.Evaluation.EvaluatedDate,
                Evaluator = d.Evaluation.Evaluator,
                TotalScore = d.Evaluation.TotalScore,
                BandFr = In("fr", bandKey),
                BandAr = In("ar", bandKey),
                Note = d.Evaluation.Note,
                Lines = d.Scores.OrderBy(s => s.SortOrder).Select(s => new EvaluationSheetLine
                {
                    Criterion = Localization.UiNames.Criterion(s.CriterionName),
                    WeightPercent = s.WeightPercent,
                    Score = s.NormalizedScore,
                    Note = s.Note
                }).ToList()
            };
            Save(services, "Fiche_evaluation_" + Safe(d.EmployeeName) + "_" + Safe(d.PeriodName),
                path => Document.Create(new EvaluationSheetDocument(model, services.Localization.IsRightToLeft).Compose).GeneratePdf(path),
                "Evaluation", evaluationId, "Fiche d'évaluation imprimée");
        }

        public static void PrintPersonnelRegister(AppServices services, long companyId)
        {
            Company c = services.Companies.Get(companyId);
            // The registre du personnel is read by the labour inspector: always French, whatever the
            // program's language (owner's rule, guide-book batch).
            bool ar = false;
            string company = c != null && string.IsNullOrWhiteSpace(c.NameFr) && !string.IsNullOrWhiteSpace(c.NameAr) ? c.NameAr : c?.NameFr;
            IReadOnlyList<PersonnelRegisterRow> rows = services.Reports.GetPersonnelRegister(companyId);
            Save(services, ar ? "Registre_du_personnel_AR" : "Registre_du_personnel",
                path => Document.Create(new PersonnelRegisterDocument(rows, company, ar).Compose).GeneratePdf(path),
                "PersonnelRegister", companyId, "Registre du personnel imprimé (" + rows.Count + " inscrits)");
        }

        private static void Save(AppServices services, string fileName, Action<string> write, string auditEntity, long auditId, string auditText)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Document PDF (*.pdf)|*.pdf", FileName = fileName + ".pdf" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                write(dialog.FileName);
                services.Audit?.Record(auditEntity, auditId, OptiPaie.Core.Auditing.AuditAction.Created, auditText);
                if (Dialogs.Confirm(services.Localization.GetString("Doc_SavedOpenNow") + "\n" + dialog.FileName))
                {
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
                    catch { Dialogs.Info(dialog.FileName); }
                }
            }
            catch (Exception ex)
            {
                services.Logger?.Error(fileName, ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }

        private static string Safe(string s) =>
            new string((s ?? "document").Trim().Select(ch => char.IsLetterOrDigit(ch) ? ch : '_').ToArray());
    }
}
