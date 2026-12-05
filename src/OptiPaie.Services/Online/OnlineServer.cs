using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace OptiPaie.Services.Online
{
    /// <summary>A refusal from the online server (its short code), as opposed to no connection at all.</summary>
    public sealed class OnlineRefusedException : Exception
    {
        public OnlineRefusedException(string code) : base(code) { Code = code; }
        public string Code { get; }
    }

    /// <summary>The encrypted mailbox's address. Every body it carries is already encrypted.</summary>
    public interface IOnlineServer
    {
        Task<JObject> Call(string op, object body, CancellationToken ct);

        /// <summary>The connection that stays open, not started yet.</summary>
        OnlineLine Line();
    }

    public sealed class OnlineServer : IOnlineServer
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        private readonly string _url, _anonKey;

        /// <param name="activateUrl">The licence server's activation address: the online function sits beside it.</param>
        public OnlineServer(string activateUrl, string anonKey)
        {
            int slash = (activateUrl ?? string.Empty).LastIndexOf('/');
            _url = slash > 0 ? activateUrl.Substring(0, slash) + "/online" : string.Empty;
            _anonKey = anonKey;
            // A waiting call must never hold back a save (the default is two connections).
            if (_url.Length > 0) System.Net.ServicePointManager.FindServicePoint(new Uri(_url)).ConnectionLimit = 12;
        }

        public OnlineLine Line()
        {
            var u = new UriBuilder(_url);
            u.Scheme = u.Scheme == "https" ? "wss" : "ws";
            u.Path = "/realtime/v1/websocket";
            u.Query = "vsn=1.0.0&apikey=" + Uri.EscapeDataString(_anonKey ?? string.Empty);
            return new OnlineLine(u.Uri);
        }

        public async Task<JObject> Call(string op, object body, CancellationToken ct)
        {
            JObject o = body == null ? new JObject() : JObject.FromObject(body);
            o["op"] = op;
            using (var m = new HttpRequestMessage(HttpMethod.Post, _url))
            {
                m.Content = new StringContent(o.ToString(Formatting.None), Encoding.UTF8, "application/json");
                m.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _anonKey);
                m.Headers.TryAddWithoutValidation("apikey", _anonKey);
                using (HttpResponseMessage r = await Http.SendAsync(m, ct).ConfigureAwait(false))
                {
                    string text = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
                    JObject reply;
                    try { reply = JObject.Parse(text); } catch (JsonException) { reply = null; }
                    if (r.IsSuccessStatusCode && reply != null) return reply;
                    string code = (string)reply?["error"];
                    // Only a plain, known refusal is a refusal; anything else (gateway page, 5xx) is « no connection ».
                    if (code != null && (int)r.StatusCode < 500) throw new OnlineRefusedException(code);
                    throw new HttpRequestException("online " + (int)r.StatusCode);
                }
            }
        }
    }
}
