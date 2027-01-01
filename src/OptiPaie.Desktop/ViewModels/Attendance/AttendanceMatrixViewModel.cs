using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// The Attendance Matrix — one professional, Excel-like screen to manage the whole
    /// company's month. Employees are rows; every day of the month is a colour-coded
    /// column. Pick a status "brush", click cells (or a day header, or bulk over the
    /// selected employees) and it auto-saves. KPIs update live; payroll consumes the
    /// same records. Built for hundreds of employees (the grid virtualises).
    /// </summary>
    public sealed class AttendanceMatrixViewModel : ObservableObject, IActivable, IReloadable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static string AllDepartments => OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? "كل الأقسام" : "Tous les départements";

        private readonly AppServices _services;
        private readonly List<MatrixRowViewModel> _allRows = new List<MatrixRowViewModel>();

        private Company _selectedCompany;
        private string _selectedDepartment = AllDepartments;
        private int _selectedMonth = DateTime.Today.Month;
        private int _selectedYear = DateTime.Today.Year;
        private string _search = string.Empty;
        private StatusBrushViewModel _selectedBrush;
        private AttendanceStatus? _statusFilter;
        private int _dayCount = DateTime.DaysInMonth(DateTime.Today.Year, DateTime.Today.Month);
        private OptiPaie.Core.Payroll.PayWindow _window = OptiPaie.Core.Payroll.PayWindow.Calendar(DateTime.Today.Year, DateTime.Today.Month);
        private string _statusMessage = string.Empty;
        private bool _loading;

        // KPI strings (formatted for direct binding).
        private string _kpiAttendance = "0 %", _kpiAbsence = "0 %", _kpiLate = "0 %";
        private string _kpiWorkingDays = "0", _kpiPresentToday = "0", _kpiOnLeave = "0", _kpiOnMission = "0", _kpiEmployees = "0";

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public AttendanceMatrixViewModel(AppServices services)
        {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this,
                () => (string.IsNullOrWhiteSpace(Search) ? 0 : 1) + (_statusFilter.HasValue ? 1 : 0) + (string.Equals(SelectedDepartment, AllDepartments, StringComparison.Ordinal) ? 0 : 1),
                () => { Search = string.Empty; SelectedStatusFilter = StatusFilters.FirstOrDefault(o => o.Status == null); SelectedDepartment = AllDepartments; },
                nameof(Search), nameof(SelectedStatusFilter), nameof(SelectedDepartment));

            _services = services;
            Daily = new AttendanceDailyViewModel(services);
            ReportsCommand = new RelayCommand(OpenReports);
            TimeClockCommand = new RelayCommand(OpenTimeClock, () => _services.TimeClock != null);
            PointageSettingsCommand = new RelayCommand(OpenPointageSettings, () => _services.TimeClock != null && (_selectedCompany ?? _services.CompanyContext.Active) != null);
            RetrySyncCommand = new RelayCommand(() => { TimeClockLabel = TimeClockProblem ? Tr("Lecture en cours…", "جارٍ القراءة…") : TimeClockLabel; _ = OptiPaie.Desktop.Composition.PointageSync.RunAsync(); });
            OptiPaie.Desktop.Composition.PointageSync.Changed += RefreshTimeClockLine;

            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            for (int y = DateTime.Today.Year - 5; y <= DateTime.Today.Year + 1; y++) Years.Add(y);

            foreach (AttendanceStatus s in AttendanceAppearance.Palette)
            {
                Palette.Add(new StatusBrushViewModel(s));
            }
            Palette.Add(StatusBrushViewModel.Eraser()); // the "gomme" — clears a mispainted cell
            _selectedBrush = Palette.FirstOrDefault(b => b.Status == AttendanceStatus.Present && !b.IsEraser);
            if (_selectedBrush != null) _selectedBrush.IsSelected = true;

            StatusFilters.Add(new StatusFilterOption(OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? "كل الحالات" : "Tous les statuts", null));
            foreach (AttendanceStatus s in AttendanceAppearance.Palette)
            {
                StatusFilters.Add(new StatusFilterOption(AttendanceAppearance.Label(s), s));
            }
            SelectedStatusFilter = StatusFilters[0];

            SelectBrushCommand = new RelayCommand(p => SelectBrush(p as StatusBrushViewModel));
            PaintCellCommand = new RelayCommand(p => PaintCell(p as MatrixCellViewModel));
            EmployeeDetailCommand = new RelayCommand(p => OpenEmployeeDetail(p as MatrixRowViewModel));
            SettingsCommand = new RelayCommand(OpenSettings);
            WorkCalendarCommand = new RelayCommand(OpenWorkCalendar);
            WorkWeeksCommand = new RelayCommand(OpenWorkWeeks, () => (_selectedCompany ?? _services.CompanyContext.Active) != null);
            RefreshCommand = new RelayCommand(Load);
            TodayCommand = new RelayCommand(GoToday);
        }

        /// <summary>Raised after the rows/day-count are rebuilt so the view regenerates columns.</summary>
        public event EventHandler LayoutChanged;

        public ObservableCollection<Company> Companies { get; } = new ObservableCollection<Company>();
        public ObservableCollection<string> Departments { get; } = new ObservableCollection<string>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<StatusBrushViewModel> Palette { get; } = new ObservableCollection<StatusBrushViewModel>();
        public ObservableCollection<StatusFilterOption> StatusFilters { get; } = new ObservableCollection<StatusFilterOption>();

        /// <summary>The rows currently shown in the grid (after search / status filter).</summary>
        public ObservableCollection<MatrixRowViewModel> Rows { get; } = new ObservableCollection<MatrixRowViewModel>();

        public int DayCount { get => _dayCount; private set => Set(ref _dayCount, value); }

        /// <summary>1.67.0: the day of column 1 (the 1st, or the first day of the company's own period).</summary>
        public DateTime FirstDay => _window.From;

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) { RebuildDepartments(); Load(); } }
        }

        public string SelectedDepartment
        {
            get => _selectedDepartment;
            set { if (Set(ref _selectedDepartment, value)) Load(); }
        }

        public int SelectedMonth
        {
            get => _selectedMonth;
            set { if (Set(ref _selectedMonth, value)) { Raise(nameof(PeriodLabel)); Load(); } }
        }

        public int SelectedYear
        {
            get => _selectedYear;
            set { if (Set(ref _selectedYear, value)) { Raise(nameof(PeriodLabel)); Load(); } }
        }

        public string PeriodLabel => OptiPaie.Desktop.Localization.UiMonths.Name(_selectedMonth, Fr.DateTimeFormat.GetMonthName(_selectedMonth)) + " " + _selectedYear
            + PayPeriodText.Suffix(_window);

        /// <summary>« Période : … » under the month, only for a company with its own period.</summary>
        public string PeriodDates => PayPeriodText.Line(_window);

        public string Search
        {
            get => _search;
            set { if (Set(ref _search, value)) ApplyFilter(); }
        }

        public StatusBrushViewModel SelectedBrush
        {
            get => _selectedBrush;
            private set => Set(ref _selectedBrush, value);
        }

        public StatusFilterOption SelectedStatusFilter
        {
            get => _statusFilter.HasValue
                ? StatusFilters.FirstOrDefault(o => o.Status == _statusFilter)
                : StatusFilters.FirstOrDefault(o => o.Status == null);
            set
            {
                _statusFilter = value?.Status;
                Raise(nameof(SelectedStatusFilter));
                ApplyFilter();
            }
        }

        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public string KpiAttendance { get => _kpiAttendance; private set => Set(ref _kpiAttendance, value); }
        public string KpiAbsence { get => _kpiAbsence; private set => Set(ref _kpiAbsence, value); }
        public string KpiLate { get => _kpiLate; private set => Set(ref _kpiLate, value); }
        public string KpiWorkingDays { get => _kpiWorkingDays; private set => Set(ref _kpiWorkingDays, value); }
        public string KpiPresentToday { get => _kpiPresentToday; private set => Set(ref _kpiPresentToday, value); }
        public string KpiOnLeave { get => _kpiOnLeave; private set => Set(ref _kpiOnLeave, value); }
        public string KpiOnMission { get => _kpiOnMission; private set => Set(ref _kpiOnMission, value); }
        public string KpiEmployees { get => _kpiEmployees; private set => Set(ref _kpiEmployees, value); }

        public ICommand SelectBrushCommand { get; }
        public ICommand PaintCellCommand { get; }
        public ICommand EmployeeDetailCommand { get; }
        public ICommand SettingsCommand { get; }
        public ICommand WorkCalendarCommand { get; }

        /// <summary>1.59.0 « Semaines de travail »: give several employees the same week in one action.</summary>
        public ICommand WorkWeeksCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand TodayCommand { get; }

        /// <summary>TODAY — the daily entry view shown above the month matrix (the primary surface).</summary>
        public AttendanceDailyViewModel Daily { get; }

        /// <summary>Opens the attendance reports (company sheet, per-employee summary, period totals).</summary>
        public ICommand ReportsCommand { get; }

        /// <summary>1.57.0 « Lier une pointeuse »: the one button beside the manual entry. 1.71.0: once a device is linked
        /// it never says « Lier » again — it is the honest line « Pointeuse K40 connectée — dernière lecture il y a 3 minutes ».</summary>
        public ICommand TimeClockCommand { get; }
        public ICommand PointageSettingsCommand { get; }
        public ICommand RetrySyncCommand { get; }

        private string _tcLabel, _tcDetail;
        private bool _tcProblem, _tcLinked;
        public string TimeClockLabel { get => _tcLabel; private set => Set(ref _tcLabel, value); }
        public string TimeClockDetail { get => _tcDetail; private set => Set(ref _tcDetail, value); }
        public bool TimeClockProblem { get => _tcProblem; private set => Set(ref _tcProblem, value); }
        public bool TimeClockLinked { get => _tcLinked; private set => Set(ref _tcLinked, value); }
        public string PointageSettingsText => Tr("Réglages du pointage", "إعدادات الحضور");
        public string RetryText => Tr("Réessayer", "إعادة المحاولة");
        public string SearchHint => Tr("Rechercher un employé…", "البحث عن موظف…");
        private static string Tr(string fr, string ar) => OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? ar : fr;

        // ------------------------------------------------------------------ 1.73.0: how the company records attendance

        private OptiPaie.Core.TimeClock.RecordMode _recordMode = OptiPaie.Core.TimeClock.RecordMode.NotAsked;
        private bool _hasCompanyForMode;

        /// <summary>The question « Comment enregistrez-vous la présence ? » — shown the first time, never again once answered.</summary>
        public bool AskRecordMode => _hasCompanyForMode && _recordMode == OptiPaie.Core.TimeClock.RecordMode.NotAsked;

        /// <summary>Device button, status line, « Réessayer »: only when the answer involves a device (or, not answered yet,
        /// when a device is already linked). In « Saisie manuelle » nothing about a device shows.</summary>
        public bool ShowDevice => _recordMode == OptiPaie.Core.TimeClock.RecordMode.Device || _recordMode == OptiPaie.Core.TimeClock.RecordMode.Both
                                  || (_recordMode == OptiPaie.Core.TimeClock.RecordMode.NotAsked && _tcLinked);

        public string RecordModeQuestion => RecordModeTexts.Question(Rtl);
        public string RecordModeIntro => RecordModeTexts.Intro(Rtl);
        public ObservableCollection<RecordModeOption> RecordModeOptions { get; } = new ObservableCollection<RecordModeOption>();
        private static bool Rtl => OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft;

        private void LoadRecordMode(Company c)
        {
            _hasCompanyForMode = c != null && _services.TimeClock != null;
            _recordMode = _hasCompanyForMode ? _services.TimeClock.GetPrefs(c.Id).RecordMode : OptiPaie.Core.TimeClock.RecordMode.NotAsked;
            RecordModeOptions.Clear();
            if (AskRecordMode)
            {
                var recommended = _tcLinked ? OptiPaie.Core.TimeClock.RecordMode.Both : OptiPaie.Core.TimeClock.RecordMode.Manual;
                foreach (var m in new[] { OptiPaie.Core.TimeClock.RecordMode.Manual, OptiPaie.Core.TimeClock.RecordMode.Device, OptiPaie.Core.TimeClock.RecordMode.Both })
                {
                    var mode = m;
                    RecordModeOptions.Add(new RecordModeOption
                    {
                        Mode = m, Title = RecordModeTexts.Title(m, Rtl), Text = RecordModeTexts.Text(m, Rtl),
                        IsRecommended = m == recommended, RecommendedText = RecordModeTexts.Recommended(Rtl),
                        Command = new RelayCommand(() => ChooseRecordMode(mode))
                    });
                }
            }
            Raise(nameof(AskRecordMode));
            Raise(nameof(ShowDevice));
            Raise(nameof(RecordModeQuestion));
            Raise(nameof(RecordModeIntro));
        }

        /// <summary>Saves the answer. Changes only what the screen shows: no attendance day and no punch is touched.</summary>
        public void ChooseRecordMode(OptiPaie.Core.TimeClock.RecordMode mode)
        {
            Company c = _selectedCompany ?? _services.CompanyContext.Active;
            if (c == null || _services.TimeClock == null) return;
            try
            {
                OptiPaie.Core.TimeClock.PointagePrefs p = _services.TimeClock.GetPrefs(c.Id);
                p.RecordMode = mode;
                Result r = _services.TimeClock.SavePrefs(c.Id, p);
                if (r.IsFailure) { Dialogs.Error(r.Error); return; }
            }
            catch (Exception ex) { Dialogs.ErrorWithLog(Tr("Le choix n'a pas pu être enregistré.", "تعذّر حفظ الاختيار."), ex); return; }
            PointageSync.Raise();
            RefreshTimeClockLine();
        }

        /// <summary>Reads the line again (after each automatic read, and when the screen opens). Never throws.</summary>
        public void RefreshTimeClockLine()
        {
            try { RefreshTimeClockLineCore(); }
            finally
            {
                try { LoadRecordMode(_selectedCompany ?? _services.CompanyContext.Active); } catch (Exception) { /* advisory */ }
            }
        }

        private void RefreshTimeClockLineCore()
        {
            try
            {
                Company c = _selectedCompany ?? _services.CompanyContext.Active;
                if (c == null || _services.TimeClock == null) { TimeClockLabel = Tr("Lier une pointeuse", "ربط جهاز البصمة"); TimeClockLinked = false; TimeClockProblem = false; return; }
                OptiPaie.Desktop.Composition.PointageSync.Line l = OptiPaie.Desktop.Composition.PointageSync.Describe(
                    _services.TimeClock, c.Id, OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft, DateTime.UtcNow);
                TimeClockLabel = l.Text;
                TimeClockDetail = l.Detail;
                TimeClockProblem = l.Problem;
                TimeClockLinked = l.Linked;
            }
            catch (Exception) { /* the line is advisory */ }
        }

        private void OpenPointageSettings()
        {
            Company company = _selectedCompany ?? _services.CompanyContext.Active;
            if (company == null || _services.TimeClock == null) return;
            var vm = new PointageSettingsViewModel(_services, _services.TimeClock, company.Id);
            var win = new OptiPaie.Desktop.Views.PointageSettingsWindow { DataContext = vm, Owner = System.Windows.Application.Current.MainWindow };
            OptiPaie.Desktop.App.ApplyFlowDirection(win);
            vm.RequestClose = () => win.Close();
            win.ShowDialog();
            RefreshTimeClockLine();
            ReloadInPlace();
        }

        public void OnActivated()
        {
            // The active company comes from the single global selector in the header.
            _selectedCompany = _services.CompanyContext.Active;
            Raise(nameof(SelectedCompany));
            // 1.73.0: the department list was only filled when the company changed from the old selector — opened from
            // the menu it stayed « Tous », so the department filter did nothing. Filled on every opening now; the
            // department chosen earlier in the session stays chosen if it still exists.
            RebuildDepartments();
            // 1.67.0: today belongs to the month that pays it (the 20th of November is paid in December on a 15-to-14 period).
            if (_selectedYear == DateTime.Today.Year && _selectedMonth == DateTime.Today.Month) ShowPayMonthOfToday();
            Daily.Date = DateTime.Today; // opens on today; also triggers Daily.Load()
            Daily.Load();                // ensure load even if the date was already today
            Load();
            RefreshTimeClockLine();
        }

        public void ReloadInPlace()
        {
            Daily.Load();
            Load();
        }

        private void OpenReports()
        {
            var vm = new OptiPaie.Desktop.ViewModels.AttendanceReportsViewModel(_services, _selectedYear, _selectedMonth);
            var win = new OptiPaie.Desktop.Views.AttendanceReportsWindow
            {
                DataContext = vm,
                Owner = System.Windows.Application.Current.MainWindow
            };
            OptiPaie.Desktop.App.ApplyFlowDirection(win);
            vm.RequestClose = () => win.Close();
            win.ShowDialog();
        }

        private void OpenTimeClock()
        {
            Company company = _selectedCompany ?? _services.CompanyContext.Active;
            if (company == null || _services.TimeClock == null) return;
            var vm = new TimeClockViewModel(_services, _services.TimeClock, company.Id);
            var win = new OptiPaie.Desktop.Views.TimeClockWindow
            {
                DataContext = vm,
                Owner = System.Windows.Application.Current.MainWindow
            };
            OptiPaie.Desktop.App.ApplyFlowDirection(win);
            vm.RequestClose = () => win.Close();
            win.ContentRendered += (s, e) => vm.Start();
            win.ShowDialog();
            RefreshTimeClockLine();
            if (vm.Saved) ReloadInPlace();
        }

        // ---------------------------------------------------------------- build

        private void RebuildDepartments()
        {
            Departments.Clear();
            Departments.Add(AllDepartments);
            if (_selectedCompany == null) { _selectedDepartment = AllDepartments; return; }

            foreach (string dept in _services.Employees.GetByCompany(_selectedCompany.Id, false)
                .Select(e => e.Department)
                .Where(d => !string.IsNullOrWhiteSpace(d))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                Departments.Add(dept);
            }

            if (!Departments.Contains(_selectedDepartment, StringComparer.OrdinalIgnoreCase)) _selectedDepartment = AllDepartments;
            Raise(nameof(SelectedDepartment));
        }

        private CompanyWorkCalendar _calendar;

        /// <summary>The company's working week (defaults when none was saved, or when it cannot be read).</summary>
        /// <summary>
        /// 1.64.0: the company's week as read by the last <see cref="Load"/> - for the view's columns. Never reads the
        /// database: the view asks for it while WPF lays the screen out, and a database open there can wait on the
        /// finalizer thread and freeze the screen (the same trap as the 1.63 search freeze).
        /// </summary>
        public CompanyWorkCalendar LoadedCalendar => _calendar;

        public CompanyWorkCalendar CompanyCalendar()
        {
            try
            {
                if (_selectedCompany != null && _services.WorkCalendar != null) return _services.WorkCalendar.GetSettings(_selectedCompany.Id);
            }
            catch { /* advisory: the defaults below */ }
            return new CompanyWorkCalendar();
        }

        private void Load()
        {
            if (_loading) return;
            _loading = true;
            try
            {
                _allRows.Clear();
                _window = PayPeriodText.Of(_services, _selectedCompany?.Id, _selectedYear, _selectedMonth);
                DayCount = _window.Days;
                Raise(nameof(PeriodLabel));
                Raise(nameof(PeriodDates));

                if (_selectedCompany == null)
                {
                    Rows.Clear();
                    RecomputeKpis();
                    LayoutChanged?.Invoke(this, EventArgs.Empty);
                    return;
                }

                // 1.52.0: the people employed at some point in THIS month - a person who left on the 28th still
                // shows his 27 days; nobody hired after the month or gone before it.
                DateTime monthFirst = _window.From;
                DateTime monthLast = _window.To;
                IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, true)
                    .Where(e => OptiPaie.Core.Payroll.EmploymentWindow.IsEmployedDuring(e, monthFirst, monthLast)).ToList();
                var records = _services.Attendance.GetCompanyMonth(_selectedCompany.Id, _selectedYear, _selectedMonth);
                var byKey = records.ToDictionary(r => (r.EmployeeId, r.WorkDate.Date));
                DateTime today = DateTime.Today;

                // 1.59.0: a grey day is a day THIS employee does not work (his own week, else the company's),
                // never a fixed Friday/Saturday - so nobody is shown « absent » on a day that is not his.
                _calendar = CompanyCalendar();

                foreach (Employee employee in employees)
                {
                    if (!MatchesDepartment(employee)) continue;

                    var cells = new List<MatrixCellViewModel>(DayCount);
                    for (int day = 1; day <= DayCount; day++)
                    {
                        DateTime date = _window.From.AddDays(day - 1);
                        bool weekend = !employee.WorksOn(date.DayOfWeek, _calendar);
                        bool future = date > today;
                        AttendanceStatus? status = null;
                        bool leaveLinked = false;
                        if (byKey.TryGetValue((employee.Id, date), out OptiPaie.Core.Entities.AttendanceRecord rec))
                        {
                            status = rec.Status;
                            // "[Congé]" marks a day synced from an approved leave (paid → Leave,
                            // unpaid/strict-CNAS → Absent). Such cells are protected from bulk paint.
                            leaveLinked = rec.Notes != null && rec.Notes.StartsWith("[Congé]", StringComparison.Ordinal);
                        }
                        cells.Add(new MatrixCellViewModel(employee.Id, date, weekend, future, status, leaveLinked));
                    }

                    _allRows.Add(new MatrixRowViewModel(employee, cells));
                }

                ApplyFilter();
                RecomputeKpis();
                LayoutChanged?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                _loading = false;
            }
        }

        private bool MatchesDepartment(Employee e)
        {
            if (string.Equals(_selectedDepartment, AllDepartments, StringComparison.Ordinal)) return true;
            return string.Equals(e.Department, _selectedDepartment, StringComparison.OrdinalIgnoreCase);
        }

        private void ApplyFilter()
        {
            string term = (_search ?? string.Empty).Trim();
            Rows.Clear();

            foreach (MatrixRowViewModel row in _allRows)
            {
                if (term.Length > 0 &&
                    row.Name.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0 &&
                    row.Number.IndexOf(term, StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                if (_statusFilter.HasValue && !row.Cells.Any(c => c.Status == _statusFilter))
                {
                    continue;
                }

                Rows.Add(row);
            }

            StatusMessage = string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_ShownCount"], Rows.Count, _allRows.Count, PeriodLabel);
            // 1.71.0 — the filter used to narrow the table only, the figures above it stayed on everyone, so it looked
            // as if it did nothing. The figures now follow exactly what is shown.
            RecomputeKpis();
        }

        /// <summary>1.71.0 — a filter is on (the figures are those of the people shown).</summary>
        public bool IsFiltered => (_search ?? string.Empty).Trim().Length > 0 || _statusFilter.HasValue;

        // ---------------------------------------------------------------- painting (auto-save)

        private void SelectBrush(StatusBrushViewModel brush)
        {
            if (brush == null) return;
            foreach (StatusBrushViewModel b in Palette) b.IsSelected = b == brush;
            SelectedBrush = brush;
        }

        private void PaintCell(MatrixCellViewModel cell)
        {
            if (cell == null) return;
            if (SelectedBrush == null)
            {
                StatusMessage = OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_PickStatusFirst"];
                return;
            }

            if (cell.IsFuture)
            {
                StatusMessage = OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_NoFutureDate"];
                return;
            }

            if (SelectedBrush.IsEraser)
            {
                EraseCells(new[] { cell }, "Cellule");
                return;
            }

            if (cell.Paint(SelectedBrush.Status))
            {
                Result result = _services.Attendance.SetDayStatus(cell.EmployeeId, cell.Date, SelectedBrush.Status);
                if (result.IsFailure)
                {
                    Dialogs.Error(result.Error);
                    return;
                }

                RecomputeKpis();
            }
        }

        /// <summary>Erases a set of cells (the "gomme"): removes each day's record, protecting synced leaves.</summary>
        private void EraseCells(IReadOnlyList<MatrixCellViewModel> cells, string context)
        {
            int protectedLeave = 0;
            var erasable = new List<MatrixCellViewModel>();
            foreach (MatrixCellViewModel cell in cells)
            {
                if (cell.IsFuture) continue;
                if (cell.IsLeaveLinked) { protectedLeave++; continue; } // a synced leave is undone from the Leave module
                if (!cell.Status.HasValue) continue;                    // already empty
                erasable.Add(cell);
            }

            // One atomic transaction for the whole erase — never a partial erase that stops mid-way.
            Result result = _services.Attendance.ClearDayBulk(
                erasable.Select(c => new AttendanceDayStatus(c.EmployeeId, c.Date, AttendanceStatus.Present)).ToList());
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                Load(); // resync the grid with the store
                return;
            }

            foreach (MatrixCellViewModel cell in erasable) cell.Clear();
            int erased = erasable.Count;

            RecomputeKpis();
            var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            if (erased == 0 && protectedLeave == 0) { StatusMessage = t["Att_NoChange"]; return; }
            string note = string.Format(t["Att_CellErased"], erased);
            if (protectedLeave > 0) note += string.Format(t["Att_ProtectedLeave"], protectedLeave);
            StatusMessage = note;
        }

        // ---------------------------------------------------------------- KPIs

        private void RecomputeKpis()
        {
            // 1.71.0 — the people shown by the filter (search, status), not always everyone.
            List<MatrixRowViewModel> shown = Rows.Count > 0 || IsFiltered ? Rows.ToList() : _allRows.ToList();
            Raise(nameof(IsFiltered));
            int employees = shown.Count;
            int workingDays = 0;
            CompanyWorkCalendar cal = _calendar ?? new CompanyWorkCalendar();
            for (int day = 1; day <= DayCount; day++)
            {
                DateTime date = _window.From.AddDays(day - 1);
                if (cal.IsWorkDay(date.DayOfWeek)) workingDays++;
            }

            int present = 0, absent = 0, late = 0, leave = 0, mission = 0;
            int presentToday = 0, onLeaveToday = 0, onMissionToday = 0;

            foreach (MatrixRowViewModel row in shown)
            {
                foreach (MatrixCellViewModel cell in row.Cells)
                {
                    // Count a day in the numerator only when it is BOTH a working day AND inside the
                    // employment window — the exact filter the denominator uses — so a cell painted on a
                    // weekend or outside employment (bulk fill has no hire/exit awareness) can never push
                    // the rate past 100 %.
                    bool employed = cell.Date.Date >= row.HireDate.Date
                        && (!row.ExitDate.HasValue || cell.Date.Date <= row.ExitDate.Value.Date);
                    if (!cell.IsWeekend && employed)
                    {
                        switch (cell.Status)
                        {
                            case AttendanceStatus.Present: present++; break;
                            case AttendanceStatus.Late: late++; present++; break;
                            case AttendanceStatus.Mission: mission++; present++; break;
                            case AttendanceStatus.Absent: absent++; break;
                            case AttendanceStatus.Leave: leave++; break;
                        }
                    }

                    if (cell.Date.Date == DateTime.Today)
                    {
                        if (cell.Status == AttendanceStatus.Present || cell.Status == AttendanceStatus.Late) presentToday++;
                        else if (cell.Status == AttendanceStatus.Leave) onLeaveToday++;
                        else if (cell.Status == AttendanceStatus.Mission) onMissionToday++;
                    }
                }
            }

            // Denominator counts only the working days each employee was actually EMPLOYED, so a
            // mid-month hire/exit no longer deflates the presence rate (numerator already excludes
            // pre-hire/post-exit days — no cell is painted there).
            int possible = 0;
            foreach (MatrixRowViewModel row in shown)
            {
                for (int d = 1; d <= DayCount && d <= row.Cells.Count; d++)
                {
                    DateTime date = _window.From.AddDays(d - 1);
                    if (row.Cells[d - 1].IsWeekend) continue; // HIS rest day (1.59.0)
                    if (date.Date < row.HireDate.Date) continue;
                    if (row.ExitDate.HasValue && date.Date > row.ExitDate.Value.Date) continue;
                    possible++;
                }
            }

            KpiEmployees = employees.ToString();
            KpiWorkingDays = workingDays.ToString();
            KpiAttendance = Percent(present, possible);
            KpiAbsence = Percent(absent, possible);
            KpiLate = Percent(late, possible);
            KpiPresentToday = presentToday.ToString();
            KpiOnLeave = onLeaveToday.ToString();
            KpiOnMission = onMissionToday.ToString();
        }

        private static string Percent(int part, int whole)
        {
            if (whole <= 0) return "0 %";
            return Math.Round(part * 100m / whole, 1).ToString("0.#", Fr) + " %";
        }

        // ---------------------------------------------------------------- dialogs

        private void OpenEmployeeDetail(MatrixRowViewModel row)
        {
            if (row == null) return;
            var vm = new AttendanceEmployeeDetailViewModel(_services, row.EmployeeId, row.Name, _selectedYear, _selectedMonth);
            var window = new AttendanceEmployeeDetailWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();

            // The detail view can change data — reflect it.
            Load();
        }

        private void OpenSettings()
        {
            var vm = new AttendanceSettingsViewModel(_services.Attendance);
            var window = new AttendanceSettingsWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;
            if (window.ShowDialog() == true) Load();
        }

        /// <summary>Opens the per-company work calendar (weekly pattern + proration basis). Future runs only.</summary>
        private void OpenWorkCalendar()
        {
            var vm = new OptiPaie.Desktop.ViewModels.WorkCalendarViewModel(_services);
            var window = new OptiPaie.Desktop.Views.WorkCalendarWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
            window.ShowDialog();
        }

        private void OpenWorkWeeks()
        {
            Company company = _selectedCompany ?? _services.CompanyContext.Active;
            if (company == null) return;
            var vm = new WorkWeeksViewModel(_services, company.Id);
            var window = new OptiPaie.Desktop.Views.WorkWeeksWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
            // Each one is now counted against his own week: the day list and the month redraw at once.
            ReloadInPlace();
        }

        private void GoToday()
        {
            DateTime m = PayPeriodText.MonthOf(_services, _selectedCompany?.Id, DateTime.Today);
            SelectedYear = m.Year;
            SelectedMonth = m.Month;
        }

        private void ShowPayMonthOfToday()
        {
            DateTime m = PayPeriodText.MonthOf(_services, _selectedCompany?.Id, DateTime.Today);
            _selectedYear = m.Year;
            _selectedMonth = m.Month;
            Raise(nameof(SelectedYear));
            Raise(nameof(SelectedMonth));
        }
    }

    /// <summary>A status quick-filter option (null = all).</summary>
    public sealed class StatusFilterOption
    {
        public StatusFilterOption(string label, AttendanceStatus? status) { Label = label; Status = status; }
        public string Label { get; }
        public AttendanceStatus? Status { get; }
    }
}
