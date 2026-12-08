using System.Collections.Generic;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>1.58.0 — what a network search found, with its technical report.</summary>
    public sealed class SearchOutcome
    {
        public List<ClockInfo> Found { get; set; } = new List<ClockInfo>();
        public DeviceReport Report { get; set; }
        /// <summary>A plain sentence when the search itself had to be abandoned (never an error code).</summary>
        public string Problem { get; set; }
    }

    /// <summary>1.58.0 — the result of a call that reads nothing (the clock button), with its technical report.</summary>
    public sealed class ClockCallOutcome
    {
        public Result Result { get; set; }
        public DeviceReport Report { get; set; }
    }
}
