using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OptiPaie.Desktop.ViewModels;

namespace OptiPaie.Desktop.Views
{
    /// <summary>« Primes fixes »: a value typed in a row is saved on Enter (or on leaving the cell).</summary>
    public partial class StandingPrimesWindow : Window
    {
        public StandingPrimesWindow()
        {
            InitializeComponent();
        }

        private void OnValueKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter && e.Key != Key.Return) return;
            if ((sender as FrameworkElement)?.DataContext is StandingRowItem row) row.Commit();
            e.Handled = true;
        }

        private void OnValueLostFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is StandingRowItem row) row.Commit();
        }

        /// <summary>After « Tout cocher » the cursor goes to the value box: type, Enter — done.</summary>
        private void OnCheckAllClick(object sender, RoutedEventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                BulkBox.Focus();
                Keyboard.Focus(BulkBox);
                BulkBox.SelectAll();
            }), DispatcherPriority.Input);
        }
    }
}
