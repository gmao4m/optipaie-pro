using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;

namespace OptiPaie.Services.Online
{
    /// <summary>
    /// What an online user may enter while the administrator's program is closed (1.54.0): new attendance days, new
    /// leave requests, new advances. Nothing that changes an existing record. The administrator's PC enters them
    /// later through the same services as its own screens, so every rule and every ledger line is the usual one.
    /// </summary>
    internal static class OnlineLeft
    {
        private sealed class Keep : IReplicaGate
        {
            public readonly List<byte[]> Saves = new List<byte[]>();
            public void Submit(byte[] changes) => Saves.Add(changes);
        }

        private sealed class As : IAccessContext
        {
            public As(User u) { CurrentRole = u.Role; CurrentUserId = u.Id; }
            public bool IsEnforced => true;
            public UserRole CurrentRole { get; }
            public bool IsOwner => false;
            public long? CurrentUserId { get; }
        }

        public static string Key(long userId) => "Online.Taken." + userId;

        /// <summary>The new rows of these changes, or null when they are not only additions he may leave.</summary>
        public static List<JObject> Rows(SQLiteConnection c, byte[] changes)
        {
            List<JObject> rows = ReplicaChanges.Added(c, changes);
            return rows != null && rows.All(Allowed) ? rows : null;
        }

        private static bool Allowed(JObject r)
        {
            switch ((string)r["_"])
            {
                case "AttendanceRecords": return true;
                case "LeaveRequests": return (int)r["Status"] == (int)LeaveStatus.Pending;
                case "Loans": return (int)r["Type"] == (int)LoanType.Advance && (int)r["Status"] == (int)LoanStatus.Active;
                case "LoanMovements": return (int)r["Kind"] == (int)LoanMovementKind.Granted;
                default: return false;
            }
        }

        public static string Id(JObject r) => (string)r["_"] + ":" + (long)r["Id"];

        /// <summary>
        /// Enters the list on the administrator's data: all in one piece, each line once, whatever happens in between.
        /// The work is done on a copy and only its result is written, with the note of what was taken. False = try again.
        /// </summary>
        public static bool Take(SqliteConnectionFactory db, string folder, User user, JObject m, ILogger log)
        {
            string path = Path.Combine(folder, "copy-left-" + Guid.NewGuid().ToString("N") + ".db");
            var copy = new SqliteConnectionFactory(path);
            var keep = new Keep();
            try
            {
                using (SQLiteConnection from = db.CreateOpenConnection())
                using (var to = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=False;"))
                {
                    to.Open();
                    from.BackupDatabase(to, "main", "main", -1, null, 0);
                }
                copy.ReplicaGate = keep;
                var uow = new UnitOfWorkFactory(copy);

                JObject taken;
                using (IUnitOfWork w = uow.Create())
                {
                    string was = w.AppSettings.Get(Key(user.Id))?.SettingValue;
                    taken = string.IsNullOrEmpty(was) ? null : JObject.Parse(was);
                }
                long list = (long)m["list"];
                if (taken != null && list < (long)taken["list"]) return true; // an old list, sent again
                if (taken == null || list > (long)taken["list"]) taken = new JObject { ["list"] = list, ["rows"] = new JArray(), ["no"] = new JObject() };
                var done = new HashSet<string>(taken["rows"].Select(x => (string)x));

                foreach (JObject r in m["rows"].Cast<JObject>().Where(r => Allowed(r) && !done.Contains(Id(r))))
                {
                    string no;
                    try { no = Enter(uow, user, r, log); }
                    catch (AccessDeniedException) { no = "Permission retirée."; }
                    ((JArray)taken["rows"]).Add(Id(r));
                    if (no != null) taken["no"][Id(r)] = no;
                }
                using (IUnitOfWork w = uow.Create()) w.AppSettings.Upsert(Key(user.Id), taken.ToString(Formatting.None));

                using (SQLiteConnection c = db.CreateOpenConnection())
                    return ReplicaChanges.Apply(c, ReplicaChanges.Combine(c, keep.Saves));
            }
            finally
            {
                using (var c = new SQLiteConnection(copy.ConnectionString)) SQLiteConnection.ClearPool(c);
                foreach (string p in new[] { path, path + "-wal", path + "-shm" }) try { File.Delete(p); } catch (IOException) { }
            }
        }

        /// <summary>Null = entered. Otherwise the reason in the program's own words.</summary>
        private static string Enter(UnitOfWorkFactory uow, User user, JObject r, ILogger log)
        {
            if ((string)r["_"] == "LoanMovements" || ((int?)r["IsDeleted"] ?? 0) != 0) return null; // the advance writes its own
            long company;
            using (IUnitOfWork w = uow.Create())
            {
                Employee e = w.Employees.GetById((long)r["EmployeeId"]);
                if (e == null || e.IsDeleted) return "Employé introuvable.";
                company = e.CompanyId;
            }
            var access = new As(user);
            var audit = new AuditService(uow, log) { ActorProvider = () => user.Username, CompanyProvider = () => company };
            switch ((string)r["_"])
            {
                case "AttendanceRecords":
                    AccessPolicy.Require(access, Permission.ManageAttendance);
                    var day = r.ToObject<AttendanceRecord>();
                    using (IUnitOfWork w = uow.Create())
                    {
                        AttendanceRecord now = w.Attendance.GetByEmployeeAndDate(day.EmployeeId, day.WorkDate);
                        if (now != null) return now.Status == day.Status ? null : "Ce jour a déjà été saisi au bureau.";
                        day.Id = 0;
                        w.Attendance.Insert(day);
                    }
                    return null;
                case "LeaveRequests":
                    var leave = r.ToObject<LeaveRequest>();
                    leave.Id = 0;
                    Result<long> l = new LeaveService(uow, access) { Audit = audit }.Save(leave);
                    return l.IsSuccess ? null : l.Error;
                default:
                    var loan = r.ToObject<Loan>();
                    loan.Id = 0;
                    Result<long> a = new LoanService(uow, access) { Audit = audit }.Save(loan);
                    return a.IsSuccess ? null : a.Error;
            }
        }
    }
}
