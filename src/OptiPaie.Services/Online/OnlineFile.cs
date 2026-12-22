using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Security;

namespace OptiPaie.Services.Online
{
    /// <summary>One online user, as the administrator's PC knows him.</summary>
    public sealed class OnlineUser
    {
        public long UserId { get; set; }
        public string MemberId { get; set; }
        public string Code { get; set; }
        public string Pc { get; set; }
        /// <summary>The PC that asked to join and was not answered yet.</summary>
        public string Asking { get; set; }
        public DateTime? LastSeenUtc { get; set; }
        /// <summary>The PC he was allowed on.</summary>
        public string Device { get; set; }
        /// <summary>The last message taken from the mailbox.</summary>
        public long LastMail { get; set; }
        /// <summary>1.62.0: the reset stamp of the password whose check was last sent to him (a newer one sends a whole copy).</summary>
        public string GivenStamp { get; set; }

        // Only while the program runs.
        internal OnlineCode Key;
        internal long LastMessage;
        internal bool Here;             // connected right now: only then can he hold a section
        internal long Rev;              // the version of the data he has
        internal long Sent;             // the version last sent to him
        internal DateTime SentAt;
        internal long MustHave;         // the version he needs before his first save in a section (-1 = not known yet)
        internal bool NeedsCopy;
        internal DateTime CopySent;
        internal long Uploaded;         // the version of the last whole copy
        internal UserRole Role;
        internal string Asked;          // the request the administrator has on his screen
        internal bool Outside;          // 1.55.0: beyond the number of users of the key, told so; waits for a place
    }

    /// <summary>The administrator's PC: which workspace, and its online users. Encrypted for this Windows account.</summary>
    public sealed class HostFile
    {
        public string WorkspaceId { get; set; }
        public string Secret { get; set; }
        public List<OnlineUser> Users { get; set; } = new List<OnlineUser>();

        /// <summary>1.55.0: how many online users the key allows (this PC is never counted), and until when (UTC).</summary>
        public int? Seats { get; set; }
        public DateTime? UntilUtc { get; set; }

        /// <summary>1.66.0: how many of the places end on that day (every key has its own date); null = a server that does not say: all.</summary>
        public int? Ending { get; set; }
    }

    /// <summary>The online user's PC. Encrypted for this Windows account.</summary>
    public sealed class MemberFile
    {
        public string Code { get; set; }
        public long UserId { get; set; }
        public long Rev { get; set; }
        public long AuditTop { get; set; }
        public DateTime AsOfUtc { get; set; }
        public int? MaxCompanies { get; set; }

        /// <summary>What he entered while the administrator's program was closed: the row changes, still waiting for it.</summary>
        public string Left { get; set; }
        public long LeftList { get; set; }
        /// <summary>The server may hold another list than <see cref="Left"/> (the connection was cut): it is sent again.</summary>
        public bool LeftAgain { get; set; }

        /// <summary>1.61.1: his own password for this PC (salted PBKDF2-SHA256). Only here: the administrator never sees it.</summary>
        public string PwdSalt { get; set; }
        public string PwdHash { get; set; }
        /// <summary>The office's reset stamp when he chose it: a newer one with « à changer » means the administrator reset it.</summary>
        public string PwdStamp { get; set; }

        /// <summary>
        /// 1.62.0: what checks the username and password the administrator gave him (the office's salt and hash, never the
        /// password). Used at his first sign-in on this PC (and after a reset); the salt and hash are removed once he chose his own.
        /// </summary>
        public string GivenUser { get; set; }
        public string GivenSalt { get; set; }
        public string GivenHash { get; set; }

        /// <summary>1.68.0: his number on the server (the month lease names it). Learnt at the join, or at the next check for an older join.</summary>
        public string MemberId { get; set; }
    }

    /// <summary>The two small files of the option. They are never in the database: the database is copied to the users.</summary>
    public static class OnlineFile
    {
        public static string Folder(string dataDirectory) => Path.Combine(dataDirectory, "online");
        public static string Host(string dataDirectory) => Path.Combine(Folder(dataDirectory), "host.dat");
        public static string Member(string dataDirectory) => Path.Combine(Folder(dataDirectory), "member.dat");

        /// <summary>The online user's copy lives apart from anything already on his PC.</summary>
        public static string MemberData(string dataDirectory) => Path.Combine(Folder(dataDirectory), "data");

        public static T Read<T>(string path, ILocalCipher cipher) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                string json = cipher.Unprotect(File.ReadAllText(path));
                return json == null ? null : JsonConvert.DeserializeObject<T>(json);
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static void Write(string path, object value, ILocalCipher cipher)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string text = cipher.Protect(JsonConvert.SerializeObject(value));
            if (text == null) throw new IOException("This PC could not protect the online file.");
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, text);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
    }

    /// <summary>Who may write which table: the existing permissions, checked by the administrator's PC before it accepts a save.</summary>
    internal static class TableRights
    {
        private static readonly Dictionary<string, Permission[]> Map = new Dictionary<string, Permission[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Companies"] = new[] { Permission.ManageCompanies },
            ["LegalParameters"] = new[] { Permission.ManageSettings },
            ["PayPeriodRules"] = new[] { Permission.ManageSettings }, // 1.67.0: « Période de paie »
            ["Users"] = new[] { Permission.ManageUsers },
            ["AppSettings"] = new[] { Permission.ManageSettings, Permission.ManageLeave, Permission.ManageLoans, Permission.ManageAttendance, Permission.RunPayroll },
            ["Departments"] = new[] { Permission.EditEmployees },
            ["Employees"] = new[] { Permission.EditEmployees, Permission.ManageRecruitment, Permission.ManageContracts, Permission.RunPayroll },
            ["EmploymentContracts"] = new[] { Permission.ManageContracts, Permission.EditEmployees, Permission.ManageRecruitment, Permission.RunPayroll },
            ["EmployeeContractKinds"] = new[] { Permission.EditEmployees }, // 1.63.0: avec / sans contrat
            ["EmployeeElements"] = new[] { Permission.ManagePayrollElements, Permission.EditEmployees, Permission.ManagePerformance },
            ["PayrollElements"] = new[] { Permission.ManagePayrollElements },
            ["PayrollRuns"] = new[] { Permission.RunPayroll },
            ["Payslips"] = new[] { Permission.RunPayroll },
            ["PayrollDetails"] = new[] { Permission.RunPayroll },
            ["PayslipLeaveDays"] = new[] { Permission.RunPayroll },
            ["ArchiveDocuments"] = new[] { Permission.RunPayroll },
            ["Loans"] = new[] { Permission.ManageLoans, Permission.RunPayroll },
            ["LoanRepayments"] = new[] { Permission.ManageLoans, Permission.RunPayroll },
            ["LoanMovements"] = new[] { Permission.ManageLoans, Permission.RunPayroll },
            ["AttendanceRecords"] = new[] { Permission.ManageAttendance, Permission.ManageLeave },
            ["CompanyWorkCalendar"] = new[] { Permission.ManageAttendance },
            ["TimeClockDevices"] = new[] { Permission.ManageAttendance },
            ["TimeClockLinks"] = new[] { Permission.ManageAttendance },
            ["TimeClockPunches"] = new[] { Permission.ManageAttendance },
            ["TimeClockDays"] = new[] { Permission.ManageAttendance },
            ["Holidays"] = new[] { Permission.ManageLeave },
            ["LeaveTypes"] = new[] { Permission.ManageLeave },
            ["LeaveRequests"] = new[] { Permission.ManageLeave },
            ["LeaveOpeningBalances"] = new[] { Permission.ManageLeave, Permission.EditEmployees },
            ["WorkCertificates"] = new[] { Permission.ManageCertificates },
            ["Assets"] = new[] { Permission.ManageAssets },
            ["AssetAssignments"] = new[] { Permission.ManageAssets },
            ["TrainingSessions"] = new[] { Permission.ManageTraining },
            ["TrainingParticipants"] = new[] { Permission.ManageTraining },
            ["Candidates"] = new[] { Permission.ManageRecruitment },
            ["CandidateAttachments"] = new[] { Permission.ManageRecruitment },
            ["Interviews"] = new[] { Permission.ManageRecruitment },
            ["JobPostings"] = new[] { Permission.ManageRecruitment }
        };

        public static bool Allows(UserRole role, string table)
        {
            if (role == UserRole.Admin) return true;
            if (table.StartsWith("Performance") || table.StartsWith("Eval") || table == "BehaviorLogs")
                return AccessPolicy.IsAllowed(role, Permission.ManagePerformance);
            return Map.TryGetValue(table, out Permission[] any) && Array.Exists(any, p => AccessPolicy.IsAllowed(role, p));
        }
    }
}
