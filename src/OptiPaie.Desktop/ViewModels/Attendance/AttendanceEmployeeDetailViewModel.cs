using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>One day box of the employee-detail calendar.</summary>
    public sealed class DetailDayViewModel
    {
        public DetailDayViewModel(int day, bool inMonth, AttendanceStatus? status, bool isWeekend)
        {
            Day = day;
            InMonth = inMonth;
            DayText = inMonth ? day.ToString(CultureInfo.InvariantCulture) : string.Empty;
            Background = inMonth ? AttendanceAppearance.Background(status, isWeekend, false) : Brushes.Transparent;
            Letter = inMonth ? AttendanceAppearance.Letter(status, isWeekend) : string.Empty;
            Ink = inMonth ? AttendanceAppearance.Ink(status) : Brushes.Transparent;
        }

        public int Day { get; }
        public bool InMonth { get; }
        public string DayText { get; }
        public Brush Background { get; }
        public string Letter { get; }
        public Brush Ink { get; }
    }

    /// <summary>
    /// Complete attendance history of one employee: a colour calendar for the chosen
    /// month, the month's statistics and the lists of late / absence days. Read-only —
    /// editing happens in the matrix.
    /// </summary>
    public sealed class AttendanceEmployeeDetailViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly long _employeeId;

        private int _year;
        private int _month;
        private string _statsText = string.Empty;
        private string _lateText = string.Empty;
        private string _absenceText = string.Empty;

        public AttendanceEmployeeDetailViewModel(AppServices services, long employeeId, string name, int year, int month)
        {
            _services = services;
            _employeeId = employeeId;
            EmployeeName = name;
            _year = year;
            _month = month;

            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            for (int y = DateTime.Today.Year - 5; y <= DateTime.Today.Year + 1; y++) Years.Add(y);

            PrevCommand = new RelayCommand(() => Shift(-1));
            NextCommand = new RelayCommand(() => Shift(1));
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());

            Load();
        }

        public Action RequestClose { get; set; }

        public string EmployeeName { get; }
        public string[] WeekdayHeaders { get; } =
            new[] { "Dim", "Lun", "Mar", "Mer", "Jeu", "Ven", "Sam" }.Select((fr, i) => OptiPaie.Desktop.Localization.UiNames.Day((DayOfWeek)i, fr)).ToArray();

        public ObservableCollection<DetailDayViewModel> Days { get; } = new ObservableCollection<DetailDayViewModel>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();

        public int SelectedMonth
        {
            get => _month;
            set { if (Set(ref _month, value)) Load(); }
        }

        public int SelectedYear
        {
            get => _year;
            set { if (Set(ref _year, value)) Load(); }
        }

        private OptiPaie.Core.Payroll.PayWindow _window;
        public string PeriodLabel => OptiPaie.Desktop.Localization.UiMonths.Name(_month, Fr.DateTimeFormat.GetMonthName(_month)) + " " + _year
            + OptiPaie.Desktop.Common.PayPeriodText.Suffix(_window);
        public string StatsText { get => _statsText; private set => Set(ref _statsText, value); }
        public string LateText { get => _lateText; private set => Set(ref _lateText, value); }
        public string AbsenceText { get => _absenceText; private set => Set(ref _absenceText, value); }

        public ICommand PrevCommand { get; }
        public ICommand NextCommand { get; }
        public ICommand CloseCommand { get; }

        private void Shift(int months)
        {
            var d = new DateTime(_year, _month, 1).AddMonths(months);
            _year = d.Year; _month = d.Month;
            Raise(nameof(SelectedMonth));
            Raise(nameof(SelectedYear));
            Load();
        }

        private void Load()
        {
            Employee who = _services.Employees.Get(_employeeId);
            _window = OptiPaie.Desktop.Common.PayPeriodText.Of(_services, who?.CompanyId, _year, _month);
            Raise(nameof(PeriodLabel));
            Days.Clear();

            AttendanceRecord[] month = _services.Attendance
                .GetEmployeeMonth(_employeeId, _year, _month).ToArray();
            var byDay = month.ToDictionary(r => r.WorkDate.Date, r => r);

            // Leading blanks (week starts Sunday = 0).
            int leading = (int)_window.From.DayOfWeek;
            for (int i = 0; i < leading; i++) Days.Add(new DetailDayViewModel(0, false, null, false));

            // 1.59.0: grey = a day THIS employee does not work (his own week, else the company's).
            CompanyWorkCalendar week = null;
            try { if (who != null && _services.WorkCalendar != null) week = _services.WorkCalendar.GetSettings(who.CompanyId); } catch { /* defaults */ }
            week = week ?? new CompanyWorkCalendar();
            for (DateTime date = _window.From; date <= _window.To; date = date.AddDays(1))
            {
                bool weekend = who != null ? !who.WorksOn(date.DayOfWeek, week) : !week.IsWorkDay(date.DayOfWeek);
                AttendanceStatus? status = byDay.TryGetValue(date, out AttendanceRecord r) ? r.Status : (AttendanceStatus?)null;
                Days.Add(new DetailDayViewModel(date.Day, true, status, weekend));
            }

            while (Days.Count % 7 != 0) Days.Add(new DetailDayViewModel(0, false, null, false));

            AttendanceSummary summary = _services.Attendance.GetMonthlySummary(_employeeId, _year, _month);
            bool ar = OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft;
            StatsText = ar
                ? "الحضور: " + summary.PresentDays + "   ·   الغياب: " + summary.AbsentDays +
                  "   ·   التأخر: " + summary.LateCount + "   ·   العطل: " + summary.LeaveDays +
                  "   ·   الأعياد: " + summary.HolidayDays + Environment.NewLine +
                  "ساعات العمل: " + summary.WorkedHours.ToString("0.##", Fr) +
                  "   ·   الساعات الإضافية: " + summary.OvertimeHours.ToString("0.##", Fr) +
                  "   ·   دقائق التأخر: " + summary.LateMinutes
                : "Présents : " + summary.PresentDays + "   ·   Absents : " + summary.AbsentDays +
                "   ·   Retards : " + summary.LateCount + "   ·   Congés : " + summary.LeaveDays +
                "   ·   Fériés : " + summary.HolidayDays + Environment.NewLine +
                "Heures travaillées : " + summary.WorkedHours.ToString("0.##", Fr) +
                "   ·   Heures supp. : " + summary.OvertimeHours.ToString("0.##", Fr) +
                "   ·   Minutes de retard : " + summary.LateMinutes;

            // A period over two months names the month too (« 16/02, 09/03 »).
            string Name(DateTime d) => _window.IsCalendarMonth ? d.Day.ToString(Fr) : d.ToString("dd/MM", Fr);
            List<string> lateDays = month.Where(x => x.Status == AttendanceStatus.Late || x.LateMinutes > 0)
                .OrderBy(x => x.WorkDate).Select(x => Name(x.WorkDate)).ToList();
            List<string> absenceDays = month.Where(x => x.Status == AttendanceStatus.Absent)
                .OrderBy(x => x.WorkDate).Select(x => Name(x.WorkDate)).ToList();

            LateText = lateDays.Count == 0 ? (ar ? "لا يوجد تأخر هذا الشهر." : "Aucun retard ce mois.") : (ar ? "أيام التأخر: " : "Retards : les ") + string.Join(", ", lateDays);
            AbsenceText = absenceDays.Count == 0 ? (ar ? "لا يوجد غياب هذا الشهر." : "Aucune absence ce mois.") : (ar ? "أيام الغياب: " : "Absences : les ") + string.Join(", ", absenceDays);
        }
    }
}
