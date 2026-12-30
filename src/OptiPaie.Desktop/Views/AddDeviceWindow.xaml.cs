using System.Windows;

namespace OptiPaie.Desktop.Views
{
    /// <summary>1.71.0 « Ajouter une pointeuse » in three steps — all logic is in AddDeviceViewModel.</summary>
    public partial class AddDeviceWindow : Window
    {
        public AddDeviceWindow()
        {
            InitializeComponent();
            Closing += (s, e) => (DataContext as OptiPaie.Desktop.ViewModels.Attendance.AddDeviceViewModel)?.Cancel();
        }
    }
}
