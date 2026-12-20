using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Interfaces.Repositories;

namespace OptiPaie.Data.Repositories
{
    /// <summary>
    /// 1.67.0: « Supprimer définitivement ». ONE plan of every table that holds anything about an employee drives the
    /// count, the erase and the way back. The rows are kept exactly as SQLite holds them (quote()), so what the bin
    /// puts back is identical to what was there. Works on a plain connection: the administrator's PC uses it too when
    /// an online user deletes somebody.
    /// </summary>
    public static class EmployeeEraser
    {
        private const string P = "(SELECT Id FROM Payslips WHERE EmployeeId = @e)";
        private const string L = "(SELECT Id FROM Loans WHERE EmployeeId = @e)";
        private const string V = "(SELECT Id FROM Evaluations WHERE EmployeeId = @e)";

        /// <summary>Children before parents (the bin is read in the opposite order).</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Plan = new[]
        {
            Of("EvaluationScores",     "EvaluationId IN " + V),
            Of("Evaluations",          "EmployeeId = @e"),
            Of("BehaviorLogs",         "EmployeeId = @e"),
            Of("TrainingParticipants", "EmployeeId = @e"),
            Of("AssetAssignments",     "EmployeeId = @e"),
            Of("ArchiveDocuments",     "PayslipId IN " + P),
            Of("PayslipLeaveDays",     "PayslipId IN " + P),
            Of("PayrollDetails",       "PayslipId IN " + P),
            Of("LoanMovements",        "EmployeeId = @e OR LoanId IN " + L + " OR PayslipId IN " + P),
            Of("LoanRepayments",       "LoanId IN " + L + " OR PayslipId IN " + P),
            Of("Payslips",             "EmployeeId = @e"),
            // A month in which only he was paid disappears with him.
            Of("PayrollRuns",          "Id IN (SELECT RunId FROM Payslips WHERE EmployeeId = @e) " +
                                       "AND NOT EXISTS (SELECT 1 FROM Payslips o WHERE o.RunId = PayrollRuns.Id AND o.EmployeeId <> @e)"),
            Of("Loans",                "EmployeeId = @e"),
            Of("TimeClockDays",        "EmployeeId = @e"),
            Of("TimeClockPunches",     "EXISTS (SELECT 1 FROM TimeClockLinks k WHERE k.EmployeeId = @e AND k.CompanyId = TimeClockPunches.CompanyId " +
                                       "AND k.SourceKey = TimeClockPunches.SourceKey AND k.UserNumber = TimeClockPunches.UserNumber)"),
            Of("TimeClockLinks",       "EmployeeId = @e"),
            Of("AttendanceRecords",    "EmployeeId = @e"),
            Of("LeaveRequests",        "EmployeeId = @e"),
            Of("LeaveOpeningBalances", "EmployeeId = @e"),
            Of("EmploymentContracts",  "EmployeeId = @e"),
            Of("EmployeeContractKinds", "EmployeeId = @e"),
            Of("WorkCertificates",     "EmployeeId = @e"),
            Of("EmployeeElements",     "EmployeeId = @e"),
            Of("AuditLog",             AuditWhere),
            Of("Employees",            "Id = @e"),
        };

        /// <summary>
        /// The journal lines about him: by record, and any line that names him (@n, null when somebody else has the same name).
        /// A few lines carry the employee's or the company's number where the record's is expected: told apart by their words.
        /// </summary>
        private const string AuditWhere =
            "(EntityType IN ('Employee','Salary','ExitEquipment','TimeClockLink') AND EntityId = @e)" +
            " OR (EntityType = 'Contract' AND EntityId IN (SELECT Id FROM EmploymentContracts WHERE EmployeeId = @e))" +
            " OR (EntityType = 'Payslip' AND EntityId IN " + P + ")" +
            " OR (EntityType = 'Evaluation' AND EntityId IN " + V + ")" +
            " OR (EntityType = 'Leave' AND EntityId IN (SELECT Id FROM LeaveRequests WHERE EmployeeId = @e) AND IFNULL(Summary,'') NOT LIKE 'Soldes de congé%')" +
            " OR (EntityType = 'Loan' AND EntityId IN " + L + " AND IFNULL(Summary,'') NOT LIKE 'Prets clotures%')" +
            " OR (EntityType = 'Loan' AND EntityId = @e AND Summary LIKE 'Prets clotures%')" +
            " OR (EntityType = 'Recruitment' AND Summary LIKE '%employé #' || @e)" +
            // « Matériel attribué » is written against the equipment, in the same second as his assignment.
            " OR (EntityType = 'Asset' AND EXISTS (SELECT 1 FROM AssetAssignments a WHERE a.EmployeeId = @e AND a.AssetId = AuditLog.EntityId" +
            "     AND (ABS(julianday(a.CreatedAtUtc) - julianday(AuditLog.CreatedAtUtc)) * 86400 < 5" +
            "          OR NOT EXISTS (SELECT 1 FROM AssetAssignments o WHERE o.AssetId = a.AssetId AND o.EmployeeId <> @e))))" +
            " OR (@n IS NOT NULL AND (instr(IFNULL(Summary,''), @n) > 0 OR instr(IFNULL(OldValue,''), @n) > 0 OR instr(IFNULL(NewValue,''), @n) > 0))";

        private static KeyValuePair<string, string> Of(string table, string where) => new KeyValuePair<string, string>(table, where);

        public static IReadOnlyList<TableRows> Count(IDbConnection c, IDbTransaction tx, long employeeId)
        {
            string name = NameFor(c, tx, employeeId);
            return LivePlan(c, tx).Select(p => new TableRows(p.Key,
                Convert.ToInt64(Scalar(c, tx, "SELECT COUNT(*) FROM " + p.Key + " WHERE " + p.Value, ("@e", employeeId), ("@n", name))))).ToList();
        }

        /// <summary>Erases him. Null content = not asked for.</summary>
        public static IReadOnlyList<TableRows> Erase(IDbConnection c, IDbTransaction tx, long employeeId, string by, DateTime nowUtc, bool keepInBin)
        {
            var done = new List<TableRows>();
            object company = Scalar(c, tx, "SELECT CompanyId FROM Employees WHERE Id = @e", ("@e", employeeId));
            if (company == null) return done;

            string name = NameFor(c, tx, employeeId);
            EmployeeOwned owned = Owned(c, tx, employeeId);
            List<KeyValuePair<string, string>> plan = LivePlan(c, tx);

            // 1. What is his, row by row, BEFORE anything is removed (the conditions read each other's tables).
            var content = new JObject();
            var mine = new Dictionary<string, List<long>>();
            foreach (KeyValuePair<string, string> p in plan)
            {
                List<string> cols = Columns(c, tx, p.Key);
                var rows = new JArray();
                var ids = new List<long>();
                using (IDbCommand q = Command(c, tx, "SELECT rowid," + string.Join(",", cols.Select(x => "quote(" + x + ")")) + " FROM " + p.Key +
                    " WHERE " + (p.Key == "PayrollRuns" ? "Id IN (SELECT RunId FROM Payslips WHERE EmployeeId = @e)" : p.Value) + " ORDER BY rowid", ("@e", employeeId), ("@n", name)))
                using (IDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        ids.Add(r.GetInt64(0));
                        if (keepInBin) rows.Add(new JArray(Enumerable.Range(1, cols.Count).Select(i => r.GetString(i))));
                    }
                mine[p.Key] = p.Key == "PayrollRuns" ? Longs(c, tx, "SELECT rowid FROM PayrollRuns WHERE " + p.Value, ("@e", employeeId)) : ids;
                if (keepInBin && ids.Count > 0) content[p.Key] = new JObject { ["cols"] = new JArray(cols), ["rows"] = rows };
            }

            // 2. Links other records keep to him: the candidate he was hired from, the equipment he holds.
            HashSet<string> tables = Tables(c, tx);
            List<long> candidates = tables.Contains("Candidates")
                ? Longs(c, tx, "SELECT Id FROM Candidates WHERE HiredEmployeeId = @e", ("@e", employeeId)) : new List<long>();
            if (candidates.Count > 0) Run(c, tx, "UPDATE Candidates SET HiredEmployeeId = NULL WHERE HiredEmployeeId = @e", ("@e", employeeId));
            List<long> freed = tables.Contains("Assets")
                ? Longs(c, tx, "SELECT Id FROM Assets WHERE Status = 2 AND IsShared = 0 AND EXISTS (SELECT 1 FROM AssetAssignments a WHERE a.AssetId = Assets.Id " +
                    "AND a.EmployeeId = @e AND a.ReturnedDate IS NULL AND a.IsDeleted = 0) AND NOT EXISTS (SELECT 1 FROM AssetAssignments o WHERE o.AssetId = Assets.Id " +
                    "AND o.EmployeeId <> @e AND o.ReturnedDate IS NULL AND o.IsDeleted = 0)", ("@e", employeeId)) : new List<long>();
            foreach (long a in freed) Run(c, tx, "UPDATE Assets SET Status = 1 WHERE Id = @a", ("@a", a));

            // 3. Erased, children first.
            foreach (KeyValuePair<string, string> p in plan)
            {
                long n = 0;
                foreach (List<long> part in Parts(mine[p.Key]))
                    n += Run(c, tx, "DELETE FROM " + p.Key + " WHERE rowid IN (" + string.Join(",", part) + ")");
                done.Add(new TableRows(p.Key, n));
            }

            if (keepInBin)
            {
                var all = new JObject { ["rows"] = content, ["candidates"] = new JArray(candidates), ["freed"] = new JArray(freed) };
                Run(c, tx, "INSERT INTO EmployeeBin (CompanyId, EmployeeId, Name, Counts, Content, DeletedBy, DeletedAtUtc) VALUES (@c,@e,@name,@counts,@content,@by,@at)",
                    ("@c", company), ("@e", employeeId), ("@name", owned.Name), ("@counts", JsonConvert.SerializeObject(owned)),
                    ("@content", Pack(all.ToString(Formatting.None))), ("@by", by), ("@at", nowUtc.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture)));
            }
            return done;
        }

        public static EmployeeOwned Owned(IDbConnection c, IDbTransaction tx, long employeeId)
        {
            HashSet<string> tables = Tables(c, tx);
            int N(string table, string where) => !tables.Contains(table) ? 0
                : Convert.ToInt32(Scalar(c, tx, "SELECT COUNT(*) FROM " + table + " WHERE EmployeeId = @e AND " + where, ("@e", employeeId)));
            var o = new EmployeeOwned
            {
                EmployeeId = employeeId,
                Name = Convert.ToString(Scalar(c, tx, "SELECT TRIM(IFNULL(LastNameFr,'') || ' ' || IFNULL(FirstNameFr,'')) FROM Employees WHERE Id = @e", ("@e", employeeId))),
                Contracts = N("EmploymentContracts", "IsDeleted = 0"),
                Payslips = N("Payslips", "Status = 1"),
                AttendanceDays = N("AttendanceRecords", "IsDeleted = 0"),
                LeaveRequests = N("LeaveRequests", "IsDeleted = 0"),
                Loans = N("Loans", "IsDeleted = 0"),
                Advances = N("Loans", "IsDeleted = 0 AND Type = 2"),
                Certificates = N("WorkCertificates", "IsDeleted = 0"),
                Assets = N("AssetAssignments", "IsDeleted = 0"),
                Evaluations = N("Evaluations", "IsDeleted = 0"),
                Trainings = N("TrainingParticipants", "IsDeleted = 0")
            };
            if (!tables.Contains("Payslips")) return o;
            using (IDbCommand q = Command(c, tx, "SELECT DISTINCT r.PeriodYear, r.PeriodMonth FROM Payslips p JOIN PayrollRuns r ON r.Id = p.RunId " +
                "WHERE p.EmployeeId = @e AND p.Status = 1 ORDER BY 1, 2", ("@e", employeeId)))
            using (IDataReader r = q.ExecuteReader())
                while (r.Read()) o.PaidMonths.Add(new DateTime(Convert.ToInt32(r.GetValue(0)), Convert.ToInt32(r.GetValue(1)), 1));
            return o;
        }

        // ------------------------------------------------------------------ the way back

        public static JObject Content(IDbConnection c, IDbTransaction tx, long binId)
        {
            object blob = Scalar(c, tx, "SELECT Content FROM EmployeeBin WHERE Id = @b", ("@b", binId));
            return blob is byte[] b ? JObject.Parse(Unpack(b)) : null;
        }

        public static BinRestoreProblem Restore(IDbConnection c, IDbTransaction tx, long binId)
        {
            JObject all = Content(c, tx, binId);
            if (all == null) return BinRestoreProblem.NotFound;
            if (Convert.ToInt64(Scalar(c, tx, "SELECT COUNT(*) FROM Companies WHERE IsDeleted = 0 AND Id = (SELECT CompanyId FROM EmployeeBin WHERE Id = @b)", ("@b", binId))) == 0)
                return BinRestoreProblem.CompanyGone;

            long employeeId = Convert.ToInt64(Scalar(c, tx, "SELECT EmployeeId FROM EmployeeBin WHERE Id = @b", ("@b", binId)));
            string day = Convert.ToString(Scalar(c, tx, "SELECT DeletedAtUtc FROM EmployeeBin WHERE Id = @b", ("@b", binId))).Substring(0, 10);
            var content = (JObject)all["rows"];
            HashSet<string> tables = Tables(c, tx);
            var runs = new Dictionary<string, string>(); // a month paid again meanwhile has another number

            // Parents first. A table this version no longer has is left out; so is a column.
            List<string> order = Plan.Select(p => p.Key).Concat(content.Properties().Select(p => p.Name)).Distinct().Reverse().ToList();
            order.Remove("Employees"); order.Insert(0, "Employees");
            foreach (string table in order.Where(t => content[t] != null && tables.Contains(t)))
            {
                var cols = content[table]["cols"].Select(x => (string)x).ToList();
                var live = new HashSet<string>(Columns(c, tx, table), StringComparer.OrdinalIgnoreCase);
                foreach (JToken row in (JArray)content[table]["rows"])
                {
                    var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < cols.Count; i++) if (live.Contains(cols[i])) v[cols[i]] = (string)row[i];

                    string verb = "INSERT INTO ";
                    if (table == "PayrollRuns")
                    {
                        // Every month he was paid in is kept with him; it is put back only when it is no longer there.
                        object now = Scalar(c, tx, "SELECT Id FROM PayrollRuns WHERE CompanyId = " + v["CompanyId"] + " AND PeriodYear = " + v["PeriodYear"] + " AND PeriodMonth = " + v["PeriodMonth"]);
                        if (now != null) { runs[v["Id"]] = Convert.ToString(now, CultureInfo.InvariantCulture); continue; }
                    }
                    else if (table == "Payslips" && runs.TryGetValue(v["RunId"], out string run)) v["RunId"] = run;
                    else if (table == "TimeClockPunches") verb = "INSERT OR IGNORE INTO "; // read again from the device meanwhile
                    else if (table == "TimeClockLinks")
                    {
                        string same = " WHERE CompanyId = " + v["CompanyId"] + " AND SourceKey = " + v["SourceKey"] + " AND UserNumber = " + v["UserNumber"];
                        if (Convert.ToInt64(Scalar(c, tx, "SELECT COUNT(*) FROM TimeClockLinks" + same + " AND EmployeeId IS NOT NULL")) > 0) continue; // given to somebody else
                        Run(c, tx, "DELETE FROM TimeClockLinks" + same);
                    }
                    else if (table == "AssetAssignments" && v["ReturnedDate"] == "NULL" && v["IsDeleted"] == "0" &&
                        Convert.ToInt64(Scalar(c, tx, "SELECT COUNT(*) FROM Assets a JOIN AssetAssignments o ON o.AssetId = a.Id WHERE a.Id = " + v["AssetId"] +
                            " AND a.IsShared = 0 AND o.ReturnedDate IS NULL AND o.IsDeleted = 0")) > 0)
                        v["ReturnedDate"] = "'" + day + " 00:00:00'"; // somebody else holds it now: his own ended the day he was erased

                    using (IDbCommand q = Command(c, tx, null))
                    {
                        var values = new List<string>();
                        foreach (string s in v.Values)
                        {
                            if (!s.StartsWith("X'", StringComparison.Ordinal)) { values.Add(s); continue; }
                            IDbDataParameter blob = q.CreateParameter(); // a logo or a PDF is too long for the text of an order
                            blob.ParameterName = "@x" + values.Count;
                            blob.Value = Bytes(s);
                            q.Parameters.Add(blob);
                            values.Add(blob.ParameterName);
                        }
                        q.CommandText = verb + table + " (" + string.Join(",", v.Keys) + ") VALUES (" + string.Join(",", values) + ")";
                        q.ExecuteNonQuery();
                    }
                }
            }

            foreach (long id in all["candidates"].Select(x => (long)x))
                Run(c, tx, "UPDATE Candidates SET HiredEmployeeId = @e WHERE Id = @i AND HiredEmployeeId IS NULL", ("@e", employeeId), ("@i", id));
            foreach (long id in all["freed"].Select(x => (long)x))
                Run(c, tx, "UPDATE Assets SET Status = 2 WHERE Id = @i AND Status = 1 AND EXISTS (SELECT 1 FROM AssetAssignments a WHERE a.AssetId = Assets.Id " +
                    "AND a.EmployeeId = @e AND a.ReturnedDate IS NULL AND a.IsDeleted = 0)", ("@i", id), ("@e", employeeId));
            Run(c, tx, "DELETE FROM EmployeeBin WHERE Id = @b", ("@b", binId));
            return BinRestoreProblem.None;
        }

        // ------------------------------------------------------------------ small things

        /// <summary>The plan for THIS database: the tables it has, plus any table with an EmployeeId the plan does not name.</summary>
        private static List<KeyValuePair<string, string>> LivePlan(IDbConnection c, IDbTransaction tx)
        {
            HashSet<string> tables = Tables(c, tx);
            var named = new HashSet<string>(Plan.Select(p => p.Key), StringComparer.OrdinalIgnoreCase) { "EmployeeBin" };
            return tables.Where(t => !named.Contains(t) && Columns(c, tx, t).Contains("EmployeeId", StringComparer.OrdinalIgnoreCase))
                .OrderBy(t => t).Select(t => Of(t, "EmployeeId = @e"))
                .Concat(Plan.Where(p => tables.Contains(p.Key))).ToList();
        }

        /// <summary>His « LAST First » as the journal writes it, or null when another employee has the same name.</summary>
        private static string NameFor(IDbConnection c, IDbTransaction tx, long employeeId)
        {
            const string N = "TRIM(IFNULL(LastNameFr,'') || ' ' || IFNULL(FirstNameFr,''))";
            string name = Convert.ToString(Scalar(c, tx, "SELECT " + N + " FROM Employees WHERE Id = @e", ("@e", employeeId)));
            if (name.Length < 4) return null;
            return Convert.ToInt64(Scalar(c, tx, "SELECT COUNT(*) FROM Employees WHERE Id <> @e AND instr(" + N + ", @n) > 0", ("@e", employeeId), ("@n", name))) == 0 ? name : null;
        }

        private static HashSet<string> Tables(IDbConnection c, IDbTransaction tx)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (IDbCommand q = Command(c, tx, "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'"))
            using (IDataReader r = q.ExecuteReader()) while (r.Read()) set.Add(r.GetString(0));
            return set;
        }

        private static List<string> Columns(IDbConnection c, IDbTransaction tx, string table)
        {
            var list = new List<string>();
            using (IDbCommand q = Command(c, tx, "PRAGMA table_info(" + table + ")"))
            using (IDataReader r = q.ExecuteReader()) while (r.Read()) list.Add(Convert.ToString(r.GetValue(1)));
            return list;
        }

        private static List<long> Longs(IDbConnection c, IDbTransaction tx, string sql, params (string, object)[] args)
        {
            var list = new List<long>();
            using (IDbCommand q = Command(c, tx, sql, args))
            using (IDataReader r = q.ExecuteReader()) while (r.Read()) list.Add(r.GetInt64(0));
            return list;
        }

        private static IEnumerable<List<long>> Parts(List<long> ids)
        {
            for (int i = 0; i < ids.Count; i += 500) yield return ids.GetRange(i, Math.Min(500, ids.Count - i));
        }

        private static IDbCommand Command(IDbConnection c, IDbTransaction tx, string sql, params (string Name, object Value)[] args)
        {
            IDbCommand q = c.CreateCommand();
            q.Transaction = tx;
            q.CommandText = sql;
            foreach ((string name, object value) in args)
            {
                IDbDataParameter p = q.CreateParameter();
                p.ParameterName = name;
                p.Value = value ?? DBNull.Value;
                q.Parameters.Add(p);
            }
            return q;
        }

        private static int Run(IDbConnection c, IDbTransaction tx, string sql, params (string, object)[] args)
        {
            using (IDbCommand q = Command(c, tx, sql, args)) return q.ExecuteNonQuery();
        }

        private static object Scalar(IDbConnection c, IDbTransaction tx, string sql, params (string, object)[] args)
        {
            using (IDbCommand q = Command(c, tx, sql, args))
            {
                object v = q.ExecuteScalar();
                return v == DBNull.Value ? null : v;
            }
        }

        private static byte[] Pack(string text)
        {
            using (var to = new MemoryStream())
            {
                using (var z = new GZipStream(to, CompressionLevel.Optimal))
                {
                    byte[] b = Encoding.UTF8.GetBytes(text);
                    z.Write(b, 0, b.Length);
                }
                return to.ToArray();
            }
        }

        private static string Unpack(byte[] b)
        {
            using (var z = new GZipStream(new MemoryStream(b), CompressionMode.Decompress))
            using (var r = new StreamReader(z, Encoding.UTF8)) return r.ReadToEnd();
        }

        private static byte[] Bytes(string literal)
        {
            var b = new byte[(literal.Length - 3) / 2];
            for (int i = 0; i < b.Length; i++) b[i] = byte.Parse(literal.Substring(2 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return b;
        }
    }
}
