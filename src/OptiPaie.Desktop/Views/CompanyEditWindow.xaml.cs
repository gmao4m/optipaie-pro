using System.Windows;

namespace OptiPaie.Desktop.Views
{
    public partial class CompanyEditWindow : Window
    {
        public CompanyEditWindow()
        {
            InitializeComponent();
            Loaded += (s, e) =>
            {
                // 1.64.0: opened from « N° employeur CNAS manquant »: scroll to that field and put the cursor in it.
                if (DataContext is ViewModels.CompanyEditViewModel vm && vm.FocusField == Common.CompanyFix.CnasEmployerField)
                {
                    CnasEmployerNumberBox.BringIntoView();
                    CnasEmployerNumberBox.Focus();
                    System.Windows.Input.Keyboard.Focus(CnasEmployerNumberBox);
                }
            };
        }
    }
}
