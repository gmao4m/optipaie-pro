using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// The connection that stays open (Supabase Realtime): it says who is there and carries the small encrypted
    /// messages, so nobody asks « anything new? ». Written on a plain secure socket because Windows 7 has no
    /// WebSocket of its own. It reconnects by itself; whatever it loses, the mailbox check finds later.
    /// </summary>
    public sealed class OnlineLine : IDisposable
    {
        /// <summary>The largest text one message may carry (the server's own limit is 256 KB).</summary>
        public const int MaxBody = 220000;
        private const int BeatMs = 25000; // the server closes a line that is silent for longer

        private readonly Uri _url;
        private readonly Dictionary<string, string> _topics = new Dictionary<string, string>();            // topic -> my name there
        private readonly Dictionary<string, HashSet<string>> _there = new Dictionary<string, HashSet<string>>(); // topic|name -> its connections
        private readonly SemaphoreSlim _write = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly BlockingCollection<Action> _events = new BlockingCollection<Action>();
        private Stream _stream;
        private TcpClient _tcp;
        private bool _answered;
        private int _ref, _started;
        private const string Joined = "join"; // the number of a join, to recognise its answer

        public OnlineLine(Uri url) { _url = url; }

        /// <summary>Tests only: what the line does, line by line.</summary>
        public static Action<string> Trace;
        private void Note(string what) => Trace?.Invoke(GetHashCode().ToString("x") + " " + what);

        public bool IsOpen => _stream != null;

        /// <summary>Messages this program sent and received on its lines (what Supabase counts), for the measures.</summary>
        public static long Sent, Received;

        /// <summary>Tests on the real server: every text this program puts on a line, to look for readable data in it.</summary>
        public static Action<string> Wire;

        /// <summary>Tests on the real server: this PC loses its connection (true) and gets it back (false).</summary>
        public bool Unplugged
        {
            get => _unplugged;
            set { _unplugged = value; if (value) Drop(); }
        }
        private volatile bool _unplugged;

        /// <summary>Tests only: connect through this address (a cable that can be frozen) instead of the server's own.</summary>
        public System.Net.IPEndPoint Via { get; set; }

        /// <summary>Topic and text of a message. Events come one at a time, in order.</summary>
        public event Action<string, string> Message;

        /// <summary>Topic, name, here or gone.</summary>
        public event Action<string, string, bool> Person;

        /// <summary>The line opened (true) or was lost (false).</summary>
        public event Action<bool> Opened;

        /// <summary>Does nothing the second time.</summary>
        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1) return;
            Task.Run(() => Run());
            Task.Run(() => { try { foreach (Action a in _events.GetConsumingEnumerable(_stop.Token)) try { a(); } catch (Exception) { } } catch (OperationCanceledException) { } });
        }

        public void Listen(string topic, string name)
        {
            lock (_topics)
            {
                if (_topics.ContainsKey(topic)) return;
                _topics[topic] = name;
                if (_stream == null) return; // joined when the line opens
            }
            Join(topic, name);
        }

        public void Leave(string topic)
        {
            lock (_topics) if (!_topics.Remove(topic)) return;
            lock (_there) foreach (string k in _there.Keys.Where(k => k.StartsWith(topic + "|")).ToList()) _there.Remove(k);
            if (IsOpen) _ = Put(topic, "phx_leave", new { });
        }

        /// <summary>False = the line is down: it was not sent.</summary>
        public Task<bool> Send(string topic, string text) =>
            Put(topic, "broadcast", new { type = "broadcast", @event = "m", payload = new { b = text } });

        public bool IsThere(string topic, string name)
        {
            lock (_there) return _there.TryGetValue(topic + "|" + name, out HashSet<string> refs) && refs.Count > 0;
        }

        private void Join(string topic, string name) => _ = Put(topic, "phx_join", new
        {
            config = new { broadcast = new { ack = false, self = false }, presence = new { key = name, enabled = true }, @private = false }
        }, Joined);

        private async Task<bool> Put(string topic, string what, object payload, string number = null)
        {
            Stream s = _stream;
            Note("> " + what + " " + topic + (s == null ? " (down)" : ""));
            if (s == null) return false;
            string text = JsonConvert.SerializeObject(new
            {
                topic = topic == "phoenix" ? topic : "realtime:" + topic, @event = what, payload,
                @ref = number ?? Interlocked.Increment(ref _ref).ToString(), join_ref = topic == "phoenix" ? null : "1"
            });
            if (what != "heartbeat") Interlocked.Increment(ref Sent);
            Wire?.Invoke(text);
            try { await Frame(s, 1, Encoding.UTF8.GetBytes(text)).ConfigureAwait(false); return true; }
            catch (Exception) { Drop(); return false; } // the reading side notices and opens it again
        }

        private async Task Frame(Stream s, int kind, byte[] data)
        {
            var m = new MemoryStream(data.Length + 14);
            m.WriteByte((byte)(0x80 | kind));
            if (data.Length < 126) m.WriteByte((byte)(0x80 | data.Length));
            else if (data.Length < 65536) { m.WriteByte(0x80 | 126); m.WriteByte((byte)(data.Length >> 8)); m.WriteByte((byte)data.Length); }
            else { m.WriteByte(0x80 | 127); for (int i = 7; i >= 0; i--) m.WriteByte((byte)((long)data.Length >> (8 * i))); }
            byte[] mask = Random(4);
            m.Write(mask, 0, 4);
            for (int i = 0; i < data.Length; i++) m.WriteByte((byte)(data[i] ^ mask[i & 3]));
            await _write.WaitAsync().ConfigureAwait(false);
            try { await s.WriteAsync(m.GetBuffer(), 0, (int)m.Length).ConfigureAwait(false); await s.FlushAsync().ConfigureAwait(false); }
            finally { _write.Release(); }
        }

        private static byte[] Random(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }

        private async Task Run()
        {
            int pause = 2000;
            while (!_stop.IsCancellationRequested)
            {
                using (var tcp = _tcp = new TcpClient())
                {
                    try
                    {
                        Stream s = await Open(tcp).ConfigureAwait(false);
                        KeyValuePair<string, string>[] topics;
                        lock (_topics) { _stream = s; topics = _topics.ToArray(); }
                        _events.Add(() => Opened?.Invoke(true));
                        foreach (KeyValuePair<string, string> t in topics) Join(t.Key, t.Value);
                        pause = 2000;
                        _answered = true;
                        using (new Timer(_ => Beat(s), null, BeatMs, BeatMs)) await Read(s).ConfigureAwait(false);
                    }
                    catch (Exception ex) { Note("lost: " + ex.GetType().Name + " " + ex.Message); } // no connection: tried again below
                }
                bool was = _stream != null;
                _stream = null;
                lock (_there) _there.Clear();
                if (_stop.IsCancellationRequested) return;
                if (was) _events.Add(() => Opened?.Invoke(false));
                try { await Task.Delay(pause + Random(1)[0] * 4, _stop.Token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
                pause = Math.Min(pause * 2, 60000);
            }
        }

        private void Beat(Stream s)
        {
            if (!_answered) { Drop(); return; } // nothing came back since the last one: the line is dead
            _answered = false;
            _ = Put("phoenix", "heartbeat", new { });
        }

        private async Task<Stream> Open(TcpClient tcp)
        {
            if (_unplugged) throw new IOException("Unplugged.");
            Task connect = Via != null ? tcp.ConnectAsync(Via.Address, Via.Port) : tcp.ConnectAsync(_url.Host, _url.Port);
            if (await Task.WhenAny(connect, Task.Delay(15000, _stop.Token)).ConfigureAwait(false) != connect) throw new IOException("No answer.");
            await connect.ConfigureAwait(false);
            tcp.NoDelay = true;
            Stream s = tcp.GetStream();
            if (_url.Scheme == "wss")
            {
                var ssl = new SslStream(s, false);
                await ssl.AuthenticateAsClientAsync(_url.Host, null, SslProtocols.Tls12, false).ConfigureAwait(false);
                s = ssl;
            }
            byte[] hello = Encoding.ASCII.GetBytes("GET " + _url.PathAndQuery + " HTTP/1.1\r\nHost: " + _url.Authority
                + "\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: " + Convert.ToBase64String(Random(16)) + "\r\n\r\n");
            await s.WriteAsync(hello, 0, hello.Length).ConfigureAwait(false);
            var head = new StringBuilder();
            while (head.Length < 8192 && !head.ToString().EndsWith("\r\n\r\n")) head.Append((char)(await Exact(s, 1).ConfigureAwait(false))[0]);
            if (!head.ToString().StartsWith("HTTP/1.1 101")) throw new IOException(head.ToString().Split('\r')[0]);
            return s;
        }

        private static async Task<byte[]> Exact(Stream s, int n)
        {
            var b = new byte[n];
            for (int at = 0; at < n;)
            {
                int got = await s.ReadAsync(b, at, n - at).ConfigureAwait(false);
                if (got == 0) throw new IOException("Closed.");
                at += got;
            }
            return b;
        }

        private async Task Read(Stream s)
        {
            var whole = new MemoryStream();
            for (;;)
            {
                byte[] h = await Exact(s, 2).ConfigureAwait(false);
                long n = h[1] & 127;
                if (n > 125)
                {
                    byte[] size = await Exact(s, n == 126 ? 2 : 8).ConfigureAwait(false);
                    n = 0;
                    foreach (byte b in size) n = n << 8 | b;
                }
                if (n < 0 || n > 8000000) throw new IOException("Too large.");
                byte[] data = await Exact(s, (int)n).ConfigureAwait(false);
                int kind = h[0] & 15;
                _answered = true;
                if (kind == 8) return;
                if (kind == 9) { await Frame(s, 10, data).ConfigureAwait(false); continue; }
                if (kind > 2) continue;
                whole.Write(data, 0, data.Length);
                if ((h[0] & 128) == 0) continue;
                JObject m = JObject.Parse(Encoding.UTF8.GetString(whole.ToArray()));
                whole.SetLength(0);
                Handle(m);
            }
        }

        private void Handle(JObject m)
        {
            string topic = (string)m["topic"], what = (string)m["event"];
            Note("< " + what + " " + topic + " " + ((string)m["payload"]?["payload"]?["b"])?.Length);
            if (topic == null || !topic.StartsWith("realtime:")) return;
            if (what != "phx_reply") Interlocked.Increment(ref Received);
            topic = topic.Substring(9);
            string mine;
            lock (_topics) if (!_topics.TryGetValue(topic, out mine)) return;
            switch (what)
            {
                case "phx_reply":
                    if ((string)m["ref"] != Joined) return;
                    if ((string)m["payload"]["status"] != "ok") throw new IOException("Not let in."); // tried again later
                    _ = Put(topic, "presence", new { type = "presence", @event = "track", payload = new { } }); // the others see that this PC is here
                    return;
                case "phx_error":
                case "phx_close":
                    throw new IOException(what); // opened again from the start
                case "presence_state":
                    People(topic, m["payload"], true);
                    return;
                case "presence_diff":
                    People(topic, m["payload"]["joins"], true);
                    People(topic, m["payload"]["leaves"], false);
                    return;
                case "broadcast":
                    string text = (string)m["payload"]?["payload"]?["b"];
                    if (text != null) _events.Add(() => Message?.Invoke(topic, text));
                    return;
            }
        }

        private void People(string topic, JToken people, bool here)
        {
            foreach (JProperty p in (people as JObject ?? new JObject()).Properties())
            {
                bool before, now;
                lock (_there)
                {
                    string key = topic + "|" + p.Name;
                    if (!_there.TryGetValue(key, out HashSet<string> refs)) _there[key] = refs = new HashSet<string>();
                    before = refs.Count > 0;
                    foreach (JToken x in p.Value["metas"]) if (here) refs.Add((string)x["phx_ref"]); else refs.Remove((string)x["phx_ref"]);
                    now = refs.Count > 0;
                }
                if (before != now) _events.Add(() => Person?.Invoke(topic, p.Name, now));
            }
        }

        /// <summary>Closes the socket itself: the server sees at once that this PC left.</summary>
        private void Drop()
        {
            try { _tcp?.Client?.Close(); } catch (Exception) { }
        }

        /// <summary>Leaves every topic on the line itself (the others know within a second), then closes.</summary>
        public void Dispose()
        {
            string[] topics;
            lock (_topics) topics = _topics.Keys.ToArray();
            if (IsOpen && !_unplugged) Task.WaitAll(topics.Select(t => Put(t, "phx_leave", new { })).ToArray(), 1000);
            _stop.Cancel();
            Drop();
        }
    }
}
