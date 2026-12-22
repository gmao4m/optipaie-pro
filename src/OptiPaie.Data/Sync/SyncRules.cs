using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: what touches money. Two people changing it differently are never merged by the program: the
    /// administrator chooses (docs/sync/CONFLICT-RULES.md says the same, table by table).
    /// </summary>
    public static class MoneyRules
    {
        /// <summary>Every field of these tables is money: payslips and their lines, advances and loans, pay elements, legal rates.</summary>
        public static readonly string[] MoneyTables =
        {
            "Payslips", "PayrollDetails", "PayrollRuns", "PayslipLeaveDays", "Loans", "LoanRepayments", "LoanMovements",
            "EmployeeElements", "PayrollElements", "LegalParameters"
        };

        /// <summary>Money fields inside other tables.</summary>
        public static readonly Dictionary<string, string[]> MoneyFields = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Employees"] = new[] { "BaseSalary" },
            ["EmploymentContracts"] = new[] { "BaseSalary" },
            ["PerformanceCareerEvents"] = new[] { "Amount" },
            ["CompanyWorkCalendar"] = new[] { "RestDayRate" },
        };

        public static bool IsMoneyTable(string table) => MoneyTables.Contains(table, StringComparer.OrdinalIgnoreCase);

        public static bool IsMoney(string table, string field) =>
            IsMoneyTable(table) || (MoneyFields.TryGetValue(table, out string[] f) && f.Contains(field, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 1.68.0: numbers of records created on an online user's PC. They are temporary (from one thousand million up, a
    /// range of ten million per online user) until the office gives the final number: two PCs that work offline at the
    /// same time can never give the same number to two different records. Below 2^31: every screen keeps working.
    /// </summary>
    public static class TempIds
    {
        public const long Floor = 1000000000L;
        public const long Range = 10000000L;

        public static bool IsTemp(long id) => id >= Floor;

        public static long BaseOf(long userId) => Floor + (Math.Abs(userId) % 100) * Range;

        /// <summary>Makes every new record of this copy start in his range (the copy he receives has the office's numbers).</summary>
        public static void Prepare(SQLiteConnection c, long userId)
        {
            long start = BaseOf(userId);
            var tables = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND sql LIKE '%AUTOINCREMENT%'";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
            }
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                foreach (string t in tables)
                {
                    if (t.StartsWith("Sync", StringComparison.Ordinal)) continue;
                    long top;
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "SELECT IFNULL(MAX(seq),0) FROM sqlite_sequence WHERE name=@t";
                        q.Parameters.AddWithValue("@t", t);
                        top = Convert.ToInt64(q.ExecuteScalar());
                    }
                    if (top >= start && top < start + Range) continue; // already in his range
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "DELETE FROM sqlite_sequence WHERE name=@t; INSERT INTO sqlite_sequence(name, seq) VALUES (@t, @s)";
                        q.Parameters.AddWithValue("@t", t);
                        q.Parameters.AddWithValue("@s", start);
                        q.ExecuteNonQuery();
                    }
                }
                tx.Commit();
            }
        }
    }
}
