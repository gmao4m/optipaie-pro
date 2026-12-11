using System.Windows;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.Desktop.Views
{
    /// <summary>The single unified sign-in screen (owner email or local username).</summary>
    public partial class LoginWindow
    {
        public LoginWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                if (DataContext is LoginViewModel vm)
                {
                    vm.PasswordAccessor = () => PasswordBox.Password;
                    // 1.62.0: a refused password empties the box and puts the cursor back in it.
                    vm.PasswordRejected += () =>
                    {
                        PasswordBox.Clear();
                        PasswordBox.Focus();
                    };
                }

                // Focus the password when the identifier is pre-filled, otherwise the identifier.
                if (string.IsNullOrEmpty(IdentifierBox.Text)) IdentifierBox.Focus();
                else PasswordBox.Focus();
            };
        }

        // 1.62.0: the language is chosen on this screen and kept for every later screen.
        private void French_Click(object sender, RoutedEventArgs e) => SetLanguage(OptiPaie.Common.Constants.AppConstants.LanguageFrench);

        private void Arabic_Click(object sender, RoutedEventArgs e) => SetLanguage(OptiPaie.Common.Constants.AppConstants.LanguageArabic);

        private void SetLanguage(string code)
        {
            var services = App.Services;
            if (services == null) return;
            services.Settings.SetLanguage(code);
            services.Localization.SetLanguage(code);
            App.ApplyFlowDirection(this);
            (DataContext as LoginViewModel)?.RefreshTexts();
        }
    }
}
