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
        private readonly OptiPaie.Services.Online.OnlineMember _member; // 1.61.1: an online user's PC keeps its own password
        private readonly string _officeStamp;
        private readonly bool _askCurrent = true;

        public ChangePasswordWindow(AppServices services, long userId, bool forced)
        {
            InitializeComponent();
            _services = services;
            _userId = userId;
            IntroText.Text = L(forced ? "Pwd_Forced" : "Pwd_Intro");
            if (forced) CancelButton.Content = L("Shell_SignOut");
            Loaded += (s, e) => CurrentBox.Focus();
        }

        /// <summary>
        /// 1.61.1 — an online user's own PC. <paramref name="choose"/>: after joining, or after the administrator reset it,
        /// he chooses one without being asked the old one (« Quitter » closes the program). Otherwise he changes it from his
        /// menu with the current one. It is kept only on this PC.
        /// </summary>
        public ChangePasswordWindow(OptiPaie.Services.Online.OnlineMember member, string officeStamp, bool choose, bool afterReset)
        {
            InitializeComponent();
            _member = member;
            _officeStamp = officeStamp;
            _askCurrent = !choose;
            IntroText.Text = L(!choose ? "Pwd_Intro" : afterReset ? "Pwd_MemberReset" : "Pwd_MemberChoose");
            if (choose)
            {
                CurrentLabel.Visibility = Visibility.Collapsed;
                CurrentBox.Visibility = Visibility.Collapsed;
                CancelButton.Content = L("Pwd_Quit");
            }
            Loaded += (s, e) => { if (_askCurrent) CurrentBox.Focus(); else NewBox.Focus(); };
        }

        private static string L(string key) => TranslationSource.Instance[key];

        /// <summary>The same three rules as at the office: the current one is right, at least 10 characters, a different one.</summary>
        private bool SaveForMember()
        {
            if (_askCurrent && !_member.CheckOwnPassword(CurrentBox.Password)) { Show(L("User_WrongCurrentPassword")); CurrentBox.Clear(); CurrentBox.Focus(); return false; }
            if (NewBox.Password.Length < OptiPaie.Services.Online.OnlineMember.OwnPasswordMinLength) { Show(L("User_PasswordTooShort")); return false; }
            if (_askCurrent && NewBox.Password == CurrentBox.Password) { Show(L("User_SamePassword")); return false; }
            _member.SetOwnPassword(NewBox.Password, _askCurrent ? _member.OwnPasswordStamp : _officeStamp);
            return true;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            // Read from the fields at the moment of the click (never through a binding: see 1.60.0).
            if (NewBox.Password != ConfirmBox.Password) { Show(L("Pwd_Mismatch")); ConfirmBox.Clear(); ConfirmBox.Focus(); return; }
            if (_member != null)
            {
                if (!SaveForMember()) return;
                CurrentBox.Clear(); NewBox.Clear(); ConfirmBox.Clear();
                DialogResult = true;
                return;
            }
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
