using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.56.0 — a tiny local web server that can fail in every way a real server can: any status code,
    /// an HTML restriction page, garbage, an answer cut off mid-transfer, an answer that never comes, an
    /// answer that comes after a minute, or a well-formed answer signed by someone else. It counts every
    /// request by path, so a test can prove which calls were (or were not) made. Plain TCP on 127.0.0.1:
    /// no administrator rights, no real network.
    /// </summary>
    public sealed class FaultHttpServer : IDisposable
    {
        public enum Mode { Json, Status, Html, Garbage, Truncated, Hang, Slow, Empty }

        public sealed class Reply
        {
            public Mode Mode = Mode.Json;
            public int Code = 200;
            public string Body = "{}";
            public int DelaySeconds;
        }

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        public FaultHttpServer() : this(0) { }

        /// <summary>On a chosen port (e.g. to take over the address a real server used to answer on).</summary>
        public FaultHttpServer(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            Task.Run(AcceptLoop);
        }

        public int Port { get; }

        public string BaseUrl => "http://127.0.0.1:" + Port;

        /// <summary>Decides the answer for (path, request body). Default: 403 « restricted ».</summary>
        public Func<string, string, Reply> Handler { get; set; } = (path, body) => new Reply { Mode = Mode.Status, Code = 403, Body = "{\"message\":\"restricted\"}" };

        public ConcurrentDictionary<string, int> Calls { get; } = new ConcurrentDictionary<string, int>();

        public ConcurrentQueue<string> Bodies { get; } = new ConcurrentQueue<string>();

        public int Count(string pathPart)
        {
            int n = 0;
            foreach (var kv in Calls) if (kv.Key.IndexOf(pathPart, StringComparison.OrdinalIgnoreCase) >= 0) n += kv.Value;
            return n;
        }

        public int Total
        {
            get { int n = 0; foreach (var kv in Calls) n += kv.Value; return n; }
        }

        private async Task AcceptLoop()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch { return; }
                _ = Task.Run(() => Serve(client));
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    string path, body;
                    ReadRequest(stream, out path, out body);
                    Calls.AddOrUpdate(path, 1, (k, v) => v + 1);
                    Bodies.Enqueue(path + " " + body);
                    Reply r = Handler(path, body) ?? new Reply();
                    switch (r.Mode)
                    {
                        case Mode.Hang:
                            await Task.Delay(Timeout.Infinite, _stop.Token).ConfigureAwait(false);
                            return;
                        case Mode.Slow:
                            await Task.Delay(TimeSpan.FromSeconds(r.DelaySeconds), _stop.Token).ConfigureAwait(false);
                            Write(stream, r.Code, "application/json", r.Body);
                            return;
                        case Mode.Html:
                            Write(stream, r.Code, "text/html; charset=utf-8",
                                "<!DOCTYPE html><html><head><title>Project restricted</title></head><body><h1>This project has been restricted</h1>" +
                                "<p>The organization exceeded its usage limits. Upgrade your plan.</p></body></html>");
                            return;
                        case Mode.Garbage:
                            Write(stream, r.Code, "application/json", "\u0001ÿ{{{token:::]]] not json ÿþ \u0000 <<<>>>");
                            return;
                        case Mode.Empty:
                            Write(stream, r.Code, "application/json", string.Empty);
                            return;
                        case Mode.Truncated:
                            byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + r.Code + " OK\r\nContent-Type: application/json\r\nContent-Length: 5000\r\nConnection: close\r\n\r\n");
                            stream.Write(head, 0, head.Length);
                            byte[] part = Encoding.UTF8.GetBytes("{\"token\":\"eyJ2IjoxLCJwcm9kdWN0IjoicGF5cm9sbCIsInN0YXR1cyI6InJldm9rZWQ");
                            stream.Write(part, 0, part.Length);
                            stream.Flush();
                            client.Client.Shutdown(SocketShutdown.Both);
                            return;
                        case Mode.Status:
                        case Mode.Json:
                        default:
                            Write(stream, r.Code, "application/json", r.Body);
                            return;
                    }
                }
                catch
                {
                    // A client that gave up (timeout) closes its side: nothing to do.
                }
            }
        }

        private static void ReadRequest(NetworkStream stream, out string path, out string body)
        {
            var header = new StringBuilder();
            int prev3 = 0, prev2 = 0, prev1 = 0, b;
            while ((b = stream.ReadByte()) >= 0)
            {
                header.Append((char)b);
                if (prev3 == '\r' && prev2 == '\n' && prev1 == '\r' && b == '\n') break;
                prev3 = prev2; prev2 = prev1; prev1 = b;
            }
            string text = header.ToString();
            string first = text.Split(new[] { "\r\n" }, StringSplitOptions.None)[0];
            string[] parts = first.Split(' ');
            path = parts.Length > 1 ? parts[1] : "/";
            int length = 0;
            foreach (string line in text.Split(new[] { "\r\n" }, StringSplitOptions.None))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    int.TryParse(line.Substring(15).Trim(), out length);
            }
            var buf = new byte[length];
            int read = 0;
            while (read < length)
            {
                int n = stream.Read(buf, read, length - read);
                if (n <= 0) break;
                read += n;
            }
            body = Encoding.UTF8.GetString(buf, 0, read);
        }

        private static void Write(NetworkStream stream, int code, string contentType, string body)
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? string.Empty);
            string head = "HTTP/1.1 " + code + " " + Reason(code) + "\r\nContent-Type: " + contentType +
                          "\r\nContent-Length: " + payload.Length + "\r\nConnection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private static string Reason(int code)
        {
            switch (code)
            {
                case 200: return "OK";
                case 402: return "Payment Required";
                case 403: return "Forbidden";
                case 404: return "Not Found";
                case 500: return "Internal Server Error";
                case 503: return "Service Unavailable";
                default: return "Status";
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _listener.Stop(); } catch { }
        }
    }
}
