using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using NUnit.Framework;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.60.0 — the users screen's password field. In 1.59.0 what was typed never reached the check:
    /// every new user and every reset was refused as « trop court ». The tests type into the REAL
    /// PasswordBox of the REAL window and press the REAL buttons (only the success path is driven:
    /// a refusal opens a dialog, which a test host must never show).
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class UsersPasswordFieldTests
    {
        private string _dir;
        private AppServices _s;

        [OneTimeSetUp]
        public void Setup()
        {
            if (Application.Current == null)
            {
                var app = new App();
                MethodInfo init = typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance);
                init?.Invoke(app, null);
            }
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-userspw-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            _s = CompositionRoot.Build(new OptiPaie.Common.Configuration.AppConfiguration(_dir, "fr"));
        }

        [OneTimeTearDown]
        public void Cleanup()
        {
            try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); } catch { /* best-effort */ }
            try { Directory.Delete(_dir, true); } catch (IOException) { /* temp dir */ }
        }

        private static PasswordBox Field(UsersWindow w) => (PasswordBox)w.FindName("NewPasswordBox");

        [Test]
        public void WhatIsTypedInTheField_IsWhatIsSaved_ForANewUserAndForAReset()
        {
            var vm = new UsersViewModel(_s);
            var w = new UsersWindow { DataContext = vm };
            PasswordBox box = Field(w);
            Assert.That(box, Is.Not.Null, "the users window has its password field");

            // Spaces, accents and Arabic letters: kept exactly as typed, exactly as the sign-in reads them.
            const string typed = "Été 2026 كلمة";
            box.Password = typed;
            Assert.That(vm.PasswordAccessor?.Invoke(), Is.EqualTo(typed),
                "the value of the field reaches the screen's code at the moment of the click (it was always empty in 1.59.0)");

            vm.NewUsername = "paie.test";
            vm.NewFullName = "Agent de test";
            vm.NewRole = vm.Roles.First(r => r.Value == UserRole.Payroll);
            vm.AddCommand.Execute(null);

            var created = _s.Users.GetAll().SingleOrDefault(u => u.Username == "paie.test");
            Assert.That(created, Is.Not.Null, "the user was created from the typed password");
            Assert.That(box.Password, Is.Empty, "the field is emptied after the user is created");
            Assert.That(_s.Users.Authenticate("paie.test", typed).IsSuccess, Is.True, "he signs in with what was typed");
            Assert.That(_s.Users.Authenticate("paie.test", typed.Trim() + "x").IsSuccess, Is.False);

            // « Réinitialiser le mot de passe » reads the same field.
            vm.Selected = vm.Users.First(u => u.Username == "paie.test");
            box.Password = "Nouveau-mot-2026";
            vm.ResetPasswordCommand.Execute(null);
            Assert.That(box.Password, Is.Empty, "the field is emptied after the reset");
            Assert.That(_s.Users.Authenticate("paie.test", "Nouveau-mot-2026").IsSuccess, Is.True, "he signs in with the new one");
            Assert.That(_s.Users.Authenticate("paie.test", typed).IsSuccess, Is.False, "the old one no longer works");
            w.Close();
        }

        [Test]
        public void TheRefusalSentence_SaysTheRealMinimum_InBothLanguages()
        {
            Assert.That(_s.Users.Create("court", "x", "abc", UserRole.ReadOnly, null).ErrorCode, Is.EqualTo("User_PasswordTooShort"));
            var rm = new System.Resources.ResourceManager("OptiPaie.Localization.Resources.Strings", typeof(OptiPaie.Localization.LocalizationService).Assembly);
            string fr = rm.GetString("User_PasswordTooShort", new System.Globalization.CultureInfo("fr"));
            string ar = rm.GetString("User_PasswordTooShort", new System.Globalization.CultureInfo("ar"));
            string min = OptiPaie.Services.UserService.MinPasswordLength.ToString();
            Assert.That(fr, Does.Contain(min), fr);
            Assert.That(ar, Does.Contain(min), ar);
        }
    }
}
