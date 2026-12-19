using System.Configuration;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using OptiPaie.Admin.Api;

namespace OptiPaie.Admin.Shell
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();
            var shell = new ShellViewModel();
            DataContext = shell;
            // 1.61.0: a section opened from elsewhere (a dashboard warning) lights its own menu entry.
            shell.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName != nameof(ShellViewModel.ActiveKey)) return;
                RadioButton b = Nav.Children.OfType<RadioButton>().FirstOrDefault(r => (r.CommandParameter as string) == shell.ActiveKey);
                if (b != null && b.IsChecked != true) b.IsChecked = true;
            };

            // Best-effort update check once the console is shown (never blocks).
            Loaded += async (s, e) =>
                await AdminUpdater.CheckAsync(ConfigurationManager.AppSettings["Admin.UpdateUrl"]);
        }

        /// <summary>
        /// 1.66.0: a section chosen without the mouse (a screen reader selects the button, which never runs its command) opens too.
        /// After a real click the command has already run when this looks: nothing is loaded twice.
        /// </summary>
        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            var key = (e.OriginalSource as System.Windows.Controls.RadioButton)?.CommandParameter as string;
            Dispatcher.BeginInvoke(new System.Action(() =>
            {
                if (key != null && DataContext is ShellViewModel vm && vm.ActiveKey != key) vm.NavigateCommand.Execute(key);
            }), System.Windows.Threading.DispatcherPriority.Background);
        }
    }
}
