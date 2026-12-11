using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.Desktop.Views
{
    public partial class ActivationWindow : Window
    {
        public ActivationWindow()
        {
            InitializeComponent();
            Closed += (s, e) => (DataContext as ViewModels.ActivationViewModel)?.Joining.Cancel();
        }

        // 1.61.2: the first screen speaks the customer's language: one click, kept for every later screen and PC copy.
        private void French_Click(object sender, RoutedEventArgs e) => SetLanguage(OptiPaie.Common.Constants.AppConstants.LanguageFrench);

        private void Arabic_Click(object sender, RoutedEventArgs e) => SetLanguage(OptiPaie.Common.Constants.AppConstants.LanguageArabic);

        private void SetLanguage(string code)
        {
            var services = App.Services;
            if (services == null) return;
            services.Settings.SetLanguage(code);
            services.Localization.SetLanguage(code);
            App.ApplyFlowDirection(this);
            (DataContext as ActivationViewModel)?.RefreshTexts();
        }

        // 1.62.0: the backup brought from the old PC (reinstall).
        private void ChooseBackup_Click(object sender, RoutedEventArgs e) => (DataContext as ActivationViewModel)?.ChooseBackup();

        /// <summary>The file picker for that backup (wired by the program; tests give their own).</summary>
        public static string PickBackup()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "OptiPaie (*.db)|*.db" };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        // Keep the caret at the end while the key auto-formats (dashes inserted by the VM).
        private void KeyBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            KeyBox.CaretIndex = KeyBox.Text.Length;
        }

        // The password is passed directly (never bound or stored).
        private async void Submit_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is ActivationViewModel vm)
            {
                await vm.SubmitAsync(PasswordBox.Password);
            }
        }

        private async void Password_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && DataContext is ActivationViewModel vm)
            {
                await vm.SubmitAsync(PasswordBox.Password);
            }
        }

        // Clear the inline password error as the user types (the box can't be data-bound).
        private void Password_Changed(object sender, RoutedEventArgs e)
        {
            if (DataContext is ActivationViewModel vm)
            {
                vm.OnPasswordChanged();
            }
        }
    }
}
