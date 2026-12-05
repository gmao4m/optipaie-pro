using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Online;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// An online user's PC (1.54.0). He reads and prints from his own copy, with or without a connection. A save goes
    /// to the administrator's PC first and is kept here only if it was accepted there.
    /// </summary>
    public sealed class OnlineMember : IReplicaGate, IDisposable
    {
        private const int BeatSeconds = 15;
        private const int ReplySeconds = 25;

        private readonly IOnlineServer _server;
        private readonly SqliteConnectionFactory _db;
        private readonly ILocalCipher _cipher;
        private readonly ILogger _log;
        private readonly OnlineCode _code;
        private readonly MemberFile _file;
        private readonly string _path, _device;
        private readonly int _schema;

        private readonly object _sync = new object();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> _waiting = new ConcurrentDictionary<string, TaskCompletionSource<JObject>>();
        private readonly BlockingCollection<Action> _work = new BlockingCollection<Action>();
        private readonly ConcurrentQueue<byte[]> _journal = new ConcurrentQueue<byte[]>();
        private Dictionary<string, string> _busy = new Dictionary<string, string>();
        private Stopwatch _since;            // since the administrator's PC last answered
        private long _hostTime, _hostRev, _accepted, _n, _seenCopy;
        private int _hostSchema;
        private bool _month;
        private string _section;
        private DateTime _beat;
        private List<byte[]> _collect;       // the month run's saves, sent as one
        [ThreadStatic] private static string _writing;   // the section of the last save asked on this thread
        [ThreadStatic] private static Stopwatch _asked;  // since then, until that save is made

        public OnlineMember(IOnlineServer server, MemberFile file, string dataDirectory, string deviceId,
            SqliteConnectionFactory replica, ILocalCipher cipher, ILogger log)
        {
            _server = server; _file = file; _db = replica; _cipher = cipher; _log = log;
            _path = OnlineFile.Member(dataDirectory);
            _code = OnlineCode.Parse(file.Code);
            _device = _code.DeviceHash(deviceId);
            _schema = ReplicaCopy.SchemaVersion(replica);
            _seenCopy = file.Rev;
        }

        public long UserId => _file.UserId;
        public int? MaxCompanies => _file.MaxCompanies;

        /// <summary>What he sees is the data of this moment.</summary>
        public DateTime AsOf => _file.AsOfUtc.ToLocalTime();

        /// <summary>The administrator's PC answered a moment ago.</summary>
        public bool Connected { get { Stopwatch s = _since; return s != null && s.Elapsed.TotalSeconds < OnlineHost.AliveSeconds; } }

        /// <summary>Somebody else holds this section right now.</summary>
        public bool IsBusy(string section) => Connected && _busy.ContainsKey(section);

        /// <summary>The data is the administrator's data of this moment.</summary>
        public bool UpToDate => Connected && _file.Rev >= _hostRev;

        /// <summary>The month is being calculated on another PC.</summary>
        public bool MonthRunning => _month && Connected;

        /// <summary>True: the data changed. False: only the connection, the time or the month run.</summary>
        public event Action<bool> Changed;

        /// <summary>The administrator took the access away (or moved it to another PC): the copy must be deleted.</summary>
        public event Action Closed;

        /// <summary>A save is on its way (the desktop shows the waiting cursor).</summary>
        public Action<bool> Saving { get; set; }

        // ------------------------------------------------------------------ joining

        /// <summary>
        /// Type the code, wait for the administrator's « allow », receive the data. Throws
        /// <see cref="OnlineRefusedException"/>: bad_code, refused, revoked, subscription_ended.
        /// </summary>
        public static async Task Join(IOnlineServer server, string typed, string deviceId, string pc, string dataDirectory,
            ILocalCipher cipher, Action<string> step, CancellationToken ct)
        {
            OnlineCode code = OnlineCode.Parse(typed);
            if (code == null) throw new OnlineRefusedException("bad_code");
            string device = code.DeviceHash(deviceId);
            string body = Seal(code, new { type = "join", n = Now(), pc, device });
            await server.Call("member.join", new { token = code.Token, deviceHash = device, body }, ct).ConfigureAwait(false);
            step?.Invoke("waiting");

            JObject r = null;
            do
            {
                if (r != null) await Task.Delay(500, ct).ConfigureAwait(false); // the server waits for the answer, not this loop
                try { r = await server.Call("member.poll", new { token = code.Token, deviceHash = device, wait = 20000 }, ct).ConfigureAwait(false); }
                catch (OnlineRefusedException ex) when (ex.Code == "other_device") { throw new OnlineRefusedException("refused"); }
                catch (HttpRequestException) { r = new JObject(); await Task.Delay(3000, ct).ConfigureAwait(false); }
            }
            while ((string)r["status"] != "active" || (long)r["snapshotRev"] == 0);

            step?.Invoke("receiving");
            long rev = (long)r["snapshotRev"];
            byte[] all = await Download(server, code, device, rev, (int)r["snapshotParts"], ct).ConfigureAwait(false);
            string folder = OnlineFile.MemberData(dataDirectory);
            Directory.CreateDirectory(folder);
            string db = Path.Combine(folder, AppConstants.DatabaseFileName);
            SQLiteConnection.ClearAllPools();
            foreach (string p in new[] { db, db + "-wal", db + "-shm" }) if (File.Exists(p)) File.Delete(p);
            File.WriteAllBytes(db, ReplicaCopy.Unpack(all.Skip(12).ToArray()));
            int max = BitConverter.ToInt32(all, 8);
            OnlineFile.Write(OnlineFile.Member(dataDirectory), new MemberFile
            {
                Code = code.Text, UserId = BitConverter.ToInt64(all, 0), MaxCompanies = max < 0 ? (int?)null : max, Rev = rev,
                AuditTop = ReplicaCopy.AuditTop(new SqliteConnectionFactory(db)), AsOfUtc = Time(rev)
            }, cipher);
        }

        private static async Task<byte[]> Download(IOnlineServer server, OnlineCode code, string device, long rev, int parts, CancellationToken ct)
        {
            var all = new MemoryStream();
            for (int i = 0; i < parts; i++)
            {
                JObject p = await server.Call("member.get", new { token = code.Token, deviceHash = device, rev, part = i }, ct).ConfigureAwait(false);
                byte[] part = code.Open(Convert.FromBase64String((string)p["data"]), "copy|" + rev + "|" + i + "|" + parts);
                all.Write(part, 0, part.Length);
            }
            return all.ToArray();
        }

        // ------------------------------------------------------------------ what the program asks

        public void Start()
        {
            Task.Run(() => Receive(_stop.Token));
            Task.Run(() =>
            {
                try { foreach (Action a in _work.GetConsumingEnumerable(_stop.Token)) try { a(); } catch (Exception ex) { _log.Warn("Online copy: " + ex.Message); } }
                catch (OperationCanceledException) { }
            });
        }

        public void Enter(string section)
        {
            if (_section == section) return;
            _section = section;
            Task.Run(() => Beat());
        }

        /// <summary>Before each save: the plain reason when it cannot happen now.</summary>
        public void BeforeWrite(string section)
        {
            _writing = section;
            _asked = null;
            if (_collect != null) return;
            if (!Connected) throw new SectionBusyException(SectionBusyReason.NoConnection);
            if (_hostSchema != _schema) throw new SectionBusyException(SectionBusyReason.OtherVersion);
            if (_month && SectionGuard.MonthRunSections.Contains(section)) throw new SectionBusyException(SectionBusyReason.PayrollRunning);
            if (_busy.TryGetValue(section, out string name)) throw new SectionBusyException(SectionBusyReason.OtherUser, name);
            if (_file.Rev == 0) throw new SectionBusyException(SectionBusyReason.DataRefreshed);
            for (int i = 0; i < 30 && _file.Rev < _hostRev; i++) Thread.Sleep(100); // changes on their way: a moment
            _asked = Stopwatch.StartNew();
        }

        public void Submit(byte[] changes)
        {
            // A setting the program remembers by itself (the last printer…) is not a save: printing never waits.
            bool asked = _asked != null && _asked.Elapsed.TotalSeconds < 5, business;
            _asked = null;
            using (SQLiteConnection c = _db.CreateOpenConnection())
                business = ReplicaChanges.Tables(c, changes).Any(t => t != "AppSettings" || asked);
            List<byte[]> collect = _collect;
            if (collect != null) { collect.Add(changes); return; }
            if (!business) { _journal.Enqueue(changes); return; } // the journal follows by itself: reading and printing never wait
            Send(changes, _writing ?? "?");
        }

        private void Send(byte[] changes, string section)
        {
            if (!Connected) throw new SectionBusyException(SectionBusyReason.NoConnection);
            JObject r;
            Saving?.Invoke(true);
            try { r = Ask(SaveMessage(changes, section)); }
            finally { Saving?.Invoke(false); }
            if ((bool)r["ok"]) { _accepted = (long)r["rev"]; return; }
            switch ((string)r["reason"])
            {
                case "busy": throw new SectionBusyException(SectionBusyReason.OtherUser, (string)r["name"]);
                case "month": throw new SectionBusyException(SectionBusyReason.PayrollRunning);
                case "denied": throw new SectionBusyException(SectionBusyReason.Refused);
                case "version": throw new SectionBusyException(SectionBusyReason.OtherVersion);
                default: throw new SectionBusyException(SectionBusyReason.DataRefreshed);
            }
        }

        private JObject SaveMessage(byte[] changes, string section) => JObject.FromObject(new
        {
            type = "save", @in = section, schema = _schema, at = _hostTime + (_since?.ElapsedMilliseconds ?? 0),
            changes = Convert.ToBase64String(ReplicaCopy.Pack(changes))
        });

        /// <summary>Sends one question to the administrator's PC and waits for its answer.</summary>
        private JObject Ask(JObject m)
        {
            string id = Guid.NewGuid().ToString("N");
            m["id"] = id;
            var answer = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiting[id] = answer;
            try
            {
                try { Task.Run(() => Post(m)).GetAwaiter().GetResult(); }
                catch (OnlineRefusedException) { throw new SectionBusyException(SectionBusyReason.NoConnection); }
                catch (HttpRequestException ex) when (ex.InnerException is System.Net.WebException w
                    && (w.Status == System.Net.WebExceptionStatus.ConnectFailure || w.Status == System.Net.WebExceptionStatus.NameResolutionFailure))
                {
                    _since = null;
                    throw new SectionBusyException(SectionBusyReason.NoConnection); // it never left this PC
                }
                catch (Exception ex) { _log.Warn("Online save: " + ex.Message); throw Lost(); }
                if (!answer.Task.Wait(TimeSpan.FromSeconds(ReplySeconds))) throw Lost();
                return answer.Task.Result;
            }
            finally { _waiting.TryRemove(id, out answer); }
        }

        /// <summary>Not known whether it arrived: the whole copy is asked again before any other save.</summary>
        private SectionBusyException Lost()
        {
            _since = null;
            _file.Rev = _seenCopy = 0;
            return new SectionBusyException(SectionBusyReason.Unknown);
        }

        // ------------------------------------------------------------------ the month run on this PC

        public IMonthRunHold BeginMonthRun()
        {
            JObject r = Ask(JObject.FromObject(new { type = "hold", on = true }));
            if (!(bool)r["ok"]) throw new SectionBusyException(SectionBusyReason.PayrollRunning);
            var hold = new Hold(this);
            try
            {
                long need = (long)r["rev"];
                for (int i = 0; i < 200 && _file.Rev < need; i++) Thread.Sleep(100); // calculated on the data of this very moment
                if (_file.Rev < need) throw new SectionBusyException(SectionBusyReason.DataRefreshed);
                hold.Begin();
                return hold;
            }
            catch { hold.Dispose(); throw; }
        }

        private sealed class Hold : IMonthRunHold
        {
            private readonly OnlineMember _m;
            private string _before;
            private bool _done;
            public Hold(OnlineMember m) { _m = m; }

            public void Begin()
            {
                string before = Path.Combine(Path.GetDirectoryName(_m._path), "month-" + Guid.NewGuid().ToString("N") + ".db");
                lock (_m._sync)
                {
                    using (SQLiteConnection from = _m._db.CreateOpenConnection())
                    using (var to = new SQLiteConnection("Data Source=" + before + ";Version=3;Pooling=False;"))
                    {
                        to.Open();
                        from.BackupDatabase(to, "main", "main", -1, null, 0);
                    }
                    _before = before;
                    _m._collect = new List<byte[]>();
                }
            }

            public void Complete()
            {
                List<byte[]> saves = _m._collect;
                if (saves.Count > 0)
                {
                    byte[] all;
                    using (SQLiteConnection c = _m._db.CreateOpenConnection()) all = ReplicaChanges.Combine(c, saves);
                    _m.Send(all, "payroll");
                }
                _done = true;
            }

            public void Dispose()
            {
                if (_before != null)
                {
                    if (!_done) ReplicaCopy.Install(_before, _m._db); // refused or interrupted: as if it never started
                    _m._collect = null;
                    try { File.Delete(_before); } catch (IOException) { }
                }
                Task.Run(() => _m.Quiet(JObject.FromObject(new { type = "hold", on = false, id = "" })));
            }
        }

        // ------------------------------------------------------------------ the work in the background

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private static DateTime Time(long rev) => DateTimeOffset.FromUnixTimeMilliseconds(rev).UtcDateTime;
        private static string Seal(OnlineCode code, object m) =>
            Convert.ToBase64String(code.Seal(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(m)), "up"));

        private object Request(string body) => new { token = _code.Token, deviceHash = _device, body };

        private async Task Post(JObject m)
        {
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
            {
                string body;
                lock (_code) { m["n"] = _n = Math.Max(_n + 1, Now()); m["r"] = _file.Rev; body = Seal(_code, m); }
                await _server.Call("member.send", Request(body), limit.Token).ConfigureAwait(false);
            }
        }

        private async Task Quiet(JObject m)
        {
            try { await Post(m).ConfigureAwait(false); } catch (Exception ex) { _log.Warn("Online: " + ex.Message); }
        }

        private Task Beat()
        {
            _beat = DateTime.UtcNow;
            return Quiet(JObject.FromObject(new { type = "beat", section = _section, pc = Environment.MachineName }));
        }

        private async Task Receive(CancellationToken ct)
        {
            long cursor = 0;
            bool was = false;
            while (!ct.IsCancellationRequested)
            {
                int pause = 0;
                try
                {
                    if (DateTime.UtcNow >= _beat.AddSeconds(BeatSeconds)) await Beat().ConfigureAwait(false);
                    int wait = (int)Math.Max(0, (_beat.AddSeconds(BeatSeconds) - DateTime.UtcNow).TotalMilliseconds);
                    JObject r = await _server.Call("member.poll",
                        new { token = _code.Token, deviceHash = _device, cursor, rev = _seenCopy, wait }, ct).ConfigureAwait(false);
                    foreach (JToken m in r["messages"]) { Handle((string)m["body"]); cursor = (long)m["id"]; }
                    long rev = (long)r["snapshotRev"];
                    if (rev > _seenCopy) { _seenCopy = rev; int parts = (int)r["snapshotParts"]; _work.Add(() => Whole(rev, parts)); }
                    while (Connected && _journal.TryPeek(out byte[] line)) { await Post(SaveMessage(line, null)).ConfigureAwait(false); _journal.TryDequeue(out line); }
                }
                catch (OnlineRefusedException ex) when (ex.Code == "revoked" || ex.Code == "other_device") { _stop.Cancel(); Closed?.Invoke(); return; }
                catch (OnlineRefusedException) { _since = null; pause = 60000; } // the subscription ended: he still reads and prints
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception) { _since = null; _beat = default(DateTime); pause = 3000; } // seen at once, and asked again at once
                if (was != Connected) { was = Connected; Changed?.Invoke(false); }
                if (pause > 0) try { await Task.Delay(pause, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }

        private void Handle(string body)
        {
            JObject m;
            try { m = JObject.Parse(Encoding.UTF8.GetString(_code.Open(Convert.FromBase64String(body), "down"))); }
            catch (Exception) { return; }
            long n = (long)m["n"];
            if (n <= _file.LastMessage) return;
            _file.LastMessage = n;

            switch ((string)m["type"])
            {
                case "state":
                    bool month = _month;
                    _busy = m["busy"].ToObject<Dictionary<string, string>>();
                    _month = (bool)m["month"];
                    _hostRev = (long)m["rev"];
                    _hostTime = (long)m["t"];
                    _hostSchema = (int)m["schema"];
                    _file.MaxCompanies = (int?)m["max"];
                    _since = Stopwatch.StartNew();
                    if (_hostRev == _file.Rev) _file.AsOfUtc = DateTime.UtcNow;
                    Save();
                    Changed?.Invoke(false);
                    return;
                case "bye": // the administrator closed the program
                    _since = null;
                    Changed?.Invoke(false);
                    return;
                case "reply":
                    if (_waiting.TryGetValue((string)m["id"], out TaskCompletionSource<JObject> w)) w.TrySetResult(m);
                    return;
                case "delta":
                    _work.Add(() => Part(m));
                    return;
            }
        }

        private void Save() { lock (_file) OnlineFile.Write(_path, _file, _cipher); }

        /// <summary>Never in the middle of a month run: its saves leave as one piece.</summary>
        private void Update(Action apply)
        {
            for (;;)
            {
                lock (_sync) if (_collect == null) { apply(); return; }
                Thread.Sleep(200);
            }
        }

        private void Part(JObject m) => Update(() =>
        {
            if (_file.Rev != (long)m["from"] || _hostSchema != 0 && _hostSchema != _schema) return; // a whole copy follows
            string changes = (string)m["changes"];
            if (changes != null) ReplicaCopy.ApplyDifference(_db, ReplicaCopy.Unpack(Convert.FromBase64String(changes)), _file.AuditTop);
            Received((long)m["to"], changes != null);
        });

        private void Whole(long rev, int parts)
        {
            if (rev <= _file.Rev || rev < _accepted) return;
            byte[] all;
            try { all = Download(_server, _code, _device, rev, parts, _stop.Token).GetAwaiter().GetResult(); }
            catch (OnlineRefusedException) { return; } // replaced by a newer one, announced at the next call
            string tmp = Path.Combine(Path.GetDirectoryName(_path), "new-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                File.WriteAllBytes(tmp, ReplicaCopy.Unpack(all.Skip(12).ToArray()));
                Update(() =>
                {
                    if (ReplicaCopy.SchemaVersion(new SqliteConnectionFactory(tmp)) != _schema) return; // the programs must be updated first
                    SQLiteConnection.ClearAllPools();
                    ReplicaCopy.Install(tmp, _db);
                    Received(rev, true);
                });
            }
            finally { SQLiteConnection.ClearAllPools(); try { foreach (string p in new[] { tmp, tmp + "-wal", tmp + "-shm" }) File.Delete(p); } catch (IOException) { } }
        }

        private void Received(long rev, bool changed)
        {
            _file.Rev = rev;
            _file.AsOfUtc = rev == _hostRev ? DateTime.UtcNow : Time(rev);
            _file.AuditTop = ReplicaCopy.AuditTop(_db);
            Save();
            Changed?.Invoke(changed);
        }

        /// <summary>Closing the program frees his section at once.</summary>
        public void Dispose()
        {
            if (_stop.IsCancellationRequested) return;
            if (Connected) Task.Run(() => Quiet(JObject.FromObject(new { type = "bye" }))).Wait(2000);
            _stop.Cancel();
        }

        /// <summary>Deletes everything the administrator's data left on this PC.</summary>
        public static void Forget(string dataDirectory)
        {
            SQLiteConnection.ClearAllPools();
            try { File.Delete(OnlineFile.Member(dataDirectory)); } catch (IOException) { }
            try { if (Directory.Exists(OnlineFile.MemberData(dataDirectory))) Directory.Delete(OnlineFile.MemberData(dataDirectory), true); } catch (IOException) { }
        }
    }
}
