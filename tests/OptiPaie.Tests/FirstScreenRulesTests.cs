using System;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Common.Logging;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.Licensing;
using OptiPaie.Services.Startup;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.62.0 — the three permanent rules behind « fix the first screen, and stop throwing my customers out »:
    /// RULE 1 data on disk never asks to activate or create anything; RULE 2 the key is typed once in a lifetime;
    /// RULE 3 an update changes nothing about opening.
    /// </summary>
    [TestFixture]
    public sealed class FirstScreenRulesTests
    {
        private string _dir;
        private UnitOfWorkFactory _uow;
        private SettingsService _settings;
        private CustomerAccountService _account;
        private CompanyService _companies;

        [SetUp]
        public void SetUp()
        {
            SqliteTypeHandlers.Register();
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-first-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "s.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            _settings = new SettingsService(_uow);
            _account = new CustomerAccountService(_settings, new PassthroughCipher(), NullLogger.Instance);
            _companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
        }

        [TearDown]
        public void TearDown()
        {
            SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ---------------- RULE 1 + RULE 2: who sees a first screen ----------------

        [Test]
        public void A_brand_new_PC_sees_the_welcome_screen()
        {
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces()), Is.EqualTo(FirstScreen.Welcome));
        }

        [Test]
        public void Any_trace_of_an_activation_opens_the_program_with_nothing_asked()
        {
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { CanUseNow = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { ActivatedMark = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { StoredLicence = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { Account = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { OwnerEstablished = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { OwnCompany = true }), Is.EqualTo(FirstScreen.None),
                "a company on disk is enough: never ask to activate or register");
            // Even when the mark and the licence were lost AND a trial was once started, the mark/licence still win.
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { ActivatedMark = true, TrialEverStarted = true }), Is.EqualTo(FirstScreen.None));
            Assert.That(FirstScreenPolicy.Decide(new InstallTraces { StoredLicence = true, TrialEverStarted = true }), Is.EqualTo(FirstScreen.None));
        }

        [Test]
        public void The_only_screen_left_with_data_is_a_trial_that_ended_on_a_PC_never_activated()
        {
            var t = new InstallTraces { TrialEverStarted = true, OwnCompany = true, Account = true, OwnerEstablished = true };
            Assert.That(FirstScreenPolicy.Decide(t), Is.EqualTo(FirstScreen.TrialOver));
            t.CanUseNow = true; // the trial still runs
            Assert.That(FirstScreenPolicy.Decide(t), Is.EqualTo(FirstScreen.None));
        }

        [Test]
        public void Every_combination_with_a_mark_or_a_licence_or_a_non_trial_trace_opens()
        {
            for (int bits = 0; bits < 128; bits++)
            {
                var t = new InstallTraces
                {
                    CanUseNow = (bits & 1) != 0, ActivatedMark = (bits & 2) != 0, StoredLicence = (bits & 4) != 0,
                    Account = (bits & 8) != 0, OwnerEstablished = (bits & 16) != 0, OwnCompany = (bits & 32) != 0,
                    TrialEverStarted = (bits & 64) != 0
                };
                bool paidTrace = t.CanUseNow || t.ActivatedMark || t.StoredLicence ||
                                 (!t.TrialEverStarted && (t.Account || t.OwnerEstablished || t.OwnCompany));
                FirstScreen s = FirstScreenPolicy.Decide(t);
                if (paidTrace) Assert.That(s, Is.EqualTo(FirstScreen.None), "bits " + bits);
                else Assert.That(s, Is.Not.EqualTo(FirstScreen.None), "bits " + bits);
            }
        }

        [Test]
        public void The_mark_kept_beside_the_database_brings_the_database_mark_back()
        {
            string mark = Path.Combine(_dir, "activated.mark");
            var state = new ActivationState(_settings, new[] { mark });
            Assert.That(state.IsActivated, Is.False);

            state.MarkActivated();
            Assert.That(File.Exists(mark), Is.True, "the copy outside the database is written");

            // The database loses its mark (restored old backup, damaged settings): the file brings it back.
            _settings.Set("Activation.Completed", string.Empty);
            var afterLoss = new ActivationState(_settings, new[] { mark });
            Assert.That(afterLoss.IsActivated, Is.True);
            Assert.That(_settings.Get("Activation.Completed", null), Is.EqualTo("1"), "and the database mark is put back");
        }

        // ---------------- RULE 3: an update changes nothing about opening ----------------

        [Test]
        public void A_lost_or_damaged_signed_in_value_keeps_the_owner_signed_in_only_an_explicit_sign_out_asks()
        {
            _account.Register("owner@sarl.dz", "SARL", "ownerPass-123");
            Assert.That(_account.IsSignedIn, Is.True);

            _settings.Set("Account.SignedIn", string.Empty);
            Assert.That(_account.IsSignedIn, Is.True, "missing value: recovered from disk, nothing asked");
            _settings.Set("Account.SignedIn", "garbage");
            Assert.That(_account.IsSignedIn, Is.True, "damaged value: recovered from disk, nothing asked");

            _account.SignOut();
            Assert.That(_account.IsSignedIn, Is.False, "« Se déconnecter » still asks for the password next time");
        }

        [Test]
        public void Old_must_change_password_marks_are_forgotten_once_and_new_ones_are_kept()
        {
            var users = new UserService(_uow, _settings, AccessContext.Unrestricted);
            long a = users.Create("paie1", "Paie Un", "Temporaire-123", UserRole.Payroll, "RH", mustChangePassword: true).Value;
            long b = users.Create("rh.admin", "RH Admin", "Admin-Pass-123", UserRole.Admin, "RH").Value;
            long c = users.Create("paie2", "Paie Deux", "Temporaire-456", UserRole.Payroll, "RH", mustChangePassword: true).Value;
            // paie1's mark was written by a version older than 1.61.0 (never asked at opening); paie2's by 1.61.x
            // (an administrator's reset that 1.61.x already asks): only the first one is forgotten.
            SetChangedAt(a, UserService.FirstVersionAskingAtOpeningUtc.AddDays(-20));
            SetChangedAt(c, UserService.FirstVersionAskingAtOpeningUtc.AddHours(3));

            Assert.That(users.ForgetOldPasswordChangeRequests(), Is.EqualTo(1));
            Assert.That(users.Get(a).MustChangePassword, Is.False, "an old mark never stops anyone at opening");
            Assert.That(users.Get(b).MustChangePassword, Is.False);
            Assert.That(users.Get(c).MustChangePassword, Is.True, "a reset made with 1.61.x is still asked after the update");

            // An administrator reset AFTER the update is honoured (the step runs once per database).
            Assert.That(users.ChangePassword(a, "Nouveau-Temp-456", mustChangePassword: true).IsSuccess, Is.True);
            Assert.That(users.ForgetOldPasswordChangeRequests(), Is.EqualTo(0));
            Assert.That(users.Get(a).MustChangePassword, Is.True);
        }

        private void SetChangedAt(long userId, DateTime utc)
        {
            using (var c = new SQLiteConnection("Data Source=" + Path.Combine(_dir, "s.db")))
            {
                c.Open();
                using (SQLiteCommand cmd = c.CreateCommand())
                {
                    cmd.CommandText = "UPDATE Users SET CreatedAtUtc = @t, UpdatedAtUtc = @t WHERE Id = @id;";
                    cmd.Parameters.AddWithValue("@t", utc.ToString("yyyy-MM-dd HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture));
                    cmd.Parameters.AddWithValue("@id", userId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        // ---------------- the first screen's company and the owner's forgotten password ----------------

        [Test]
        public void The_first_company_is_made_from_its_name_alone()
        {
            var r = _companies.CreateFromName("  SARL El Amel  ");
            Assert.That(r.IsSuccess, Is.True, r.Error);
            var c = _companies.Get(r.Value);
            Assert.That(c.NameFr, Is.EqualTo("SARL El Amel"));
            Assert.That(c.IsDemo, Is.False);
            Assert.That(_companies.CreateFromName("   ").IsSuccess, Is.False, "a name is still needed");
        }

        [Test]
        public void The_owner_who_forgot_his_password_proves_himself_with_the_key_already_on_this_PC()
        {
            _account.Register("owner@sarl.dz", "SARL", "ownerPass-123");
            _account.SignOut();
            const string kept = "PAYABCD1234EFGH";

            RecoveryResult wrong = _account.RecoverWithLicenceKey("PAY-ZZZZ-1234-EFGH", kept, "nouveauPass-456");
            Assert.That(wrong.Success, Is.False);
            Assert.That(_account.SignIn("owner@sarl.dz", "nouveauPass-456"), Is.False, "a wrong key changes nothing");

            RecoveryResult ok = _account.RecoverWithLicenceKey("pay-abcd-1234-efgh", kept, "nouveauPass-456");
            Assert.That(ok.Success, Is.True, "dashes and small letters do not matter");
            Assert.That(_account.IsSignedIn, Is.True);
            _account.SignOut();
            Assert.That(_account.SignIn("owner@sarl.dz", "nouveauPass-456"), Is.True);
            Assert.That(_account.SignIn("owner@sarl.dz", "ownerPass-123"), Is.False, "the old password is gone");

            Assert.That(_account.RecoverWithLicenceKey("PAYABCD1234EFGH", string.Empty, "x-nouveauPass-789").Success, Is.False,
                "no key kept on this PC: nothing to prove against");
        }

        [Test]
        public void The_key_recovery_obeys_the_same_attempt_limit_as_the_recovery_code()
        {
            _account.Register("owner@sarl.dz", "SARL", "ownerPass-123");
            for (int i = 0; i < 5; i++) _account.RecoverWithLicenceKey("PAY-0000-0000-0000", "PAYABCD1234EFGH", "nouveauPass-456");
            RecoveryResult locked = _account.RecoverWithLicenceKey("PAYABCD1234EFGH", "PAYABCD1234EFGH", "nouveauPass-456");
            Assert.That(locked.Success, Is.False);
            Assert.That(locked.Failure, Is.EqualTo(RecoveryFailure.Locked));
        }

        private sealed class PassthroughCipher : ILocalCipher
        {
            public string Protect(string plaintext) => plaintext;
            public string Unprotect(string ciphertext) => ciphertext;
        }
    }
}
