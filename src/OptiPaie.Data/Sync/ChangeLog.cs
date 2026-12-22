using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;
using OptiPaie.Data.Online;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: the change log of this PC. A save is written to the data AND to this log in the same transaction, so a
    /// save the person was told about can never be lost, online or offline. It leaves the log only when the other side
    /// has it (« acked »), never because of a number of days, a size or a licence.
    /// </summary>
    public static class ChangeLog
    {
        public const string Pending = "pending", Sent = "sent", Acked = "acked", Refused = "refused", Decision = "decision";

        /// <summary>SQLite's row changes of one save → field-level row operations, without what never travels.</summary>
        public static List<RowOp> Ops(SQLiteConnection c, byte[] changeset) => Ops(c, null, changeset, false);

        /// <param name="fullBase">
        /// 1.68.0: an update also carries what the author saw in the fields he did NOT change (read from the row, which still
        /// holds them). The office then knows if somebody changed the record since he saw it — a delete-by-flag against an edit.
        /// </param>
        public static List<RowOp> Ops(SQLiteConnection c, SQLiteTransaction tx, byte[] changeset, bool fullBase)
        {
            var ops = new List<RowOp>();
            if (changeset == null || changeset.Length == 0) return ops;
            using (ISQLiteChangeSet cs = c.CreateChangeSet(changeset))
                foreach (ISQLiteChangeSetMetadataItem i in cs)
                    using (i)
                    {
                        if (ReplicaChanges.LocalTables.Contains(i.TableName, StringComparer.OrdinalIgnoreCase)) continue;
                        TableShape shape = TableShape.Of(c, i.TableName);
                        var op = new RowOp { Table = i.TableName };
                        bool[] pk = i.PrimaryKeyColumns;
                        switch (i.OperationCode)
                        {
                            case SQLiteAuthorizerActionCode.Insert: op.Op = "insert"; break;
                            case SQLiteAuthorizerActionCode.Delete: op.Op = "delete"; break;
                            default: op.Op = "update"; break;
                        }
                        for (int n = 0; n < i.NumberOfColumns && n < shape.Columns.Count; n++)
                        {
                            string col = shape.Columns[n];
                            SQLiteValue oldV = op.Op == "insert" ? null : i.GetOldValue(n);
                            SQLiteValue newV = op.Op == "delete" ? null : i.GetNewValue(n);
                            if (pk[n]) op.Key[col] = SyncValues.ToJ(op.Op == "insert" ? newV : oldV);
                            if (op.Op == "insert") op.Fields[col] = SyncValues.ToJ(newV);
                            else if (op.Op == "delete") op.Fields[col] = SyncValues.ToJ(oldV);
                            else if (newV != null && !pk[n]) { op.Fields[col] = SyncValues.ToJ(newV); op.Base[col] = SyncValues.ToJ(oldV); }
                        }
                        if (op.Table == "AppSettings" && ReplicaChanges.IsLocalSetting(SettingKey(op))) continue;
                        if (op.Op == "update" && op.Fields.Count == 0) continue;
                        if (fullBase && op.Op == "update")
                        {
                            JObject now = OfficeApply.Read(c, tx, shape, op.Key);
                            if (now != null)
                                foreach (JProperty p in now.Properties())
                                    if (op.Base[p.Name] == null && !shape.KeyColumns.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) op.Base[p.Name] = p.Value;
                        }
                        ops.Add(op);
                    }
            return ops;
        }

        private static string SettingKey(RowOp op) => (string)(op.Key["SettingKey"] ?? op.Fields["SettingKey"]);

        /// <summary>
        /// Writes one save into the log, inside the caller's transaction (the same one that wrote the data).
        /// Null = nothing in it travels (only this PC's own settings or tables).
        /// </summary>
        public static SyncSave Record(SQLiteConnection c, SQLiteTransaction tx, List<RowOp> ops, string deviceId, string author,
            string section, int schema, long clockOffset, string originSaveId = null, JObject idMap = null, string state = Pending,
            DateTime? pcTimeUtc = null)
        {
            if (ops == null || ops.Count == 0) return null;
            var save = new SyncSave
            {
                SaveId = Guid.NewGuid().ToString("N"), DeviceId = deviceId, DeviceSeq = NextSeq(c, tx), Author = author,
                // The PC's own time: shown to people, never used to put saves in order (the server's number does that).
                Section = section, Schema = schema, CreatedUtc = (pcTimeUtc ?? DateTime.UtcNow).ToString("o", CultureInfo.InvariantCulture),
                ClockOffset = clockOffset, OriginSaveId = originSaveId, IdMap = idMap, Ops = ops, State = state
            };
            Insert(c, tx, save);
            return save;
        }

        /// <summary>Writes a save received from elsewhere (a file brought by hand) exactly as it is. Already known = nothing.</summary>
        public static void Insert(SQLiteConnection c, SQLiteTransaction tx, SyncSave save)
        {
            for (int n = 0; n < save.Ops.Count; n++)
            {
                RowOp op = save.Ops[n];
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = @"INSERT OR IGNORE INTO SyncChanges (ChangeId, SaveId, DeviceId, DeviceSeq, OpIndex, EntityType, EntityId, Operation,
                        ChangedFields, BaseValues, AuthorUser, Section, SchemaVersion, CreatedUtc, ClockOffset, State, Attempts, LastError, ServerSeq, OriginSaveId, IdMap)
                        VALUES (@id, @s, @d, @ds, @i, @t, @e, @o, @f, @b, @a, @sec, @v, @c, @off, @st, @at, @err, @seq, @orig, @map)";
                    q.Parameters.AddWithValue("@id", save.SaveId + ":" + n.ToString(CultureInfo.InvariantCulture));
                    q.Parameters.AddWithValue("@s", save.SaveId);
                    q.Parameters.AddWithValue("@d", save.DeviceId);
                    q.Parameters.AddWithValue("@ds", save.DeviceSeq);
                    q.Parameters.AddWithValue("@i", n);
                    q.Parameters.AddWithValue("@t", op.Table);
                    q.Parameters.AddWithValue("@e", op.EntityId);
                    q.Parameters.AddWithValue("@o", op.Op);
                    q.Parameters.AddWithValue("@f", op.Fields.ToString(Newtonsoft.Json.Formatting.None));
                    q.Parameters.AddWithValue("@b", new JObject { ["k"] = op.Key, ["b"] = op.Base }.ToString(Newtonsoft.Json.Formatting.None));
                    q.Parameters.AddWithValue("@a", (object)save.Author ?? DBNull.Value);
                    q.Parameters.AddWithValue("@sec", (object)save.Section ?? DBNull.Value);
                    q.Parameters.AddWithValue("@v", save.Schema);
                    q.Parameters.AddWithValue("@c", save.CreatedUtc);
                    q.Parameters.AddWithValue("@off", save.ClockOffset);
                    q.Parameters.AddWithValue("@st", save.State ?? Pending);
                    q.Parameters.AddWithValue("@at", save.Attempts);
                    q.Parameters.AddWithValue("@err", (object)save.LastError ?? DBNull.Value);
                    q.Parameters.AddWithValue("@seq", (object)save.ServerSeq ?? DBNull.Value);
                    q.Parameters.AddWithValue("@orig", (object)save.OriginSaveId ?? DBNull.Value);
                    q.Parameters.AddWithValue("@map", save.IdMap == null ? (object)DBNull.Value : save.IdMap.ToString(Newtonsoft.Json.Formatting.None));
                    q.ExecuteNonQuery();
                }
            }
        }

        public static long NextSeq(SQLiteConnection c, SQLiteTransaction tx)
        {
            long next = State.GetLong(c, tx, "DeviceSeq") + 1;
            State.Set(c, tx, "DeviceSeq", next.ToString(CultureInfo.InvariantCulture));
            return next;
        }

        /// <summary>The saves in the given states, in the order they were made.</summary>
        public static List<SyncSave> Saves(SQLiteConnection c, params string[] states)
        {
            var bySave = new Dictionary<string, SyncSave>();
            var order = new List<SyncSave>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT SaveId, DeviceId, DeviceSeq, OpIndex, EntityType, Operation, ChangedFields, BaseValues, AuthorUser, Section, SchemaVersion, "
                    + "CreatedUtc, ClockOffset, State, Attempts, LastError, ServerSeq, OriginSaveId, IdMap FROM SyncChanges"
                    + (states.Length > 0 ? " WHERE State IN (" + string.Join(",", states.Select((s, n) => "@s" + n)) + ")" : string.Empty)
                    + " ORDER BY DeviceSeq, OpIndex";
                for (int n = 0; n < states.Length; n++) q.Parameters.AddWithValue("@s" + n, states[n]);
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        string id = r.GetString(0);
                        if (!bySave.TryGetValue(id, out SyncSave s))
                        {
                            s = new SyncSave
                            {
                                SaveId = id, DeviceId = r.GetString(1), DeviceSeq = r.GetInt64(2), Author = r.IsDBNull(8) ? null : r.GetString(8),
                                Section = r.IsDBNull(9) ? null : r.GetString(9), Schema = r.GetInt32(10), CreatedUtc = r.GetString(11),
                                ClockOffset = r.GetInt64(12), State = r.GetString(13), Attempts = r.GetInt32(14), LastError = r.IsDBNull(15) ? null : r.GetString(15),
                                ServerSeq = r.IsDBNull(16) ? (long?)null : r.GetInt64(16), OriginSaveId = r.IsDBNull(17) ? null : r.GetString(17),
                                IdMap = r.IsDBNull(18) ? null : JObject.Parse(r.GetString(18))
                            };
                            bySave[id] = s;
                            order.Add(s);
                        }
                        JObject kb = JObject.Parse(r.GetString(7));
                        s.Ops.Add(new RowOp { Table = r.GetString(4), Op = r.GetString(5), Fields = JObject.Parse(r.GetString(6)), Key = (JObject)kb["k"], Base = (JObject)kb["b"] });
                    }
            }
            return order;
        }

        /// <summary>What has not reached the other side yet: kept until it has, whatever happens.</summary>
        public static List<SyncSave> Outbox(SQLiteConnection c) => Saves(c, Pending, Sent);

        public static int Count(SQLiteConnection c, params string[] states)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State IN (" + string.Join(",", states.Select((s, n) => "@s" + n)) + ")";
                for (int n = 0; n < states.Length; n++) q.Parameters.AddWithValue("@s" + n, states[n]);
                return Convert.ToInt32(q.ExecuteScalar());
            }
        }

        public static void SetState(SQLiteConnection c, SQLiteTransaction tx, string saveId, string state, long? serverSeq = null, string error = null, bool attempt = false)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "UPDATE SyncChanges SET State=@st, ServerSeq=COALESCE(@seq, ServerSeq), LastError=@err, Attempts=Attempts+@a WHERE SaveId=@s";
                q.Parameters.AddWithValue("@st", state);
                q.Parameters.AddWithValue("@seq", (object)serverSeq ?? DBNull.Value);
                q.Parameters.AddWithValue("@err", (object)error ?? DBNull.Value);
                q.Parameters.AddWithValue("@a", attempt ? 1 : 0);
                q.Parameters.AddWithValue("@s", saveId);
                q.ExecuteNonQuery();
            }
        }

        public static string StateOf(SQLiteConnection c, string saveId)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT State FROM SyncChanges WHERE SaveId=@s LIMIT 1";
                q.Parameters.AddWithValue("@s", saveId);
                return q.ExecuteScalar() as string;
            }
        }

        /// <summary>
        /// Online user's PC: the fields of his saves the office has not taken yet (« table|key|field »), and the rows he
        /// deleted or created meanwhile (« table|key|* »). What comes from the office never overwrites them: his work stays
        /// on his screen until the office has it.
        /// </summary>
        public static HashSet<string> Unconfirmed(SQLiteConnection c)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            using (SQLiteCommand q = c.CreateCommand())
            {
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

        /// <summary>Small numbers this PC keeps (its next save number, how far it read the server…).</summary>
        public static class State
        {
            public static string Get(SQLiteConnection c, SQLiteTransaction tx, string key)
            {
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT StateValue FROM SyncState WHERE StateKey=@k";
                    q.Parameters.AddWithValue("@k", key);
                    return q.ExecuteScalar() as string;
                }
            }

            public static long GetLong(SQLiteConnection c, SQLiteTransaction tx, string key) =>
                long.TryParse(Get(c, tx, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : 0;

            public static void Set(SQLiteConnection c, SQLiteTransaction tx, string key, string value)
            {
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "INSERT INTO SyncState (StateKey, StateValue) VALUES (@k, @v) ON CONFLICT(StateKey) DO UPDATE SET StateValue=excluded.StateValue";
                    q.Parameters.AddWithValue("@k", key);
                    q.Parameters.AddWithValue("@v", (object)value ?? DBNull.Value);
                    q.ExecuteNonQuery();
                }
            }
        }
    }
}
