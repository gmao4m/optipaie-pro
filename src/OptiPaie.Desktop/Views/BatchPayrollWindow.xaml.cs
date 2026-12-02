using System.Windows;

namespace OptiPaie.Desktop.Views
{
    /// <summary>Company-wide payroll run dialog. See <see cref="ViewModels.BatchPayrollViewModel"/>.</summary>
    public partial class BatchPayrollWindow : Window
    {
        public BatchPayrollWindow()
        {
            InitializeComponent();
            // 1.50.0: never taller than the screen's usable area (1366 x 768 with a taskbar): the
            // loans panel and the run button stay visible; the employee list scrolls instead.
            double usable = SystemParameters.WorkArea.Height;
            if (usable > 0 && Height > usable) Height = usable;
            MaxHeight = usable > 0 ? usable : double.PositiveInfinity;
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();
    }
}
