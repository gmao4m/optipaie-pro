namespace OptiPaie.Desktop.Views
{
    /// <summary>Admin screen for managing local user accounts and the login gate.</summary>
    public partial class UsersWindow
    {
        public UsersWindow()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
            {
                var vm = DataContext as ViewModels.UsersViewModel;
                OnlineColumn.Visibility = vm?.CanBeOnline == true
                    ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
                if (vm == null) return;
                // 1.60.0: the password is read from the field at the moment « Ajouter » / « Réinitialiser » is pressed.
                vm.PasswordAccessor = () => NewPasswordBox.Password;
                vm.ClearPassword = () => NewPasswordBox.Clear();
            };
        }
    }
}
