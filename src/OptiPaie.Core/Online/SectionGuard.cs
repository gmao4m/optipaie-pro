using System;
using OptiPaie.Core.Security;

namespace OptiPaie.Core.Online
{
    /// <summary>
    /// The one place a save is stopped because somebody else is in the same section (1.54.0).
    /// <see cref="AccessPolicy.Require"/> calls <see cref="Check"/> before every guarded write. With no
    /// online user (the default, and every install that never turns the option on) <see cref="BeforeWrite"/>
    /// is null and nothing happens.
    /// </summary>
    public static class SectionGuard
    {
        /// <summary>Throws <see cref="SectionBusyException"/> when the section may not be written now. Null = option off.</summary>
        public static Action<string> BeforeWrite;

        /// <summary>True on an online user's PC: reading never writes there, not even a default list.</summary>
        public static bool OnlineCopy;

        public static void Check(Permission permission)
        {
            Action<string> check = BeforeWrite;
            if (check == null) return;

            string section = SectionOf(permission);
            if (section != null) check(section);
        }

        /// <summary>The section a write permission belongs to (the navigation keys), or null for a read permission.</summary>
        public static string SectionOf(Permission permission)
        {
            switch (permission)
            {
                case Permission.ManageCompanies: return "companies";
                case Permission.ManageSettings: return "settings";
                case Permission.ManageUsers: return "users";
                case Permission.EditEmployees: return "employees";
                case Permission.ManageLeave: return "leave";
                case Permission.ManageContracts: return "contracts";
                case Permission.ManagePerformance: return "performance";
                case Permission.ManageTraining: return "training";
                case Permission.ManageAssets: return "assets";
                case Permission.ManageCertificates: return "work_certificate";
                case Permission.ManageRecruitment: return "ats";
                case Permission.RunPayroll: return "payroll";
                case Permission.ManagePayrollElements: return "payroll";
                case Permission.ManageCnas: return "cnas";
                case Permission.ManageLoans: return "loans";
                case Permission.ManageAttendance: return "attendance";
                default: return null; // ViewSalary, RestoreDatabase: not a section save
            }
        }

        /// <summary>The sections the month run holds while it calculates (attendance, leave, advances).</summary>
        public static readonly string[] MonthRunSections = { "attendance", "leave", "loans" };

        /// <summary>
        /// The sections where an online user may ADD while the administrator's program is closed: what he adds waits on
        /// his PC and is entered at the office when it opens. 1.66.2: new employees too (the form and the Excel import),
        /// with the contract created with them. Changing an existing record still needs the office.
        /// </summary>
        public static readonly string[] WaitSections = { "attendance", "leave", "loans", "employees", "contracts" };

        /// <summary>Takes the short exclusive hold for « Traiter tout le mois ». Null = option off.</summary>
        public static Func<IMonthRunHold> BeginMonthRun;

        /// <summary>
        /// 1.68.0: may this PC calculate and close this month (company, year, month)? Null = yes. Otherwise the refusal,
        /// naming the PC that holds the month (the month lease). Unset = yes (the online option is off).
        /// </summary>
        public static Func<long, int, int, SectionBusyException> MonthAllowed;
    }

    /// <summary>The seconds during which the month run owns attendance, leave and advances. Disposing releases them.</summary>
    public interface IMonthRunHold : IDisposable
    {
        /// <summary>The run is finished. On an online user's PC this is where the whole month is accepted or refused, in one piece.</summary>
        void Complete();
    }

    public enum SectionBusyReason
    {
        /// <summary>Another person is in the section.</summary>
        OtherUser,
        /// <summary>The month run is calculating: a few seconds.</summary>
        PayrollRunning,
        /// <summary>An online user without a connection to the administrator's PC.</summary>
        NoConnection,
        /// <summary>The data changed a moment ago and was just refreshed: save again.</summary>
        DataRefreshed,
        /// <summary>The administrator's PC refused the save (permission).</summary>
        Refused,
        /// <summary>The connection was cut while saving: the save may or may not have arrived.</summary>
        Unknown,
        /// <summary>The administrator's program is closed: adding waits for it, changing does not.</summary>
        AddOnly,
        /// <summary>The two PCs do not run the same version of the program.</summary>
        OtherVersion,
        /// <summary>1.55.0: the company's online subscription ended. He reads and prints until it is renewed.</summary>
        Ended,
        /// <summary>1.55.0: it was renewed for fewer users and his place is not in it.</summary>
        NoPlace,
        /// <summary>1.68.0: the month's payroll is in the hands of another PC (named).</summary>
        MonthLease,
        /// <summary>1.68.0: the list of users changes only with the administrator's PC on the line.</summary>
        UsersOnline
    }

    /// <summary>A save that did not happen, with the plain reason. Never an error: nothing was written.</summary>
    public sealed class SectionBusyException : Exception
    {
        public SectionBusyException(SectionBusyReason reason, string userName = null)
            : base(Describe != null ? Describe(reason, userName) : "Save locked: " + reason)
        {
            Reason = reason;
            UserName = userName;
        }

        public SectionBusyReason Reason { get; }
        public string UserName { get; }

        /// <summary>Turns the reason into the sentence shown, in the user's language (set by the desktop).</summary>
        public static Func<SectionBusyReason, string, string> Describe;
    }
}
