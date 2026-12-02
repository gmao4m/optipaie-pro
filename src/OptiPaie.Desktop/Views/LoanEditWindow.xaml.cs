using System;
using System.Windows;
using System.Windows.Input;

namespace OptiPaie.Desktop.Views
{
    /// <summary>Loan editor.</summary>
    public partial class LoanEditWindow : Window
    {
        public LoanEditWindow()
        {
            InitializeComponent();
            Loaded += (s, e) => { if (EmployeeBox.IsEnabled) EmployeeBox.Focus(); };
        }

        /// <summary>
        /// 1.50.0: once the employee is picked, the cursor goes straight to the amount - typing it
        /// needs no extra click (the dialog's other fields are already filled for an advance).
        /// </summary>
        private void EmployeeBox_DropDownClosed(object sender, EventArgs e)
        {
            if (EmployeeBox.SelectedItem == null || !EmployeeBox.IsEnabled) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                AmountBox.Focus();
                Keyboard.Focus(AmountBox);
                AmountBox.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }
}
