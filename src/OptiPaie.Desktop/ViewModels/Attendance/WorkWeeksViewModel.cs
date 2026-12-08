using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>One day of a week: its short name and whether it is worked.</summary>
    public sealed class WeekDayViewModel : ObservableObject
    {
        private bool _on;

        public WeekDayViewModel(int index, string label, bool on)
        {
            Index = index;
            Label = label;
            _on = on;
        }

        /// <summary>0 = Sunday … 6 = Saturday (<see cref="DayOfWeek"/>).</summary>
        public int Index { get; }
        public string Label { get; }
        public bool On { get => _on; set => Set(ref _on, value); }
    }

    /// <summary>One employee: tick him, see his week (his own, or the company's).</summary>
    public sealed class WorkWeekRowViewModel : ObservableObject
    {
        private bool _isSelected;

        public WorkWeekRowViewModel(Employee e, IReadOnlyList<WeekDayViewModel> days, string weekLabel)
        {
            EmployeeId = e.Id;
            Name = (e.LastNameFr + " " + e.FirstNameFr).Trim();
            Department = string.IsNullOrWhiteSpace(e.Department) ? "—" : e.Department;
            OwnWeek = e.UsesOwnSchedule;
            Days = days;
            WeekLabel = weekLabel;
        }

        public long EmployeeId { get; }
        public string Name { get; }
        public string Department { get; }

        /// <summary>True when he has his own week (it differs from the company's).</summary>
        public bool OwnWeek { get; }

        /// <summary>« Comme l'entreprise » / « Sa propre semaine ».</summary>
        public string WeekLabel { get; }
        public IReadOnlyList<WeekDayViewModel> Days { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set { if (Set(ref _isSelected, value)) SelectionChanged?.Invoke(); }
        }

        public event Action SelectionChanged;
    }

    /// <summary>
    /// 1.59.0 « Semaine de travail » - every employee works the company's week until he is given his own.
    /// Tick the people who work differently (ten guards who also work Saturday), choose the days once, one
    /// click: they all get that week. « Comme l'entreprise » puts them back on the company's week. The
    /// attendance screen, the payroll, the report and the dashboard then count each one against HIS week.
    /// </summary>
    public sealed class WorkWeeksViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly long _companyId;
        private CompanyWorkCalendar _company = new CompanyWorkCalendar();
        private string _statusMessage = string.Empty;
        private string _countsText = string.Empty;
        private string _companyWeekText = string.Empty;
        private string _selectionText = string.Empty;

        public WorkWeeksViewModel(AppServices services, long companyId)
        {
            _services = services;
            _companyId = companyId;
            ApplyCommand = new RelayCommand(Apply, () => CanEdit && Rows.Any(r => r.IsSelected));
            CompanyCommand = new RelayCommand(BackToCompany, () => CanEdit && Rows.Any(r => r.IsSelected));
            SelectAllCommand = new RelayCommand(() => SetAll(true));
            SelectNoneCommand = new RelayCommand(() => SetAll(false));
            SelectOwnCommand = new RelayCommand(() => { foreach (WorkWeekRowViewModel r in Rows) r.IsSelected = r.OwnWeek; });
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
            Load();
        }

        public Action RequestClose { get; set; }

        /// <summary>Only a role that may edit employees changes a week; the others only look.</summary>
        public bool CanEdit => ScreenAccess.CanEdit(_services, "employees");

        public ObservableCollection<WorkWeekRowViewModel> Rows { get; } = new ObservableCollection<WorkWeekRowViewModel>();

        /// <summary>The seven days to give to the ticked employees (starts as the company's week).</summary>
        public ObservableCollection<WeekDayViewModel> ApplyDays { get; } = new ObservableCollection<WeekDayViewModel>();

        public string CompanyWeekText { get => _companyWeekText; private set => Set(ref _companyWeekText, value); }
        public string CountsText { get => _countsText; private set => Set(ref _countsText, value); }
        public string SelectionText { get => _selectionText; private set => Set(ref _selectionText, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public ICommand ApplyCommand { get; }
        public ICommand CompanyCommand { get; }
        public ICommand SelectAllCommand { get; }
        public ICommand SelectNoneCommand { get; }
        public ICommand SelectOwnCommand { get; }
        public ICommand CloseCommand { get; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private bool Arabic => _services.Localization != null && _services.Localization.IsRightToLeft;

        /// <summary>The short name of a day in the interface language, the week starting on Sunday.</summary>
        private string DayName(int index)
        {
            return Arabic
                ? CultureInfo.GetCultureInfo("ar-DZ").DateTimeFormat.DayNames[index]
                : CultureInfo.GetCultureInfo("fr-FR").DateTimeFormat.AbbreviatedDayNames[index].TrimEnd('.');
        }

        private string WeekText(Func<int, bool> works) =>
            string.Join(" · ", Enumerable.Range(0, 7).Where(works).Select(DayName));

        public void Load()
        {
            try { _company = _services.WorkCalendar?.GetSettings(_companyId) ?? new CompanyWorkCalendar(); }
            catch { _company = new CompanyWorkCalendar(); }

            CompanyWeekText = string.Format(L("Week_CompanyWeek"), WeekText(i => _company.IsWorkDay((DayOfWeek)i)));

            ApplyDays.Clear();
            for (int i = 0; i < 7; i++) ApplyDays.Add(new WeekDayViewModel(i, DayName(i), _company.IsWorkDay((DayOfWeek)i)));

            var keep = new HashSet<long>(Rows.Where(r => r.IsSelected).Select(r => r.EmployeeId));
            Rows.Clear();
            foreach (Employee e in _services.Employees.GetByCompany(_companyId, false)
                         .OrderBy(x => (x.LastNameFr + " " + x.FirstNameFr).Trim(), StringComparer.CurrentCultureIgnoreCase))
            {
                var days = Enumerable.Range(0, 7)
                    .Select(i => new WeekDayViewModel(i, DayName(i), e.WorksOn((DayOfWeek)i, _company)))
                    .ToList();
                var row = new WorkWeekRowViewModel(e, days, L(e.UsesOwnSchedule ? "Week_Own" : "Week_LikeCompany"))
                {
                    IsSelected = keep.Contains(e.Id)
                };
                row.SelectionChanged += UpdateSelection;
                Rows.Add(row);
            }

            int own = Rows.Count(r => r.OwnWeek);
            CountsText = string.Format(L("Week_Counts"), Rows.Count, Rows.Count - own, own);
            UpdateSelection();
        }

        private void SetAll(bool on)
        {
            foreach (WorkWeekRowViewModel r in Rows) r.IsSelected = on;
        }

        private void UpdateSelection()
        {
            int n = Rows.Count(r => r.IsSelected);
            SelectionText = string.Format(L("Week_Selected"), n);
            CommandManager.InvalidateRequerySuggested();
        }

        private void Apply()
        {
            bool[] week = Enumerable.Range(0, 7).Select(i => ApplyDays[i].On).ToArray();
            Save(week);
        }

        private void BackToCompany() => Save(null);

        private void Save(bool[] week)
        {
            List<long> ids = Rows.Where(x => x.IsSelected).Select(x => x.EmployeeId).ToList();
            Result saved = _services.Employees.SetWorkWeek(_companyId, ids, week);
            if (saved.IsFailure)
            {
                StatusMessage = OptiPaie.Desktop.Localization.ResultText.Localize(_services.Localization, saved.Error, saved.ErrorCode);
                return;
            }

            Load();
            StatusMessage = week == null
                ? string.Format(L("Week_SavedCompany"), ids.Count)
                : string.Format(L("Week_Saved"), ids.Count, WeekText(i => week[i]));
        }
    }
}
