using System.Windows;

namespace OptiPaie.Desktop.Views
{
    /// <summary>1.57.0 « Lier une pointeuse » — all logic is in TimeClockViewModel.</summary>
    public partial class TimeClockWindow : Window
    {
        public TimeClockWindow()
        {
            InitializeComponent();
            // 1.58.0 — closing never waits for a device: every call still running is cancelled (its line closed).
            Closing += (s, e) => (DataContext as OptiPaie.Desktop.ViewModels.Attendance.TimeClockViewModel)?.Cancel();
        }
    }
}
