using System.Windows.Controls;

namespace OptiPaie.Desktop.Views.Guide
{
    public partial class GuideView : UserControl
    {
        public GuideView()
        {
            InitializeComponent();
            // a new page starts at its top
            DataContextChanged += (s, e) => Hook();
            Hook();
        }

        private void Hook()
        {
            if (DataContext is ViewModels.Guide.GuideViewModel vm)
                vm.PropertyChanged += (s, e) => { if (e.PropertyName == nameof(vm.Page)) PageScroll.ScrollToTop(); };
        }
    }
}
