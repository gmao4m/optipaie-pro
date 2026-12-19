using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Dtos;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Services.Documents
{
    // 1.53.0 - the papers of the three « island » sections, printed by the engine that prints Arabic
    // correctly (QuestPDF + the embedded IBM Plex Sans Arabic). The same rule as every Arabic paper:
    // never a multi-word Arabic run and Latin in ONE text element; each value is its own element.
    // The attestation and the evaluation sheet are ONE PDF with a French page and an Arabic page.

    /// <summary>What the attestation de formation says - only what the user typed, nothing invented.</summary>
    public sealed class TrainingAttestationModel
    {
        public string CompanyName { get; set; }
        public string CompanyNameAr { get; set; }
        public string EmployeeName { get; set; }
        public string EmployeeNameAr { get; set; }
        public string Poste { get; set; }
        public string Title { get; set; }
        public string Provider { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string ResultFr { get; set; }
        public string ResultAr { get; set; }
        public string CertificateRef { get; set; }
        public DateTime? ExpiryDate { get; set; }
        public DateTime IssueDate { get; set; }
    }

    /// <summary>Attestation de formation - A4. The employee takes it outside the company, so it is always in French
    /// (owner's rule of 2026-12-19, like the work certificate).</summary>
    public sealed class TrainingAttestationDocument
    {
        private readonly TrainingAttestationModel _m;
        public TrainingAttestationDocument(TrainingAttestationModel model) { _m = model; }

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            Page(container, false);
        }

        private void Page(IDocumentContainer container, bool ar)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(40);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(11.5f));

                page.Header().Column(col =>
                {
                    string company = ar && !string.IsNullOrWhiteSpace(_m.CompanyNameAr) ? _m.CompanyNameAr : _m.CompanyName;
                    var c = ar ? col.Item().AlignRight().Text(LeaveDoc.Value(company)) : col.Item().Text(company ?? string.Empty);
                    c.FontSize(14).SemiBold();
                    col.Item().PaddingTop(18).AlignCenter().Text(ar ? "شهادة تكوين" : "Attestation de formation").FontSize(18).Bold();
                });

                page.Content().PaddingTop(28).Column(col =>
                {
                    col.Spacing(10);
                    if (ar)
                        col.Item().AlignRight().Text("نشهد بأنّ الموظّف المذكور أدناه قد تابع التكوين التالي").FontSize(12);
                    else
                        col.Item().Text("Nous attestons que l'employé désigné ci-dessous a suivi la formation suivante.").FontSize(12);
                    col.Item().PaddingTop(6);

                    string name = ar && !string.IsNullOrWhiteSpace(_m.EmployeeNameAr) ? _m.EmployeeNameAr : _m.EmployeeName;
                    Line(col, ar, "Employé", "الموظّف", name);
                    if (!string.IsNullOrWhiteSpace(_m.Poste)) Line(col, ar, "Poste", "المنصب", _m.Poste);
                    Line(col, ar, "Formation", "التكوين", _m.Title);
                    if (!string.IsNullOrWhiteSpace(_m.Provider)) Line(col, ar, "Organisme / formateur", "الهيئة المكوِّنة", _m.Provider);
                    Line(col, ar, "Du", "من", D(_m.StartDate));
                    if (_m.EndDate.HasValue) Line(col, ar, "Au", "إلى", D(_m.EndDate.Value));
                    Line(col, ar, "Résultat", "النتيجة", ar ? _m.ResultAr : _m.ResultFr);
                    if (!string.IsNullOrWhiteSpace(_m.CertificateRef)) Line(col, ar, "Référence du certificat", "مرجع الشهادة", _m.CertificateRef);
                    // Printed ONLY when the user typed one - no validity period is ever assumed.
                    if (_m.ExpiryDate.HasValue) Line(col, ar, "Valable jusqu'au", "صالحة إلى غاية", D(_m.ExpiryDate.Value));

                    col.Item().PaddingTop(30);
                    if (ar)
                    {
                        col.Item().AlignRight().Text("سُلّمت هذه الشهادة للمعني بطلب منه لاستعمالها فيما يسمح به القانون").FontSize(10.5f);
                        col.Item().Row(r => { r.RelativeItem().AlignRight().Text(D(_m.IssueDate)); r.AutoItem().PaddingLeft(6).AlignRight().Text("حُرّر في :"); });
                    }
                    else
                    {
                        col.Item().Text("Attestation délivrée à l'intéressé pour servir et valoir ce que de droit.").FontSize(10.5f);
                        col.Item().AlignRight().Text("Fait le " + D(_m.IssueDate));
                    }
                    col.Item().PaddingTop(40).AlignRight().Text(ar ? "التوقيع والختم" : "Signature et cachet").SemiBold();
                });

                page.Footer().AlignCenter().Text("OptiPaie PRO").FontSize(9);
            });
        }

        private static void Line(ColumnDescriptor col, bool ar, string fr, string arLabel, string value)
        {
            if (ar) LeaveDoc.LineAr(col, arLabel, value ?? string.Empty);
            else LeaveDoc.LineFr(col, fr, value ?? string.Empty);
        }

        private static string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    }

    /// <summary>One criterion line of the evaluation sheet.</summary>
    public sealed class EvaluationSheetLine
    {
        public string Criterion { get; set; }
        public decimal WeightPercent { get; set; }
        public decimal Score { get; set; }
        public string Note { get; set; }
    }

    /// <summary>What the evaluation sheet shows - the stored evaluation, nothing recomputed.</summary>
    public sealed class EvaluationSheetModel
    {
        public string CompanyName { get; set; }
        public string CompanyNameAr { get; set; }
        public string EmployeeName { get; set; }
        public string EmployeeNameAr { get; set; }
        public string Department { get; set; }
        public string Poste { get; set; }
        public string PeriodName { get; set; }
        public DateTime? EvaluatedDate { get; set; }
        public string Evaluator { get; set; }
        public decimal TotalScore { get; set; }
        public string BandFr { get; set; }
        public string BandAr { get; set; }
        public string Note { get; set; }
        public IReadOnlyList<EvaluationSheetLine> Lines { get; set; } = new List<EvaluationSheetLine>();
    }

    /// <summary>Fiche d'évaluation / بطاقة التقييم - A4, signed by both. It stays in the company, so it is printed in the
    /// program's language, one language only (owner's rule of 2026-12-19).</summary>
    public sealed class EvaluationSheetDocument
    {
        private readonly EvaluationSheetModel _m;
        private readonly bool _ar;
        public EvaluationSheetDocument(EvaluationSheetModel model, bool arabic = false) { _m = model; _ar = arabic; }

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            Page(container, _ar);
        }

        private void Page(IDocumentContainer container, bool ar)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(36);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(10.5f));

                page.Header().Column(col =>
                {
                    string company = ar && !string.IsNullOrWhiteSpace(_m.CompanyNameAr) ? _m.CompanyNameAr : _m.CompanyName;
                    var c = ar ? col.Item().AlignRight().Text(LeaveDoc.Value(company)) : col.Item().Text(company ?? string.Empty);
                    c.FontSize(13).SemiBold();
                    col.Item().PaddingTop(10).AlignCenter().Text(ar ? "بطاقة التقييم" : "Fiche d'évaluation").FontSize(16).Bold();
                });

                page.Content().PaddingTop(16).Column(col =>
                {
                    col.Spacing(7);
                    string name = ar && !string.IsNullOrWhiteSpace(_m.EmployeeNameAr) ? _m.EmployeeNameAr : _m.EmployeeName;
                    Line(col, ar, "Employé", "الموظّف", name);
                    if (!string.IsNullOrWhiteSpace(_m.Poste)) Line(col, ar, "Poste", "المنصب", _m.Poste);
                    if (!string.IsNullOrWhiteSpace(_m.Department)) Line(col, ar, "Département", "القسم", _m.Department);
                    Line(col, ar, "Période", "الفترة", _m.PeriodName);
                    Line(col, ar, "Date", "التاريخ", _m.EvaluatedDate.HasValue ? _m.EvaluatedDate.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : "—");
                    Line(col, ar, "Évaluateur", "المقيِّم", string.IsNullOrWhiteSpace(_m.Evaluator) ? "—" : _m.Evaluator);

                    col.Item().PaddingTop(8).Table(t =>
                    {
                        t.ColumnsDefinition(cd =>
                        {
                            if (ar) { cd.ConstantColumn(70); cd.ConstantColumn(60); cd.RelativeColumn(); }
                            else { cd.RelativeColumn(); cd.ConstantColumn(60); cd.ConstantColumn(70); }
                        });
                        string[] head = ar ? new[] { "النقطة", "الوزن", "المعيار" } : new[] { "Critère", "Poids", "Note / 100" };
                        for (int i = 0; i < head.Length; i++)
                        {
                            IContainer cell = t.Cell().Background(Colors.Grey.Lighten3).Padding(4);
                            if (ar && i == head.Length - 1) cell = cell.AlignRight(); // above its right-aligned column
                            cell.Text(ar ? LeaveDoc.Value(head[i]) : head[i]).SemiBold();
                        }
                        foreach (EvaluationSheetLine l in _m.Lines)
                        {
                            string w = l.WeightPercent.ToString("0.#", CultureInfo.InvariantCulture) + " %";
                            string s = l.Score.ToString("0.#", CultureInfo.InvariantCulture);
                            if (ar)
                            {
                                t.Cell().BorderBottom(0.5f).Padding(4).Text(s);
                                t.Cell().BorderBottom(0.5f).Padding(4).Text(w);
                                t.Cell().BorderBottom(0.5f).Padding(4).AlignRight().Text(LeaveDoc.Value(l.Criterion));
                            }
                            else
                            {
                                t.Cell().BorderBottom(0.5f).Padding(4).Text(l.Criterion ?? string.Empty);
                                t.Cell().BorderBottom(0.5f).Padding(4).Text(w);
                                t.Cell().BorderBottom(0.5f).Padding(4).Text(s);
                            }
                        }
                    });

                    col.Item().PaddingTop(8);
                    Line(col, ar, "Note globale", "النقطة الإجمالية", _m.TotalScore.ToString("0.#", CultureInfo.InvariantCulture) + " / 100");
                    Line(col, ar, "Appréciation", "التقدير", ar ? _m.BandAr : _m.BandFr);
                    if (!string.IsNullOrWhiteSpace(_m.Note)) Line(col, ar, "Commentaire", "ملاحظة", _m.Note);

                    col.Item().PaddingTop(40).Row(row =>
                    {
                        if (ar)
                        {
                            row.RelativeItem().AlignLeft().Text("توقيع المسؤول").SemiBold();
                            row.RelativeItem().AlignRight().Text("توقيع الموظّف").SemiBold();
                        }
                        else
                        {
                            row.RelativeItem().AlignLeft().Text("Signature de l'employé").SemiBold();
                            row.RelativeItem().AlignRight().Text("Signature du responsable").SemiBold();
                        }
                    });
                });

                page.Footer().AlignCenter().Text("OptiPaie PRO").FontSize(9);
            });
        }

        private static void Line(ColumnDescriptor col, bool ar, string fr, string arLabel, string value)
        {
            if (ar) LeaveDoc.LineAr(col, arLabel, value ?? string.Empty);
            else LeaveDoc.LineFr(col, fr, value ?? string.Empty);
        }
    }

    /// <summary>Registre du personnel / سجلّ المستخدمين - A4 landscape, in the program's language.</summary>
    public sealed class PersonnelRegisterDocument
    {
        private readonly IReadOnlyList<PersonnelRegisterRow> _rows;
        private readonly string _company;
        private readonly bool _ar;

        public PersonnelRegisterDocument(IReadOnlyList<PersonnelRegisterRow> rows, string companyName, bool arabic)
        {
            _rows = rows ?? new List<PersonnelRegisterRow>();
            _company = companyName;
            _ar = arabic;
        }

        private static readonly string[] HeadFr = { "N°", "Nom et prénom", "Naissance", "Lieu", "Qualification", "Poste", "Entrée", "Contrat", "Sortie", "Motif de sortie" };
        private static readonly string[] HeadAr = { "الرقم", "اللقب والاسم", "تاريخ الميلاد", "مكان الميلاد", "التأهيل", "المنصب", "تاريخ الدخول", "العقد", "تاريخ الخروج", "سبب الخروج" };
        private static readonly float[] Widths = { 28, 0, 58, 0, 0, 0, 58, 48, 58, 0 };

        public void Compose(IDocumentContainer container)
        {
            DocumentFonts.EnsureRegistered();
            container.Page(page =>
            {
                page.Size(PageSizes.A4.Landscape());
                page.Margin(24);
                page.DefaultTextStyle(t => t.FontFamily(LeaveDoc.Font).FontSize(8.5f));

                page.Header().Column(col =>
                {
                    var c = _ar ? col.Item().AlignRight().Text(LeaveDoc.Value(_company)) : col.Item().Text(_company ?? string.Empty);
                    c.FontSize(12).SemiBold();
                    col.Item().AlignCenter().Text(_ar ? "سجلّ المستخدمين" : "Registre du personnel").FontSize(15).Bold();
                    col.Item().PaddingBottom(6).AlignCenter().Text(_ar ? "حسب ترتيب التوظيف" : "Par ordre d'embauche").FontSize(9);
                });

                page.Content().Table(t =>
                {
                    int[] order = Enumerable.Range(0, HeadFr.Length).ToArray();
                    if (_ar) order = order.Reverse().ToArray();
                    t.ColumnsDefinition(cd =>
                    {
                        foreach (int i in order) { if (Widths[i] > 0) cd.ConstantColumn(Widths[i]); else cd.RelativeColumn(); }
                    });
                    t.Header(h =>
                    {
                        foreach (int i in order)
                        {
                            var cell = h.Cell().Background(Colors.Grey.Lighten3).Padding(3);
                            if (_ar) cell.AlignRight().Text(HeadAr[i]).SemiBold(); else cell.Text(HeadFr[i]).SemiBold();
                        }
                    });
                    foreach (PersonnelRegisterRow r in _rows)
                    {
                        string[] v = Values(r);
                        foreach (int i in order)
                        {
                            var cell = t.Cell().BorderBottom(0.5f).BorderColor(Colors.Grey.Lighten1).Padding(3);
                            if (_ar) cell.AlignRight().Text(LeaveDoc.Value(v[i])); else cell.Text(v[i]);
                        }
                    }
                });

                page.Footer().AlignCenter().Text(x =>
                {
                    x.Span("OptiPaie PRO · ");
                    x.CurrentPageNumber();
                    x.Span(" / ");
                    x.TotalPages();
                });
            });
        }

        private string[] Values(PersonnelRegisterRow r)
        {
            string name = _ar && !string.IsNullOrWhiteSpace(r.NameAr) ? r.NameAr : r.NameFr;
            return new[]
            {
                r.Order.ToString(CultureInfo.InvariantCulture),
                name ?? string.Empty,
                r.BirthDate.HasValue ? D(r.BirthDate.Value) : string.Empty,
                r.BirthPlace ?? string.Empty,
                r.Qualification ?? string.Empty,
                r.Post ?? string.Empty,
                D(r.HireDate),
                Contract(r.ContractType),
                r.ExitDate.HasValue ? D(r.ExitDate.Value) : string.Empty,
                r.ExitDate.HasValue ? (r.ExitReason ?? string.Empty) : string.Empty
            };
        }

        private string Contract(OptiPaie.Core.Enums.ContractType t)
        {
            switch (t)
            {
                case OptiPaie.Core.Enums.ContractType.Cdi: return "CDI";
                case OptiPaie.Core.Enums.ContractType.Cdd: return "CDD";
                case OptiPaie.Core.Enums.ContractType.Apprenticeship: return _ar ? "تمهين" : "Apprentissage";
                case OptiPaie.Core.Enums.ContractType.Internship: return _ar ? "تربّص" : "Stage";
                default: return _ar ? "أخرى" : "Autre";
            }
        }

        private static string D(DateTime d) => d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    }
}
