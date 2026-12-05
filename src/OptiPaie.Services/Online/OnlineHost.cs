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
        private BlockingCollection<Func<Task>> _out;
        private OnlineLine _line;
        private readonly SemaphoreSlim _ring = new SemaphoreSlim(0);
        private DateTime _checked;
        private SQLiteConnection _watch;
        private long _version = -1, _rev, _n;
        private int _schema;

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

        // ------------------------------------------------------------------ the switch and the controls

        /// <summary>Switches one user on. Throws <see cref="OnlineRefusedException"/> with the server's reason.</summary>
        public async Task<OnlineUser> TurnOn(long userId)
        {
            OnlineUser u = Users.FirstOrDefault(x => x.UserId == userId);
            if (u != null) return u;

            HostFile f = _file ?? new HostFile { Secret = OnlineCode.New().Token };
            JObject o = JObject.FromObject(_licence());
            o["hostSecret"] = f.Secret;
            string ws = (string)(await _server.Call("host.open", o, CancellationToken.None).ConfigureAwait(false))["workspaceId"];
            if (_file == null && Backup != null && !Backup()) throw new OnlineRefusedException("backup_failed");
            if (f.WorkspaceId != null && f.WorkspaceId != ws) lock (_who) f.Users.Clear(); // the server's copy had been erased
            f.WorkspaceId = ws;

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
            if (!last) { Save(); Tell(); return; }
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
                if (busy != null && busy != _me)
                {
                    if (again == 0 && !Answers(busy)) continue; // he vanished without a word: his section is free
                    throw new SectionBusyException(SectionBusyReason.OtherUser, Name(busy));
                }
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
            section != null && _in.TryGetValue(section, out List<OnlineUser> l) ? l.FirstOrDefault(Alive) : null;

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
            lock (_who) Enter(_me, _away ? null : _here);
            BlockingCollection<Func<Task>> q = _out;
            OnlineLine line = _line = _server.Line();
            line.Message += OnMessage;
            line.Person += OnPerson;
            line.Opened += open =>
            {
                if (!open) Alone();
                else if (DateTime.UtcNow > _checked.AddSeconds(10)) _ring.Release(); // something may have been missed
            };
            Task.Run(() => Receive(line, ct));
            Task.Run(() => Send(q, ct));
            Task.Run(() => Watch(ct));
        }

        private void Stop()
        {
            CancellationTokenSource s = _stop;
            if (s == null) return;
            _stop = null;
            s.Cancel();
            _line.Dispose();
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
            lock (_who) told = Users.Where(u => Alive(u) && u.Key != null).Select(u =>
            {
                JObject o = JObject.FromObject(new { type = "bye", n = _n = Math.Max(_n + 1, Now()) });
                string body = Convert.ToBase64String(u.Key.Seal(Encoding.UTF8.GetBytes(o.ToString(Formatting.None)), "down"));
                return _line.Send(Topic(u), body);
            }).ToArray();
            Task.WaitAll(told, 2000);
            Stop();
        }

        /// <summary>No line to the server: nobody can save from outside, so nobody holds anything against this PC.</summary>
        private void Alone()
        {
            lock (_who) foreach (OnlineUser u in _file?.Users ?? new List<OnlineUser>()) { u.Here = false; Leave(u); }
            Changed?.Invoke(false);
        }

        /// <summary>Tries again at once (a subscription was just renewed).</summary>
        public void Retry() { Stop(); Problem = null; Start(); }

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
                    if (Problem != null) { Problem = null; Changed?.Invoke(false); }
                    foreach (JToken m in r["messages"])
                    {
                        OnlineUser u = Users.FirstOrDefault(x => x.MemberId == (string)m["memberId"]);
                        if (u != null && !Mail(u, (string)m["body"])) { pause = 2000; break; } // not now (a month run): it waits there
                        cursor = (long)m["id"];
                    }
                    foreach (JToken m in r["members"]) Presence(m);
                    foreach (OnlineUser u in Users) line.Listen(Topic(u), "host");
                    _fails = 0;
                    foreach (OnlineUser u in Users.Where(x => x.Here && !(x.LastSeenUtc > DateTime.UtcNow.AddMinutes(-CheckMinutes))).ToList())
                        _ = Task.Run(() => Answers(u)); // still there? once per slow check, only for the silent ones
                }
                catch (OnlineRefusedException ex)
                {
                    if (Problem != ex.Code) { Problem = ex.Code; _log.Warn("Online option: " + ex.Code); Changed?.Invoke(false); }
                    foreach (OnlineUser u in Users) line.Leave(Topic(u));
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
                u.Asking = (string)m["device"];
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
            if (type == "beat") lock (_who) moved = Enter(u, (string)m["section"]);

            switch (type)
            {
                case "beat":
                    Refresh();
                    if (moved || arrived) Tell(); else Tell(u);
                    if (arrived) { Save(); Changed?.Invoke(false); }
                    return;
                case "hold": Month(u, m); return;
                case "save": Take(u, account, m); return;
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
                            if (ReplicaChanges.Tables(c, changes).Any(t => !TableRights.Allows(account.Role, t))) reason = "denied";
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
            if (_stop == null || u.Key == null || u.Device == null) return;
            lock (_who) // numbered and queued in the same order
            {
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
            Post(u, new { type = "state", busy, month, rev = _rev, t = Now(), schema = _schema, max = MaxCompanies() });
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
            return true;
        }

        /// <summary>When the data changed: one new copy per role in use, and only the changed rows to each connected user.</summary>
        private bool Refresh()
        {
            lock (_data)
            {
                if (_stop == null) return false;
                bool changed = Version();
                foreach (IGrouping<UserRole, OnlineUser> role in Users.Where(Alive).GroupBy(x => x.Role))
                {
                    List<OnlineUser> behind = role.Where(u => u.Sent != _rev && !u.NeedsCopy).ToList();
                    if (behind.Count == 0) continue;
                    bool known = _copies.TryGetValue(role.Key, out KeyValuePair<long, string> old);
                    string packed = null;
                    if (!known || old.Key != _rev)
                    {
                        string path = NewCopy(role.Key, false);
                        byte[] delta = known ? ReplicaCopy.Difference(old.Value, path) : null;
                        if (delta != null) packed = Convert.ToBase64String(ReplicaCopy.Pack(delta));
                        _copies[role.Key] = new KeyValuePair<long, string>(_rev, path);
                        if (known) File.Delete(old.Value);
                    }
                    foreach (OnlineUser u in behind)
                    {
                        if (known && u.Sent == old.Key && !(packed?.Length > MaxChanges))
                        {
                            Post(u, new { type = "delta", from = old.Key, to = _rev, changes = packed });
                            u.Sent = _rev;
                            u.SentAt = DateTime.UtcNow;
                        }
                        else u.NeedsCopy = true;
                    }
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
                if (u.Uploaded == _rev) _rev++; // two copies never carry the same number
                u.Uploaded = rev = _rev;
                u.Role = account.Role;
                string path = NewCopy(account.Role, true);
                try
                {
                    packed = BitConverter.GetBytes(u.UserId).Concat(BitConverter.GetBytes(MaxCompanies() ?? -1))
                        .Concat(ReplicaCopy.Pack(File.ReadAllBytes(path))).ToArray();
                }
                finally { File.Delete(path); }

                // From here, only what changes after this copy is sent to him.
                if (!_copies.TryGetValue(account.Role, out KeyValuePair<long, string> c) || c.Key != rev)
                {
                    string next = NewCopy(account.Role, false);
                    _copies[account.Role] = new KeyValuePair<long, string>(rev, next);
                    if (c.Value != null) File.Delete(c.Value);
                }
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
