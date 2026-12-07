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
    ///   * it ignores packets whose checksum is not made the reference way (the real device did);
    ///   * it can demand a communication code (ACK_UNAUTH, then CMD_AUTH);
    ///   * it refuses (and records) every command that would delete or change something.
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

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private int _sessions;
        private readonly Random _random = new Random(1957);

        public ZkSimulator(int port = 0)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run(AcceptLoop);
        }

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

        /// <summary>Every command received, in order (all clients).</summary>
        public ConcurrentQueue<ushort> Received { get; } = new ConcurrentQueue<ushort>();
        /// <summary>Commands refused because they would delete or change something.</summary>
        public ConcurrentQueue<ushort> Refused { get; } = new ConcurrentQueue<ushort>();
        public int BadChecksums;
        public int SilentConnects;
        public int ClockWrites;
        public int ActiveSessions => _sessions;

        public void AddUser(string number, string name, string card = null)
        {
            Users.Add(new User { Uid = Users.Count + 1, Number = number, Name = name, Card = card });
        }

        public void AddPunch(string number, DateTime time, byte state = 0)
        {
            Punches.Add(new Punch { Number = number, Time = time, State = state });
        }

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => Serve(c));
            }
        }

        private void Serve(TcpClient client)
        {
            bool holdsSlot = false;
            ushort session = 0;
            bool authed = false;
            byte[] buffer = null;
            try
            {
                using (client)
                {
                    NetworkStream s = client.GetStream();
                    while (!_stop.IsCancellationRequested)
                    {
                        byte[] payload = ReadFrame(s);
                        if (payload == null) return;
                        if (!ZkProtocol.ChecksumValid(payload)) { Interlocked.Increment(ref BadChecksums); continue; }
                        ZkProtocol.Packet p = ZkProtocol.Parse(payload);
                        Received.Enqueue(p.Command);

                        if (p.Command == ZkProtocol.CmdConnect)
                        {
                            if (!holdsSlot)
                            {
                                if (Interlocked.Increment(ref _sessions) > MaxSessions)
                                {
                                    Interlocked.Decrement(ref _sessions);
                                    Interlocked.Increment(ref SilentConnects);
                                    continue; // the line is open, but the device does not answer
                                }
                                holdsSlot = true;
                            }
                            session = (ushort)_random.Next(1000, 60000);
                            authed = CommKey == 0;
                            Send(s, authed ? ZkProtocol.CmdAckOk : ZkProtocol.CmdAckUnauth, session, p.Reply, null);
                            continue;
                        }
                        if (!holdsSlot) continue;

                        if (p.Command == ZkProtocol.CmdAuth)
                        {
                            byte[] want = ZkProtocol.CommKey(CommKey, session);
                            authed = p.Data.Length >= 4 && want.SequenceEqual(p.Data.Take(4));
                            Send(s, authed ? ZkProtocol.CmdAckOk : ZkProtocol.CmdAckUnauth, session, p.Reply, null);
                            continue;
                        }
                        if (!authed) { Send(s, ZkProtocol.CmdAckUnauth, session, p.Reply, null); continue; }

                        switch (p.Command)
                        {
                            case ZkProtocol.CmdExit:
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, null);
                                return;
                            case ZkProtocol.CmdOptionsRead:
                                string key = Encoding.ASCII.GetString(p.Data).TrimEnd('\0');
                                string val = key == "~DeviceName" ? Model : key == "~SerialNumber" ? Serial : null;
                                if (val == null) Send(s, ZkProtocol.CmdAckError, session, p.Reply, null);
                                else Send(s, ZkProtocol.CmdAckOk, session, p.Reply, Encoding.ASCII.GetBytes(key + "=" + val + "\0"));
                                break;
                            case ZkProtocol.CmdGetVersion:
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, Encoding.ASCII.GetBytes("Ver 6.60 Sim 2026\0"));
                                break;
                            case ZkProtocol.CmdSizes:
                                var sizes = new byte[92];
                                lock (Users) { ZkProtocol.WriteI32(sizes, 16, Users.Count); ZkProtocol.WriteI32(sizes, 24, Users.Count); }
                                lock (Punches) ZkProtocol.WriteI32(sizes, 32, Punches.Count);
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, sizes);
                                break;
                            case ZkProtocol.CmdGetTime:
                                var t = new byte[4];
                                ZkProtocol.WriteI32(t, 0, (int)ZkProtocol.EncodeTime(DateTime.Now + ClockOffset));
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, t);
                                break;
                            case ZkProtocol.CmdSetTime:
                                Interlocked.Increment(ref ClockWrites);
                                ClockOffset = ZkProtocol.DecodeTime(ZkProtocol.ReadU32(p.Data, 0)) - DateTime.Now;
                                if (Math.Abs(ClockOffset.TotalSeconds) < 5) ClockOffset = TimeSpan.Zero;
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, null);
                                break;
                            case ZkProtocol.CmdBufferRequest:
                                ushort what = ZkProtocol.ReadU16(p.Data, 1);
                                buffer = what == ZkProtocol.CmdUserRead ? UserBlob() : what == ZkProtocol.CmdLogRead ? PunchBlob() : null;
                                if (buffer == null) { Send(s, ZkProtocol.CmdAckError, session, p.Reply, null); break; }
                                var info = new byte[9];
                                ZkProtocol.WriteI32(info, 1, buffer.Length);
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, info);
                                break;
                            case ZkProtocol.CmdBufferChunk:
                                int start = ZkProtocol.ReadI32(p.Data, 0), len = ZkProtocol.ReadI32(p.Data, 4);
                                if (buffer == null || start < 0 || start + len > buffer.Length) { Send(s, ZkProtocol.CmdAckError, session, p.Reply, null); break; }
                                SendData(s, session, p.Reply, buffer.Skip(start).Take(len).ToArray());
                                break;
                            case ZkProtocol.CmdFreeData:
                                buffer = null;
                                Send(s, ZkProtocol.CmdAckOk, session, p.Reply, null);
                                break;
                            default:
                                // Clear logs, delete user, write a setting, disable the device, restart…: refused.
                                Refused.Enqueue(p.Command);
                                Send(s, ZkProtocol.CmdAckError, session, p.Reply, null);
                                break;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // a client that went away
            }
            finally
            {
                if (holdsSlot) Interlocked.Decrement(ref _sessions);
            }
        }

        /// <summary>« Prepare N bytes », the data in two packets (like a real device splitting), then « OK ».</summary>
        private static void SendData(NetworkStream s, ushort session, ushort reply, byte[] data)
        {
            var prep = new byte[4];
            ZkProtocol.WriteI32(prep, 0, data.Length);
            Send(s, ZkProtocol.CmdPrepareData, session, reply, prep);
            int half = data.Length / 2;
            Send(s, ZkProtocol.CmdData, session, reply, data.Take(half).ToArray());
            Send(s, ZkProtocol.CmdData, session, reply, data.Skip(half).ToArray());
            Send(s, ZkProtocol.CmdAckOk, session, reply, null);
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

        private static void Send(NetworkStream s, ushort cmd, ushort session, ushort reply, byte[] data)
        {
            data = data ?? new byte[0];
            var buf = new byte[8 + data.Length];
            ZkProtocol.WriteU16(buf, 0, cmd);
            ZkProtocol.WriteU16(buf, 4, session);
            ZkProtocol.WriteU16(buf, 6, reply);
            Buffer.BlockCopy(data, 0, buf, 8, data.Length);
            ZkProtocol.WriteU16(buf, 2, ZkProtocol.Checksum(buf, buf.Length));
            byte[] wire = ZkProtocol.TcpWrap(buf);
            lock (s) s.Write(wire, 0, wire.Length);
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
            try { _listener.Stop(); } catch { }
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
                _clock = new ZkClock("127.0.0.1", port, commKey);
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
