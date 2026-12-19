using System.IO;
using NUnit.Framework;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// Guards the sidebar sign-out control so it cannot vanish silently again. MainWindow cannot be
    /// constructed head-less (its ctor builds a ShellViewModel that needs the composed services), so
    /// this asserts, at the XAML-source level, that MainWindow still declares the sign-out Button —
    /// bound to <c>SignOutCommand</c>, labelled with the <c>Shell_SignOut</c> resource, and with its
    /// visibility bound to <c>CanSignOut</c> (shown only when there is a session to end, never
    /// hard-collapsed). Deleting or renaming any of these fails the test.
    /// </summary>
    [TestFixture]
    public sealed class SignOutControlPresenceTests
    {
        private static string MainWindowXaml()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OptiPaie.sln"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "repository root (OptiPaie.sln) not found");
            string path = Path.Combine(dir.FullName, "src", "OptiPaie.Desktop", "Shell", "MainWindow.xaml");
            Assert.That(File.Exists(path), Is.True, "MainWindow.xaml not found at " + path);
            return File.ReadAllText(path);
        }

        [Test]
        public void MainWindow_DeclaresTheSignOutButton_BoundAndLabelled()
        {
            string xaml = MainWindowXaml();

            Assert.That(xaml, Does.Contain("Command=\"{Binding SignOutCommand}\""),
                "The sidebar sign-out Button (Command=SignOutCommand) is missing from MainWindow — it must not vanish silently.");
            Assert.That(xaml, Does.Contain("Shell_SignOut"),
                "The sign-out button must keep its localized label (Shell_SignOut), so it stays labelled for what it does.");
            Assert.That(xaml, Does.Contain("{Binding CanSignOut"),
                "The sign-out button's visibility must stay bound to CanSignOut (shown when a session exists), never hard-coded.");
        }

        /// <summary>1.65.0: « Créer un propriétaire » is the office's. On an online user's PC (its copy never carries the
        /// office's account, so it looks like « data without an owner ») the entry was shown from 1.63.0 to 1.64.4.</summary>
        [Test]
        public void An_online_users_PC_never_offers_the_owner_account()
        {
            string root = Path.GetFullPath(Path.Combine(MainWindowFolder(), ".."));
            string shell = File.ReadAllText(Path.Combine(root, "Shell", "ShellViewModel.cs"));
            string can = shell.Substring(shell.IndexOf("public bool CanCreateOwner", System.StringComparison.Ordinal), 400);
            Assert.That(can, Does.Contain("_services.OnlineMember != null) return false"), "the menu entry");
            string app = File.ReadAllText(Path.Combine(root, "App.xaml.cs"));
            string open = app.Substring(app.IndexOf("public bool CreateOwnerAccountFromMenu", System.StringComparison.Ordinal), 400);
            Assert.That(open, Does.Contain("Services.OnlineMember != null"), "the window itself");
        }

        private static string MainWindowFolder()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OptiPaie.sln"))) dir = dir.Parent;
            return Path.Combine(dir.FullName, "src", "OptiPaie.Desktop", "Shell");
        }
    }
}
