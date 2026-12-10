using System.Windows;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// 1.61.0 « Changer mon mot de passe »: the signed-in user types his current password, then his new one twice.
    /// Opened from the menu, and by force at sign-in after an administrator reset (then « Annuler » signs out).
    /// The administrator never sees the result: only a salted hash is kept.
    /// </summary>
    public partial class ChangePasswordWindow : Window
    {
        private readonly AppServices _services;
        private readonly long _userId;

        public ChangePasswordWindow(AppServices services, long userId, bool forced)
        {
            InitializeComponent();
            _services = services;
            _userId = userId;
            IntroText.Text = L(forced ? "Pwd_Forced" : "Pwd_Intro");
            if (forced) CancelButton.Content = L("Shell_SignOut");
            Loaded += (s, e) => CurrentBox.Focus();
        }

        private static string L(string key) => TranslationSource.Instance[key];

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Read from the fields at the moment of the click (never through a binding: see 1.60.0).
            if (NewBox.Password != ConfirmBox.Password) { Show(L("Pwd_Mismatch")); ConfirmBox.Clear(); ConfirmBox.Focus(); return; }
            Result r = _services.Users.ChangeOwnPassword(_userId, CurrentBox.Password, NewBox.Password);
            if (r.IsFailure)
            {
                Show(OptiPaie.Desktop.Localization.ResultText.Localize(_services.Localization, r.Error, r.ErrorCode));
                if (r.ErrorCode == "User_WrongCurrentPassword") { CurrentBox.Clear(); CurrentBox.Focus(); }
                return;
            }
            CurrentBox.Clear(); NewBox.Clear(); ConfirmBox.Clear();
            DialogResult = true;
        }

        private void Show(string text)
        {
            ErrorText.Text = text;
            ErrorText.Visibility = Visibility.Visible;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
