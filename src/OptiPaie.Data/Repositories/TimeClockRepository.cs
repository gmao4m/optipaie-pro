using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dapper;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>
    /// 1.57.0 — Dapper persistence for the fingerprint-clock tables (migration 0052). Dates are written as
    /// fixed-format text (« yyyy-MM-dd » / « yyyy-MM-dd HH:mm:ss ») so the UNIQUE keys compare exactly.
    /// </summary>
    internal sealed class TimeClockRepository : RepositoryBase, ITimeClockRepository
    {
        private const string DayFmt = "yyyy-MM-dd";
        private const string TimeFmt = "yyyy-MM-dd HH:mm:ss";
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public TimeClockRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        // ------------------------------------------------------------------ devices

        private sealed class DeviceRow
        {
            public long Id { get; set; }
            public long CompanyId { get; set; }
            public string Name { get; set; }
            public string Address { get; set; }
            public long Port { get; set; }
            public long Udp { get; set; }
            public long CommKey { get; set; }
            public string SerialNumber { get; set; }
            public string Model { get; set; }
            public string SourceKey { get; set; }
            public string LastReadUtc { get; set; }
            public long IsDeleted { get; set; }
            public string CreatedAtUtc { get; set; }
            public string UpdatedAtUtc { get; set; }

            public ClockDevice ToDevice() => new ClockDevice
            {
                Id = Id,
                CompanyId = CompanyId,
                Name = Name,
                Address = Address,
                Port = (int)Port,
                Udp = Udp != 0,
                CommKey = (int)CommKey,
                SerialNumber = SerialNumber,
                Model = Model,
                SourceKey = SourceKey,
                LastReadUtc = ParseTime(LastReadUtc),
                IsDeleted = IsDeleted != 0,
                CreatedAtUtc = ParseTime(CreatedAtUtc),
                UpdatedAtUtc = ParseTime(UpdatedAtUtc)
            };
        }

        public IReadOnlyList<ClockDevice> GetDevices(long companyId)
        {
            return Connection.Query<DeviceRow>(
                "SELECT * FROM TimeClockDevices WHERE CompanyId = @companyId AND IsDeleted = 0 ORDER BY Id;",
                new { companyId }, Transaction).Select(r => r.ToDevice()).ToList();
        }

        public ClockDevice GetDevice(long id)
        {
            return Connection.Query<DeviceRow>("SELECT * FROM TimeClockDevices WHERE Id = @id;", new { id }, Transaction)
                             .Select(r => r.ToDevice()).FirstOrDefault();
        }

        public long SaveDevice(ClockDevice d)
        {
            string now = DateTime.UtcNow.ToString(TimeFmt, Inv);
            var p = new
            {
                d.Id,
                d.CompanyId,
                d.Name,
                d.Address,
                d.Port,
                Udp = d.Udp ? 1 : 0,
                d.CommKey,
                d.SerialNumber,
                d.Model,
                d.SourceKey,
                LastReadUtc = d.LastReadUtc?.ToString(TimeFmt, Inv),
                Now = now
            };
            if (d.Id > 0)
            {
                Connection.Execute(
                    "UPDATE TimeClockDevices SET Name = @Name, Address = @Address, Port = @Port, Udp = @Udp, CommKey = @CommKey, " +
                    "SerialNumber = @SerialNumber, Model = @Model, SourceKey = @SourceKey, LastReadUtc = @LastReadUtc, UpdatedAtUtc = @Now " +
                    "WHERE Id = @Id;", p, Transaction);
                return d.Id;
            }
            d.Id = Connection.ExecuteScalar<long>(
                "INSERT INTO TimeClockDevices (CompanyId, Name, Address, Port, Udp, CommKey, SerialNumber, Model, SourceKey, LastReadUtc, IsDeleted, CreatedAtUtc) " +
                "VALUES (@CompanyId, @Name, @Address, @Port, @Udp, @CommKey, @SerialNumber, @Model, @SourceKey, @LastReadUtc, 0, @Now); " +
                "SELECT last_insert_rowid();", p, Transaction);
            return d.Id;
        }

        public void DeleteDevice(long id)
        {
            Connection.Execute("UPDATE TimeClockDevices SET IsDeleted = 1, UpdatedAtUtc = @now WHERE Id = @id;",
                new { id, now = DateTime.UtcNow.ToString(TimeFmt, Inv) }, Transaction);
        }

        // ------------------------------------------------------------------ links

        private sealed class LinkRow
        {
            public long Id { get; set; }
            public long CompanyId { get; set; }
            public string SourceKey { get; set; }
            public string UserNumber { get; set; }
            public string DeviceName { get; set; }
            public string Card { get; set; }
            public long? EmployeeId { get; set; }
            public long Ignored { get; set; }
            public long ByUser { get; set; }
            public long Level { get; set; }
            public string Reason { get; set; }
            public string CreatedAtUtc { get; set; }
            public string UpdatedAtUtc { get; set; }
        }

        public IReadOnlyList<ClockLink> GetLinks(long companyId)
        {
            return Connection.Query<LinkRow>("SELECT * FROM TimeClockLinks WHERE CompanyId = @companyId ORDER BY Id;", new { companyId }, Transaction)
                .Select(r => new ClockLink
                {
                    Id = r.Id,
                    CompanyId = r.CompanyId,
                    SourceKey = r.SourceKey,
                    UserNumber = r.UserNumber,
                    DeviceName = r.DeviceName,
                    Card = r.Card,
                    EmployeeId = r.EmployeeId,
                    Ignored = r.Ignored != 0,
                    ByUser = r.ByUser != 0,
                    Level = (int)r.Level,
                    Reason = r.Reason,
                    CreatedAtUtc = ParseTime(r.CreatedAtUtc),
                    UpdatedAtUtc = ParseTime(r.UpdatedAtUtc)
                }).ToList();
        }

        public void SaveLink(ClockLink l)
        {
            string now = DateTime.UtcNow.ToString(TimeFmt, Inv);
            Connection.Execute(
                "INSERT INTO TimeClockLinks (CompanyId, SourceKey, UserNumber, DeviceName, Card, EmployeeId, Ignored, ByUser, Level, Reason, CreatedAtUtc) " +
                "VALUES (@CompanyId, @SourceKey, @UserNumber, @DeviceName, @Card, @EmployeeId, @Ignored, @ByUser, @Level, @Reason, @Now) " +
                "ON CONFLICT(CompanyId, SourceKey, UserNumber) DO UPDATE SET " +
                "  DeviceName = excluded.DeviceName, Card = excluded.Card, EmployeeId = excluded.EmployeeId, Ignored = excluded.Ignored, " +
                "  ByUser = excluded.ByUser, Level = excluded.Level, Reason = excluded.Reason, UpdatedAtUtc = @Now;",
                new
                {
                    l.CompanyId,
                    SourceKey = l.SourceKey ?? string.Empty,
                    UserNumber = (l.UserNumber ?? string.Empty).Trim(),
                    l.DeviceName,
                    l.Card,
                    l.EmployeeId,
                    Ignored = l.Ignored ? 1 : 0,
                    ByUser = l.ByUser ? 1 : 0,
                    l.Level,
                    l.Reason,
                    Now = now
                }, Transaction);
        }

        public void DeleteLink(long companyId, string sourceKey, string userNumber)
        {
            Connection.Execute("DELETE FROM TimeClockLinks WHERE CompanyId = @companyId AND SourceKey = @sourceKey AND UserNumber = @userNumber;",
                new { companyId, sourceKey, userNumber = (userNumber ?? string.Empty).Trim() }, Transaction);
        }

        // ------------------------------------------------------------------ our record of punches

        public int AddPunches(long companyId, IEnumerable<StoredPunch> punches)
        {
            string now = DateTime.UtcNow.ToString(TimeFmt, Inv);
            int added = 0;
            foreach (StoredPunch p in punches ?? Enumerable.Empty<StoredPunch>())
            {
                added += Connection.Execute(
                    "INSERT OR IGNORE INTO TimeClockPunches (CompanyId, SourceKey, UserNumber, PunchTime, State, ImportedAtUtc) " +
                    "VALUES (@companyId, @SourceKey, @UserNumber, @PunchTime, @State, @now);",
                    new { companyId, p.SourceKey, UserNumber = (p.UserNumber ?? string.Empty).Trim(), PunchTime = p.Time.ToString(TimeFmt, Inv), p.State, now },
                    Transaction);
            }
            return added;
        }

        private sealed class PunchRow
        {
            public string SourceKey { get; set; }
            public string UserNumber { get; set; }
            public string PunchTime { get; set; }
            public long State { get; set; }
        }

        public IReadOnlyList<StoredPunch> GetPunches(long companyId, DateTime fromInclusive, DateTime toExclusive)
        {
            return Connection.Query<PunchRow>(
                    "SELECT SourceKey, UserNumber, PunchTime, State FROM TimeClockPunches " +
                    "WHERE CompanyId = @companyId AND PunchTime >= @from AND PunchTime < @to ORDER BY PunchTime;",
                    new { companyId, from = fromInclusive.ToString(TimeFmt, Inv), to = toExclusive.ToString(TimeFmt, Inv) }, Transaction)
                .Select(r => new StoredPunch { SourceKey = r.SourceKey, UserNumber = r.UserNumber, Time = ParseTime(r.PunchTime) ?? DateTime.MinValue, State = (int)r.State })
                .ToList();
        }

        public DateTime? FirstPunch(long companyId, string sourceKey)
        {
            string s = Connection.ExecuteScalar<string>(
                "SELECT MIN(PunchTime) FROM TimeClockPunches WHERE CompanyId = @companyId AND SourceKey = @sourceKey;",
                new { companyId, sourceKey }, Transaction);
            return ParseTime(s);
        }

        public DateTime? LastPunch(long companyId, string sourceKey)
        {
            string s = Connection.ExecuteScalar<string>(
                "SELECT MAX(PunchTime) FROM TimeClockPunches WHERE CompanyId = @companyId AND SourceKey = @sourceKey;",
                new { companyId, sourceKey }, Transaction);
            return ParseTime(s);
        }

        public int CountPunches(long companyId)
        {
            return Connection.ExecuteScalar<int>("SELECT COUNT(*) FROM TimeClockPunches WHERE CompanyId = @companyId;", new { companyId }, Transaction);
        }

        // ------------------------------------------------------------------ written days

        private sealed class DayRow
        {
            public long EmployeeId { get; set; }
            public string WorkDate { get; set; }
            public string Fingerprint { get; set; }
        }

        public IReadOnlyList<WrittenDay> GetWrittenDays(IEnumerable<long> employeeIds, DateTime from, DateTime to)
        {
            long[] ids = (employeeIds ?? Enumerable.Empty<long>()).Distinct().ToArray();
            if (ids.Length == 0) return new List<WrittenDay>();
            return Connection.Query<DayRow>(
                    "SELECT EmployeeId, WorkDate, Fingerprint FROM TimeClockDays WHERE EmployeeId IN @ids AND WorkDate >= @from AND WorkDate <= @to;",
                    new { ids, from = from.ToString(DayFmt, Inv), to = to.ToString(DayFmt, Inv) }, Transaction)
                .Select(r => new WrittenDay
                {
                    EmployeeId = r.EmployeeId,
                    WorkDate = DateTime.ParseExact(r.WorkDate, DayFmt, Inv),
                    Fingerprint = r.Fingerprint
                }).ToList();
        }

        public void SaveWrittenDay(WrittenDay d)
        {
            Connection.Execute(
                "INSERT INTO TimeClockDays (EmployeeId, WorkDate, Fingerprint, WrittenAtUtc) VALUES (@EmployeeId, @WorkDate, @Fingerprint, @now) " +
                "ON CONFLICT(EmployeeId, WorkDate) DO UPDATE SET Fingerprint = excluded.Fingerprint, WrittenAtUtc = excluded.WrittenAtUtc;",
                new { d.EmployeeId, WorkDate = d.WorkDate.ToString(DayFmt, Inv), d.Fingerprint, now = DateTime.UtcNow.ToString(TimeFmt, Inv) },
                Transaction);
        }

        private static DateTime? ParseTime(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            DateTime t;
            return DateTime.TryParse(s, Inv, DateTimeStyles.None, out t) ? t : (DateTime?)null;
        }
    }
}
