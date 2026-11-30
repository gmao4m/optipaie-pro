using System.Collections.Generic;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// The month-end papers, built ONLY from the payslips already saved (read-only — nothing is recalculated,
    /// nothing is written): the livre de paie (month or year), the IRG / CNAS totals, and the payment lists.
    /// </summary>
    public interface IMonthCloseService
    {
        /// <summary>The months of a company that have saved payslips, most recent first, as (year, month).</summary>
        IReadOnlyList<(int Year, int Month)> GetClosedMonths(long companyId);

        /// <summary>The livre de paie for one month, or for the whole year when <paramref name="month"/> is null.</summary>
        PayrollJournal BuildJournal(long companyId, int year, int? month);

        /// <summary>IRG withheld and CNAS contributions for one month, or the year when <paramref name="month"/> is null.</summary>
        TaxTotals BuildTaxTotals(long companyId, int year, int? month);

        /// <summary>The month's bank / CCP / cash / cheque lists.</summary>
        PaymentLists BuildPaymentLists(long companyId, int year, int month);

        /// <summary>Writes the livre de paie as an Excel workbook (summary, totals by rubrique, detail).</summary>
        void ExportJournalXlsx(PayrollJournal journal, string path, bool arabic);

        /// <summary>Writes the tax and contribution totals as an Excel workbook.</summary>
        void ExportTaxXlsx(TaxTotals totals, string path, bool arabic);

        /// <summary>Writes one payment list as an Excel workbook (bank upload: RIB as text, name, amount).</summary>
        void ExportPaymentsXlsx(PaymentLists lists, PaymentChannel channel, string path, bool arabic);

        /// <summary>Writes one payment list as CSV (semicolon, UTF-8): N°;Nom;RIB;Montant — the plain bank-portal format.</summary>
        void ExportPaymentsCsv(PaymentLists lists, PaymentChannel channel, string path);
    }
}
