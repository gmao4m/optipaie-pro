using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — one SHORT conversation with a ZKTeco device: connect, read, let go (law 2).
    /// It can only read (law 1): every command goes through <see cref="Send"/>, which refuses anything
    /// outside <see cref="ZkProtocol.Allowed"/>, and the clock is written only when the caller says the
    /// customer pressed the button. Nothing here ever throws to the caller: every failure becomes a
    /// <see cref="ClockReach"/> and a plain sentence (law 3).
    /// </summary>
    public sealed class ZkClock : IDisposable
    {
        private readonly string _address;
        private readonly int _port;
        private readonly bool _udp;
        private readonly int _commKey;
        private readonly int _timeoutMs;

        private TcpClient _tcp;
        private NetworkStream _stream;
        private UdpClient _udpClient;
        private IPEndPoint _udpPeer;

        private ushort _session;
        private ushort _reply = ZkProtocol.ReplyMax - 1;
        private bool _clockWriteAllowed;

        /// <summary>Every command this object put on the wire, in order (tests read it).</summary>
        public List<ushort> Sent { get; } = new List<ushort>();

        public ZkClock(string address, int port = 4370, int commKey = 0, bool udp = false, int timeoutMs = 3000)
        {
            _address = address;
            _port = port <= 0 ? 4370 : port;
            _commKey = commKey;
            _udp = udp;
            _timeoutMs = Math.Max(300, timeoutMs);
        }

        public bool Connected { get; private set; }

        // ------------------------------------------------------------------ the public, safe operations

        /// <summary>Connects (and authenticates when the device asks for its code). Never throws.</summary>
        public ClockReach Connect(out string problem)
        {
            problem = null;
            try
            {
                if (_udp)
                {
                    _udpClient = new UdpClient();
                    _udpClient.Client.ReceiveTimeout = _timeoutMs;
                    _udpPeer = new IPEndPoint(IPAddress.Parse(_address), _port);
                }
                else
                {
                    _tcp = new TcpClient();
                    IAsyncResult ar = _tcp.BeginConnect(_address, _port, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(Math.Min(_timeoutMs, 2500)) || !_tcp.Connected)
                    {
                        Close();
                        problem = Plain.Unreachable;
                        return ClockReach.Unreachable;
                    }
                    _tcp.EndConnect(ar);
                    _tcp.NoDelay = true;
                    _stream = _tcp.GetStream();
                    _stream.ReadTimeout = _timeoutMs;
                    _stream.WriteTimeout = _timeoutMs;
                }
            }
            catch (Exception)
            {
                Close();
                problem = Plain.Unreachable;
                return ClockReach.Unreachable;
            }

            ZkProtocol.Packet answer;
            try
            {
                answer = Exchange(ZkProtocol.CmdConnect, null);
            }
            catch (TimeoutException)
            {
                // The line opened but nobody answers: another program holds the device (the real
                // H-ATTENDENCE case). Calm, and the device is still « found ».
                Close();
                problem = _udp ? Plain.Unreachable : Plain.Busy;
                return _udp ? ClockReach.Unreachable : ClockReach.Busy;
            }
            catch (Exception)
            {
                Close();
                problem = Plain.Busy;
                return ClockReach.Busy;
            }

            if (answer == null)
            {
                Close();
                problem = Plain.Strange;
                return ClockReach.Strange;
            }

            _session = answer.Session;
            if (answer.Command == ZkProtocol.CmdAckUnauth)
            {
                try
                {
                    answer = Exchange(ZkProtocol.CmdAuth, ZkProtocol.CommKey(_commKey, _session));
                }
                catch (Exception)
                {
                    Close();
                    problem = Plain.NeedsCode;
                    return ClockReach.NeedsCode;
                }
                if (answer == null || answer.Command != ZkProtocol.CmdAckOk)
                {
                    Close();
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
            }
            info.DeviceTime = ReadClock();
            info.PcTime = DateTime.Now;
            return info;
        }

        /// <summary>The device's clock, or null.</summary>
        public DateTime? ReadClock()
        {
            try
            {
                ZkProtocol.Packet p = Exchange(ZkProtocol.CmdGetTime, null);
                if (p != null && p.Command == ZkProtocol.CmdAckOk && p.Data.Length >= 4)
                    return ZkProtocol.DecodeTime(ZkProtocol.ReadU32(p.Data, 0));
            }
            catch (Exception) { }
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
                ZkProtocol.Packet p = Exchange(ZkProtocol.CmdSetTime, data);
                return p != null && p.Command == ZkProtocol.CmdAckOk;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                _clockWriteAllowed = false;
            }
        }

        /// <summary>The people enrolled on the device. Empty list when the device cannot say.</summary>
        public List<ClockUser> ReadUsers(int? userCount)
        {
            var users = new List<ClockUser>();
            byte[] raw = ReadBuffer(ZkProtocol.CmdUserRead, ZkProtocol.FctUser);
            if (raw == null || raw.Length < 4) return users;
            int total = ZkProtocol.ReadI32(raw, 0);
            int available = raw.Length - 4;
            if (total <= 0 || total > available) total = available;
            int size = RecordSize(total, userCount, new[] { 72, 28 });
            if (size == 0) return users;
            for (int o = 4; o + size <= 4 + total; o += size)
            {
                ClockUser u = size == 72 ? User72(raw, o) : User28(raw, o);
                if (u != null && !string.IsNullOrWhiteSpace(u.Number)) users.Add(u);
            }
            return users;
        }

        /// <summary>Every punch the device still holds. Empty list when the device cannot say.</summary>
        public List<ClockPunch> ReadPunches(int? punchCount, IReadOnlyList<ClockUser> users)
        {
            var punches = new List<ClockPunch>();
            byte[] raw = ReadBuffer(ZkProtocol.CmdLogRead, 0);
            if (raw == null || raw.Length < 4) return punches;
            int total = ZkProtocol.ReadI32(raw, 0);
            int available = raw.Length - 4;
            if (total <= 0 || total > available) total = available;
            int size = RecordSize(total, punchCount, new[] { 40, 16, 8 });
            if (size == 0) return punches;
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
                if (p.Time.Year >= 2000) punches.Add(p);
            }
            return punches;
        }

        /// <summary>Says goodbye and closes. Safe to call twice.</summary>
        public void Disconnect()
        {
            if (Connected)
            {
                try { Exchange(ZkProtocol.CmdExit, null, Math.Min(_timeoutMs, 800)); } catch (Exception) { }
            }
            Close();
        }

        public void Dispose() => Disconnect();

        // ------------------------------------------------------------------ one complete short read

        /// <summary>
        /// The whole visit in one call: connect, identify, read users and punches, release. A failure at
        /// any point returns what was read so far and a plain sentence — never an exception.
        /// </summary>
        public static ClockReading ReadAll(string address, int port, int commKey, bool udp, bool withUsers = true, bool withPunches = true, int timeoutMs = 3000)
        {
            var reading = new ClockReading();
            using (var c = new ZkClock(address, port, commKey, udp, timeoutMs))
            {
                ClockReach reach = c.Connect(out string problem);
                reading.Info.Address = address;
                reading.Info.Port = port;
                reading.Info.Udp = udp;
                reading.Info.Reach = reach;
                if (reach != ClockReach.Ok)
                {
                    reading.Problem = problem;
                    return reading;
                }
                try
                {
                    reading.Info = c.ReadInfo();
                    if (withUsers) reading.Users.AddRange(c.ReadUsers(reading.Info.UserCount));
                    if (withPunches) reading.Punches.AddRange(c.ReadPunches(reading.Info.PunchCount, reading.Users));
                }
                catch (Exception)
                {
                    reading.Problem = Plain.Interrupted;
                }
                reading.SourceKey = string.IsNullOrWhiteSpace(reading.Info.SerialNumber)
                    ? "ip:" + address
                    : "sn:" + reading.Info.SerialNumber.Trim();
            }
            return reading;
        }

        // ------------------------------------------------------------------ plumbing

        private string Option(string name)
        {
            try
            {
                ZkProtocol.Packet p = Exchange(ZkProtocol.CmdOptionsRead, Encoding.ASCII.GetBytes(name + "\0"));
                if (p == null || p.Command != ZkProtocol.CmdAckOk) return null;
                string s = ZkProtocol.Text(p.Data, 0, p.Data.Length);
                int eq = s.IndexOf('=');
                return eq >= 0 ? s.Substring(eq + 1).Trim() : null;
            }
            catch (Exception) { return null; }
        }

        private string Version()
        {
            try
            {
                ZkProtocol.Packet p = Exchange(ZkProtocol.CmdGetVersion, null);
                return p != null && p.Command == ZkProtocol.CmdAckOk ? ZkProtocol.Text(p.Data, 0, p.Data.Length) : null;
            }
            catch (Exception) { return null; }
        }

        private int[] Sizes()
        {
            try
            {
                ZkProtocol.Packet p = Exchange(ZkProtocol.CmdSizes, null);
                if (p == null || p.Command != ZkProtocol.CmdAckOk || p.Data.Length < 80) return null;
                var f = new int[20];
                for (int i = 0; i < 20; i++) f[i] = ZkProtocol.ReadI32(p.Data, i * 4);
                return f;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Reads a whole table (users or punches) in chunks, then frees the device's buffer.</summary>
        private byte[] ReadBuffer(ushort command, int fct)
        {
            try { return ReadBufferCore(command, fct); }
            catch (Exception) { return null; }
        }

        private byte[] ReadBufferCore(ushort command, int fct)
        {
            var request = new byte[11];
            request[0] = 1;
            ZkProtocol.WriteU16(request, 1, command);
            ZkProtocol.WriteI32(request, 3, fct);
            ZkProtocol.WriteI32(request, 7, 0);
            ZkProtocol.Packet p = Exchange(ZkProtocol.CmdBufferRequest, request);
            if (p == null) return null;

            if (p.Command == ZkProtocol.CmdData) return p.Data;
            if (p.Command == ZkProtocol.CmdPrepareData) return CollectData(p);
            if (p.Command != ZkProtocol.CmdAckOk)
            {
                // Older firmware: no buffered read. Ask with the plain command.
                byte[] plain = fct > 0 ? BitConverter.GetBytes(fct).Take(1).ToArray() : null;
                ZkProtocol.Packet q = Exchange(command, plain);
                if (q == null) return null;
                if (q.Command == ZkProtocol.CmdData) return q.Data;
                if (q.Command == ZkProtocol.CmdPrepareData) return CollectData(q);
                return null;
            }

            if (p.Data.Length < 5) return null;
            int size = ZkProtocol.ReadI32(p.Data, 1);
            if (size <= 0) { FreeData(); return new byte[4]; }
            if (size > 64 * 1024 * 1024) return null;
            int max = _udp ? 16 * 1024 : 0xFFC0;
            var all = new MemoryStream(size);
            for (int start = 0; start < size; start += max)
            {
                int len = Math.Min(max, size - start);
                var chunkRequest = new byte[8];
                ZkProtocol.WriteI32(chunkRequest, 0, start);
                ZkProtocol.WriteI32(chunkRequest, 4, len);
                ZkProtocol.Packet c = Exchange(ZkProtocol.CmdBufferChunk, chunkRequest);
                if (c == null) return null;
                byte[] chunk = c.Command == ZkProtocol.CmdData ? c.Data
                             : c.Command == ZkProtocol.CmdPrepareData ? CollectData(c) : null;
                if (chunk == null) return null;
                all.Write(chunk, 0, chunk.Length);
            }
            FreeData();
            return all.ToArray();
        }

        /// <summary>After « prepare data (N bytes) », the device sends data packets, then « OK ».</summary>
        private byte[] CollectData(ZkProtocol.Packet prepare)
        {
            int expected = prepare.Data.Length >= 4 ? ZkProtocol.ReadI32(prepare.Data, 0) : 0;
            var ms = new MemoryStream(Math.Max(0, expected));
            while (true)
            {
                ZkProtocol.Packet p = Receive(_timeoutMs);
                if (p == null) return null;
                if (p.Command == ZkProtocol.CmdData) { ms.Write(p.Data, 0, p.Data.Length); continue; }
                if (p.Command == ZkProtocol.CmdAckOk) break;
                return null;
            }
            return ms.ToArray();
        }

        private void FreeData()
        {
            try { Exchange(ZkProtocol.CmdFreeData, null); } catch (Exception) { }
        }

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

        private ZkProtocol.Packet Exchange(ushort command, byte[] data, int timeoutMs = 0)
        {
            Send(command, data);
            ZkProtocol.Packet p = Receive(timeoutMs > 0 ? timeoutMs : _timeoutMs);
            if (p == null) throw new TimeoutException();
            _reply = p.Reply;
            return p;
        }

        /// <summary>The single door to the wire. Law 1 is enforced here.</summary>
        private void Send(ushort command, byte[] data)
        {
            if (!ZkProtocol.Allowed.Contains(command))
                throw new InvalidOperationException("Refused: this program only reads from the device.");
            if (command == ZkProtocol.CmdSetTime && !_clockWriteAllowed)
                throw new InvalidOperationException("Refused: the clock is set only when the customer presses the button.");

            byte[] packet = ZkProtocol.Build(command, _session, _reply, data, out ushort sent);
            _reply = sent;
            Sent.Add(command);
            if (_udp)
            {
                _udpClient.Send(packet, packet.Length, _udpPeer);
            }
            else
            {
                byte[] wire = ZkProtocol.TcpWrap(packet);
                _stream.Write(wire, 0, wire.Length);
            }
        }

        private ZkProtocol.Packet Receive(int timeoutMs)
        {
            try
            {
                if (_udp)
                {
                    _udpClient.Client.ReceiveTimeout = timeoutMs;
                    IPEndPoint from = null;
                    byte[] d = _udpClient.Receive(ref from);
                    return ZkProtocol.Parse(d);
                }
                _stream.ReadTimeout = timeoutMs;
                byte[] head = ReadExact(8);
                if (head == null) return null;
                if (head[0] != 0x50 || head[1] != 0x50 || head[2] != 0x82 || head[3] != 0x7D) return null;
                int len = ZkProtocol.ReadI32(head, 4);
                if (len < 8 || len > 16 * 1024 * 1024) return null;
                byte[] body = ReadExact(len);
                return body == null ? null : ZkProtocol.Parse(body);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private byte[] ReadExact(int n)
        {
            var buf = new byte[n];
            int got = 0;
            while (got < n)
            {
                int r = _stream.Read(buf, got, n - got);
                if (r <= 0) return null;
                got += r;
            }
            return buf;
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
            public const string Unreachable = "L'appareil ne répond pas sur le réseau. / الجهاز لا يرد على الشبكة.";
            public const string Busy = "Un autre programme utilise l'appareil en ce moment. Réessayez dans un instant, ou importez depuis une clé USB. / برنامج آخر يستعمل الجهاز الآن. أعد المحاولة بعد قليل، أو استورد من مفتاح USB.";
            public const string NeedsCode = "L'appareil est protégé par un code de communication. Saisissez-le (il se trouve dans le menu Communication de l'appareil). / الجهاز محمي برمز اتصال. أدخله (تجده في قائمة الاتصال في الجهاز).";
            public const string Strange = "L'appareil a répondu d'une façon inattendue. Rien n'a été modifié ; importez depuis une clé USB. / رد الجهاز بطريقة غير متوقعة. لم يتغير شيء؛ استورد من مفتاح USB.";
            public const string Interrupted = "La lecture a été interrompue. Rien n'a été modifié ; réessayez. / انقطعت القراءة. لم يتغير شيء؛ أعد المحاولة.";
        }
    }
}
