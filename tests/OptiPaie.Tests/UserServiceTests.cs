using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Local user accounts &amp; the optional login gate — integration tests against a real
    /// SQLite file. Prove PBKDF2 hashing (clear password never stored), authentication, the
    /// last-admin guard, and that login stays dormant until enabled with a user present.
    /// </summary>
    [TestFixture]
    public sealed class UserServiceTests
    {
        private string _directory;
        private IUnitOfWorkFactory _uowf;
        private ISettingsService _settings;
        private IUserService _users;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-users-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uowf = new UnitOfWorkFactory(factory);
            _settings = new SettingsService(_uowf);
            _users = new UserService(_uowf, _settings, OptiPaie.Core.Security.AccessContext.Unrestricted);
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_directory, true); } catch (IOException) { }
        }

        [Test]
        public void Create_HashesThePassword_AndAuthenticates()
        {
            Result<long> created = _users.Create("drh", "Nadia Z.", "secret12345", UserRole.Admin, null);
            Assert.That(created.IsSuccess, Is.True, created.Error);

            User stored = _users.Get(created.Value);
            Assert.That(stored.PasswordHash, Is.Not.EqualTo("secret12345"), "the clear password is never stored");
            Assert.That(stored.PasswordHash, Is.Not.Empty);
            Assert.That(stored.Salt, Is.Not.Empty);

            Assert.That(_users.Authenticate("drh", "secret12345").IsSuccess, Is.True);
            Assert.That(_users.Authenticate("drh", "wrong").IsFailure, Is.True);
            Assert.That(_users.Authenticate("unknown", "secret12345").IsFailure, Is.True);
        }

        [Test]
        public void Create_RejectsDuplicateUsername()
        {
            Assert.That(_users.Create("chef", "A", "password01", UserRole.Manager, "Production").IsSuccess, Is.True);
            Assert.That(_users.Create("chef", "B", "password02", UserRole.Manager, "Commercial").IsFailure, Is.True);
        }

        [Test]
        public void LastAdmin_CannotBeDeletedOrDemoted()
        {
            long adminId = _users.Create("admin", "Admin", "password01", UserRole.Admin, null).Value;
            _users.Create("chef", "Chef", "password02", UserRole.Manager, "Production");

            Assert.That(_users.Delete(adminId).IsFailure, Is.True, "cannot delete the only admin");

            User demote = _users.Get(adminId);
            demote.Role = UserRole.Manager;
            Assert.That(_users.Update(demote).IsFailure, Is.True, "cannot demote the only admin");

            // With a second admin, the first can be removed.
            long admin2 = _users.Create("admin2", "Admin 2", "password03", UserRole.Admin, null).Value;
            Assert.That(admin2, Is.GreaterThan(0));
            Assert.That(_users.Delete(adminId).IsSuccess, Is.True);
        }

        [Test]
        public void Login_IsDormant_UntilEnabledWithAUser()
        {
            Assert.That(_users.IsLoginRequired(), Is.False, "no users, gate off");

            _users.Create("admin", "Admin", "password01", UserRole.Admin, null);
            Assert.That(_users.IsLoginRequired(), Is.False, "user exists but the gate is still off by default");

            _users.SetLoginEnabled(true);
            Assert.That(_users.IsLoginRequired(), Is.True, "gate on and a user exists");

            _users.SetLoginEnabled(false);
            Assert.That(_users.IsLoginRequired(), Is.False);
        }

        [Test]
        public void Authenticate_DisabledAccount_CorrectPassword_ReportsDisabled_NotBadCredentials()
        {
            _users.Create("admin", "Admin", "adminpass12", UserRole.Admin, null); // keep an active admin
            long id = _users.Create("old", "Old", "password1234", UserRole.Manager, null).Value;
            User u = _users.Get(id);
            u.IsActive = false;
            Assert.That(_users.Update(u).IsSuccess, Is.True);

            Result<User> right = _users.Authenticate("old", "password1234"); // correct password, disabled
            Assert.That(right.IsFailure, Is.True);
            Assert.That(right.ErrorCode, Is.EqualTo("User_Disabled"));

            Result<User> wrong = _users.Authenticate("old", "WRONG");     // wrong password, disabled
            Assert.That(wrong.ErrorCode, Is.EqualTo("User_BadCredentials"), "a wrong password never leaks the disabled state");
        }

        [Test]
        public void SetLoginEnabled_IsRefused_WhenNoActiveAdminExists()
        {
            // A manager alone is not enough — enabling the gate needs an active admin.
            _users.Create("chef", "Chef", "password1234", UserRole.Manager, "Production");
            Assert.That(_users.HasActiveAdmin(), Is.False);

            _users.SetLoginEnabled(true);
            Assert.That(_users.IsLoginEnabled(), Is.False, "cannot enable login without an active admin (lock-out guard)");

            // Add an admin → enabling now works.
            _users.Create("admin", "Admin", "adminpass12", UserRole.Admin, null);
            Assert.That(_users.HasActiveAdmin(), Is.True);
            _users.SetLoginEnabled(true);
            Assert.That(_users.IsLoginEnabled(), Is.True);
        }

        [Test]
        public void LastActiveAdmin_CannotBeDisabled_SoTheClientIsNeverLockedOut()
        {
            long a1 = _users.Create("admin", "Admin", "adminpass12", UserRole.Admin, null).Value;
            long a2 = _users.Create("admin2", "Admin2", "adminpass02", UserRole.Admin, null).Value;

            // Disabling one admin is fine while another stays active.
            User u1 = _users.Get(a1); u1.IsActive = false;
            Assert.That(_users.Update(u1).IsSuccess, Is.True);
            Assert.That(_users.HasActiveAdmin(), Is.True);

            // Disabling the LAST active admin is refused → an active admin always remains.
            User u2 = _users.Get(a2); u2.IsActive = false;
            Assert.That(_users.Update(u2).IsFailure, Is.True, "the last active admin must stay");
            Assert.That(_users.HasActiveAdmin(), Is.True);
        }

        [Test]
        public void ChangePassword_Rehashes_AndOldPasswordStopsWorking()
        {
            long id = _users.Create("u", "U", "old12345678", UserRole.Manager, null).Value;
            string oldHash = _users.Get(id).PasswordHash;

            Assert.That(_users.ChangePassword(id, "new12345678").IsSuccess, Is.True);
            Assert.That(_users.Get(id).PasswordHash, Is.Not.EqualTo(oldHash));
            Assert.That(_users.Authenticate("u", "new12345678").IsSuccess, Is.True);
            Assert.That(_users.Authenticate("u", "old12345678").IsFailure, Is.True);
        }

        /// <summary>1.61.0 « Changer mon mot de passe »: old, new, confirm; only he knows the new one.</summary>
        [Test]
        public void ChangeOwnPassword_needs_the_current_one_and_then_only_the_new_one_works()
        {
            long id = _users.Create("sara", "Sara", "Donne-par-admin1", UserRole.Payroll, null, mustChangePassword: true).Value;
            Assert.That(_users.Get(id).MustChangePassword, Is.True, "a new user is asked to choose his own at first sign-in");

            Result wrong = _users.ChangeOwnPassword(id, "pas-le-bon-123", "Le-mien-2026!");
            Assert.That(wrong.ErrorCode, Is.EqualTo("User_WrongCurrentPassword"));
            Assert.That(_users.ChangeOwnPassword(id, "Donne-par-admin1", "court").ErrorCode, Is.EqualTo("User_PasswordTooShort"));
            Assert.That(_users.ChangeOwnPassword(id, "Donne-par-admin1", "Donne-par-admin1").ErrorCode, Is.EqualTo("User_SamePassword"));
            Assert.That(_users.Authenticate("sara", "Donne-par-admin1").IsSuccess, Is.True, "refusals changed nothing");

            Result ok = _users.ChangeOwnPassword(id, "Donne-par-admin1", "Le-mien-2026!");
            Assert.That(ok.IsSuccess, Is.True, ok.Error);
            Assert.That(_users.Authenticate("sara", "Le-mien-2026!").IsSuccess, Is.True);
            Assert.That(_users.Authenticate("sara", "Donne-par-admin1").IsFailure, Is.True, "the administrator's password stops working");
            Assert.That(_users.Get(id).MustChangePassword, Is.False, "no longer asked");
            Assert.That(_users.Get(id).PasswordHash, Does.Not.Contain("Le-mien"), "never stored in clear");
        }

        /// <summary>1.61.0: after an administrator's reset, the user is asked again to choose his own.</summary>
        [Test]
        public void After_an_admin_reset_the_user_must_choose_his_own_again()
        {
            long id = _users.Create("karim", "Karim", "Premier-mdp-01", UserRole.Hr, null).Value;
            Assert.That(_users.ChangeOwnPassword(id, "Premier-mdp-01", "Karim-secret-22").IsSuccess, Is.True);
            Assert.That(_users.ChangePassword(id, "Reset-par-admin9", mustChangePassword: true).IsSuccess, Is.True);
            Assert.That(_users.Get(id).MustChangePassword, Is.True);
            Assert.That(_users.Authenticate("karim", "Reset-par-admin9").IsSuccess, Is.True);
            Assert.That(_users.ChangeOwnPassword(id, "Reset-par-admin9", "Karim-nouveau-33").IsSuccess, Is.True);
            Assert.That(_users.Get(id).MustChangePassword, Is.False);
        }
    }
}
