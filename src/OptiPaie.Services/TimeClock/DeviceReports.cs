using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.58.0 — builds, cleans, saves and (with the customer's consent) sends the technical report of an attempt.
    ///
    /// THE RULE: no employee name, no salary, no amount, no company name, nothing from the payroll database.
    /// Names stored on the device are masked (first two letters + length). Error messages are cleaned (paths,
    /// quoted text, Arabic words and amount-like numbers masked). As a last net, every word of every name the
    /// device returned is scrubbed from the whole text before it is saved or sent.
    /// </summary>
    public static class DeviceReports
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static DeviceReport New(string kind)
        {
            return new DeviceReport
            {
                Kind = kind,
                StartedUtc = DateTime.UtcNow,
                ProgramVersion = ProgramVersion(),
                WindowsVersion = WindowsVersion()
            };
        }

        // ------------------------------------------------------------------ filling it

        /// <summary>Copies what the device said about itself and what was read (counts, dates, masked names).</summary>
        public static void Describe(DeviceReport report, ClockReading r)
        {
            if (report == null || r == null) return;
            ClockInfo i = r.Info;
            report.Address = report.Address ?? i.Address;
            report.Port = report.Port ?? (i.Port > 0 ? (int?)i.Port : null);
            report.Model = Clip(i.Model, 64);
            report.Firmware = Clip(i.Firmware, 64);
            report.Serial = Clip(i.SerialNumber, 64);
            report.UsersOnDevice = i.UserCount;
            report.PunchesOnDevice = i.PunchCount;
            report.ClockOffsetMinutes = i.ClockOffsetMinutes;
            if (r.Users.Count > 0 || r.Punches.Count > 0 || i.Reach == ClockReach.Ok)
            {
                report.UsersRead = r.Users.Count;
                report.PunchesRead = r.Punches.Count;
            }
            if (r.Punches.Count > 0)
            {
                report.FirstPunch = r.Punches.Min(p => p.Time).ToString("yyyy-MM-dd HH:mm", Inv);
                report.LastPunch = r.Punches.Max(p => p.Time).ToString("yyyy-MM-dd HH:mm", Inv);
            }
            if (r.Users.Count > 0) report.Names = NamesOf(r.Users.Select(u => u.Name));
            report.Outcome = report.Outcome ?? OutcomeOf(r);
            report.Worked = r.Ok;
        }

        public static string OutcomeOf(ClockReading r)
        {
            if (r == null) return "unknown";
            switch (r.Info.Reach)
            {
                case ClockReach.Ok: return r.Problem == null ? "ok" : (r.Problem == ZkClock.Plain.Strange ? "strange" : r.Problem == ZkClock.Plain.TimedOut ? "timed_out" : "interrupted");
                case ClockReach.Unreachable: return "unreachable";
                case ClockReach.Busy: return "busy";
                case ClockReach.NeedsCode: return "needs_code";
                case ClockReach.Strange: return "strange";
                case ClockReach.TimedOut: return "timed_out";
                case ClockReach.OtherDevice: return "other_device";
                default: return r.Info.Reach.ToString().ToLowerInvariant();
            }
        }

        /// <summary>How the names look — never the names themselves.</summary>
        public static DeviceReportNames NamesOf(IEnumerable<string> names)
        {
            var n = new DeviceReportNames();
            foreach (string raw in names ?? Enumerable.Empty<string>())
            {
                string s = (raw ?? string.Empty).Trim();
                if (s.Length == 0) { n.Empty++; continue; }
                if (s.Any(c => c == '�' || char.IsControl(c))) n.Unreadable++;
                else if (s.Any(IsArabic)) n.Arabic++;
                else n.Latin++;
                if (n.Samples.Count < 5) n.Samples.Add(Mask(s));
            }
            return n;
        }

        /// <summary>« BENALI Mohamed » → « BE·14 »: the first two letters, then the length. Nothing more.</summary>
        public static string Mask(string name)
        {
            string s = (name ?? string.Empty).Trim();
            string head = new string(s.Where(char.IsLetter).Take(2).ToArray());
            return head + "·" + s.Length.ToString(Inv);
        }

        /// <summary>The SHAPE of a line: 9 for a digit, A/a for a Latin letter, ع for an Arabic letter, ⇥ for a tab; punctuation kept.</summary>
        public static string Shape(string line)
        {
            if (line == null) return null;
            var sb = new StringBuilder();
            foreach (char c in line.Take(160))
            {
                if (char.IsDigit(c)) sb.Append('9');
                else if (IsArabic(c)) sb.Append('ع');
                else if (char.IsLetter(c)) sb.Append(char.IsUpper(c) ? 'A' : 'a');
                else if (c == '\t') sb.Append('⇥');
                else if (char.IsControl(c)) sb.Append('·');
                else sb.Append(c);
            }
            if (line.Length > 160) sb.Append('…');
            return sb.ToString();
        }

        /// <summary>The words a device file name is made of; any other word is masked like a name.</summary>
        private static readonly HashSet<string> FileWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "attlog", "glog", "agl", "user", "users", "userinfo", "dat", "txt", "csv", "xls", "xlsx", "log", "logs",
            "export", "data", "backup", "copy", "file", "new", "pointage", "pointages", "presence", "attendance",
            "report", "rapport", "transaction", "transactions", "records", "record", "zk", "zkteco", "tmp"
        };

        public static string MaskFileName(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return fileName;
            return Regex.Replace(fileName, @"\p{L}+", m => FileWords.Contains(m.Value) ? m.Value : Mask(m.Value));
        }

        public static DeviceReportFile FileFacts(string path, ClockFiles.Result f)
        {
            var facts = new DeviceReportFile();
            try
            {
                facts.Name = MaskFileName(Path.GetFileName(path));
                facts.Extension = (Path.GetExtension(path) ?? string.Empty).ToLowerInvariant();
                var fi = new FileInfo(path);
                if (fi.Exists) facts.Size = fi.Length;
                if (facts.Extension != ".xlsx" && facts.Extension != ".xls" && fi.Exists)
                {
                    using (var sr = new StreamReader(path, Encoding.UTF8, true))
                    {
                        string first = null;
                        int lines = 0;
                        string l;
                        while ((l = sr.ReadLine()) != null && lines < 1000000)
                        {
                            if (l.Trim().Length == 0) continue;
                            if (first == null) first = l;
                            lines++;
                        }
                        facts.FirstLineShape = Shape(first);
                        facts.Lines = lines;
                    }
                }
                else if (f?.Table != null)
                {
                    facts.FirstLineShape = Shape(string.Join("\t", f.Table.Headers));
                    facts.Lines = f.Table.Rows.Count + 1;
                }
            }
            catch (Exception ex)
            {
                facts.Name = facts.Name ?? "?";
                facts.FirstLineShape = "(" + ex.GetType().Name + ")";
            }
            if (f != null)
            {
                facts.Format = f.Kind == ClockFiles.Kind.ZkAttlog ? "zk_attlog"
                             : f.Kind == ClockFiles.Kind.ZkGlog ? "zk_glog"
                             : f.Table != null ? "table"
                             : f.NotUnderstood.Any(n => n.StartsWith("Ce fichier est chiffré", StringComparison.Ordinal)) ? "encrypted"
                             : f.NotUnderstood.Any(n => n.StartsWith("Le fichier est vide", StringComparison.Ordinal)) ? "empty"
                             : "unknown";
                facts.Recognised = f.NotUnderstood.Count == 0 && !f.NeedsMapping;
            }
            return facts;
        }

        // ------------------------------------------------------------------ errors, cleaned

        private static readonly Regex PathRx = new Regex(@"(?:[A-Za-z]:\\|\\\\)[^\s""'<>|]*", RegexOptions.Compiled);
        private static readonly Regex QuotedRx = new Regex(@"'[^'\r\n]{1,200}'|""[^""\r\n]{1,200}""|«[^»\r\n]{1,200}»|‘[^’\r\n]{1,200}’|“[^”\r\n]{1,200}”", RegexOptions.Compiled);
        private static readonly Regex ArabicWordRx = new Regex(@"[؀-ۿݐ-ݿࢠ-ࣿﭐ-﷿ﹰ-﻿]+", RegexOptions.Compiled);
        private static readonly Regex AmountRx = new Regex(@"\d{1,3}(?:[   .,']\d{3})+(?:[.,]\d{1,2})?|\d+[.,]\d{1,2}(?!\d)|\b\d{5,}\b", RegexOptions.Compiled);

        /// <summary>Full technical detail of an exception, cleaned of anything personal.</summary>
        public static string Error(string where, Exception ex)
        {
            var sb = new StringBuilder(where ?? "error");
            for (Exception e = ex; e != null; e = e.InnerException)
            {
                sb.Append(" | ").Append(e.GetType().FullName).Append(" 0x").Append(e.HResult.ToString("X8", Inv));
                if (e is System.Net.Sockets.SocketException se) sb.Append(" socket=").Append(se.SocketErrorCode);
                sb.Append(": ").Append(Clean(e.Message));
            }
            if (ex?.StackTrace != null)
            {
                string stack = string.Join(" ‹ ", ex.StackTrace.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                                                              .Select(l => l.Trim()).Take(12));
                sb.Append(" | at ").Append(Clean(stack));
            }
            return Clip(sb.ToString(), 2000);
        }

        /// <summary>Paths, quoted text, Arabic words and amount-like numbers masked.</summary>
        public static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            string s = PathRx.Replace(text, m => "<path:" + MaskFileName(Path.GetFileName(m.Value.TrimEnd('.', ',', ';', ')'))) + ">");
            s = QuotedRx.Replace(s, m => "<text:" + Mask(m.Value.Trim('\'', '"', '«', '»', '‘', '’', '“', '”')) + ">");
            s = ArabicWordRx.Replace(s, m => "<ar:" + m.Value.Length.ToString(Inv) + ">");
            s = AmountRx.Replace(s, "<number>");
            return s;
        }

        // ------------------------------------------------------------------ the text

        private static readonly JsonSerializerSettings Json = new JsonSerializerSettings
        {
            ContractResolver = new ReportResolver(),
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.Indented,
            DateFormatString = "yyyy-MM-ddTHH:mm:ssZ"
        };

        /// <summary>
        /// The report as text (JSON). <paramref name="scrub"/>: the names the device returned — every word of
        /// them (3 letters or more) is masked wherever it would appear, as a last net.
        /// </summary>
        public static string ToText(DeviceReport report, IEnumerable<string> scrub = null)
        {
            string text = JsonConvert.SerializeObject(report, Json);
            return Scrub(text, scrub);
        }

        private sealed class ReportResolver : CamelCasePropertyNamesContractResolver
        {
            protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
            {
                JsonProperty p = base.CreateProperty(member, memberSerialization);
                if (member.Name == nameof(DeviceReport.SavedText) || member.Name == nameof(DeviceReport.SavedPath)) p.ShouldSerialize = _ => false;
                return p;
            }
        }

        public static string Scrub(string text, IEnumerable<string> names)
        {
            if (string.IsNullOrEmpty(text) || names == null) return text;
            var words = names.Where(n => !string.IsNullOrWhiteSpace(n))
                             .SelectMany(n => Regex.Matches(n, @"\p{L}{3,}").Cast<Match>().Select(m => m.Value))
                             .Distinct(StringComparer.OrdinalIgnoreCase)
                             .Where(w => !FileWords.Contains(w) && !TechnicalWords.Contains(w))
                             .OrderByDescending(w => w.Length)
                             .ToList();
            foreach (string w in words)
            {
                text = Regex.Replace(text, @"(?<!\p{L})" + Regex.Escape(w) + @"(?!\p{L})", m => Mask(m.Value), RegexOptions.IgnoreCase);
            }
            return text;
        }

        /// <summary>Words of the report itself that a device name could happen to contain (never masked away).</summary>
        private static readonly HashSet<string> TechnicalWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "tcp", "udp", "checksum", "before", "after", "buffered", "plain", "silent", "closed", "garbage", "half", "answer",
            "timed", "out", "cancelled", "skipped", "remembered", "connect", "exit", "ack", "data", "users", "punches",
            "records", "open", "accepted", "refused", "needs", "code", "strange", "interrupted", "kind", "outcome", "worked",
            "steps", "variant", "address", "result", "exchanges", "model", "firmware", "serial", "names", "latin", "arabic",
            "unreadable", "empty", "samples", "file", "name", "extension", "size", "first", "line", "shape", "recognised",
            "format", "lines", "errors", "true", "false", "null", "search", "read", "clock", "found", "nothing", "busy",
            "unreachable", "other", "device", "program", "version", "windows", "started", "total", "succeeded", "used",
            "devices", "on", "last", "punch", "offset", "minutes", "port", "path", "text", "number", "time", "get", "set",
            "options", "sizes", "buffer", "request", "chunk", "free", "prepare", "auth", "given", "unauth", "error", "not", "sent"
        };

        // ------------------------------------------------------------------ the program and Windows

        public static string ProgramVersion()
        {
            try
            {
                Assembly a = Assembly.GetEntryAssembly() ?? typeof(DeviceReports).Assembly;
                var info = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
                return info?.InformationalVersion ?? a.GetName().Version?.ToString();
            }
            catch (Exception) { return null; }
        }

        public static string WindowsVersion()
        {
            try
            {
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string product = k?.GetValue("ProductName") as string;
                    string display = (k?.GetValue("DisplayVersion") ?? k?.GetValue("ReleaseId")) as string;
                    string build = k?.GetValue("CurrentBuild") as string;
                    string text = (product ?? "Windows") + (display == null ? string.Empty : " " + display)
                                  + (build == null ? string.Empty : " build " + build)
                                  + (Environment.Is64BitOperatingSystem ? " x64" : " x86");
                    return Clip(text, 120);
                }
            }
            catch (Exception)
            {
                return Environment.OSVersion.VersionString;
            }
        }

        private static bool IsArabic(char c) => (c >= '؀' && c <= 'ۿ') || (c >= 'ݐ' && c <= 'ݿ')
                                                 || (c >= 'ࢠ' && c <= 'ࣿ') || (c >= 'ﭐ' && c <= '﷿') || (c >= 'ﹰ' && c <= '﻿');

        private static string Clip(string s, int max) => s == null ? null : (s.Length <= max ? s : s.Substring(0, max) + "…");
    }

    /// <summary>1.58.0 — every report is kept on this PC, whether the customer sends it or not.</summary>
    public sealed class DeviceReportStore
    {
        private const int Keep = 200;

        public DeviceReportStore(string folder = null)
        {
            Folder = folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OptiPaie PRO", "device-reports");
        }

        public string Folder { get; }

        /// <summary>Writes the report; returns its path (null if the disk refused — never throws).</summary>
        public string Save(DeviceReport report, string text)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                string name = report.StartedUtc.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                              + "-" + (report.Kind ?? "attempt") + "-" + (report.Worked ? "ok" : "failed") + "-" + report.Id.Substring(0, 8) + ".json";
                string path = Path.Combine(Folder, name);
                File.WriteAllText(path, text, new UTF8Encoding(false));
                Prune();
                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void Prune()
        {
            try
            {
                foreach (FileInfo old in new DirectoryInfo(Folder).GetFiles("*.json").OrderByDescending(f => f.Name).Skip(Keep))
                {
                    try { old.Delete(); } catch (Exception) { }
                }
            }
            catch (Exception) { }
        }
    }

    /// <summary>
    /// 1.58.0 — sends ONE report to the support, only when the customer pressed « Envoyer ». A few kilobytes, one
    /// call, 10 seconds at most. Never throws; a failure is a plain « not sent » (the report stays on the PC).
    /// </summary>
    public sealed class DeviceReportSender
    {
        private readonly string _url;
        private readonly string _anonKey;
        private readonly Func<string> _licenseKey;
        private readonly Func<string> _deviceId;

        public DeviceReportSender(string url, string anonKey, Func<string> licenseKey = null, Func<string> deviceId = null)
        {
            _url = url;
            _anonKey = anonKey;
            _licenseKey = licenseKey;
            _deviceId = deviceId;
        }

        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

        public bool Configured => !string.IsNullOrWhiteSpace(_url);

        public async Task<bool> SendAsync(DeviceReport report, string text, CancellationToken token = default(CancellationToken))
        {
            if (!Configured || report == null || string.IsNullOrEmpty(text) || text.Length > 64 * 1024) return false;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                string body = JsonConvert.SerializeObject(new
                {
                    id = report.Id,
                    kind = report.Kind,
                    worked = report.Worked,
                    outcome = report.Outcome,
                    model = report.Model,
                    variant = report.Succeeded,
                    appVersion = report.ProgramVersion,
                    licenseKey = Safe(_licenseKey),
                    deviceId = Safe(_deviceId),
                    report = Newtonsoft.Json.Linq.JToken.Parse(text)
                });
                using (var cts = CancellationTokenSource.CreateLinkedTokenSource(token))
                using (var http = new HttpClient { Timeout = Timeout })
                using (var msg = new HttpRequestMessage(HttpMethod.Post, _url))
                {
                    cts.CancelAfter(Timeout);
                    msg.Content = new StringContent(body, Encoding.UTF8, "application/json");
                    if (!string.IsNullOrWhiteSpace(_anonKey))
                    {
                        msg.Headers.TryAddWithoutValidation("apikey", _anonKey);
                        msg.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _anonKey);
                    }
                    using (HttpResponseMessage res = await http.SendAsync(msg, cts.Token).ConfigureAwait(false))
                    {
                        return res.IsSuccessStatusCode;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string Safe(Func<string> f)
        {
            try { return f?.Invoke(); } catch (Exception) { return null; }
        }
    }
}
