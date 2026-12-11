using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;

namespace OptiPaie.Services
{
    /// <summary>
    /// Local user accounts, roles and the optional login gate. Passwords are hashed with
    /// PBKDF2 (SHA-256) and a per-user salt — the clear password is never stored. The iteration
    /// count is stored WITH each hash ("iterations$hash") so an older hash is recognised and
    /// transparently upgraded to the current cost on the next successful login. The gate stays off
    /// until explicitly enabled, so existing/demo installs run open.
    /// </summary>
    public sealed class UserService : IUserService
    {
        private const string AuthEnabledKey = "Auth.Enabled";

        // Current PBKDF2 cost. Raised from 100k -> 600k (OWASP guidance for PBKDF2-SHA256). Hashes
        // written before this carry their own (lower) count and are re-hashed on next login.
        private const int CurrentIterations = 600000;
        private const int LegacyIterations = 100000;
        private const int SaltBytes = 16;
        private const int HashBytes = 32;

        /// <summary>Minimum password length (raised from 4 to 10).</summary>
        public const int MinPasswordLength = 10;

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly ISettingsService _settings;
        private readonly IAccessContext _access;

        public UserService(IUnitOfWorkFactory unitOfWorkFactory, ISettingsService settings, IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _settings = Guard.AgainstNull(settings, nameof(settings));
            _access = access;
        }

        /// <summary>Audit trail for user management + the login gate (security-relevant). Best-effort.</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        /// <summary>
        /// True when the caller is the account OWNER — or when enforcement is off / there is no
        /// context (owner setup, demo, tests). Only the owner may create or promote administrators.
        /// </summary>
        private bool IsOwnerCaller() => _access == null || !_access.IsEnforced || _access.IsOwner;

        private static string PasswordTooShortMessage =>
            "Le mot de passe doit contenir au moins " + MinPasswordLength + " caractères.\n" +
            "يجب أن تتكوّن كلمة السرّ من " + MinPasswordLength + " محارف على الأقلّ.";

        public Result<long> Create(string username, string fullName, string password, UserRole role, string department, bool mustChangePassword = false)
        {
            AccessPolicy.Require(_access, Permission.ManageUsers);

            // Admins cannot mint admins: creating an ADMINISTRATOR account is OWNER-only. An
            // administrator may create and manage every NON-admin role.
            if (role == UserRole.Admin && !IsOwnerCaller())
            {
                return Result.Fail<long>(
                    "Seul le propriétaire peut créer un administrateur.\nوحده المالك يمكنه إنشاء مدير.",
                    "User_AdminOwnerOnly");
            }

            if (string.IsNullOrWhiteSpace(username))
            {
                return Result.Fail<long>("Le nom d'utilisateur est requis.", "User_UsernameRequired");
            }

            if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            {
                return Result.Fail<long>(PasswordTooShortMessage, "User_PasswordTooShort");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (uow.Users.GetByUsername(username.Trim()) != null)
                {
                    return Result.Fail<long>("Ce nom d'utilisateur existe déjà.", "User_UsernameExists");
                }

                string salt = NewSalt();
                var user = new User
                {
                    Username = username.Trim(),
                    FullName = fullName,
                    Salt = salt,
                    PasswordHash = HashEncoded(password, salt, CurrentIterations),
                    Role = role,
                    Department = department,
                    IsActive = true,
                    MustChangePassword = mustChangePassword
                };

                long id = uow.Users.Insert(user);
                Audit.Record("User", id, AuditAction.Created, "Utilisateur créé : " + user.Username + " (" + role + ")");
                return Result.Ok(id);
            }
        }

        public Result Update(User user)
        {
            AccessPolicy.Require(_access, Permission.ManageUsers);
            if (user == null || user.Id <= 0)
            {
                return Result.Fail("Utilisateur introuvable.", "User_NotFound");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                User existing = uow.Users.GetById(user.Id);
                if (existing == null)
                {
                    return Result.Fail("Utilisateur introuvable.", "User_NotFound");
                }

                // An account may never change its OWN role (no self-promotion, no self-demotion).
                if (_access != null && _access.CurrentUserId.HasValue &&
                    _access.CurrentUserId.Value == existing.Id && user.Role != existing.Role)
                {
                    return Result.Fail(
                        "Vous ne pouvez pas modifier votre propre rôle.\nلا يمكنك تغيير دورك بنفسك.",
                        "User_SelfRoleChange");
                }

                // Admins cannot mint admins: ELEVATING an account to ADMINISTRATOR is OWNER-only.
                if (user.Role == UserRole.Admin && existing.Role != UserRole.Admin && !IsOwnerCaller())
                {
                    return Result.Fail(
                        "Seul le propriétaire peut élever un compte au rôle d'administrateur.\n" +
                        "وحده المالك يمكنه ترقية حساب إلى مدير.",
                        "User_AdminOwnerOnly");
                }

                // Never leave the system without an active administrator.
                bool losingAdmin = existing.Role == UserRole.Admin && existing.IsActive &&
                                   (user.Role != UserRole.Admin || !user.IsActive);
                if (losingAdmin && uow.Users.CountAdmins() <= 1)
                {
                    return Result.Fail("Au moins un administrateur actif est requis.", "User_LastAdmin");
                }

                bool wasActive = existing.IsActive;
                existing.FullName = user.FullName;
                existing.Role = user.Role;
                existing.Department = user.Department;
                existing.IsActive = user.IsActive;
                uow.Users.Update(existing);
                Audit.Record("User", existing.Id, AuditAction.Updated, "Utilisateur modifié : " + existing.Username,
                    wasActive ? "actif" : "inactif", user.IsActive ? "actif" : "inactif");
                return Result.Ok();
            }
        }

        [OptiPaie.Core.Security.WriteGuardExempt("Self-service password change (including the forced must-change flow) must work for any signed-in user; an administrator reset of another user is reached only through the admin UI.")]
        public Result ChangePassword(long userId, string newPassword, bool mustChangePassword = false)
        {
            if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
            {
                return Result.Fail(PasswordTooShortMessage, "User_PasswordTooShort");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                User existing = uow.Users.GetById(userId);
                if (existing == null)
                {
                    return Result.Fail("Utilisateur introuvable.", "User_NotFound");
                }

                existing.Salt = NewSalt();
                existing.PasswordHash = HashEncoded(newPassword, existing.Salt, CurrentIterations);
                existing.MustChangePassword = mustChangePassword;
                uow.Users.Update(existing);
                Audit.Record("User", userId, AuditAction.Updated,
                    mustChangePassword
                        ? "Mot de passe réinitialisé (à changer à la prochaine connexion) : " + existing.Username
                        : "Mot de passe modifié : " + existing.Username);
                return Result.Ok();
            }
        }

        [OptiPaie.Core.Security.WriteGuardExempt("Self-service: the signed-in user changes his own password after proving he knows the current one; it touches only his own row.")]
        public Result ChangeOwnPassword(long userId, string currentPassword, string newPassword)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                User existing = uow.Users.GetById(userId);
                if (existing == null)
                {
                    return Result.Fail("Utilisateur introuvable.", "User_NotFound");
                }

                if (string.IsNullOrEmpty(currentPassword) || !Verify(currentPassword, existing.Salt, existing.PasswordHash))
                {
                    return Result.Fail("Le mot de passe actuel est incorrect.", "User_WrongCurrentPassword");
                }

                if (string.IsNullOrEmpty(newPassword) || newPassword.Length < MinPasswordLength)
                {
                    return Result.Fail(PasswordTooShortMessage, "User_PasswordTooShort");
                }

                if (string.Equals(newPassword, currentPassword, StringComparison.Ordinal))
                {
                    return Result.Fail("Le nouveau mot de passe doit être différent de l'actuel.", "User_SamePassword");
                }

                existing.Salt = NewSalt();
                existing.PasswordHash = HashEncoded(newPassword, existing.Salt, CurrentIterations);
                existing.MustChangePassword = false;
                uow.Users.Update(existing);
                Audit.Record("User", userId, AuditAction.Updated, "Mot de passe changé par l'utilisateur lui-même : " + existing.Username);
                return Result.Ok();
            }
        }

        /// <summary>1.61.0 published (2026-12-10 17:18 UTC): the first version that asks « change your password » at opening.</summary>
        public static readonly DateTime FirstVersionAskingAtOpeningUtc = new DateTime(2026, 12, 10, 17, 0, 0, DateTimeKind.Utc);

        private static DateTime AsUtc(DateTime d) => d.Kind == DateTimeKind.Local ? d.ToUniversalTime() : d;

        [OptiPaie.Core.Security.WriteGuardExempt("1.62.0 one-time upgrade step run at startup before anyone signs in: it only clears the « must change password » mark set by older versions (never sets anything, never touches a password), so an update asks nothing new.")]
        public int ForgetOldPasswordChangeRequests()
        {
            const string doneKey = "Auth.OldPasswordChangeRequestsForgotten";
            int cleared = 0;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                AppSetting done = uow.AppSettings.Get(doneKey);
                if (done != null && done.SettingValue == "1")
                {
                    return 0;
                }

                uow.BeginTransaction();

                // Only marks written before 1.61.0 was published (the first version that asks at opening): a mark written
                // since then is a real request (an administrator's reset) that 1.61.x already asks, and it is kept.
                foreach (User u in uow.Users.GetAll().Where(x => x.MustChangePassword && AsUtc(x.UpdatedAtUtc ?? x.CreatedAtUtc) < FirstVersionAskingAtOpeningUtc).ToList())
                {
                    u.MustChangePassword = false;
                    uow.Users.Update(u);
                    cleared++;
                }

                uow.AppSettings.Upsert(doneKey, "1");
                uow.Commit();
            }

            if (cleared > 0)
            {
                Audit.Record("User", 0, AuditAction.Updated,
                    "Mise à jour 1.62.0 : demande de changement de mot de passe annulée pour " + cleared.ToString(System.Globalization.CultureInfo.InvariantCulture) +
                    " utilisateur(s) (posée par une ancienne version, jamais montrée avant 1.61.0).");
            }

            return cleared;
        }

        public Result Delete(long userId)
        {
            AccessPolicy.Require(_access, Permission.ManageUsers);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                User existing = uow.Users.GetById(userId);
                if (existing == null)
                {
                    return Result.Ok();
                }

                if (existing.Role == UserRole.Admin && existing.IsActive && uow.Users.CountAdmins() <= 1)
                {
                    return Result.Fail("Impossible de supprimer le dernier administrateur.", "User_LastAdmin");
                }

                uow.Users.SoftDelete(userId);
                Audit.Record("User", userId, AuditAction.Deleted, "Utilisateur supprimé : " + existing.Username);
                return Result.Ok();
            }
        }

        public User Get(long id)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Users.GetById(id);
            }
        }

        public IReadOnlyList<User> GetAll()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Users.GetAll().ToList();
            }
        }

        [OptiPaie.Core.Security.WriteGuardExempt("Authentication (login): must be reachable by any caller; it verifies credentials and does not perform a privileged write.")]
        public Result<User> Authenticate(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            {
                return Result.Fail<User>("Identifiants invalides.", "User_BadCredentials");
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                // Look up regardless of active state so a disabled account with the RIGHT password
                // gets a precise "account disabled" reason instead of "wrong password".
                User user = uow.Users.GetByUsernameIncludingInactive(username.Trim());
                if (user == null || !Verify(password, user.Salt, user.PasswordHash))
                {
                    return Result.Fail<User>("Nom d'utilisateur ou mot de passe incorrect.", "User_BadCredentials");
                }

                if (!user.IsActive)
                {
                    return Result.Fail<User>("Ce compte est désactivé.", "User_Disabled");
                }

                // Transparent upgrade: a hash written at an older (lower) cost is re-hashed at the
                // current cost now that we hold the correct clear password. Never changes the flags.
                if (NeedsRehash(user.PasswordHash))
                {
                    user.Salt = NewSalt();
                    user.PasswordHash = HashEncoded(password, user.Salt, CurrentIterations);
                    uow.Users.Update(user);
                }

                return Result.Ok(user);
            }
        }

        public int ActiveUserCount()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Users.CountActive();
            }
        }

        public bool HasActiveAdmin()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Users.CountAdmins() > 0;
            }
        }

        public bool IsLoginRequired()
        {
            return IsLoginEnabled() && ActiveUserCount() > 0;
        }

        public bool IsLoginEnabled()
        {
            return string.Equals(_settings.Get(AuthEnabledKey, "false"), "true", StringComparison.OrdinalIgnoreCase);
        }

        public void SetLoginEnabled(bool enabled)
        {
            AccessPolicy.Require(_access, Permission.ManageUsers);
            // Never allow enabling the gate with no active administrator — that would raise a login
            // screen no one can pass (a lock-out). Disabling is always allowed.
            if (enabled && !HasActiveAdmin())
            {
                return;
            }

            _settings.Set(AuthEnabledKey, enabled ? "true" : "false");
            Audit.Record("Settings", 0, AuditAction.StatusChanged,
                enabled ? "Connexion au démarrage activée" : "Connexion au démarrage désactivée");
        }

        // -- hashing -----------------------------------------------------------

        private static string NewSalt()
        {
            var bytes = new byte[SaltBytes];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            return Convert.ToBase64String(bytes);
        }

        /// <summary>Raw PBKDF2-SHA256 derivation to a Base64 hash.</summary>
        private static string ComputeHash(string password, string saltBase64, int iterations)
        {
            byte[] salt = Convert.FromBase64String(saltBase64);
            using (var pbkdf2 = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256))
            {
                return Convert.ToBase64String(pbkdf2.GetBytes(HashBytes));
            }
        }

        /// <summary>Stored form: "iterations$hash" so the cost travels with the hash.</summary>
        private static string HashEncoded(string password, string saltBase64, int iterations)
        {
            return iterations.ToString(CultureInfo.InvariantCulture) + "$" + ComputeHash(password, saltBase64, iterations);
        }

        /// <summary>
        /// Splits a stored hash into its iteration count and Base64 hash. A legacy value with no
        /// "iterations$" prefix is assumed to be the old 100k-iteration hash.
        /// </summary>
        private static void Decode(string stored, out int iterations, out string hashBase64)
        {
            iterations = LegacyIterations;
            hashBase64 = stored ?? string.Empty;
            if (string.IsNullOrEmpty(stored))
            {
                return;
            }

            int sep = stored.IndexOf('$');
            if (sep > 0 &&
                int.TryParse(stored.Substring(0, sep), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
                parsed > 0)
            {
                iterations = parsed;
                hashBase64 = stored.Substring(sep + 1);
            }
        }

        private static bool NeedsRehash(string storedHash)
        {
            Decode(storedHash, out int iterations, out _);
            return iterations != CurrentIterations;
        }

        /// <summary>1.62.0: checks a password against a stored salt + hash (the online user's PC checks the one the administrator gave him).</summary>
        public static bool VerifyStored(string password, string saltBase64, string storedHash) => Verify(password, saltBase64, storedHash);

        private static bool Verify(string password, string saltBase64, string storedHash)
        {
            if (string.IsNullOrEmpty(saltBase64) || string.IsNullOrEmpty(storedHash))
            {
                return false;
            }

            Decode(storedHash, out int iterations, out string expectedHashBase64);
            if (string.IsNullOrEmpty(expectedHashBase64))
            {
                return false;
            }

            string actual = ComputeHash(password, saltBase64, iterations);

            // Constant-time comparison.
            byte[] a = Convert.FromBase64String(actual);
            byte[] b;
            try { b = Convert.FromBase64String(expectedHashBase64); }
            catch (FormatException) { return false; }

            if (a.Length != b.Length)
            {
                return false;
            }

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }
    }
}
