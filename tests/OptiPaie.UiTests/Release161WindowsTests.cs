using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.61.0 — the three new windows take arguments, so the render smoke test (parameterless constructors) never builds
    /// them. Here they are built in French and in Arabic on a TEMPORARY database, and « Changer mon mot de passe » is
    /// driven through its real fields and its real button.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class Release161WindowsTests
    {
        private string _dir;
        private AppServices _s;

        [OneTimeSetUp]
        public void Setup()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-161win-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _s = CompositionRoot.Build(new AppConfiguration(_dir, "fr"));
            TranslationSource.Instance.Attach(_s.Localization);
        }

        [OneTimeTearDown]
        public void Cleanup()
        {
            _s.Localization.SetLanguage("fr");
            try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); } catch { /* best-effort */ }
            try { Directory.Delete(_dir, true); } catch (IOException) { /* temp dir */ }
        }

        private static T Find<T>(Window w, string name) where T : class => (T)w.FindName(name);

        [TestCase("fr", "Oui", "Non", "Autoriser", "Refuser")]
        [TestCase("ar", "نعم", "لا", "أسمح", "أرفض")]
        public void Yes_No_and_the_approval_question_are_in_the_customers_language(string lang, string yes, string no, string allow, string refuse)
        {
            _s.Localization.SetLanguage(lang);
            var ask = new ConfirmWindow("?", TranslationSource.Instance["Common_Yes"], TranslationSource.Instance["Common_No"]);
            Assert.That(Find<Button>(ask, "YesButton").Content, Is.EqualTo(yes));
            Assert.That(Find<Button>(ask, "NoButton").Content, Is.EqualTo(no));
            Assert.That(Find<Button>(ask, "NoButton").IsDefault, Is.True, "Enter answers No: nothing happens by accident");

            var join = new ConfirmWindow(string.Format(TranslationSource.Instance["Online_JoinAsk"], "Nadia", "PC-NADIA"),
                TranslationSource.Instance["Online_JoinAllow"], TranslationSource.Instance["Online_JoinRefuse"]);
            Assert.That(Find<Button>(join, "YesButton").Content, Is.EqualTo(allow));
            Assert.That(Find<Button>(join, "NoButton").Content, Is.EqualTo(refuse));
            Assert.That(Find<TextBlock>(join, "MessageText").Text, Does.Contain("Nadia"));
            _s.Localization.SetLanguage("fr");
        }

        [TestCase("fr")]
        [TestCase("ar")]
        public void The_join_code_window_shows_the_code_says_it_does_not_expire_and_copies(string lang)
        {
            _s.Localization.SetLanguage(lang);
            var w = new JoinCodeWindow("Nadia", "AB12-CD34-EF56");
            Assert.That(Find<TextBox>(w, "CodeText").Text, Is.EqualTo("AB12-CD34-EF56"));
            Assert.That(Find<TextBlock>(w, "Heading").Text, Does.Contain("Nadia"));
            string steps = Find<TextBlock>(w, "Steps").Text;
            Assert.That(steps, Does.Contain(lang == "fr" ? "n'expire pas" : "Nadia"));
            _s.Localization.SetLanguage("fr");
        }

        [Test]
        public void Change_my_password_refuses_in_words_then_changes_it_and_only_the_new_one_opens()
        {
            long id = _s.Users.Create("leila", "Leila", "Donne-par-admin1", UserRole.Payroll, null, mustChangePassword: true).Value;
            var w = new ChangePasswordWindow(_s, id, forced: true);
            Assert.That(Find<TextBlock>(w, "IntroText").Text, Is.EqualTo(TranslationSource.Instance["Pwd_Forced"]));
            Assert.That(Find<Button>(w, "CancelButton").Content, Is.EqualTo(TranslationSource.Instance["Shell_SignOut"]), "forced: the way out is to sign out");
            PasswordBox current = Find<PasswordBox>(w, "CurrentBox"), fresh = Find<PasswordBox>(w, "NewBox"), again = Find<PasswordBox>(w, "ConfirmBox");
            TextBlock error = Find<TextBlock>(w, "ErrorText");
            MethodInfo save = typeof(ChangePasswordWindow).GetMethod("Save_Click", BindingFlags.NonPublic | BindingFlags.Instance);
            void Press() { try { save.Invoke(w, new object[] { null, null }); } catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { /* DialogResult on a window not shown as a dialog: the change is already saved */ } }

            current.Password = "Donne-par-admin1"; fresh.Password = "Le-mien-2026!"; again.Password = "Le-mien-2026?";
            Press();
            Assert.That(error.Text, Is.EqualTo(TranslationSource.Instance["Pwd_Mismatch"]));

            current.Password = "faux-faux-faux"; fresh.Password = "Le-mien-2026!"; again.Password = "Le-mien-2026!";
            Press();
            Assert.That(error.Text, Does.Contain("actuel"), error.Text);
            Assert.That(current.Password, Is.Empty, "the wrong current password is cleared");

            current.Password = "Donne-par-admin1"; fresh.Password = "Le-mien-2026!"; again.Password = "Le-mien-2026!";
            Press();
            Assert.That(_s.Users.Authenticate("leila", "Le-mien-2026!").IsSuccess, Is.True, "the new one opens");
            Assert.That(_s.Users.Authenticate("leila", "Donne-par-admin1").IsFailure, Is.True, "the administrator's one no longer does");
            Assert.That(_s.Users.Get(id).MustChangePassword, Is.False);
            Assert.That(fresh.Password, Is.Empty, "nothing stays in the fields");
        }

        private sealed class PlainCipher : OptiPaie.Core.Licensing.ILocalCipher
        {
            public string Protect(string s) => s;
            public string Unprotect(string s) => s;
        }

        /// <summary>An online user's PC (no server needed: only his own password is used here).</summary>
        private OptiPaie.Services.Online.OnlineMember Member()
        {
            string dir = Path.Combine(_dir, "pc-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(OptiPaie.Services.Online.OnlineFile.Folder(dir));
            var file = new OptiPaie.Services.Online.MemberFile { Code = OptiPaie.Services.Online.OnlineCode.New().Text, UserId = 7 };
            var db = new OptiPaie.Data.Context.SqliteConnectionFactory(Path.Combine(dir, "x.db"));
            using (System.Data.SQLite.SQLiteConnection c = db.CreateOpenConnection()) new OptiPaie.Data.Migrations.MigrationRunner(c).Run();
            return new OptiPaie.Services.Online.OnlineMember(new OptiPaie.Services.Online.OnlineServer("http://127.0.0.1:9", "k"), file, dir, "PC",
                db, new PlainCipher(), OptiPaie.Common.Logging.NullLogger.Instance);
        }

        private static void Press(Window w, string handler)
        {
            MethodInfo m = w.GetType().GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance);
            try { m.Invoke(w, new object[] { null, null }); }
            catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) { /* DialogResult on a window not shown as a dialog */ }
        }

        private static void Pump(int ms)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end)
            {
                var f = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() => f.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(f);
                Thread.Sleep(20);
            }
        }

        [TestCase("fr")]
        [TestCase("ar")]
        public void On_his_PC_he_chooses_his_own_password_then_opens_with_it(string lang)
        {
            // 1.61.1: first opening (or after an office reset): he chooses one, the old one is not asked.
            _s.Localization.SetLanguage(lang);
            OptiPaie.Services.Online.OnlineMember me = Member();
            var choose = new ChangePasswordWindow(me, "R1", choose: true, afterReset: false);
            Assert.That(Find<TextBlock>(choose, "IntroText").Text, Is.EqualTo(TranslationSource.Instance["Pwd_MemberChoose"]));
            Assert.That(Find<PasswordBox>(choose, "CurrentBox").Visibility, Is.EqualTo(Visibility.Collapsed), "no current password to give");
            Assert.That(Find<Button>(choose, "CancelButton").Content, Is.EqualTo(TranslationSource.Instance["Pwd_Quit"]));
            Find<PasswordBox>(choose, "NewBox").Password = "court"; Find<PasswordBox>(choose, "ConfirmBox").Password = "court";
            Press(choose, "Save_Click");
            Assert.That(Find<TextBlock>(choose, "ErrorText").Text, Is.EqualTo(TranslationSource.Instance["User_PasswordTooShort"]));
            Find<PasswordBox>(choose, "NewBox").Password = "Karim-chez-lui-1"; Find<PasswordBox>(choose, "ConfirmBox").Password = "Karim-chez-lui-1";
            Press(choose, "Save_Click");
            Assert.That(me.CheckOwnPassword("Karim-chez-lui-1"), Is.True);
            Assert.That(me.OwnPasswordStamp, Is.EqualTo("R1"));

            Assert.That(Find<TextBlock>(new ChangePasswordWindow(me, "R2", choose: true, afterReset: true), "IntroText").Text, Is.EqualTo(TranslationSource.Instance["Pwd_MemberReset"]));

            // Every later opening: his password, a clear sentence when it is wrong.
            var signIn = new MemberSignInWindow(me, "Karim Benali");
            Assert.That(Find<TextBlock>(signIn, "WhoText").Text, Is.EqualTo(string.Format(TranslationSource.Instance["Pwd_SignInFor"], "Karim Benali")));
            Find<PasswordBox>(signIn, "PasswordBox").Password = "faux-faux-faux";
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            Press(signIn, "Open_Click");
            // The 600 000-round password check takes ~15 s on a busy PC (full suite): wait up to 2 minutes.
            for (int i = 0; i < 1200 && string.IsNullOrEmpty(Find<TextBlock>(signIn, "ErrorText").Text); i++) Pump(100);
            Assert.That(Find<TextBlock>(signIn, "ErrorText").Text, Is.EqualTo(TranslationSource.Instance["Pwd_Wrong"]));
            Assert.That(Find<PasswordBox>(signIn, "PasswordBox").Password, Is.Empty);

            // From his menu: the current one first.
            var change = new ChangePasswordWindow(me, null, choose: false, afterReset: false);
            Assert.That(Find<PasswordBox>(change, "CurrentBox").Visibility, Is.EqualTo(Visibility.Visible));
            Find<PasswordBox>(change, "CurrentBox").Password = "faux-faux-faux";
            Find<PasswordBox>(change, "NewBox").Password = "Encore-un-autre-2"; Find<PasswordBox>(change, "ConfirmBox").Password = "Encore-un-autre-2";
            Press(change, "Save_Click");
            Assert.That(Find<TextBlock>(change, "ErrorText").Text, Is.EqualTo(TranslationSource.Instance["User_WrongCurrentPassword"]));
            Find<PasswordBox>(change, "CurrentBox").Password = "Karim-chez-lui-1";
            Find<PasswordBox>(change, "NewBox").Password = "Encore-un-autre-2"; Find<PasswordBox>(change, "ConfirmBox").Password = "Encore-un-autre-2";
            Press(change, "Save_Click");
            Assert.That(me.CheckOwnPassword("Encore-un-autre-2"), Is.True);
            Assert.That(me.CheckOwnPassword("Karim-chez-lui-1"), Is.False);
            Assert.That(me.OwnPasswordStamp, Is.EqualTo("R1"), "changing it himself keeps the stamp: no extra question");
        }
    }
}
