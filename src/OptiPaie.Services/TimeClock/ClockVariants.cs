using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.58.0 — « the first attempt tries everything and learns ».
    ///
    /// Nobody here has seen the customers' devices, so the first visit to a device does not bet on one guess:
    /// it tries every known variant in turn — TCP then UDP, the two packet framings, the newer buffered read
    /// and the older plain commands (the communication code is tried as given, then as 0, inside each) — stops
    /// at the first one that answers properly, and the caller remembers it for that device. Every variant tried
    /// goes into the technical report with what came back and how long it took. The whole sequence is bounded.
    /// </summary>
    public static class ClockVariants
    {
        public sealed class Variant
        {
            public Variant(bool udp, ZkFraming framing, ZkCommandSet set)
            {
                Udp = udp;
                Framing = framing;
                Set = set;
            }

            public bool Udp { get; }
            public ZkFraming Framing { get; }
            public ZkCommandSet Set { get; }

            /// <summary>e.g. « tcp/checksum-before/buffered ».</summary>
            public string Id => (Udp ? "udp" : "tcp") + "/" + (Framing == ZkFraming.ChecksumAfterCount ? "checksum-after" : "checksum-before")
                                + "/" + (Set == ZkCommandSet.Plain ? "plain" : "buffered");

            /// <summary>The connection part only (transport + framing).</summary>
            public string Line => (Udp ? "udp" : "tcp") + "/" + (Framing == ZkFraming.ChecksumAfterCount ? "checksum-after" : "checksum-before");

            public override string ToString() => Id;
        }

        /// <summary>The 8 variants, in the order they are tried: 2 transports × 2 framings × 2 command sets.</summary>
        public static readonly IReadOnlyList<Variant> All = new List<Variant>
        {
            new Variant(false, ZkFraming.ChecksumBeforeCount, ZkCommandSet.Buffered),
            new Variant(false, ZkFraming.ChecksumBeforeCount, ZkCommandSet.Plain),
            new Variant(false, ZkFraming.ChecksumAfterCount, ZkCommandSet.Buffered),
            new Variant(false, ZkFraming.ChecksumAfterCount, ZkCommandSet.Plain),
            new Variant(true, ZkFraming.ChecksumBeforeCount, ZkCommandSet.Buffered),
            new Variant(true, ZkFraming.ChecksumBeforeCount, ZkCommandSet.Plain),
            new Variant(true, ZkFraming.ChecksumAfterCount, ZkCommandSet.Buffered),
            new Variant(true, ZkFraming.ChecksumAfterCount, ZkCommandSet.Plain)
        };

        public static Variant Find(string id) => All.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.OrdinalIgnoreCase));

        /// <summary>What one attempt produced.</summary>
        public sealed class Attempt
        {
            public ClockReading Reading { get; set; }
            public Variant Succeeded { get; set; }
        }

        /// <summary>
        /// Reaches one device. With <paramref name="remembered"/>, that variant is used straight away; only when it
        /// gets a strange answer does the full sequence run again. Without, every variant is tried in turn.
        /// <paramref name="identifyOnly"/>: connect and identify (search, address typed) — the command sets are
        /// then irrelevant and only the 4 connection variants are tried. Never throws.
        /// </summary>
        public static Attempt Reach(string address, int port, int commKey, Variant remembered, bool identifyOnly,
                                    DeviceReport report, CancellationToken token, int totalBudgetMs = 30000, int answerTimeoutMs = 2500)
        {
            var sw = Stopwatch.StartNew();
            var attempt = new Attempt();
            var tried = new List<(Variant V, ZkClock.Visit Visit)>();

            Func<int> left = () => (int)(totalBudgetMs - sw.ElapsedMilliseconds);

            ZkClock.Visit Run(Variant v, string note = null)
            {
                int budget = Math.Max(1000, Math.Min(identifyOnly ? 8000 : totalBudgetMs, left()));
                ZkClock.Visit visit = ZkClock.VisitOnce(address, port, commKey, v.Udp, v.Framing, v.Set,
                                                        withUsers: !identifyOnly, withPunches: !identifyOnly,
                                                        timeoutMs: answerTimeoutMs, budgetMs: budget, token: token);
                tried.Add((v, visit));
                report?.Steps.Add(new DeviceReportStep
                {
                    Variant = identifyOnly ? v.Line : v.Id,
                    Address = address + ":" + port,
                    Result = Describe(visit, identifyOnly) + (note == null ? string.Empty : " (" + note + ")"),
                    Ms = visit.Ms,
                    Exchanges = visit.Trace
                });
                return visit;
            }

            // 1. The remembered variant first.
            if (remembered != null)
            {
                ZkClock.Visit v = Run(remembered, "remembered");
                if (Proper(v, identifyOnly))
                {
                    attempt.Reading = v.Reading;
                    attempt.Succeeded = remembered;
                    if (report != null) report.UsedRemembered = true;
                    return Finish(attempt, report);
                }
                ClockReach r = v.Reading.Info.Reach;
                // Busy, switched off, protected by a code, or out of time: trying other variants changes nothing.
                if (r == ClockReach.Busy || r == ClockReach.Unreachable || r == ClockReach.NeedsCode || r == ClockReach.TimedOut
                    || token.IsCancellationRequested || left() <= 1000)
                {
                    attempt.Reading = v.Reading;
                    return Finish(attempt, report);
                }
            }

            // 2. Every variant in turn.
            foreach (Variant v in All)
            {
                if (remembered != null && v.Id == remembered.Id) continue;
                if (identifyOnly && v.Set == ZkCommandSet.Plain) continue; // identifying needs no table
                if (token.IsCancellationRequested || left() <= 500)
                {
                    report?.Steps.Add(new DeviceReportStep { Variant = identifyOnly ? v.Line : v.Id, Address = address + ":" + port, Result = token.IsCancellationRequested ? "cancelled" : "skipped (out of time)" });
                    continue;
                }

                // The same connection already stayed silent / unreachable / asked for a code: the other command set cannot help.
                var twin = tried.LastOrDefault(t => t.V.Udp == v.Udp && t.V.Framing == v.Framing);
                if (twin.Visit != null && twin.Visit.Reading.Info.Reach != ClockReach.Ok && twin.Visit.Reading.Info.Reach != ClockReach.Strange)
                {
                    report?.Steps.Add(new DeviceReportStep { Variant = v.Id, Address = address + ":" + port, Result = "skipped (same connection: " + Describe(twin.Visit, identifyOnly) + ")" });
                    continue;
                }
                // TCP did not even open: the second TCP framing cannot either.
                if (!v.Udp && tried.Any(t => !t.V.Udp && t.Visit.Reading.Info.Reach == ClockReach.Unreachable))
                {
                    report?.Steps.Add(new DeviceReportStep { Variant = identifyOnly ? v.Line : v.Id, Address = address + ":" + port, Result = "skipped (tcp did not open)" });
                    continue;
                }

                ZkClock.Visit visit = Run(v);
                if (Proper(visit, identifyOnly))
                {
                    attempt.Reading = visit.Reading;
                    attempt.Succeeded = v;
                    return Finish(attempt, report);
                }
            }

            // 3. None answered properly: keep the most telling answer.
            attempt.Reading = Best(tried.Select(t => t.Visit.Reading).ToList(), address, port, token.IsCancellationRequested);
            return Finish(attempt, report);
        }

        private static Attempt Finish(Attempt a, DeviceReport report)
        {
            if (report != null)
            {
                report.Succeeded = a.Succeeded?.Id;
            }
            return a;
        }

        /// <summary>« Answers properly »: connected, said who it is, and (for a read) both tables came back whole.</summary>
        private static bool Proper(ZkClock.Visit v, bool identifyOnly)
        {
            ClockReading r = v.Reading;
            if (r.Info.Reach != ClockReach.Ok || r.Problem != null || v.ReadFailed || v.OutOfTime) return false;
            if (identifyOnly) return true;
            // A device that holds people must give them back (a silent « 0 people » is not an answer).
            if (r.Info.UserCount.HasValue && r.Info.UserCount.Value > 0 && r.Users.Count == 0) return false;
            return true;
        }

        private static ClockReading Best(List<ClockReading> readings, string address, int port, bool cancelled)
        {
            ClockReach[] order = { ClockReach.NeedsCode, ClockReach.Strange, ClockReach.Ok, ClockReach.Busy, ClockReach.TimedOut, ClockReach.Unreachable };
            foreach (ClockReach want in order)
            {
                ClockReading r = readings.FirstOrDefault(x => x.Info.Reach == want);
                if (r == null) continue;
                if (want == ClockReach.Ok && r.Problem == null) r.Problem = ZkClock.Plain.Strange; // connected, but no variant read the tables
                return r;
            }
            var none = new ClockReading();
            none.Info.Address = address;
            none.Info.Port = port;
            none.Info.Reach = cancelled ? ClockReach.TimedOut : ClockReach.Unreachable;
            none.Problem = cancelled ? ZkClock.Plain.TimedOut : ZkClock.Plain.Unreachable;
            none.SourceKey = "ip:" + address;
            return none;
        }

        /// <summary>One word for the report.</summary>
        public static string Describe(ZkClock.Visit v, bool identifyOnly)
        {
            ClockReading r = v.Reading;
            switch (r.Info.Reach)
            {
                case ClockReach.Ok:
                    if (v.OutOfTime) return "timed_out";
                    if (v.ReadFailed) return v.SetRefused ? "command_set_refused" : "interrupted (" + v.Heard.ToString().ToLowerInvariant() + ")";
                    if (!identifyOnly && r.Info.UserCount.GetValueOrDefault() > 0 && r.Users.Count == 0) return "no_users_returned";
                    return "ok" + (identifyOnly ? string.Empty : " (" + v.UsedSet.ToString().ToLowerInvariant() + ")");
                case ClockReach.Unreachable: return v.Heard == ZkClock.Heard.Closed ? "refused" : "unreachable";
                case ClockReach.Busy: return v.Heard == ZkClock.Heard.Closed ? "closed" : "silent";
                case ClockReach.NeedsCode: return "needs_code";
                case ClockReach.Strange: return v.Heard == ZkClock.Heard.Partial ? "half_answer" : v.Heard == ZkClock.Heard.Garbage ? "garbage" : "strange";
                case ClockReach.TimedOut: return v.Heard == ZkClock.Heard.Cancelled ? "cancelled" : "timed_out";
                default: return r.Info.Reach.ToString().ToLowerInvariant();
            }
        }
    }
}
