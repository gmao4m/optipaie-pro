using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Payroll;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// The Algerian Fiche de Paie (A4, one page). EVERYTHING lives in a single table, in the
    /// order a comptable reads it: earnings → SALAIRE BRUT → salaire soumis à cotisation →
    /// CNAS → SALAIRE IMPOSABLE → IRG → other deductions → TOTAL GAINS / TOTAL RETENUES →
    /// NET À PAYER. Base and Taux are shown on every line that has them (CNAS/IRG included).
    ///
    /// The abattement does NOT appear anywhere — it stays inside the engine's IRG computation.
    /// The slip is self-verifying: NET À PAYER = TOTAL GAINS − TOTAL RETENUES, with no hidden term.
    ///
    /// PRESENTATION ONLY — every number comes from the already-computed model; the payroll engine
    /// and its formulas are untouched, so the net is byte-for-byte the same as before.
    ///
    /// ALWAYS FRENCH. The bulletin is an official paper in Algeria: it is issued in French whatever
    /// language the program runs in. The program never writes an Arabic word on it - no heading, line
    /// name, unit, month or footer. Only what the user typed in Arabic and nowhere else (a name with no
    /// French spelling, a rubric named in Arabic) is printed as typed, in a font that has the letters.
    /// </summary>
    public sealed class FichePaieDocument
    {
        private const string Navy = "#0E3B2C";   // deep emerald — header/net band
        private const string Teal = "#E3B341";   // warm gold — period highlight
        private const string Ink = "#182B26";
        private const string Muted = "#5B6B66";
        private const string Divider = "#E4E1DA";
        private const string SoftFill = "#F5F4F0";
        private const string BandFill = "#D5E4DA";   // intermediate-total bands (distinct from normal rows)
        private const string HeadFill = "#F2F1EC";
        private const string White = "#FFFFFF";
        private const string Mono = PdfFonts.Mono;

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly FichePaieModel _m;

        // CACOBATPH overlay (BTPH sector, opt-in): the employee share is a real deduction, so it
        // appears as its own retenue line ONLY when enabled — keeping the net verifiable.
        private readonly bool _cacobatphOn;
        private readonly CacobatphResult _cacobatph;

        public FichePaieDocument(FichePaieModel model)
        {
            _m = model;
            // CACOBATPH is a legal sectoral contribution on the CNAS base: it is applied only when the
            // payslip itself was computed WITH the legal deductions (its frozen flag, not the setting).
            _cacobatphOn = model.LegalDeductionsApplied
                && model.Company != null && model.Company.BtphSector && model.Company.CacobatphEnabled;
            _cacobatph = _cacobatphOn ? CacobatphCalculator.Compute(model.BaseCotisable) : null;
        }

        private decimal CacobatphEmployee => _cacobatphOn ? _cacobatph.EmployeeTotal : 0m;

        // Accountant's order: the base salary, then the contributory gains, then the non-contributory
        // ones — each group in its original order. Display only; the figures are the engine's.
        private List<FicheLineModel> GainLines => _m.Lines.Where(l => l.Gain.HasValue)
            .Select((l, i) => new { l, i })
            .OrderBy(x => x.l.IsBase ? 0 : (x.l.IsCnas ? 1 : 2)).ThenBy(x => x.i)
            .Select(x => x.l).ToList();
        private List<FicheLineModel> RetenueLines => _m.Lines.Where(l => l.Retenue.HasValue && !l.IsAbsence).ToList();
        // 1.52.0: the unpaid absence, printed under the base salary (it comes out of the gross).
        private List<FicheLineModel> AbsenceLines => _m.Lines.Where(l => l.Retenue.HasValue && l.IsAbsence).ToList();

        private decimal TotalGains => GainLines.Sum(l => l.Gain ?? 0m);
        private decimal TotalRetenues =>
            _m.CnasEmployee + _m.Irg + CacobatphEmployee + RetenueLines.Sum(l => l.Retenue ?? 0m) + AbsenceLines.Sum(l => l.Retenue ?? 0m);
        private decimal NetToPay => TotalGains - TotalRetenues;

        public void Compose(IDocumentContainer container)
        {
            container.Page(page =>
            {
                page.Size(PageSizes.A4);
                page.Margin(24);
                page.DefaultTextStyle(t => t.FontFamily(PdfFonts.Sans).FontSize(9).FontColor(Ink));

                page.Content().Column(col =>
                {
                    col.Item().Element(Header);
                    col.Item().PaddingTop(10).Element(EmployeeInfo);
                    col.Item().PaddingTop(10).Element(MainTable);
                    if (_m.LeaveLines != null && _m.LeaveLines.Count > 0)
                        col.Item().PaddingTop(8).Element(LeaveBlock);
                    if (_m.LoanLines != null && _m.LoanLines.Count > 0)
                        col.Item().PaddingTop(8).Element(LoanBlock);
                    col.Item().PaddingTop(8).Element(NetBar);
                    col.Item().PaddingTop(16).Element(Stamp);
                });
            });
        }

        // -- header ----------------------------------------------------------------

        private void Header(IContainer c)
        {
            c.Column(col =>
            {
                col.Item().Row(row =>
                {
                    // Validate/normalise the logo BEFORE QuestPDF renders it. QuestPDF decodes images
                    // lazily at GeneratePdf time and throws there on a bad/unsupported one — which used
                    // to abort the ENTIRE bulletin. A logo is decorative: an unreadable one is skipped
                    // (and logged), the payslip is still produced. See Common.SafeImage.
                    byte[] logo = OptiPaie.Desktop.Common.SafeImage.ToRenderablePng(_m.Company?.Logo, out string logoProblem);
                    if (logo != null)
                        // FitArea, not the default FitWidth: in this fixed 50×50 box a PORTRAIT logo scaled to
                        // the width needs more than 50 pt of height, can never fit, and QuestPDF throws
                        // "Composed layout generates infinite document" (production bug since 1.30.3 — any logo
                        // even 1 px taller than wide). FitArea keeps the aspect ratio within BOTH dimensions;
                        // for a square or landscape logo it yields exactly the FitWidth size, so those payslips
                        // render byte-for-byte as before.
                        row.ConstantItem(50).Height(50).AlignMiddle().MaxHeight(50).Image(logo, ImageScaling.FitArea);
                    else if (!string.IsNullOrEmpty(logoProblem))
                        OptiPaie.Desktop.Common.CrashLog.Breadcrumb(
                            "Fiche de paie : logo ignoré (" + logoProblem + ") — bulletin rendu sans logo.");

                    row.RelativeItem().PaddingLeft(logo != null ? 14 : 0).AlignMiddle().Column(cc =>
                    {
                        Typed(cc.Item().Text(CompanyName()).FontSize(16).Bold().FontColor(Navy), CompanyName());
                        Typed(cc.Item().PaddingTop(1).Text(CompanyAddress()).FontSize(9).FontColor(Muted), CompanyAddress());
                        if (!string.IsNullOrWhiteSpace(_m.Company?.CnasEmployerNumber))
                            cc.Item().Text("N° Adhérent CNAS : " + _m.Company.CnasEmployerNumber).FontSize(8.5f).FontColor(Muted);
                    });
                });

                col.Item().PaddingTop(9).Background(Navy).PaddingVertical(7).PaddingHorizontal(14).Row(row =>
                {
                    row.RelativeItem().AlignMiddle().Text("BULLETIN DE PAIE").FontSize(13).Bold().FontColor(White);
                    // 1.67.0: a company with its own pay period - the days paid, and the month it is declared in.
                    if (_m.CoversFrom.HasValue && _m.CoversTo.HasValue)
                        row.AutoItem().AlignMiddle().Column(cc =>
                        {
                            cc.Item().AlignRight().Text(t =>
                            {
                                t.Span("Période : ").FontSize(9).FontColor("#CDEADF");
                                t.Span(_m.CoversFrom.Value.ToString("dd/MM/yyyy", Fr) + " – " + _m.CoversTo.Value.ToString("dd/MM/yyyy", Fr)).FontSize(11).Bold().FontColor(Teal);
                            });
                            cc.Item().AlignRight().Text("Déclaré en " + PeriodLabel().ToLower(Fr)).FontSize(8.5f).FontColor("#CDEADF");
                        });
                    else
                    row.AutoItem().AlignMiddle().Text(t =>
                    {
                        t.Span("Période  ").FontSize(9).FontColor("#CDEADF");
                        t.Span(PeriodLabel()).FontSize(11).Bold().FontColor(Teal);
                    });
                });

                // Corrected version — a gold badge under the header makes it unmistakable that this
                // bulletin replaces an earlier one. Absent on an ordinary bulletin.
                if (!string.IsNullOrWhiteSpace(_m.RevisionMark))
                {
                    col.Item().PaddingTop(4).Background(Teal).PaddingVertical(3).PaddingHorizontal(12)
                        .Text(_m.RevisionMark).FontSize(9).Bold().FontColor(Navy);
                }
            });
        }

        // -- employee identity (two columns, label : value) ------------------------

        private void EmployeeInfo(IContainer c)
        {
            c.Border(0.75f).BorderColor(Divider).Background(SoftFill).Padding(2).Row(row =>
            {
                row.RelativeItem().Column(left =>
                {
                    Id(left, "Matricule", Matricule());
                    Id(left, "Nom et prénom", EmployeeName());
                    Id(left, "N° Sécurité Soc.", Value(_m.Employee?.Nss));
                    Id(left, "Situation fam.", SituationFamiliale());
                    // "24 / 31": why a partial month's pay is lower. Only on payslips that know the divisor.
                    if (_m.WorkableDays.HasValue && _m.WorkableDays.Value > 0m)
                    {
                        Id(left, "Jours travaillés",
                            _m.WorkedDays.ToString("0.##", Fr) + " / " + _m.WorkableDays.Value.ToString("0.##", Fr));
                    }
                });
                row.RelativeItem().Column(rightc =>
                {
                    Id(rightc, "Fonction", Value(_m.Employee?.Poste));
                    Id(rightc, "Catégorie", Value(_m.Employee?.Category));
                    Id(rightc, "Date d'entrée", HireDate());
                    Id(rightc, "N° Compte", Value(_m.Employee?.Rib));
                });
            });
        }

        private static void Id(ColumnDescriptor col, string label, string value)
        {
            col.Item().PaddingVertical(2).PaddingHorizontal(8).Row(row =>
            {
                row.ConstantItem(96).Text(label).FontSize(8.5f).SemiBold().FontColor(Muted);
                row.AutoItem().Text(":").FontSize(8.5f).FontColor(Muted);
                string v = string.IsNullOrWhiteSpace(value) ? "—" : value;
                Typed(row.RelativeItem().PaddingLeft(6).Text(v).FontSize(9).FontColor(Ink), v);
            });
        }

        // -- the single table ------------------------------------------------------

        private void MainTable(IContainer c)
        {
            c.Table(table =>
            {
                table.ColumnsDefinition(cols =>
                {
                    cols.ConstantColumn(40);    // Code
                    cols.RelativeColumn(3.5f);  // Libellé
                    cols.RelativeColumn(1.3f);  // Base
                    cols.RelativeColumn(1.1f);  // Taux
                    cols.RelativeColumn(1.5f);  // Gain
                    cols.RelativeColumn(1.5f);  // Retenue
                });

                // EVERY cell is positioned explicitly (Row + Column). The auto-placement cursor,
                // combined with the full-width ColumnSpan bands, was fragile and could put a
                // value on the wrong row (label/amount mismatch). Explicit coordinates make the
                // layout deterministic and identical in the PDF and image backends.
                uint r = 1;

                Th(table.Cell().Row(r).Column(1), "Code", false);
                Th(table.Cell().Row(r).Column(2), "Libellé", false);
                Th(table.Cell().Row(r).Column(3), "Base", true);
                Th(table.Cell().Row(r).Column(4), "Taux", true);
                Th(table.Cell().Row(r).Column(5), "Gain", true);
                Th(table.Cell().Row(r).Column(6), "Retenue", true);
                r++;

                // 1) Earnings
                foreach (FicheLineModel l in GainLines)
                {
                    RowAt(table, r++, l.Code, l.Label, l.BaseText, l.TauxText, l.Gain, null);
                    if (l.IsBase)
                        foreach (FicheLineModel a in AbsenceLines)
                            RowAt(table, r++, a.Code, a.Label, a.BaseText, a.TauxText, null, a.Retenue);
                }

                // 2) SALAIRE BRUT + salaire soumis à cotisation.
                // SALAIRE BRUT is the ENGINE's gross, taken straight from the result — NOT recomposed
                // from the displayed lines. (The lines are the engine's own, so their sum equals it;
                // reading the engine value directly keeps the headline gross exact even if a display
                // line were ever off, and the TOTAL GAINS row below stays the verifiable line sum.)
                BandAt(table, r++, "SALAIRE BRUT", _m.SalaireBrut, true);

                // 3)–5) The legal block. Printed ONLY when this payslip was computed with the legal
                // deductions (its frozen flag). When it was not, these rows are not printed at all —
                // no empty or zero CNAS/IRG lines — and because every cell is placed at the running row
                // number r, the table simply closes up: no gap, nothing floating.
                if (_m.LegalDeductionsApplied)
                {
                    BandAt(table, r++, "Salaire soumis à cotisation", _m.BaseCotisable, false);

                    // 3) CNAS (base + taux shown) [+ CACOBATPH employee share when enabled]
                    RowAt(table, r++, PayslipCodes.Cnas, "Retenue CNAS", Money(_m.BaseCotisable), (_m.CnasEmployeeRate * 100m).ToString("0.##", Fr) + " %", null, _m.CnasEmployee);
                    if (_cacobatphOn)
                        RowAt(table, r++, PayslipCodes.Cacobatph, "CACOBATPH (part salarié)", Money(_m.BaseCotisable), null, null, _cacobatph.EmployeeTotal);

                    // 4) SALAIRE IMPOSABLE
                    BandAt(table, r++, "SALAIRE IMPOSABLE", _m.BaseImposable, false);

                    // 5) IRG (alone on its row)
                    RowAt(table, r++, PayslipCodes.Irg, "IRG", Money(_m.BaseImposable), "barème", null, _m.Irg);
                }

                // Other deductions (advances, instalments, absences…) — always printed.
                foreach (FicheLineModel l in RetenueLines)
                    RowAt(table, r++, l.Code, l.Label, l.BaseText, l.TauxText, null, l.Retenue);

                // 6) TOTAL GAINS | TOTAL RETENUES (two halves, full width)
                table.Cell().Row(r).Column(1).ColumnSpan(6).BorderTop(1.3f).BorderColor(Navy).PaddingTop(4).Row(row =>
                {
                    row.RelativeItem().Background(HeadFill).PaddingVertical(6).PaddingHorizontal(10).Row(rr =>
                    {
                        rr.RelativeItem().Text("TOTAL GAINS").FontSize(10).Bold().FontColor(Navy);
                        rr.AutoItem().Text(Money(TotalGains)).FontFamily(Mono).FontSize(10.5f).Bold().FontColor(Ink);
                    });
                    row.ConstantItem(10);
                    row.RelativeItem().Background(HeadFill).PaddingVertical(6).PaddingHorizontal(10).Row(rr =>
                    {
                        rr.RelativeItem().Text("TOTAL RETENUES").FontSize(10).Bold().FontColor(Navy);
                        rr.AutoItem().Text(Money(TotalRetenues)).FontFamily(Mono).FontSize(10.5f).Bold().FontColor(Ink);
                    });
                });
            });
        }

        private static void Th(IContainer c, string text, bool right)
        {
            IContainer cell = c.Background(HeadFill).BorderBottom(1.2f).BorderColor(Navy).PaddingVertical(5).PaddingHorizontal(8);
            if (right) cell = cell.AlignRight();
            cell.Text(text).FontSize(8.5f).Bold().FontColor(Navy);
        }

        /// <summary>One data line at row <paramref name="r"/>: Libellé | Base | Taux | Gain | Retenue.
        /// Label and amount share the SAME row by construction (explicit column indices).</summary>
        private void RowAt(TableDescriptor table, uint r, string code, string label, string baseText, string tauxText, decimal? gain, decimal? retenue)
        {
            Cell(table.Cell().Row(r).Column(1), code, false, true);
            LabelCell(table.Cell().Row(r).Column(2), label);
            Cell(table.Cell().Row(r).Column(3), baseText, true, true);
            Cell(table.Cell().Row(r).Column(4), tauxText, true, false);
            Cell(table.Cell().Row(r).Column(5), gain.HasValue ? Money(gain.Value) : string.Empty, true, true);
            Cell(table.Cell().Row(r).Column(6), retenue.HasValue ? Money(retenue.Value) : string.Empty, true, true);
        }

        /// <summary>
        /// « Congés et absences du mois » (1.48): each leave type of the month, its days, who pays, and
        /// the part of the base salary withheld. Display only — the figures above are the engine's and
        /// already include it. Every Arabic text and every number sits in its own cell.
        /// </summary>
        private void LeaveBlock(IContainer c)
        {
            c.Border(0.6f).BorderColor(Divider).Column(col =>
            {
                col.Item().Background(HeadFill).PaddingVertical(4).PaddingHorizontal(8)
                    .Text("Congés et absences du mois").FontSize(8.5f).Bold().FontColor(Navy);
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(3.2f);
                        cols.RelativeColumn(0.9f);
                        cols.RelativeColumn(3f);
                        cols.RelativeColumn(1.5f);
                    });
                    uint r = 1;
                    Th(t.Cell().Row(r).Column(1), "Type", false);
                    Th(t.Cell().Row(r).Column(2), "Jours", true);
                    Th(t.Cell().Row(r).Column(3), "Prise en charge", false);
                    Th(t.Cell().Row(r).Column(4), "Retenue", true);
                    r++;
                    foreach (FicheLeaveLine l in _m.LeaveLines)
                    {
                        LabelCell(t.Cell().Row(r).Column(1), l.Label);
                        Cell(t.Cell().Row(r).Column(2), l.DaysText, true, true);
                        Cell(t.Cell().Row(r).Column(3), l.PayerText, false, false);
                        Cell(t.Cell().Row(r).Column(4), l.Withheld.HasValue ? Money(l.Withheld.Value) : "—", true, true);
                        r++;
                    }
                });
            });
        }

        /// <summary>
        /// « Prêts et avances » (0048): for each loan or advance this payslip touched, the instalment
        /// number, what was withheld, what was postponed (net too low — carried to next month) and
        /// what is still owed. Display only: the deduction lines above are the figures.
        /// </summary>
        private void LoanBlock(IContainer c)
        {
            c.Border(0.6f).BorderColor(Divider).Column(col =>
            {
                col.Item().Background(HeadFill).PaddingVertical(4).PaddingHorizontal(8)
                    .Text("Prêts et avances").FontSize(8.5f).Bold().FontColor(Navy);
                col.Item().Table(t =>
                {
                    t.ColumnsDefinition(cols =>
                    {
                        cols.RelativeColumn(2.6f);
                        cols.RelativeColumn(1.2f);
                        cols.RelativeColumn(1.5f);
                        cols.RelativeColumn(1.5f);
                        cols.RelativeColumn(1.6f);
                    });
                    uint r = 1;
                    Th(t.Cell().Row(r).Column(1), "Type", false);
                    Th(t.Cell().Row(r).Column(2), "Échéance", true);
                    Th(t.Cell().Row(r).Column(3), "Retenu", true);
                    Th(t.Cell().Row(r).Column(4), "Reporté", true);
                    Th(t.Cell().Row(r).Column(5), "Reste dû", true);
                    r++;
                    foreach (FicheLoanLine l in _m.LoanLines)
                    {
                        LabelCell(t.Cell().Row(r).Column(1), l.Label);
                        Cell(t.Cell().Row(r).Column(2), string.IsNullOrEmpty(l.InstallmentText) ? "—" : l.InstallmentText, true, true);
                        Cell(t.Cell().Row(r).Column(3), Money(l.Withheld), true, true);
                        Cell(t.Cell().Row(r).Column(4), l.Postponed > 0m ? Money(l.Postponed) : "—", true, true);
                        Cell(t.Cell().Row(r).Column(5), l.Remaining.HasValue ? Money(l.Remaining.Value) : "—", true, true);
                        r++;
                    }
                });
            });
        }

        /// <summary>
        /// The Libellé cell. The PDF library has no bidi: an Arabic label that also carries a number
        /// ("عمل يوم الراحة +100 %") would be laid out as ONE right-to-left run and print "% 001+".
        /// So an Arabic label with a trailing Latin/number part is printed as TWO runs that never
        /// share a line run: the number part on its own (left-to-right) and the Arabic words on their
        /// own, ordered so an Arabic reader reads the words first, then the rate.
        /// </summary>
        private static void LabelCell(IContainer c, string label)
        {
            if (!SplitArabicSuffix(label, out string arabic, out string suffix))
            {
                Cell(c, label, false, false);
                return;
            }

            c.BorderBottom(0.6f).BorderColor(Divider).PaddingVertical(3.5f).PaddingHorizontal(8).Row(row =>
            {
                row.AutoItem().AlignMiddle().Text(suffix).FontSize(9).FontColor(Ink);
                row.ConstantItem(4);
                // The words take the remaining width and may wrap: a very long Arabic label never breaks the layout.
                row.RelativeItem().AlignMiddle().Text(arabic).FontSize(9).FontColor(Ink).FontFamily(PdfFonts.SansArabic);
            });
        }

        /// <summary>
        /// "عمل يوم الراحة +100 %" → ("عمل يوم الراحة", "+100 %"). True only when the text contains Arabic
        /// letters AND a trailing part (after the last Arabic letter) holding a digit.
        /// </summary>
        internal static bool SplitArabicSuffix(string text, out string arabic, out string suffix)
        {
            arabic = suffix = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            int last = -1;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (ch >= '\u0600' && ch <= '\u06FF') last = i;
            }
            if (last < 0 || last == text.Length - 1) return false;
            string tail = text.Substring(last + 1).Trim();
            bool hasDigit = false;
            foreach (char ch in tail) if (char.IsDigit(ch)) { hasDigit = true; break; }
            if (!hasDigit || tail.Length > 24) return false; // only a short rate ("+100 %") or an instalment note ("12/12 - 120 000,00") is split off
            arabic = text.Substring(0, last + 1).Trim();
            suffix = tail;
            return true;
        }

        private static void Cell(IContainer c, string text, bool right, bool mono)
        {
            IContainer cell = c.BorderBottom(0.6f).BorderColor(Divider).PaddingVertical(3.5f).PaddingHorizontal(8);
            if (right) cell = cell.AlignRight();
            var span = cell.Text(text ?? string.Empty).FontSize(9).FontColor(Ink);
            if (HasArabic(text)) span.FontFamily(PdfFonts.SansArabic);   // typed by the user in Arabic: keep its letters
            else if (mono) span.FontFamily(Mono);
        }

        /// <summary>True when the text holds Arabic letters (only ever text the user typed, never the program's).</summary>
        internal static bool HasArabic(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            foreach (char ch in text)
                if ((ch >= '\u0600' && ch <= '\u06FF') || (ch >= '\u0750' && ch <= '\u077F') || (ch >= '\uFB50' && ch <= '\uFEFF')) return true;
            return false;
        }

        /// <summary>A user-typed Arabic value (no French spelling exists) keeps a font that has its letters.</summary>
        private static void Typed(TextSpanDescriptor span, string text)
        {
            if (HasArabic(text)) span.FontFamily(PdfFonts.SansArabic);
        }

        /// <summary>A full-width intermediate-total band spanning every column, at row <paramref name="r"/>.
        /// SALAIRE BRUT is a filled navy bar; the other two are clearly banded (medium fill + navy
        /// rules top and bottom) so they never blend with an ordinary line.</summary>
        private void BandAt(TableDescriptor table, uint r, string label, decimal amount, bool strong)
        {
            IContainer cell = table.Cell().Row(r).Column(1).ColumnSpan(6);
            cell = strong
                ? cell.Background(Navy)
                : cell.Background(BandFill).BorderTop(1f).BorderBottom(1f).BorderColor(Navy);
            cell.PaddingVertical(strong ? 5.5f : 5f).PaddingHorizontal(10).Row(row =>
            {
                row.RelativeItem().AlignMiddle().Text(label).FontSize(strong ? 10.5f : 9.5f).Bold()
                    .FontColor(strong ? White : Navy);
                row.AutoItem().AlignMiddle().Text(Money(amount) + " DA").FontFamily(Mono).FontSize(strong ? 11 : 10).Bold()
                    .FontColor(strong ? White : Navy);
            });
        }

        // -- net à payer -----------------------------------------------------------

        private void NetBar(IContainer c)
        {
            c.Background(Navy).PaddingVertical(11).PaddingHorizontal(16).Row(row =>
            {
                row.RelativeItem().AlignMiddle().Text("NET À PAYER").FontSize(14).Bold().FontColor(White);
                row.AutoItem().AlignMiddle().Text(Money(NetToPay) + " DA").FontFamily(Mono).FontSize(18).Bold().FontColor(White);
            });
        }

        private void Stamp(IContainer c)
        {
            c.Row(row =>
            {
                row.RelativeItem(2.2f);
                row.RelativeItem(1f).AlignCenter().Column(col =>
                {
                    col.Item().Height(46);
                    col.Item().BorderTop(0.75f).BorderColor(Divider).PaddingTop(4).AlignCenter()
                        .Text("Cachet et signature\nde l'employeur").FontSize(8.5f).FontColor(Muted);
                });
            });
        }

        // -- helpers ---------------------------------------------------------------

        private static string Money(decimal v) => v.ToString("N2", Fr);
        private static string Value(string s) => string.IsNullOrWhiteSpace(s) ? "—" : s;

        private string CompanyName()
        {
            Company c = _m.Company;
            if (c == null) return string.Empty;
            // French spelling first (the bulletin is French). Only a company with no French name prints its Arabic one;
            // an Arabic text holding digits is fixed once (the PDF library has no bidi): « رقم 24 » must not print « رقم 42 ».
            return !string.IsNullOrWhiteSpace(c.NameFr) || string.IsNullOrWhiteSpace(c.NameAr)
                ? c.NameFr ?? string.Empty : OptiPaie.Common.Text.ArabicText.FixRtlDigits(c.NameAr);
        }

        private string CompanyAddress()
        {
            Company c = _m.Company;
            if (c == null) return string.Empty;
            return !string.IsNullOrWhiteSpace(c.AddressFr) || string.IsNullOrWhiteSpace(c.AddressAr)
                ? c.AddressFr ?? string.Empty : OptiPaie.Common.Text.ArabicText.FixRtlDigits(c.AddressAr);
        }

        private string EmployeeName()
        {
            Employee e = _m.Employee;
            if (e == null) return string.Empty;
            string fr = (e.LastNameFr + " " + e.FirstNameFr).Trim();
            return fr.Length > 0 ? fr : (e.LastNameAr + " " + e.FirstNameAr).Trim();
        }

        private string Matricule()
        {
            Employee e = _m.Employee;
            return (e == null || e.Id <= 0) ? "—" : e.Id.ToString("0000", Fr);
        }

        private string HireDate() => _m.Employee == null ? "—" : _m.Employee.HireDate.ToString("dd/MM/yyyy", Fr);

        private string SituationFamiliale()
        {
            if (_m.Employee == null) return "—";
            switch (_m.Employee.MaritalStatus)
            {
                case MaritalStatus.Single: return "Célibataire";
                case MaritalStatus.Married: return "Marié(e)";
                case MaritalStatus.Divorced: return "Divorcé(e)";
                case MaritalStatus.Widowed: return "Veuf(ve)";
                default: return "—";
            }
        }

        private string PeriodLabel()
        {
            if (_m.Month < 1 || _m.Month > 12)
                return _m.Month.ToString("00", CultureInfo.InvariantCulture) + "/" + _m.Year;

            string month = Fr.DateTimeFormat.GetMonthName(_m.Month);
            if (month.Length > 0) month = char.ToUpper(month[0], Fr) + month.Substring(1);
            return month + " " + _m.Year;
        }
    }
}
