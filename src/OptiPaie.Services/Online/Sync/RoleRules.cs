using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Security;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>
    /// 1.68.0: what the office applies for an online user of a role. The same lines as the copy his PC holds
    /// (<see cref="OptiPaie.Data.Online.ReplicaCopy.Create"/>): what his copy hides is never compared and never written,
    /// what his copy does not hold is never sent back to him, and he writes only the tables his role may write.
    /// </summary>
    public static class RoleRules
    {
        private static readonly string[] PayTables = { "Payslips", "PayrollDetails", "PayrollRuns", "ArchiveDocuments", "PayslipLeaveDays", "EmployeeElements", "AuditLog" };

        public static OfficeRules For(UserRole role, int schema, string sender, string username)
        {
            bool salary = AccessPolicy.CanSeeSalary(role);
            return new OfficeRules
            {
                Schema = schema,
                MayWrite = t => TableRights.Allows(role, t),
                MaySee = t => Sees(role, t),
                Hidden = (t, f) => !salary && (
                    (t == "Employees" || t == "EmploymentContracts") && f == "BaseSalary" ||
                    t == "PayrollElements" && (f == "DefaultAmount" || f == "DefaultUnitPrice")),
                Lease = (c, s, months) => MonthLeases.Refusal(c, s, months, sender),
                EraseEmployee = AccessPolicy.IsAllowed(role, Permission.EditEmployees)
                    ? (c, tx, id, who) => OptiPaie.Data.Repositories.EmployeeEraser.Erase(c, tx, id, username ?? who, DateTime.UtcNow, true)
                    : (Action<System.Data.SQLite.SQLiteConnection, System.Data.SQLite.SQLiteTransaction, long, string>)null
            };
        }

        /// <summary>Does his copy hold this table at all.</summary>
        public static bool Sees(UserRole role, string table)
        {
            if (!AccessPolicy.CanSeeSalary(role) && PayTables.Contains(table)) return false;
            if (!AccessPolicy.CanOpen(role, "performance") && (table.StartsWith("Performance", StringComparison.Ordinal) || table.StartsWith("Eval", StringComparison.Ordinal) || table == "BehaviorLogs")) return false;
            if (!AccessPolicy.CanOpen(role, "ats") && new[] { "CandidateAttachments", "Interviews", "Candidates", "JobPostings" }.Contains(table)) return false;
            if (!AccessPolicy.CanOpen(role, "training") && (table == "TrainingParticipants" || table == "TrainingSessions")) return false;
            if (!AccessPolicy.CanOpen(role, "assets") && (table == "AssetAssignments" || table == "Assets")) return false;
            return true;
        }
    }
}
