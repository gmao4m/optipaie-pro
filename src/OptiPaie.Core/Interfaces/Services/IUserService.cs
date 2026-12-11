using System.Collections.Generic;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// Local user accounts and the optional login gate. Passwords are PBKDF2-hashed. Login
    /// is dormant until an admin both creates a user and enables it, so a fresh/demo install
    /// keeps running open. Never touches payroll.
    /// </summary>
    public interface IUserService
    {
        /// <summary>
        /// Creates a user with a hashed password. Username must be unique. Pass
        /// <paramref name="mustChangePassword"/> = true for an admin-issued temporary password the
        /// user must replace at first login.
        /// </summary>
        Result<long> Create(string username, string fullName, string password, UserRole role, string department, bool mustChangePassword = false);

        /// <summary>Updates a user's name, role, department and active flag (not the password).</summary>
        Result Update(User user);

        /// <summary>
        /// Sets a new password (re-hashed). Pass <paramref name="mustChangePassword"/> = true for an
        /// administrator reset (the user must replace the temporary password at next login); false
        /// when the user chooses their own password.
        /// </summary>
        Result ChangePassword(long userId, string newPassword, bool mustChangePassword = false);

        /// <summary>
        /// 1.61.0: the signed-in user changes HIS OWN password: the current one is checked first, the new one must
        /// differ from it, and the « must change at next sign-in » mark is cleared. Nobody else can do this for him.
        /// </summary>
        Result ChangeOwnPassword(long userId, string currentPassword, string newPassword);

        /// <summary>
        /// 1.62.0, run ONCE per database: forgets every « must change at next sign-in » mark set before 1.62.0. Those
        /// marks were written since 1.42.0 but never shown until 1.61.0, which then stopped customers at opening. An
        /// update must not ask anything new (RULE 3). Returns how many users were concerned.
        /// </summary>
        int ForgetOldPasswordChangeRequests();

        /// <summary>Soft-deletes a user (never the last active admin).</summary>
        Result Delete(long userId);

        User Get(long id);

        IReadOnlyList<User> GetAll();

        /// <summary>Verifies the credentials; returns the user on success.</summary>
        Result<User> Authenticate(string username, string password);

        /// <summary>Number of active users.</summary>
        int ActiveUserCount();

        /// <summary>True when at least one active administrator exists (the login gate requires one).</summary>
        bool HasActiveAdmin();

        /// <summary>True when a login should be enforced (the gate is enabled AND a user exists).</summary>
        bool IsLoginRequired();

        /// <summary>Whether the login gate is switched on.</summary>
        bool IsLoginEnabled();

        /// <summary>
        /// Turns the login gate on/off. Enabling is REFUSED (no-op) when no active administrator
        /// exists, so a client can never lock itself out with an unreachable login screen.
        /// </summary>
        void SetLoginEnabled(bool enabled);
    }
}
