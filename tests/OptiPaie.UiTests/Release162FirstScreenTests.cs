using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Automation;
using System.Windows.Media;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.62.0 — the first screen keeps EVERY field (e-mail, password, company, key, joining, trial), with one main button and
    /// two small links; the sign-in screen keeps every button, and a refused password empties the box and puts the cursor back; in French and in Arabic,
    /// built on a TEMPORARY database. Nothing here reaches a server: no key is ever sent.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class Release162FirstScreenTests
    {
        private string _dir;
        private AppServices _s;

        [OneTimeSetUp]
        public void Setup()
        {
            if (Application.Current == null)
            {
                var app = new App(); // InitializeComponent only (resources); OnStartup never runs here
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            // These tests show and close real windows: closing the last one must not end the test application.
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-162first-" + Guid.NewGuid().ToString("N"));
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

        private static string[] AllTexts(DependencyObject root)
        {
            var texts = new System.Collections.Generic.List<string>();
            void Walk(DependencyObject d)
            {
                if (d is FrameworkElement fe && fe.Visibility != Visibility.Visible) return;
                if (d is TextBlock tb) texts.Add(new System.Windows.Documents.TextRange(tb.ContentStart, tb.ContentEnd).Text.Trim());
                if (d is ContentControl cc && cc.Content is string s) texts.Add(s);
                if (!(d is Visual) && !(d is System.Windows.Media.Media3D.Visual3D)) return;
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++) Walk(VisualTreeHelper.GetChild(d, i));
            }
            Walk(root);
            return texts.ToArray();
        }

        [TestCase("fr", "Commencer", "J'ai un code de mon responsable", "Je réinstalle sur un autre ordinateur")]
        [TestCase("ar", "ابدأ", "عندي رمز من مديري", "أعيد التثبيت على حاسوب آخر")]
        public void The_first_screen_keeps_every_field_with_one_main_button_and_two_small_links(string lang, string start, string code, string reinstall)
        {
            _s.Localization.SetLanguage(lang);
            var vm = new ActivationViewModel(_s, ActivationMode.Activate);
            var w = new ActivationWindow { DataContext = vm };
            w.Show();
            try
            {
                for (int i = 0; i < 50 && !w.IsLoaded; i++) Pump(100);
                Pump(200);
                string[] texts = AllTexts(w);
                // Nothing removed: e-mail, password, company, key, the main button, joining, the trial.
                foreach (string label in new[] { "Welcome_Email", "Login_Password", "Welcome_Company", "First_Key" })
                    Assert.That(texts, Has.Some.EqualTo(TranslationSource.Instance[label]), label);
                Assert.That(Find<PasswordBox>(w, "PasswordBox"), Is.Not.Null, "the password field is there");
                Assert.That(Find<PasswordBox>(w, "PasswordBox").IsVisible, Is.True);
                Assert.That(Find<TextBox>(w, "KeyBox").IsVisible, Is.True);
                Assert.That(texts, Has.Some.EqualTo(start), "one main button");
                Assert.That(texts, Has.Some.EqualTo(code), "small link: joining with a code");
                Assert.That(texts, Has.Some.EqualTo(reinstall), "small link: reinstalling");
                Assert.That(texts, Has.Some.EqualTo(vm.TrialButtonText), "the trial is still offered");

                // Nothing typed: one sentence under each field, nothing sent anywhere.
                vm.SubmitAsync(string.Empty).GetAwaiter().GetResult();
                Assert.That(vm.EmailError, Is.Not.Empty);
                Assert.That(vm.PasswordError, Is.Not.Empty);

                // « Je réinstalle »: the same fields, plus the choice of the old PC's backup.
                vm.ReinstallCommand.Execute(null);
                Pump(200);
                Assert.That(vm.IsReinstall, Is.True);
                Assert.That(Find<PasswordBox>(w, "PasswordBox").IsVisible, Is.True, "still the same fields");
                Assert.That(AllTexts(w), Has.Some.EqualTo(TranslationSource.Instance["First_ChooseBackup"]));
                vm.PickBackupFile = () => System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ancien-PC", "OptiPaie.db");
                vm.ChooseBackup();
                Assert.That(vm.BackupText, Does.Contain("OptiPaie.db"));
            }
            finally
            {
                w.Close();
                _s.Localization.SetLanguage("fr");
            }
        }

        [TestCase("fr")]
        [TestCase("ar")]
        public void A_wrong_password_is_one_sentence_the_box_is_emptied_and_the_cursor_goes_back(string lang)
        {
            _s.Localization.SetLanguage(lang);
            string user = "paie162" + lang;
            Assert.That(_s.Users.Create(user, "Samia", "Le-bon-mot-2026", UserRole.Payroll, null).IsSuccess, Is.True);
            var vm = new LoginViewModel(_s) { Identifier = user };
            var w = new LoginWindow { DataContext = vm };
            w.Show();
            try
            {
                for (int i = 0; i < 50 && !w.IsLoaded; i++) Pump(100);
                Pump(300);
                Assert.That(AllTexts(w).Any(t => t == TranslationSource.Instance["Login_UseLicenseKey"]), Is.True,
                    "the « enter with my key » button is still there (owner recovery)");
                PasswordBox box = Find<PasswordBox>(w, "PasswordBox");

                // 1.62.0 fault seen on screen: the language buttons were drawn UNDER the card (cut off). They sit above it now,
                // and nothing of the card is cut at the bottom of the window.
                var content = (FrameworkElement)w.Content;
                DependencyObject up = box;
                while (up != null && !(up is Border b && b.Width == 356)) up = VisualTreeHelper.GetParent(up);
                var card = (Border)up;
                Assert.That(card, Is.Not.Null);
                Rect cardRect = card.TransformToAncestor(content).TransformBounds(new Rect(card.RenderSize));
                foreach (string id in new[] { "LangFr", "LangAr" })
                {
                    Button lang2 = Descendants(w).OfType<Button>().Single(x => AutomationProperties.GetAutomationId(x) == id);
                    Rect r = lang2.TransformToAncestor(content).TransformBounds(new Rect(lang2.RenderSize));
                    Assert.That(r.Bottom, Is.LessThanOrEqualTo(cardRect.Top + 0.5), id + " is above the card, not under it");
                }
                Assert.That(cardRect.Bottom, Is.LessThanOrEqualTo(content.ActualHeight + 0.5), "the card is not cut at the bottom");
                box.Password = "pas-le-bon-mot";
                vm.LoginCommand.Execute(null);
                Pump(300);
                Assert.That(vm.IsError, Is.True);
                Assert.That(vm.StatusMessage, Is.EqualTo(TranslationSource.Instance["Login_Err_WrongPassword"]));
                Assert.That(box.Password, Is.Empty, "the box is emptied");
                Assert.That(box.IsKeyboardFocusWithin || box.IsFocused || FocusManager.GetFocusedElement(w) == box, Is.True, "the cursor is back in it");
                Assert.That(vm.LocalUserTypedPassword, Is.False);

                box.Password = "Le-bon-mot-2026";
                vm.LoginCommand.Execute(null);
                Assert.That(vm.LocalUserTypedPassword, Is.True);
                Assert.That(_s.Settings.Get(LoginViewModel.LastIdentifierKey, null), Is.EqualTo(user), "the name is remembered");
                Assert.That(new LoginViewModel(_s).Identifier, Is.EqualTo(user), "next time only the password is typed");
            }
            finally
            {
                try { w.Close(); } catch (InvalidOperationException) { /* already closed by the successful sign-in */ }
                _s.Session.Current = null;
                _s.Localization.SetLanguage("fr");
            }
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                yield return c;
                foreach (DependencyObject d in Descendants(c)) yield return d;
            }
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
    }
}
