namespace OptiPaie.Desktop.Views
{
    /// <summary>Admin screen for managing local user accounts and the login gate.</summary>
    public partial class UsersWindow
    {
        public UsersWindow()
        {
            InitializeComponent();
            DataContextChanged += (s, e) =>
                OnlineColumn.Visibility = (DataContext as ViewModels.UsersViewModel)?.CanBeOnline == true
                    ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        }
    }
}
