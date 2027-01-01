using System;
using System.Collections.Generic;

namespace OptiPaie.Core.Search
{
    /// <summary>1.73.0 — the kinds of thing the global search finds, in the order the results are grouped.</summary>
    public enum SearchKind
    {
        Employee = 1,
        Payslip = 2,
        Contract = 3,
        Leave = 4,
        Loan = 5,
        Document = 6,
        Period = 7
    }

    /// <summary>One result: what it is, two lines of text (FR / AR), and where a click takes the customer.</summary>
    public sealed class SearchHit
    {
        public SearchKind Kind { get; set; }
        public string TitleFr { get; set; }
        public string TitleAr { get; set; }
        public string DetailFr { get; set; }
        public string DetailAr { get; set; }
        /// <summary>The menu entry that opens it (« employees », « payroll », …).</summary>
        public string Section { get; set; }
        public long EmployeeId { get; set; }
        public long ItemId { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        public int Score { get; set; }
    }

    public sealed class SearchResult
    {
        public string Query { get; set; }
        public IReadOnlyList<SearchHit> Hits { get; set; } = new List<SearchHit>();
        public long Milliseconds { get; set; }
        /// <summary>Why the search stopped early (written to the log; the customer sees fewer results, never an error).</summary>
        public string Error { get; set; }
    }

    /// <summary>What the search reads of an employee (one light row per person, the whole company at once).</summary>
    public sealed class SearchPersonRow
    {
        public long Id { get; set; }
        public string LastNameFr { get; set; }
        public string FirstNameFr { get; set; }
        public string LastNameAr { get; set; }
        public string FirstNameAr { get; set; }
        public string Nss { get; set; }
        public string NationalId { get; set; }
        public string Department { get; set; }
        public string Poste { get; set; }
        public bool IsActive { get; set; }
        public DateTime? ExitDate { get; set; }
    }

    /// <summary>A payslip, contract, leave, loan or certificate of the people found (one row shape for all).</summary>
    public sealed class SearchItemRow
    {
        public int Kind { get; set; }
        public long Id { get; set; }
        public long EmployeeId { get; set; }
        public int Sub { get; set; }
        public string Reference { get; set; }
        /// <summary>Read as text (the merged query mixes tables, so the database gives no column type) and parsed here.</summary>
        public string Day1 { get; set; }
        public string Day2 { get; set; }
        public double Value { get; set; }
        public DateTime? Date1 => Parse(Day1);
        public DateTime? Date2 => Parse(Day2);
        public decimal Amount => (decimal)Math.Round(Value, 2);

        private static DateTime? Parse(string s)
        {
            if (string.IsNullOrWhiteSpace(s) || s.Length < 10) return null;
            return DateTime.TryParseExact(s.Substring(0, 10), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                                          System.Globalization.DateTimeStyles.None, out DateTime d) ? d : (DateTime?)null;
        }
        public int Year { get; set; }
        public int Month { get; set; }
    }
}
