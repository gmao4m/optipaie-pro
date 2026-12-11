using System.Windows;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// 1.61.0: opens the moment a user is switched online. The code used to appear under his row, below the bottom of
    /// the list, where it had to be scrolled to; it is the single thing he needs.
    /// </summary>
    public partial class JoinCodeWindow : Window
    {
        private readonly string _code;

        public JoinCodeWindow(string name, string code) : this(name, code, null) { }

        /// <summary>1.62.0: his USERNAME beside the code, so that the administrator passes on everything in one go.</summary>
        public JoinCodeWindow(string name, string code, string username)
        {
            InitializeComponent();
            _code = code ?? string.Empty;
            Heading.Text = string.Format(TranslationSource.Instance["Online_CodeFor"], name);
            CodeText.Text = _code;
            UserText.Text = username ?? string.Empty;
            UserPanel.Visibility = string.IsNullOrWhiteSpace(username) ? Visibility.Collapsed : Visibility.Visible;
            Steps.Text = string.Format(TranslationSource.Instance["Online_CodeSteps"], name, username ?? string.Empty);
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(_code);
                CopyButton.Content = TranslationSource.Instance["Online_Copied"];
            }
            catch { /* the clipboard is busy: the code stays on screen to be read out */ }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
