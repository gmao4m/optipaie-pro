using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.54.0, for the advertisement: what each role has on its own PC. Builds the very copy an online user receives,
    /// for each of the five roles, from a COPY of a real database (ROLE_PROOF_DB), and looks for every pay amount of
    /// that database inside it: cell by cell, and byte by byte in the file itself. Writes ROLE_PROOF_OUT.
    /// </summary>
    [TestFixture, Explicit("Proof run on a database copy: ROLE_PROOF_DB, ROLE_PROOF_OUT.")]
    public sealed class OnlineRoleProof
    {
        private static readonly string[] Sections =
        {
            "dashboard", "companies", "employees", "payroll", "cnas", "attestations", "contracts", "attendance", "leave", "loans",
            "loansreport", "ats", "performance", "training", "assets", "work_certificate", "archive", "reports", "settings"
        };

        // Where a salary lives: base pay, contract pay, pay elements, payslip lines and totals, the archived payslip.
        private static readonly string[] Salary =
        {
            "Employees.BaseSalary", "EmploymentContracts.BaseSalary", "EmployeeElements.Amount", "EmployeeElements.UnitPrice",
            "PayrollDetails.Amount", "PayrollDetails.Base", "PayrollDetails.UnitPrice", "Payslips.SalaireBrut", "Payslips.BaseCotisable",
            "Payslips.BaseImposable", "Payslips.IrgBrut", "Payslips.NetSalaire", "PayrollElements.DefaultAmount", "PayrollElements.DefaultUnitPrice"
        };

        private static readonly string[] Advances = { "Loans.Principal", "Loans.MonthlyInstallment", "LoanRepayments.Amount", "LoanMovements.Amount" };

        [Test]
        public void What_each_role_has_on_its_PC()
        {
            string source = Environment.GetEnvironmentVariable("ROLE_PROOF_DB"), output = Environment.GetEnvironmentVariable("ROLE_PROOF_OUT");
            Assert.That(File.Exists(source), "ROLE_PROOF_DB");
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-roles-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string db = Path.Combine(dir, "source.db");
            using (var from = new SQLiteConnection("Data Source=" + source + ";Version=3;Read Only=True;Pooling=False;"))
            using (var to = new SQLiteConnection("Data Source=" + db + ";Version=3;Pooling=False;"))
            {
                from.Open(); to.Open();
                from.BackupDatabase(to, "main", "main", -1, null, 0);
            }
            // Every pay amount becomes a unique marker (9 700 0xx.37): found in a file, it can only be that pay amount.
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;Pooling=False;"))
            {
                c.Open();
                int k = 0;
                foreach (string tc in Salary)
                {
                    string[] p = tc.Split('.');
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.CommandText = "UPDATE " + p[0] + " SET " + p[1] + " = CAST(9700000 + rowid * 31 + " + (k++) + " AS TEXT) || '.37' WHERE " + p[1] + " IS NOT NULL AND CAST(" + p[1] + " AS REAL) <> 0";
                        try { q.ExecuteNonQuery(); } catch (SQLiteException) { }
                    }
                }
            }
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(db);

            Dictionary<string, decimal> pay = Amounts(db, Salary), advances = Amounts(db, Advances);
            var text = new StringBuilder();
            text.AppendLine("OptiPaie PRO 1.54.0 — what an online user's PC holds, per role. " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            text.AppendLine("Source: a copy of a real database, every pay amount replaced by a unique marker. " + pay.Count + " markers searched (" + string.Join(", ", Salary) + ").");
            text.AppendLine();
            int readOnly = 0;
            var table = new List<string> { "| Role | Sections it opens | Pay amounts on its PC | Advance/loan amounts on its PC |", "|---|---|---|---|" };

            foreach (UserRole role in new[] { UserRole.Admin, UserRole.Hr, UserRole.Payroll, UserRole.Accountant, UserRole.ReadOnly })
            {
                string copy = Path.Combine(dir, role + ".db");
                ReplicaCopy.Create(factory, copy, role, true);
                string[] opens = Sections.Where(s => AccessPolicy.CanOpen(role, s)).ToArray();
                Dictionary<string, int> payCells = Cells(copy, pay.Values), advanceCells = Cells(copy, advances.Values);
                byte[] bytes = File.ReadAllBytes(copy);
                string ascii = Encoding.ASCII.GetString(bytes), wide = Encoding.Unicode.GetString(bytes);
                List<string> inFile = pay.Keys.Where(k => k.Length >= 4 && (ascii.Contains(k) || wide.Contains(k))).ToList();
                long free;
                using (var c = new SQLiteConnection("Data Source=" + copy + ";Version=3;Pooling=False;"))
                {
                    c.Open();
                    using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "PRAGMA freelist_count"; free = Convert.ToInt64(q.ExecuteScalar()); }
                }
                bool salary = Salary.Any(col => payCells.ContainsKey(col));
                text.AppendLine("== " + Label(role) + " (file " + bytes.Length + " bytes, free pages " + free + ")");
                text.AppendLine("   opens: " + string.Join(", ", opens));
                text.AppendLine("   pay amounts, cell by cell: " + (payCells.Count == 0 ? "none" : string.Join(", ", payCells.Select(p => p.Key + "=" + p.Value))));
                text.AppendLine("   pay amounts found as text in the file bytes: " + inFile.Count + " of " + pay.Count + (inFile.Count > 0 ? " (" + string.Join(" ", inFile.Take(12)) + ")" : string.Empty));
                text.AppendLine("   advance/loan amounts, cell by cell: " + (advanceCells.Count == 0 ? "none" : string.Join(", ", advanceCells.Select(p => p.Key + "=" + p.Value))));
                text.AppendLine();
                table.Add("| " + Label(role) + " | " + string.Join(", ", opens) + " | " + (salary ? "YES" : "NO") + " | " + (Advances.Any(advanceCells.ContainsKey) ? "YES" : "NO") + " |");

                if (role == UserRole.ReadOnly)
                {
                    readOnly = (salary ? 1 : 0) + inFile.Count(k => !advances.ContainsKey(k)) + (int)free;
                    foreach (string k in inFile.Where(k => !advances.ContainsKey(k)))
                    {
                        int at = ascii.IndexOf(k, StringComparison.Ordinal);
                        if (at < 0) continue;
                        string around = new string(ascii.Substring(Math.Max(0, at - 120), Math.Min(260, ascii.Length - Math.Max(0, at - 120))).Select(ch => ch < 32 || ch > 126 ? '.' : ch).ToArray());
                        text.AppendLine("   « " + k + " » found in: " + around);
                    }
                }
            }
            text.AppendLine(string.Join(Environment.NewLine, table));
            File.WriteAllText(output, text.ToString(), new UTF8Encoding(false));
            TestContext.WriteLine(text.ToString());
            SQLiteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch (IOException) { }
            Assert.That(readOnly, Is.Zero, "a read-only PC holds no salary amount");
        }

        private static string Label(UserRole r) =>
            r == UserRole.Admin ? "Administrateur" : r == UserRole.Payroll ? "Paie" : r == UserRole.Accountant ? "Comptable" : r == UserRole.ReadOnly ? "Lecture seule" : "RH";

        /// <summary>Distinct non-zero amounts of those columns, keyed by the text stored.</summary>
        private static Dictionary<string, decimal> Amounts(string db, IEnumerable<string> columns)
        {
            var all = new Dictionary<string, decimal>();
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;Pooling=False;"))
            {
                c.Open();
                foreach (string tc in columns)
                {
                    string[] p = tc.Split('.');
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.CommandText = "SELECT DISTINCT CAST(" + p[1] + " AS TEXT) FROM " + p[0] + " WHERE " + p[1] + " IS NOT NULL";
                        try
                        {
                            using (SQLiteDataReader r = q.ExecuteReader())
                                while (r.Read())
                                    if (decimal.TryParse(r.GetString(0), NumberStyles.Any, CultureInfo.InvariantCulture, out decimal v) && v >= 100m) all[r.GetString(0)] = v;
                        }
                        catch (SQLiteException) { } // a table this database does not have
                    }
                }
            }
            return all;
        }

        /// <summary>Every cell of every table equal to one of these amounts, by table.column.</summary>
        private static Dictionary<string, int> Cells(string db, IEnumerable<decimal> values)
        {
            var set = new HashSet<decimal>(values);
            var hits = new Dictionary<string, int>();
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;Pooling=False;"))
            {
                c.Open();
                var tables = new List<string>();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                    using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                }
                foreach (string t in tables)
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.CommandText = "SELECT * FROM \"" + t + "\"";
                        using (SQLiteDataReader r = q.ExecuteReader())
                            while (r.Read())
                                for (int i = 0; i < r.FieldCount; i++)
                                {
                                    if (r.IsDBNull(i) || r.GetName(i) == "Id" || r.GetName(i).EndsWith("Id")) continue;
                                    string s = Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);
                                    if (s.Length > 40 || !decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal v) || !set.Contains(v)) continue;
                                    string key = t + "." + r.GetName(i);
                                    hits[key] = hits.TryGetValue(key, out int n) ? n + 1 : 1;
                                }
                    }
            }
            return hits;
        }
    }
}
