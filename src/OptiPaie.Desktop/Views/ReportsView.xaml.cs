using System.Windows.Controls;

namespace OptiPaie.Desktop.Views
{
    /// <summary>Reports Center.</summary>
    public partial class ReportsView : UserControl
    {
        public ReportsView()
        {
            InitializeComponent();
        }

        /// <summary>1.64.0: « Exporter » opens its two formats under the button.</summary>
        private void OnExportClick(object sender, System.Windows.RoutedEventArgs e)
        {
            ContextMenu menu = ExportButton.ContextMenu;
            if (menu == null) return;
            menu.PlacementTarget = ExportButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.FlowDirection = FlowDirection;
            menu.IsOpen = true;
        }
    }
}
