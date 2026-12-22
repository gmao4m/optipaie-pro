using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Data.Online;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>One sealed save on its way: « Id » is given by the PC that made it, « Seq » by the server (its order).</summary>
    public sealed class RelayEntry
    {
        public string Id { get; set; }
        public string To { get; set; }
        public string From { get; set; }
        public int Schema { get; set; }
        public string Body { get; set; }
        public long Seq { get; set; }
    }

    public sealed class RelayRound
    {
        /// <summary>Id → order number, for each entry the server has (an entry not listed did not arrive).</summary>
        public Dictionary<string, long> Done { get; } = new Dictionary<string, long>(StringComparer.Ordinal);
        public List<RelayEntry> Entries { get; } = new List<RelayEntry>();
        public DateTime ServerNow { get; set; }
    }

    /// <summary>
    /// 1.68.0: the server between the PCs. It keeps every save until the PC it is for has it, and gives each its order
    /// number. It never reads them: they are sealed on the customer's PCs.
    /// </summary>
    public interface ISyncRelay
    {
        /// <summary>Sends <paramref name="entries"/> (may be empty) and takes what is after <paramref name="after"/>.
        /// <paramref name="ack"/>: this PC has everything up to there, the server may forget it.</summary>
        Task<RelayRound> Sync(IReadOnlyList<RelayEntry> entries, long after, long ack, int limit, CancellationToken ct);

        /// <summary>The month that may be calculated offline: act = show | take | give | release.</summary>
        Task<JObject> Lease(JObject body, CancellationToken ct);
    }

    /// <summary>The real server (the « online » function).</summary>
    public sealed class ServerRelay : ISyncRelay
    {
        private readonly IOnlineServer _server;
        private readonly bool _office;
        private readonly Func<JObject> _who; // the fields that say who calls (token + device, or the office's licence)

        public ServerRelay(IOnlineServer server, bool office, Func<JObject> who)
        {
            _server = server; _office = office; _who = who;
        }

        public async Task<RelayRound> Sync(IReadOnlyList<RelayEntry> entries, long after, long ack, int limit, CancellationToken ct)
        {
            JObject body = _who();
            body["after"] = after;
            body["ack"] = ack;
            body["limit"] = limit;
            body["entries"] = new JArray(entries.Select(e => new JObject { ["id"] = e.Id, ["to"] = e.To, ["schema"] = e.Schema, ["body"] = e.Body }));
            JObject r = await _server.Call(_office ? "host.sync" : "member.sync", body, ct).ConfigureAwait(false);
            var round = new RelayRound { ServerNow = r["now"] != null ? (DateTime)r["now"] : DateTime.UtcNow };
            foreach (JObject d in (r["done"] as JArray ?? new JArray()).OfType<JObject>())
                if (d["seq"] != null) round.Done[(string)d["id"] + "|" + (string)d["to"]] = (long)d["seq"];
            foreach (JObject e in (r["entries"] as JArray ?? new JArray()).OfType<JObject>())
                round.Entries.Add(new RelayEntry { Seq = (long)e["seq"], Id = (string)e["id"], From = (string)e["from"], Schema = (int?)e["schema"] ?? 0, Body = (string)e["body"] });
            return round;
        }

        public Task<JObject> Lease(JObject body, CancellationToken ct)
        {
            JObject b = _who();
            foreach (JProperty p in body.Properties()) b[p.Name] = p.Value;
            return _server.Call(_office ? "host.lease" : "member.lease", b, ct);
        }
    }

    /// <summary>
    /// The same rules as the server, in memory (tests and measures): order numbers given in arrival order, the same id
    /// kept once, an entry forgotten only when its PC says it has it.
    /// </summary>
    public sealed class MemoryRelay
    {
        private readonly object _lock = new object();
        private readonly List<RelayEntry> _rows = new List<RelayEntry>();
        private readonly Dictionary<string, JObject> _leases = new Dictionary<string, JObject>();
        private long _seq;

        public bool Down { get; set; }
        /// <summary>Set to cut the line after this many entries of the next push have been stored (the reply is lost).</summary>
        public int? CutAfter { get; set; }
        /// <summary>Set to cut the line once the server holds this many entries in all (the reply is lost).</summary>
        public int? CutWhenStored { get; set; }
        public DateTime Now { get; set; } = DateTime.UtcNow;
        public int Calls { get; private set; }
        public int Stored { get { lock (_lock) return _rows.Count; } }

        public ISyncRelay For(string who) => new Side(this, who);

        private sealed class Side : ISyncRelay
        {
            private readonly MemoryRelay _r;
            private readonly string _who;
            public Side(MemoryRelay r, string who) { _r = r; _who = who; }

            public Task<RelayRound> Sync(IReadOnlyList<RelayEntry> entries, long after, long ack, int limit, CancellationToken ct)
            {
                lock (_r._lock)
                {
                    _r.Calls++;
                    if (_r.Down) throw new System.Net.Http.HttpRequestException("line down");
                    var round = new RelayRound { ServerNow = _r.Now };
                    int n = 0;
                    foreach (RelayEntry e in entries)
                    {
                        string to = _who == "office" ? e.To : "office";
                        RelayEntry found = _r._rows.FirstOrDefault(x => x.To == to && x.Id == e.Id);
                        if (found == null)
                        {
                            found = new RelayEntry { Id = e.Id, To = to, From = _who, Schema = e.Schema, Body = e.Body, Seq = ++_r._seq };
                            _r._rows.Add(found);
                        }
                        round.Done[e.Id + "|" + to] = found.Seq;
                        if (_r.CutWhenStored.HasValue && _r._rows.Count >= _r.CutWhenStored.Value)
                        {
                            _r.CutWhenStored = null;
                            throw new System.Net.Http.HttpRequestException("line cut");
                        }
                        if (_r.CutAfter.HasValue && ++n >= _r.CutAfter.Value)
                        {
                            _r.CutAfter = null;
                            throw new System.Net.Http.HttpRequestException("line cut");
                        }
                    }
                    if (ack > 0) _r._rows.RemoveAll(x => x.To == _who && x.Seq <= ack);
                    long from = Math.Max(after, ack);
                    round.Entries.AddRange(_r._rows.Where(x => x.To == _who && x.Seq > from).OrderBy(x => x.Seq).Take(limit)
                        .Select(x => new RelayEntry { Id = x.Id, To = x.To, From = x.From, Schema = x.Schema, Body = x.Body, Seq = x.Seq }));
                    return Task.FromResult(round);
                }
            }

            public Task<JObject> Lease(JObject b, CancellationToken ct)
            {
                lock (_r._lock)
                {
                    _r.Calls++;
                    if (_r.Down) throw new System.Net.Http.HttpRequestException("line down");
                    string period = (string)b["period"], act = (string)b["act"];
                    _r._leases.TryGetValue(period, out JObject row);
                    bool live = row != null && (DateTime)row["until"] > _r.Now;
                    string holder = live ? (string)row["holder"] : "office";
                    JObject Shown(string h, string name, DateTime? until) =>
                        new JObject { ["period"] = period, ["holder"] = h, ["name"] = name, ["until"] = until, ["now"] = _r.Now };
                    if (act == "show") return Task.FromResult(Shown(holder, live ? (string)row["name"] : null, live ? (DateTime?)row["until"] : null));
                    if (_who == "office")
                    {
                        if (act == "take") { _r._leases.Remove(period); return Task.FromResult(Shown("office", null, null)); }
                        DateTime until = _r.Now.AddHours((double?)b["hours"] ?? 72);
                        _r._leases[period] = new JObject { ["holder"] = (string)b["to"], ["name"] = (string)b["name"], ["until"] = until };
                        return Task.FromResult(Shown((string)b["to"], (string)b["name"], until));
                    }
                    if (act == "take")
                    {
                        if (holder != _who) throw new OnlineRefusedException("lease_held");
                        row["until"] = _r.Now.AddHours(72);
                        return Task.FromResult(Shown(_who, (string)row["name"], (DateTime)row["until"]));
                    }
                    if (holder == _who) _r._leases.Remove(period);
                    return Task.FromResult(Shown("office", null, null));
                }
            }
        }
    }

    /// <summary>What travels inside an entry: compressed, then sealed with the online user's own code.</summary>
    public static class SyncPacket
    {
        public static string Seal(Func<byte[], byte[]> seal, JObject message) =>
            Convert.ToBase64String(seal(ReplicaCopy.Pack(Encoding.UTF8.GetBytes(message.ToString(Formatting.None)))));

        public static JObject Open(Func<byte[], byte[]> open, string body) =>
            JObject.Parse(Encoding.UTF8.GetString(ReplicaCopy.Unpack(open(Convert.FromBase64String(body)))));
    }
}
