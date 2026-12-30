using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>1.58.0 — how users and punches are asked for: the newer buffered read, the older plain commands, or both in turn.</summary>
    public enum ZkCommandSet
    {
        Auto = 0,
        Buffered = 1,
        Plain = 2
    }

    /// <summary>
    /// 1.57.0 — one SHORT conversation with a ZKTeco device: connect, read, let go (law 2).
    /// It can only read (law 1): every command goes through <see cref="Send"/>, which refuses anything
    /// outside <see cref="ZkProtocol.Allowed"/>, and the clock is written only when the caller says the
    /// customer pressed the button. Nothing here ever throws to the caller: every failure becomes a
    /// <see cref="ClockReach"/> and a plain sentence (law 3).
    ///
    /// 1.58.0 — hardened for devices nobody has seen yet:
    ///   - a whole-visit time budget on top of the per-answer timeout (a device that answers one byte a
    ///     second, or replies after 90 seconds, can never hold the program);
    ///   - a cancellation token that closes the line at once (the window was closed, or the hard limit hit);
    ///   - silence, a closed line, garbage and half an answer are told apart;
    ///   - every exchange is written to <see cref="Trace"/> for the technical report (hex only for answers
    ///     that cannot carry a person's data);
    ///   - two framings and two command sets can be chosen (see <see cref="ClockVariants"/>).
    /// </summary>
    public sealed class ZkClock : IDisposable
    {
        /// <summary>What the last wait for an answer heard.</summary>
        public enum Heard
        {
            Nothing = 0,
            Answer = 1,
            Silence = 2,
            Closed = 3,
            Garbage = 4,
            Partial = 5,
            Cancelled = 6,
            OutOfTime = 7
        }

        private const int MaxTraceLines = 400;

        private readonly string _address;
        private readonly int _port;
        private readonly bool _udp;
        private readonly int _commKey;
        private readonly int _timeoutMs;
        private readonly ZkFraming _framing;
        private readonly ZkCommandSet _set;
        private readonly CancellationToken _token;
        private readonly int _budgetMs;
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private CancellationTokenRegistration _registration;
        private volatile bool _cancelled;

        private TcpClient _tcp;
        private NetworkStream _stream;
        private UdpClient _udpClient;
        private IPEndPoint _udpPeer;

        private ushort _session;
        private ushort _reply = ZkProtocol.ReplyMax - 1;
        private bool _clockWriteAllowed;

        /// <summary>Every command this object put on the wire, in order (tests read it).</summary>
        public List<ushort> Sent { get; } = new List<ushort>();

        /// <summary>1.58.0 — every exchange, for the technical report.</summary>
        public List<string> Trace { get; } = new List<string>();

        public ZkClock(string address, int port = 4370, int commKey = 0, bool udp = false, int timeoutMs = 3000,
                       ZkFraming framing = ZkFraming.ChecksumBeforeCount, ZkCommandSet commandSet = ZkCommandSet.Auto,
                       CancellationToken token = default(CancellationToken), int budgetMs = 20000)
        {
            _address = address;
            _port = port <= 0 ? 4370 : port;
            _commKey = commKey;
            _udp = udp;
            _timeoutMs = Math.Max(300, timeoutMs);
            _framing = framing;
            _set = commandSet;
            _token = token;
            _budgetMs = Math.Max(1000, budgetMs);
            if (token.CanBeCanceled)
            {
                try { _registration = token.Register(() => { _cancelled = true; Close(); }); }
                catch (ObjectDisposedException) { _cancelled = true; }
            }
        }

        public bool Connected { get; private set; }

        /// <summary>What the last wait heard (silence, garbage, a closed line…).</summary>
        public Heard LastHeard { get; private set; }

        /// <summary>True when the whole-visit budget ran out or the visit was cancelled.</summary>
        public bool OutOfTime => _cancelled || Remaining <= 0;

        /// <summary>The command set that actually delivered data (Buffered or Plain), once a table was read.</summary>
        public ZkCommandSet UsedSet { get; private set; }

        /// <summary>
        /// True when a users / punches table could not be read: the line was lost, the device went silent,
        /// answered garbage, or does not know the chosen command set. Never « zero people » by mistake.
        /// </summary>
        public bool ReadFailed { get; private set; }
        /// <summary>1.70.0 — records read whose date is impossible (before 2000): counted, never silently dropped.</summary>
        public int ImpossibleDates { get; private set; }

        /// <summary>True when the device refused the chosen command set (« I do not know this command »).</summary>
        public bool SetRefused { get; private set; }

        private int Remaining => (int)(_budgetMs - _watch.ElapsedMilliseconds);

        // ------------------------------------------------------------------ the public, safe operations

        /// <summary>Connects (and authenticates when the device asks for its code). Never throws.</summary>
        public ClockReach Connect(out string problem)
        {
            problem = null;
            if (_cancelled || _token.IsCancellationRequested)
            {
                problem = Plain.TimedOut;
                LastHeard = Heard.Cancelled;
                return ClockReach.TimedOut;
            }
            long t0 = _watch.ElapsedMilliseconds;
            try
            {
                if (_udp)
                {
                    _udpClient = new UdpClient();
                    _udpClient.Client.ReceiveTimeout = _timeoutMs;
                    _udpPeer = new IPEndPoint(IPAddress.Parse(_address), _port);
                    Note("open udp " + _port);
                }
                else
                {
                    _tcp = new TcpClient();
                    IAsyncResult ar = _tcp.BeginConnect(_address, _port, null, null);
                    int wait = Math.Max(100, Math.Min(Math.Min(_timeoutMs, 2500), Remaining));
                    if (!ar.AsyncWaitHandle.WaitOne(wait) || !_tcp.Connected)
                    {
                        Note("open tcp " + _port + " → no answer " + (_watch.ElapsedMilliseconds - t0) + " ms");
                        Close();
                        if (_cancelled) { problem = Plain.TimedOut; return ClockReach.TimedOut; }
                        problem = Plain.Unreachable;
                        return ClockReach.Unreachable;
                    }
                    _tcp.EndConnect(ar);
                    _tcp.NoDelay = true;
                    _stream = _tcp.GetStream();
                    _stream.ReadTimeout = _timeoutMs;
                    _stream.WriteTimeout = _timeoutMs;
                    Note("open tcp " + _port + " → accepted " + (_watch.ElapsedMilliseconds - t0) + " ms");
                }
            }
            catch (Exception ex)
            {
                Note("open " + (_udp ? "udp" : "tcp") + " → " + ex.GetType().Name + " " + SocketCode(ex));
                Close();
                if (_cancelled) { problem = Plain.TimedOut; return ClockReach.TimedOut; }
                problem = Plain.Unreachable;
                return ClockReach.Unreachable;
            }

            ZkProtocol.Packet answer = TryExchange(ZkProtocol.CmdConnect, null);
            if (answer == null)
            {
                Close();
                return Failed(out problem);
            }

            _session = answer.Session;
            if (answer.Command == ZkProtocol.CmdAckUnauth)
            {
                // With the code we were given, then (when that was not 0) without any code.
                bool ok = false;
                foreach (int key in _commKey != 0 ? new[] { _commKey, 0 } : new[] { 0 })
                {
                    ZkProtocol.Packet a = TryExchange(ZkProtocol.CmdAuth, ZkProtocol.CommKey(key, _session), "code " + (key == 0 ? "0" : "given"));
                    if (a != null && a.Command == ZkProtocol.CmdAckOk) { ok = true; break; }
                    if (a == null) break;
                }
                if (!ok)
                {
                    Close();
                    if (LastHeard == Heard.Cancelled || LastHeard == Heard.OutOfTime) { problem = Plain.TimedOut; return ClockReach.TimedOut; }
                    problem = Plain.NeedsCode;
                    return ClockReach.NeedsCode;
                }
            }
            else if (answer.Command != ZkProtocol.CmdAckOk)
            {
                Close();
                problem = Plain.Strange;
                return ClockReach.Strange;
            }

            Connected = true;
            return ClockReach.Ok;
        }

        /// <summary>Maps what was (not) heard to a reach and a plain sentence.</summary>
        private ClockReach Failed(out string problem)
        {
            switch (LastHeard)
            {
                case Heard.Cancelled:
                case Heard.OutOfTime:
                    problem = Plain.TimedOut;
                    return ClockReach.TimedOut;
                case Heard.Garbage:
                case Heard.Partial:
                    problem = Plain.Strange;
                    return ClockReach.Strange;
                default:
                    // The line opened but nobody answers (or it was closed at once): another program holds the
                    // device (the real H-ATTENDENCE case). Calm, and the device is still « found ». Over UDP,
                    // silence means nothing is there.
                    problem = _udp ? Plain.Unreachable : Plain.Busy;
                    return _udp ? ClockReach.Unreachable : ClockReach.Busy;
            }
        }

        /// <summary>Model, serial number, firmware, how many users and punches, and the device's clock.</summary>
        public ClockInfo ReadInfo()
        {
            var info = new ClockInfo { Address = _address, Port = _port, Udp = _udp, Reach = ClockReach.Ok };
            info.Model = Option("~DeviceName");
            info.SerialNumber = Option("~SerialNumber");
            info.Firmware = Version();
            int[] sizes = Sizes();
            if (sizes != null)
            {
                info.UserCount = sizes[4];
                info.PunchCount = sizes[8];
                // 1.70.0 — the punch capacity sits at the 17th number of the size answer; kept only when it makes sense.
                if (sizes[16] >= 100 && sizes[16] >= sizes[8]) info.PunchCapacity = sizes[16];
            }
            info.DeviceTime = ReadClock();
            info.PcTime = DateTime.Now;
            return info;
        }

        /// <summary>The device's clock, or null.</summary>
        public DateTime? ReadClock()
        {
            ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdGetTime, null);
            if (p != null && p.Command == ZkProtocol.CmdAckOk && p.Data.Length >= 4)
                return ZkProtocol.DecodeTime(ZkProtocol.ReadU32(p.Data, 0));
            return null;
        }

        /// <summary>
        /// The ONE write this program ever makes, and only because the customer pressed « Mettre l'heure à jour ».
        /// <paramref name="customerPressedTheButton"/> must be true, or nothing is sent.
        /// </summary>
        public bool SetClock(DateTime localTime, bool customerPressedTheButton)
        {
            if (!customerPressedTheButton) return false;
            _clockWriteAllowed = true;
            try
            {
                var data = new byte[4];
                ZkProtocol.WriteI32(data, 0, (int)ZkProtocol.EncodeTime(localTime));
                ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdSetTime, data);
                return p != null && p.Command == ZkProtocol.CmdAckOk;
            }
            finally
            {
                _clockWriteAllowed = false;
            }
        }

        /// <summary>The people enrolled on the device. Empty list when the device cannot say (then <see cref="ReadFailed"/>).</summary>
        public List<ClockUser> ReadUsers(int? userCount)
        {
            var users = new List<ClockUser>();
            byte[] raw = ReadBuffer(ZkProtocol.CmdUserRead, ZkProtocol.FctUser, "users");
            if (raw == null || raw.Length < 4) return users;
            int total = ZkProtocol.ReadI32(raw, 0);
            int available = raw.Length - 4;
            if (total <= 0 || total > available) total = available;
            int size = RecordSize(total, userCount, new[] { 72, 28 });
            if (size == 0)
            {
                if (total > 0) { ReadFailed = true; Note("users → " + total + " B in no known record size"); }
                return users;
            }
            for (int o = 4; o + size <= 4 + total; o += size)
            {
                ClockUser u = size == 72 ? User72(raw, o) : User28(raw, o);
                if (u != null && !string.IsNullOrWhiteSpace(u.Number)) users.Add(u);
            }
            Note("users → " + users.Count + " records of " + size + " B");
            return users;
        }

        /// <summary>Every punch the device still holds. Empty list when the device cannot say (then <see cref="ReadFailed"/>).</summary>
        public List<ClockPunch> ReadPunches(int? punchCount, IReadOnlyList<ClockUser> users)
        {
            var punches = new List<ClockPunch>();
            byte[] raw = ReadBuffer(ZkProtocol.CmdLogRead, 0, "punches");
            if (raw == null || raw.Length < 4) return punches;
            int total = ZkProtocol.ReadI32(raw, 0);
            int available = raw.Length - 4;
            if (total <= 0 || total > available) total = available;
            int size = RecordSize(total, punchCount, new[] { 40, 16, 8 });
            if (size == 0)
            {
                if (total > 0) { ReadFailed = true; Note("punches → " + total + " B in no known record size"); }
                return punches;
            }
            for (int o = 4; o + size <= 4 + total; o += size)
            {
                ClockPunch p;
                if (size == 40)
                {
                    p = new ClockPunch
                    {
                        UserNumber = ZkProtocol.Text(raw, o + 2, 24),
                        State = raw[o + 31],
                        Time = ZkProtocol.DecodeTime(ZkProtocol.ReadU32(raw, o + 27))
                    };
                    if (string.IsNullOrWhiteSpace(p.UserNumber)) p.UserNumber = ByUid(users, ZkProtocol.ReadU16(raw, o));
                }
                else if (size == 16)
                {
                    p = new ClockPunch
                    {
                        UserNumber = ZkProtocol.ReadU32(raw, o).ToString(),
                        Time = ZkProtocol.DecodeTime(ZkProtocol.ReadU32(raw, o + 4)),
                        State = raw[o + 9]
                    };
                }
                else
                {
                    ushort uid = ZkProtocol.ReadU16(raw, o);
                    p = new ClockPunch
                    {
                        UserNumber = ByUid(users, uid),
                        Time = ZkProtocol.DecodeTime(ZkProtocol.ReadU32(raw, o + 3)),
                        State = raw[o + 7]
                    };
                }
                // 1.70.0 — a record with an impossible date (before 2000: a broken record or a reset clock) cannot be
                // placed on any day. It is never dropped in silence: it is counted, and the screen and the diagnostic say so.
                if (p.Time.Year >= 2000) punches.Add(p); else ImpossibleDates++;
            }
            Note("punches → " + punches.Count + " records of " + size + " B" + (ImpossibleDates > 0 ? ", " + ImpossibleDates + " with an impossible date set aside" : ""));
            return punches;
        }

        /// <summary>Says goodbye and closes. Safe to call twice.</summary>
        public void Disconnect()
        {
            if (Connected && !_cancelled)
            {
                TryExchange(ZkProtocol.CmdExit, null, null, Math.Min(_timeoutMs, 800));
            }
            Close();
        }

        public void Dispose()
        {
            Disconnect();
            try { _registration.Dispose(); } catch (Exception) { }
        }

        // ------------------------------------------------------------------ one complete short visit

        /// <summary>The result of one visit with one variant.</summary>
        public sealed class Visit
        {
            public ClockReading Reading { get; set; }
            public List<string> Trace { get; set; }
            public Heard Heard { get; set; }
            public bool ReadFailed { get; set; }
            public bool SetRefused { get; set; }
            public bool OutOfTime { get; set; }
            public ZkCommandSet UsedSet { get; set; }
            public long Ms { get; set; }
        }

        /// <summary>
        /// The whole visit in one call: connect, identify, read users and punches, release. A failure at
        /// any point returns what was read so far and a plain sentence — never an exception.
        /// </summary>
        public static ClockReading ReadAll(string address, int port, int commKey, bool udp, bool withUsers = true, bool withPunches = true, int timeoutMs = 3000)
            => VisitOnce(address, port, commKey, udp, ZkFraming.ChecksumBeforeCount, ZkCommandSet.Auto, withUsers, withPunches, timeoutMs, 60000, CancellationToken.None).Reading;

        /// <summary>1.58.0 — one visit with one chosen variant, bounded by <paramref name="budgetMs"/> and <paramref name="token"/>.</summary>
        public static Visit VisitOnce(string address, int port, int commKey, bool udp, ZkFraming framing, ZkCommandSet set,
                                      bool withUsers, bool withPunches, int timeoutMs, int budgetMs, CancellationToken token)
        {
            var sw = Stopwatch.StartNew();
            var reading = new ClockReading();
            var visit = new Visit { Reading = reading };
            using (var c = new ZkClock(address, port, commKey, udp, timeoutMs, framing, set, token, budgetMs))
            {
                try
                {
                    ClockReach reach = c.Connect(out string problem);
                    reading.Info.Address = address;
                    reading.Info.Port = port;
                    reading.Info.Udp = udp;
                    reading.Info.Reach = reach;
                    if (reach != ClockReach.Ok)
                    {
                        reading.Problem = problem;
                    }
                    else
                    {
                        reading.Info = c.ReadInfo();
                        if (withUsers) reading.Users.AddRange(c.ReadUsers(reading.Info.UserCount));
                        if (withPunches && !c.ReadFailed) { reading.Punches.AddRange(c.ReadPunches(reading.Info.PunchCount, reading.Users)); reading.ImpossibleDates = c.ImpossibleDates; }
                        if (c.OutOfTime)
                        {
                            reading.Info.Reach = ClockReach.TimedOut;
                            reading.Problem = Plain.TimedOut;
                        }
                        else if (c.ReadFailed)
                        {
                            reading.Problem = c.SetRefused ? Plain.Strange : Plain.Interrupted;
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Nothing may escape, whatever the device does.
                    c.Note("unexpected " + ex.GetType().Name);
                    reading.Problem = c.OutOfTime ? Plain.TimedOut : Plain.Interrupted;
                    if (c.OutOfTime) reading.Info.Reach = ClockReach.TimedOut;
                    visit.ReadFailed = true;
                }
                reading.SourceKey = string.IsNullOrWhiteSpace(reading.Info.SerialNumber)
                    ? "ip:" + address
                    : "sn:" + reading.Info.SerialNumber.Trim();
                c.Disconnect();
                visit.Trace = c.Trace.ToList();
                visit.Heard = c.LastHeard;
                visit.ReadFailed |= c.ReadFailed;
                visit.SetRefused = c.SetRefused;
                visit.OutOfTime = c.OutOfTime;
                visit.UsedSet = c.UsedSet;
            }
            visit.Ms = sw.ElapsedMilliseconds;
            return visit;
        }

        // ------------------------------------------------------------------ plumbing

        private string Option(string name)
        {
            ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdOptionsRead, Encoding.ASCII.GetBytes(name + "\0"), name);
            if (p == null || p.Command != ZkProtocol.CmdAckOk) return null;
            string s = ZkProtocol.Text(p.Data, 0, p.Data.Length);
            int eq = s.IndexOf('=');
            return eq >= 0 ? s.Substring(eq + 1).Trim() : null;
        }

        private string Version()
        {
            ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdGetVersion, null);
            return p != null && p.Command == ZkProtocol.CmdAckOk ? ZkProtocol.Text(p.Data, 0, p.Data.Length) : null;
        }

        private int[] Sizes()
        {
            ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdSizes, null);
            if (p == null || p.Command != ZkProtocol.CmdAckOk || p.Data.Length < 80) return null;
            var f = new int[20];
            for (int i = 0; i < 20; i++) f[i] = ZkProtocol.ReadI32(p.Data, i * 4);
            return f;
        }

        /// <summary>Reads a whole table (users or punches) in chunks, then frees the device's buffer.</summary>
        private byte[] ReadBuffer(ushort command, int fct, string what)
        {
            try
            {
                byte[] r = null;
                if (_set != ZkCommandSet.Plain)
                {
                    r = ReadBuffered(command, fct, out bool refused);
                    if (r != null) { UsedSet = ZkCommandSet.Buffered; return r; }
                    if (!refused || _set == ZkCommandSet.Buffered || OutOfTime || !Connected)
                    {
                        if (refused) SetRefused = true;
                        ReadFailed = true;
                        return null;
                    }
                }
                // Older firmware: no buffered read. Ask with the plain command.
                byte[] plain = fct > 0 ? new[] { (byte)fct } : null;
                ZkProtocol.Packet q = TryExchange(command, plain, what + " (plain)");
                if (q != null)
                {
                    if (q.Command == ZkProtocol.CmdData) r = q.Data;
                    else if (q.Command == ZkProtocol.CmdPrepareData) r = CollectData(q);
                    else if (q.Command == ZkProtocol.CmdAckError) SetRefused = true;
                }
                if (r == null) { ReadFailed = true; return null; }
                UsedSet = ZkCommandSet.Plain;
                return r;
            }
            catch (Exception ex)
            {
                Note(what + " → " + ex.GetType().Name);
                ReadFailed = true;
                return null;
            }
        }

        private byte[] ReadBuffered(ushort command, int fct, out bool refused)
        {
            refused = false;
            var request = new byte[11];
            request[0] = 1;
            ZkProtocol.WriteU16(request, 1, command);
            ZkProtocol.WriteI32(request, 3, fct);
            ZkProtocol.WriteI32(request, 7, 0);
            ZkProtocol.Packet p = TryExchange(ZkProtocol.CmdBufferRequest, request, ZkProtocol.CommandName(command));
            if (p == null) return null;

            if (p.Command == ZkProtocol.CmdData) return p.Data;
            if (p.Command == ZkProtocol.CmdPrepareData) return CollectData(p);
            if (p.Command != ZkProtocol.CmdAckOk)
            {
                refused = true;
                return null;
            }

            if (p.Data.Length < 5) { refused = true; return null; }
            int size = ZkProtocol.ReadI32(p.Data, 1);
            if (size <= 0) { FreeData(); return new byte[4]; }
            if (size > 64 * 1024 * 1024) { Note("buffer → " + size + " B announced, refused (too big)"); return null; }
            int max = _udp ? 16 * 1024 : 0xFFC0;
            var all = new MemoryStream(size);
            for (int start = 0; start < size; start += max)
            {
                if (OutOfTime) return null;
                int len = Math.Min(max, size - start);
                var chunkRequest = new byte[8];
                ZkProtocol.WriteI32(chunkRequest, 0, start);
                ZkProtocol.WriteI32(chunkRequest, 4, len);
                ZkProtocol.Packet c = TryExchange(ZkProtocol.CmdBufferChunk, chunkRequest, start + "+" + len);
                if (c == null) return null;
                byte[] chunk = c.Command == ZkProtocol.CmdData ? c.Data
                             : c.Command == ZkProtocol.CmdPrepareData ? CollectData(c) : null;
                if (chunk == null) return null;
                all.Write(chunk, 0, chunk.Length);
            }
            FreeData();
            return all.ToArray();
        }

        /// <summary>After « prepare data (N bytes) », the device sends data packets, then « OK ». Bounded in bytes, packets and time.</summary>
        private byte[] CollectData(ZkProtocol.Packet prepare)
        {
            int expected = prepare.Data.Length >= 4 ? ZkProtocol.ReadI32(prepare.Data, 0) : 0;
            if (expected < 0 || expected > 64 * 1024 * 1024) { Note("prepare → " + expected + " B, refused"); return null; }
            var ms = new MemoryStream(Math.Max(0, expected));
            for (int packets = 0; packets < 100000; packets++)
            {
                if (OutOfTime) { Note("data → out of time after " + ms.Length + " B"); return null; }
                ZkProtocol.Packet p = Receive(_timeoutMs);
                if (p == null) { Note("data → " + LastHeard + " after " + ms.Length + " B"); return null; }
                if (p.Command == ZkProtocol.CmdData)
                {
                    ms.Write(p.Data, 0, p.Data.Length);
                    if (ms.Length > Math.Max(expected, 0) + 1024 * 1024) { Note("data → more than announced, refused"); return null; }
                    continue;
                }
                if (p.Command == ZkProtocol.CmdAckOk) return ms.ToArray();
                Note("data → " + ZkProtocol.CommandName(p.Command));
                return null;
            }
            return null;
        }

        private void FreeData() => TryExchange(ZkProtocol.CmdFreeData, null);

        /// <summary>Old 8-byte records name the device's internal slot, not the user number: translate it.</summary>
        private static string ByUid(IReadOnlyList<ClockUser> users, int uid)
        {
            ClockUser u = users?.FirstOrDefault(x => x.Uid == uid);
            return u != null ? u.Number : uid.ToString();
        }

        private static int RecordSize(int total, int? count, int[] sizes)
        {
            if (count.HasValue && count.Value > 0 && total % count.Value == 0)
            {
                int s = total / count.Value;
                if (sizes.Contains(s)) return s;
            }
            foreach (int s in sizes) if (total % s == 0) return s;
            return 0;
        }

        private static ClockUser User72(byte[] b, int o)
        {
            string number = ZkProtocol.Text(b, o + 48, 24);
            if (string.IsNullOrWhiteSpace(number)) number = ZkProtocol.ReadU16(b, o).ToString();
            uint card = ZkProtocol.ReadU32(b, o + 35);
            return new ClockUser { Uid = ZkProtocol.ReadU16(b, o), Number = number.Trim(), Name = ZkProtocol.Text(b, o + 11, 24), Card = card == 0 ? null : card.ToString() };
        }

        private static ClockUser User28(byte[] b, int o)
        {
            uint id = ZkProtocol.ReadU32(b, o + 24);
            string number = id != 0 ? id.ToString() : ZkProtocol.ReadU16(b, o).ToString();
            uint card = ZkProtocol.ReadU32(b, o + 16);
            return new ClockUser { Uid = ZkProtocol.ReadU16(b, o), Number = number, Name = ZkProtocol.Text(b, o + 8, 8), Card = card == 0 ? null : card.ToString() };
        }

        /// <summary>Sends and waits for one answer. Null when nothing usable came back (see <see cref="LastHeard"/>). Never throws.</summary>
        private ZkProtocol.Packet TryExchange(ushort command, byte[] data, string label = null, int timeoutMs = 0)
        {
            long t0 = _watch.ElapsedMilliseconds;
            string name = ZkProtocol.CommandName(command) + (label == null ? string.Empty : " " + label);
            if (OutOfTime)
            {
                LastHeard = _cancelled ? Heard.Cancelled : Heard.OutOfTime;
                Note(name + " → not sent (" + LastHeard + ")");
                return null;
            }
            try
            {
                Send(command, data);
            }
            catch (InvalidOperationException)
            {
                throw; // law 1: a refused command is a programming error, never a device problem
            }
            catch (Exception ex)
            {
                LastHeard = _cancelled ? Heard.Cancelled : Heard.Closed;
                Note(name + " → send failed " + ex.GetType().Name + " " + SocketCode(ex));
                return null;
            }
            ZkProtocol.Packet p = Receive(timeoutMs > 0 ? timeoutMs : _timeoutMs);
            long ms = _watch.ElapsedMilliseconds - t0;
            if (p == null)
            {
                Note(name + " → " + LastHeard.ToString().ToLowerInvariant() + " " + ms + " ms");
                return null;
            }
            _reply = p.Reply;
            Note(name + " → " + ZkProtocol.CommandName(p.Command) + " " + p.Data.Length + " B " + ms + " ms" + Hex(command, p));
            return p;
        }

        /// <summary>The single door to the wire. Law 1 is enforced here.</summary>
        private void Send(ushort command, byte[] data)
        {
            if (!ZkProtocol.Allowed.Contains(command))
                throw new InvalidOperationException("Refused: this program only reads from the device.");
            if (command == ZkProtocol.CmdSetTime && !_clockWriteAllowed)
                throw new InvalidOperationException("Refused: the clock is set only when the customer presses the button.");

            byte[] packet = ZkProtocol.Build(command, _session, _reply, data, _framing, out ushort sent);
            _reply = sent;
            Sent.Add(command);
            if (_udp)
            {
                _udpClient.Send(packet, packet.Length, _udpPeer);
            }
            else
            {
                byte[] wire = ZkProtocol.TcpWrap(packet);
                _stream.WriteTimeout = Math.Max(100, Math.Min(_timeoutMs, Math.Max(100, Remaining)));
                _stream.Write(wire, 0, wire.Length);
            }
        }

        private ZkProtocol.Packet Receive(int timeoutMs)
        {
            LastHeard = Heard.Nothing;
            int wait = Math.Min(timeoutMs, Remaining);
            if (_cancelled) { LastHeard = Heard.Cancelled; return null; }
            if (wait <= 0) { LastHeard = Heard.OutOfTime; return null; }
            try
            {
                if (_udp)
                {
                    _udpClient.Client.ReceiveTimeout = Math.Max(50, wait);
                    IPEndPoint from = null;
                    byte[] d = _udpClient.Receive(ref from);
                    ZkProtocol.Packet up = ZkProtocol.Parse(d);
                    LastHeard = up == null ? Heard.Garbage : Heard.Answer;
                    return up;
                }
                int headGot;
                byte[] head = ReadExact(8, wait, out headGot);
                if (head == null)
                {
                    if (LastHeard == Heard.Nothing) LastHeard = headGot > 0 ? Heard.Partial : Heard.Silence;
                    return null;
                }
                if (head[0] != 0x50 || head[1] != 0x50 || head[2] != 0x82 || head[3] != 0x7D)
                {
                    LastHeard = Heard.Garbage;
                    return null;
                }
                int len = ZkProtocol.ReadI32(head, 4);
                if (len < 8 || len > 16 * 1024 * 1024)
                {
                    LastHeard = Heard.Garbage;
                    return null;
                }
                byte[] body = ReadExact(len, Math.Max(wait, Math.Min(_timeoutMs, Remaining)), out int _);
                if (body == null)
                {
                    if (LastHeard == Heard.Nothing || LastHeard == Heard.Silence) LastHeard = Heard.Partial;
                    return null;
                }
                LastHeard = Heard.Answer;
                return ZkProtocol.Parse(body);
            }
            catch (Exception ex)
            {
                if (_cancelled) LastHeard = Heard.Cancelled;
                else if (IsTimeout(ex)) LastHeard = Remaining <= 0 ? Heard.OutOfTime : Heard.Silence;
                else LastHeard = Heard.Closed;
                return null;
            }
        }

        /// <summary>Reads exactly n bytes, giving up after <paramref name="waitMs"/> or when the visit's budget runs out.</summary>
        private byte[] ReadExact(int n, int waitMs, out int got)
        {
            var buf = new byte[n];
            got = 0;
            var sw = Stopwatch.StartNew();
            while (got < n)
            {
                int left = (int)Math.Min(waitMs - sw.ElapsedMilliseconds, Remaining);
                if (_cancelled) { LastHeard = Heard.Cancelled; return null; }
                if (left <= 0) { LastHeard = Remaining <= 0 ? Heard.OutOfTime : (got > 0 ? Heard.Partial : Heard.Silence); return null; }
                _stream.ReadTimeout = Math.Max(50, left);
                int r;
                try { r = _stream.Read(buf, got, n - got); }
                catch (Exception ex)
                {
                    if (_cancelled) LastHeard = Heard.Cancelled;
                    else if (IsTimeout(ex)) LastHeard = Remaining <= 0 ? Heard.OutOfTime : (got > 0 ? Heard.Partial : Heard.Silence);
                    else LastHeard = Heard.Closed;
                    return null;
                }
                if (r <= 0) { LastHeard = Heard.Closed; return null; }
                got += r;
            }
            return buf;
        }

        private static bool IsTimeout(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is SocketException se && se.SocketErrorCode == SocketError.TimedOut) return true;
                if (e is TimeoutException) return true;
            }
            return false;
        }

        private static string SocketCode(Exception ex)
        {
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                if (e is SocketException se) return se.SocketErrorCode.ToString();
            }
            return string.Empty;
        }

        /// <summary>Hex of an answer — only for commands whose answers can never carry a person's data.</summary>
        private static string Hex(ushort command, ZkProtocol.Packet p)
        {
            switch (command)
            {
                case ZkProtocol.CmdConnect:
                case ZkProtocol.CmdAuth:
                case ZkProtocol.CmdExit:
                case ZkProtocol.CmdGetVersion:
                case ZkProtocol.CmdOptionsRead:
                case ZkProtocol.CmdSizes:
                case ZkProtocol.CmdGetTime:
                case ZkProtocol.CmdSetTime:
                case ZkProtocol.CmdFreeData:
                case ZkProtocol.CmdBufferRequest:
                    if (p.Command == ZkProtocol.CmdData || p.Command == ZkProtocol.CmdPrepareData) return string.Empty;
                    if (command == ZkProtocol.CmdBufferRequest && p.Command != ZkProtocol.CmdAckOk) return string.Empty;
                    var sb = new StringBuilder(" [s=").Append(p.Session).Append(" r=").Append(p.Reply);
                    int n = Math.Min(p.Data.Length, 48);
                    if (n > 0)
                    {
                        sb.Append(" hex=");
                        for (int i = 0; i < n; i++) sb.Append(p.Data[i].ToString("x2"));
                        if (p.Data.Length > n) sb.Append('…');
                    }
                    return sb.Append(']').ToString();
                default:
                    return string.Empty;
            }
        }

        internal void Note(string line)
        {
            if (Trace.Count < MaxTraceLines) Trace.Add(line);
            else if (Trace.Count == MaxTraceLines) Trace.Add("…");
        }

        private void Close()
        {
            Connected = false;
            try { _stream?.Dispose(); } catch (Exception) { }
            try { _tcp?.Close(); } catch (Exception) { }
            try { _udpClient?.Close(); } catch (Exception) { }
            _stream = null;
            _tcp = null;
            _udpClient = null;
        }

        /// <summary>The plain sentences (FR / AR) — never an error code.</summary>
        public static class Plain
        {
            public const string Unreachable = "La pointeuse ne répond pas. Vérifiez qu'elle est allumée et branchée au réseau, puis appuyez à nouveau. Sinon, prenez le fichier sur une clé USB. / الجهاز لا يرد. تأكد أنه مشغّل ومربوط بالشبكة، ثم اضغط مرة أخرى. وإلا خذ الملف من مفتاح USB.";
            public const string Busy = "Un autre programme utilise l'appareil en ce moment. Réessayez dans un instant, ou importez depuis une clé USB. / برنامج آخر يستعمل الجهاز الآن. أعد المحاولة بعد قليل، أو استورد من مفتاح USB.";
            public const string NeedsCode = "L'appareil est protégé par un code de communication. Saisissez-le (il se trouve dans le menu Communication de l'appareil). / الجهاز محمي برمز اتصال. أدخله (تجده في قائمة الاتصال في الجهاز).";
            public const string Strange = "L'appareil a répondu d'une façon inattendue. Rien n'a été modifié ; importez depuis une clé USB. / رد الجهاز بطريقة غير متوقعة. لم يتغير شيء؛ استورد من مفتاح USB.";
            public const string Interrupted = "La lecture a été interrompue. Rien n'a été modifié ; réessayez. / انقطعت القراءة. لم يتغير شيء؛ أعد المحاولة.";
            public const string TimedOut = "L'appareil a mis trop de temps à répondre. Rien n'a été modifié ; réessayez, ou importez depuis une clé USB. / استغرق الجهاز وقتا طويلا للرد. لم يتغير شيء؛ أعد المحاولة، أو استورد من مفتاح USB.";
            public const string OtherDevice = "Un autre appareil répond à cette adresse (numéro de série différent). Rien n'a été lu : vérifiez l'adresse. / جهاز آخر يرد على هذا العنوان (رقم تسلسلي مختلف). لم نقرأ شيئا: تحقق من العنوان.";
        }
    }
}
