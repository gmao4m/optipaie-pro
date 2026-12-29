using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OptiPaie.Common.Logging;
using OptiPaie.Data.Context;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>One line of the decision list.</summary>
    public sealed class SyncDecisionRow
    {
        public long Id { get; set; }
        public string SaveId { get; set; }
        public string Kind { get; set; }
        public string What { get; set; }
        public string Field { get; set; }
        public string TheirValue { get; set; }
        public string TheirAuthor { get; set; }
        public string TheirUtc { get; set; }
        public string OurValue { get; set; }
        public string OurAuthor { get; set; }
        public string OurUtc { get; set; }
    }

    /// <summary>One line of the 30-day bin.</summary>
    public sealed class SyncBinRow
    {
        public long Id { get; set; }
        public string What { get; set; }
        public string Key { get; set; }
        public string DeletedBy { get; set; }
        public string DeletedUtc { get; set; }
        public string Summary { get; set; }
    }

    /// <summary>What the office knows of one online user's work.</summary>
    public sealed class SyncMemberLine
    {
        public string MemberId { get; set; }
        public int Waiting { get; set; }
        public int Decisions { get; set; }
        public DateTime? LastUtc { get; set; }
        public List<string> Failures { get; set; } = new List<string>();
    }

    /// <summary>
    /// 1.68.0: the office's side of the change log. What the online users saved arrives (by internet or by USB), is kept
    /// in the inbox, and is applied once, in the server's order, user by user. The answer goes back to each one. Nothing
    /// received is dropped: what cannot be applied yet waits, with its reason.
    /// </summary>
    public sealed class OfficeSync
    {
        public const int Batch = 100;
        public const int KeptCopies = 3;
        public const int BinDays = 30;
        private readonly SqliteConnectionFactory _db;
        private readonly ISyncRelay _relay;
        private readonly ILogger _log;
        private readonly string _copies;
        private readonly SemaphoreSlim _one = new SemaphoreSlim(1, 1);

        public OfficeSync(SqliteConnectionFactory db, ISyncRelay relay, int schema, string copiesFolder, ILogger log)
        {
            _db = db; _relay = relay; Schema = schema; _copies = copiesFolder; _log = log;
        }

        public int Schema { get; }
        /// <summary>The seal / opening with one online user's own code (null = he is not known here any more).</summary>
        public Func<string, Func<byte[], byte[]>> SealFor { get; set; } = m => null;
        public Func<string, Func<byte[], byte[]>> OpenFor { get; set; } = m => null;
        /// <summary>His rights, as the office knows them now (null = he is not known here any more).</summary>
        public Func<string, OfficeRules> RulesFor { get; set; } = m => null;
        /// <summary>Called inside the transaction that applied a save: the office's changes leave for the others.</summary>
        public event Action<bool> Applied;

        // ------------------------------------------------------------------ the round

        public sealed class Round
        {
            public int Received, Applied, Refused, Decisions, Waiting, Sent;
            public bool Version;
        }

        public async Task<Round> Run(CancellationToken ct)
        {
            var total = new Round();
            await _one.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                for (int guard = 0; guard < 1000; guard++)
                {
                    List<KeyValuePair<long, RelayEntry>> outbox = Outbox(Batch);
                    long mark;
                    using (SQLiteConnection c = _db.CreateOpenConnection()) mark = ChangeLog.State.GetLong(c, null, "PullMark");
                    RelayRound r = await _relay.Sync(outbox.Select(o => o.Value).ToList(), mark, mark, Batch, ct).ConfigureAwait(false);
                    using (SQLiteConnection c = _db.CreateOpenConnection())
                    {
                        using (SQLiteTransaction tx = c.BeginTransaction())
                        {
                            foreach (KeyValuePair<long, RelayEntry> o in outbox)
                                if (r.Done.ContainsKey(o.Value.Id + "|" + o.Value.To)) { Exec(c, tx, "DELETE FROM SyncOutbox WHERE Id=@p0", o.Key); total.Sent++; }
                            ChangeLog.State.Set(c, tx, "ClockOffsetMs", ((long)(DateTime.UtcNow - r.ServerNow).TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
                            tx.Commit();
                        }
                        total.Received += Receive(c, r.Entries, out bool version);
                        total.Version |= version;
                    }
                    Round p = Process();
                    total.Applied += p.Applied; total.Refused += p.Refused; total.Decisions += p.Decisions; total.Waiting = p.Waiting;
                    if (total.Version) break;
                    if (outbox.Count < Batch && r.Entries.Count < Batch && Outbox(1).Count == 0) break;
                }
            }
            finally { _one.Release(); }
            return total;
        }

        private List<KeyValuePair<long, RelayEntry>> Outbox(int max)
        {
            var list = new List<KeyValuePair<long, RelayEntry>>();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id, EntryId, ToKey, Body FROM SyncOutbox ORDER BY Id LIMIT " + max.ToString(CultureInfo.InvariantCulture);
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        list.Add(new KeyValuePair<long, RelayEntry>(r.GetInt64(0), new RelayEntry { Id = r.GetString(1), To = r.GetString(2), Body = r.GetString(3), Schema = Schema }));
            }
            return list;
        }

        /// <summary>Something for one online user, in the queue (in the caller's transaction when there is one).</summary>
        public void Enqueue(SQLiteConnection c, SQLiteTransaction tx, string entryId, string memberId, JObject message)
        {
            Func<byte[], byte[]> seal = SealFor(memberId);
            if (seal == null) return; // he is not an online user of this office any more
            Exec(c, tx, "INSERT OR IGNORE INTO SyncOutbox (EntryId, ToKey, Body, CreatedUtc) VALUES (@p0,@p1,@p2,@p3)",
                entryId, memberId, SyncPacket.Seal(seal, message), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
        }

        public int OutboxCount()
        {
            using (SQLiteConnection c = _db.CreateOpenConnection()) return Count(c, "SELECT COUNT(*) FROM SyncOutbox");
        }

        // ------------------------------------------------------------------ receiving: into the inbox, nothing else

        /// <summary>
        /// Keeps each received save in the inbox and moves the reading mark, in one transaction. A save of another version
        /// is kept too: applying decides, save by save (SyncVersions). Only a program without the change log (schema
        /// below 55, which never sends this way) stops here, and the server keeps its entry.
        /// </summary>
        public int Receive(SQLiteConnection c, IEnumerable<RelayEntry> entries, out bool version)
        {
            version = false;
            int n = 0;
            foreach (RelayEntry e in entries)
            {
                if (e.Schema < SyncVersions.OldestReadable)
                {
                    version = true;
                    ChangeLog.State.Set(c, null, "VersionProblem", e.From + ":older:" + e.Schema);
                    break;
                }
                using (SQLiteTransaction tx = c.BeginTransaction())
                {
                    Keep(c, tx, e);
                    ChangeLog.State.Set(c, tx, "PullMark", e.Seq.ToString(CultureInfo.InvariantCulture));
                    tx.Commit();
                }
                n++;
            }
            // (the version line is set and cleared by applying: a newer save that does not fit waits there)
            return n;
        }

        private void Keep(SQLiteConnection c, SQLiteTransaction tx, RelayEntry e)
        {
            Func<byte[], byte[]> open = OpenFor(e.From);
            JObject m = null;
            try { if (open != null) m = SyncPacket.Open(open, e.Body); }
            catch (Exception ex) { _log.Warn("Sync: unreadable save from " + e.From + ": " + ex.Message); }
            string now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            if (m == null || (string)m["k"] != "save")
            {
                // Kept as it is, with its reason: it is never dropped silently.
                Exec(c, tx, "INSERT OR IGNORE INTO SyncInbox (SaveId, DeviceId, ServerSeq, Body, State, Reason, ReceivedUtc) VALUES (@p0,@p1,@p2,@p3,'waiting','unreadable',@p4)",
                    "x:" + e.Id, e.From ?? "?", e.Seq, e.Body, now);
                return;
            }
            SyncSave save = SyncSave.FromJson(m["save"].ToString());
            save.DeviceId = e.From;    // who sent it is what the server says, never what the save says
            save.ServerSeq = e.Seq;    // its order is the server's
            Exec(c, tx, "INSERT OR IGNORE INTO SyncInbox (SaveId, DeviceId, ServerSeq, Body, State, ReceivedUtc) VALUES (@p0,@p1,@p2,@p3,'waiting',@p4)",
                save.SaveId, save.DeviceId, e.Seq, save.ToJson(), now);
        }

        // ------------------------------------------------------------------ applying

        /// <summary>Applies what waits, user by user in his order. Stops for a user at the first save that must wait.</summary>
        public Round Process()
        {
            var total = new Round();
            List<SyncSave> waiting = Inbox("waiting");
            if (waiting.Count == 0) return total;
            SafeCopy();
            var stopped = new HashSet<string>(); // his next saves wait behind one that cannot be applied yet (a record not arrived, a newer version)
            // 1.69.0: a save waiting for the administrator's decision (money, delete against edit…) holds back only what of his
            // touches the same records or what that save created; the rest of his work goes on, in his order. Before, one
            // disputed advance held every later save of his — attendance, leave, new employees — until the decision.
            var held = new Held();
            foreach (SyncSave d in Inbox("decision")) held.Add(d);
            bool any = false;
            string versionWait = null;
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                foreach (SyncSave save in waiting.OrderBy(s => s.ServerSeq).ThenBy(s => s.DeviceSeq))
                {
                    if (stopped.Contains(save.DeviceId)) { total.Waiting++; continue; }
                    if (held.Touches(c, save)) { held.Add(save); Note(c, save.SaveId, "behind-decision"); total.Waiting++; continue; }
                    OfficeRules rules = RulesFor(save.DeviceId);
                    if (rules == null) { Note(c, save.SaveId, "unknown_member"); stopped.Add(save.DeviceId); total.Waiting++; continue; }
                    ChangeLog.State.Set(c, null, "Applying", save.SaveId); // an apply cut by a crash is seen at the next start
                    ApplyResult r = OfficeApply.Apply(c, save, rules);
                    ChangeLog.State.Set(c, null, "Applying", "");
                    switch (r.Outcome)
                    {
                        case ApplyOutcome.Applied:
                        case ApplyOutcome.Duplicate:
                            Done(c, save, r); total.Applied++; any = true; break;
                        case ApplyOutcome.Refused:
                            Done(c, save, r); total.Refused++; break;
                        case ApplyOutcome.Decision:
                            Decide(c, save); held.Add(save); total.Decisions++; break;
                        default: // Waiting (a record of his not arrived yet) or Version: his next saves wait behind it
                            if (r.Outcome == ApplyOutcome.Version) versionWait = save.DeviceId + ":newer:" + save.Schema + ":" + save.App;
                            Note(c, save.SaveId, r.Outcome == ApplyOutcome.Version ? "version:" + save.Schema + ":" + save.App : r.Reason);
                            stopped.Add(save.DeviceId); total.Waiting++; break;
                    }
                }
            }
            using (SQLiteConnection c = _db.CreateOpenConnection()) ChangeLog.State.Set(c, null, "VersionProblem", versionWait ?? "");
            if (any) Applied?.Invoke(true);
            return total;
        }

        private void Done(SQLiteConnection c, SyncSave save, ApplyResult r)
        {
            var answer = new JObject
            {
                ["k"] = "result", ["save"] = save.SaveId, ["outcome"] = (int)r.Outcome, ["reason"] = r.Reason,
                ["idMap"] = r.IdMap, ["correction"] = r.Correction, ["seq"] = save.ServerSeq
            };
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                Exec(c, tx, "UPDATE SyncInbox SET State='done', Reason=@p1, Result=@p2, DoneUtc=@p3 WHERE SaveId=@p0",
                    save.SaveId, (object)r.Reason ?? DBNull.Value, answer.ToString(Newtonsoft.Json.Formatting.None), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                Enqueue(c, tx, "r:" + save.SaveId, save.DeviceId, answer);
                tx.Commit();
            }
        }

        /// <summary>
        /// 1.69.0: the records held by saves waiting for a decision, per online user: a later save of his that touches one
        /// of them (or points to a record such a save created) waits too, so that nothing of his is applied out of order on
        /// the same record. Everything else of his is applied.
        /// </summary>
        private sealed class Held
        {
            private readonly Dictionary<string, HashSet<string>> _rows = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

            /// <summary>Every record the save writes (« Table|key »), the ones it creates included.</summary>
            public void Add(SyncSave s)
            {
                if (!_rows.TryGetValue(s.DeviceId, out HashSet<string> rows)) _rows[s.DeviceId] = rows = new HashSet<string>(StringComparer.Ordinal);
                foreach (RowOp op in s.Ops) rows.Add(Row(op.Table, op.Key));
            }

            /// <summary>The save writes one of those records, or points (by a link of its table) to one of them.</summary>
            public bool Touches(SQLiteConnection c, SyncSave s)
            {
                if (!_rows.TryGetValue(s.DeviceId, out HashSet<string> rows) || rows.Count == 0) return false;
                foreach (RowOp op in s.Ops)
                {
                    if (rows.Contains(Row(op.Table, op.Key))) return true;
                    TableShape shape = TableShape.Of(c, op.Table);
                    foreach (JProperty p in op.Fields?.Properties() ?? Enumerable.Empty<JProperty>())
                        if (p.Value.Type == JTokenType.Integer && shape.Links.TryGetValue(p.Name, out string target)
                            && rows.Contains(target + "|" + ((long)p.Value).ToString(CultureInfo.InvariantCulture)))
                            return true;
                }
                return false;
            }

            private static string Row(string table, JObject key) => table + "|" + SyncValues.KeyText(key ?? new JObject());
        }

        private void Decide(SQLiteConnection c, SyncSave save)
        {
            var answer = new JObject { ["k"] = "result", ["save"] = save.SaveId, ["outcome"] = (int)ApplyOutcome.Decision, ["seq"] = save.ServerSeq };
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                Exec(c, tx, "UPDATE SyncInbox SET State='decision', Reason='decision' WHERE SaveId=@p0", save.SaveId);
                Enqueue(c, tx, "d:" + save.SaveId, save.DeviceId, answer);
                tx.Commit();
            }
        }

        private static void Note(SQLiteConnection c, string saveId, string reason) =>
            Exec(c, null, "UPDATE SyncInbox SET Reason=@p1 WHERE SaveId=@p0", saveId, (object)reason ?? DBNull.Value);

        private List<SyncSave> Inbox(string state)
        {
            var list = new List<SyncSave>();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Body, DeviceId, ServerSeq FROM SyncInbox WHERE State=@s AND SaveId NOT LIKE 'x:%' ORDER BY ServerSeq";
                q.Parameters.AddWithValue("@s", state);
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        SyncSave s = SyncSave.FromJson(r.GetString(0));
                        s.DeviceId = r.GetString(1);
                        s.ServerSeq = r.GetInt64(2);
                        list.Add(s);
                    }
            }
            return list;
        }

        /// <summary>Before applying: a copy of the database file (the last few are kept).</summary>
        private void SafeCopy()
        {
            if (string.IsNullOrEmpty(_copies)) return;
            try
            {
                Directory.CreateDirectory(_copies);
                string path = Path.Combine(_copies, "avant-sync-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture) + ".db");
                using (SQLiteConnection from = _db.CreateOpenConnection())
                using (var to = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
                {
                    to.Open();
                    from.BackupDatabase(to, "main", "main", -1, null, 0);
                }
                foreach (string old in Directory.GetFiles(_copies, "avant-sync-*.db").OrderByDescending(p => p, StringComparer.Ordinal).Skip(KeptCopies))
                    try { File.Delete(old); } catch (IOException) { }
            }
            catch (Exception ex) { _log.Warn("Sync: safety copy: " + ex.Message); }
        }

        /// <summary>At start: an apply cut by a crash. SQLite has undone it; the save is still in the inbox and is applied again.</summary>
        public string Interrupted()
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                string s = ChangeLog.State.Get(c, null, "Applying");
                if (string.IsNullOrEmpty(s)) return null;
                ChangeLog.State.Set(c, null, "Applying", "");
                return s;
            }
        }

        // ------------------------------------------------------------------ the administrator's choices

        public List<SyncDecisionRow> Decisions()
        {
            var list = new List<SyncDecisionRow>();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = @"SELECT Id, SaveId, Kind, EntityType, EntityId, Field, TheirValue, TheirAuthor, TheirUtc, OurValue, OurAuthor, OurUtc
                                  FROM SyncDecisions WHERE State='waiting' ORDER BY Id";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        list.Add(new SyncDecisionRow
                        {
                            Id = r.GetInt64(0), SaveId = r.GetString(1), Kind = SyncWords.Kind(r.GetString(2)),
                            What = SyncWords.Table(r.GetString(3)) + " " + r.GetString(4), Field = S(r, 5),
                            TheirValue = S(r, 6), TheirAuthor = S(r, 7), TheirUtc = S(r, 8), OurValue = S(r, 9), OurAuthor = S(r, 10), OurUtc = S(r, 11)
                        });
            }
            return list;
        }

        /// <summary>
        /// The administrator chose for one line. When every line of that save is chosen, the save is applied with the choices
        /// (nothing else of it waits), and the online user gets the answer.
        /// </summary>
        public ApplyOutcome? Choose(long decisionId, bool takeTheirs, string who)
        {
            string saveId;
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT SaveId FROM SyncDecisions WHERE Id=@id AND State='waiting'";
                    q.Parameters.AddWithValue("@id", decisionId);
                    saveId = q.ExecuteScalar() as string;
                }
                if (saveId == null) return null;
                Exec(c, null, "UPDATE SyncDecisions SET State=@p1, DecidedBy=@p2, DecidedUtc=@p3 WHERE Id=@p0",
                    decisionId, takeTheirs ? "took-theirs" : "kept-ours", (object)who ?? DBNull.Value, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                if (OfficeApply.Waits(c, saveId)) return ApplyOutcome.Decision;

                var choice = new Dictionary<string, bool>(StringComparer.Ordinal);
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT EntityType, EntityId, Field, State FROM SyncDecisions WHERE SaveId=@s";
                    q.Parameters.AddWithValue("@s", saveId);
                    using (SQLiteDataReader r = q.ExecuteReader())
                        while (r.Read()) choice[r.GetString(0) + "|" + r.GetString(1) + "|" + (r.IsDBNull(2) ? "*" : r.GetString(2))] = r.GetString(3) == "took-theirs";
                }
                SyncSave save = Inbox("decision").FirstOrDefault(s => s.SaveId == saveId);
                if (save == null) return null;
                OfficeRules rules = RulesFor(save.DeviceId) ?? new OfficeRules { Schema = Schema };
                ApplyResult result = OfficeApply.Apply(c, save, rules, choice);
                if (result.Outcome == ApplyOutcome.Decision) return ApplyOutcome.Decision; // a new conflict since: it is listed again
                if (result.Outcome == ApplyOutcome.Waiting || result.Outcome == ApplyOutcome.Version) { Note(c, saveId, result.Reason); return result.Outcome; }
                Done(c, save, result);
            }
            Applied?.Invoke(true);
            Process(); // what of his waited behind it goes on
            return ApplyOutcome.Applied;
        }

        // ------------------------------------------------------------------ the 30-day bin

        public List<SyncBinRow> Bin()
        {
            var list = new List<SyncBinRow>();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id, EntityType, EntityId, DeletedBy, DeletedUtc, Content FROM SyncBin WHERE RestoredUtc IS NULL ORDER BY Id DESC";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                        list.Add(new SyncBinRow
                        {
                            Id = r.GetInt64(0), What = SyncWords.Table(r.GetString(1)), Key = r.GetString(2), DeletedBy = S(r, 3), DeletedUtc = S(r, 4),
                            Summary = Summary(JObject.Parse(r.GetString(5)))
                        });
            }
            return list;
        }

        private static string Summary(JObject row)
        {
            string[] names = { "LastNameFr", "FirstNameFr", "WorkDate", "StartDate", "EndDate", "Principal", "Amount", "Name", "Title" };
            var parts = names.Where(n => row[n] != null && row[n].Type != JTokenType.Null).Select(n => SyncValues.Text(row[n])).Take(4);
            return string.Join(" · ", parts);
        }

        /// <summary>Puts a deleted record back, as it was. False = it cannot come back alone (what it belongs to is gone too).</summary>
        public bool Restore(long binId)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                string table, content;
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "SELECT EntityType, Content FROM SyncBin WHERE Id=@id AND RestoredUtc IS NULL";
                    q.Parameters.AddWithValue("@id", binId);
                    using (SQLiteDataReader r = q.ExecuteReader()) { if (!r.Read()) return false; table = r.GetString(0); content = r.GetString(1); }
                }
                var cols = JObject.Parse(content).Properties().ToList();
                try
                {
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "INSERT INTO " + table + " (" + string.Join(",", cols.Select(p => "\"" + p.Name + "\"")) + ") VALUES ("
                            + string.Join(",", cols.Select((p, i) => "@p" + i)) + ")";
                        for (int i = 0; i < cols.Count; i++) q.Parameters.AddWithValue("@p" + i, SyncValues.ToDb(cols[i].Value));
                        q.ExecuteNonQuery();
                    }
                }
                catch (SQLiteException) { return false; } // the same record exists again, or what it points to is gone
                Exec(c, tx, "UPDATE SyncBin SET RestoredUtc=@p1 WHERE Id=@p0", binId, DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                tx.Commit();
            }
            Applied?.Invoke(true);
            return true;
        }

        /// <summary>The bin keeps 30 days. Removes only what is older (never a restored line's record, which is back in the data).</summary>
        public int PurgeBin(DateTime nowUtc)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                // A save applied more than 30 days ago keeps its number, its result and its answer (so a replay stays a no-op,
                // L2); only its body, already in the data, is emptied, so the file does not grow with every save forever.
                Exec(c, null, "UPDATE SyncInbox SET Body='' WHERE State='done' AND Body<>'' AND DoneUtc < @p0",
                    nowUtc.AddDays(-BinDays).ToString("o", CultureInfo.InvariantCulture));
                int gone = Exec(c, null, "DELETE FROM SyncBin WHERE DeletedUtc < @p0", nowUtc.AddDays(-BinDays).ToString("o", CultureInfo.InvariantCulture));
                SyncCompact.Run(c, nowUtc); // after 180 days a finished save keeps only its number (SyncSeen)
                return gone;
            }
        }

        // ------------------------------------------------------------------ what the sync screen shows

        public Dictionary<string, SyncMemberLine> PerMember()
        {
            var d = new Dictionary<string, SyncMemberLine>(StringComparer.Ordinal);
            SyncMemberLine Of(string m) => d.TryGetValue(m, out SyncMemberLine l) ? l : (d[m] = new SyncMemberLine { MemberId = m });
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT DeviceId, State, Reason, ReceivedUtc FROM SyncInbox";
                using (SQLiteDataReader r = q.ExecuteReader())
                    while (r.Read())
                    {
                        SyncMemberLine l = Of(r.GetString(0));
                        string state = r.GetString(1), reason = S(r, 2);
                        DateTime at = DateTime.Parse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                        if (!l.LastUtc.HasValue || at > l.LastUtc) l.LastUtc = at;
                        if (state == "waiting") { l.Waiting++; if (!string.IsNullOrEmpty(reason) && l.Failures.Count < 5) l.Failures.Add(SyncWords.Reason(reason)); }
                        else if (state == "decision") l.Decisions++;
                        else if (reason != null && reason.Length > 0 && l.Failures.Count < 5) l.Failures.Add(SyncWords.Reason(reason));
                    }
            }
            return d;
        }

        // ------------------------------------------------------------------ by USB

        /// <summary>A file of saves brought by hand: kept in the inbox and applied like the ones from the server, once each.</summary>
        public int ImportFile(string path, Func<long, string> memberOfUser)
        {
            JObject file = SyncFile.Read(path);
            if ((string)file["kind"] != "saves") throw new InvalidDataException("not a file of saves");
            if ((int)file["schema"] < SyncVersions.OldestReadable) throw new Core.Online.SectionBusyException(Core.Online.SectionBusyReason.OtherVersion);
            string member = memberOfUser((long)file["user"]);
            Func<byte[], byte[]> open = member == null ? null : OpenFor(member);
            if (open == null) throw new InvalidDataException("unknown user");
            JObject body = SyncPacket.Open(open, (string)file["body"]);
            int n = 0;
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                long mark = ChangeLog.State.GetLong(c, null, "PullMark");
                using (SQLiteTransaction tx = c.BeginTransaction())
                {
                    foreach (JObject s in ((JArray)body["saves"]).OfType<JObject>())
                    {
                        SyncSave save = SyncSave.FromJson(s.ToString());
                        save.DeviceId = member;
                        // Its place in the order: received now, after everything this PC has read from the server.
                        save.ServerSeq = mark;
                        if (Exec(c, tx, "INSERT OR IGNORE INTO SyncInbox (SaveId, DeviceId, ServerSeq, Body, State, ReceivedUtc) VALUES (@p0,@p1,@p2,@p3,'waiting',@p4)",
                                save.SaveId, member, mark, save.ToJson(), DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture)) == 1) n++;
                    }
                    tx.Commit();
                }
            }
            Process();
            return n;
        }

        /// <summary>The answer for one online user, to carry back by hand: what was taken, refused, or waits for a choice.</summary>
        public int ExportReceipt(string path, string memberId, long userId)
        {
            var results = new JArray();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Result FROM SyncInbox WHERE DeviceId=@d AND Result IS NOT NULL ORDER BY ServerSeq";
                q.Parameters.AddWithValue("@d", memberId);
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) results.Add(JObject.Parse(r.GetString(0)));
            }
            Func<byte[], byte[]> seal = SealFor(memberId);
            var file = new JObject
            {
                ["format"] = SyncFile.Format, ["kind"] = "receipt", ["user"] = userId, ["schema"] = Schema, ["count"] = results.Count,
                ["at"] = DateTime.UtcNow, ["body"] = SyncPacket.Seal(seal, new JObject { ["results"] = results })
            };
            SyncFile.Write(path, file);
            return results.Count;
        }

        // ------------------------------------------------------------------ small helpers

        private static string S(SQLiteDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture);

        private static int Count(SQLiteConnection c, string sql)
        {
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = sql; return Convert.ToInt32(q.ExecuteScalar()); }
        }

        private static int Exec(SQLiteConnection c, SQLiteTransaction tx, string sql, params object[] values)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = sql;
                for (int i = 0; i < values.Length; i++) q.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
                return q.ExecuteNonQuery();
            }
        }
    }
}
