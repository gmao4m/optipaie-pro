using System.Collections.Generic;
using OptiPaie.Core.Search;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>1.73.0 — the few reads the global search needs, all by company and by indexed employee id.</summary>
    public interface ISearchRepository
    {
        IReadOnlyList<SearchPersonRow> People(long companyId);

        /// <summary>The payslips (active), contracts, leaves, loans and certificates of these employees, newest first.</summary>
        IReadOnlyList<SearchItemRow> ItemsOf(long companyId, IReadOnlyCollection<long> employeeIds);

        /// <summary>Contracts and certificates whose reference contains <paramref name="text"/>.</summary>
        IReadOnlyList<SearchItemRow> ByReference(long companyId, string text);

        /// <summary>The months of the company that have a payroll run (year, month, payslip count in Amount).</summary>
        IReadOnlyList<SearchItemRow> RunMonths(long companyId);
    }

    /// <summary>Implemented by the unit of work that can search (kept apart so test fakes need not implement it).</summary>
    public interface IHasSearch
    {
        ISearchRepository Search { get; }
    }
}
