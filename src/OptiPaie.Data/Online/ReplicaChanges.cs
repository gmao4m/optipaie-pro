using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Online
{
    /// <summary>
    /// The row changes of one save (SQLite's own change sets): recorded on the online user's PC, checked and
    /// applied on the administrator's PC. A change set carries the OLD value of every cell it changes, so one
    /// made from out-of-date data, or sent twice, conflicts and is refused: it can never be applied twice.
    /// </summary>
    public static class ReplicaChanges
    {
        /// <summary>Tables that belong to one PC and never travel.</summary>
        public static readonly string[] LocalTables =
            { "SchemaMigrations", "LicenseState", "LicenseModules", "TrialState", "BackupRecords", "Languages", "EmployeeBin", "sqlite_sequence",
              // 1.68.0: the change log of each PC is its own.
              "SyncChanges", "SyncApplied", "SyncIdMap", "SyncStamps", "SyncDecisions", "SyncHistory", "SyncBin", "SyncState", "SyncLeases", "SyncInbox", "SyncOutbox", "SyncDeletes", "SyncSeen" };

        /// <summary>Settings that belong to one PC (its account, language, colours, recent items), never shared.</summary>
        private static readonly string[] LocalSettings =
            { "Account.", "Activation.", "Auth.", "LANGUAGE", "THEME", "Ui.", "RECENT_", "Update.", "Database.", "EmployeeImport." };

        public static bool IsLocalSetting(string key) =>
            key == null || LocalSettings.Any(p => key.StartsWith(p, StringComparison.OrdinalIgnoreCase));

        public static IReadOnlyList<string> SharedTables(SQLiteConnection c)
        {
            var list = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        if (!LocalTables.Contains(r.GetString(0), StringComparer.OrdinalIgnoreCase)) list.Add(r.GetString(0));
            }
            return list;
        }

        public static ISQLiteSession Record(SQLiteConnection c)
        {
            ISQLiteSession s = c.CreateSession("main");
            foreach (string t in SharedTables(c)) s.AttachTable(t);
            return s;
        }

        /// <summary>The tables a change set writes to, without the audit journal and this PC's own settings.</summary>
        public static ISet<string> Tables(SQLiteConnection c, byte[] changes)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                foreach (ISQLiteChangeSetMetadataItem i in cs)
                    using (i)
                    {
                        if (i.TableName == "AuditLog") continue;
                        if (i.TableName == "AppSettings" && IsLocalSetting(Key(i))) continue;
                        set.Add(i.TableName);
                    }
            return set;
        }

        /// <summary>The rows a change set ADDS, by column name (« _ » = the table), or null when it changes or removes an existing row.</summary>
        public static List<JObject> Added(SQLiteConnection c, byte[] changes)
        {
            var rows = new List<JObject>();
            using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                foreach (ISQLiteChangeSetMetadataItem i in cs)
                    using (i)
                    {
                        if (i.TableName == "AuditLog" || i.TableName == "AppSettings" && IsLocalSetting(Key(i))) continue;
                        if (i.OperationCode != SQLiteAuthorizerActionCode.Insert) return null;
                        var row = new JObject { ["_"] = i.TableName };
                        List<string> cols = Columns(c, i.TableName);
                        for (int n = 0; n < cols.Count; n++)
                        {
                            object v = Value(i.GetNewValue(n));
                            row[cols[n]] = v == DBNull.Value ? null : new JValue(v);
                        }
                        rows.Add(row);
                    }
            return rows;
        }

        /// <summary>Several saves as one: accepted or refused together (the month run).</summary>
        public static byte[] Combine(SQLiteConnection c, IEnumerable<byte[]> saves)
        {
            byte[] all = null;
            using (ISQLiteChangeGroup g = c.CreateChangeGroup())
            {
                foreach (byte[] s in saves) g.AddChangeSet(s);
                g.CreateChangeSet(ref all);
            }
            return all;
        }

        /// <summary>1.67.0: the employees a save removes. The administrator's PC then erases them itself: the online user's copy
        /// has neither the payslips nor the other tables his role may not open.</summary>
        public static List<long> ErasedEmployees(SQLiteConnection c, byte[] changes)
        {
            var ids = new List<long>();
            using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                foreach (ISQLiteChangeSetMetadataItem i in cs)
                    using (i)
                        if (i.TableName == "Employees" && i.OperationCode == SQLiteAuthorizerActionCode.Delete) ids.Add(i.GetOldValue(0).GetInt64());
            return ids;
        }

        private static string Key(ISQLiteChangeSetMetadataItem i) =>
            (i.OperationCode == SQLiteAuthorizerActionCode.Insert ? i.GetNewValue(0) : i.GetOldValue(0))?.GetString();

        /// <summary>
        /// Applies a change set on the administrator's data, all or nothing. False = it conflicts with the data
        /// as it is now (something changed since the online user loaded it), and nothing was written.
        /// </summary>
        public static bool Apply(SQLiteConnection c, byte[] changes)
        {
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                bool conflict = false;
                // Audit lines and settings have no conflict to detect: they are re-added below with this PC's own numbers.
                try
                {
                    using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                        cs.Apply((data, type, item) =>
                            {
                                // Passwords never travel, so their old value is unknown to the online user.
                                if (type == SQLiteChangeSetConflictType.Data && item.TableName == "Users") return SQLiteChangeSetConflictResult.Replace;
                                conflict = true;
                                return SQLiteChangeSetConflictResult.Abort;
                            },
                            (data, table) => table != "AuditLog" && table != "AppSettings" && !LocalTables.Contains(table, StringComparer.OrdinalIgnoreCase), null);
                }
                catch (SQLiteException) when (conflict) { }
                if (conflict) { tx.Rollback(); return false; }

                CopyPlainRows(c, tx, changes);
                tx.Commit();
                return true;
            }
        }

        private static void CopyPlainRows(SQLiteConnection c, SQLiteTransaction tx, byte[] changes)
        {
            var columns = new Dictionary<string, List<string>>();
            using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                foreach (ISQLiteChangeSetMetadataItem i in cs)
                    using (i)
                    {
                        bool audit = i.TableName == "AuditLog" && i.OperationCode == SQLiteAuthorizerActionCode.Insert;
                        bool setting = i.TableName == "AppSettings" && !IsLocalSetting(Key(i));
                        if (!audit && !setting) continue;

                        if (!columns.TryGetValue(i.TableName, out List<string> cols)) columns[i.TableName] = cols = Columns(c, i.TableName);
                        using (SQLiteCommand q = c.CreateCommand())
                        {
                            q.Transaction = tx;
                            if (setting && i.OperationCode == SQLiteAuthorizerActionCode.Delete)
                            {
                                q.CommandText = "DELETE FROM AppSettings WHERE SettingKey=@k";
                                q.Parameters.AddWithValue("@k", Key(i));
                            }
                            else if (setting && i.OperationCode == SQLiteAuthorizerActionCode.Update)
                            {
                                // Only the changed cells travel: an INSERT would miss the others (NOT NULL).
                                var set = new List<string>();
                                for (int n = 1; n < cols.Count; n++)
                                {
                                    SQLiteValue v = i.GetNewValue(n);
                                    if (v == null) continue;
                                    set.Add(cols[n] + "=@" + cols[n]);
                                    q.Parameters.AddWithValue("@" + cols[n], Value(v));
                                }
                                if (set.Count == 0) continue;
                                q.Parameters.AddWithValue("@k", Key(i));
                                q.CommandText = "UPDATE AppSettings SET " + string.Join(",", set) + " WHERE SettingKey=@k";
                            }
                            else
                            {
                                var names = new List<string>();
                                for (int n = 0; n < cols.Count; n++)
                                {
                                    if (audit && cols[n] == "Id") continue;
                                    SQLiteValue v = n == 0 && setting ? null : i.GetNewValue(n);
                                    if (v == null && !(n == 0 && setting)) continue; // unchanged cell of an update
                                    names.Add(cols[n]);
                                    q.Parameters.AddWithValue("@" + cols[n], v == null ? (object)Key(i) : Value(v));
                                }
                                string list = string.Join(",", names), values = "@" + string.Join(",@", names);
                                q.CommandText = audit
                                    ? "INSERT INTO AuditLog(" + list + ") VALUES(" + values + ")"
                                    : "INSERT INTO AppSettings(" + list + ") VALUES(" + values + ") ON CONFLICT(SettingKey) DO UPDATE SET "
                                        + string.Join(",", names.Skip(1).Select(x => x + "=excluded." + x));
                            }
                            q.ExecuteNonQuery();
                        }
                    }
        }

        private static object Value(SQLiteValue v)
        {
            switch (v.GetTypeAffinity())
            {
                case TypeAffinity.Int64: return v.GetInt64();
                case TypeAffinity.Double: return v.GetDouble();
                case TypeAffinity.Null: return DBNull.Value;
                case TypeAffinity.Blob: return v.GetBlob();
                default: return v.GetString();
            }
        }

        private static List<string> Columns(SQLiteConnection c, string table)
        {
            var list = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA table_info(" + table + ")";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) list.Add(r.GetString(1));
            }
            return list;
        }
    }
}
