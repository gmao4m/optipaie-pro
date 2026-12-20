using System.Windows;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// 1.61.0: a yes/no question with buttons in the program's language (« Oui / Non », « نعم / لا », or a named
    /// action such as « Autoriser / Refuser »). « Non » is the default: Enter or Escape never says yes by accident.
    /// </summary>
    public partial class ConfirmWindow : Window
    {
        public ConfirmWindow(string message, string yes, string no, bool danger = false)
        {
            InitializeComponent();
            MessageText.Text = message;
            YesButton.Content = yes;
            NoButton.Content = no;
            if (danger) YesButton.Style = (Style)FindResource("DangerButton");
            Loaded += (s, e) => NoButton.Focus();
        }

        private void Yes_Click(object sender, RoutedEventArgs e) => DialogResult = true;

        private void No_Click(object sender, RoutedEventArgs e) => DialogResult = false;
    }
}
