using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>1.68.0: the months whose payroll a save writes (company, year, month) — what the month lease guards.</summary>
    public static class SyncMonths
    {
        /// <param name="number">Turns a record number as written in the save into this PC's number (the office maps an
        /// online user's temporary numbers). Null = the numbers are this PC's own.</param>
        public static List<long[]> Of(SQLiteConnection c, SQLiteTransaction tx, IEnumerable<RowOp> ops, Func<string, long, long> number = null)
        {
            Func<string, long, long> n = number ?? ((t, id) => id);
            var runs = new HashSet<long>();
            var list = new List<long[]>();
            foreach (RowOp op in ops)
            {
                if (op.Table == "PayrollRuns" && op.Fields["PeriodYear"] != null && op.Fields["PeriodMonth"] != null)
                    list.Add(new[] { Long(op.Fields["CompanyId"] ?? op.Base["CompanyId"]) ?? 0, Long(op.Fields["PeriodYear"]).Value, Long(op.Fields["PeriodMonth"]).Value });
                else if (op.Table == "PayrollRuns" && Long(op.Key["Id"]).HasValue) runs.Add(n("PayrollRuns", Long(op.Key["Id"]).Value));
                else if (op.Table == "Payslips" || op.Table == "PayrollDetails" || op.Table == "PayslipLeaveDays")
                {
                    // A payslip points to its month by RunId; its lines and leave days point to the payslip.
                    long? run = op.Table == "Payslips" ? Long(op.Fields["RunId"] ?? op.Base["RunId"]) : null;
                    if (run.HasValue) runs.Add(n("PayrollRuns", run.Value));
                    else
                    {
                        long? slip = op.Table == "Payslips" ? Long(op.Key["Id"]) : Long(op.Fields["PayslipId"] ?? op.Base["PayslipId"]);
                        if (slip.HasValue)
                            foreach (long r in Scalar(c, tx, "SELECT RunId FROM Payslips WHERE Id=@id", n("Payslips", slip.Value))) runs.Add(r);
                    }
                }
            }
            foreach (long run in runs)
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT CompanyId, PeriodYear, PeriodMonth FROM PayrollRuns WHERE Id=@id";
                    q.Parameters.AddWithValue("@id", run);
                    using (SQLiteDataReader r = q.ExecuteReader())
                        if (r.Read()) list.Add(new[] { r.GetInt64(0), r.GetInt64(1), r.GetInt64(2) });
                }
            return list.GroupBy(p => p[0] + ":" + p[1] + ":" + p[2]).Select(g => g.First()).ToList();
        }

        private static long? Long(JToken t) =>
            t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Float) ? (long?)Convert.ToInt64(((JValue)t).Value) : null;

        private static IEnumerable<long> Scalar(SQLiteConnection c, SQLiteTransaction tx, string sql, long id)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = sql;
                q.Parameters.AddWithValue("@id", id);
                object o = q.ExecuteScalar();
                if (o != null && o != DBNull.Value) yield return Convert.ToInt64(o);
            }
        }
    }
}
