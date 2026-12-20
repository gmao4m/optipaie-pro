using System.Globalization;
using OptiPaie.Core.Entities;
using OptiPaie.Services.Documents;

namespace OptiPaie.Desktop.Documents
{
    /// <summary>
    /// 1.63.0: the simple pay sheet of an employee « sans contrat », from the same payslip model the bulletin
    /// uses. Earned = the gain lines; deductions = every retenue line (absence, advance, loan, anything entered,
    /// in the payslip's order); net = the payslip's own net. Nothing is computed again.
    /// </summary>
    public static class PaySheet
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public static PaySheetModel From(FichePaieModel m)
        {
            bool ar = m.IsArabic;
            Company c = m.Company;
            Employee e = m.Employee;
            var sheet = new PaySheetModel
            {
                IsArabic = ar,
                CompanyName = c == null ? string.Empty : (ar && !string.IsNullOrWhiteSpace(c.NameAr) ? c.NameAr : c.NameFr),
                CompanyAddress = c == null ? string.Empty : (ar && !string.IsNullOrWhiteSpace(c.AddressAr) ? c.AddressAr : c.AddressFr),
                EmployeeName = e == null ? string.Empty
                    : ar && !string.IsNullOrWhiteSpace(e.LastNameAr) ? (e.LastNameAr + " " + e.FirstNameAr).Trim()
                    : (e.LastNameFr + " " + e.FirstNameFr).Trim(),
                Matricule = e == null || e.Id <= 0 ? null : e.Id.ToString("0000", Fr),
                Poste = e?.Poste,
                Year = m.Year,
                Month = m.Month,
                PeriodDates = m.CoversFrom.HasValue && m.CoversTo.HasValue ? m.CoversFrom.Value.ToString("dd/MM/yyyy", Fr) + " – " + m.CoversTo.Value.ToString("dd/MM/yyyy", Fr) : null,
                DaysText = m.WorkableDays.HasValue && m.WorkableDays.Value > 0m
                    ? m.WorkedDays.ToString("0.##", Fr) + " / " + m.WorkableDays.Value.ToString("0.##", Fr)
                    : null,
                Net = m.NetSalaire,
                RevisionMark = m.RevisionMark
            };

            // The base salary first, then the other gains in their order (as on the bulletin).
            foreach (FicheLineModel l in m.Lines)
                if (l.Gain.HasValue && l.IsBase) sheet.Earned.Add(new PaySheetLine(l.Label, l.Gain.Value));
            foreach (FicheLineModel l in m.Lines)
                if (l.Gain.HasValue && !l.IsBase) sheet.Earned.Add(new PaySheetLine(l.Label, l.Gain.Value));

            // His own deductions, one by one: the absence first (it comes out of the pay), then the rest.
            foreach (FicheLineModel l in m.Lines)
                if (l.Retenue.HasValue && l.IsAbsence)
                    sheet.Deductions.Add(new PaySheetLine(
                        string.IsNullOrWhiteSpace(l.BaseText) ? l.Label : l.Label + " (" + l.BaseText + ")", l.Retenue.Value));
            foreach (FicheLineModel l in m.Lines)
                if (l.Retenue.HasValue && !l.IsAbsence) sheet.Deductions.Add(new PaySheetLine(l.Label, l.Retenue.Value));

            return sheet;
        }
    }
}
