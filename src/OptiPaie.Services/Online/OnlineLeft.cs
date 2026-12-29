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
            if (rows == null) return null;
            ISet<long> fresh = NewEmployees(rows);
            return rows.All(r => Allowed(r, fresh)) ? rows : null;
        }

        /// <summary>1.66.2: the employees created on his PC in this list (their number there is only temporary).</summary>
        private static ISet<long> NewEmployees(IEnumerable<JObject> rows) =>
            new HashSet<long>(rows.Where(r => (string)r["_"] == "Employees").Select(r => (long)r["Id"]));

        /// <summary>The tables that come with a new employee (form or import) and nothing else.</summary>
        private static readonly string[] WithEmployee = { "EmploymentContracts", "EmployeeContractKinds", "LeaveOpeningBalances", "EmployeeElements" };

        private static bool Allowed(JObject r, ISet<long> fresh)
        {
            string table = (string)r["_"];
            switch (table)
            {
                case "AttendanceRecords": return true;
                case "LeaveRequests": return (int)r["Status"] == (int)LeaveStatus.Pending;
                case "Loans": return (int)r["Type"] == (int)LoanType.Advance && (int)r["Status"] == (int)LoanStatus.Active;
                case "LoanMovements": return (int)r["Kind"] == (int)LoanMovementKind.Granted;
                // 1.66.2: a new employee, and what is created WITH him: never a contract or a prime for someone who existed.
                case "Employees": return true;
                case "AppSettings": return ToCheckOf((string)r["SettingKey"]) is long who && fresh.Contains(who);
                default: return WithEmployee.Contains(table) && r["EmployeeId"] != null && fresh.Contains((long)r["EmployeeId"]);
            }
        }

        /// <summary>The employee of an « À vérifier » note, or null for any other setting.</summary>
        private static long? ToCheckOf(string key)
        {
            const string prefix = "Employee.ToCheck.";
            return key != null && key.StartsWith(prefix, StringComparison.Ordinal) && long.TryParse(key.Substring(prefix.Length), out long id) ? id : (long?)null;
        }

        public static string Id(JObject r) => (string)r["_"] == "AppSettings" ? "AppSettings:" + (string)r["SettingKey"] : (string)r["_"] + ":" + (long)r["Id"];

        /// <summary>The order the office enters a list in: the new employees first, then what belongs to them, then the rest.</summary>
        private static int Order(JObject r)
        {
            string table = (string)r["_"];
            return table == "Employees" ? 0 : WithEmployee.Contains(table) || table == "AppSettings" ? 1 : 2;
        }

        /// <summary>
        /// 1.66.2: on the office's PC, the number an employee created on the online PC finally has (the duplicate he
        /// matched, or his new record). Kept with the list, so a later list that names him finds him again.
        /// </summary>
        public static long? Final(JObject taken, long memberId) =>
            taken?["map"]?[memberId.ToString(System.Globalization.CultureInfo.InvariantCulture)] is JToken t ? (long?)t : null;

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
                if (taken["map"] == null) taken["map"] = new JObject();
                if (taken["same"] == null) taken["same"] = new JArray();
                var done = new HashSet<string>(taken["rows"].Select(x => (string)x));
                List<JObject> all = m["rows"].Cast<JObject>().ToList();
                ISet<long> fresh = NewEmployees(all);

                foreach (JObject r in all.Where(r => Allowed(r, fresh) && !done.Contains(Id(r))).OrderBy(Order)) // stable: his own order within each kind
                {
                    string no;
                    try { no = Enter(uow, user, r, fresh, taken, log); }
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
        private static string Enter(UnitOfWorkFactory uow, User user, JObject r, ISet<long> fresh, JObject taken, ILogger log)
        {
            if ((string)r["_"] == "LoanMovements" || ((int?)r["IsDeleted"] ?? 0) != 0) return null; // the advance writes its own
            if ((string)r["_"] == "Employees") return NewEmployee(uow, user, r, taken, log);
            if ((string)r["_"] == "AppSettings") return ToCheck(uow, r, taken);

            // 1.66.2: a line about an employee created on his PC: his number on this PC replaces the temporary one.
            if (r["EmployeeId"] != null && fresh.Contains((long)r["EmployeeId"]))
            {
                long member = (long)r["EmployeeId"];
                long? final = Final(taken, member);
                if (final == null) return "Employé introuvable.";
                bool same = taken["same"].Any(x => (long)x == member);
                if (same && WithEmployee.Contains((string)r["_"])) return null; // already here: his contract and file stay as the office has them
                r = (JObject)r.DeepClone();
                r["EmployeeId"] = final.Value;
                if (WithEmployee.Contains((string)r["_"])) return WithHim(uow, r);
            }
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

        // ------------------------------------------------------------------ 1.66.2: an employee created on his PC

        /// <summary>
        /// A new employee from the online PC. Already here (same social security number, or same name and birth date):
        /// not created twice, and what he entered for him goes on the office's record. Otherwise created through the
        /// same check and journal as the office's own form. Either way his number on this PC is noted with the list.
        /// </summary>
        private static string NewEmployee(UnitOfWorkFactory uow, User user, JObject r, JObject taken, ILogger log)
        {
            long member = (long)r["Id"];
            var e = r.ToObject<Employee>();
            e.Id = 0;
            e.CreatedAtUtc = default(DateTime);
            AccessPolicy.Require(new As(user), Permission.EditEmployees);
            using (IUnitOfWork w = uow.Create())
            {
                if (!w.Companies.ExistsById(e.CompanyId)) return "Entreprise introuvable.";
                Employee same = Same(w, e);
                if (same != null)
                {
                    taken["map"][Num(member)] = same.Id;
                    ((JArray)taken["same"]).Add(member);
                    return "Déjà présent au bureau (même n° de sécurité sociale, ou même nom, prénom et date de naissance) : non créé une deuxième fois. Ce qui a été saisi pour lui est rattaché à sa fiche.";
                }
            }
            var journal = new AuditService(uow, log) { ActorProvider = () => user.Username, CompanyProvider = () => e.CompanyId };
            var held = new DeferredAuditSink(journal);
            Result<long> made;
            using (IUnitOfWork w = uow.Create())
                made = EmployeeCreation.InsertValidated(w, e, new Validation.EmployeeValidator(), held, arabicNameStandsIn: true);
            if (made.IsFailure) return made.Error;
            held.Flush();
            taken["map"][Num(member)] = made.Value;
            return null;
        }

        private static string Num(long id) => id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The same person on the office's PC: the social security number first, then name + first name + birth date.</summary>
        private static Employee Same(IUnitOfWork w, Employee e)
        {
            List<Employee> all = w.Employees.GetByCompany(e.CompanyId, includeInactive: true).Where(x => !x.IsDeleted).ToList();
            string nss = ImportExport.EmployeeImportExportService.NssDigits(e);
            if (nss.Length > 0)
            {
                Employee byNss = all.FirstOrDefault(x => ImportExport.EmployeeImportExportService.NssDigits(x) == nss);
                if (byNss != null) return byNss;
            }
            string birth = ImportExport.EmployeeImportExportService.BirthKey(e);
            return birth == null ? null : all.FirstOrDefault(x => ImportExport.EmployeeImportExportService.BirthKey(x) == birth);
        }

        /// <summary>What was created with him (contract, « sans contrat », leave balance, standing prime), on his final number.</summary>
        private static string WithHim(UnitOfWorkFactory uow, JObject r)
        {
            using (IUnitOfWork w = uow.Create())
            {
                switch ((string)r["_"])
                {
                    case "EmploymentContracts":
                        var c = r.ToObject<EmploymentContract>();
                        c.Id = 0;
                        if (w.Contracts.GetByEmployee(c.EmployeeId).Any()) return null; // created once
                        w.Contracts.Insert(c);
                        return null;
                    case "EmployeeContractKinds":
                        var k = r.ToObject<EmployeeContractKind>();
                        k.Id = 0;
                        w.Employees.InsertContractKind(k);
                        return null;
                    case "LeaveOpeningBalances":
                        var o = r.ToObject<LeaveOpeningBalance>();
                        o.Id = 0;
                        w.LeaveExtras.UpsertOpening(o);
                        return null;
                    default:
                        var x = r.ToObject<EmployeeElement>();
                        x.Id = 0;
                        w.EmployeeElements.Insert(x);
                        return null;
                }
            }
        }

        /// <summary>His « À vérifier » note, on his final number (nothing for a person who was already here).</summary>
        private static string ToCheck(UnitOfWorkFactory uow, JObject r, JObject taken)
        {
            const string prefix = "Employee.ToCheck.";
            long member = long.Parse(((string)r["SettingKey"]).Substring(prefix.Length), System.Globalization.CultureInfo.InvariantCulture);
            long? final = Final(taken, member);
            if (final == null || taken["same"].Any(x => (long)x == member)) return null;
            using (IUnitOfWork w = uow.Create()) w.AppSettings.Upsert(EmployeeToCheck.Key(final.Value), (string)r["SettingValue"]);
            return null;
        }
    }
}
