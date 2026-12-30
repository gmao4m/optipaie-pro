using System.Windows;
using System.Windows.Media;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// 1.61.0: a yes/no question with buttons in the program's language (« Oui / Non », « نعم / لا », or a named
    /// action such as « Autoriser / Refuser »). « Non » is the default: Enter or Escape never says yes by accident.
    /// 1.72.0: also the program's one notice window (<see cref="Notice"/>): information, a problem, a warning.
    /// </summary>
    public partial class ConfirmWindow : Window
    {
        private string _copyText;

        public ConfirmWindow(string message, string yes, string no, bool danger = false)
        {
            InitializeComponent();
            MessageText.Text = message;
            YesButton.Content = yes;
            NoButton.Content = no;
            if (danger) YesButton.Style = (Style)FindResource("DangerButton");
            Loaded += (s, e) => NoButton.Focus();
        }

        /// <summary>One message, one button. <paramref name="kind"/>: info · warning · error. With
        /// <paramref name="copyText"/>, a quiet « Copier le détail pour le support » puts the technical detail on the
        /// clipboard instead of showing it.</summary>
        public static ConfirmWindow Notice(string message, string ok, string kind, string copyLabel = null, string copyText = null)
        {
            var w = new ConfirmWindow(message, ok, ok);
            w.NoButton.Visibility = Visibility.Collapsed;
            w.YesButton.IsDefault = true;
            w.YesButton.IsCancel = true;
            w.SignBorder.Visibility = Visibility.Visible;
            string soft = "StatusInfoSoft", text = "StatusInfoText", sign = "i";
            if (kind == "error") { soft = "StatusDangerSoft"; text = "StatusDangerText"; sign = "!"; }
            else if (kind == "warning") { soft = "StatusPendingSoft"; text = "StatusPendingText"; sign = "!"; }
            w.SignBorder.SetResourceReference(BackgroundProperty, soft);
            w.SignText.SetResourceReference(ForegroundProperty, text);
            w.SignText.Text = sign;
            if (!string.IsNullOrEmpty(copyText) && !string.IsNullOrEmpty(copyLabel))
            {
                w._copyText = copyText;
                w.ExtraButton.Content = copyLabel;
                w.ExtraButton.Visibility = Visibility.Visible;
            }
            w.Loaded += (s, e) => w.YesButton.Focus();
            return w;
        }

        private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;

        private void Extra_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(_copyText ?? ""); ExtraButton.Content = "✓ " + ExtraButton.Content; ExtraButton.IsEnabled = false; }
            catch { /* the clipboard can be held by another program: the detail is in the journal anyway */ }
        }
    }
}
