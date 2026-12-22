using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>What « Réparer » found and did.</summary>
    public sealed class RepairReport
    {
        /// <summary>Records that now hold the office's values (they differed, or were missing here).</summary>
        public List<string> Fixed { get; } = new List<string>();
        /// <summary>Records his own unconfirmed saves still hold: left as he typed them, they settle when the office answers.</summary>
        public List<string> KeptMine { get; } = new List<string>();
        /// <summary>Records only on this PC: never deleted, listed for a person to look at.</summary>
        public List<string> OnlyHere { get; } = new List<string>();
        /// <summary>Those records in full (table, row): « Réparer » sends them to the office as new saves.</summary>
        public List<KeyValuePair<string, JObject>> OnlyHereRows { get; } = new List<KeyValuePair<string, JObject>>();
        public int Differences => Fixed.Count + KeptMine.Count + OnlyHere.Count;
    }

    /// <summary>
    /// 1.68.0: mends an online user's PC against the office's copy of his role, record by record. Never a whole copy laid
    /// over his: a record that differs takes the office's values unless one of his own saves not yet confirmed holds it,
    /// and a record only he has is never deleted — it is listed. Nothing on the office's side is touched.
    /// </summary>
    public static class SyncRepair
    {
        public static RepairReport Mend(SQLiteConnection mine, string officeCopy, IEnumerable<string> tables = null)
        {
            var report = new RepairReport();
            HashSet<string> held = ChangeLog.Unconfirmed(mine);
            using (var office = new SQLiteConnection("Data Source=" + officeCopy + ";Version=3;Pooling=False;Read Only=True;"))
            {
                office.Open();
                List<string> list = (tables ?? SyncFingerprint.Present(mine)).Where(t => SyncFingerprint.Present(office).Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
                using (SQLiteTransaction tx = mine.BeginTransaction())
                {
                    OfficeApply.Exec(mine, tx, "PRAGMA defer_foreign_keys=ON");
                    foreach (string t in list)
                    {
                        TableShape shape = TableShape.Of(mine, t);
                        if (shape.KeyColumns.Count == 0) continue;
                        Dictionary<string, JObject> here = All(mine, tx, shape), there = All(office, null, shape);
                        var columns = new HashSet<string>(shape.Columns, StringComparer.OrdinalIgnoreCase);
                        foreach (KeyValuePair<string, JObject> o in there)
                        {
                            bool exists = here.TryGetValue(o.Key, out JObject h);
                            if (exists && Same(h, o.Value)) continue;
                            string line = SyncWords(t) + " " + o.Key;
                            if (held.Any(x => x.StartsWith(t + "|" + o.Key + "|", StringComparison.Ordinal))) { report.KeptMine.Add(line); continue; }
                            Upsert(mine, tx, shape, new JObject(o.Value.Properties().Where(p => columns.Contains(p.Name))));
                            report.Fixed.Add(line);
                        }
                        foreach (string k in here.Keys.Where(k => !there.ContainsKey(k)))
                        {
                            report.OnlyHere.Add(SyncWords(t) + " " + k);
                            if (!held.Any(x => x.StartsWith(t + "|" + k + "|", StringComparison.Ordinal)))
                                report.OnlyHereRows.Add(new KeyValuePair<string, JObject>(t, here[k]));
                        }
                    }
                    tx.Commit();
                }
            }
            return report;
        }

        private static string SyncWords(string table) => table;

        private static bool Same(JObject a, JObject b) =>
            b.Properties().All(p => a[p.Name] == null || SyncValues.Same(a[p.Name], p.Value));

        private static Dictionary<string, JObject> All(SQLiteConnection c, SQLiteTransaction tx, TableShape shape)
        {
            var d = new Dictionary<string, JObject>(StringComparer.Ordinal);
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT * FROM " + shape.Name;
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        JObject row = OfficeApply.Row(r);
                        d[SyncValues.KeyText(OfficeApply.KeyOf(shape, row))] = row;
                    }
            }
            return d;
        }

        private static void Upsert(SQLiteConnection c, SQLiteTransaction tx, TableShape shape, JObject row)
        {
            var cols = row.Properties().ToList();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT INTO " + shape.Name + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                    + string.Join(",", cols.Select((p, i) => "@p" + i)) + ") ON CONFLICT DO UPDATE SET "
                    + string.Join(",", cols.Where(p => !shape.KeyColumns.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).Select(p => "\"" + p.Name + "\"=excluded.\"" + p.Name + "\""));
                for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@p" + i, SyncValues.ToDb(cols[i].Value));
                q.ExecuteNonQuery();
            }
        }
    }
}
