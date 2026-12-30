using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Online;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;
using OptiPaie.Data.Sync;
using OptiPaie.Services.Online.Sync;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// The administrator's PC (1.54.0). His database is the only truth: this class sends encrypted copies of it to
    /// the online users, and takes their saves one at a time, whole or not at all. Nothing here runs until the first
    /// user is switched on, and nothing here can stop the administrator from working without a connection.
    /// </summary>
    public sealed class OnlineHost : IDisposable
    {
        /// <summary>The slow safety check of the mailbox. Everything normal arrives by the open connection.</summary>
        public const int CheckMinutes = 15;

        /// <summary>
        /// Silent for longer than this, somebody is asked « still there? » before he may block anyone. The real server
        /// does not always say that a PC left (sleep, cable, Wi-Fi: about a minute; sometimes never), so the presence it
        /// reports is only a hint: what decides is an answer, asked at the moment it matters and never in between.
        /// </summary>
        internal const int QuietSeconds = 5;
        private int _fails;
        private const int AwayMinutes = 15;          // how old the copy of somebody who is away may get
        private const int SaveWindowMs = 20000;      // an older save was already given up by its author
        private const int PartSize = 3000000;
        private const int MaxChanges = 150000;       // more than this does not go through the line: a whole copy does
        private static readonly string[] NoLock = { "dashboard", "archive", "reports", "loansreport", "attestations" };

        private readonly IOnlineServer _server;
        private readonly SqliteConnectionFactory _db;
        private readonly IUnitOfWorkFactory _uow;
        private readonly ILocalCipher _cipher;
        private readonly ILogger _log;
        private readonly string _dir, _path;
        private readonly Func<object> _licence;

        // Lock order: _data, then _who. The administrator's own saves only ever take _who, for microseconds.
        private readonly object _who = new object();
        private readonly object _data;
        private readonly OnlineUser _me = new OnlineUser();
        private readonly Dictionary<string, List<OnlineUser>> _in = new Dictionary<string, List<OnlineUser>>();
        private readonly Dictionary<UserRole, KeyValuePair<long, string>> _copies = new Dictionary<UserRole, KeyValuePair<long, string>>();
        private OnlineUser _month;
        private DateTime _monthUntil;
        private HostFile _file;
        private CancellationTokenSource _stop;
        private bool _closing; // under _who: the program is closing, « bye » has been numbered
        private volatile bool _endTold; // the online users have been told that the subscription ended
        private int _noticing;          // notices on their way (Interlocked)
        private BlockingCollection<Func<Task>> _out;
        private OnlineLine _line;
        private readonly SemaphoreSlim _ring = new SemaphoreSlim(0);
        private DateTime _checked;
        private SQLiteConnection _watch;
        private long _version = -1, _rev, _n;
        private long _dataRev; // the number at which the data last changed: every number since carries the same data
        private int _schema;

        // 1.68.0: the change log. What the online users typed (also offline) arrives here exactly once, in the server's
        // order; what changed here leaves as links of a chain per role. Nobody needs the other PC to be on at the same time.
        private OfficeSync _sync;
        private OfficeChain _chain;
        private OfficeGate _gate;
        private MonthLeases _leases;
        private readonly SemaphoreSlim _syncRing = new SemaphoreSlim(0);
        private volatile bool _dirty = true, _rung = true;
        private long _chainRev;

        /// <summary>1.68.0: the exchange with the online users' change logs (null while the option is off).</summary>
        public OfficeSync Sync => _sync;
        /// <summary>1.68.0: who may calculate a month offline (the administrator, unless he handed it over).</summary>
        public MonthLeases Leases => _leases;
        /// <summary>1.68.0: the last exchange that went through, and the last reason one did not.</summary>
        public DateTime? LastSyncUtc { get; private set; }
        public string SyncProblem { get; private set; }
        /// <summary>1.68.0: something arrived, was decided or failed: the synchronisation screen looks again.</summary>
        public event Action Synced;

        /// <param name="licence">What the server needs to recognise this licence: productKey, licenseKey, deviceId.</param>
        public OnlineHost(IOnlineServer server, SqliteConnectionFactory db, IUnitOfWorkFactory uow, string dataDirectory,
            ILocalCipher cipher, ILogger log, Func<object> licence)
        {
            _server = server; _db = db; _uow = uow; _cipher = cipher; _log = log; _licence = licence;
            _data = db.FileLock;
            _dir = OnlineFile.Folder(dataDirectory);
            _path = OnlineFile.Host(dataDirectory);
            _file = OnlineFile.Read<HostFile>(_path, cipher);
            if (_file != null && _file.Users.Count == 0) _file = null;
        }

        public bool IsOn => _file != null;

        /// <summary>Why the server refuses (« subscription_ended »…), or null.</summary>
        public string Problem { get; private set; }

        public Func<int?> MaxCompanies { get; set; } = () => null;
        public Func<string> AdminName { get; set; } = () => "Admin";

        /// <summary>The full backup taken before anything leaves this PC. False = do not go on.</summary>
        public Func<bool> Backup { get; set; }

        /// <summary>Asks on this screen: name and PC. True = allow.</summary>
        public Func<string, string, Task<bool>> Approve { get; set; }

        /// <summary>True: an online user saved something. False: only who is connected, or the month run, changed.</summary>
        public event Action<bool> Changed;

        public IReadOnlyList<OnlineUser> Users
        {
            get { lock (_who) return _file == null ? new List<OnlineUser>() : _file.Users.ToList(); }
        }

        /// <summary>
        /// 1.55.0: how many online users the subscription key allows (null = not known yet). Nothing is written in the
        /// program: the server says what the key said. This PC is never counted.
        /// </summary>
        public int? Seats { get { lock (_who) return _file?.Seats; } }

        /// <summary>1.55.0: the end of the subscription (UTC), or null (no end, or not known yet). 1.66.0: the first end to come.</summary>
        public DateTime? Until { get { lock (_who) return _file?.UntilUtc; } }

        /// <summary>1.66.0: how many places end on that day; the others go on until their own key's date.</summary>
        public int? Ending { get { lock (_who) return _file?.Ending ?? _file?.Seats; } }

        /// <summary>The first users switched on, within the number of the key, may work; the others wait for a place.</summary>
        private bool Allowed(OnlineUser u)
        {
            lock (_who)
            {
                int? seats = _file?.Seats;
                return seats == null || _file.Users.IndexOf(u) < seats.Value;
            }
        }

        /// <summary>
        /// 1.55.0: tells these users, once, why nothing comes any more (« subscription_ended », « too_many_users »), then
        /// stops listening to them. The line may have just opened (the program starts after the end date): the notice
        /// waits until it is open and on their topics, so it is not lost.
        /// </summary>
        private void Notice(OnlineLine line, IReadOnlyCollection<OnlineUser> users, string code, CancellationToken ct, Action sent = null)
        {
            Interlocked.Increment(ref _noticing); // a second look at the mailbox meanwhile leaves the topics alone (see Receive)
            Task.Run(async () =>
            {
                try
                {
                    for (int i = 0; i < 100 && !line.IsOpen; i++) await Task.Delay(200, ct).ConfigureAwait(false);
                    foreach (OnlineUser u in users) if (u.Key != null) line.Listen(Topic(u), "host");
                    await Task.Delay(1000, ct).ConfigureAwait(false); // joined
                    bool all = true;
                    foreach (OnlineUser u in users) if (u.Key != null) all &= await line.Send(Topic(u), Sealed(u, new { type = "ended", code })).ConfigureAwait(false);
                    if (all) sent?.Invoke();
                    await Task.Delay(1000, ct).ConfigureAwait(false);
                    foreach (OnlineUser u in users) if (u.Key != null && (Problem != null || !Allowed(u))) line.Leave(Topic(u)); // still ended / still outside
                }
                catch (OperationCanceledException) { } // the line was replaced (Retry): the next look tells them again
                catch (Exception ex) { _log.Warn("Online notice: " + ex.Message); }
                finally { Interlocked.Decrement(ref _noticing); }
            });
        }

        /// <summary>One message for him alone, numbered like every other (the same as <see cref="Post"/>, sent at once).</summary>
        private string Sealed(OnlineUser u, object message)
        {
            lock (_who)
            {
                JObject o = JObject.FromObject(message);
                o["n"] = _n = Math.Max(_n + 1, Now());
                return Convert.ToBase64String(u.Key.Seal(Encoding.UTF8.GetBytes(o.ToString(Formatting.None)), "down"));
            }
        }

        /// <summary>He may work again (renewed, or a place was freed): his PC looks at the mailbox at once and goes on.</summary>
        private void Back(OnlineLine line, OnlineUser u, CancellationToken ct)
        {
            u.Outside = false;
            if (u.Key == null) return;
            Task.Run(async () =>
            {
                try
                {
                    for (int i = 0; i < 100 && !line.IsOpen; i++) await Task.Delay(200, ct).ConfigureAwait(false); // the line may have just opened
                    await Task.Delay(1000, ct).ConfigureAwait(false); // and joined his topic
                    await line.Send(Topic(u), string.Empty).ConfigureAwait(false); // « look at your mailbox »: it answers, he goes on
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { _log.Warn("Online notice: " + ex.Message); }
            });
        }

        /// <summary>What the server says of the subscription (« maxUsers », « until »). True = it changed.</summary>
        private bool Plan(HostFile f, JObject r)
        {
            JToken max = r?["maxUsers"], end = r?["until"];
            if (f == null || max == null || max.Type == JTokenType.Null) return false;
            DateTime? until = end == null || end.Type == JTokenType.Null ? (DateTime?)null
                : end.Type == JTokenType.Date ? ((DateTime)end).ToUniversalTime()
                : DateTimeOffset.Parse((string)end, System.Globalization.CultureInfo.InvariantCulture).UtcDateTime;
            JToken some = r["ending"];
            int? ending = some == null || some.Type != JTokenType.Integer ? (int?)null : (int)some;
            lock (_who)
            {
                if (f.Seats == (int)max && f.UntilUtc == until && f.Ending == ending) return false;
                f.Seats = (int)max;
                f.UntilUtc = until;
                f.Ending = ending;
                return true;
            }
        }

        // ------------------------------------------------------------------ the switch and the controls

        /// <summary>Switches one user on. Throws <see cref="OnlineRefusedException"/> with the server's reason.</summary>
        public async Task<OnlineUser> TurnOn(long userId)
        {
            OnlineUser u = Users.FirstOrDefault(x => x.UserId == userId);
            if (u != null) return u;

            HostFile f = _file ?? new HostFile { Secret = OnlineCode.New().Token };
            JObject o = JObject.FromObject(_licence());
            o["hostSecret"] = f.Secret;
            JObject open = await _server.Call("host.open", o, CancellationToken.None).ConfigureAwait(false);
            string ws = (string)open["workspaceId"];
            if (_file == null && Backup != null && !Backup()) throw new OnlineRefusedException("backup_failed");
            if (f.WorkspaceId != null && f.WorkspaceId != ws) lock (_who) f.Users.Clear(); // the server's copy had been erased
            f.WorkspaceId = ws;
            bool plan = Plan(f, open);
            if (_file != null && plan) { Save(); Changed?.Invoke(false); }
            lock (_who) if (f.Seats.HasValue && f.Users.Count >= f.Seats.Value) throw new OnlineRefusedException("too_many_users"); // nothing asked of the server

            OnlineCode code = OnlineCode.New();
            JObject r = await _server.Call("host.add", new { workspaceId = ws, hostSecret = f.Secret, tokenHash = code.TokenHash }, CancellationToken.None).ConfigureAwait(false);
            u = new OnlineUser { UserId = userId, MemberId = (string)r["memberId"], Code = code.Text, Key = code, NeedsCopy = true };
            lock (_who) { f.Users.Add(u); _file = f; }
            Save();
            Start();
            _line.Listen(Topic(u), "host");
            return u;
        }

        /// <summary>
        /// Takes the access away: his copy is deleted on the server and, at his next connection, on his PC. The last one
        /// switched off deletes the whole cloud copy. Without a connection this throws and nothing changes here.
        /// </summary>
        public async Task Remove(long userId)
        {
            OnlineUser u = Users.FirstOrDefault(x => x.UserId == userId);
            if (u == null) return;
            bool last = Users.Count == 1;
            try { await Host(last ? "host.close" : "host.remove", new { memberId = u.MemberId }).ConfigureAwait(false); }
            catch (OnlineRefusedException ex) when (ex.Code == "unknown_host") { } // already gone there
            await Ring(u).ConfigureAwait(false); // he finds out at once
            lock (_who) { _file?.Users.Remove(u); Leave(u); if (last) _file = null; }
            if (u.Key != null) _line?.Leave(Topic(u));
            if (!last) { Save(); Tell(); _ring.Release(); return; } // his place is free at once: somebody waiting for one goes on
            Stop();
            try { File.Delete(_path); } catch (IOException ex) { _log.Warn("Online option: " + ex.Message); }
        }

        /// <summary>His next PC may join with the same code (and must be allowed again).</summary>
        public async Task ResetDevice(long userId)
        {
            OnlineUser u = Users.FirstOrDefault(x => x.UserId == userId);
            if (u == null) return;
            await Host("host.reset", new { memberId = u.MemberId }).ConfigureAwait(false);
            await Ring(u).ConfigureAwait(false);
            _line?.Leave(Topic(u));
            lock (_who) { u.Pc = u.Asking = u.Asked = u.Device = null; u.LastSeenUtc = null; u.Here = false; Leave(u); }
            _line?.Listen(Topic(u), "host");
            Save();
            Tell();
        }

        private Task<JObject> Host(string op, object body, CancellationToken ct = default(CancellationToken))
        {
            JObject o = JObject.FromObject(body);
            HostFile f = _file;
            o["workspaceId"] = f?.WorkspaceId;
            o["hostSecret"] = f?.Secret;
            return _server.Call(op, o, ct);
        }

        private static string Topic(OnlineUser u) => u.Key.Topic(u.Device);

        /// <summary>« Look at your mailbox. »</summary>
        private Task<bool> Ring(OnlineUser u) => _line == null || u.Key == null ? Task.FromResult(false) : _line.Send(Topic(u), string.Empty);

        private void Save()
        {
            lock (_who) if (_file != null) OnlineFile.Write(_path, _file, _cipher);
        }

        // ------------------------------------------------------------------ this PC's own saves

        private string _here; // where the administrator is, also while the option is off

        private bool _away;

        /// <summary>The administrator opened a section.</summary>
        public void Enter(string section)
        {
            _here = section;
            Where();
        }

        /// <summary>Five minutes without touching the program: his section is free for the others until he comes back.</summary>
        public void Away(bool away)
        {
            _away = away;
            Where();
        }

        private void Where()
        {
            if (_stop == null) return;
            bool moved;
            lock (_who) moved = Enter(_me, _away ? null : _here);
            if (moved) Tell();
        }

        /// <summary>Before each save on this PC. Only somebody really connected, right now, can hold a section.</summary>
        public void BeforeWrite(string section)
        {
            if (_stop == null || _taking) return;
            // 1.61.2: the subscription ended: nobody else can write, so nobody else can hold anything. The office saves, always.
            if (Problem != null) return;
            for (int again = 0; ; again++)
            {
                OnlineUser busy, running;
                bool month;
                lock (_who)
                {
                    bool run = SectionGuard.MonthRunSections.Contains(section);
                    if (run && _month == _me) return;
                    month = run && MonthHeldFrom(_me);
                    running = _month;
                    busy = Holder(section);
                }
                if (month)
                {
                    if (again == 0 && !Answers(running)) { lock (_who) if (_month == running) _month = null; Tell(); continue; }
                    throw new SectionBusyException(SectionBusyReason.PayrollRunning);
                }
                // 1.69.0: an online user in the same section no longer stops the administrator's save (field-level merge
                // keeps both; the same money field waits for his decision). `busy` stays for the « who is where » list.
                _ = busy;
                return;
            }
        }

        /// <summary>
        /// Is he really still there? Only asked when he would block somebody, or at the slow check: a PC that vanished
        /// without a word is let go after four seconds without an answer. Never called on the line's own thread.
        /// </summary>
        private bool Answers(OnlineUser u)
        {
            if (u == null || u == _me) return true;
            if (!u.Here) return false;
            DateTime asked = DateTime.UtcNow;
            if (u.LastSeenUtc > asked.AddSeconds(-QuietSeconds)) return true;
            Post(u, new { type = "hi" }); // he answers with where he is
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(100);
                if (u.LastSeenUtc >= asked) return true;
            }
            _log.Warn("Online option: " + Name(u) + " did not answer; his section is free.");
            Gone(u);
            return false;
        }

        private void Gone(OnlineUser u)
        {
            lock (_who) { u.Here = false; Leave(u); }
            Tell();
            Changed?.Invoke(false);
        }

        /// <summary>Somebody else holds this section right now.</summary>
        public bool IsBusy(string section) { lock (_who) { OnlineUser h = Holder(section); return h != null && h != _me; } }

        /// <summary>The month is being calculated on somebody else's PC right now.</summary>
        public bool MonthRunning { get { lock (_who) return MonthHeldFrom(_me); } }

        /// <summary>The short exclusive hold of « Traiter tout le mois » on this PC.</summary>
        public IMonthRunHold BeginMonthRun()
        {
            if (_stop == null) return null;
            lock (_data) // a save being written right now finishes first
            lock (_who)
            {
                if (MonthHeldFrom(_me)) throw new SectionBusyException(SectionBusyReason.PayrollRunning);
                _month = _me;
            }
            Tell();
            return new Hold(this);
        }

        private sealed class Hold : IMonthRunHold
        {
            private readonly OnlineHost _h;
            public Hold(OnlineHost h) { _h = h; }
            public void Complete() { }

            public void Dispose()
            {
                lock (_h._who) if (_h._month == _h._me) _h._month = null;
                _h.Tell();
            }
        }

        // ------------------------------------------------------------------ who is where (always under _who)

        private bool Alive(OnlineUser u) => u == _me || u.Here;

        private OnlineUser Holder(string section) =>
            section != null && _in.TryGetValue(section, out List<OnlineUser> l) ? l.FirstOrDefault(u => Alive(u) && (u == _me || Allowed(u))) : null; // 1.61.2: a user outside the places holds nothing

        private bool MonthHeldFrom(OnlineUser u) =>
            _month != null && _month != u && (_month == _me || Alive(_month) && _monthUntil > DateTime.UtcNow);

        private bool Leave(OnlineUser u)
        {
            bool was = false;
            foreach (List<OnlineUser> l in _in.Values)
            {
                bool first = l.Count > 0 && l[0] == u;
                if (!l.Remove(u)) continue;
                was = true;
                if (first && l.Count > 0) l[0].MustHave = -1; // the next one needs today's data before his first save
            }
            return was;
        }

        private bool Enter(OnlineUser u, string section)
        {
            if (section != null && NoLock.Contains(section)) section = null;
            if (section != null && _in.TryGetValue(section, out List<OnlineUser> now) && now.Contains(u)) return false;
            bool moved = Leave(u);
            if (section == null) return moved;
            if (!_in.TryGetValue(section, out List<OnlineUser> list)) _in[section] = list = new List<OnlineUser>();
            list.RemoveAll(x => !Alive(x));
            if (list.Count == 0) u.MustHave = -1;
            list.Add(u);
            return true;
        }

        private User Account(OnlineUser u)
        {
            using (IUnitOfWork w = _uow.Create())
            {
                User x = w.Users.GetById(u.UserId);
                return x == null || x.IsDeleted || !x.IsActive ? null : x;
            }
        }

        /// <summary>
        /// 1.62.0: the administrator set a new password for a user (« Réinitialiser le mot de passe »): a whole copy carries
        /// the check of the new one, so that his PC asks for it before he chooses his own again.
        /// </summary>
        private void GivenChanged()
        {
            foreach (OnlineUser u in Users)
            {
                User x = Account(u);
                if (x == null) continue;
                string stamp = ReplicaCopy.ResetStamp(x.Salt);
                if (u.GivenStamp == null) { u.GivenStamp = stamp; continue; } // known from now on
                if (!string.Equals(stamp, u.GivenStamp, StringComparison.Ordinal)) { u.GivenStamp = stamp; u.NeedsCopy = true; }
            }
        }

        private string Name(OnlineUser u)
        {
            if (u == _me) return AdminName();
            User x = Account(u);
            return x == null ? "?" : string.IsNullOrWhiteSpace(x.FullName) ? x.Username : x.FullName;
        }

        // ------------------------------------------------------------------ the work in the background

        /// <summary>Does nothing when the option is off.</summary>
        public void Start()
        {
            if (_file == null || _stop != null) return;
            foreach (OnlineUser u in _file.Users) u.Key = u.Key ?? OnlineCode.Parse(u.Code);
            foreach (string p in Directory.GetFiles(_dir, "copy-*")) try { File.Delete(p); } catch (IOException) { }
            _schema = ReplicaCopy.SchemaVersion(_db);
            _db.ReleaseFile = ReleaseFile;
            _out = new BlockingCollection<Func<Task>>();
            _stop = new CancellationTokenSource();
            CancellationToken ct = _stop.Token;
            StartSync(ct);
            lock (_who) Enter(_me, _away ? null : _here);
            BlockingCollection<Func<Task>> q = _out;
            OnlineLine line = _line = _server.Line();
            line.Message += OnMessage;
            line.Person += OnPerson;
            line.Opened += open =>
            {
                if (!open) Alone();
                else
                {
                    if (DateTime.UtcNow > _checked.AddSeconds(10)) _ring.Release(); // something may have been missed
                    RingSync(); // 1.68.0: back on the line: what waits on the server comes in now
                }
            };
            Task.Run(() => Receive(line, ct));
            Task.Run(() => Send(q, ct));
            Task.Run(() => Watch(ct));
            Task.Run(() => SyncLoop(ct));
        }

        // ------------------------------------------------------------------ 1.68.0: the change log

        private OnlineUser UserOf(string memberId) { lock (_who) return _file?.Users.FirstOrDefault(x => x.MemberId == memberId); }

        private void StartSync(CancellationToken ct)
        {
            var relay = new ServerRelay(_server, true, () =>
            {
                HostFile f = _file;
                return new JObject { ["workspaceId"] = f?.WorkspaceId, ["hostSecret"] = f?.Secret };
            });
            _leases = new MonthLeases(_db, relay, MonthLeases.Office);
            // 1.69.1: the online PCs on the line learn at once that a month was handed to one of them or taken back
            // (1.69.0 told nobody: the PC it was handed to kept refusing that month).
            _leases.Moved += (c, y, m) => { foreach (OnlineUser u in Users.Where(Alive)) Post(u, new { type = "lease", c, y, m }); };
            _chain = new OfficeChain(_db, Path.Combine(_dir, "chain"));
            _sync = new OfficeSync(_db, relay, _schema, Path.Combine(_dir, "avant-sync"), _log)
            {
                SealFor = id => { OnlineCode k = UserOf(id)?.Key; return k == null ? null : (Func<byte[], byte[]>)(b => k.Seal(b, "sync")); },
                OpenFor = id => { OnlineCode k = UserOf(id)?.Key; return k == null ? null : (Func<byte[], byte[]>)(b => k.Open(b, "sync")); },
                RulesFor = id =>
                {
                    OnlineUser u = UserOf(id);
                    User a = u == null ? null : Account(u);
                    return a == null ? null : RoleRules.For(a.Role, _schema, id, a.Username);
                }
            };
            _sync.Applied += changed => { _dirty = true; Changed?.Invoke(changed); };
            _gate = new OfficeGate { Author = () => AdminName(), Month = (c, y, m) => _leases.Check(c, y, m) };
            _db.ReplicaGate = _gate; // the administrator's own saves are noted too: what he changed is compared field by field
            SectionGuard.MonthAllowed = (c, y, m) => _leases?.Check(c, y, m);
            string cut = _sync.Interrupted();
            if (cut != null) _log.Warn("Sync: an apply was cut by a stop (" + cut + "): it is applied again, once.");
            try { _sync.PurgeBin(DateTime.UtcNow); } catch (Exception ex) { _log.Warn("Sync bin: " + ex.Message); }
            _dirty = _rung = true;
        }

        /// <summary>A member said « I sent something », or this PC wrote: one exchange soon (several saves go together).</summary>
        public void RingSync() { _rung = true; _syncRing.Release(); }

        /// <summary>« Renvoyer » / « Réparer » on this PC: an exchange at once, not gathered.</summary>
        public void SyncNow() { _now = true; RingSync(); }

        private volatile bool _now;

        /// <summary>
        /// The exchange: what changed here becomes a link for every online user (even those who are away: it waits for them
        /// on the server), then one call sends what waits and brings what they typed. Only when something moved, or every
        /// <see cref="CheckMinutes"/> minutes: an idle company costs nothing.
        /// </summary>
        private async Task SyncLoop(CancellationToken ct)
        {
            int fails = 0;
            var random = new Random();
            while (!ct.IsCancellationRequested)
            {
                int pause = CheckMinutes * 60000;
                try
                {
                    bool published = Publish();
                    if (published || _rung || _sync.OutboxCount() > 0)
                    {
                        _rung = false;
                        OfficeSync.Round r = await _sync.Run(ct).ConfigureAwait(false);
                        if (r.Applied > 0 && Publish()) await _sync.Run(ct).ConfigureAwait(false); // what he typed, to the others
                        if (published || r.Received + r.Sent > 0)
                            _log.Info("Sync office: links " + published + ", received " + r.Received + ", applied " + r.Applied + ", refused " + r.Refused + ", decisions " + r.Decisions + ", waiting " + r.Waiting + ", sent " + r.Sent);
                        LastSyncUtc = DateTime.UtcNow;
                        SyncProblem = null;
                        fails = 0;
                        if (published || r.Sent > 0) TellSync();
                        Synced?.Invoke();
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    _log.Warn("Sync: " + ex.Message);
                    SyncProblem = ex.Message;
                    _rung = true; // asked again: nothing is lost, the server keeps it
                    pause = Math.Min(300000, (5000 << Math.Min(fails++, 6)) + random.Next(0, 3000)); // 5 s, 10 s… 5 min, with a little jitter
                    Synced?.Invoke();
                }
                try { await _syncRing.WaitAsync(pause, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                try { await SyncPace.Gather(_syncRing, () => _now, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; } // a burst of saves goes together
                _now = false;
            }
        }

        /// <summary>What changed here, as one link per role in use, queued for each online user of that role. Local only.</summary>
        private bool Publish()
        {
            if (!_dirty || _chain == null) return false;
            _dirty = false;
            bool any = false;
            List<OnlineUser> users = Users.Where(u => u.Key != null && u.MemberId != null).ToList();
            foreach (OnlineUser u in users) { User a = Account(u); if (a != null) u.Role = a.Role; } // the role his copy is made for
            lock (_data)
            {
                foreach (IGrouping<UserRole, OnlineUser> role in users.GroupBy(u => u.Role))
                {
                    long rev = _chainRev = Math.Max(Math.Max(_chainRev + 1, Now()), _chain.Rev(role.Key) + 1);
                    JObject link = _chain.Next(role.Key, rev);
                    if (link == null) continue;
                    using (SQLiteConnection c = _db.CreateOpenConnection())
                    using (SQLiteTransaction tx = c.BeginTransaction())
                    {
                        string id = "o:" + (int)role.Key + ":" + (long)link["from"] + ":" + (long)link["to"];
                        foreach (OnlineUser u in role) _sync.Enqueue(c, tx, id, u.MemberId, link);
                        tx.Commit();
                    }
                    any = true;
                }
            }
            return any;
        }

        /// <summary>
        /// 1.68.0 « Réparer »: every connected online user's PC asks a fresh copy and mends its data against it, record by
        /// record (never replaced). The others do it when they come back. Then one exchange at once.
        /// </summary>
        public int Repair()
        {
            int n = 0;
            foreach (OnlineUser u in Users.Where(Alive).Where(x => x != _me)) { Post(u, new { type = "repair" }); n++; }
            foreach (OnlineUser u in Users.Where(x => !Alive(x))) u.NeedsCopy = false; // nothing forced on those away: their PC checks by itself
            _dirty = true;
            RingSync();
            return n;
        }

        /// <summary>1.68.0: is this online user's PC on the line now.</summary>
        public bool IsHere(OnlineUser u) => Alive(u);

        /// <summary>« Look at the server »: to the connected users only (the others look when they come back).</summary>
        private void TellSync()
        {
            foreach (OnlineUser u in Users.Where(Alive)) Post(u, new { type = "sync", rev = _chain?.Rev(u.Role) ?? 0 });
        }

        private void Stop()
        {
            CancellationTokenSource s = _stop;
            if (s == null) return;
            _stop = null;
            s.Cancel();
            _line.Dispose();
            if (_db.ReplicaGate == _gate) _db.ReplicaGate = null;
            SectionGuard.MonthAllowed = null;
            lock (_who) { _in.Clear(); _month = null; foreach (OnlineUser u in _file?.Users ?? new List<OnlineUser>()) u.Here = false; }
            lock (_data)
            {
                ReleaseFile();
                foreach (KeyValuePair<long, string> c in _copies.Values) try { File.Delete(c.Value); } catch (IOException) { }
                _copies.Clear();
            }
        }

        /// <summary>A database restore replaces the file: nothing here may keep it open.</summary>
        private void ReleaseFile() { _watch?.Dispose(); _watch = null; _version = -1; }

        /// <summary>Closing the program: the connected users are told at once, so they read « no connection », not a name.</summary>
        public void Dispose()
        {
            if (_stop == null) return;
            Task[] told;
            lock (_who)
            {
                _closing = true;
                told = Users.Where(u => Alive(u) && u.Key != null).Select(u =>
                {
                    JObject o = JObject.FromObject(new { type = "bye", n = _n = Math.Max(_n + 1, Now()) });
                    string body = Convert.ToBase64String(u.Key.Seal(Encoding.UTF8.GetBytes(o.ToString(Formatting.None)), "down"));
                    return _line.Send(Topic(u), body);
                }).ToArray();
            }
            Task.WaitAll(told, 2000);
            Stop();
            _closing = false;
        }

        /// <summary>No line to the server: nobody can save from outside, so nobody holds anything against this PC.</summary>
        private void Alone()
        {
            lock (_who) foreach (OnlineUser u in _file?.Users ?? new List<OnlineUser>()) { u.Here = false; Leave(u); }
            Changed?.Invoke(false);
        }

        /// <summary>Tries again at once (a subscription was just renewed).</summary>
        public void Retry() { Stop(); Start(); } // the reason stays until the server says it is over: then the users are told

        /// <summary>The mailbox: when somebody rings, when the line opens again, and a slow check in between.</summary>
        private async Task Receive(OnlineLine line, CancellationToken ct)
        {
            long cursor = 0;
            while (!ct.IsCancellationRequested)
            {
                int pause = CheckMinutes * 60000;
                try
                {
                    JObject r = await Host("host.poll", new { cursor }, ct).ConfigureAwait(false);
                    _checked = DateTime.UtcNow;
                    bool renewed = Problem != null;
                    if (Plan(_file, r)) { Save(); renewed = true; }
                    if (Problem != null) Problem = null;
                    if (renewed) Changed?.Invoke(false);
                    foreach (JToken m in r["messages"])
                    {
                        OnlineUser u = Users.FirstOrDefault(x => x.MemberId == (string)m["memberId"]);
                        if (u != null && !Mail(u, (string)m["body"])) { pause = 2000; break; } // not now (a month run): it waits there
                        cursor = (long)m["id"];
                    }
                    foreach (JToken m in r["members"]) Presence(m);
                    foreach (OnlineUser u in Users)
                    {
                        if (Allowed(u)) { line.Listen(Topic(u), "host"); if (renewed || u.Outside) Back(line, u, ct); continue; }
                        if (!u.Outside) { u.Outside = true; Notice(line, new[] { u }, "too_many_users", ct); } // told once, at once
                        else line.Leave(Topic(u));
                    }
                    _fails = 0;
                    foreach (OnlineUser u in Users.Where(x => x.Here && !(x.LastSeenUtc > DateTime.UtcNow.AddMinutes(-CheckMinutes))).ToList())
                        _ = Task.Run(() => Answers(u)); // still there? once per slow check, only for the silent ones
                }
                catch (OnlineRefusedException ex)
                {
                    List<OnlineUser> all = Users.ToList();
                    if (Problem != ex.Code)
                    {
                        Problem = ex.Code;
                        _endTold = false;
                        _log.Warn("Online option: " + ex.Code);
                    }
                    // The online users read one calm sentence at once (again if the line was replaced before it left).
                    // This PC goes on exactly as before.
                    if (!_endTold && Volatile.Read(ref _noticing) == 0) Notice(line, all, "subscription_ended", ct, () => _endTold = true);
                    else if (Volatile.Read(ref _noticing) == 0) foreach (OnlineUser u in all) line.Leave(Topic(u));
                    Alone();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    _log.Warn("Online option, no connection: " + ex.Message);
                    pause = Math.Min(180000, 5000 << Math.Min(_fails++, 5)); // a hiccup of the server: 5 s, 10 s, 20 s… up to 3 minutes
                }
                line.Start(); // after the first look: what was left for this PC comes first
                try { await _ring.WaitAsync(pause, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                while (_ring.Wait(0)) { }
            }
        }

        private void Run(OnlineUser u, Func<Task> work) => Task.Run(async () =>
        {
            try { await work().ConfigureAwait(false); }
            catch (Exception ex) { u.Asked = null; _log.Warn("Online option: " + ex.Message); }
        });

        private void Presence(JToken m)
        {
            OnlineUser u = Users.FirstOrDefault(x => x.MemberId == (string)m["id"]);
            if (u == null) return;
            if (Account(u) == null) // deleted or deactivated in the users screen: his access ends with it
            {
                if (u.Asked == "removing") return;
                u.Asked = "removing";
                Run(u, async () => { await Remove(u.UserId).ConfigureAwait(false); Changed?.Invoke(false); });
                return;
            }
            if ((long)m["rev"] > _rev) _rev = (long)m["rev"] + 1;
            string device = (string)m["deviceHash"];
            if ((string)m["status"] == "active" && u.Device == null) u.Device = device; // the program stopped just after the « allow »
            if ((string)m["status"] == "active" && u.Asking != null && u.Asking == u.Device)
            {
                // 1.61.1: his join, already allowed, was read again after a restart: he is connected, not « pas encore connecté »
                u.Asking = u.Asked = null;
                Save();
                Changed?.Invoke(false);
            }
            if ((string)m["status"] != "waiting" || device == null || u.Asking != device || u.Asked == device || Approve == null) return;
            u.Asked = device;
            Run(u, async () =>
            {
                bool yes = await Approve(Name(u), u.Pc).ConfigureAwait(false);
                if (yes)
                {
                    await Upload(u, CancellationToken.None).ConfigureAwait(false); // today's data, with today's permissions
                    await Host("host.approve", new { memberId = u.MemberId, deviceHash = device }).ConfigureAwait(false);
                }
                else
                {
                    await Host("host.reset", new { memberId = u.MemberId }).ConfigureAwait(false);
                    u.Pc = null;
                }
                await Ring(u).ConfigureAwait(false);
                if (yes)
                {
                    _line.Leave(Topic(u));
                    u.Device = device;
                    _line.Listen(Topic(u), "host");
                }
                u.Asked = u.Asking = null;
                Save();
                Changed?.Invoke(false);
            });
        }

        private OnlineUser Of(string topic) => Users.FirstOrDefault(u => u.Key != null && Topic(u) == topic);

        private void OnPerson(string topic, string who, bool here)
        {
            OnlineUser u = Of(topic);
            if (u == null || who != "member" || u.Device == null) return;
            u.LastMessage = 0; // a new conversation
            if (here) { Post(u, new { type = "hi" }); return; } // he answers with where he is
            Gone(u);
        }

        private JObject Read(OnlineUser u, string body, string purpose, ref long last)
        {
            JObject m;
            try { m = JObject.Parse(Encoding.UTF8.GetString(u.Key.Open(Convert.FromBase64String(body), purpose))); }
            catch (Exception) { return null; } // not from his code: ignored
            if ((string)m["type"] != "join" && (long)m["n"] <= last) return null; // already handled, or sent twice
            last = (long)m["n"];
            return m;
        }

        /// <summary>One message of the mailbox. False = not now, keep it there.</summary>
        private bool Mail(OnlineUser u, string body)
        {
            long last = u.LastMail;
            JObject m = Read(u, body, "mail", ref last);
            if (m == null) return true;
            if ((string)m["type"] == "join")
            {
                u.Pc = (string)m["pc"];
                if (u.Device == null || (string)m["device"] != u.Device) u.Asking = (string)m["device"]; // 1.61.1: the PC already allowed is not asking again
            }
            else if ((string)m["type"] == "left")
            {
                User account = Account(u);
                if (account != null && !TakeLeft(u, account, m)) return false;
            }
            else Handle(u, m);
            u.LastMail = last;
            Save();
            return true;
        }

        private void OnMessage(string topic, string body)
        {
            OnlineUser u = Of(topic);
            if (u == null) return;
            if (body.Length == 0) { _ring.Release(); return; }
            if (u.Device == null) return;
            JObject m = Read(u, body, "up", ref u.LastMessage);
            if (m != null) Handle(u, m);
        }

        private void Handle(OnlineUser u, JObject m)
        {
            string type = (string)m["type"];
            if (type == "bye") { Gone(u); return; }

            User account = Account(u);
            if (account == null) return;
            bool arrived = !Alive(u), moved = false;
            u.Here = true;
            u.LastSeenUtc = DateTime.UtcNow;
            u.Pc = (string)m["pc"] ?? u.Pc;
            u.Rev = (long)m["r"];
            if (u.Rev > _rev) _rev = u.Rev + 1; // this PC's clock was put back
            if (arrived || u.Rev != u.Sent && DateTime.UtcNow > u.SentAt.AddSeconds(30)) u.Sent = u.Rev; // something was lost on the way
            if (u.Role != account.Role) { u.Role = account.Role; u.NeedsCopy = true; }
            // 1.68.0: his PC holds no copy at a point of the chain (a hole, or a repair): a whole copy, at most every 30 s.
            if (u.Rev == 0 && !u.NeedsCopy && DateTime.UtcNow > u.CopySent.AddSeconds(30)) u.NeedsCopy = true;
            if (type == "beat") lock (_who) moved = Enter(u, (string)m["section"]);

            switch (type)
            {
                case "beat":
                    Refresh();
                    if (moved || arrived) Tell(); else Tell(u);
                    if (arrived) { Save(); Changed?.Invoke(false); RingSync(); } // 1.68.0: he may have typed while away
                    return;
                case "hold": Month(u, m); return;
                case "save": Take(u, account, m); return;
                case "sync": RingSync(); return; // 1.68.0: he sent something to the server
            }
        }

        private void Month(OnlineUser u, JObject m)
        {
            bool on = (bool)m["on"], ok = true;
            lock (_data)
            lock (_who)
            {
                if (!on) { if (_month == u) _month = null; }
                else if (MonthHeldFrom(u) || !AccessPolicy.IsAllowed(u.Role, Permission.RunPayroll)) ok = false;
                else { _month = u; _monthUntil = DateTime.UtcNow.AddMinutes(3); } // releases by itself whatever happens
            }
            Refresh();
            Reply(u, m, ok, ok ? null : "month", null);
            Tell();
            Changed?.Invoke(false);
        }

        [ThreadStatic] private static bool _taking;

        /// <summary>What he entered while this program was closed. False = later (the month is being calculated).</summary>
        private bool TakeLeft(OnlineUser u, User account, JObject m)
        {
            lock (_data)
            {
                lock (_who) if (_month != null) return false;
                _taking = true; // additions do not wait for whoever is in the section
                try { if (!OnlineLeft.Take(_db, _dir, account, m, _log)) return false; }
                finally { _taking = false; }
            }
            Changed?.Invoke(true);
            return true;
        }

        /// <summary>One save of an online user: every check, then all of it or none of it.</summary>
        private void Take(OnlineUser u, User account, JObject m)
        {
            // Its author stopped waiting: applying it now would write something he believes was not saved.
            if (Now() - (long)m["at"] > SaveWindowMs) return;

            string section = (string)m["in"], reason = null, name = null; // no section = journal lines only
            if ((int)m["schema"] != _schema) reason = "version";
            else
                lock (_data)
                {
                    Version();
                    lock (_who)
                    {
                        bool run = SectionGuard.MonthRunSections.Contains(section);
                        OnlineUser holder = Holder(section);
                        if (run && MonthHeldFrom(u)) reason = "month";
                        else if (holder != null && holder != u && !(run && _month == u))
                        {
                            reason = "busy";
                            name = Name(holder);
                            if (holder != _me) Task.Run(() => Answers(holder)); // not on the line's thread: his answer comes through it
                        }
                        if (u.MustHave < 0) u.MustHave = _rev;
                        if (reason == null && section != null && u.Rev < u.MustHave) reason = "stale";
                    }
                    if (reason == null)
                    {
                        byte[] changes = ReplicaCopy.Unpack(Convert.FromBase64String((string)m["changes"]));
                        using (SQLiteConnection c = _db.CreateOpenConnection())
                        {
                            List<long> erased = ReplicaChanges.ErasedEmployees(c, changes);
                            if (erased.Count > 0)
                            {
                                // 1.67.0 « Supprimer définitivement »: done here, with everything he has here, and into this PC's bin.
                                if (!AccessPolicy.IsAllowed(account.Role, Permission.EditEmployees)) reason = "denied";
                                else
                                    using (SQLiteTransaction tx = c.BeginTransaction())
                                    {
                                        foreach (long id in erased)
                                            OptiPaie.Data.Repositories.EmployeeEraser.Erase(c, tx, id, account.Username, DateTime.UtcNow, true);
                                        tx.Commit();
                                    }
                            }
                            else if (ReplicaChanges.Tables(c, changes).Any(t => !TableRights.Allows(account.Role, t))) reason = "denied";
                            else if (!ReplicaChanges.Apply(c, changes))
                            {
                                reason = "stale";
                                if (u.Rev == _rev) u.NeedsCopy = true;
                            }
                        }
                        Version();
                    }
                }
            Save(); // his message number: never taken twice, even after a restart
            Reply(u, m, reason == null, reason, name);
            Refresh();
            Tell();
            if (reason == null && section != null) Changed?.Invoke(true);
        }

        // ------------------------------------------------------------------ what goes to the online users

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        private void Post(OnlineUser u, object message)
        {
            if (_stop == null || u.Key == null || u.Device == null)
            {
                OnlineLine.Trace?.Invoke("office not sent " + JObject.FromObject(message)["type"] + (_stop == null ? " (stopped)" : u.Key == null ? " (no key)" : " (no device)")); // tests only
                return;
            }
            OnlineLine.Trace?.Invoke("office posts " + JObject.FromObject(message)["type"] + " to " + u.MemberId); // tests only: null in the program
            lock (_who) // numbered and queued in the same order
            {
                if (_closing) return; // « bye » was the last word: nothing numbered after it may wake him again
                JObject o = JObject.FromObject(message);
                o["n"] = _n = Math.Max(_n + 1, Now());
                string body = Convert.ToBase64String(u.Key.Seal(Encoding.UTF8.GetBytes(o.ToString(Formatting.None)), "down"));
                _out.Add(() => _line.Send(Topic(u), body));
            }
        }

        private void Reply(OnlineUser u, JObject m, bool ok, string reason, string name) =>
            Post(u, new { type = "reply", id = (string)m["id"], ok, reason, name, rev = _rev });

        private void Tell()
        {
            foreach (OnlineUser u in Users.Where(Alive)) Tell(u);
        }

        private void Tell(OnlineUser u)
        {
            var busy = new Dictionary<string, string>();
            bool month;
            lock (_who)
            {
                foreach (string s in _in.Keys)
                {
                    OnlineUser h = Holder(s);
                    if (h != null && h != u) busy[s] = Name(h);
                }
                month = MonthHeldFrom(u);
            }
            Post(u, new { type = "state", busy, month, rev = _chain?.Rev(u.Role) ?? _rev, t = Now(), schema = _schema, max = MaxCompanies() });
        }

        private async Task Send(BlockingCollection<Func<Task>> q, CancellationToken ct)
        {
            try
            {
                foreach (Func<Task> f in q.GetConsumingEnumerable(ct))
                    try { await f().ConfigureAwait(false); }
                    catch (Exception ex) { _log.Warn("Online option, sending: " + ex.Message); }
            }
            catch (OperationCanceledException) { }
        }

        /// <summary>Looks at the database once a second (one number to read) and sends what changed.</summary>
        private async Task Watch(CancellationToken ct)
        {
            long away = 0;
            DateTime awayAt = DateTime.UtcNow;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (Refresh()) Tell();

                    // Those who are away find a recent copy when they come back, even if this PC is off by then.
                    if (away == 0) away = _rev;
                    if (Problem == null && _rev != away && DateTime.UtcNow > awayAt.AddMinutes(AwayMinutes))
                    {
                        foreach (OnlineUser u in Users.Where(x => !Alive(x))) u.NeedsCopy = true;
                        away = _rev;
                        awayAt = DateTime.UtcNow;
                    }
                    foreach (OnlineUser u in Users.Where(x => x.NeedsCopy && Problem == null && DateTime.UtcNow > x.CopySent.AddSeconds(10)))
                        await Upload(u, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex) { _log.Warn("Online option: " + ex.Message); }
                try { await Task.Delay(1000, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }

        /// <summary>Gives the data a new number when anything was written since the last look.</summary>
        private bool Version()
        {
            if (_watch == null) _watch = _db.CreateOpenConnection();
            using (SQLiteCommand q = _watch.CreateCommand())
            {
                q.CommandText = "PRAGMA data_version";
                long v = Convert.ToInt64(q.ExecuteScalar());
                if (v == _version) return false;
                _version = v;
            }
            _rev = Math.Max(_rev + 1, Now());
            _dataRev = _rev;
            return true;
        }

        /// <summary>
        /// When the data changed. 1.68.0: the changed rows no longer go to each connected user from here: they leave as a link
        /// of the chain (<see cref="Publish"/>), which waits on the server for those who are away.
        /// </summary>
        private bool Refresh()
        {
            lock (_data)
            {
                if (_stop == null) return false;
                bool changed = Version();
                if (changed)
                {
                    GivenChanged();
                    _dirty = true;
                    _syncRing.Release();
                }
                return changed;
            }
        }

        private string NewCopy(UserRole role, bool compact)
        {
            string path = Path.Combine(_dir, "copy-" + (int)role + "-" + Guid.NewGuid().ToString("N") + ".db");
            ReplicaCopy.Create(_db, path, role, compact);
            return path;
        }

        /// <summary>The whole copy, for one user: compressed, encrypted with his key, then sent in parts.</summary>
        private async Task Upload(OnlineUser u, CancellationToken ct)
        {
            User account = Account(u);
            if (account == null) return;
            byte[] packed;
            long rev;
            lock (_data)
            {
                if (_stop == null) return;
                Refresh();
                u.Role = account.Role;
                // 1.68.0: the copy is the head of his role's chain: from there, the links follow without a hole.
                _dirty = true;
                Publish();
                if (!_chain.Has(account.Role)) _chain.Next(account.Role, _chainRev = Math.Max(_chainRev + 1, Now()));
                rev = _chain.Rev(account.Role);
                u.Uploaded = rev;
                string path = Path.Combine(_dir, "copy-" + (int)account.Role + "-" + Guid.NewGuid().ToString("N") + ".db");
                File.Copy(_chain.HeadPath(account.Role), path, true);
                // 1.62.0: only his copy carries what checks the username and password the administrator gave him.
                ReplicaCopy.PutGiven(path, account.Username, account.Salt, account.PasswordHash);
                using (var c = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
                {
                    c.Open();
                    using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "VACUUM"; q.ExecuteNonQuery(); } // what was removed is really gone
                }
                SQLiteConnection.ClearAllPools();
                u.GivenStamp = ReplicaCopy.ResetStamp(account.Salt);
                try
                {
                    packed = BitConverter.GetBytes(u.UserId).Concat(BitConverter.GetBytes(MaxCompanies() ?? -1))
                        .Concat(ReplicaCopy.Pack(File.ReadAllBytes(path))).ToArray();
                }
                finally { File.Delete(path); }
                u.Sent = rev;
                u.SentAt = u.CopySent = DateTime.UtcNow;
                u.NeedsCopy = false;
            }
            int parts = (packed.Length + PartSize - 1) / PartSize;
            try
            {
                for (int i = 0; i < parts; i++)
                {
                    byte[] part = packed.Skip(i * PartSize).Take(PartSize).ToArray();
                    string data = Convert.ToBase64String(u.Key.Seal(part, "copy|" + rev + "|" + i + "|" + parts));
                    await Host("host.put", new { memberId = u.MemberId, rev, part = i, parts, data }, ct).ConfigureAwait(false);
                }
            }
            catch (Exception) { u.NeedsCopy = true; throw; }
            Post(u, new { type = "copy", rev, parts });
        }
    }
}
