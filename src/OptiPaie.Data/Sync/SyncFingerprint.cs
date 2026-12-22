using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: a short fingerprint of the data both PCs share, table by table. Two PCs that hold the same records give the
    /// same fingerprint; any difference shows, and <see cref="Rows"/> says which records differ. Nothing here writes.
    /// </summary>
    public static class SyncFingerprint
    {
        /// <summary>The records compared (what an online user works on). Absent tables are skipped.</summary>
        public static readonly string[] Tables =
        {
            "Employees", "EmploymentContracts", "AttendanceRecords", "LeaveRequests", "LeaveOpeningBalances",
            "Loans", "LoanRepayments", "LoanMovements", "Payslips", "PayrollDetails", "PayrollRuns",
            "AssetAssignments", "Assets", "WorkCertificates", "TrainingParticipants", "EmployeeElements"
        };

        /// <summary>Table → hash of all its rows (in key order).</summary>
        public static Dictionary<string, string> Of(SQLiteConnection c)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in Present(c))
            {
                using (var sha = SHA256.Create())
                {
                    foreach (KeyValuePair<string, string> row in Rows(c, t))
                    {
                        byte[] b = Encoding.UTF8.GetBytes(row.Key + "=" + row.Value + "\n");
                        sha.TransformBlock(b, 0, b.Length, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    result[t] = Convert.ToBase64String(sha.Hash).Substring(0, 16);
                }
            }
            return result;
        }

        /// <summary>One text for all tables (what travels).</summary>
        public static string Text(Dictionary<string, string> f) =>
            string.Join(";", f.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + ":" + k.Value));

        public static Dictionary<string, string> Parse(string text)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(text)) return d;
            foreach (string part in text.Split(';'))
            {
                int i = part.IndexOf(':');
                if (i > 0) d[part.Substring(0, i)] = part.Substring(i + 1);
            }
            return d;
        }

        public static IEnumerable<string> Present(SQLiteConnection c)
        {
            var have = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) have.Add(r.GetString(0));
            }
            return Tables.Where(have.Contains);
        }

        /// <summary>Key text → row text, every row of a table, in key order.</summary>
        public static IEnumerable<KeyValuePair<string, string>> Rows(SQLiteConnection c, string table)
        {
            TableShape shape = TableShape.Of(c, table);
            string order = shape.KeyColumns.Count > 0 ? string.Join(",", shape.KeyColumns.Select(k => "\"" + k + "\"")) : "rowid";
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT * FROM " + table + " ORDER BY " + order;
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        var key = new StringBuilder();
                        var row = new StringBuilder();
                        for (int i = 0; i < r.FieldCount; i++)
                        {
                            string name = r.GetName(i);
                            string v = Value(r.GetValue(i));
                            if (shape.KeyColumns.Contains(name, StringComparer.OrdinalIgnoreCase)) key.Append(name).Append('=').Append(v).Append('|');
                            row.Append(v).Append('\u001f');
                        }
                        yield return new KeyValuePair<string, string>(key.ToString(), row.ToString());
                    }
            }
        }

        private static string Value(object o)
        {
            switch (o)
            {
                case null: case DBNull _: return "\u2205";
                case byte[] b: return Convert.ToBase64String(b);
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case float f: return ((double)f).ToString("R", CultureInfo.InvariantCulture);
                case decimal m: return ((double)m).ToString("R", CultureInfo.InvariantCulture);
                case IFormattable x: return x.ToString(null, CultureInfo.InvariantCulture);
                default: return o.ToString();
            }
        }

        /// <summary>What differs between two databases, record by record (one line per record), for the tables given.</summary>
        public static List<string> Differences(SQLiteConnection a, SQLiteConnection b, IEnumerable<string> tables)
        {
            var list = new List<string>();
            foreach (string t in tables)
            {
                Dictionary<string, string> left = Rows(a, t).ToDictionary(r => r.Key, r => r.Value);
                Dictionary<string, string> right = Rows(b, t).ToDictionary(r => r.Key, r => r.Value);
                foreach (KeyValuePair<string, string> r in left)
                {
                    if (!right.TryGetValue(r.Key, out string other)) list.Add(t + " " + r.Key + " : seulement d'un côté (A)");
                    else if (other != r.Value) list.Add(t + " " + r.Key + " : valeurs différentes");
                }
                foreach (string k in right.Keys.Where(k => !left.ContainsKey(k))) list.Add(t + " " + k + " : seulement d'un côté (B)");
            }
            return list;
        }
    }
}
