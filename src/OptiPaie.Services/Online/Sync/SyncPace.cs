using System;
using System.Threading;
using System.Threading.Tasks;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>
    /// 1.68.0: how long a PC gathers saves before one exchange. A clerk typing a day of attendance saves every second or
    /// two; one exchange for the whole burst costs the same server calls as one save. The exchange leaves after
    /// <see cref="QuietMs"/> without a new save, and never later than <see cref="MaxMs"/> after the first one.
    /// « Renvoyer » leaves at once.
    /// </summary>
    public static class SyncPace
    {
        public static int QuietMs = 3000;
        public static int MaxMs = 10000;

        /// <summary>Waits while saves keep coming (each one releases <paramref name="ring"/>), then empties the signal.</summary>
        public static async Task Gather(SemaphoreSlim ring, Func<bool> now, CancellationToken ct)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(MaxMs);
            while (!now() && DateTime.UtcNow < end)
            {
                int wait = (int)Math.Min(QuietMs, Math.Max(0, (end - DateTime.UtcNow).TotalMilliseconds));
                if (!await ring.WaitAsync(wait, ct).ConfigureAwait(false)) break; // quiet: it leaves
            }
            while (ring.Wait(0)) { }
        }
    }
}
