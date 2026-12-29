using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: the online user's PC takes what comes from the office. The office's data is the truth, EXCEPT where his
    /// own saves have not been confirmed yet: those stay on his screen until the office has them (then the office's answer
    /// — taken, refused, or waiting for the administrator — settles them). Nothing here deletes a row because it is missing
    /// somewhere: only a delete written by the office does.
    /// </summary>
    public static class MemberApply
    {
        public sealed class Counts
        {
            public int Applied, KeptMine, NotHere;
        }

        /// <summary>One save of the office (already cut to what his role may see). Applied once: a second time does nothing.</summary>
        public static Counts Data(SQLiteConnection c, SyncSave save)
        {
            var n = new Counts();
            if (OfficeApply.WasApplied(c, save.SaveId, out _)) return n;
            HashSet<string> mine = ChangeLog.Unconfirmed(c);
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                OfficeApply.Exec(c, tx, "PRAGMA defer_foreign_keys=ON");
                foreach (RowOp op in save.Ops)
                {
                    TableShape shape = TableShape.Of(c, op.Table);
                    string row = op.Table + "|" + op.EntityId + "|";
                    JObject here = OfficeApply.Read(c, tx, shape, op.Key);
                    if (op.Op == "delete")
                    {
                        if (mine.Any(x => x.StartsWith(row, StringComparison.Ordinal))) { n.KeptMine++; continue; }
                        if (here == null) continue;
                        using (SQLiteCommand q = c.CreateCommand())
                        {
                            q.Transaction = tx;
                            q.CommandText = "DELETE FROM " + op.Table + " WHERE " + OfficeApply.Where(shape, q, op.Key);
                            q.ExecuteNonQuery();
                        }
                        n.Applied++;
                        continue;
                    }
                    if (here == null)
                    {
                        if (mine.Contains(row + "*")) { n.KeptMine++; continue; } // he deleted it: the office has not answered yet
                        if (op.Op == "update") { n.NotHere++; continue; }        // nothing to change here (the check of the copy says it)
                        if (!Insert(c, tx, op)) { n.NotHere++; continue; }
                        n.Applied++;
                        continue;
                    }
                    var set = op.Fields.Properties()
                        .Where(p => !shape.KeyColumns.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                        .Where(p => !mine.Contains(row + p.Name) && !SyncValues.Same(here[p.Name], p.Value)).ToList();
                    if (op.Fields.Properties().Any(p => mine.Contains(row + p.Name))) n.KeptMine++;
                    if (set.Count == 0) continue;
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "UPDATE " + op.Table + " SET " + string.Join(",", set.Select((p, i) => "\"" + p.Name + "\"=@v" + i))
                            + " WHERE " + OfficeApply.Where(shape, q, op.Key);
                        for (int i = 0; i < set.Count; i++) q.Parameters.AddWithValue("@v" + i, SyncValues.ToDb(set[i].Value));
                        q.ExecuteNonQuery();
                    }
                    n.Applied++;
                }
                Mark(c, tx, save.SaveId, save.ServerSeq, "office");
                tx.Commit();
            }
            return n;
        }

        private static bool Insert(SQLiteConnection c, SQLiteTransaction tx, RowOp op)
        {
            var cols = op.Fields.Properties().ToList();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT OR IGNORE INTO " + op.Table + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                    + string.Join(",", cols.Select((p, i) => "@p" + i)) + ")";
                for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@p" + i, SyncValues.ToDb(cols[i].Value));
                // Ignored = the same thing exists here under his own number, not confirmed yet: the office's answer settles it.
                return q.ExecuteNonQuery() == 1;
            }
        }

        /// <summary>
        /// The office's answer about one of his saves. Taken: his temporary numbers become the final ones. Refused: the
        /// rows it touched become what the office has (a row the office does not have, created by that refused save, goes).
        /// Waiting for the administrator: it stays his, on his screen, marked so.
        /// </summary>
        public static void Result(SQLiteConnection c, string saveId, ApplyOutcome outcome, JObject idMap, JArray correction, string reason, long? seq)
        {
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                OfficeApply.Exec(c, tx, "PRAGMA defer_foreign_keys=ON");
                switch (outcome)
                {
                    case ApplyOutcome.Applied:
                    case ApplyOutcome.Duplicate:
                        if (idMap != null)
                            foreach (JProperty t in idMap.Properties())
                                foreach (JProperty kv in ((JObject)t.Value).Properties())
                                    Renumber(c, tx, t.Name, long.Parse(kv.Name, CultureInfo.InvariantCulture), (long)kv.Value);
                        ChangeLog.SetState(c, tx, saveId, ChangeLog.Acked, seq);
                        Correct(c, tx, correction); // what the office kept differently from what he wrote
                        break;
                    case ApplyOutcome.Refused:
                        ChangeLog.SetState(c, tx, saveId, ChangeLog.Refused, seq, reason);
                        Correct(c, tx, correction);
                        break;
                    case ApplyOutcome.Decision:
                        ChangeLog.SetState(c, tx, saveId, ChangeLog.Decision, seq);
                        break;
                }
                tx.Commit();
            }
        }

        private static void Correct(SQLiteConnection c, SQLiteTransaction tx, JArray correction)
        {
            if (correction == null) return;
            HashSet<string> mine = Unconfirmed(c, tx);
            foreach (JObject item in correction.OfType<JObject>())
            {
                string table = (string)item["t"];
                TableShape shape = TableShape.Of(c, table);
                JObject key = (JObject)item["k"];
                string row = table + "|" + SyncValues.KeyText(key) + "|";
                if (mine.Any(x => x.StartsWith(row, StringComparison.Ordinal))) continue; // another save of his still holds it
                JObject theirs = item["row"] as JObject;
                if (theirs == null)
                {
                    // Created by the refused save, not at the office: the office says so in writing, so it goes.
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "DELETE FROM " + table + " WHERE " + OfficeApply.Where(shape, q, key);
                        q.ExecuteNonQuery();
                    }
                    continue;
                }
                var cols = theirs.Properties().ToList();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "INSERT INTO " + table + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                        + string.Join(",", cols.Select((p, i) => "@p" + i)) + ") ON CONFLICT DO UPDATE SET "
                        + string.Join(",", cols.Where(p => !shape.KeyColumns.Contains(p.Name)).Select(p => "\"" + p.Name + "\"=excluded.\"" + p.Name + "\""));
                    for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@p" + i, SyncValues.ToDb(cols[i].Value));
                    q.ExecuteNonQuery();
                }
            }
        }

        private static HashSet<string> Unconfirmed(SQLiteConnection c, SQLiteTransaction tx)
        {
            // Same as ChangeLog.Unconfirmed, inside the open transaction.
            var set = new HashSet<string>(StringComparer.Ordinal);
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT EntityType, EntityId, Operation, ChangedFields FROM SyncChanges WHERE State IN ('pending','sent','decision')";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        string row = r.GetString(0) + "|" + r.GetString(1) + "|";
                        if (r.GetString(2) != "update") set.Add(row + "*");
                        foreach (JProperty p in JObject.Parse(r.GetString(3)).Properties()) set.Add(row + p.Name);
                    }
            }
            return set;
        }

        /// <summary>
        /// A record of his gets its final number: the row, everything that points to it, and his saves not confirmed yet.
        /// If the office's copy of it arrived first, his is the same record: what pointed to his now points to that one.
        /// </summary>
        public static void Renumber(SQLiteConnection c, SQLiteTransaction tx, string table, long temp, long final)
        {
            if (temp == final) return;
            if (string.Equals(table, "Employees", StringComparison.OrdinalIgnoreCase))
                using (SQLiteCommand q = c.CreateCommand())
                {
                    // 1.69.0: his « à vérifier » note follows his new number (the office's own note, if any, stays).
                    q.Transaction = tx;
                    q.CommandText = "UPDATE OR IGNORE AppSettings SET SettingKey=@f WHERE SettingKey=@t; DELETE FROM AppSettings WHERE SettingKey=@t";
                    q.Parameters.AddWithValue("@f", OfficeApply.ToCheckPrefix + final.ToString(CultureInfo.InvariantCulture));
                    q.Parameters.AddWithValue("@t", OfficeApply.ToCheckPrefix + temp.ToString(CultureInfo.InvariantCulture));
                    q.ExecuteNonQuery();
                }
            TableShape shape = TableShape.Of(c, table);
            if (!shape.HasIntegerKey) return;
            string keyCol = shape.KeyColumns[0];
            bool finalHere, tempHere;
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT (SELECT COUNT(*) FROM " + table + " WHERE \"" + keyCol + "\"=@f), (SELECT COUNT(*) FROM " + table + " WHERE \"" + keyCol + "\"=@t)";
                q.Parameters.AddWithValue("@f", final);
                q.Parameters.AddWithValue("@t", temp);
                using (SQLiteDataReader r = q.ExecuteReader()) { r.Read(); finalHere = r.GetInt64(0) > 0; tempHere = r.GetInt64(1) > 0; }
            }
            if (tempHere)
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = finalHere
                        ? "DELETE FROM " + table + " WHERE \"" + keyCol + "\"=@t"
                        : "UPDATE " + table + " SET \"" + keyCol + "\"=@f WHERE \"" + keyCol + "\"=@t";
                    q.Parameters.AddWithValue("@f", final);
                    q.Parameters.AddWithValue("@t", temp);
                    q.ExecuteNonQuery();
                }
            foreach (string other in Tables(c, tx))
                foreach (KeyValuePair<string, string> link in TableShape.Of(c, other).Links.Where(l => string.Equals(l.Value, table, StringComparison.OrdinalIgnoreCase)))
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "UPDATE " + other + " SET \"" + link.Key + "\"=@f WHERE \"" + link.Key + "\"=@t";
                        q.Parameters.AddWithValue("@f", final);
                        q.Parameters.AddWithValue("@t", temp);
                        q.ExecuteNonQuery();
                    }
            RewriteLog(c, tx, table, temp, final);
        }

        /// <summary>His saves not confirmed yet name the record by its final number from now on.</summary>
        private static void RewriteLog(SQLiteConnection c, SQLiteTransaction tx, string table, long temp, long final)
        {
            var rows = new List<object[]>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                // Only the lines that hold this number at all (a temporary number is 10 digits: no false match worth a worry).
                q.CommandText = "SELECT ChangeId, EntityType, ChangedFields, BaseValues FROM SyncChanges WHERE State IN ('pending','sent','decision') "
                    + "AND (instr(ChangedFields, @t) > 0 OR instr(BaseValues, @t) > 0)";
                q.Parameters.AddWithValue("@t", temp.ToString(System.Globalization.CultureInfo.InvariantCulture));
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) rows.Add(new object[] { r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3) });
            }
            foreach (object[] row in rows)
            {
                string t = (string)row[1];
                TableShape shape = TableShape.Of(c, t);
                JObject fields = JObject.Parse((string)row[2]), kb = JObject.Parse((string)row[3]);
                JObject key = (JObject)kb["k"], seen = (JObject)kb["b"];
                bool changed = false;
                var cols = new List<string>(shape.Links.Where(l => string.Equals(l.Value, table, StringComparison.OrdinalIgnoreCase)).Select(l => l.Key));
                if (string.Equals(t, table, StringComparison.OrdinalIgnoreCase) && shape.HasIntegerKey) cols.Add(shape.KeyColumns[0]);
                foreach (string col in cols)
                    foreach (JObject o in new[] { fields, key, seen })
                        if (o[col] != null && o[col].Type == JTokenType.Integer && (long)o[col] == temp) { o[col] = final; changed = true; }
                if (!changed) continue;
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "UPDATE SyncChanges SET ChangedFields=@f, BaseValues=@b, EntityId=@e WHERE ChangeId=@id";
                    q.Parameters.AddWithValue("@f", fields.ToString(Newtonsoft.Json.Formatting.None));
                    q.Parameters.AddWithValue("@b", kb.ToString(Newtonsoft.Json.Formatting.None));
                    q.Parameters.AddWithValue("@e", SyncValues.KeyText(key));
                    q.Parameters.AddWithValue("@id", (string)row[0]);
                    q.ExecuteNonQuery();
                }
            }
        }

        private static List<string> Tables(SQLiteConnection c, SQLiteTransaction tx)
        {
            var all = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name NOT LIKE 'Sync%'";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) all.Add(r.GetString(0));
            }
            return all;
        }

        private static void Mark(SQLiteConnection c, SQLiteTransaction tx, string saveId, long? seq, string result)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT OR IGNORE INTO SyncApplied (SaveId, AppliedUtc, DeviceId, ServerSeq, Result) VALUES (@s, @at, 'office', @seq, @r)";
                q.Parameters.AddWithValue("@s", saveId);
                q.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("@seq", (object)seq ?? DBNull.Value);
                q.Parameters.AddWithValue("@r", result);
                q.ExecuteNonQuery();
            }
        }
    }
}
