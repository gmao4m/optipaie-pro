using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Online;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>What the strip of an online user shows.</summary>
    public sealed class SyncStatus
    {
        public int Waiting { get; set; }          // saved here, not at the office yet
        /// <summary>1.69.0: of those, the new employees (the 1.66.2 line « Nouveaux employés en attente : N »).</summary>
        public int NewEmployees { get; set; }
        public int OnServer { get; set; }         // of those, already on the server (safe there too)
        public int Decisions { get; set; }        // waiting for the administrator's choice
        public int Refused { get; set; }          // refused by the office, with their reason
        public DateTime? LastDeliveredUtc { get; set; }
        public long ClockOffsetMs { get; set; }
        public bool ClockFar => Math.Abs(ClockOffsetMs) > 5 * 60 * 1000;
        public string VersionProblem { get; set; }
        /// <summary>1.68.0: the program version this PC must install to take what waits for it (null when unknown).</summary>
        public string VersionNeeded
        {
            get
            {
                string[] p = (VersionProblem ?? string.Empty).Split(new[] { ':' }, 3);
                if (p.Length < 2 || p[0] != "newer") return null;
                int.TryParse(p[1], out int schema);
                return SyncVersions.Needed(schema, p.Length > 2 ? p[2] : null);
            }
        }
        public string Diverged { get; set; }
        public List<string> NotArrived { get; set; } = new List<string>();
        public List<string> RefusedReasons { get; set; } = new List<string>();
    }

    /// <summary>
    /// 1.68.0: the online user's side of the change log. A save is written HERE first, with its line in the log, in one
    /// transaction (the same with or without a connection). The log leaves when it can, is applied once at the office, and
    /// its line goes only when the office's answer comes back. What the office changes comes back the same way.
    /// </summary>
    public sealed class MemberSync
    {
        public const int Batch = 100;
        private readonly SqliteConnectionFactory _db;
        private readonly ISyncRelay _relay;
        private readonly Func<byte[], byte[]> _seal, _open;
        private readonly ILogger _log;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);

        public MemberSync(SqliteConnectionFactory db, ISyncRelay relay, Func<byte[], byte[]> seal, Func<byte[], byte[]> open,
            string deviceId, int schema, ILogger log)
        {
            _db = db; _relay = relay; _seal = seal; _open = open; DeviceId = deviceId; Schema = schema; _log = log;
        }

        public string DeviceId { get; }
        public int Schema { get; }

        /// <summary>Null = new entry allowed; otherwise why not (the subscription ended…). What is already typed still leaves.</summary>
        public Func<SectionBusyException> NewEntry { get; set; } = () => null;
        /// <summary>The month (company, year, month) a payroll save belongs to → null when this PC may write it, else why not.</summary>
        public Func<long, int, int, SectionBusyException> Month { get; set; } = (c, y, m) => null;
        /// <summary>True = a save of the users' list (only with the office on the line).</summary>
        public Func<bool> Online { get; set; } = () => true;
        /// <summary>No sending while a month run on this PC is not finished (it may still be undone as a whole).</summary>
        public Func<bool> Hold { get; set; } = () => false;
        /// <summary>This PC's clock (tests set it wrong on purpose).</summary>
        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;
        /// <summary>A whole copy is needed (the chain of changes has a hole).</summary>
        public event Action NeedCopy;
        public event Action<bool> Changed;

        // ------------------------------------------------------------------ the save (inside the program's transaction)

        public SyncSave Record(SQLiteConnection c, SQLiteTransaction tx, byte[] changes, string section, string author)
        {
            List<RowOp> ops = ChangeLog.Ops(c, tx, changes, true);
            if (ops.Count == 0) return null;
            SectionBusyException no = NewEntry();
            if (no != null) throw no;
            if (ops.Any(o => o.Table == "Users") && !Online()) throw new SectionBusyException(SectionBusyReason.UsersOnline);
            foreach (long[] period in Periods(c, tx, ops))
            {
                SectionBusyException month = Month(period[0], (int)period[1], (int)period[2]);
                if (month != null) throw month;
            }
            long offset = ChangeLog.State.GetLong(c, tx, "ClockOffsetMs");
            return ChangeLog.Record(c, tx, ops, DeviceId, author, section, Schema, offset, null, null, ChangeLog.Pending, Clock());
        }

        /// <summary>The months a save writes payroll for (company, year, month).</summary>
        public static List<long[]> Periods(SQLiteConnection c, SQLiteTransaction tx, IEnumerable<RowOp> ops) => SyncMonths.Of(c, tx, ops);

        // ------------------------------------------------------------------ the round: send, receive, apply

        public sealed class Round
        {
            public int Sent, Applied, Results, Skipped;
            public bool Version, Gap;
        }

        /// <summary>No exchange until the returned object is disposed (a whole copy or a month run replaces the file).</summary>
        public IDisposable Pause()
        {
            _one.Wait();
            return new Released(_one);
        }

        private sealed class Released : IDisposable
        {
            private SemaphoreSlim _s;
            public Released(SemaphoreSlim s) { _s = s; }
            public void Dispose() { _s?.Release(); _s = null; }
        }

        /// <summary>Sends what waits and applies what came, until both are done. Throws when the line is down.</summary>
        public async Task<Round> Run(CancellationToken ct)
        {
            var total = new Round();
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                for (int guard = 0; guard < 1000; guard++)
                {
                    List<SyncSave> outbox = Hold() ? new List<SyncSave>() : Pending(Batch);
                    var entries = outbox.Select(s => new RelayEntry
                    {
                        Id = s.SaveId, To = "office", Schema = s.Schema,
                        Body = SyncPacket.Seal(_seal, new JObject { ["k"] = "save", ["save"] = JObject.Parse(Stamp(s).ToJson()) })
                    }).ToList();
                    long mark;
                    using (SQLiteConnection c = _db.CreateOpenConnection()) mark = ChangeLog.State.GetLong(c, null, "PullMark");
                    RelayRound r = await _relay.Sync(entries, mark, mark, Batch, ct).ConfigureAwait(false);
                    using (SQLiteConnection c = _db.CreateOpenConnection())
                    {
                        using (SQLiteTransaction tx = c.BeginTransaction())
                        {
                            foreach (SyncSave s in outbox)
                                if (r.Done.TryGetValue(s.SaveId + "|office", out long seq)) { ChangeLog.SetState(c, tx, s.SaveId, ChangeLog.Sent, seq); total.Sent++; }
                            ChangeLog.State.Set(c, tx, "ClockOffsetMs", ((long)(Clock() - r.ServerNow).TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
                            if (total.Sent > 0) ChangeLog.State.Set(c, tx, "LastSentUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                            tx.Commit();
                        }
                        foreach (RelayEntry e in r.Entries)
                        {
                            if (!Take(c, e, total)) break;
                            ChangeLog.State.Set(c, null, "PullMark", e.Seq.ToString(CultureInfo.InvariantCulture));
                        }
                    }
                    if (total.Version || total.Gap) break;
                    if (outbox.Count < Batch && r.Entries.Count < Batch) break;
                }
                if (total.Applied + total.Results > 0)
                    using (SQLiteConnection c = _db.CreateOpenConnection()) Check(c);
            }
            finally { _one.Release(); }
            if (total.Applied + total.Results + total.Sent > 0) Changed?.Invoke(total.Applied + total.Results > 0);
            return total;
        }

        /// <summary>This PC's program version (tests set another one).</summary>
        public string Program { get; set; } = SyncVersions.ThisProgram;

        private SyncSave Stamp(SyncSave s) { if (string.IsNullOrEmpty(s.App)) s.App = Program; return s; }

        private List<SyncSave> Pending(int max)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection()) return ChangeLog.Saves(c, ChangeLog.Pending).Take(max).ToList();
        }

        /// <summary>False = stop here (a newer program, or a hole): this entry and the next stay on the server.</summary>
        private bool Take(SQLiteConnection c, RelayEntry e, Round total)
        {
            if (e.Schema < SyncVersions.OldestReadable)
            {
                total.Version = true;
                ChangeLog.State.Set(c, null, "VersionProblem", "older:" + e.Schema);
                return false;
            }
            JObject m;
            try { m = SyncPacket.Open(_open, e.Body); }
            catch (Exception ex) { _log.Warn("Sync: unreadable entry " + e.Id + ": " + ex.Message); total.Skipped++; return true; }
            // 1.68.0 range: an office of an older or the same version is always taken; a newer one when all it names
            // exists here. Otherwise this entry and the next wait on the server, and his PC says which version to install.
            if (e.Schema > Schema && !SyncVersions.Fits(c, OpsOf(m)))
            {
                total.Version = true;
                ChangeLog.State.Set(c, null, "VersionProblem", "newer:" + e.Schema + ":" + (string)m["app"]);
                return false;
            }
            ChangeLog.State.Set(c, null, "VersionProblem", "");
            switch ((string)m["k"])
            {
                case "office": return Office(c, e, m, total);
                case "result":
                    MemberApply.Result(c, (string)m["save"], (ApplyOutcome)(int)m["outcome"], m["idMap"] as JObject, m["correction"] as JArray,
                        (string)m["reason"], (long?)m["seq"]);
                    // 1.69.0: a save taken with a sentence for him (« Déjà présent au bureau… », the 1.66.2 notice, kept).
                    if ((ApplyOutcome)(int)m["outcome"] == ApplyOutcome.Applied && !string.IsNullOrEmpty((string)m["reason"]))
                        Note?.Invoke(((string)m["reason"]).Split('\n'));
                    ChangeLog.State.Set(c, null, "LastDeliveredUtc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                    total.Results++;
                    return true;
                default:
                    total.Skipped++;
                    return true;
            }
        }

        /// <summary>What an entry would write here: its rows (office) or the rows of its correction (result).</summary>
        private static IEnumerable<RowOp> OpsOf(JObject m)
        {
            if (m["ops"] is JArray ops) foreach (RowOp op in ops.ToObject<List<RowOp>>()) yield return op;
            if (m["correction"] is JArray fix)
                foreach (JObject item in fix.OfType<JObject>())
                    yield return new RowOp { Table = (string)item["t"], Key = item["k"] as JObject ?? new JObject(), Fields = item["row"] as JObject ?? new JObject() };
        }

        private bool Office(SQLiteConnection c, RelayEntry e, JObject m, Round total)
        {
            long rev = ChangeLog.State.GetLong(c, null, "OfficeRev"), from = (long)m["from"], to = (long)m["to"];
            if (to <= rev) { total.Skipped++; return true; }    // already in the copy he has
            if (from != rev)
            {
                total.Gap = true;                                 // a hole: a whole copy comes, his own saves are kept
                ChangeLog.State.Set(c, null, "NeedCopy", "1");
                NeedCopy?.Invoke();
                return false;
            }
            if (m["ops"] is JArray ops && ops.Count > 0)
            {
                var save = new SyncSave { SaveId = "o:" + e.Id, DeviceId = "office", ServerSeq = e.Seq, Ops = ops.ToObject<List<RowOp>>() };
                MemberApply.Data(c, save);
                total.Applied++;
            }
            ChangeLog.State.Set(c, null, "OfficeRev", to.ToString(CultureInfo.InvariantCulture));
            // The fingerprint is compared only between the same versions: a newer program may have a column more.
            bool samePrint = m["fp"] != null && e.Schema == Schema;
            if (samePrint && m["fp"].Type == JTokenType.String) ChangeLog.State.Set(c, null, "OfficePrint", (string)m["fp"]);
            ChangeLog.State.Set(c, null, "OfficePrintRev", samePrint ? to.ToString(CultureInfo.InvariantCulture) : ChangeLog.State.Get(c, null, "OfficePrintRev"));
            return true;
        }

        /// <summary>
        /// The fingerprint check: when nothing of his is on its way and his copy is at the number the office printed, both
        /// must hold the same records. A difference is written down (the strip shows it; « Réparer » mends it).
        /// </summary>
        public string Check(SQLiteConnection c)
        {
            string print = ChangeLog.State.Get(c, null, "OfficePrint");
            if (string.IsNullOrEmpty(print)) return null;
            if (ChangeLog.State.Get(c, null, "OfficePrintRev") != ChangeLog.State.Get(c, null, "OfficeRev")) return null;
            if (ChangeLog.Count(c, ChangeLog.Pending, ChangeLog.Sent, ChangeLog.Decision) > 0) return null;
            Dictionary<string, string> theirs = SyncFingerprint.Parse(print), mine = SyncFingerprint.Of(c);
            var diff = theirs.Where(t => !mine.TryGetValue(t.Key, out string v) || v != t.Value).Select(t => t.Key).ToList();
            string text = string.Join(", ", diff);
            ChangeLog.State.Set(c, null, "Diverged", text);
            return diff.Count == 0 ? null : text;
        }

        /// <summary>
        /// « Réparer »: his PC against the office's copy of his role (a file the office sent). Record by record, never a
        /// whole copy; his unconfirmed work and the records only he has stay. Then the fingerprint is checked again.
        /// </summary>
        public RepairReport Repair(string officeCopy, string officePrint = null)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                RepairReport r = SyncRepair.Mend(c, officeCopy);
                if (officePrint != null) ChangeLog.State.Set(c, null, "OfficePrint", officePrint);
                // A record only his PC has is never deleted: it is sent to the office again, as a new save (nothing lost).
                if (r.OnlyHereRows.Count > 0)
                    using (SQLiteTransaction tx = c.BeginTransaction())
                    {
                        var ops = r.OnlyHereRows.Select(kv =>
                        {
                            TableShape shape = TableShape.Of(c, kv.Key);
                            var key = new JObject();
                            foreach (string k in shape.KeyColumns) key[k] = kv.Value[k];
                            var fields = new JObject(kv.Value.Properties().Where(p => !shape.KeyColumns.Contains(p.Name)).Select(p => new JProperty(p.Name, p.Value)));
                            return new RowOp { Table = kv.Key, Op = "insert", Key = key, Fields = fields, Base = new JObject() };
                        }).ToList();
                        ChangeLog.Record(c, tx, ops, DeviceId, "réparation", "repair", Schema, ChangeLog.State.GetLong(c, tx, "ClockOffsetMs"), null, null, ChangeLog.Pending, Clock());
                        tx.Commit();
                    }
                string still = Check(c);
                if (still == null) ChangeLog.State.Set(c, null, "Diverged", "");
                return r;
            }
        }

        // ------------------------------------------------------------------ what the strip shows

        /// <summary>1.69.0: sentences the office sent back with a save it took (shown to him once).</summary>
        public event Action<IReadOnlyList<string>> Note;

        public SyncStatus Status()
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                var s = new SyncStatus
                {
                    Waiting = ChangeLog.Count(c, ChangeLog.Pending, ChangeLog.Sent),
                    OnServer = ChangeLog.Count(c, ChangeLog.Sent),
                    Decisions = ChangeLog.Count(c, ChangeLog.Decision),
                    Refused = ChangeLog.Count(c, ChangeLog.Refused),
                    ClockOffsetMs = ChangeLog.State.GetLong(c, null, "ClockOffsetMs"),
                    VersionProblem = Blank(ChangeLog.State.Get(c, null, "VersionProblem")),
                    Diverged = Blank(ChangeLog.State.Get(c, null, "Diverged")),
                };
                string last = ChangeLog.State.Get(c, null, "LastDeliveredUtc");
                if (!string.IsNullOrEmpty(last)) s.LastDeliveredUtc = DateTime.Parse(last, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                List<SyncSave> waiting = ChangeLog.Saves(c, ChangeLog.Pending, ChangeLog.Sent).ToList();
                s.NewEmployees = waiting.Sum(NewEmployeesIn);
                foreach (SyncSave w in waiting.Take(50)) s.NotArrived.Add(Describe(w));
                foreach (SyncSave w in ChangeLog.Saves(c, ChangeLog.Refused).Take(20)) s.RefusedReasons.Add(Describe(w) + " — " + SyncWords.Reason(w.LastError));
                return s;
            }
        }

        private static string Blank(string s) => string.IsNullOrEmpty(s) ? null : s;

        /// <summary>1.69.0: how many employees a save creates (an import is one save with many).</summary>
        public static int NewEmployeesIn(SyncSave s) => s == null ? 0 : s.Ops.Count(o => o.Op == "insert" && o.Table == "Employees");

        /// <summary>One line a person reads: when, and what kind of thing.</summary>
        public static string Describe(SyncSave s)
        {
            DateTime at = DateTime.TryParse(s.CreatedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime t) ? t.ToLocalTime() : DateTime.Now;
            var kinds = s.Ops.Select(o => SyncWords.Table(o.Table)).Distinct().Take(3);
            string verb = s.Ops.All(o => o.Op == "delete") ? "suppression" : s.Ops.All(o => o.Op == "insert") ? "ajout" : "modification";
            return at.ToString("dd/MM HH:mm", CultureInfo.InvariantCulture) + " — " + verb + " : " + string.Join(", ", kinds);
        }

        // ------------------------------------------------------------------ by USB when there is no internet for days

        /// <summary>Writes what has not reached the office yet into one file. The saves stay here until the office answers.</summary>
        public int Export(string path, long userId)
        {
            List<SyncSave> list;
            using (SQLiteConnection c = _db.CreateOpenConnection()) list = ChangeLog.Saves(c, ChangeLog.Pending, ChangeLog.Sent);
            var body = new JObject { ["k"] = "saves", ["saves"] = new JArray(list.Select(s => JObject.Parse(Stamp(s).ToJson()))) };
            var file = new JObject
            {
                ["format"] = SyncFile.Format, ["kind"] = "saves", ["user"] = userId, ["schema"] = Schema,
                ["count"] = list.Count, ["at"] = DateTime.UtcNow, ["body"] = SyncPacket.Seal(_seal, body)
            };
            SyncFile.Write(path, file);
            return list.Count;
        }

        /// <summary>The office's answer, brought back by USB: what it took is confirmed here (as if it came by internet).</summary>
        public int ImportReceipt(string path)
        {
            JObject file = SyncFile.Read(path);
            if ((string)file["kind"] != "receipt") throw new InvalidDataException("not a receipt");
            if ((int)file["schema"] < SyncVersions.OldestReadable) throw new SectionBusyException(SectionBusyReason.OtherVersion);
            JObject body = SyncPacket.Open(_open, (string)file["body"]);
            int n = 0;
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                // A receipt of a newer office whose corrections name a column this PC does not have: nothing is written.
                if ((int)file["schema"] > Schema && !SyncVersions.Fits(c, ((JArray)body["results"]).OfType<JObject>().SelectMany(OpsOf)))
                    throw new SectionBusyException(SectionBusyReason.OtherVersion);
                foreach (JObject m in ((JArray)body["results"]).OfType<JObject>())
                {
                    string state = ChangeLog.StateOf(c, (string)m["save"]);
                    if (state == null || state == ChangeLog.Acked) continue;
                    MemberApply.Result(c, (string)m["save"], (ApplyOutcome)(int)m["outcome"], m["idMap"] as JObject, m["correction"] as JArray,
                        (string)m["reason"], (long?)m["seq"]);
                    n++;
                }
            }
            if (n > 0) Changed?.Invoke(true);
            return n;
        }

        // ------------------------------------------------------------------ a whole copy arrives

        /// <summary>
        /// Before a whole copy replaces his data: his log goes into it, and what he saved that the office has not confirmed
        /// is written into it again. Nothing he typed is lost by a whole copy.
        /// </summary>
        public static void CarryOver(SqliteConnectionFactory from, string newCopy, long userId, long copyRev)
        {
            using (SQLiteConnection to = new SQLiteConnection("Data Source=" + newCopy + ";Version=3;Pooling=False;"))
            {
                to.Open();
                using (SQLiteCommand q = to.CreateCommand()) { q.CommandText = "PRAGMA foreign_keys=OFF"; q.ExecuteNonQuery(); }
                string old = from.DatabasePath.Replace("'", "''");
                using (SQLiteCommand q = to.CreateCommand()) { q.CommandText = "ATTACH DATABASE '" + old + "' AS o"; q.ExecuteNonQuery(); }
                using (SQLiteTransaction tx = to.BeginTransaction())
                {
                    foreach (string t in new[] { "SyncChanges", "SyncApplied", "SyncState", "SyncIdMap", "SyncLeases", "SyncSeen" })
                        using (SQLiteCommand q = to.CreateCommand())
                        {
                            q.Transaction = tx;
                            q.CommandText = "DELETE FROM main." + t + "; INSERT INTO main." + t + " SELECT * FROM o." + t;
                            q.ExecuteNonQuery();
                        }
                    ChangeLog.State.Set(to, tx, "OfficeRev", copyRev.ToString(CultureInfo.InvariantCulture));
                    ChangeLog.State.Set(to, tx, "NeedCopy", "");
                    ChangeLog.State.Set(to, tx, "Diverged", "");
                    tx.Commit();
                }
                using (SQLiteCommand q = to.CreateCommand()) { q.CommandText = "DETACH DATABASE o"; q.ExecuteNonQuery(); }
                Replay(to, ChangeLog.Saves(to, ChangeLog.Pending, ChangeLog.Sent, ChangeLog.Decision));
                TempIds.Prepare(to, userId);
            }
        }

        /// <summary>His saves not confirmed yet, written again (as he made them) into a copy that does not have them.</summary>
        public static void Replay(SQLiteConnection c, IEnumerable<SyncSave> saves)
        {
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                foreach (SyncSave s in saves)
                    foreach (RowOp op in s.Ops)
                    {
                        TableShape shape = TableShape.Of(c, op.Table);
                        using (SQLiteCommand q = c.CreateCommand())
                        {
                            q.Transaction = tx;
                            if (op.Op == "delete")
                                q.CommandText = "DELETE FROM " + op.Table + " WHERE " + OfficeApply.Where(shape, q, op.Key);
                            else if (op.Op == "insert")
                            {
                                var cols = op.Fields.Properties().ToList();
                                q.CommandText = "INSERT OR IGNORE INTO " + op.Table + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                                    + string.Join(",", cols.Select((p, i) => "@p" + i)) + ")";
                                for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@p" + i, SyncValues.ToDb(cols[i].Value));
                            }
                            else
                            {
                                var cols = op.Fields.Properties().ToList();
                                if (cols.Count == 0) continue;
                                q.CommandText = "UPDATE " + op.Table + " SET " + string.Join(",", cols.Select((p, i) => "\"" + p.Name + "\"=@v" + i))
                                    + " WHERE " + OfficeApply.Where(shape, q, op.Key);
                                for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@v" + i, SyncValues.ToDb(cols[i].Value));
                            }
                            q.ExecuteNonQuery();
                        }
                    }
                tx.Commit();
            }
        }
    }

    /// <summary>The file carried on a USB stick (one JSON file; its content is sealed with the online user's code).</summary>
    public static class SyncFile
    {
        public const string Format = "OptiraRH-sync-1";

        public static void Write(string path, JObject file)
        {
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, file.ToString(Formatting.None));
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static JObject Read(string path)
        {
            JObject file = JObject.Parse(File.ReadAllText(path));
            if ((string)file["format"] != Format) throw new InvalidDataException("not a sync file");
            return file;
        }
    }
}
