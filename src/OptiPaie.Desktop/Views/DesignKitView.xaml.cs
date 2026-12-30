using System.Windows.Controls;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.Desktop.Views
{
    /// <summary>1.72.0: the design kit on one screen (not in the menu; rendered by the UI tests).</summary>
    public partial class DesignKitView : UserControl
    {
        public DesignKitView()
        {
            InitializeComponent();
            var T = TranslationSource.Instance;
            DemoGrid.ItemsSource = new[]
            {
                new { Name = "BENALI Karim", Post = T["Kit_Demo_ColPost"] == "المنصب" ? "محاسب" : "Comptable", Salary = "45\u00A0000,00", Hired = "02/01/2023", State = T["Kit_Demo_ChipPresent"], Kind = "success" },
                new { Name = "HAMIDI Samira", Post = T["Kit_Demo_ColPost"] == "المنصب" ? "سكرتيرة" : "Secrétaire", Salary = "38\u00A0500,00", Hired = "15/03/2024", State = T["Kit_Demo_ChipLate"], Kind = "pending" },
                new { Name = "MEZIANE Nabil", Post = T["Kit_Demo_ColPost"] == "المنصب" ? "سائق" : "Chauffeur", Salary = "32\u00A0000,00", Hired = "01/09/2025", State = T["Kit_Demo_ChipAbsent"], Kind = "danger" },
                new { Name = "LARBI Amina", Post = T["Kit_Demo_ColPost"] == "المنصب" ? "مسؤولة الموارد البشرية" : "Responsable RH", Salary = "62\u00A0000,00", Hired = "10/06/2021", State = T["Kit_Demo_ChipPaid"], Kind = "success" },
            };
        }
    }
}
