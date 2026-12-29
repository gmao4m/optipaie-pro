using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.57.0 — a fingerprint clock that speaks the ZKTeco protocol over real TCP on 127.0.0.1 (no device here,
    /// so this is what « proven against a simulator » means). It behaves like the terminal the customer met:
    ///   * it accepts only <see cref="MaxSessions"/> sessions; a further client gets the line but NO answer
    ///     (exactly what happened while H-ATTENDENCE held the real device);
    ///   * it ignores packets whose checksum is not made its way (the real device did);
    ///   * it can demand a communication code (ACK_UNAUTH, then CMD_AUTH);
    ///   * it refuses (and records) every command that would delete or change something.
    ///
    /// 1.58.0 — it can also misbehave in every way we could think of (<see cref="Misbehave"/>), accept only the
    /// other framing (<see cref="Framing"/>), know only the older plain commands (<see cref="Buffered"/> = false),
    /// or speak only UDP (<see cref="UdpOnly"/>).
    /// </summary>
    public sealed class ZkSimulator : IDisposable
    {
        public sealed class User
        {
            public int Uid;
            public string Number;
            public string Name;
            public string Card;
        }

        public sealed class Punch
        {
            public string Number;
            public DateTime Time;
            public byte State;
        }

        /// <summary>1.58.0 — the ways a device can misbehave.</summary>
        public enum Misbehaviour
        {
            None,
            /// <summary>Accepts the line, reads everything, answers nothing, ever.</summary>
            Silence,
            /// <summary>Accepts the line and closes it at once.</summary>
            CloseAtOnce,
            /// <summary>Answers the hello with the start of a packet, then nothing.</summary>
            HalfReply,
            /// <summary>Answers the hello with bytes that are not the protocol.</summary>
            Garbage,
            /// <summary>Answers the hello after <see cref="LateBy"/> (90 seconds by default).</summary>
            LateReply,
            /// <summary>Behaves, then drops the line in the middle of sending the users.</summary>
            DropMidRead,
            /// <summary>Behaves, but every answer trickles one byte at a time.</summary>
            SlowDrip,
            /// <summary>Behaves, then sends data packets for ever when the users are asked for.</summary>
            EndlessData
        }

        private readonly TcpListener _listener;
        private readonly UdpClient _udp;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private int _sessions;
        private readonly Random _random = new Random(1957);

        public ZkSimulator(int port = 0) : this(port, udpOnly: false) { }

        private ZkSimulator(int port, bool udpOnly)
        {
            if (udpOnly)
            {
                var probe = new TcpListener(IPAddress.Loopback, port);
                probe.Start();
                Port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, Port));
                Task.Run(UdpLoop);
            }
            else
            {
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
                Task.Run(AcceptLoop);
            }
        }

        /// <summary>1.58.0 — an old device that speaks only UDP (nothing listens on TCP at its port).</summary>
        public static ZkSimulator UdpOnly() => new ZkSimulator(0, udpOnly: true);

        public int Port { get; }
        public string Model { get; set; } = "MB360";
        public string Serial { get; set; } = "CKUH204560123";
        public int MaxSessions { get; set; } = 1;
        public int CommKey { get; set; }
        /// <summary>Device clock minus real time.</summary>
        public TimeSpan ClockOffset { get; set; }
        public int UserRecordSize { get; set; } = 72;
        public int PunchRecordSize { get; set; } = 40;
        public List<User> Users { get; } = new List<User>();
        public List<Punch> Punches { get; } = new List<Punch>();

        /// <summary>1.58.0 — how the device misbehaves (None: it behaves).</summary>
        public Misbehaviour Misbehave { get; set; }
        /// <summary>1.58.0 — how late a <see cref="Misbehaviour.LateReply"/> comes.</summary>
        public TimeSpan LateBy { get; set; } = TimeSpan.FromSeconds(90);
        /// <summary>1.70.0 — how many punches the simulated device says it can hold (0 = it does not say).</summary>
        public int PunchCapacity { get; set; }
        /// <summary>1.58.0 — the only framing this device accepts.</summary>
        public ZkFraming Framing { get; set; } = ZkFraming.ChecksumBeforeCount;
        /// <summary>1.58.0 — false: an older firmware that knows only the plain user / log commands.</summary>
        public bool Buffered { get; set; } = true;

        /// <summary>Every command received, in order (all clients).</summary>
        public ConcurrentQueue<ushort> Received { get; } = new ConcurrentQueue<ushort>();
        /// <summary>Commands refused because they would delete or change something.</summary>
        public ConcurrentQueue<ushort> Refused { get; } = new ConcurrentQueue<ushort>();
        public int BadChecksums;
        public int SilentConnects;
        public int ClockWrites;
        public int Connections;
        /// <summary>Open lines right now. The program closes its socket; this server notices on its own thread a moment later, so a closing line gets up to 2 s to be counted out.</summary>
        public int ActiveSessions { get { for (int i = 0; i < 100 && _sessions > 0; i++) System.Threading.Thread.Sleep(20); return _sessions; } }
        private int _openLines;
        /// <summary>1.58.0 — TCP lines currently open from a client (whatever the device answers on them).</summary>
        public int OpenLines => _openLines;

        public void AddUser(string number, string name, string card = null)
        {
            Users.Add(new User { Uid = Users.Count + 1, Number = number, Name = name, Card = card });
        }

        public void AddPunch(string number, DateTime time, byte state = 0)
        {
            Punches.Add(new Punch { Number = number, Time = time, State = state });
        }

        // ------------------------------------------------------------------ one session's state

        private sealed class Session
        {
            public bool HoldsSlot;
            public ushort Id;
            public bool Authed;
            public byte[] Buffer;
        }

        /// <summary>Where answers go: a TCP stream (with its magic prefix) or a UDP peer.</summary>
        private interface IWire
        {
            void Write(byte[] packet);
            void Raw(byte[] bytes);
            void Close();
        }

        private sealed class TcpWire : IWire
        {
            private readonly NetworkStream _s;
            private readonly TcpClient _c;
            private readonly ZkSimulator _sim;
            public TcpWire(TcpClient c, NetworkStream s, ZkSimulator sim) { _c = c; _s = s; _sim = sim; }

            public void Write(byte[] packet)
            {
                byte[] wire = ZkProtocol.TcpWrap(packet);
                if (_sim.Misbehave == Misbehaviour.SlowDrip)
                {
                    foreach (byte b in wire)
                    {
                        if (_sim._stop.IsCancellationRequested) return;
                        lock (_s) _s.WriteByte(b);
                        Thread.Sleep(400);
                    }
                    return;
                }
                lock (_s) _s.Write(wire, 0, wire.Length);
            }

            public void Raw(byte[] bytes) { lock (_s) _s.Write(bytes, 0, bytes.Length); }
            public void Close() { try { _c.Close(); } catch { } }
        }

        private sealed class UdpWire : IWire
        {
            private readonly UdpClient _u;
            private readonly IPEndPoint _peer;
            public UdpWire(UdpClient u, IPEndPoint peer) { _u = u; _peer = peer; }
            public void Write(byte[] packet) { _u.Send(packet, packet.Length, _peer); }
            public void Raw(byte[] bytes) { _u.Send(bytes, bytes.Length, _peer); }
            public void Close() { }
        }

        // ------------------------------------------------------------------ TCP

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                Interlocked.Increment(ref Connections);
                _ = Task.Run(() => Serve(c));
            }
        }

        private void Serve(TcpClient client)
        {
            var state = new Session();
            Interlocked.Increment(ref _openLines);
            try
            {
                using (client)
                {
                    NetworkStream s = client.GetStream();
                    var wire = new TcpWire(client, s, this);
                    if (Misbehave == Misbehaviour.CloseAtOnce) { client.Close(); return; }
                    while (!_stop.IsCancellationRequested)
                    {
                        byte[] payload = ReadFrame(s);
                        if (payload == null) return;
                        if (!Handle(state, payload, wire)) return;
                    }
                }
            }
            catch (Exception)
            {
                // a client that went away
            }
            finally
            {
                Interlocked.Decrement(ref _openLines);
                if (state.HoldsSlot) Interlocked.Decrement(ref _sessions);
            }
        }

        // ------------------------------------------------------------------ UDP (each peer = one session)

        private readonly ConcurrentDictionary<string, Session> _udpSessions = new ConcurrentDictionary<string, Session>();

        private async Task UdpLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                UdpReceiveResult r;
                try { r = await _udp.ReceiveAsync().ConfigureAwait(false); }
                catch { if (_stop.IsCancellationRequested) return; continue; }
                Session state = _udpSessions.GetOrAdd(r.RemoteEndPoint.ToString(), _ => new Session());
                try
                {
                    if (!Handle(state, r.Buffer, new UdpWire(_udp, r.RemoteEndPoint)))
                    {
                        if (state.HoldsSlot) { state.HoldsSlot = false; Interlocked.Decrement(ref _sessions); }
                        _udpSessions.TryRemove(r.RemoteEndPoint.ToString(), out Session _);
                    }
                }
                catch { }
            }
        }

        // ------------------------------------------------------------------ the device's behaviour

        /// <summary>Handles one packet. False: the session is over.</summary>
        private bool Handle(Session st, byte[] payload, IWire w)
        {
            if (!ZkProtocol.ChecksumValid(payload, Framing)) { Interlocked.Increment(ref BadChecksums); return true; }
            ZkProtocol.Packet p = ZkProtocol.Parse(payload);
            Received.Enqueue(p.Command);

            if (p.Command == ZkProtocol.CmdConnect)
            {
                switch (Misbehave)
                {
                    case Misbehaviour.Silence:
                        return true;
                    case Misbehaviour.HalfReply:
                        w.Raw(new byte[] { 0x50, 0x50, 0x82, 0x7D, 16, 0, 0, 0, 0xD0, 0x07 });
                        return true;
                    case Misbehaviour.Garbage:
                        w.Raw(Encoding.ASCII.GetBytes("HTTP/1.1 400 Bad Request\r\n\r\n<html>nope</html>"));
                        return true;
                    case Misbehaviour.LateReply:
                        try { Task.Delay(LateBy, _stop.Token).Wait(); } catch { return false; }
                        break;
                }
                if (!st.HoldsSlot)
                {
                    if (Interlocked.Increment(ref _sessions) > MaxSessions)
                    {
                        Interlocked.Decrement(ref _sessions);
                        Interlocked.Increment(ref SilentConnects);
                        return true; // the line is open, but the device does not answer
                    }
                    st.HoldsSlot = true;
                }
                lock (_random) st.Id = (ushort)_random.Next(1000, 60000);
                st.Authed = CommKey == 0;
                Send(w, st.Authed ? ZkProtocol.CmdAckOk : ZkProtocol.CmdAckUnauth, st.Id, p.Reply, null);
                return true;
            }
            if (!st.HoldsSlot) return true;

            if (p.Command == ZkProtocol.CmdAuth)
            {
                byte[] want = ZkProtocol.CommKey(CommKey, st.Id);
                st.Authed = p.Data.Length >= 4 && want.SequenceEqual(p.Data.Take(4));
                Send(w, st.Authed ? ZkProtocol.CmdAckOk : ZkProtocol.CmdAckUnauth, st.Id, p.Reply, null);
                return true;
            }
            if (!st.Authed) { Send(w, ZkProtocol.CmdAckUnauth, st.Id, p.Reply, null); return true; }

            switch (p.Command)
            {
                case ZkProtocol.CmdExit:
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, null);
                    return false;
                case ZkProtocol.CmdOptionsRead:
                    string key = Encoding.ASCII.GetString(p.Data).TrimEnd('\0');
                    string val = key == "~DeviceName" ? Model : key == "~SerialNumber" ? Serial : null;
                    if (val == null) Send(w, ZkProtocol.CmdAckError, st.Id, p.Reply, null);
                    else Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, Encoding.ASCII.GetBytes(key + "=" + val + "\0"));
                    break;
                case ZkProtocol.CmdGetVersion:
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, Encoding.ASCII.GetBytes("Ver 6.60 Sim 2026\0"));
                    break;
                case ZkProtocol.CmdSizes:
                    var sizes = new byte[92];
                    lock (Users) { ZkProtocol.WriteI32(sizes, 16, Users.Count); ZkProtocol.WriteI32(sizes, 24, Users.Count); }
                    lock (Punches) ZkProtocol.WriteI32(sizes, 32, Punches.Count);
                    ZkProtocol.WriteI32(sizes, 64, PunchCapacity);
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, sizes);
                    break;
                case ZkProtocol.CmdGetTime:
                    var t = new byte[4];
                    ZkProtocol.WriteI32(t, 0, (int)ZkProtocol.EncodeTime(DateTime.Now + ClockOffset));
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, t);
                    break;
                case ZkProtocol.CmdSetTime:
                    Interlocked.Increment(ref ClockWrites);
                    ClockOffset = ZkProtocol.DecodeTime(ZkProtocol.ReadU32(p.Data, 0)) - DateTime.Now;
                    if (Math.Abs(ClockOffset.TotalSeconds) < 5) ClockOffset = TimeSpan.Zero;
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, null);
                    break;
                case ZkProtocol.CmdBufferRequest:
                    if (!Buffered) { Send(w, ZkProtocol.CmdAckError, st.Id, p.Reply, null); break; }
                    ushort what = ZkProtocol.ReadU16(p.Data, 1);
                    st.Buffer = what == ZkProtocol.CmdUserRead ? UserBlob() : what == ZkProtocol.CmdLogRead ? PunchBlob() : null;
                    if (st.Buffer == null) { Send(w, ZkProtocol.CmdAckError, st.Id, p.Reply, null); break; }
                    var info = new byte[9];
                    ZkProtocol.WriteI32(info, 1, st.Buffer.Length);
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, info);
                    break;
                case ZkProtocol.CmdBufferChunk:
                    int start = ZkProtocol.ReadI32(p.Data, 0), len = ZkProtocol.ReadI32(p.Data, 4);
                    if (st.Buffer == null || start < 0 || start + len > st.Buffer.Length) { Send(w, ZkProtocol.CmdAckError, st.Id, p.Reply, null); break; }
                    if (!SendData(w, st.Id, p.Reply, st.Buffer.Skip(start).Take(len).ToArray())) return false;
                    break;
                case ZkProtocol.CmdFreeData:
                    st.Buffer = null;
                    Send(w, ZkProtocol.CmdAckOk, st.Id, p.Reply, null);
                    break;
                case ZkProtocol.CmdUserRead:
                    if (Buffered) goto default; // a newer firmware here: plain table commands are not part of its set
                    if (!SendData(w, st.Id, p.Reply, UserBlob())) return false;
                    break;
                case ZkProtocol.CmdLogRead:
                    if (Buffered) goto default;
                    if (!SendData(w, st.Id, p.Reply, PunchBlob())) return false;
                    break;
                default:
                    // Clear logs, delete user, write a setting, disable the device, restart…: refused.
                    if (p.Command != ZkProtocol.CmdUserRead && p.Command != ZkProtocol.CmdLogRead) Refused.Enqueue(p.Command);
                    Send(w, ZkProtocol.CmdAckError, st.Id, p.Reply, null);
                    break;
            }
            return true;
        }

        /// <summary>« Prepare N bytes », the data in two packets (like a real device splitting), then « OK ». False: the line was dropped.</summary>
        private bool SendData(IWire w, ushort session, ushort reply, byte[] data)
        {
            var prep = new byte[4];
            ZkProtocol.WriteI32(prep, 0, data.Length);
            Send(w, ZkProtocol.CmdPrepareData, session, reply, prep);
            int half = data.Length / 2;
            if (Misbehave == Misbehaviour.DropMidRead)
            {
                Send(w, ZkProtocol.CmdData, session, reply, data.Take(half).ToArray());
                w.Close();
                return false;
            }
            if (Misbehave == Misbehaviour.EndlessData)
            {
                var chunk = new byte[512];
                while (!_stop.IsCancellationRequested)
                {
                    try { Send(w, ZkProtocol.CmdData, session, reply, chunk); }
                    catch { return false; }
                }
                return false;
            }
            Send(w, ZkProtocol.CmdData, session, reply, data.Take(half).ToArray());
            Send(w, ZkProtocol.CmdData, session, reply, data.Skip(half).ToArray());
            Send(w, ZkProtocol.CmdAckOk, session, reply, null);
            return true;
        }

        private byte[] UserBlob()
        {
            List<User> users;
            lock (Users) users = Users.ToList();
            var ms = new MemoryStream();
            foreach (User u in users)
            {
                var r = new byte[UserRecordSize];
                ZkProtocol.WriteU16(r, 0, (ushort)u.Uid);
                uint card = string.IsNullOrEmpty(u.Card) ? 0 : uint.Parse(u.Card);
                if (UserRecordSize == 72)
                {
                    Put(r, 11, 24, u.Name);
                    ZkProtocol.WriteI32(r, 35, (int)card);
                    Put(r, 48, 24, u.Number);
                }
                else
                {
                    Put(r, 8, 8, u.Name);
                    ZkProtocol.WriteI32(r, 16, (int)card);
                    ZkProtocol.WriteI32(r, 24, int.Parse(u.Number));
                }
                ms.Write(r, 0, r.Length);
            }
            return WithTotal(ms.ToArray());
        }

        private byte[] PunchBlob()
        {
            List<Punch> punches;
            lock (Punches) punches = Punches.ToList();
            List<User> users;
            lock (Users) users = Users.ToList();
            var ms = new MemoryStream();
            foreach (Punch p in punches)
            {
                var r = new byte[PunchRecordSize];
                uint t = ZkProtocol.EncodeTime(p.Time);
                if (PunchRecordSize == 40)
                {
                    User u = users.FirstOrDefault(x => x.Number == p.Number);
                    ZkProtocol.WriteU16(r, 0, (ushort)(u?.Uid ?? 0));
                    Put(r, 2, 24, p.Number);
                    r[26] = 1;
                    ZkProtocol.WriteI32(r, 27, (int)t);
                    r[31] = p.State;
                }
                else if (PunchRecordSize == 16)
                {
                    ZkProtocol.WriteI32(r, 0, int.Parse(p.Number));
                    ZkProtocol.WriteI32(r, 4, (int)t);
                    r[8] = 1;
                    r[9] = p.State;
                }
                else
                {
                    User u = users.FirstOrDefault(x => x.Number == p.Number);
                    ZkProtocol.WriteU16(r, 0, (ushort)(u?.Uid ?? 0));
                    r[2] = 1;
                    ZkProtocol.WriteI32(r, 3, (int)t);
                    r[7] = p.State;
                }
                ms.Write(r, 0, r.Length);
            }
            return WithTotal(ms.ToArray());
        }

        private static byte[] WithTotal(byte[] body)
        {
            var b = new byte[body.Length + 4];
            ZkProtocol.WriteI32(b, 0, body.Length);
            Buffer.BlockCopy(body, 0, b, 4, body.Length);
            return b;
        }

        private static void Put(byte[] r, int o, int len, string text)
        {
            byte[] b = Encoding.UTF8.GetBytes(text ?? string.Empty); // newer firmwares store UTF-8 (Arabic names too)
            Buffer.BlockCopy(b, 0, r, o, Math.Min(len - 1, b.Length));
        }

        private static void Send(IWire w, ushort cmd, ushort session, ushort reply, byte[] data)
        {
            data = data ?? new byte[0];
            var buf = new byte[8 + data.Length];
            ZkProtocol.WriteU16(buf, 0, cmd);
            ZkProtocol.WriteU16(buf, 4, session);
            ZkProtocol.WriteU16(buf, 6, reply);
            Buffer.BlockCopy(data, 0, buf, 8, data.Length);
            ZkProtocol.WriteU16(buf, 2, ZkProtocol.Checksum(buf, buf.Length));
            w.Write(buf);
        }

        private static byte[] ReadFrame(NetworkStream s)
        {
            byte[] head = Exact(s, 8);
            if (head == null) return null;
            int len = ZkProtocol.ReadI32(head, 4);
            if (len < 8 || len > 1 << 20) return null;
            return Exact(s, len);
        }

        private static byte[] Exact(NetworkStream s, int n)
        {
            var b = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = s.Read(b, got, n - got);
                if (r <= 0) return null;
                got += r;
            }
            return b;
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _listener?.Stop(); } catch { }
            try { _udp?.Close(); } catch { }
        }

        // ------------------------------------------------------------------ « the other program »

        /// <summary>
        /// The company's existing attendance program: it holds its own session on the device (like H-ATTENDENCE),
        /// reads users and punches through it, and must never lose either because of us.
        /// </summary>
        public sealed class OtherProgram : IDisposable
        {
            private readonly ZkClock _clock;

            public OtherProgram(int port, int commKey = 0)
            {
                _clock = new ZkClock("127.0.0.1", port, commKey, budgetMs: 600000);
                Reach = _clock.Connect(out string _);
            }

            public OptiPaie.Core.TimeClock.ClockReach Reach { get; }

            /// <summary>Reads through its OWN still-open session. Returns (users, punches), or (-1,-1) if it lost the line.</summary>
            public (int Users, int Punches) ReadNow()
            {
                if (!_clock.Connected) return (-1, -1);
                var users = _clock.ReadUsers(null);
                var punches = _clock.ReadPunches(null, users);
                return (users.Count, punches.Count);
            }

            public bool StillConnected => _clock.Connected;

            public void Dispose() => _clock.Disconnect();
        }
    }
}
