using System;
using System.Collections.Generic;
using System.Linq;

namespace OptiPaie.Core.Entities
{
    /// <summary>
    /// 1.63.0: « Avec contrat / Sans contrat » for an employee, from the first day of a month, forward only
    /// (table EmployeeContractKinds, migration 0053). An employee with no row is « avec contrat ».
    /// An employee « sans contrat » gets no CNAS (employee and employer), no IRG, and appears in no
    /// official declaration; his time, absences, advances and loans work as for everyone else.
    /// </summary>
    public sealed class EmployeeContractKind
    {
        public long Id { get; set; }

        public long EmployeeId { get; set; }

        /// <summary>First day of the first month this kind applies to.</summary>
        public DateTime FromDate { get; set; }

        public bool WithoutContract { get; set; }

        public DateTime CreatedAtUtc { get; set; }

        public string CreatedBy { get; set; }

        /// <summary>
        /// The kind of one month: the row with the latest <see cref="FromDate"/> on or before the first day
        /// of that month (a later row wins a tie). No row: « avec contrat » (false).
        /// </summary>
        public static bool IsWithoutContract(IEnumerable<EmployeeContractKind> kinds, int year, int month)
        {
            if (kinds == null) return false;
            var first = new DateTime(year, month, 1);
            EmployeeContractKind current = kinds
                .Where(k => k != null && k.FromDate.Date <= first)
                .OrderBy(k => k.FromDate.Date).ThenBy(k => k.Id)
                .LastOrDefault();
            return current != null && current.WithoutContract;
        }

        /// <summary>
        /// The employee's periods, oldest first, each with its start month, its end month (null = still
        /// running) and its kind. Consecutive rows of the same kind are merged; the period before the first
        /// row (from the hire) is « avec contrat ».
        /// </summary>
        public static IReadOnlyList<ContractKindPeriod> Periods(IEnumerable<EmployeeContractKind> kinds, DateTime hireDate)
        {
            var result = new List<ContractKindPeriod>();
            DateTime hireMonth = new DateTime(hireDate.Year, hireDate.Month, 1);
            var rows = (kinds ?? Enumerable.Empty<EmployeeContractKind>())
                .Where(k => k != null)
                .OrderBy(k => k.FromDate.Date).ThenBy(k => k.Id)
                .ToList();

            // One row per start month: the last one written for that month wins.
            var byMonth = rows
                .GroupBy(k => new DateTime(k.FromDate.Year, k.FromDate.Month, 1))
                .Select(g => new { From = g.Key, Without = g.Last().WithoutContract })
                .OrderBy(x => x.From)
                .ToList();

            bool kind = false;
            DateTime start = hireMonth;
            foreach (var row in byMonth)
            {
                DateTime from = row.From < hireMonth ? hireMonth : row.From;
                if (row.Without == kind) continue;
                if (from > start) result.Add(new ContractKindPeriod(start, from.AddMonths(-1), kind));
                start = from;
                kind = row.Without;
            }
            result.Add(new ContractKindPeriod(start, null, kind));
            return result;
        }
    }

    /// <summary>One period of an employee's kind: from a month to a month (null = still running).</summary>
    public sealed class ContractKindPeriod
    {
        public ContractKindPeriod(DateTime fromMonth, DateTime? toMonth, bool withoutContract)
        {
            FromMonth = fromMonth;
            ToMonth = toMonth;
            WithoutContract = withoutContract;
        }

        public DateTime FromMonth { get; }
        public DateTime? ToMonth { get; }
        public bool WithoutContract { get; }
    }
}
