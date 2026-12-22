using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.IO.Compression;
using System.Linq;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Online
{
    /// <summary>
    /// The copy of the data an online user works on (1.54.0). Made from the administrator's database by SQLite's
    /// own online copy (which never blocks his work), then cut down to what the user's ROLE may open: the
    /// existing permissions are the only rule, so what he may not open never leaves the administrator's PC.
    /// </summary>
    public static class ReplicaCopy
    {
        /// <summary>Writes the copy for a role to <paramref name="path"/> (a new file).</summary>
        public static void Create(SqliteConnectionFactory source, string path, UserRole role, bool compact)
        {
            using (SQLiteConnection from = source.CreateOpenConnection())
            using (var to = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
            {
                to.Open();
                from.BackupDatabase(to, "main", "main", -1, null, 0);
                Run(to, "PRAGMA journal_mode=DELETE; PRAGMA foreign_keys=OFF;");
                var tables = new HashSet<string>(ReplicaChanges.SharedTables(to).Concat(ReplicaChanges.LocalTables), StringComparer.OrdinalIgnoreCase);
                using (SQLiteTransaction tx = to.BeginTransaction())
                {
                    void Empty(params string[] names) { foreach (string t in names) if (tables.Contains(t)) Run(to, "DELETE FROM " + t); }

                    // This PC's licence, account and backups are nobody else's; passwords never travel.
                    Empty("LicenseState", "LicenseModules", "TrialState", "BackupRecords", "EmployeeBin");
                    Empty(ReplicaChanges.LocalTables.Where(t => t.StartsWith("Sync", StringComparison.Ordinal)).ToArray()); // 1.68.0: the office's own log
                    foreach (string key in Strings(to, "SELECT SettingKey FROM AppSettings").Where(ReplicaChanges.IsLocalSetting))
                        Run(to, "DELETE FROM AppSettings WHERE SettingKey=@k", key);
                    // 1.61.1: the salt is replaced by a short fingerprint of it ("R" + 16 hex): it changes only when the office sets
                    // a password (creation, « Réinitialiser le mot de passe »), so his PC knows it must ask him for a new one of his own.
                    StampUsers(to);

                    if (!AccessPolicy.CanSeeSalary(role))
                    {
                        Empty("Payslips", "PayrollDetails", "PayrollRuns", "ArchiveDocuments", "PayslipLeaveDays", "EmployeeElements", "AuditLog");
                        Run(to, "UPDATE Employees SET BaseSalary=0");
                        Run(to, "UPDATE EmploymentContracts SET BaseSalary=0");
                        Run(to, "UPDATE PayrollElements SET DefaultAmount=NULL, DefaultUnitPrice=NULL"); // the company's pay amounts too
                    }
                    if (!AccessPolicy.CanOpen(role, "performance"))
                        Empty(tables.Where(t => t.StartsWith("Performance") || t.StartsWith("Eval") || t == "BehaviorLogs").ToArray());
                    if (!AccessPolicy.CanOpen(role, "ats"))
                        Empty("CandidateAttachments", "Interviews", "Candidates", "JobPostings");
                    if (!AccessPolicy.CanOpen(role, "training")) Empty("TrainingParticipants", "TrainingSessions");
                    if (!AccessPolicy.CanOpen(role, "assets")) Empty("AssetAssignments", "Assets");
                    tx.Commit();
                }
                if (compact) Run(to, "VACUUM"); // what was removed is really gone from the file that travels
            }
        }

        /// <summary>Only the rows that changed between two copies, or null when they are the same.</summary>
        /// <summary>
        /// 1.68.0: after the program is updated, the previous copy has the previous tables. The comparison needs the same
        /// layout on both sides, so the previous copy gets the new tables and columns first (with the same defaults the
        /// update gave existing rows): what did not change still compares equal, and nothing stops the office's entries.
        /// Only adds; nothing is removed or renamed (no migration of this program ever removes one).
        /// </summary>
        public static int Align(string oldPath, string newPath)
        {
            int added = 0;
            using (var c = new SQLiteConnection("Data Source=" + oldPath + ";Version=3;Pooling=False;"))
            {
                c.Open();
                Run(c, "ATTACH DATABASE @k AS n", newPath);
                var mine = new HashSet<string>(Strings(c, "SELECT name FROM main.sqlite_master WHERE type='table'"), StringComparer.OrdinalIgnoreCase);
                foreach (string t in Strings(c, "SELECT name FROM n.sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'"))
                {
                    if (!mine.Contains(t))
                    {
                        foreach (string sql in Strings(c, "SELECT sql FROM n.sqlite_master WHERE type='table' AND name=@k", t)) Run(c, sql);
                        added++;
                        continue;
                    }
                    var have = new HashSet<string>(Strings(c, "SELECT name FROM pragma_table_info('" + t.Replace("'", "''") + "', 'main')"), StringComparer.OrdinalIgnoreCase);
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.CommandText = "SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('" + t.Replace("'", "''") + "', 'n')";
                        var missing = new List<string>();
                        using (SQLiteDataReader r = q.ExecuteReader())
                            while (r.Read())
                            {
                                string col = r.GetString(0);
                                if (have.Contains(col)) continue;
                                string dflt = r.IsDBNull(3) ? null : r.GetString(3);
                                missing.Add("\"" + col + "\" " + r.GetString(1) + (dflt != null ? (Convert.ToInt32(r.GetValue(2)) == 1 ? " NOT NULL" : "") + " DEFAULT " + dflt : ""));
                            }
                        foreach (string m in missing) { Run(c, "ALTER TABLE main.\"" + t + "\" ADD COLUMN " + m); added++; }
                    }
                }
                Run(c, "DETACH DATABASE n");
            }
            return added;
        }

        public static byte[] Difference(string oldPath, string newPath)
        {
            using (var c = new SQLiteConnection("Data Source=" + newPath + ";Version=3;Pooling=False;"))
            {
                c.Open();
                Run(c, "ATTACH DATABASE @k AS old", oldPath);
                byte[] changes = null;
                using (ISQLiteSession s = c.CreateSession("main"))
                {
                    foreach (string t in ReplicaChanges.SharedTables(c)) { s.AttachTable(t); s.LoadDifferencesFromTable("old", t); }
                    s.CreateChangeSet(ref changes);
                }
                Run(c, "DETACH DATABASE old");
                return changes != null && changes.Length > 0 ? changes : null;
            }
        }

        /// <summary>Brings the online user's copy up to date. The administrator's version of a row always wins.</summary>
        /// <param name="auditTop">The last journal line received from the administrator's PC: the user's own later lines are
        /// replaced by the numbered ones coming back.</param>
        public static void ApplyDifference(SqliteConnectionFactory replica, byte[] changes, long auditTop = long.MaxValue)
        {
            using (SQLiteConnection c = replica.CreateOpenConnection())
            {
                Run(c, "PRAGMA foreign_keys=OFF");
                try
                {
                    using (SQLiteTransaction tx = c.BeginTransaction())
                    {
                        if (auditTop != long.MaxValue) Run(c, "DELETE FROM AuditLog WHERE Id > @k", auditTop.ToString());
                        using (ISQLiteChangeSet cs = c.CreateChangeSet(changes))
                            cs.Apply((data, type, item) =>
                                type == SQLiteChangeSetConflictType.Data || type == SQLiteChangeSetConflictType.Conflict
                                    ? SQLiteChangeSetConflictResult.Replace
                                    : SQLiteChangeSetConflictResult.Omit, null);
                        tx.Commit();
                    }
                }
                finally { Run(c, "PRAGMA foreign_keys=ON"); }
            }
        }

        /// <summary>Replaces the online user's copy, keeping this PC's own settings (language, colours).</summary>
        public static void Install(string newCopy, SqliteConnectionFactory replica)
        {
            using (SQLiteConnection to = replica.CreateOpenConnection())
            using (var from = new SQLiteConnection("Data Source=" + newCopy + ";Version=3;Pooling=False;"))
            {
                from.Open();
                foreach (string key in Strings(to, "SELECT SettingKey FROM AppSettings").Where(ReplicaChanges.IsLocalSetting))
                    using (SQLiteCommand q = from.CreateCommand())
                    {
                        q.CommandText = "INSERT OR REPLACE INTO AppSettings(SettingKey,SettingValue,CreatedAtUtc,UpdatedAtUtc) VALUES(@k,@v,datetime('now'),datetime('now'))";
                        q.Parameters.AddWithValue("@k", key);
                        q.Parameters.AddWithValue("@v", Strings(to, "SELECT SettingValue FROM AppSettings WHERE SettingKey=@k", key).FirstOrDefault());
                        q.ExecuteNonQuery();
                    }
                from.BackupDatabase(to, "main", "main", -1, null, 0);
            }
        }

        /// <summary>
        /// 1.61.2: the new online copy opens in the language (and colours) already chosen on this PC. The copy that
        /// travels carries none of the office's own settings, so without this it opened in the default language.
        /// </summary>
        public static void KeepLook(string fromDb, string toDb)
        {
            if (string.IsNullOrEmpty(fromDb) || !File.Exists(fromDb) || !File.Exists(toDb)) return;
            var keep = new Dictionary<string, string>();
            using (var from = new SQLiteConnection("Data Source=" + fromDb + ";Version=3;Pooling=False;Read Only=True;"))
            {
                from.Open();
                foreach (string key in new[] { "LANGUAGE", "THEME" })
                {
                    string v;
                    try { v = Strings(from, "SELECT SettingValue FROM AppSettings WHERE SettingKey=@k", key).FirstOrDefault(); }
                    catch (SQLiteException) { return; } // a PC with no data of its own yet: nothing to keep
                    if (!string.IsNullOrWhiteSpace(v)) keep[key] = v;
                }
            }
            if (keep.Count == 0) return;
            using (var to = new SQLiteConnection("Data Source=" + toDb + ";Version=3;Pooling=False;"))
            {
                to.Open();
                foreach (KeyValuePair<string, string> kv in keep)
                    using (SQLiteCommand q = to.CreateCommand())
                    {
                        q.CommandText = "INSERT OR REPLACE INTO AppSettings(SettingKey,SettingValue,CreatedAtUtc,UpdatedAtUtc) VALUES(@k,@v,datetime('now'),datetime('now'))";
                        q.Parameters.AddWithValue("@k", kv.Key);
                        q.Parameters.AddWithValue("@v", kv.Value);
                        q.ExecuteNonQuery();
                    }
            }
        }

        public static long AuditTop(SqliteConnectionFactory f)
        {
            using (SQLiteConnection c = f.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT IFNULL(MAX(Id),0) FROM AuditLog";
                return Convert.ToInt64(q.ExecuteScalar());
            }
        }

        public static int SchemaVersion(SqliteConnectionFactory f)
        {
            using (SQLiteConnection c = f.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT MAX(Version) FROM SchemaMigrations";
                return Convert.ToInt32(q.ExecuteScalar());
            }
        }

        public static byte[] Pack(byte[] data)
        {
            using (var m = new MemoryStream())
            {
                using (var z = new GZipStream(m, CompressionLevel.Optimal, true)) z.Write(data, 0, data.Length);
                return m.ToArray();
            }
        }

        public static byte[] Unpack(byte[] data)
        {
            using (var m = new MemoryStream())
            using (var z = new GZipStream(new MemoryStream(data), CompressionMode.Decompress)) { z.CopyTo(m); return m.ToArray(); }
        }

        /// <summary>
        /// 1.62.0: the ONE user a whole copy is made for receives, inside it, what checks the username and password the
        /// administrator gave him (sealed with his own joining code, like the whole copy). His PC takes it out at once.
        /// </summary>
        public const string GivenKey = "Online.Given";

        public static void PutGiven(string path, string username, string salt, string hash)
        {
            if (string.IsNullOrEmpty(salt) || string.IsNullOrEmpty(hash)) return;
            using (var c = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
            {
                c.Open();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "INSERT OR REPLACE INTO AppSettings (SettingKey, SettingValue, CreatedAtUtc) VALUES (@k, @v, @t)";
                    q.Parameters.AddWithValue("@k", GivenKey);
                    q.Parameters.AddWithValue("@v", (username ?? string.Empty) + "|" + salt + "|" + hash);
                    q.Parameters.AddWithValue("@t", DateTime.UtcNow.ToString("o"));
                    q.ExecuteNonQuery();
                }
            }
        }

        /// <summary>Reads and removes it: { username, salt, hash }, or null when the office sent none (an older version).</summary>
        public static string[] TakeGiven(string path)
        {
            using (var c = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
            {
                c.Open();
                string v;
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT SettingValue FROM AppSettings WHERE SettingKey=@k";
                    q.Parameters.AddWithValue("@k", GivenKey);
                    v = q.ExecuteScalar() as string;
                }
                if (v == null) return null;
                using (SQLiteCommand d = c.CreateCommand())
                {
                    d.CommandText = "DELETE FROM AppSettings WHERE SettingKey=@k";
                    d.Parameters.AddWithValue("@k", GivenKey);
                    d.ExecuteNonQuery();
                }
                // The username is never empty and never holds « | » (salt and hash are Base64): split on the LAST two.
                int b = v.LastIndexOf('|'), a = b > 0 ? v.LastIndexOf('|', b - 1) : -1;
                string[] parts = a > 0 ? new[] { v.Substring(0, a), v.Substring(a + 1, b - a - 1), v.Substring(b + 1) } : new string[0];
                return parts.Length == 3 ? parts : null;
            }
        }

        /// <summary>1.61.1: no password hash leaves the office; each salt becomes its reset stamp.</summary>
        private static void StampUsers(SQLiteConnection c)
        {
            var rows = new List<KeyValuePair<long, string>>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id, Salt FROM Users";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read()) rows.Add(new KeyValuePair<long, string>(r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)));
            }
            foreach (KeyValuePair<long, string> row in rows)
                using (SQLiteCommand u = c.CreateCommand())
                {
                    u.CommandText = "UPDATE Users SET PasswordHash='', Salt=@s WHERE Id=@id";
                    u.Parameters.AddWithValue("@s", ResetStamp(row.Value));
                    u.Parameters.AddWithValue("@id", row.Key);
                    u.ExecuteNonQuery();
                }
        }

        /// <summary>1.61.1: a fingerprint of the office salt; empty when there is no password at the office.</summary>
        public static string ResetStamp(string salt)
        {
            if (string.IsNullOrEmpty(salt)) return string.Empty;
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] h = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(salt));
                return "R" + BitConverter.ToString(h, 0, 8).Replace("-", string.Empty);
            }
        }

        private static void Run(SQLiteConnection c, string sql, string k = null)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = sql;
                if (k != null) q.Parameters.AddWithValue("@k", k);
                q.ExecuteNonQuery();
            }
        }

        private static List<string> Strings(SQLiteConnection c, string sql, string k = null)
        {
            var list = new List<string>();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = sql;
                if (k != null) q.Parameters.AddWithValue("@k", k);
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) list.Add(r.IsDBNull(0) ? null : r.GetString(0));
            }
            return list;
        }
    }
}
