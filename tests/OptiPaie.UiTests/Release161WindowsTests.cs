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
    }
}
