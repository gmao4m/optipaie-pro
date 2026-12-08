using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — finds fingerprint clocks on the PC's own local networks, with no typing.
    ///
    /// No broadcast search is documented for attendance terminals, so: every local private network the
    /// PC is on (each limited to its /24 around the PC) + the PC's neighbour table + the addresses already
    /// linked, probed on port 4370 with short timeouts. A device that opens the line but stays silent is
    /// LISTED as busy — « found », never « nothing found » (the mistake the old OptiPresence made).
    /// Runs only when the customer presses the button: a customer who never uses the feature sends nothing.
    /// </summary>
    public static class ClockDiscovery
    {
        public sealed class Options
        {
            public int Port { get; set; } = 4370;
            public int ProbeTimeoutMs { get; set; } = 400;
            public int Parallel { get; set; } = 64;
            public bool TryUdp { get; set; } = true;
            /// <summary>Addresses to look at first (already linked devices). Also used by tests (127.0.0.1).</summary>
            public List<string> Known { get; } = new List<string>();
            /// <summary>Tests: search only <see cref="Known"/>, not the PC's networks.</summary>
            public bool OnlyKnown { get; set; }
            public Func<string, int> CommKeyFor { get; set; } = a => 0;
            /// <summary>1.58.0 — the variant remembered for an address (null: try them all).</summary>
            public Func<string, ClockVariants.Variant> RememberedFor { get; set; } = a => null;
            /// <summary>1.58.0 — every host looked at and every variant tried goes here (may be null).</summary>
            public DeviceReport Report { get; set; }
            /// <summary>1.58.0 — the most time the whole search may take.</summary>
            public int BudgetMs { get; set; } = 40000;
        }

        /// <summary>The search, start to end. Never throws; an empty list means nothing answered.</summary>
        public static List<ClockInfo> Search(Options options, CancellationToken token = default(CancellationToken))
        {
            options = options ?? new Options();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Func<bool> late = () => token.IsCancellationRequested || watch.ElapsedMilliseconds > options.BudgetMs;
            var candidates = new List<string>();
            candidates.AddRange(options.Known.Where(a => !string.IsNullOrWhiteSpace(a)));
            if (!options.OnlyKnown)
            {
                candidates.AddRange(Neighbours());
                foreach (string host in LocalHosts()) candidates.Add(host);
            }
            candidates = candidates.Distinct().ToList();

            // 1. Who opens port 4370? (a plain TCP knock: it takes no session on the device)
            var open = new ConcurrentBag<string>();
            using (var gate = new SemaphoreSlim(Math.Max(1, options.Parallel)))
            {
                var tasks = candidates.Select(async host =>
                {
                    await gate.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        if (await Knock(host, options.Port, options.ProbeTimeoutMs).ConfigureAwait(false)) open.Add(host);
                    }
                    finally { gate.Release(); }
                }).ToArray();
                try { Task.WaitAll(tasks, token); } catch (Exception) { }
            }

            if (options.Report != null)
            {
                options.Report.Steps.Add(new DeviceReportStep
                {
                    Variant = "knock tcp " + options.Port,
                    Result = candidates.Count + " addresses looked at, " + open.Count + " opened",
                    Ms = watch.ElapsedMilliseconds
                });
            }

            // 2. Ask each one who it is (every connection variant in turn, a few seconds at most), then let go.
            var found = new List<ClockInfo>();
            foreach (string host in open.Distinct().OrderBy(Order))
            {
                if (late())
                {
                    // Still listed: the port opened, so a device IS there.
                    found.Add(new ClockInfo { Address = host, Port = options.Port, Reach = ClockReach.Busy });
                    continue;
                }
                ClockVariants.Attempt a = ClockVariants.Reach(host, options.Port, options.CommKeyFor(host), options.RememberedFor(host),
                                                              identifyOnly: true, report: options.Report, token: token,
                                                              totalBudgetMs: Math.Max(3000, Math.Min(15000, options.BudgetMs - (int)watch.ElapsedMilliseconds)));
                ClockInfo info = a.Reading.Info;
                info.Address = host;
                info.Port = options.Port;
                if (info.Reach == ClockReach.Unreachable || info.Reach == ClockReach.TimedOut) info.Reach = ClockReach.Busy; // the port opened: it IS there
                if (a.Succeeded != null) info.Udp = a.Succeeded.Udp;
                found.Add(info);
            }

            // 3. Old devices speak only UDP: a short UDP hello (both framings) to the rest.
            if (options.TryUdp && !late())
            {
                var rest = candidates.Except(open).ToList();
                foreach (string host in UdpResponders(rest, options.Port, 1200))
                {
                    if (late()) break;
                    ClockVariants.Attempt a = ClockVariants.Reach(host, options.Port, options.CommKeyFor(host), options.RememberedFor(host),
                                                                  identifyOnly: true, report: options.Report, token: token, totalBudgetMs: 10000);
                    if (a.Reading.Info.Reach == ClockReach.Unreachable) continue;
                    a.Reading.Info.Address = host;
                    if (a.Succeeded != null) a.Reading.Info.Udp = a.Succeeded.Udp;
                    found.Add(a.Reading.Info);
                }
            }
            if (options.Report != null) options.Report.DevicesFound = found.Count;
            return found;
        }

        private static async Task<bool> Knock(string host, int port, int timeoutMs)
        {
            using (var c = new TcpClient())
            {
                try
                {
                    Task connect = c.ConnectAsync(host, port);
                    Task first = await Task.WhenAny(connect, Task.Delay(timeoutMs)).ConfigureAwait(false);
                    return first == connect && !connect.IsFaulted && c.Connected;
                }
                catch (Exception) { return false; }
            }
        }

        /// <summary>Sends one UDP hello to each host; whoever answers like a clock gets an immediate goodbye.</summary>
        private static IEnumerable<string> UdpResponders(IList<string> hosts, int port, int waitMs)
        {
            var answered = new HashSet<string>();
            if (hosts.Count == 0) return answered;
            try
            {
                using (var udp = new UdpClient(0))
                {
                    byte[] hello = ZkProtocol.Build(ZkProtocol.CmdConnect, 0, ZkProtocol.ReplyMax - 1, null, ZkFraming.ChecksumBeforeCount, out ushort _);
                    byte[] helloB = ZkProtocol.Build(ZkProtocol.CmdConnect, 0, ZkProtocol.ReplyMax - 1, null, ZkFraming.ChecksumAfterCount, out ushort _);
                    foreach (string h in hosts)
                    {
                        try { udp.Send(hello, hello.Length, new IPEndPoint(IPAddress.Parse(h), port)); } catch (Exception) { }
                        try { udp.Send(helloB, helloB.Length, new IPEndPoint(IPAddress.Parse(h), port)); } catch (Exception) { }
                    }
                    DateTime until = DateTime.UtcNow.AddMilliseconds(waitMs);
                    while (DateTime.UtcNow < until)
                    {
                        int left = (int)(until - DateTime.UtcNow).TotalMilliseconds;
                        if (left <= 0) break;
                        udp.Client.ReceiveTimeout = left;
                        IPEndPoint from = null;
                        byte[] d;
                        try { d = udp.Receive(ref from); } catch (Exception) { break; }
                        ZkProtocol.Packet p = ZkProtocol.Parse(d);
                        if (p == null || (p.Command != ZkProtocol.CmdAckOk && p.Command != ZkProtocol.CmdAckUnauth)) continue;
                        answered.Add(from.Address.ToString());
                        byte[] bye = ZkProtocol.Build(ZkProtocol.CmdExit, p.Session, p.Reply, null, out ushort _);
                        try { udp.Send(bye, bye.Length, from); } catch (Exception) { }
                    }
                }
            }
            catch (Exception) { }
            return answered;
        }

        private static int Order(string ip)
        {
            IPAddress a;
            return IPAddress.TryParse(ip, out a) ? a.GetAddressBytes().Last() : 999;
        }

        /// <summary>Every host of each local private IPv4 network (at most the /24 around the PC).</summary>
        public static IEnumerable<string> LocalHosts()
        {
            var hosts = new List<string>();
            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); } catch (Exception) { return hosts; }
            foreach (NetworkInterface nic in nics)
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                IPInterfaceProperties props;
                try { props = nic.GetIPProperties(); } catch (Exception) { continue; }
                foreach (UnicastIPAddressInformation u in props.UnicastAddresses)
                {
                    if (u.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] b = u.Address.GetAddressBytes();
                    if (!IsPrivate(b)) continue;
                    for (int last = 1; last <= 254; last++)
                    {
                        if (last == b[3]) continue;
                        hosts.Add(b[0] + "." + b[1] + "." + b[2] + "." + last);
                    }
                }
            }
            return hosts.Distinct();
        }

        public static bool IsPrivate(byte[] b) =>
            b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);

        // ------------------------------------------------------------------ the PC's neighbour table

        [StructLayout(LayoutKind.Sequential)]
        private struct MibIpNetRow
        {
            public int Index;
            public int PhysAddrLen;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public byte[] PhysAddr;
            public uint Addr;
            public int Type;
        }

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetIpNetTable(IntPtr table, ref int size, bool order);

        /// <summary>Private addresses the PC has recently talked to (finds a device on a wider network than /24).</summary>
        public static IEnumerable<string> Neighbours()
        {
            var list = new List<string>();
            try
            {
                int size = 0;
                GetIpNetTable(IntPtr.Zero, ref size, false);
                if (size <= 0) return list;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    if (GetIpNetTable(buf, ref size, false) != 0) return list;
                    int count = Marshal.ReadInt32(buf);
                    int rowSize = Marshal.SizeOf(typeof(MibIpNetRow));
                    for (int i = 0; i < count; i++)
                    {
                        var row = (MibIpNetRow)Marshal.PtrToStructure(new IntPtr(buf.ToInt64() + 4 + i * rowSize), typeof(MibIpNetRow));
                        byte[] b = BitConverter.GetBytes(row.Addr);
                        if (row.Type == 2 || !IsPrivate(b) || b[3] == 255 || b[3] == 0) continue; // 2 = invalid
                        list.Add(new IPAddress(b).ToString());
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            catch (Exception) { }
            return list;
        }
    }
}
