using System;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Online;
using OptiPaie.Services;
using OptiPaie.Services.Online;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.62.0 — the online user signs in on his own PC with the USERNAME and the PASSWORD the administrator gave him, and
    /// only AFTER that chooses his own. After « Réinitialiser le mot de passe », the same with the new one.
    /// Runs against the same stand-in server as the other online tests.
    /// </summary>
    public sealed partial class OnlineLinkTests
    {
        [Test]
        public async Task He_first_signs_in_with_the_username_and_password_he_was_given_then_chooses_his_own()
        {
            var users = new UserService(_uow, new SettingsService(_uow), AccessContext.Unrestricted);
            long id = users.Create("karim", "Karim Benali", "Donne-par-le-bureau", UserRole.Hr, null, mustChangePassword: true).Value;
            User Copy(SqliteConnectionFactory f) { using (IUnitOfWork w = new UnitOfWorkFactory(f).Create()) return w.Users.GetById(id); }
            string Given(SqliteConnectionFactory f)
            {
                using (System.Data.SQLite.SQLiteConnection c = f.CreateOpenConnection())
                using (System.Data.SQLite.SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT COUNT(*) FROM AppSettings WHERE SettingKey='" + ReplicaCopy.GivenKey + "'";
                    return Convert.ToString(q.ExecuteScalar());
                }
            }

            OnlineUser k = await _host.TurnOn(id);
            Pc p = await Join(k, "PC-K");
            try
            {
                User mine = Copy(p.Db);
                Assert.That(mine.PasswordHash, Is.Empty, "no password hash in his data");
                Assert.That(Given(p.Db), Is.EqualTo("0"), "what checks the given password is taken out of the data at once");

                // First opening: what the administrator gave him, BEFORE anything else.
                Assert.That(p.Link.HasGivenPassword(mine.Salt), Is.True, "his PC asks for the username and password he was given");
                Assert.That(p.Link.GivenUsername, Is.EqualTo("karim"));
                Assert.That(p.Link.CheckGivenPassword("karim", "faux-faux-faux"), Is.False, "a wrong password");
                Assert.That(p.Link.CheckGivenPassword("nadia", "Donne-par-le-bureau"), Is.False, "someone else's username");
                Assert.That(p.Link.CheckGivenPassword("karim", ""), Is.False);
                Assert.That(p.Link.CheckGivenPassword(" Karim ", "Donne-par-le-bureau"), Is.True, "the username and password he was given");

                // Right after: he chooses his own; the administrator's one is not kept on his PC any more.
                p.Link.SetOwnPassword("Karim-chez-lui-1", mine.Salt);
                Assert.That(p.Link.HasGivenPassword(mine.Salt), Is.False, "asked once");
                Assert.That(p.Link.CheckGivenPassword("karim", "Donne-par-le-bureau"), Is.False);
                Assert.That(p.Link.CheckOwnPassword("Karim-chez-lui-1"), Is.True);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.SignIn), "every later opening: his own password");

                // He forgot it: « Réinitialiser le mot de passe » with a new password, given to him by the administrator.
                Assert.That(users.ChangePassword(id, "Temporaire-2026", mustChangePassword: true).IsSuccess);
                await Until(() => p.Link.HasGivenPassword(Copy(p.Db).Salt), "the check of the new password reaches his PC", 40);
                mine = Copy(p.Db);
                Assert.That(OnlineMember.NextPasswordStep(p.Link.HasOwnPassword, p.Link.OwnPasswordStamp, mine.MustChangePassword, mine.Salt),
                    Is.EqualTo(OnlineMember.PasswordStep.ChooseAfterReset));
                Assert.That(p.Link.CheckGivenPassword("karim", "Donne-par-le-bureau"), Is.False, "the old given one no longer opens");
                Assert.That(p.Link.CheckGivenPassword("karim", "Temporaire-2026"), Is.True, "the new given one does");
                Assert.That(Given(p.Db), Is.EqualTo("0"));
                Assert.That(Copy(p.Db).PasswordHash, Is.Empty);
            }
            finally { p.Dispose(); }

            Assert.That(File.ReadAllText(OnlineFile.Member(p.Dir)), Does.Not.Contain("Temporaire-2026").And.Not.Contain("Karim-chez-lui-1"),
                "no password in clear on his PC");
        }

        [Test]
        public void An_office_on_an_older_version_sends_no_check_and_his_PC_does_as_before()
        {
            string db = Path.Combine(_dir, "old-office-copy.db");
            ReplicaCopy.Create(_admin, db, UserRole.Hr, false);
            Assert.That(ReplicaCopy.TakeGiven(db), Is.Null, "nothing to take: he chooses his own as in 1.61");
            ReplicaCopy.PutGiven(db, "karim", "c2FsdA==", "600000$aGFzaA==");
            string[] g = ReplicaCopy.TakeGiven(db);
            Assert.That(g, Is.EqualTo(new[] { "karim", "c2FsdA==", "600000$aGFzaA==" }));
            Assert.That(ReplicaCopy.TakeGiven(db), Is.Null, "taken once, gone");
        }
    }
}
