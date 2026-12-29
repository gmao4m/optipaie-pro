using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Data.Sync
{
    public enum ApplyOutcome
    {
        /// <summary>Applied now, exactly once.</summary>
        Applied,
        /// <summary>Already applied before: nothing done (a save sent twice, a file imported twice).</summary>
        Duplicate,
        /// <summary>Something it needs has not arrived yet (the record it belongs to). It waits; it is never dropped.</summary>
        Waiting,
        /// <summary>It waits for the administrator: money changed differently on both sides, or a delete against an edit.</summary>
        Decision,
        /// <summary>Not allowed (his role, the month held by another PC). Nothing written.</summary>
        Refused,
        /// <summary>The two PCs do not run the same version: nothing written, it waits for the update.</summary>
        Version
    }

    public sealed class ApplyResult
    {
        public ApplyOutcome Outcome { get; set; }
        public string Reason { get; set; }
        /// <summary>Temporary numbers of his PC → final numbers here.</summary>
        public JObject IdMap { get; set; } = new JObject();
        /// <summary>For a refused save: the rows as they are here, so his PC shows the truth again (null row = not here).</summary>
        public JArray Correction { get; set; }
        public int Conflicts { get; set; }
    }

    /// <summary>What the office checks before taking a save.</summary>
    public sealed class OfficeRules
    {
        public int Schema { get; set; }
        /// <summary>table → may the author write it (his role).</summary>
        public Func<string, bool> MayWrite { get; set; } = t => true;
        /// <summary>A refusal code when the save writes the payroll of a month (company, year, month) his PC does not hold, or null.</summary>
        public Func<SQLiteConnection, SyncSave, List<long[]>, string> Lease { get; set; } = (c, s, months) => null;
        /// <summary>1.67.0 « Supprimer définitivement »: the office erases the employee itself, into its own bin. Null = plain delete.</summary>
        public Action<SQLiteConnection, SQLiteTransaction, long, string> EraseEmployee { get; set; }
        public Func<DateTime> Now { get; set; } = () => DateTime.UtcNow;
        /// <summary>(table, field) the author's role does not see on his PC (his copy holds 0 there): never compared, never written.</summary>
        public Func<string, string, bool> Hidden { get; set; } = (t, f) => false;
        /// <summary>Tables the author's role sees at all (his copy holds them). A row of another table is never sent back to him.</summary>
        public Func<string, bool> MaySee { get; set; } = t => true;
    }

    /// <summary>
    /// 1.68.0: applies an online user's save on the administrator's data (the master copy). One transaction, all or
    /// nothing; the save's id is written in the same transaction, so it is applied exactly once, ever. Field level:
    /// different fields of one record both stay; the same field without money → the later save (server order) wins and
    /// the earlier value stays in the history; money, or a delete against an edit → nothing changes, the administrator decides.
    /// The absence of a row is never a reason to delete anything here: only a delete written in the save deletes.
    /// </summary>
    public static class OfficeApply
    {
        /// <summary>
        /// Tests only: called inside the open transaction after each row is written (save id, rows written so far). The
        /// crash proofs copy the database files at that moment, which is what a power cut leaves on the disk.
        /// </summary>
        public static Action<string, int> AfterRow;

        public static bool WasApplied(SQLiteConnection c, string saveId, out string result)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                // SyncSeen (0056): saves finished more than 180 days ago keep only their number there.
                q.CommandText = "SELECT Result FROM SyncApplied WHERE SaveId=@s UNION ALL SELECT Result FROM SyncSeen WHERE SaveId=@s LIMIT 1";
                q.Parameters.AddWithValue("@s", saveId);
                result = q.ExecuteScalar() as string;
                return result != null;
            }
        }

        public static ApplyResult Apply(SQLiteConnection c, SyncSave save, OfficeRules rules) => Apply(c, save, rules, null);

        /// <param name="choice">After the administrator's choice: field (« table|key|field ») → true = take theirs, false = keep ours.</param>
        public static ApplyResult Apply(SQLiteConnection c, SyncSave save, OfficeRules rules, IDictionary<string, bool> choice)
        {
            if (WasApplied(c, save.SaveId, out string done))
                return new ApplyResult { Outcome = ApplyOutcome.Duplicate, Reason = done, IdMap = MapOf(c, save) };
            // 1.68.0 range (SyncVersions): older always, newer when all it names exists here; else it waits, kept.
            if (!SyncVersions.CanApply(c, save.Schema, rules.Schema, save.Ops)) return new ApplyResult { Outcome = ApplyOutcome.Version };
            if (choice == null && Waits(c, save.SaveId)) return new ApplyResult { Outcome = ApplyOutcome.Decision };

            string denied = save.Ops.Select(o => o.Table).Distinct().FirstOrDefault(t => !rules.MayWrite(t));
            if (denied != null) return Refuse(c, save, "denied:" + denied, rules);
            Dictionary<string, Dictionary<long, long>> known = LoadMap(c, null, save.DeviceId);
            List<long[]> months = SyncMonths.Of(c, null, save.Ops,
                (t, id) => TempIds.IsTemp(id) && known.TryGetValue(t, out var m) && m.TryGetValue(id, out long fin) ? fin : id);
            string lease = months.Count == 0 ? null : rules.Lease(c, save, months);
            if (lease != null) return Refuse(c, save, lease, rules);

            var result = new ApplyResult { Outcome = ApplyOutcome.Applied };
            var decisions = new List<Decision>();
            var history = new List<string[]>();
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                Exec(c, tx, "PRAGMA defer_foreign_keys=ON");
                Dictionary<string, Dictionary<long, long>> map = LoadMap(c, tx, save.DeviceId);
                // Links are checked by SQLite itself at the commit, for the rows this save wrote only (deferred foreign
                // keys): a broken link already in old data is not counted, and nothing is scanned.

                // 1.67.0 « Supprimer définitivement » made on his PC: the office erases the employee itself, with everything it
                // has of him (his PC does not hold all of it), into the employee bin. The rest of the save then finds nothing left.
                foreach (RowOp gone in save.Ops.Where(o => o.Op == "delete" && o.Table == "Employees" && rules.EraseEmployee != null).ToList())
                {
                    RowOp op = gone.Clone();
                    TableShape shape = TableShape.Of(c, op.Table);
                    if (!Translate(c, tx, shape, op, map, out string missing)) { tx.Rollback(); return new ApplyResult { Outcome = ApplyOutcome.Waiting, Reason = missing }; }
                    JObject here = Read(c, tx, shape, op.Key);
                    if (here == null) continue;
                    string changed = Changed(here, op.Fields, rules, op.Table);
                    if (changed != null)
                    {
                        if (!Chosen(choice, op.Table, op.EntityId, changed, out bool take))
                        {
                            decisions.Add(new Decision("delete-edit", op.Table, op.EntityId, changed, "(supprimé)", SyncValues.Text(here[changed]), null));
                            continue;
                        }
                        if (!take) continue;
                    }
                    using (ISQLiteSession erased = Online.ReplicaChanges.Record(c))
                    {
                        rules.EraseEmployee(c, tx, (long)op.Key[shape.KeyColumns[0]], save.Author);
                        byte[] set = null;
                        erased.CreateChangeSet(ref set);
                        foreach (RowOp d in ChangeLog.Ops(c, set).Where(x => x.Op == "delete")) SyncDeletes.Note(c, tx, d.Table, d.EntityId);
                    }
                }

                // The rows of one save in an order where each record exists before what points to it.
                var todo = save.Ops.Select(o => o.Clone()).ToList();
                int written = 0;
                while (todo.Count > 0)
                {
                    var later = new List<RowOp>();
                    string missing = null;
                    foreach (RowOp op in todo)
                    {
                        TableShape shape = TableShape.Of(c, op.Table);
                        RowOp work = op.Clone();
                        if (!Translate(c, tx, shape, work, map, out string m)) { later.Add(op); missing = m; continue; }
                        switch (work.Op)
                        {
                            case "insert": Insert(c, tx, save, shape, work, map, result, decisions, history, choice); break;
                            case "update": Update(c, tx, save, shape, work, decisions, history, choice, rules); break;
                            default: Delete(c, tx, save, shape, work, decisions, rules, choice); break;
                        }
                        AfterRow?.Invoke(save.SaveId, ++written);
                    }
                    if (later.Count == todo.Count)
                    {
                        tx.Rollback();
                        return new ApplyResult { Outcome = ApplyOutcome.Waiting, Reason = missing };
                    }
                    todo = later;
                }
                if (decisions.Count > 0)
                {
                    tx.Rollback();
                    WriteDecisions(c, save, decisions, rules.Now());
                    return new ApplyResult { Outcome = ApplyOutcome.Decision, Conflicts = decisions.Count };
                }
                foreach (string[] h in history) History(c, tx, h, save, rules.Now());
                // The final numbers of the records THIS save created (not every number he ever got: that grew with each save).
                foreach (RowOp op in save.Ops.Where(o => o.Op == "insert"))
                {
                    TableShape shape = TableShape.Of(c, op.Table);
                    if (!shape.HasIntegerKey || op.Key[shape.KeyColumns[0]] == null) continue;
                    long id = (long)op.Key[shape.KeyColumns[0]];
                    if (!TempIds.IsTemp(id) || !map.TryGetValue(op.Table, out var m) || !m.TryGetValue(id, out long fin)) continue;
                    if (result.IdMap[op.Table] == null) result.IdMap[op.Table] = new JObject();
                    ((JObject)result.IdMap[op.Table])[id.ToString(CultureInfo.InvariantCulture)] = fin;
                }
                Mark(c, tx, save, "applied");
                try { tx.Commit(); }
                catch (SQLiteException ex) when (ex.ResultCode == SQLiteErrorCode.Constraint || ex.Message.IndexOf("FOREIGN KEY", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // A record it points to is not here: deleted meanwhile, or not arrived yet. It waits; it is never dropped.
                    try { tx.Rollback(); } catch (SQLiteException) { }
                    return new ApplyResult { Outcome = ApplyOutcome.Waiting, Reason = "link" };
                }
            }
            // Where the office kept something else than what he wrote (the administrator kept his own value, a later change
            // won…), his PC is told what the office has, so both PCs end with the same record.
            JArray differs = Correction(c, save, rules, true);
            if (differs.Count > 0) result.Correction = differs;
            return result;
        }

        private static ApplyResult Refuse(SQLiteConnection c, SyncSave save, string reason, OfficeRules rules)
        {
            var r = new ApplyResult { Outcome = ApplyOutcome.Refused, Reason = reason, Correction = Correction(c, save, rules, false) };
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                Mark(c, tx, save, "refused:" + reason);
                tx.Commit();
            }
            return r;
        }

        /// <summary>The rows the save touched, as they are here (null = not here): his PC shows them as they really are.</summary>
        public static JArray Correction(SQLiteConnection c, SyncSave save, OfficeRules rules = null, bool onlyDiffering = false)
        {
            var list = new JArray();
            Dictionary<string, Dictionary<long, long>> map = LoadMap(c, null, save.DeviceId);
            foreach (RowOp op in save.Ops)
            {
                if (rules != null && !rules.MaySee(op.Table)) continue; // never sent a table his role does not hold
                TableShape shape = TableShape.Of(c, op.Table);
                JObject key = (JObject)op.Key.DeepClone();
                if (shape.HasIntegerKey)
                {
                    long id = (long)key[shape.KeyColumns[0]];
                    if (TempIds.IsTemp(id) && map.TryGetValue(op.Table, out var m) && m.TryGetValue(id, out long fin)) key[shape.KeyColumns[0]] = fin;
                }
                JObject row = Read(c, null, shape, key);
                if (row != null && rules != null)
                    foreach (JProperty p in row.Properties().ToList())
                        if (rules.Hidden(op.Table, p.Name)) p.Remove(); // a value his role does not see stays as his copy has it
                if (onlyDiffering)
                {
                    if (op.Op == "delete") { if (row == null) continue; }
                    else if (row != null && op.Fields.Properties().All(p => Technical.Contains(p.Name) && p.Name != "IsDeleted"
                                 || shape.KeyColumns.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
                                 || p.Value.Type == JTokenType.Integer && TempIds.IsTemp((long)p.Value) // his number, renumbered by the answer
                                 || row[p.Name] == null || SyncValues.Same(row[p.Name], p.Value))) continue;
                }
                list.Add(new JObject { ["t"] = op.Table, ["k"] = key, ["row"] = row }); // his final number once given
            }
            return list;
        }

        // ------------------------------------------------------------------ numbers

        private static Dictionary<string, Dictionary<long, long>> LoadMap(SQLiteConnection c, SQLiteTransaction tx, string device)
        {
            var map = new Dictionary<string, Dictionary<long, long>>(StringComparer.OrdinalIgnoreCase);
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT TableName, TempId, FinalId FROM SyncIdMap WHERE DeviceId=@d";
                q.Parameters.AddWithValue("@d", device);
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        if (!map.TryGetValue(r.GetString(0), out var t)) map[r.GetString(0)] = t = new Dictionary<long, long>();
                        t[r.GetInt64(1)] = r.GetInt64(2);
                    }
            }
            return map;
        }

        private static JObject MapOf(SQLiteConnection c, SyncSave save)
        {
            var result = new JObject();
            Dictionary<string, Dictionary<long, long>> map = LoadMap(c, null, save.DeviceId);
            foreach (RowOp op in save.Ops.Where(o => o.Op == "insert"))
            {
                TableShape shape = TableShape.Of(c, op.Table);
                if (!shape.HasIntegerKey) continue;
                long id = (long)op.Key[shape.KeyColumns[0]];
                if (map.TryGetValue(op.Table, out var m) && m.TryGetValue(id, out long fin))
                {
                    if (result[op.Table] == null) result[op.Table] = new JObject();
                    ((JObject)result[op.Table])[id.ToString(CultureInfo.InvariantCulture)] = fin;
                }
            }
            return result;
        }

        /// <summary>
        /// His temporary numbers → the final ones, in the key and in every field that points to another record.
        /// False = it points to a record of his that has no final number yet: it must wait for it.
        /// </summary>
        private static bool Translate(SQLiteConnection c, SQLiteTransaction tx, TableShape shape, RowOp op,
            Dictionary<string, Dictionary<long, long>> map, out string missing)
        {
            missing = null;
            // 1.69.0: the « à vérifier » note of an employee is named after his number (Employee.ToCheck.<n>): a number given
            // on his PC is translated inside the name too, so the note stays on the employee's record.
            if (string.Equals(op.Table, "AppSettings", StringComparison.OrdinalIgnoreCase))
            {
                string name = (string)(op.Key["SettingKey"] ?? op.Fields["SettingKey"]);
                if (name != null && name.StartsWith(ToCheckPrefix, StringComparison.Ordinal)
                    && long.TryParse(name.Substring(ToCheckPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long who) && TempIds.IsTemp(who))
                {
                    if (!(map.TryGetValue("Employees", out var e) && e.TryGetValue(who, out long fin))) { missing = "Employees:" + who; return false; }
                    string named = ToCheckPrefix + fin.ToString(CultureInfo.InvariantCulture);
                    if (op.Key["SettingKey"] != null) op.Key["SettingKey"] = named;
                    if (op.Fields["SettingKey"] != null) op.Fields["SettingKey"] = named;
                }
            }
            if (shape.HasIntegerKey && op.Op != "insert")
            {
                string col = shape.KeyColumns[0];
                long id = (long)op.Key[col];
                if (TempIds.IsTemp(id))
                {
                    if (!(map.TryGetValue(op.Table, out var m) && m.TryGetValue(id, out long fin))) { missing = op.Table + ":" + id; return false; }
                    op.Key[col] = fin;
                    if (op.Fields[col] != null) op.Fields[col] = fin;
                }
            }
            foreach (KeyValuePair<string, string> link in shape.Links)
                foreach (JObject o in new[] { op.Fields, op.Base, op.Key })
                {
                    JToken v = o[link.Key];
                    if (v == null || v.Type != JTokenType.Integer) continue;
                    long id = (long)v;
                    if (!TempIds.IsTemp(id)) continue;
                    if (!(map.TryGetValue(link.Value, out var m) && m.TryGetValue(id, out long fin))) { missing = link.Value + ":" + id; return false; }
                    o[link.Key] = fin;
                }
            return true;
        }

        // ------------------------------------------------------------------ the three operations

        private static void Insert(SQLiteConnection c, SQLiteTransaction tx, SyncSave save, TableShape shape, RowOp op,
            Dictionary<string, Dictionary<long, long>> map, ApplyResult result, List<Decision> decisions, List<string[]> history,
            IDictionary<string, bool> choice)
        {
            string keyCol = shape.HasIntegerKey ? shape.KeyColumns[0] : null;
            long temp = keyCol != null ? (long)op.Key[keyCol] : 0;
            bool isTemp = keyCol != null && TempIds.IsTemp(temp);
            if (isTemp && map.TryGetValue(op.Table, out var known) && known.ContainsKey(temp)) return; // given its number already

            // 1.69.0 (the 1.66.2 rule, kept): what was created WITH an employee who was already here (his contract, his file)
            // stays as the office has it. The office's record is never given a second contract from his PC.
            if (string.Equals(op.Table, "AppSettings", StringComparison.OrdinalIgnoreCase) && map.TryGetValue(SamePeople, out var noted))
            {
                string name = (string)(op.Key["SettingKey"] ?? op.Fields["SettingKey"]);
                if (name != null && name.StartsWith(ToCheckPrefix, StringComparison.Ordinal)
                    && long.TryParse(name.Substring(ToCheckPrefix.Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long who) && noted.ContainsKey(who)) return;
            }
            if (WithEmployee.Contains(op.Table) && op.Fields["EmployeeId"] != null && op.Fields["EmployeeId"].Type == JTokenType.Integer
                && map.TryGetValue(SamePeople, out var already) && already.ContainsKey((long)op.Fields["EmployeeId"])) return;

            // Two PCs created the same thing (same employee and day…): the same record, never two.
            JObject same = FindSame(c, tx, shape, op, keyCol);
            if (same != null)
            {
                JObject sameKey = KeyOf(shape, same);
                var asUpdate = new RowOp { Table = op.Table, Op = "update", Key = sameKey };
                foreach (JProperty p in op.Fields.Properties())
                {
                    if (shape.KeyColumns.Contains(p.Name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (SyncValues.Same(same[p.Name], p.Value)) continue;
                    // A field he left empty on his new record is not a change he made: what the office typed there stays
                    // (his PC receives it with the answer).
                    if (IsEmpty(p.Value) && !IsEmpty(same[p.Name])) continue;
                    asUpdate.Fields[p.Name] = p.Value;
                    asUpdate.Base[p.Name] = JValue.CreateNull(); // he never saw ours: every different field is a conflict
                }
                if (isTemp) AddMap(c, tx, save.DeviceId, op.Table, temp, (long)sameKey[keyCol], map);
                if (asUpdate.Fields.Count > 0) Update(c, tx, save, shape, asUpdate, decisions, history, choice, null, "same-key");
                return;
            }

            // 1.69.0 (the 1.66.2 rule, kept): a new employee from his PC who is already here — same social security number,
            // or same name, first name and birth date — is not created twice. What is typed for him lands on the office's
            // record, and his PC is told in one sentence.
            if (isTemp && string.Equals(op.Table, "Employees", StringComparison.OrdinalIgnoreCase))
            {
                long? person = SamePerson(c, tx, op.Fields);
                if (person != null)
                {
                    AddMap(c, tx, save.DeviceId, op.Table, temp, person.Value, map);
                    if (!map.TryGetValue(SamePeople, out var same1)) map[SamePeople] = same1 = new Dictionary<long, long>();
                    same1[person.Value] = temp;
                    string who = ((string)op.Fields["LastNameFr"] + " " + (string)op.Fields["FirstNameFr"]).Trim();
                    string line = who + " : Déjà présent au bureau (même n° de sécurité sociale, ou même nom, prénom et date de naissance) : non créé une deuxième fois. Ce qui a été saisi pour lui est rattaché à sa fiche.";
                    result.Reason = string.IsNullOrEmpty(result.Reason) ? line : result.Reason + "\n" + line;
                    return;
                }
            }

            var cols = op.Fields.Properties().Where(p => !(isTemp && string.Equals(p.Name, keyCol, StringComparison.OrdinalIgnoreCase))).ToList();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT INTO " + op.Table + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                    + string.Join(",", cols.Select((p, n) => "@p" + n)) + ")";
                for (int n = 0; n < cols.Count; n++) q.Parameters.AddWithValue("@p" + n, SyncValues.ToDb(cols[n].Value));
                q.ExecuteNonQuery();
            }
            JObject key = (JObject)op.Key.DeepClone();
            if (isTemp)
            {
                long fin = c.LastInsertRowId;
                AddMap(c, tx, save.DeviceId, op.Table, temp, fin, map);
                key[keyCol] = fin;
            }
            // One stamp for the whole new record (« * »): every field was written by this save. A field changed later gets its own.
            Stamp(c, tx, op.Table, SyncValues.KeyText(key), RowStamp, save);
        }

        /// <summary>1.69.0: the office's employees an arriving save matched (not a table: never written, never sent back).</summary>
        private const string SamePeople = "~same-people";
        /// <summary>The name of an employee's « à vérifier » note, followed by his number.</summary>
        public const string ToCheckPrefix = "Employee.ToCheck.";
        private static readonly HashSet<string> WithEmployee = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "EmploymentContracts", "EmployeeContractKinds", "LeaveOpeningBalances", "EmployeeElements" };

        /// <summary>
        /// 1.69.0: an employee of the same company already here (not in the bin): same social security number (its digits),
        /// else same French name, first name and birth date. Null when nobody matches.
        /// </summary>
        private static long? SamePerson(SQLiteConnection c, SQLiteTransaction tx, JObject f)
        {
            if (f["CompanyId"] == null || f["CompanyId"].Type == JTokenType.Null) return null;
            string nss = new string(((string)f["Nss"] ?? string.Empty).Where(char.IsDigit).ToArray());
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.Parameters.AddWithValue("@c", SyncValues.ToDb(f["CompanyId"]));
                if (nss.Length > 0)
                {
                    q.CommandText = "SELECT Id, Nss FROM Employees WHERE CompanyId=@c AND IFNULL(IsDeleted,0)=0 AND IFNULL(Nss,'')<>''";
                    using (SQLiteDataReader r = q.ExecuteReader())
                        while (r.Read())
                            if (new string(r.GetString(1).Where(char.IsDigit).ToArray()) == nss) return r.GetInt64(0);
                }
                string last = ((string)f["LastNameFr"] ?? string.Empty).Trim(), first = ((string)f["FirstNameFr"] ?? string.Empty).Trim();
                if (last.Length == 0 || f["BirthDate"] == null || f["BirthDate"].Type == JTokenType.Null) return null;
                q.CommandText = "SELECT Id FROM Employees WHERE CompanyId=@c AND IFNULL(IsDeleted,0)=0 AND UPPER(TRIM(LastNameFr))=UPPER(@l) AND UPPER(TRIM(IFNULL(FirstNameFr,'')))=UPPER(@f) AND substr(BirthDate,1,10)=substr(@b,1,10) LIMIT 1";
                q.Parameters.AddWithValue("@l", last);
                q.Parameters.AddWithValue("@f", first);
                q.Parameters.AddWithValue("@b", Convert.ToString(SyncValues.ToDb(f["BirthDate"]), CultureInfo.InvariantCulture));
                object id = q.ExecuteScalar();
                return id == null || id is DBNull ? (long?)null : Convert.ToInt64(id, CultureInfo.InvariantCulture);
            }
        }

        /// <summary>The stamp that stands for every field of a record not changed since it was created.</summary>
        public const string RowStamp = "*";

        private static void AddMap(SQLiteConnection c, SQLiteTransaction tx, string device, string table, long temp, long fin,
            Dictionary<string, Dictionary<long, long>> map)
        {
            if (!map.TryGetValue(table, out var t)) map[table] = t = new Dictionary<long, long>();
            t[temp] = fin;
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT OR REPLACE INTO SyncIdMap (DeviceId, TableName, TempId, FinalId) VALUES (@d,@t,@temp,@f)";
                q.Parameters.AddWithValue("@d", device);
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@temp", temp);
                q.Parameters.AddWithValue("@f", fin);
                q.ExecuteNonQuery();
            }
        }

        /// <summary>Does the condition of a partial rule hold for these values? (Evaluated by SQLite on the values alone.)</summary>
        private static bool Holds(SQLiteConnection c, SQLiteTransaction tx, string where, JObject fields)
        {
            var cols = fields.Properties().ToList();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT 1 FROM (SELECT " + string.Join(",", cols.Select((p, n) => "@v" + n + " AS \"" + p.Name + "\"")) + ") WHERE " + where;
                for (int n = 0; n < cols.Count; n++) q.Parameters.AddWithValue("@v" + n, SyncValues.ToDb(cols[n].Value));
                try { return q.ExecuteScalar() != null; }
                catch (SQLiteException) { return true; }
            }
        }

        /// <summary>A row already here with the same natural key (a UNIQUE rule of the table), or null.</summary>
        private static JObject FindSame(SQLiteConnection c, SQLiteTransaction tx, TableShape shape, RowOp op, string keyCol)
        {
            if (keyCol == null || !TempIds.IsTemp((long)op.Key[keyCol]))
            {
                JObject here = Read(c, tx, shape, op.Key);
                if (here != null) return here;
            }
            for (int k = 0; k < shape.NaturalKeys.Count; k++)
            {
                string[] natural = shape.NaturalKeys[k];
                string where = shape.NaturalWhere[k];
                if (natural.Any(col => op.Fields[col] == null || op.Fields[col].Type == JTokenType.Null)) continue;
                if (where != null && !Holds(c, tx, where, op.Fields)) continue; // the rule does not cover this row (a deleted one…)
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT * FROM " + op.Table + " WHERE " + string.Join(" AND ", natural.Select((col, n) => "\"" + col + "\"=@n" + n))
                        + (where != null ? " AND (" + where + ")" : "") + " LIMIT 1";
                    for (int n = 0; n < natural.Length; n++) q.Parameters.AddWithValue("@n" + n, SyncValues.ToDb(op.Fields[natural[n]]));
                    using (SQLiteDataReader r = q.ExecuteReader()) if (r.Read()) return Row(r);
                }
            }
            return null;
        }

        private static void Update(SQLiteConnection c, SQLiteTransaction tx, SyncSave save, TableShape shape, RowOp op,
            List<Decision> decisions, List<string[]> history, IDictionary<string, bool> choice, OfficeRules rules, string kind = null)
        {
            string rowKey = SyncValues.KeyText(op.Key);
            JObject here = Read(c, tx, shape, op.Key);
            if (here == null)
            {
                // He changed a record that was deleted here: the administrator decides (it is never re-created silently).
                if (!Chosen(choice, op.Table, rowKey, "*", out bool take))
                {
                    decisions.Add(new Decision("edit-delete", op.Table, rowKey, "*", Summary(op.Fields), null, null));
                    return;
                }
                if (!take) return;
                // Taken: the record comes back as he has it (his fields over what the bin kept).
                JObject kept = FromBin(c, tx, op.Table, rowKey) ?? new JObject();
                foreach (JProperty k in op.Key.Properties()) kept[k.Name] = k.Value;
                foreach (JProperty p in op.Fields.Properties()) kept[p.Name] = p.Value;
                var back = kept.Properties().ToList();
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "INSERT INTO " + op.Table + " (" + string.Join(",", back.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                        + string.Join(",", back.Select((p, n) => "@p" + n)) + ")";
                    for (int n = 0; n < back.Count; n++) q.Parameters.AddWithValue("@p" + n, SyncValues.ToDb(back[n].Value));
                    q.ExecuteNonQuery();
                }
                return;
            }

            if (kind == null && shape.Columns.Contains("IsDeleted"))
            {
                // A delete by flag (« IsDeleted ») against somebody's edit, either way, is the administrator's choice.
                bool deleting = Flag(op.Fields["IsDeleted"], 1) && Flag(op.Base["IsDeleted"], 0);
                bool editingDeleted = op.Fields["IsDeleted"] == null && Flag(op.Base["IsDeleted"], 0) && Flag(here["IsDeleted"], 1);
                if (deleting)
                {
                    var seenOthers = new JObject(op.Base.Properties().Where(p => op.Fields[p.Name] == null));
                    string changed = Changed(here, seenOthers, rules, op.Table);
                    if (changed != null)
                    {
                        if (!Chosen(choice, op.Table, rowKey, "*", out bool take))
                        {
                            decisions.Add(new Decision("delete-edit", op.Table, rowKey, "*", "(supprimé)", changed + " = " + SyncValues.Text(here[changed]), null));
                            return;
                        }
                        if (!take) return;
                    }
                }
                else if (editingDeleted)
                {
                    if (!Chosen(choice, op.Table, rowKey, "*", out bool take))
                    {
                        decisions.Add(new Decision("edit-delete", op.Table, rowKey, "*", Summary(op.Fields), "(supprimé)", null));
                        return;
                    }
                    if (!take) return;
                    op.Fields["IsDeleted"] = 0; // taken: the record comes back with his change
                }
            }

            var set = new JObject();
            foreach (JProperty p in op.Fields.Properties())
            {
                if (rules != null && rules.Hidden(op.Table, p.Name)) continue; // a value his role does not see is never his to change
                JToken ours = here[p.Name], theirs = p.Value, seen = op.Base[p.Name];
                if (SyncValues.Same(ours, theirs)) { if (op.Op != "insert") Stamp(c, tx, op.Table, rowKey, p.Name, save); continue; }
                if (Technical.Contains(p.Name) && p.Name != "IsDeleted") { set[p.Name] = theirs; continue; } // the program's own bookkeeping
                if (kind == null && SyncValues.Same(ours, seen)) { set[p.Name] = theirs; continue; } // nobody else touched it

                // The same field changed on both sides.
                if (MoneyRules.IsMoney(op.Table, p.Name))
                {
                    if (!Chosen(choice, op.Table, rowKey, p.Name, out bool take))
                    {
                        Stamped(c, tx, op.Table, rowKey, p.Name, out string ourAuthor, out string ourUtc, out long? _);
                        decisions.Add(new Decision(kind ?? "money", op.Table, rowKey, p.Name, SyncValues.Text(theirs), SyncValues.Text(ours), ourAuthor) { OurUtc = ourUtc });
                        continue;
                    }
                    if (take) { set[p.Name] = theirs; history.Add(new[] { op.Table, rowKey, p.Name, SyncValues.Text(ours), "", SyncValues.Text(theirs), save.Author }); }
                    else history.Add(new[] { op.Table, rowKey, p.Name, SyncValues.Text(theirs), save.Author, SyncValues.Text(ours), "" });
                    continue;
                }
                // No money: the later save wins (the server's order, never a clock). The other value stays in the history.
                Stamped(c, tx, op.Table, rowKey, p.Name, out string author, out string _, out long? oursSeq);
                // Ours = the number the office had read up to when it wrote (a save it already read is never applied again, so
                // an equal number means a save brought by hand now: it is the later one).
                bool theirsLater = oursSeq.HasValue && save.ServerSeq.HasValue ? save.ServerSeq.Value >= oursSeq.Value
                                 : !Exists(c, tx, op.Table, rowKey, p.Name) || (oursSeq.HasValue && !save.ServerSeq.HasValue);
                if (theirsLater)
                {
                    set[p.Name] = theirs;
                    history.Add(new[] { op.Table, rowKey, p.Name, SyncValues.Text(ours), author, SyncValues.Text(theirs), save.Author });
                }
                else history.Add(new[] { op.Table, rowKey, p.Name, SyncValues.Text(theirs), save.Author, SyncValues.Text(ours), author });
            }
            if (set.Count == 0) return;
            var props = set.Properties().ToList();
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "UPDATE " + op.Table + " SET " + string.Join(",", props.Select((p, n) => "\"" + p.Name + "\"=@v" + n))
                    + " WHERE " + Where(shape, q, op.Key);
                for (int n = 0; n < props.Count; n++) q.Parameters.AddWithValue("@v" + n, SyncValues.ToDb(props[n].Value));
                q.ExecuteNonQuery();
            }
            foreach (JProperty p in props) Stamp(c, tx, op.Table, rowKey, p.Name, save);
        }

        private static void Delete(SQLiteConnection c, SQLiteTransaction tx, SyncSave save, TableShape shape, RowOp op,
            List<Decision> decisions, OfficeRules rules, IDictionary<string, bool> choice)
        {
            string rowKey = SyncValues.KeyText(op.Key);
            JObject here = Read(c, tx, shape, op.Key);
            if (here == null) return; // already gone: a delete is applied once, there is nothing more to do

            // Somebody changed it after he saw it: a delete against an edit is the administrator's choice, never a silent win.
            string changed = Changed(here, op.Fields, rules, op.Table);
            if (changed != null)
            {
                if (!Chosen(choice, op.Table, rowKey, changed, out bool take))
                {
                    decisions.Add(new Decision("delete-edit", op.Table, rowKey, changed, "(supprimé)", SyncValues.Text(here[changed]), null));
                    return;
                }
                if (!take) return; // the administrator keeps the record
            }
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT INTO SyncBin (EntityType, EntityId, Content, DeletedBy, DeletedUtc, SaveId) VALUES (@t,@e,@c,@by,@at,@s)";
                q.Parameters.AddWithValue("@t", op.Table);
                q.Parameters.AddWithValue("@e", rowKey);
                q.Parameters.AddWithValue("@c", here.ToString(Newtonsoft.Json.Formatting.None));
                q.Parameters.AddWithValue("@by", (object)save.Author ?? DBNull.Value);
                q.Parameters.AddWithValue("@at", rules.Now().ToString("o", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("@s", save.SaveId);
                q.ExecuteNonQuery();
            }
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "DELETE FROM " + op.Table + " WHERE " + Where(shape, q, op.Key);
                q.ExecuteNonQuery();
            }
            SyncDeletes.Note(c, tx, op.Table, rowKey);
        }

        /// <summary>The first field somebody changed since he saw the row (values his role does not see are not compared).</summary>
        private static string Changed(JObject here, JObject seen, OfficeRules rules, string table) =>
            seen.Properties().Where(p => here[p.Name] != null && !Technical.Contains(p.Name) && (rules == null || !rules.Hidden(table, p.Name))
                    && !SyncValues.Same(here[p.Name], p.Value))
                .Select(p => p.Name).FirstOrDefault();

        /// <summary>Columns the program fills by itself on every save: a difference there is not somebody's change.</summary>
        private static readonly HashSet<string> Technical = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "UpdatedAtUtc", "RowVersion", "CreatedAtUtc", "IsDeleted", "DeletedAtUtc" };

        private static bool IsEmpty(JToken t) => t == null || t.Type == JTokenType.Null || t.Type == JTokenType.String && string.IsNullOrEmpty((string)t);

        private static bool Flag(JToken t, long v) => t != null && (t.Type == JTokenType.Integer || t.Type == JTokenType.Boolean) && Convert.ToInt64(((JValue)t).Value) == v;

        /// <summary>Deferred links checked before the end: a broken one means something is missing (never written half).</summary>
        /// <summary>The tables a save writes, and every table that points to one of them (a delete can break those).</summary>
        // ------------------------------------------------------------------ decisions, stamps, history

        private sealed class Decision
        {
            public Decision(string kind, string table, string key, string field, string theirs, string ours, string ourAuthor)
            { Kind = kind; Table = table; Key = key; Field = field; Theirs = theirs; Ours = ours; OurAuthor = ourAuthor; }
            public string Kind, Table, Key, Field, Theirs, Ours, OurAuthor, OurUtc;
        }

        private static bool Chosen(IDictionary<string, bool> choice, string table, string key, string field, out bool take)
        {
            take = false;
            return choice != null && choice.TryGetValue(table + "|" + key + "|" + field, out take);
        }

        /// <summary>A save with an open decision waits for it.</summary>
        public static bool Waits(SQLiteConnection c, string saveId)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT COUNT(*) FROM SyncDecisions WHERE SaveId=@s AND State='waiting'";
                q.Parameters.AddWithValue("@s", saveId);
                return Convert.ToInt32(q.ExecuteScalar()) > 0;
            }
        }

        private static void WriteDecisions(SQLiteConnection c, SyncSave save, List<Decision> list, DateTime now)
        {
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                foreach (Decision d in list)
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = @"INSERT INTO SyncDecisions (SaveId, DeviceId, Kind, EntityType, EntityId, Field, TheirValue, TheirAuthor, TheirUtc,
                            OurValue, OurAuthor, OurUtc, State, CreatedUtc) VALUES (@s,@d,@k,@t,@e,@f,@tv,@ta,@tu,@ov,@oa,@ou,'waiting',@now)";
                        q.Parameters.AddWithValue("@s", save.SaveId);
                        q.Parameters.AddWithValue("@d", save.DeviceId);
                        q.Parameters.AddWithValue("@k", d.Kind);
                        q.Parameters.AddWithValue("@t", d.Table);
                        q.Parameters.AddWithValue("@e", d.Key);
                        q.Parameters.AddWithValue("@f", (object)d.Field ?? DBNull.Value);
                        q.Parameters.AddWithValue("@tv", (object)d.Theirs ?? DBNull.Value);
                        q.Parameters.AddWithValue("@ta", (object)save.Author ?? DBNull.Value);
                        q.Parameters.AddWithValue("@tu", (object)save.CreatedUtc ?? DBNull.Value);
                        q.Parameters.AddWithValue("@ov", (object)d.Ours ?? DBNull.Value);
                        q.Parameters.AddWithValue("@oa", (object)d.OurAuthor ?? DBNull.Value);
                        q.Parameters.AddWithValue("@ou", (object)d.OurUtc ?? DBNull.Value);
                        q.Parameters.AddWithValue("@now", now.ToString("o", CultureInfo.InvariantCulture));
                        q.ExecuteNonQuery();
                    }
                tx.Commit();
            }
        }

        /// <summary>Who wrote this field last here, and the server's number of that save (null = not numbered yet: it is later).</summary>
        private static void Stamped(SQLiteConnection c, SQLiteTransaction tx, string table, string key, string field, out string author, out string atUtc, out long? seq)
        {
            author = null; atUtc = null; seq = null;
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT AuthorUser, AtUtc, ServerSeq FROM SyncStamps WHERE TableName=@t AND RowKey=@k AND Field IN (@f, '*') ORDER BY Field='*' LIMIT 1";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@k", key);
                q.Parameters.AddWithValue("@f", field);
                using (SQLiteDataReader r = q.ExecuteReader())
                    if (r.Read())
                    {
                        author = r.IsDBNull(0) ? null : r.GetString(0);
                        atUtc = r.GetString(1);
                        seq = r.IsDBNull(2) ? (long?)null : r.GetInt64(2);
                    }
            }
        }

        private static bool Exists(SQLiteConnection c, SQLiteTransaction tx, string table, string key, string field)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT 1 FROM SyncStamps WHERE TableName=@t AND RowKey=@k AND Field IN (@f, '*')";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@k", key);
                q.Parameters.AddWithValue("@f", field);
                return q.ExecuteScalar() != null;
            }
        }

        public static void Stamp(SQLiteConnection c, SQLiteTransaction tx, string table, string key, string field, SyncSave save) =>
            Stamp(c, tx, table, key, field, save.ServerSeq, save.SaveId, save.Author);

        public static void Stamp(SQLiteConnection c, SQLiteTransaction tx, string table, string key, string field, long? seq, string saveId, string author)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = @"INSERT INTO SyncStamps (TableName, RowKey, Field, ServerSeq, SaveId, AuthorUser, AtUtc) VALUES (@t,@k,@f,@seq,@s,@a,@at)
                    ON CONFLICT(TableName, RowKey, Field) DO UPDATE SET ServerSeq=excluded.ServerSeq, SaveId=excluded.SaveId, AuthorUser=excluded.AuthorUser, AtUtc=excluded.AtUtc";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@k", key);
                q.Parameters.AddWithValue("@f", field);
                q.Parameters.AddWithValue("@seq", (object)seq ?? DBNull.Value);
                q.Parameters.AddWithValue("@s", saveId);
                q.Parameters.AddWithValue("@a", (object)author ?? DBNull.Value);
                q.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
        }

        private static void History(SQLiteConnection c, SQLiteTransaction tx, string[] h, SyncSave save, DateTime now)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = @"INSERT INTO SyncHistory (EntityType, EntityId, Field, OldValue, OldAuthor, NewValue, NewAuthor, SaveId, AtUtc)
                    VALUES (@t,@e,@f,@ov,@oa,@nv,@na,@s,@at)";
                q.Parameters.AddWithValue("@t", h[0]);
                q.Parameters.AddWithValue("@e", h[1]);
                q.Parameters.AddWithValue("@f", h[2]);
                q.Parameters.AddWithValue("@ov", (object)h[3] ?? DBNull.Value);
                q.Parameters.AddWithValue("@oa", string.IsNullOrEmpty(h[4]) ? (object)DBNull.Value : h[4]);
                q.Parameters.AddWithValue("@nv", (object)h[5] ?? DBNull.Value);
                q.Parameters.AddWithValue("@na", string.IsNullOrEmpty(h[6]) ? (object)DBNull.Value : h[6]);
                q.Parameters.AddWithValue("@s", save.SaveId);
                q.Parameters.AddWithValue("@at", now.ToString("o", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
        }

        private static void Mark(SQLiteConnection c, SQLiteTransaction tx, SyncSave save, string result)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT INTO SyncApplied (SaveId, AppliedUtc, DeviceId, ServerSeq, Result) VALUES (@s, @at, @d, @seq, @r)";
                q.Parameters.AddWithValue("@s", save.SaveId);
                q.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                q.Parameters.AddWithValue("@d", save.DeviceId);
                q.Parameters.AddWithValue("@seq", (object)save.ServerSeq ?? DBNull.Value);
                q.Parameters.AddWithValue("@r", result);
                q.ExecuteNonQuery();
            }
        }

        // ------------------------------------------------------------------ rows

        public static JObject Read(SQLiteConnection c, SQLiteTransaction tx, TableShape shape, JObject key)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT * FROM " + shape.Name + " WHERE " + Where(shape, q, key);
                using (SQLiteDataReader r = q.ExecuteReader()) return r.Read() ? Row(r) : null;
            }
        }

        internal static JObject Row(SQLiteDataReader r)
        {
            var o = new JObject();
            for (int n = 0; n < r.FieldCount; n++) o[r.GetName(n)] = SyncValues.ToJ(r.IsDBNull(n) ? null : r.GetValue(n));
            return o;
        }

        internal static JObject KeyOf(TableShape shape, JObject row)
        {
            var k = new JObject();
            foreach (string col in shape.KeyColumns) k[col] = row[col];
            return k;
        }

        public static string Where(TableShape shape, SQLiteCommand q, JObject key)
        {
            var parts = new List<string>();
            int n = 0;
            foreach (JProperty p in key.Properties())
            {
                parts.Add("\"" + p.Name + "\"=@k" + n);
                q.Parameters.AddWithValue("@k" + n, SyncValues.ToDb(p.Value));
                n++;
            }
            return string.Join(" AND ", parts);
        }

        private static JObject FromBin(SQLiteConnection c, SQLiteTransaction tx, string table, string key)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "SELECT Content FROM SyncBin WHERE EntityType=@t AND EntityId=@e AND RestoredUtc IS NULL ORDER BY Id DESC LIMIT 1";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@e", key);
                string s = q.ExecuteScalar() as string;
                return s == null ? null : JObject.Parse(s);
            }
        }

        private static string Summary(JObject fields) =>
            string.Join(", ", fields.Properties().Take(4).Select(p => p.Name + " = " + SyncValues.Text(p.Value)));

        public static void Exec(SQLiteConnection c, SQLiteTransaction tx, string sql)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = sql;
                q.ExecuteNonQuery();
            }
        }
    }
}
