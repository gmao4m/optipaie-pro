using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Security;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>Builds the Fiche de Paie model and produces preview / PDF / print output.</summary>
    public sealed class FicheService
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>
        /// The single chokepoint for every payslip PDF (archive reprint, payroll screen, employee
        /// profile, batch). The authorization context is set by the hosting view model so that
        /// VIEWING the fiche is gated as the payroll screen is, and PRINTING / EXPORTING it is gated
        /// exactly as strictly as viewing payslip data — HR may view payroll but never export it, and
        /// read-only sees no payslip at all. Null / gate off ⇒ unrestricted (legacy behaviour).
        /// </summary>
        public IAccessContext Access { get; set; }

        private void RequireView()
        {
            if (Access != null && Access.IsEnforced && !AccessPolicy.CanOpen(Access.CurrentRole, "payroll"))
            {
                throw new AccessDeniedException(Permission.RunPayroll);
            }
        }

        private void RequireExport()
        {
            if (Access != null && Access.IsEnforced && !AccessPolicy.CanExportPayroll(Access.CurrentRole))
            {
                throw new AccessDeniedException(Permission.RunPayroll);
            }
        }

        public FichePaieModel FromResult(Company company, Employee employee, int year, int month, PayrollResult result, bool isArabic, decimal workedDays, decimal cnasEmployeeRate, decimal workableDays = 0m,
            IEnumerable<PayslipLeaveDay> leave = null)
        {
            PayrollTotals t = result.Totals;
            // The bulletin de paie is an official paper: always French, whatever the program's language.
            // Only the simple pay sheet of an employee « sans contrat » (it stays in the office) follows it.
            isArabic = PrintsInUserLanguage(result.WithoutContract, isArabic);
            var model = new FichePaieModel
            {
                Company = company,
                Employee = employee,
                Year = year,
                Month = month,
                IsArabic = isArabic,
                SalaireBrut = t.SalaireBrut,
                BaseCotisable = t.BaseCotisable,
                CnasEmployee = t.CnasEmployee,
                CnasEmployeeRate = cnasEmployeeRate,
                BaseImposable = t.BaseImposable,
                IrgBrut = t.IrgBrut,
                Abattement = t.Abattement,
                Irg = t.Irg,
                Lissage = LissageFromTrace(result),
                LegalDeductionsApplied = result.LegalDeductionsApplied,
                WithoutContract = result.WithoutContract,
                NetSalaire = t.NetSalaire,
                WorkedDays = workedDays,
                WorkableDays = workableDays > 0m ? workableDays : (decimal?)null
            };

            foreach (PayrollLineResult line in result.Lines)
            {
                bool gain = line.ElementType == ElementType.Gain;
                bool isBase = line.ElementId == null && line.DisplayOrder == 0 && gain;
                bool isAbsence = AbsenceLine.Is(line.ElementId, line.LabelFr, line.ElementType);
                model.Lines.Add(new FicheLineModel
                {
                    Code = PayslipCodes.For(line.ElementId, line.LabelFr, gain, isBase),
                    Label = LineLabel(line.LabelFr, line.LabelAr, isArabic),
                    BaseText = isAbsence ? AbsenceDaysText(line.Quantity, isArabic) : BaseText(line.Base, line.Quantity, line.Amount),
                    TauxText = TauxText(line.Rate, line.UnitPrice),
                    Gain = gain ? line.Amount : (decimal?)null,
                    Retenue = gain ? (decimal?)null : line.Amount,
                    IsCnas = line.IsCnasApplicable,
                    IsBase = isBase,
                    IsAbsence = isAbsence
                });
            }

            if (leave != null) model.LeaveLines.AddRange(LeaveLines(leave, isArabic));
            return model;
        }

        /// <summary>The « Congés et absences du mois » lines, in the payslip's language.</summary>
        /// <summary>
        /// Each « Retenue sur avance » / « Remboursement prêt » line of the payslip gets ITS loan's
        /// instalment number and balance after it (0048) — the lines are written oldest loan first and
        /// so are the ledger rows, so the n-th line of a kind is the n-th loan of that kind. Display
        /// only: the stored label and every figure stay as they are.
        /// </summary>
        private static void AnnotateRecoveryLines(FichePaieModel model, Payslip payslip, bool isArabic)
        {
            var queues = new Dictionary<bool, Queue<OptiPaie.Core.Dtos.PayslipLoanLine>>
            {
                [true] = new Queue<OptiPaie.Core.Dtos.PayslipLoanLine>(payslip.LoanLines.Where(l => l.Withheld > 0m && l.Type == OptiPaie.Core.Enums.LoanType.Advance)),
                [false] = new Queue<OptiPaie.Core.Dtos.PayslipLoanLine>(payslip.LoanLines.Where(l => l.Withheld > 0m && l.Type != OptiPaie.Core.Enums.LoanType.Advance))
            };
            int i = 0;
            foreach (PayrollDetail line in payslip.Details)
            {
                FicheLineModel shown = model.Lines[i++];
                if (line.ElementType != ElementType.Deduction || !OptiPaie.Core.Payroll.LoanLines.IsRecovery(line.LabelFr)) continue;
                Queue<OptiPaie.Core.Dtos.PayslipLoanLine> q = queues[OptiPaie.Core.Payroll.LoanLines.IsAdvance(line.LabelFr)];
                if (q.Count == 0) continue;
                OptiPaie.Core.Dtos.PayslipLoanLine l = q.Dequeue();
                if (!l.InstallmentNo.HasValue) continue;
                string no = l.InstallmentNo.Value + (l.InstallmentCount.HasValue ? "/" + l.InstallmentCount.Value : string.Empty);
                string rest = l.BalanceAfter.HasValue ? l.BalanceAfter.Value.ToString("N2", Fr) : null;
                // Arabic: numbers only - the PDF library has no bidi, an Arabic word inside the
                // parentheses would print out of order; the box below names each column.
                shown.Label += isArabic
                    ? " " + no + (rest != null ? " - " + rest : string.Empty)
                    : " (" + no + (rest != null ? " · reste " + rest : string.Empty) + ")";
            }
        }

        /// <summary>The payslip's « Prêts et avances » rows (0048), from the ledger lines of that payslip.</summary>
        public static IEnumerable<FicheLoanLine> LoanLines(IEnumerable<OptiPaie.Core.Dtos.PayslipLoanLine> rows, bool isArabic)
        {
            foreach (OptiPaie.Core.Dtos.PayslipLoanLine l in rows)
            {
                bool advance = l.Type == OptiPaie.Core.Enums.LoanType.Advance;
                yield return new FicheLoanLine
                {
                    Label = isArabic ? (advance ? "تسبيق على الأجر" : "قرض") : (advance ? "Avance sur salaire" : "Prêt"),
                    // 1.50.0: a month the employer postponed says so in the instalment column.
                    InstallmentText = l.Deferred
                        ? (isArabic ? "مؤجَّل" : "reportée")
                        : l.InstallmentNo.HasValue
                            ? l.InstallmentNo.Value + (l.InstallmentCount.HasValue ? " / " + l.InstallmentCount.Value : string.Empty)
                            : string.Empty,
                    Withheld = l.Withheld,
                    Postponed = l.Postponed,
                    Remaining = l.BalanceAfter
                };
            }
        }

        public static IEnumerable<FicheLeaveLine> LeaveLines(IEnumerable<PayslipLeaveDay> rows, bool isArabic)
        {
            foreach (PayslipLeaveDay d in rows)
            {
                string label = isArabic && !string.IsNullOrWhiteSpace(d.LabelAr) ? d.LabelAr : d.LabelFr;
                string payer;
                if (d.Kind == PayslipLeaveDay.KindRecoveryEarned)
                    payer = isArabic ? "راحة تعويضية بدل الأجر" : "Repos compensateur (non payé)";
                else if (d.Category == (int)PaymentCategory.Unpaid)
                    payer = isArabic ? "غير مدفوعة" : "Non payé";
                else if (d.Category == (int)PaymentCategory.SocialSecurity)
                    payer = (d.WithheldAmount ?? 0m) > 0m
                        ? (isArabic ? "على عاتق الضمان الاجتماعي" : "À la charge de la CNAS")
                        : (isArabic ? "أجر محفوظ من صاحب العمل" : "Salaire maintenu par l'employeur");
                else
                    payer = isArabic ? "مدفوعة من صاحب العمل" : "Payé par l'employeur";

                yield return new FicheLeaveLine
                {
                    Label = label,
                    DaysText = d.Days.ToString("0.##", Fr),
                    PayerText = payer,
                    Withheld = (d.WithheldAmount ?? 0m) > 0m ? d.WithheldAmount : null
                };
            }
        }

        public FichePaieModel FromPayslip(Company company, Employee employee, Payslip payslip, bool isArabic, int year, int month, string revisionMark = null)
        {
            // The bulletin de paie is an official paper: always French, whatever the program's language.
            isArabic = PrintsInUserLanguage(payslip.WithoutContract, isArabic);
            var model = new FichePaieModel
            {
                Company = company,
                Employee = employee,
                Year = year,
                Month = month,
                CoversFrom = payslip.CoversFrom,
                CoversTo = payslip.CoversTo,
                IsArabic = isArabic,
                SalaireBrut = payslip.SalaireBrut,
                BaseCotisable = payslip.BaseCotisable,
                CnasEmployee = payslip.CnasEmployee,
                CnasEmployeeRate = payslip.CnasEmployeeRateUsed,
                BaseImposable = payslip.BaseImposable,
                IrgBrut = payslip.IrgBrut,
                Abattement = payslip.Abattement,
                Irg = payslip.Irg,
                NetSalaire = payslip.NetSalaire,
                WorkedDays = payslip.WorkedDays,
                // Null on payslips saved before 1.46: they print exactly as before (no days row).
                WorkableDays = payslip.WorkableDays,
                // A reprint ALWAYS uses the flag frozen on THIS payslip, never the current setting.
                LegalDeductionsApplied = payslip.LegalDeductionsApplied,
                // 1.63.0: « sans contrat » as frozen on THIS payslip - it reprints as the simple pay sheet.
                WithoutContract = payslip.WithoutContract,
                // A corrected version (it supersedes an earlier payslip) prints the rectificatif badge.
                // The mark is the program's own text, in the paper's language (never the screen's bilingual string).
                RevisionMark = payslip.SupersedesPayslipId.HasValue && revisionMark != null
                    ? (isArabic ? RectificatifAr : RectificatifFr) : null
            };

            foreach (PayrollDetail line in payslip.Details)
            {
                bool gain = line.ElementType == ElementType.Gain;
                bool isBase = line.ElementId == null && line.DisplayOrder == 0 && gain;
                bool isAbsence = AbsenceLine.Is(line.ElementId, line.LabelFr, line.ElementType);
                model.Lines.Add(new FicheLineModel
                {
                    Code = PayslipCodes.For(line.ElementId, line.LabelFr, gain, isBase),
                    Label = LineLabel(line.LabelFr, line.LabelAr, isArabic),
                    BaseText = isAbsence ? AbsenceDaysText(line.Quantity, isArabic) : BaseText(line.Base, line.Quantity, line.Amount),
                    TauxText = TauxText(line.Rate, line.UnitPrice),
                    Gain = gain ? line.Amount : (decimal?)null,
                    Retenue = gain ? (decimal?)null : line.Amount,
                    IsCnas = line.IsCnasApplicable,
                    IsBase = isBase,
                    IsAbsence = isAbsence
                });
            }

            if (payslip.LeaveDays != null) model.LeaveLines.AddRange(LeaveLines(payslip.LeaveDays, isArabic));
            if (payslip.LoanLines != null)
            {
                model.LoanLines.AddRange(LoanLines(payslip.LoanLines, isArabic));
                AnnotateRecoveryLines(model, payslip, isArabic);
            }

            return model;
        }

        /// <summary>The corrected-version badge (a bulletin replacing an earlier one).</summary>
        public const string RectificatifFr = "BULLETIN DE PAIE RECTIFICATIF — remplace une version antérieure";
        public const string RectificatifAr = "كشف راتب مُصحَّح — يحلّ محلّ نسخة سابقة";

        /// <summary>
        /// THE RULE for this paper: a payslip LEAVES the company (employee, bank, CNAS, inspector), so the
        /// bulletin de paie is always French. The simple pay sheet « sans contrat » stays in the office and
        /// follows the language the user chose.
        /// </summary>
        public static bool PrintsInUserLanguage(bool withoutContract, bool isArabic) => withoutContract && isArabic;

        public void Preview(FichePaieModel model)
        {
            RequireView(); // viewing a payslip is gated as the payroll screen is (not read-only)
            string path = WriteTemp(model);
            Open(path, null);
        }

        public void Print(FichePaieModel model)
        {
            RequireExport(); // printing a payslip is gated exactly as strictly as viewing it
            string path = WriteTemp(model);
            Open(path, "print");
        }

        public void ExportPdf(FichePaieModel model, string path)
        {
            RequireExport(); // exporting a payslip PDF is gated exactly as strictly as viewing it
            Render(model, path);
        }

        private static string WriteTemp(FichePaieModel model)
        {
            string path = Path.Combine(Path.GetTempPath(), "fiche_paie_" + Guid.NewGuid().ToString("N") + ".pdf");
            Render(model, path);
            return path;
        }

        private static void Render(FichePaieModel model, string path)
        {
            try
            {
                Document.Create(container => PayslipRender.ComposeOne(model, container)).GeneratePdf(path);
            }
            catch (Exception ex)
            {
                // Never let a layout/render failure reach the accountant raw: name the employee, keep the
                // original as the inner exception (logged in full by Dialogs.ErrorWithLog).
                throw PayslipRender.Wrap(model, ex);
            }
        }

        private static void Open(string path, string verb)
        {
            var info = new ProcessStartInfo(path) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(verb))
            {
                info.Verb = verb;
            }

            Process.Start(info);
        }

        private static decimal LissageFromTrace(PayrollResult result)
        {
            foreach (PayrollCalculationStep step in result.Trace)
            {
                if (step.Key == "LISSAGE")
                {
                    return step.Amount;
                }
            }

            return 0m;
        }

        /// <summary>Resolves a payslip line label for the chosen language. Prefers a genuine Arabic
        /// label; otherwise translates the SYSTEM-generated labels (loan recovery…) so an Arabic
        /// payslip is not left with a lone French line. User-named rubrics keep their own text.</summary>
        private static string LineLabel(string labelFr, string labelAr, bool isArabic)
        {
            // A rubric the user named only in Arabic keeps that name (it is his text, not the program's).
            if (!isArabic) return string.IsNullOrWhiteSpace(labelFr) && !string.IsNullOrWhiteSpace(labelAr) ? labelAr : labelFr;
            string fr = (labelFr ?? string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(labelAr) && labelAr.Trim() != fr) return labelAr;
            switch (fr)
            {
                case "Remboursement prêt": return "استرجاع قرض";
                case "Retenue sur avance": return "استرجاع تسبيق على الأجر";
                case "Salaire de base": return "الأجر القاعدي";
                default: return labelFr;
            }
        }

        /// <summary>
        /// The days of the absence line, with the word written out: « 1 jour », « 0,5 jour », « 2 jours ».
        /// (Up to 1.64.3 the Arabic unit sat in the figures' font, which has no Arabic letters, and printed
        /// as three empty boxes.) The Arabic word is only for the simple pay sheet, which uses an Arabic font.
        /// </summary>
        public static string AbsenceDaysText(decimal? days, bool isArabic)
        {
            if (!days.HasValue) return string.Empty;
            string n = days.Value.ToString("0.##", Fr);
            if (isArabic) return n + " " + (days.Value >= 3m && days.Value <= 10m ? "أيام" : "يوم");
            return n + (days.Value >= 2m ? " jours" : " jour");
        }

        private static string BaseText(decimal? @base, decimal? quantity, decimal amount)
        {
            if (@base.HasValue) return @base.Value.ToString("N2", Fr);
            if (quantity.HasValue) return quantity.Value.ToString("#,##0.##", Fr);
            return amount.ToString("N2", Fr);
        }

        private static string TauxText(decimal? rate, decimal? unitPrice)
        {
            if (rate.HasValue) return (rate.Value * 100m).ToString("0.##", Fr) + " %";
            // A whole multiplier typed on the worksheet (« 13 », « 3 ») prints as typed; a rate per hour keeps its centimes.
            if (unitPrice.HasValue) return unitPrice.Value == decimal.Truncate(unitPrice.Value) && unitPrice.Value < 100m
                ? unitPrice.Value.ToString("0", Fr) : unitPrice.Value.ToString("N2", Fr);
            return string.Empty;
        }
    }
}
