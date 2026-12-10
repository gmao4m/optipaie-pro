using System;
using System.Windows;
using OptiPaie.Desktop.Localization;
using OptiPaie.Services.Online;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// 1.61.1 — an online user's PC opens only with his own password (kept on this PC, never at the office).
    /// A wrong password costs a short wait that grows, so it cannot be guessed quickly.
    /// </summary>
    public partial class MemberSignInWindow : Window
    {
        private readonly OnlineMember _member;
        private int _failures;

        public MemberSignInWindow(OnlineMember member, string displayName)
        {
            InitializeComponent();
            _member = member;
            WhoText.Text = string.Format(L("Pwd_SignInFor"), displayName);
            Loaded += (s, e) => PasswordBox.Focus();
        }

        private static string L(string key) => TranslationSource.Instance[key];

        private async void Open_Click(object sender, RoutedEventArgs e)
        {
            string typed = PasswordBox.Password; // read at the click (see 1.60.0)
            OpenButton.IsEnabled = false;
            bool ok = await System.Threading.Tasks.Task.Run(() => _member.CheckOwnPassword(typed));
            if (ok) { PasswordBox.Clear(); DialogResult = true; return; }
            _failures++;
            ErrorText.Text = L("Pwd_Wrong");
            ErrorText.Visibility = Visibility.Visible;
            PasswordBox.Clear();
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(Math.Min(30, _failures < 3 ? 0 : 2 * (_failures - 2))));
            OpenButton.IsEnabled = true;
            PasswordBox.Focus();
        }

        private void Quit_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
