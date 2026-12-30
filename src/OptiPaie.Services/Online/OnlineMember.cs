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
using OptiPaie.Data.Sync;
using OptiPaie.Services.Online.Sync;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// An online user's PC (1.54.0). He reads and prints from his own copy, with or without a connection. A save goes
    /// to the administrator's PC first and is kept here only if it was accepted there.
    /// </summary>
    public sealed class OnlineMember : IChangeLogGate, IDisposable
    {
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
        private readonly OnlineLine _line;
        private readonly string _topic;
        private readonly SemaphoreSlim _ring = new SemaphoreSlim(0);
        private readonly Timer _tick;
        private DateTime _checked;
        private long _last;                  // the last message of this conversation
        private bool _live;                  // the administrator's program is open and answered
        private Stopwatch _since;            // since it last said where things are
        private int _patience = 35;
        private long _hostTime, _hostRev, _accepted, _n, _seenCopy;
        private int _hostSchema;
        private bool _month;
        private string _section;
        private bool _away;
        private DateTime _beat, _shown, _heard;

        // 1.61.2: when the office was lost, and when the server last answered his PC. A loss the server has not been asked
        // about yet may be the subscription's end, whose notice he missed: the server is asked before « closed » is said.
        private DateTime _lostAt, _answeredAt;

        /// <summary>1.61.2: how long the office may be away before his PC asks the server why.</summary>
        public static int LookAfterLossMs = 10000;
        private int _fails;
        private List<byte[]> _collect;       // the month run's saves, sent as one
        [ThreadStatic] private static string _writing;   // the section of the last save asked on this thread
        [ThreadStatic] private static Stopwatch _asked;  // since then, until that save is made
        [ThreadStatic] private static bool _noted;       // the journal line of what was just left: the office writes its own

        // 1.68.0: his change log. A save is kept here first (with or without the office, with or without internet) and
        // leaves when it can; what the office changed arrives the same way. Nothing waits for the other PC to be on.
        private readonly MemberSync _syncer;
        private readonly MonthLeases _leases;
        private readonly SemaphoreSlim _syncRing = new SemaphoreSlim(0);
        private volatile bool _syncing;

        /// <summary>1.68.0: his change log and its exchange.</summary>
        public MemberSync Sync => _syncer;
        /// <summary>1.68.0: the months this PC may calculate offline (the administrator hands them over).</summary>
        public MonthLeases Leases => _leases;
        /// <summary>1.68.0: the last exchange that went through, and why the last one did not (null = it went through).</summary>
        public DateTime? LastSyncUtc { get; private set; }
        public string SyncProblem { get; private set; }
        public bool Syncing => _syncing;
        /// <summary>1.68.0: what the strip shows, as of the last look (counted after each exchange and each save).</summary>
        public SyncStatus Status { get; private set; } = new SyncStatus();
        private volatile bool _repair;
        private DateTime _repairAsked;

        /// <summary>
        /// 1.68.0 « Réparer »: a fresh copy of the office is asked, and his data is mended record by record against it —
        /// never replaced: his unconfirmed work and the records only he has stay (those are sent again).
        /// </summary>
        public void RequestRepair()
        {
            _repair = true;
            _repairAsked = DateTime.UtcNow;
            lock (_file) { _file.Rev = _seenCopy = 0; }
            Save();
            Task.Run(() => Beat());
        }

        private void Look()
        {
            try { Status = _syncer.Status(); } catch (Exception ex) { _log.Warn("Sync status: " + ex.Message); }
        }
        /// <summary>1.68.0: the strip looks again (something left, arrived, or could not).</summary>
        public event Action Synced;

        public OnlineMember(IOnlineServer server, MemberFile file, string dataDirectory, string deviceId,
            SqliteConnectionFactory replica, ILocalCipher cipher, ILogger log)
        {
            _server = server; _file = file; _db = replica; _cipher = cipher; _log = log;
            _path = OnlineFile.Member(dataDirectory);
            _code = OnlineCode.Parse(file.Code);
            _device = _code.DeviceHash(deviceId);
            _schema = ReplicaCopy.SchemaVersion(replica);
            _seenCopy = file.Rev;
            _topic = _code.Topic(_device);
            _line = server.Line();
            _line.Message += (t, body) => { if (body.Length == 0) _ring.Release(); else Handle(body); };
            _line.Person += OnPerson;
            _line.Opened += open =>
            {
                if (!open) Lose();
                else if (DateTime.UtcNow > _checked.AddSeconds(10)) _ring.Release(); // something may have been missed
            };
            _tick = new Timer(_ => Tick(), null, 20000, 20000);

            var relay = new ServerRelay(server, false, () => new JObject { ["token"] = _code.Token, ["deviceHash"] = _device });
            _leases = new MonthLeases(replica, relay, file.MemberId ?? "?");
            _syncer = new MemberSync(replica, relay, b => _code.Seal(b, "sync"), b => _code.Open(b, "sync"), _device, _schema, log)
            {
                NewEntry = () => Ended != null ? EndedError() : null,  // new entry stops; what is typed still leaves
                Month = (c, y, m) => _leases.Check(c, y, m),
                Online = () => Connected,                               // the users' list: only with the office on the line
                Hold = () => _collect != null                           // a month run on this PC leaves as a whole, once finished
            };
            _syncer.NeedCopy += () => { lock (_file) { _file.Rev = _seenCopy = 0; } Save(); Task.Run(() => Beat()); };
            _syncer.Changed += changed => Changed?.Invoke(changed);
            _syncer.Note += lines => NotEntered?.Invoke(lines); // 1.69.0: « Déjà présent au bureau… » reaches him as in 1.66.2
            Look(); // 1.69.0: what waits is counted at once (after a restart the header must not read 0 until the first exchange)
            try { using (var c = replica.CreateOpenConnection()) OptiPaie.Data.Sync.SyncCompact.Run(c, DateTime.UtcNow); } // 180 days: numbers only
            catch (Exception ex) { log.Warn("Sync tidy-up: " + ex.Message); }
        }

        public long UserId => _file.UserId;

        // ------------------------------------------------------------------ 1.61.1: his own password on this PC

        /// <summary>What his PC asks before it opens.</summary>
        public enum PasswordStep { SignIn, Choose, ChooseAfterReset }

        /// <summary>
        /// The one rule: no password yet → he chooses one; the office reset it (« à changer » and a stamp he has not
        /// answered) → he chooses a new one, the old one is not asked; otherwise → he signs in with it.
        /// </summary>
        public static PasswordStep NextPasswordStep(bool hasOwn, string answeredStamp, bool mustChange, string officeStamp)
        {
            if (!hasOwn) return PasswordStep.Choose;
            if (mustChange && !string.IsNullOrEmpty(officeStamp) && !string.Equals(officeStamp, answeredStamp ?? string.Empty, StringComparison.Ordinal))
                return PasswordStep.ChooseAfterReset;
            return PasswordStep.SignIn;
        }

        public const int OwnPasswordMinLength = 10;
        private const int OwnPasswordIterations = 600000;

        public bool HasOwnPassword => !string.IsNullOrEmpty(_file.PwdHash);
        public string OwnPasswordStamp => _file.PwdStamp;

        public bool CheckOwnPassword(string password)
        {
            string salt, hash;
            lock (_file) { salt = _file.PwdSalt; hash = _file.PwdHash; }
            if (string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(password)) return false;
            byte[] want = Convert.FromBase64String(hash);
            byte[] got = Derive(password, Convert.FromBase64String(salt), want.Length);
            int diff = want.Length ^ got.Length;
            for (int i = 0; i < want.Length && i < got.Length; i++) diff |= want[i] ^ got[i];
            return diff == 0;
        }

        /// <summary>Keeps a new password (and the office stamp it answers). Nothing leaves this PC.</summary>
        public void SetOwnPassword(string password, string officeStamp)
        {
            if (string.IsNullOrEmpty(password) || password.Length < OwnPasswordMinLength) throw new ArgumentException("too short");
            byte[] salt = new byte[16];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(salt);
            string hash = Convert.ToBase64String(Derive(password, salt, 32));
            lock (_file)
            {
                _file.PwdSalt = Convert.ToBase64String(salt); _file.PwdHash = hash; _file.PwdStamp = officeStamp ?? string.Empty;
                _file.GivenSalt = _file.GivenHash = null; // 1.62.0: the administrator's password is not needed any more on this PC
            }
            Save();
        }

        private static byte[] Derive(string password, byte[] salt, int length)
        {
            using (var k = new System.Security.Cryptography.Rfc2898DeriveBytes(password, salt, OwnPasswordIterations, System.Security.Cryptography.HashAlgorithmName.SHA256))
                return k.GetBytes(length);
        }
        /// <summary>
        /// 1.62.0: true when this PC holds the check of the password the administrator set LAST (its stamp is the office's
        /// one): he must then sign in with the username and password he was given before he chooses his own.
        /// </summary>
        public bool HasGivenPassword(string officeStamp)
        {
            string salt, hash;
            lock (_file) { salt = _file.GivenSalt; hash = _file.GivenHash; }
            return !string.IsNullOrEmpty(hash) && string.Equals(ReplicaCopy.ResetStamp(salt), officeStamp ?? string.Empty, StringComparison.Ordinal);
        }

        /// <summary>1.62.0: the username and the password the administrator gave him.</summary>
        public bool CheckGivenPassword(string username, string password)
        {
            string user, salt, hash;
            lock (_file) { user = _file.GivenUser; salt = _file.GivenSalt; hash = _file.GivenHash; }
            if (string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(password)) return false;
            bool sameName = string.Equals((username ?? string.Empty).Trim(), (user ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase);
            bool samePassword = OptiPaie.Services.UserService.VerifyStored(password, salt, hash);
            return sameName && samePassword;
        }

        /// <summary>1.62.0: the username he was given (shown, never a secret).</summary>
        public string GivenUsername { get { lock (_file) return _file.GivenUser; } }

        public int? MaxCompanies => _file.MaxCompanies;

        /// <summary>What he sees is the data of this moment.</summary>
        public DateTime AsOf => UpToDate ? DateTime.Now : _file.AsOfUtc.ToLocalTime();

        /// <summary>The administrator's program is open, and so is the line to it.</summary>
        public bool Connected => _live;

        private DateTime _leasesAsked = DateTime.MinValue;

        /// <summary>
        /// 1.69.1: may this PC calculate, close and write the payslips of that month? The last answer kept here decides (it
        /// works offline); when it says no, the server is asked first (a few seconds at most), because the administrator may
        /// have just handed the month over. 1.69.0 never asked: the PC the month was handed to kept refusing it.
        /// </summary>
        public SectionBusyException MonthAllowed(long company, int year, int month)
        {
            if (_leases.Check(company, year, month) == null) return null;
            try { Task.Run(() => _leases.Refresh(company, year, month)).Wait(TimeSpan.FromSeconds(6)); }
            catch (Exception ex) { _log.Warn("Lease: " + (ex.InnerException ?? ex).Message); }
            return _leases.Check(company, year, month);
        }

        /// <summary>Last month and this month, for every company, at most once an hour: kept here so the answer holds offline.</summary>
        private async Task AskLeases(CancellationToken ct)
        {
            if (DateTime.UtcNow < _leasesAsked.AddHours(1)) return;
            _leasesAsked = DateTime.UtcNow;
            var companies = new List<long>();
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Id FROM Companies";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) companies.Add(r.GetInt64(0));
            }
            DateTime now = DateTime.Today;
            foreach (long company in companies)
                foreach (DateTime d in new[] { now.AddMonths(-1), now })
                    await _leases.Refresh(company, d.Year, d.Month, ct).ConfigureAwait(false);
        }

        /// <summary>He entered something while it was closed: it has not reached the office yet.</summary>
        public bool Waiting => _file.Left != null;

        /// <summary>1.66.2: how many new employees he created are waiting for the office (counted once per list).</summary>
        public int WaitingEmployees
        {
            get
            {
                string left = _file.Left;
                if (left == null) return Status.NewEmployees; // 1.69.0: they wait in his change log
                if (!ReferenceEquals(left, _countedLeft))
                {
                    try { _countedEmployees = LeftRows().Count(r => (string)r["_"] == "Employees"); }
                    catch (Exception ex) { _log.Warn("Online, waiting count: " + ex.Message); _countedEmployees = 0; }
                    _countedLeft = left;
                }
                return _countedEmployees + Status.NewEmployees;
            }
        }
        private string _countedLeft;
        private int _countedEmployees;

        /// <summary>
        /// 1.55.0: « subscription_ended » (the company's online subscription ended) or « too_many_users » (it was renewed
        /// for fewer users and his place is not in it). He reads and prints; nothing comes or goes until the administrator
        /// renews. Null = normal. A renewal clears it by itself: nothing to join again.
        /// </summary>
        public string Ended { get; private set; }

        private static bool IsEnd(string code) => code == "subscription_ended" || code == "too_many_users";

        private void End(string code)
        {
            if (Ended == code) return;
            Ended = code;
            Lose();
            Changed?.Invoke(false);
        }

        private SectionBusyException EndedError() =>
            new SectionBusyException(Ended == "too_many_users" ? SectionBusyReason.NoPlace : SectionBusyReason.Ended);

        /// <summary>The server refused: the subscription's sentence when that is the reason, otherwise « no connection ».</summary>
        private SectionBusyException Refused(OnlineRefusedException ex)
        {
            if (!IsEnd(ex.Code)) return new SectionBusyException(SectionBusyReason.NoConnection);
            End(ex.Code);
            return EndedError();
        }

        /// <summary>Something he left could not be entered at the office: the reasons, in words.</summary>
        public event Action<IReadOnlyList<string>> NotEntered;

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
            string body = Seal(code, new { type = "join", n = Now(), pc, device }, "mail");
            await server.Call("member.join", new { token = code.Token, deviceHash = device, body }, ct).ConfigureAwait(false);
            step?.Invoke("waiting");

            JObject r;
            using (OnlineLine line = server.Line())
            using (var ring = new SemaphoreSlim(0))
            {
                string topic = code.Topic(null);
                line.Message += (t, text) => ring.Release();                                                  // he answered
                line.Person += (t, who, here) => { if (here && who == "host") line.Send(topic, string.Empty); }; // « I am at the door »
                line.Listen(topic, "member");
                line.Start();
                for (;;)
                {
                    try
                    {
                        r = await server.Call("member.poll", new { token = code.Token, deviceHash = device, sync = 1 }, ct).ConfigureAwait(false);
                        if ((string)r["status"] == "active" && (long)r["snapshotRev"] > 0) break;
                    }
                    catch (OnlineRefusedException ex) when (ex.Code == "other_device") { throw new OnlineRefusedException("refused"); }
                    catch (HttpRequestException) { }
                    await ring.WaitAsync(30000, ct).ConfigureAwait(false);
                }
            }

            step?.Invoke("receiving");
            long rev = (long)r["snapshotRev"];
            byte[] all = await Download(server, code, device, rev, (int)r["snapshotParts"], ct).ConfigureAwait(false);
            string folder = OnlineFile.MemberData(dataDirectory);
            Directory.CreateDirectory(folder);
            string db = Path.Combine(folder, AppConstants.DatabaseFileName);
            SQLiteConnection.ClearAllPools();
            foreach (string p in new[] { db, db + "-wal", db + "-shm" }) if (File.Exists(p)) File.Delete(p);
            File.WriteAllBytes(db, ReplicaCopy.Unpack(all.Skip(12).ToArray()));
            string[] given = ReplicaCopy.TakeGiven(db); // 1.62.0: the check of the username and password he was given
            ReplicaCopy.KeepLook(Path.Combine(dataDirectory, AppConstants.DatabaseFileName), db); // 1.61.2: his language, not the default
            int max = BitConverter.ToInt32(all, 8);
            long userId = BitConverter.ToInt64(all, 0);
            // 1.68.0: the copy is the head of his role's chain at this number; his new records get numbers nobody else uses.
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;Pooling=False;"))
            {
                c.Open();
                ChangeLog.State.Set(c, null, "OfficeRev", rev.ToString(System.Globalization.CultureInfo.InvariantCulture));
                TempIds.Prepare(c, userId);
            }
            OnlineFile.Write(OnlineFile.Member(dataDirectory), new MemberFile
            {
                Code = code.Text, UserId = userId, MemberId = (string)r["memberId"], MaxCompanies = max < 0 ? (int?)null : max, Rev = rev,
                AuditTop = ReplicaCopy.AuditTop(new SqliteConnectionFactory(db)), AsOfUtc = Time(rev),
                GivenUser = given?[0], GivenSalt = given?[1], GivenHash = given?[2]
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
            try
            {
                using (SQLiteConnection c = _db.CreateOpenConnection())
                {
                    TempIds.Prepare(c, UserId); // his new records get numbers nobody else uses
                    // A copy received before 1.68.0 knows no point of the chain: the first link shows a hole and a whole
                    // copy comes, carrying everything he typed (nothing lost).
                    if (ChangeLog.State.GetLong(c, null, "OfficeRev") == 0 && _file.Rev > 0)
                        ChangeLog.State.Set(c, null, "OfficeRev", _file.Rev.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex) { _log.Warn("Sync: numbers: " + ex.Message); }
            Task.Run(() => SyncLoop(_stop.Token));
            Task.Run(() => Receive(_stop.Token));
            Task.Run(() =>
            {
                try { foreach (Action a in _work.GetConsumingEnumerable(_stop.Token)) try { a(); } catch (Exception ex) { _log.Warn("Online copy: " + ex.Message); } }
                catch (OperationCanceledException) { }
            });
        }

        /// <summary>Five minutes without touching the program: his section is free for the others until he comes back.</summary>
        public void Away(bool away)
        {
            if (_away == away) return;
            _away = away;
            Task.Run(() => Beat());
        }

        public void Enter(string section)
        {
            if (_section == section) return;
            _section = section;
            Task.Run(() => Beat());
        }

        /// <summary>
        /// Before each save: the plain reason when it cannot happen now. 1.68.0: without the office (closed, or no internet)
        /// everything is allowed: the save waits in his change log. With the office on the line, the courtesy of the
        /// section (somebody else in it, the month being calculated there) is kept, so two people rarely type the same thing.
        /// </summary>
        public void BeforeWrite(string section)
        {
            _writing = section;
            _asked = null;
            _noted = false;
            if (_collect != null) return;
            if (Ended != null) { _ring.Release(); throw EndedError(); } // asked again at once: renewed meanwhile, the next save goes
            if (!HostAnswers()) { _asked = Stopwatch.StartNew(); return; } // offline: kept here, it leaves when it can
            // 1.68.0: a different version of the office never stops a save. It is kept in his change log and leaves; the
            // office takes it when everything it names exists there (SyncVersions), else it waits there, kept.
            if (_month && SectionGuard.MonthRunSections.Contains(section)) throw new SectionBusyException(SectionBusyReason.PayrollRunning);
            // 1.69.0: somebody else in the same section never stops a save any more (it was « X travaille dans cette
            // partie, réessayez »). Two people on different fields both keep their work; the same field waits for a decision.
            _asked = Stopwatch.StartNew();
        }

        /// <summary>
        /// 1.68.0: the save, inside the program's own transaction: written in his change log with the data, in one piece.
        /// Throws only when new entry is not allowed (the subscription ended, a month another PC holds): then nothing is written.
        /// </summary>
        public void Record(SQLiteConnection connection, SQLiteTransaction transaction, byte[] changes)
        {
            _asked = null;
            SyncSave save = _syncer.Record(connection, transaction, changes, _writing ?? "?", GivenUsername ?? UserId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (save != null) { Status.Waiting++; Status.NewEmployees += MemberSync.NewEmployeesIn(save); _syncRing.Release(); } // gathered with the next saves (SyncPace)
        }

        /// <summary>One exchange soon (a burst of saves leaves together).</summary>
        /// <summary>An exchange now (« Renvoyer », the office's ring, the line back): not gathered.</summary>
        public void KickSync() { _now = true; _syncRing.Release(); }

        private volatile bool _now;

        public void Submit(byte[] changes)
        {
            // A setting the program remembers by itself (the last printer…) is not a save: printing never waits.
            bool asked = _asked != null && _asked.Elapsed.TotalSeconds < 5, business;
            _asked = null;
            using (SQLiteConnection c = _db.CreateOpenConnection())
                business = ReplicaChanges.Tables(c, changes).Any(t => t != "AppSettings" || asked);
            List<byte[]> collect = _collect;
            if (collect != null) { collect.Add(changes); return; }
            if (!Connected)
            {
                if (business) Leave(changes);
                else if (!_noted) _journal.Enqueue(changes);
                return;
            }
            if (!business) { _journal.Enqueue(changes); SendJournal(); return; } // the journal follows by itself: reading and printing never wait
            Send(changes, _writing ?? "?");
        }

        // ------------------------------------------------------------------ 1.68.0: the exchange of the change log

        /// <summary>
        /// Sends what waits and brings what the office changed: soon after a save, when the office says « look », when the
        /// line opens again, and every few minutes while something still waits. A cut line costs only what was not confirmed.
        /// </summary>
        private async Task SyncLoop(CancellationToken ct)
        {
            int fails = 0;
            var random = new Random();
            while (!ct.IsCancellationRequested)
            {
                int pause = OnlineHost.CheckMinutes * 60000;
                bool sent = false;
                try
                {
                    if (_collect == null) // a month run on this PC is not finished: it leaves whole, afterwards
                    {
                        _syncing = true;
                        Synced?.Invoke();
                        MemberSync.Round r = await _syncer.Run(ct).ConfigureAwait(false);
                        sent = r.Sent > 0;
                        if (r.Sent + r.Applied + r.Results > 0 || r.Gap || r.Version)
                            _log.Info("Sync member: sent " + r.Sent + ", office links " + r.Applied + ", answers " + r.Results + (r.Gap ? ", hole" : "") + (r.Version ? ", version" : ""));
                        LastSyncUtc = DateTime.UtcNow;
                        SyncProblem = null;
                        fails = 0;
                        long officeRev;
                        using (SQLiteConnection c = _db.CreateOpenConnection()) officeRev = ChangeLog.State.GetLong(c, null, "OfficeRev");
                        if (officeRev > 0 && !r.Gap && _file.Rev != officeRev)
                        {
                            lock (_file) { _file.Rev = officeRev; _file.AsOfUtc = DateTime.UtcNow; }
                            Save();
                        }
                        if (r.Version) SyncProblem = "version";
                        if (_syncer.Status().Waiting > 0) pause = 60000; // something still waits for its answer: look again soon
                        try { await AskLeases(ct).ConfigureAwait(false); }
                        catch (Exception ex) when (!(ex is OperationCanceledException)) { _log.Warn("Lease: " + ex.Message); }
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    SyncProblem = ex is OnlineRefusedException o ? o.Code : "line";
                    _log.Warn("Sync: " + ex.Message);
                    pause = Math.Min(300000, (5000 << Math.Min(fails++, 6)) + random.Next(0, 3000)); // 5 s, 10 s… 5 min, with jitter
                }
                finally { _syncing = false; }
                Look();
                // L10: the fingerprint differs and nothing of his is on its way: a repair is asked by itself (once an hour at most).
                if (Status.Diverged != null && !_repair && _live && DateTime.UtcNow > _repairAsked.AddHours(1)) RequestRepair();
                Synced?.Invoke();
                if (sent && _live) _ = Task.Run(() => Quiet(JObject.FromObject(new { type = "sync" }))); // « look at the server »
                try { await _syncRing.WaitAsync(pause, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                try { await SyncPace.Gather(_syncRing, () => _now, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; } // a burst goes together
                _now = false;
            }
        }

        // ------------------------------------------------------------------ what waits for the administrator

        /// <summary>Puts an addition on the server, encrypted. It is kept here only when the server has it.</summary>
        private void Leave(byte[] changes)
        {
            byte[] all = changes;
            List<JObject> rows;
            using (SQLiteConnection c = _db.CreateOpenConnection())
            {
                if (Waiting) all = ReplicaChanges.Combine(c, new[] { Convert.FromBase64String(_file.Left), changes });
                rows = OnlineLeft.Rows(c, all);
            }
            if (rows == null) throw new SectionBusyException(SectionBusyReason.AddOnly);
            if (!Waiting) _file.LeftList = Math.Max(Now(), _file.LeftList + 1);
            Saving?.Invoke(true);
            try { Task.Run(() => SendLeft(rows)).GetAwaiter().GetResult(); }
            catch (OnlineRefusedException ex) { throw Refused(ex); }
            catch (HttpRequestException ex) when (NeverLeft(ex)) { throw new SectionBusyException(SectionBusyReason.NoConnection); }
            catch (Exception ex)
            {
                _log.Warn("Online, left for the office: " + ex.Message);
                _file.LeftAgain = true; // it may have arrived: the right list is sent again as soon as possible
                Save();
                _ring.Release();
                throw new SectionBusyException(SectionBusyReason.Unknown);
            }
            finally { Saving?.Invoke(false); }
            _file.Left = Convert.ToBase64String(all);
            _noted = true;
            Save();
            Changed?.Invoke(false);
        }

        private async Task SendLeft(List<JObject> rows)
        {
            string body;
            lock (_code) body = Seal(_code, new { type = "left", n = _n = Math.Max(_n + 1, Now()), list = _file.LeftList, rows }, "mail");
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                await _server.Call("member.send", new { token = _code.Token, deviceHash = _device, body, kept = true }, limit.Token).ConfigureAwait(false);
        }

        private List<JObject> LeftRows()
        {
            if (!Waiting) return new List<JObject>();
            using (SQLiteConnection c = _db.CreateOpenConnection()) return OnlineLeft.Rows(c, Convert.FromBase64String(_file.Left));
        }

        /// <summary>False: this copy was made before the office entered what he left. Then it is not taken.</summary>
        private bool Entered(SqliteConnectionFactory copy, out List<string> not)
        {
            not = new List<string>();
            List<JObject> rows = LeftRows();
            if (rows.Count == 0) return true;
            using (var w = new UnitOfWorkFactory(copy).Create())
            {
                string text = w.AppSettings.Get(OnlineLeft.Key(UserId))?.SettingValue;
                JObject taken = string.IsNullOrEmpty(text) ? null : JObject.Parse(text);
                if (taken == null || (long)taken["list"] != _file.LeftList) return false;
                var done = new HashSet<string>(taken["rows"].Select(x => (string)x));
                if (rows.Any(r => !done.Contains(OnlineLeft.Id(r)))) return false;
                foreach (JProperty p in ((JObject)taken["no"]).Properties())
                {
                    JObject r = rows.FirstOrDefault(x => OnlineLeft.Id(x) == p.Name);
                    if (r == null) continue;
                    if ((string)r["_"] == "Employees") // 1.66.2: a new employee he created (already at the office, or refused)
                    {
                        not.Add(((string)r["LastNameFr"] + " " + (string)r["FirstNameFr"]).Trim() + " : " + (string)p.Value);
                        continue;
                    }
                    if (r["EmployeeId"] == null || r["EmployeeId"].Type == JTokenType.Null) { not.Add((string)p.Value); continue; }
                    long his = (long)r["EmployeeId"];
                    Core.Entities.Employee e = w.Employees.GetById(OnlineLeft.Final(taken, his) ?? his); // his number at the office
                    string what = ((string)r["WorkDate"] ?? (string)r["StartDate"] ?? (string)r["Principal"] ?? string.Empty).Split(' ', 'T')[0];
                    not.Add((e == null ? "?" : e.LastNameFr + " " + e.FirstNameFr) + " — " + what + " : " + (string)p.Value);
                }
            }
            return true;
        }

        private static bool NeverLeft(HttpRequestException ex) => ex.InnerException is System.Net.WebException w
            && (w.Status == System.Net.WebExceptionStatus.ConnectFailure || w.Status == System.Net.WebExceptionStatus.NameResolutionFailure);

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
                try
                {
                    if (!Task.Run(() => Post(m)).GetAwaiter().GetResult()) { Lose(); throw new SectionBusyException(SectionBusyReason.NoConnection); } // it never left this PC
                }
                catch (SectionBusyException) { throw; }
                catch (OnlineRefusedException ex) { throw Refused(ex); }
                catch (HttpRequestException ex) when (NeverLeft(ex)) { throw new SectionBusyException(SectionBusyReason.NoConnection); }
                catch (Exception ex) { _log.Warn("Online save: " + ex.Message); throw Lost(); }
                if (!answer.Task.Wait(TimeSpan.FromSeconds(ReplySeconds))) throw Lost();
                return answer.Task.Result;
            }
            finally { _waiting.TryRemove(id, out answer); }
        }

        /// <summary>Not known whether it arrived: the whole copy is asked again before any other save.</summary>
        private SectionBusyException Lost()
        {
            _live = false;
            _file.Rev = _seenCopy = 0;
            Task.Run(() => Beat()); // says it has nothing in hand: the whole copy comes
            return new SectionBusyException(SectionBusyReason.Unknown);
        }

        // ------------------------------------------------------------------ the month run on this PC

        /// <summary>
        /// 1.68.0: the month run on this PC. Allowed when this PC holds the month (checked by the payroll itself, also
        /// offline); its saves stay here until the run is finished, then leave as they are. Interrupted = as if never started.
        /// </summary>
        public IMonthRunHold BeginMonthRun()
        {
            var hold = new Hold(this);
            try { hold.Begin(); return hold; }
            catch { hold.Dispose(); throw; }
        }

        private sealed class Hold : IMonthRunHold
        {
            private readonly OnlineMember _m;
            private string _before;
            private bool _done;
            private IDisposable _pause; // no exchange during the run: undoing it never undoes something already confirmed
            public Hold(OnlineMember m) { _m = m; }

            public void Begin()
            {
                _pause = _m._syncer.Pause();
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

            public void Complete() => _done = true; // 1.68.0: its saves are in the change log already

            public void Dispose()
            {
                try
                {
                    if (_before != null)
                    {
                        if (!_done) ReplicaCopy.Install(_before, _m._db); // refused or interrupted: as if it never started (his log included)
                        _m._collect = null;
                        try { File.Delete(_before); } catch (IOException) { }
                    }
                }
                finally { _pause?.Dispose(); _pause = null; }
                _m.KickSync();
            }
        }

        // ------------------------------------------------------------------ the work in the background

        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        private static DateTime Time(long rev) => DateTimeOffset.FromUnixTimeMilliseconds(rev).UtcDateTime;
        private static string Seal(OnlineCode code, object m, string purpose) =>
            Convert.ToBase64String(code.Seal(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(m)), purpose));

        /// <summary>False = the line is down: it never left.</summary>
        private async Task<bool> Post(JObject m)
        {
            string body, mail = null;
            lock (_code)
            {
                m["n"] = _n = Math.Max(_n + 1, Now());
                m["r"] = Waiting ? 0 : _file.Rev;
                body = Seal(_code, m, "up");
                if (body.Length > OnlineLine.MaxBody) mail = Seal(_code, m, "mail");
            }
            if (mail == null) return await _line.Send(_topic, body).ConfigureAwait(false);
            // Too big for the line (a whole month's payslips): by the mailbox, and the bell.
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                await _server.Call("member.send", new { token = _code.Token, deviceHash = _device, body = mail }, limit.Token).ConfigureAwait(false);
            await _line.Send(_topic, string.Empty).ConfigureAwait(false);
            return true;
        }

        private async Task Quiet(JObject m)
        {
            try { await Post(m).ConfigureAwait(false); } catch (Exception ex) { _log.Warn("Online: " + ex.Message); }
        }

        private Task Beat()
        {
            _beat = DateTime.UtcNow;
            // 1.61.2: once the subscription ended (or his place is not in it) his PC claims no section: the office is never held by it.
            return Quiet(JObject.FromObject(new { type = "beat", section = _away || Ended != null ? null : _section, pc = Environment.MachineName }));
        }

        private void OnPerson(string topic, string who, bool here)
        {
            if (who != "host") return;
            _last = 0; // a new conversation
            if (here) Task.Run(() => Beat()); else Lose();
        }

        /// <summary>
        /// Is the administrator's PC really still there? Asked before a save after a silence, and at the slow check;
        /// never in between. No answer in four seconds: it is closed for this PC (see <see cref="OnlineHost.QuietSeconds"/>).
        /// </summary>
        private bool HostAnswers()
        {
            if (!_live) return false;
            DateTime asked = DateTime.UtcNow;
            if (_heard > asked.AddSeconds(-OnlineHost.QuietSeconds)) return true;
            Task.Run(() => Beat()); // it answers with where everybody is
            for (int i = 0; i < 40; i++)
            {
                Thread.Sleep(100);
                if (_heard >= asked) return true;
            }
            _log.Warn("Online: the administrator's PC did not answer.");
            Lose();
            return false;
        }

        /// <summary>The administrator's program is closed, or cannot be reached.</summary>
        private void Lose()
        {
            bool was = _live;
            _live = false;
            if (!was) return;
            _lostAt = DateTime.UtcNow;
            // 1.61.2: if the office is still away in a few seconds (not just its line being replaced), one look at the
            // server: if the subscription ended (a notice he missed), he reads that, not « the administrator's PC is
            // closed » until a restart. Only his PC asks; the office is not involved.
            DateTime at = _lostAt;
            if (Ended == null)
                Task.Delay(LookAfterLossMs).ContinueWith(_ => { if (!_live && Ended == null && _lostAt == at && _answeredAt < at) _ring.Release(); });
            Changed?.Invoke(false);
        }

        /// <summary>On this PC only: the time shown, and asking again for something lost on the way.</summary>
        private void Tick()
        {
            if (!_live) return;
            if (UpToDate && !Waiting) _patience = 35;
            else if (_hostSchema == _schema && DateTime.UtcNow > _beat.AddSeconds(_patience)) { _patience = Math.Min(_patience * 2, 600); Task.Run(() => Beat()); }
            if (DateTime.UtcNow < _shown.AddSeconds(55)) return;
            _shown = DateTime.UtcNow;
            Changed?.Invoke(false);
        }

        private void SendJournal() => Task.Run(async () =>
        {
            while (_live && _journal.TryDequeue(out byte[] line))
                if (!await Post(SaveMessage(line, null)).ConfigureAwait(false)) { _journal.Enqueue(line); return; }
        });

        private void Copy(long rev, int parts)
        {
            if (rev <= _seenCopy) return;
            _seenCopy = rev;
            _work.Add(() => Whole(rev, parts));
        }

        /// <summary>The mailbox: at the start, when somebody rings, when the line opens again, and a slow check in between.</summary>
        private async Task Receive(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                int pause = OnlineHost.CheckMinutes * 60000;
                try
                {
                    if (_file.LeftAgain) { await SendLeft(LeftRows()).ConfigureAwait(false); _file.LeftAgain = false; Save(); }
                    JObject r = await _server.Call("member.poll", new { token = _code.Token, deviceHash = _device }, ct).ConfigureAwait(false);
                    _checked = _answeredAt = DateTime.UtcNow;
                    string memberId = (string)r["memberId"];
                    if (!string.IsNullOrEmpty(memberId) && memberId != _file.MemberId) { lock (_file) _file.MemberId = memberId; Save(); _leases.Me = memberId; }
                    Copy((long)r["snapshotRev"], (int)r["snapshotParts"]);
                    _line.Listen(_topic, "member");
                    _fails = 0;
                    if (Ended != null) { Ended = null; Changed?.Invoke(false); _ = Task.Run(() => Beat()); } // renewed: everything goes on, nobody joins again; the office is told at once where he is (his section was kept quiet while it was ended)
                    if (_live && _heard < DateTime.UtcNow.AddMinutes(-OnlineHost.CheckMinutes)) _ = Task.Run(() => HostAnswers());
                }
                catch (OnlineRefusedException ex) when (ex.Code == "revoked" || ex.Code == "other_device") { _stop.Cancel(); _line.Dispose(); Closed?.Invoke(); return; }
                catch (OnlineRefusedException ex) // the subscription ended (or his place is not in it): he still reads and prints
                {
                    // Still on his topic, silent: the office rings it the moment a new key is entered, and he goes on.
                    if (IsEnd(ex.Code)) { _line.Listen(_topic, "member"); End(ex.Code); }
                    else { _line.Leave(_topic); Lose(); }
                    _answeredAt = DateTime.UtcNow;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    _log.Warn("Online check: " + ex.Message);
                    pause = Math.Min(180000, 5000 << Math.Min(_fails++, 5)); // a hiccup of the server: 5 s, 10 s, 20 s… up to 3 minutes
                }
                _line.Start();
                try { await _ring.WaitAsync(pause, ct).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                while (_ring.Wait(0)) { }
            }
        }

        private void Handle(string body)
        {
            JObject m;
            try { m = JObject.Parse(Encoding.UTF8.GetString(_code.Open(Convert.FromBase64String(body), "down"))); }
            catch (Exception) { return; }
            long n = (long)m["n"];
            OnlineLine.Trace?.Invoke("member heard " + (string)m["type"] + " n=" + n + (n <= _last ? " (older than " + _last + ": ignored)" : "")); // tests only: null in the program
            if (n <= _last) return;
            _last = n;
            _heard = DateTime.UtcNow;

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
                    // 1.61.2: the office may answer before it learns the end itself: only the server says it was renewed.
                    if (Ended != null) _ring.Release();
                    _since = Stopwatch.StartNew();
                    if (!_live) { _live = true; SendJournal(); KickSync(); } // the office is back: what waits leaves now
                    if (_hostRev == _file.Rev) _file.AsOfUtc = DateTime.UtcNow;
                    Save();
                    Changed?.Invoke(false);
                    return;
                case "hi": // he sees this PC: he is told where it is
                    Task.Run(() => Beat());
                    return;
                case "copy":
                    Copy((long)m["rev"], (int)m["parts"]);
                    return;
                case "bye": // the administrator closed the program
                    Lose();
                    return;
                case "ended": // the office's PC learnt that the subscription ended: one calm sentence, at once
                    End((string)m["code"] ?? "subscription_ended");
                    return;
                case "reply":
                    if (_waiting.TryGetValue((string)m["id"], out TaskCompletionSource<JObject> w)) w.TrySetResult(m);
                    return;
                case "delta": // 1.67.0 and older offices only: a 1.68.0 office sends links of its chain instead
                    if (_hostSchema != 0 && _hostSchema != _schema) return;
                    return;
                case "sync": // 1.68.0: something waits for this PC on the server
                    KickSync();
                    return;
                case "repair": // 1.68.0: the administrator pressed « Réparer »
                    RequestRepair();
                    return;
                case "lease": // 1.69.1: the administrator handed a month over or took it back: ask the server who holds it now
                    long lc = (long)m["c"]; int ly = (int)m["y"], lm = (int)m["m"];
                    Task.Run(async () =>
                    {
                        try { await _leases.Refresh(lc, ly, lm).ConfigureAwait(false); Changed?.Invoke(false); }
                        catch (Exception ex) { _log.Warn("Lease: " + ex.Message); }
                    });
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
            if (rev < _accepted || rev <= _file.Rev && !Waiting) return;
            byte[] all;
            try { all = Download(_server, _code, _device, rev, parts, _stop.Token).GetAwaiter().GetResult(); }
            catch (OnlineRefusedException) { return; } // replaced by a newer one, announced at the next call
            string tmp = Path.Combine(Path.GetDirectoryName(_path), "new-" + Guid.NewGuid().ToString("N") + ".db");
            try
            {
                File.WriteAllBytes(tmp, ReplicaCopy.Unpack(all.Skip(12).ToArray()));
                string[] given = ReplicaCopy.TakeGiven(tmp); // 1.62.0: after a reset, the check of the new password
                Update(() =>
                {
                    if (given != null) { _file.GivenUser = given[0]; _file.GivenSalt = given[1]; _file.GivenHash = given[2]; }
                    if (!Entered(new SqliteConnectionFactory(tmp), out List<string> not)) return; // what he left is not in it yet
                    if (ReplicaCopy.SchemaVersion(new SqliteConnectionFactory(tmp)) != _schema) return; // the programs must be updated first
                    // 1.68.0: his change log goes into the new copy, and what he saved that the office has not confirmed is
                    // written into it again: a whole copy never loses anything he typed.
                    if (_repair)
                    {
                        // « Réparer »: mended against the office's copy, record by record; nothing of his is replaced or deleted.
                        _repair = false;
                        using (_syncer.Pause())
                        {
                            RepairReport report = _syncer.Repair(tmp);
                            using (SQLiteConnection c = _db.CreateOpenConnection()) ChangeLog.State.Set(c, null, "OfficeRev", rev.ToString(System.Globalization.CultureInfo.InvariantCulture));
                            _log.Info("Sync repair: mended " + report.Fixed.Count + ", kept " + report.KeptMine.Count + ", only here " + report.OnlyHere.Count);
                        }
                        Received(rev, true);
                        Look();
                        KickSync();
                        return;
                    }
                    using (_syncer.Pause()) MemberSync.CarryOver(_db, tmp, UserId, rev);
                    SQLiteConnection.ClearAllPools();
                    ReplicaCopy.Install(tmp, _db);
                    _file.Left = null;
                    Received(rev, true);
                    if (not.Count > 0) NotEntered?.Invoke(not);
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
            _tick.Dispose();
            _line.Dispose();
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
