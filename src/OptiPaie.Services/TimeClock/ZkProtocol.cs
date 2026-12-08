using System;
using System.Collections.Generic;
using System.Text;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — the ZKTeco « standalone » protocol (port 4370), written from the public protocol facts
    /// (packet layout, command numbers). No vendor library and no third-party code: nothing to license.
    ///
    /// Packet = 8-byte header (command, checksum, session, reply number; little-endian) + data.
    /// Over TCP each packet is preceded by 50 50 82 7D + a 4-byte little-endian length.
    /// The checksum covers the header carrying the PREVIOUS reply number while the packet carries the
    /// next one — the convention a real customer terminal answered to (the other one it ignored).
    /// </summary>
    /// <summary>1.58.0 — the two ways a packet's checksum is made (see <see cref="ZkProtocol.Build(ushort, ushort, ushort, byte[], ZkFraming, out ushort)"/>).</summary>
    public enum ZkFraming
    {
        ChecksumBeforeCount = 0,
        ChecksumAfterCount = 1
    }

    public static class ZkProtocol
    {
        public const ushort CmdConnect = 1000;
        public const ushort CmdExit = 1001;
        public const ushort CmdAckOk = 2000;
        public const ushort CmdAckError = 2001;
        public const ushort CmdAckData = 2002;
        public const ushort CmdAckUnauth = 2005;
        public const ushort CmdPrepareData = 1500;
        public const ushort CmdData = 1501;
        public const ushort CmdFreeData = 1502;
        public const ushort CmdBufferRequest = 1503;
        public const ushort CmdBufferChunk = 1504;
        public const ushort CmdUserRead = 9;
        public const ushort CmdOptionsRead = 11;
        public const ushort CmdLogRead = 13;
        public const ushort CmdSizes = 50;
        public const ushort CmdGetTime = 201;
        public const ushort CmdSetTime = 202;
        public const ushort CmdGetVersion = 1100;
        public const ushort CmdAuth = 1102;

        /// <summary>User-data function code inside a buffered read.</summary>
        public const int FctUser = 5;

        public const ushort ReplyMax = 65535;

        /// <summary>
        /// LAW 1, in code: the ONLY commands this program may ever send. Everything else (clear logs,
        /// delete users, write settings, disable the device, restart…) is refused before it reaches the
        /// wire. <see cref="CmdSetTime"/> is in the list but additionally needs the customer's button.
        /// </summary>
        public static readonly IReadOnlyCollection<ushort> Allowed = new HashSet<ushort>
        {
            CmdConnect, CmdExit, CmdAuth, CmdOptionsRead, CmdSizes, CmdBufferRequest, CmdBufferChunk,
            CmdFreeData, CmdGetTime, CmdGetVersion, CmdUserRead, CmdLogRead, CmdSetTime
        };

        public static readonly byte[] TcpMagic = { 0x50, 0x50, 0x82, 0x7D };

        /// <summary>The 16-bit checksum of a header+data buffer.</summary>
        public static ushort Checksum(byte[] buf, int length)
        {
            int sum = 0, i = 0;
            while (length - i > 1)
            {
                sum += buf[i] | (buf[i + 1] << 8);
                if (sum > ReplyMax) sum -= ReplyMax;
                i += 2;
            }
            if (i < length) sum += buf[length - 1];
            while (sum > ReplyMax) sum -= ReplyMax;
            sum = ~sum;
            while (sum < 0) sum += ReplyMax;
            return (ushort)sum;
        }

        /// <summary>The reply number that follows <paramref name="reply"/>.</summary>
        public static ushort NextReply(ushort reply)
        {
            int next = reply + 1;
            if (next >= ReplyMax) next -= ReplyMax;
            return (ushort)next;
        }

        /// <summary>Builds one packet (without the TCP prefix). Returns the reply number it carries.</summary>
        public static byte[] Build(ushort command, ushort session, ushort previousReply, byte[] data, out ushort sentReply)
            => Build(command, session, previousReply, data, ZkFraming.ChecksumBeforeCount, out sentReply);

        /// <summary>
        /// 1.58.0 — builds one packet in either of the two framings seen in the field:
        /// <see cref="ZkFraming.ChecksumBeforeCount"/> (the checksum covers the header carrying the previous
        /// reply number — the one a real customer terminal answered to) or <see cref="ZkFraming.ChecksumAfterCount"/>
        /// (the checksum covers the header carrying the number the packet itself carries).
        /// </summary>
        public static byte[] Build(ushort command, ushort session, ushort previousReply, byte[] data, ZkFraming framing, out ushort sentReply)
        {
            data = data ?? new byte[0];
            var buf = new byte[8 + data.Length];
            sentReply = NextReply(previousReply);
            WriteU16(buf, 0, command);
            WriteU16(buf, 2, 0);
            WriteU16(buf, 4, session);
            WriteU16(buf, 6, framing == ZkFraming.ChecksumAfterCount ? sentReply : previousReply);
            Buffer.BlockCopy(data, 0, buf, 8, data.Length);
            ushort checksum = Checksum(buf, buf.Length);
            WriteU16(buf, 2, checksum);
            WriteU16(buf, 6, sentReply);
            return buf;
        }

        /// <summary>A device's answer, split into its parts.</summary>
        public sealed class Packet
        {
            public ushort Command;
            public ushort Checksum;
            public ushort Session;
            public ushort Reply;
            public byte[] Data;
        }

        public static Packet Parse(byte[] payload)
        {
            if (payload == null || payload.Length < 8) return null;
            var p = new Packet
            {
                Command = ReadU16(payload, 0),
                Checksum = ReadU16(payload, 2),
                Session = ReadU16(payload, 4),
                Reply = ReadU16(payload, 6),
                Data = new byte[payload.Length - 8]
            };
            Buffer.BlockCopy(payload, 8, p.Data, 0, p.Data.Length);
            return p;
        }

        /// <summary>True when the packet's checksum was made the way <see cref="Build"/> makes it.</summary>
        public static bool ChecksumValid(byte[] payload) => ChecksumValid(payload, ZkFraming.ChecksumBeforeCount);

        /// <summary>True when the packet's checksum was made in <paramref name="framing"/>.</summary>
        public static bool ChecksumValid(byte[] payload, ZkFraming framing)
        {
            if (payload == null || payload.Length < 8) return false;
            var copy = (byte[])payload.Clone();
            ushort sent = ReadU16(copy, 6);
            ushort claimed = ReadU16(copy, 2);
            ushort previous = sent == 0 ? (ushort)(ReplyMax - 1) : (ushort)(sent - 1);
            WriteU16(copy, 2, 0);
            WriteU16(copy, 6, framing == ZkFraming.ChecksumAfterCount ? sent : previous);
            return Checksum(copy, copy.Length) == claimed;
        }

        /// <summary>A short, readable name of a command (for the technical report only).</summary>
        public static string CommandName(ushort c)
        {
            switch (c)
            {
                case CmdConnect: return "CONNECT";
                case CmdExit: return "EXIT";
                case CmdAckOk: return "ACK_OK";
                case CmdAckError: return "ACK_ERROR";
                case CmdAckData: return "ACK_DATA";
                case CmdAckUnauth: return "ACK_UNAUTH";
                case CmdPrepareData: return "PREPARE_DATA";
                case CmdData: return "DATA";
                case CmdFreeData: return "FREE_DATA";
                case CmdBufferRequest: return "BUFFER_REQUEST";
                case CmdBufferChunk: return "BUFFER_CHUNK";
                case CmdUserRead: return "USER_READ";
                case CmdOptionsRead: return "OPTIONS_READ";
                case CmdLogRead: return "LOG_READ";
                case CmdSizes: return "SIZES";
                case CmdGetTime: return "GET_TIME";
                case CmdSetTime: return "SET_TIME";
                case CmdGetVersion: return "GET_VERSION";
                case CmdAuth: return "AUTH";
                default: return "CMD_" + c;
            }
        }

        public static byte[] TcpWrap(byte[] payload)
        {
            var b = new byte[8 + payload.Length];
            Buffer.BlockCopy(TcpMagic, 0, b, 0, 4);
            WriteI32(b, 4, payload.Length);
            Buffer.BlockCopy(payload, 0, b, 8, payload.Length);
            return b;
        }

        // ------------------------------------------------------------------ the device's date format

        /// <summary>The device stores a date as seconds counted in 31-day months of 12-month years since 2000.</summary>
        public static DateTime DecodeTime(uint t)
        {
            int second = (int)(t % 60); t /= 60;
            int minute = (int)(t % 60); t /= 60;
            int hour = (int)(t % 24); t /= 24;
            int day = (int)(t % 31) + 1; t /= 31;
            int month = (int)(t % 12) + 1; t /= 12;
            int year = (int)t + 2000;
            // A broken record can carry an impossible day (31 February): clamp, never throw.
            int dim = DateTime.DaysInMonth(Math.Min(Math.Max(year, 2000), 9998), month);
            if (day > dim) day = dim;
            return new DateTime(Math.Min(year, 9998), month, day, hour, minute, second);
        }

        public static uint EncodeTime(DateTime d)
        {
            return (uint)(((d.Year % 100) * 12 * 31 + (d.Month - 1) * 31 + d.Day - 1) * (24 * 60 * 60)
                          + (d.Hour * 60 + d.Minute) * 60 + d.Second);
        }

        /// <summary>The scrambled form of the device's communication code (sent with <see cref="CmdAuth"/>).</summary>
        public static byte[] CommKey(int key, ushort session, byte ticks = 50)
        {
            uint k = 0;
            for (int i = 0; i < 32; i++)
            {
                k = (key & (1 << i)) != 0 ? (k << 1) | 1u : k << 1;
            }
            k += session;
            byte[] b = BitConverter.GetBytes(k);
            b[0] ^= (byte)'Z'; b[1] ^= (byte)'K'; b[2] ^= (byte)'S'; b[3] ^= (byte)'O';
            // swap the two 16-bit halves
            byte[] s = { b[2], b[3], b[0], b[1] };
            return new[] { (byte)(s[0] ^ ticks), (byte)(s[1] ^ ticks), ticks, (byte)(s[3] ^ ticks) };
        }

        // ------------------------------------------------------------------ little-endian helpers

        public static ushort ReadU16(byte[] b, int o) => (ushort)(b[o] | (b[o + 1] << 8));
        public static uint ReadU32(byte[] b, int o) => (uint)(b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24));
        public static int ReadI32(byte[] b, int o) => (int)ReadU32(b, o);
        public static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        public static void WriteI32(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }

        /// <summary>A zero-terminated text field (device names are Latin; UTF-8 when valid, else Latin-1).</summary>
        public static string Text(byte[] b, int o, int len)
        {
            if (o >= b.Length) return string.Empty;
            len = Math.Min(len, b.Length - o);
            int end = o;
            while (end < o + len && b[end] != 0) end++;
            int n = end - o;
            if (n == 0) return string.Empty;
            try
            {
                return new UTF8Encoding(false, true).GetString(b, o, n).Trim();
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(28591).GetString(b, o, n).Trim();
            }
        }
    }
}
