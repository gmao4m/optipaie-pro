using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using OptiPaie.Desktop.ViewModels.Attendance;

namespace OptiPaie.Desktop.Views
{
    /// <summary>
    /// The Attendance Matrix. The frozen identity columns and one colour column per day
    /// are generated in code (the day count changes with the month), each cell wired to
    /// the view model's paint command. The DataGrid virtualises rows and columns, so the
    /// grid stays fast for hundreds of employees.
    /// </summary>
    public partial class AttendanceMatrixView : UserControl
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        // Parse each runtime DataTemplate ONCE per process and reuse it. A day-column template
        // binds to Cells[index]; the binding is identical for a given index across months and
        // view instances, so the cache is keyed by index. This removes the repeated
        // XamlReader.Parse on every open/month-change (the identity templates are parsed once).
        // Templates are UI-thread objects reused read-only, which DataTemplates support by design.
        private static readonly System.Collections.Generic.Dictionary<int, DataTemplate> DayTemplateCache =
            new System.Collections.Generic.Dictionary<int, DataTemplate>();
        private static DataTemplate _nameTemplate;

        private AttendanceMatrixViewModel _vm;
        // Remember what the columns were last built for: rebuilding them runs XamlReader.Parse once per
        // day column (the dominant open cost). The day columns only change when the month/year changes;
        // a department/company/search/refresh keeps the same days, so we skip the rebuild then.
        private int _builtYear = -1, _builtMonth = -1, _builtDays = -1;
        private DateTime _builtFirst;

        public AttendanceMatrixView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        /// <summary>The hours popup opens with the cursor already in the hours box: type, Enter.</summary>
        private void OnHoursPopupOpened(object sender, EventArgs e)
        {
            if (!(sender is System.Windows.Controls.Primitives.Popup popup) || popup.Child == null) return;
            TextBox box = FindHoursBox(popup.Child);
            if (box == null) return;
            box.Dispatcher.BeginInvoke(new Action(() =>
            {
                box.Focus();
                System.Windows.Input.Keyboard.Focus(box);
                box.SelectAll();
            }), System.Windows.Threading.DispatcherPriority.Input);
        }

        private static TextBox FindHoursBox(DependencyObject root)
        {
            if (root is TextBox t && Equals(t.Tag, "hours")) return t;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                TextBox found = FindHoursBox(VisualTreeHelper.GetChild(root, i));
                if (found != null) return found;
            }
            if (root is FrameworkElement fe)
            {
                foreach (object child in LogicalTreeHelper.GetChildren(fe))
                {
                    if (child is DependencyObject d)
                    {
                        TextBox found = FindHoursBox(d);
                        if (found != null) return found;
                    }
                }
            }
            return null;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm != null) _vm.LayoutChanged -= OnLayoutChanged;
            _vm = e.NewValue as AttendanceMatrixViewModel;
            if (_vm != null)
            {
                _vm.LayoutChanged += OnLayoutChanged;
                _builtYear = _builtMonth = _builtDays = -1; // force a build for the new VM
                BuildColumns();
            }
        }

        private void OnLayoutChanged(object sender, EventArgs e) => BuildColumns();

        private void BuildColumns()
        {
            if (_vm == null) return;

            // Skip the costly column rebuild when the day layout is unchanged (same month/year/day-count
            // and columns already present) — e.g. a department switch, a refresh, a bulk edit.
            string week = WeekKey(_vm.LoadedCalendar);
            if (_vm.SelectedYear == _builtYear && _vm.SelectedMonth == _builtMonth &&
                _vm.DayCount == _builtDays && _vm.FirstDay == _builtFirst && week == _builtWeek && Grid.Columns.Count > 0)
            {
                return;
            }
            _builtWeek = week;
            _builtYear = _vm.SelectedYear;
            _builtMonth = _vm.SelectedMonth;
            _builtDays = _vm.DayCount;
            _builtFirst = _vm.FirstDay;

            Grid.Columns.Clear();
            Grid.Columns.Add(TextColumn("N°", "Number", 56));
            Grid.Columns.Add(NameColumn());
            Grid.Columns.Add(TextColumn(L("Att_Col_Department"), "Department", 130));
            Grid.Columns.Add(TextColumn(L("Employee_Poste"), "Position", 190));
            Grid.FrozenColumnCount = 4;

            // 1.59.0: the column is tinted on the COMPANY's rest days (each cell still follows its employee).
            // 1.64.0: the week the last load read - never a database read here, while WPF lays the screen out.
            _companyWeek = _vm.LoadedCalendar;
            for (int day = 1; day <= _vm.DayCount; day++)
            {
                Grid.Columns.Add(DayColumn(day));
            }
        }

        // -- fixed columns -----------------------------------------------------

        private static DataGridTextColumn TextColumn(string header, string path, double width)
        {
            return new DataGridTextColumn
            {
                Header = header,
                Binding = new System.Windows.Data.Binding(path),
                Width = new DataGridLength(width),
                IsReadOnly = true
            };
        }

        /// <summary>Employee name column; a double-click opens the attendance history.</summary>
        private static DataGridTemplateColumn NameColumn()
        {
            string xaml =
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
                "<Border Background='Transparent' Cursor='Hand' ToolTip='" + System.Security.SecurityElement.Escape(OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_DoubleClickHistory"]) + "'>" +
                "<Border.InputBindings>" +
                "<MouseBinding MouseAction='LeftDoubleClick' " +
                "Command='{Binding DataContext.EmployeeDetailCommand, RelativeSource={RelativeSource AncestorType={x:Type DataGrid}}}' " +
                "CommandParameter='{Binding}' /></Border.InputBindings>" +
                "<TextBlock Text='{Binding Name}' VerticalAlignment='Center' Margin='6,0,0,0' TextTrimming='CharacterEllipsis' /></Border></DataTemplate>";

            return new DataGridTemplateColumn
            {
                Header = L("Payroll_Employee"),
                Width = new DataGridLength(190),
                CellTemplate = _nameTemplate ?? (_nameTemplate = (DataTemplate)XamlReader.Parse(xaml))
            };
        }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        // -- one colour column per day ----------------------------------------

        private OptiPaie.Core.Entities.CompanyWorkCalendar _companyWeek;
        private string _builtWeek;

        /// <summary>Which days the company works, as a short key: the columns are rebuilt only when it changes.</summary>
        private static string WeekKey(OptiPaie.Core.Entities.CompanyWorkCalendar c)
        {
            if (c == null) c = new OptiPaie.Core.Entities.CompanyWorkCalendar(); // same key as a company on the default week: no extra rebuild
            var b = new System.Text.StringBuilder(7);
            foreach (DayOfWeek d in new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday })
                b.Append(c.IsWorkDay(d) ? '1' : '0');
            return b.ToString();
        }

        private DataGridTemplateColumn DayColumn(int day)
        {
            DateTime date = _vm.FirstDay.AddDays(day - 1); // 1.67.0: column 1 is the first day of the pay period
            bool weekend = !(_companyWeek ?? new OptiPaie.Core.Entities.CompanyWorkCalendar()).IsWorkDay(date.DayOfWeek);
            int index = day - 1;

            return new DataGridTemplateColumn
            {
                Header = DayHeader(date.Day, date, weekend),
                Width = new DataGridLength(30),
                CanUserResize = false,
                CellTemplate = DayCellTemplate(index)
            };
        }

        /// <summary>The cached day-cell template for a column index (parsed once per index per process).</summary>
        private static DataTemplate DayCellTemplate(int index)
        {
            if (DayTemplateCache.TryGetValue(index, out DataTemplate cached))
            {
                return cached;
            }

            string tmpl =
                "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' " +
                "xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" +
                "<Border Background='{Binding Cells[I].Background}' ToolTip='{Binding Cells[I].Tooltip}' " +
                "BorderBrush='{DynamicResource Border}' BorderThickness='0,0,1,0' Cursor='Hand'>" +
                "<Border.InputBindings>" +
                "<MouseBinding MouseAction='LeftClick' " +
                "Command='{Binding DataContext.PaintCellCommand, RelativeSource={RelativeSource AncestorType={x:Type DataGrid}}}' " +
                "CommandParameter='{Binding Cells[I]}' /></Border.InputBindings>" +
                "<TextBlock Text='{Binding Cells[I].Letter}' HorizontalAlignment='Center' VerticalAlignment='Center' " +
                "FontSize='10.5' FontWeight='SemiBold' Foreground='{Binding Cells[I].Ink}' /></Border></DataTemplate>";
            tmpl = tmpl.Replace("Cells[I]", "Cells[" + index.ToString(CultureInfo.InvariantCulture) + "]");

            var template = (DataTemplate)XamlReader.Parse(tmpl);
            DayTemplateCache[index] = template;
            return template;
        }

        /// <summary>Plain day header: the day number and its weekday letter. No bulk action.</summary>
        private object DayHeader(int day, DateTime date, bool weekend)
        {
            var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            panel.Children.Add(new TextBlock
            {
                Text = day.ToString(CultureInfo.InvariantCulture),
                HorizontalAlignment = HorizontalAlignment.Center,
                FontWeight = FontWeights.SemiBold,
                FontSize = 11
            });
            panel.Children.Add(new TextBlock
            {
                Text = OptiPaie.Desktop.Localization.UiNames.ShortDay(date.DayOfWeek, Fr.DateTimeFormat.GetShortestDayName(date.DayOfWeek)),
                HorizontalAlignment = HorizontalAlignment.Center,
                FontSize = 9,
                Foreground = weekend ? Brushes.Firebrick : (Brush)new SolidColorBrush(Color.FromRgb(0x8A, 0x94, 0xA2))
            });

            return panel;
        }
    }
}
