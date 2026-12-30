using System;
using System.Data.SQLite;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using OptiPaie.Core.Online;
using OptiPaie.Data.Context;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>Who may calculate and close one month (the lease), as this PC knows it.</summary>
    public sealed class LeaseLine
    {
        public long CompanyId { get; set; }
        public int Year { get; set; }
        public int Month { get; set; }
        /// <summary>« office », or the online user's PC id.</summary>
        public string Holder { get; set; } = MonthLeases.Office;
        public string HolderName { get; set; }
        public DateTime? UntilUtc { get; set; }
        public bool Office => Holder == MonthLeases.Office;
    }

    /// <summary>
    /// 1.68.0: the month LEASE. Calculating, closing and writing the payslips of a month is done on one PC at a time, so two
    /// people can never each produce a different payroll for the same month while neither sees the other.
    /// The administrator's PC holds every month unless he hands one over (« Confier ce mois »). The PC that holds it works
    /// on that month even offline; any other PC is refused with a sentence naming the holder. A lease has an end, can be
    /// given back, and the administrator can always take it back (« Reprendre »).
    /// The server keeps the true holder; each PC keeps the last answer it saw (table SyncLeases), so the check works offline.
    /// </summary>
    public sealed class MonthLeases
    {
        public const string Office = "office";

        private readonly SqliteConnectionFactory _db;
        private readonly ISyncRelay _relay;
        private string _me;

        public MonthLeases(SqliteConnectionFactory db, ISyncRelay relay, string me)
        {
            _db = db;
            _relay = relay;
            _me = me;
        }

        /// <summary>Who this PC is for the server (« office », or the online user's number). Learnt late on an older join.</summary>
        public string Me { get => _me; set => _me = value; }

        public Func<DateTime> Clock { get; set; } = () => DateTime.UtcNow;

        /// <summary>1.69.1: the administrator handed a month over or took it back (company, year, month): his online users are told.</summary>
        public event Action<long, int, int> Moved;

        public static string Period(long company, int year, int month) =>
            company.ToString(CultureInfo.InvariantCulture) + ":" + year.ToString("0000", CultureInfo.InvariantCulture) + "-" + month.ToString("00", CultureInfo.InvariantCulture);

        // ------------------------------------------------------------------ offline: the check made at each save

        /// <summary>Null = this PC may write this month's payroll. Otherwise the refusal, naming who holds it.</summary>
        public SectionBusyException Check(long company, int year, int month)
        {
            LeaseLine l = Local(company, year, month);
            if (l.Holder == _me)
            {
                // The administrator writes a month whose lease ended: it is his again, for good (a late payroll of that
                // month from the other PC is then refused when it arrives).
                if (_me == Office) Keep(l);
                return null;
            }
            return new SectionBusyException(SectionBusyReason.MonthLease, l.Office ? "le PC de l'administrateur" : (l.HolderName ?? l.Holder));
        }

        /// <summary>The holder as this PC last saw it. Ended or missing = the administrator's PC.</summary>
        public LeaseLine Local(long company, int year, int month)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Holder, HolderName, UntilUtc FROM SyncLeases WHERE CompanyId=@c AND PeriodYear=@y AND PeriodMonth=@m";
                q.Parameters.AddWithValue("@c", company);
                q.Parameters.AddWithValue("@y", year);
                q.Parameters.AddWithValue("@m", month);
                using (SQLiteDataReader r = q.ExecuteReader())
                {
                    var line = new LeaseLine { CompanyId = company, Year = year, Month = month };
                    if (!r.Read()) return line;
                    DateTime until = DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                    if (until <= Clock()) return line; // ended: back to the administrator
                    line.Holder = r.GetString(0);
                    line.HolderName = r.IsDBNull(1) ? null : r.GetString(1);
                    line.UntilUtc = until;
                    return line;
                }
            }
        }

        // ------------------------------------------------------------------ online: asking the server

        /// <summary>Reads the holder from the server and keeps the answer here.</summary>
        public Task<LeaseLine> Refresh(long company, int year, int month, CancellationToken ct = default(CancellationToken)) =>
            Ask(company, year, month, new JObject { ["act"] = "show" }, ct);

        /// <summary>Administrator: hands the month to one online user, for so many hours.</summary>
        public async Task<LeaseLine> Give(long company, int year, int month, string memberId, string memberName, int hours, CancellationToken ct = default(CancellationToken))
        {
            LeaseLine l = await Ask(company, year, month, new JObject { ["act"] = "give", ["to"] = memberId, ["name"] = memberName, ["hours"] = hours }, ct).ConfigureAwait(false);
            Moved?.Invoke(company, year, month);
            return l;
        }

        /// <summary>
        /// Administrator: takes the month back. Written here first, so it holds at once even with no internet: a payroll
        /// of that month made elsewhere afterwards is refused when it arrives (one payroll per month, always).
        /// </summary>
        public async Task<LeaseLine> TakeBack(long company, int year, int month, CancellationToken ct = default(CancellationToken))
        {
            Keep(new LeaseLine { CompanyId = company, Year = year, Month = month });
            try
            {
                LeaseLine l = await Ask(company, year, month, new JObject { ["act"] = "take" }, ct).ConfigureAwait(false);
                Moved?.Invoke(company, year, month);
                return l;
            }
            catch (Exception ex) when (!(ex is OperationCanceledException)) { return Local(company, year, month); }
        }

        /// <summary>Online user: renews the month he holds (another 72 hours).</summary>
        public Task<LeaseLine> Renew(long company, int year, int month, CancellationToken ct = default(CancellationToken)) =>
            Ask(company, year, month, new JObject { ["act"] = "take" }, ct);

        /// <summary>Online user: gives the month back to the administrator.</summary>
        public Task<LeaseLine> Release(long company, int year, int month, CancellationToken ct = default(CancellationToken)) =>
            Ask(company, year, month, new JObject { ["act"] = "release" }, ct);

        private async Task<LeaseLine> Ask(long company, int year, int month, JObject body, CancellationToken ct)
        {
            body["period"] = Period(company, year, month);
            JObject a = await _relay.Lease(body, ct).ConfigureAwait(false);
            var line = new LeaseLine
            {
                CompanyId = company, Year = year, Month = month,
                Holder = (string)a["holder"] ?? Office, HolderName = (string)a["name"],
                UntilUtc = a["until"] != null && a["until"].Type != JTokenType.Null ? (DateTime?)((DateTime)a["until"]).ToUniversalTime() : null
            };
            Keep(line);
            return line;
        }

        private void Keep(LeaseLine l)
        {
            using (SQLiteConnection c = _db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                if (l.Office || !l.UntilUtc.HasValue)
                {
                    q.CommandText = "DELETE FROM SyncLeases WHERE CompanyId=@c AND PeriodYear=@y AND PeriodMonth=@m";
                }
                else
                {
                    q.CommandText = "INSERT INTO SyncLeases (CompanyId, PeriodYear, PeriodMonth, Holder, HolderName, UntilUtc) VALUES (@c,@y,@m,@h,@n,@u) "
                        + "ON CONFLICT(CompanyId, PeriodYear, PeriodMonth) DO UPDATE SET Holder=excluded.Holder, HolderName=excluded.HolderName, UntilUtc=excluded.UntilUtc";
                    q.Parameters.AddWithValue("@h", l.Holder);
                    q.Parameters.AddWithValue("@n", (object)l.HolderName ?? DBNull.Value);
                    q.Parameters.AddWithValue("@u", l.UntilUtc.Value.ToString("o", CultureInfo.InvariantCulture));
                }
                q.Parameters.AddWithValue("@c", l.CompanyId);
                q.Parameters.AddWithValue("@y", l.Year);
                q.Parameters.AddWithValue("@m", l.Month);
                q.ExecuteNonQuery();
            }
        }

        /// <summary>
        /// At the office: the refusal code for an online user's save that writes a month's payroll he does not hold
        /// (« lease:&lt;holder&gt; »), or null. The lease must name his PC, and the save must have been made before it ended:
        /// the save's time is his PC's time corrected by the clock difference measured at his last connection, so a wrong
        /// clock does not stretch a lease. Once the administrator took the month back, nothing of that month from elsewhere is
        /// taken: one payroll per month, always.
        /// </summary>
        public static string Refusal(SQLiteConnection c, OptiPaie.Data.Sync.SyncSave save, System.Collections.Generic.IEnumerable<long[]> periods) =>
            Refusal(c, save, periods, null);

        /// <param name="sender">Who sent the save, as the server names it (the online user's number); null = the save's own PC id.</param>
        public static string Refusal(SQLiteConnection c, OptiPaie.Data.Sync.SyncSave save, System.Collections.Generic.IEnumerable<long[]> periods, string sender)
        {
            DateTime made = DateTime.TryParse(save.CreatedUtc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime t)
                ? t.ToUniversalTime().AddMilliseconds(-save.ClockOffset) : DateTime.MaxValue;
            foreach (long[] p in periods)
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT Holder, HolderName, UntilUtc FROM SyncLeases WHERE CompanyId=@c AND PeriodYear=@y AND PeriodMonth=@m";
                    q.Parameters.AddWithValue("@c", p[0]);
                    q.Parameters.AddWithValue("@y", p[1]);
                    q.Parameters.AddWithValue("@m", p[2]);
                    string holder = Office, name = null;
                    DateTime until = DateTime.MinValue;
                    using (SQLiteDataReader r = q.ExecuteReader())
                        if (r.Read())
                        {
                            holder = r.GetString(0);
                            name = r.IsDBNull(1) ? null : r.GetString(1);
                            until = DateTime.Parse(r.GetString(2), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
                        }
                    if (holder != (sender ?? save.DeviceId)) return "lease:" + (holder == Office ? "administrateur" : name ?? holder);
                    if (made > until) return "lease:fin";
                }
            return null;
        }
    }
}
