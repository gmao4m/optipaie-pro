using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>One status chip on a daily row: a coloured, one-click button for a status. The active
    /// one (the employee's current status that day) is highlighted; hovering shows its full name.</summary>
    public sealed class DailyChipViewModel : ObservableObject
    {
        private bool _isActive;

        public DailyChipViewModel(AttendanceStatus status, Action pick)
        {
            Status = status;
            Fill = AttendanceAppearance.Fill(status);
            Letter = AttendanceAppearance.Letter(status, false);
            Label = AttendanceAppearance.Label(status);
            PickCommand = new RelayCommand(pick);
        }

        public AttendanceStatus Status { get; }
        public Brush Fill { get; }
        public string Letter { get; }
        public string Label { get; }
        public ICommand PickCommand { get; }
        public bool IsActive { get => _isActive; set => Set(ref _isActive, value); }
    }

    /// <summary>A read-only entry in the always-visible legend: coloured swatch + the status name in
    /// the interface language, so nobody has to guess what P / A / C / ½ mean.</summary>
    public sealed class LegendItemViewModel
    {
        public LegendItemViewModel(AttendanceStatus status)
        {
            Fill = AttendanceAppearance.Fill(status);
            Letter = AttendanceAppearance.Letter(status, false);
            Label = AttendanceAppearance.Label(status);
        }

        public Brush Fill { get; }
        public string Letter { get; }
        public string Label { get; }
    }

    /// <summary>One employee's row on the daily sheet. Everyone is Present by default; a single click
    /// on a chip sets a status and auto-saves. The four common statuses are immediate; the rarer ones
    /// sit behind a small "more" toggle so a line is not crowded with seven chips.</summary>
    public sealed class DailyRowViewModel : ObservableObject
    {
        private AttendanceStatus _status;
        private bool _moreOpen;

        public DailyRowViewModel(long employeeId, string name, string department, AttendanceStatus status,
            IReadOnlyList<AttendanceStatus> primary, IReadOnlyList<AttendanceStatus> more)
        {
            EmployeeId = employeeId;
            Name = name;
            Department = department;
            foreach (AttendanceStatus s in primary) PrimaryChips.Add(Chip(s));
            foreach (AttendanceStatus s in more) MoreChips.Add(Chip(s));
            ToggleMoreCommand = new RelayCommand(() => MoreOpen = !MoreOpen);
            SetStatus(status);
        }

        private DailyChipViewModel Chip(AttendanceStatus s)
        {
            AttendanceStatus captured = s;
            return new DailyChipViewModel(s, () => Picked?.Invoke(captured));
        }

        /// <summary>Raised when the user clicks a status chip on this row (the chosen status).</summary>
        public event Action<AttendanceStatus> Picked;

        public long EmployeeId { get; }
        public string Name { get; }
        public string Department { get; }
        public ObservableCollection<DailyChipViewModel> PrimaryChips { get; } = new ObservableCollection<DailyChipViewModel>();
        public ObservableCollection<DailyChipViewModel> MoreChips { get; } = new ObservableCollection<DailyChipViewModel>();
        public ICommand ToggleMoreCommand { get; }

        /// <summary>Whether the "more statuses" popup is open for this row.</summary>
        public bool MoreOpen { get => _moreOpen; set => Set(ref _moreOpen, value); }

        public AttendanceStatus Status
        {
            get => _status;
            private set { if (Set(ref _status, value)) { Raise(nameof(StatusLabel)); Raise(nameof(StatusFill)); } }
        }

        public string StatusLabel => AttendanceAppearance.Label(Status);
        public Brush StatusFill => AttendanceAppearance.Fill(Status);

        public void SetStatus(AttendanceStatus status)
        {
            Status = status;
            foreach (DailyChipViewModel c in PrimaryChips) c.IsActive = c.Status == status;
            foreach (DailyChipViewModel c in MoreChips) c.IsActive = c.Status == status;
        }

        // ---- hours (overtime on a normal day; worked hours on a rest day / holiday) ----------------

        private bool _hoursOpen;
        private string _hoursInput = string.Empty;
        private string _nightInput = string.Empty;
        private decimal _hours;
        private ICommand _openHoursCommand;
        private ICommand _saveHoursCommand;
        private ICommand _closeHoursCommand;

        /// <summary>True on a rest day / holiday row: the hours are the day's worked hours (paid at that day's rate).</summary>
        public bool IsSpecialDay { get; set; }

        /// <summary>1.59.0: he does not work this day (his own week, or a holiday): the row shows « Repos » - never
        /// absent, never blank - and only the hours button (worked anyway = paid as rest-day hours).</summary>
        public bool IsRest { get; set; }

        /// <summary>« Repos » or « Jour férié », in the interface language.</summary>
        public string RestLabel { get; set; } = string.Empty;

        /// <summary>The status chips are only for a working day.</summary>
        public bool ShowChips => !IsRest;

        /// <summary>Raised with (hours, night hours) when the user confirms the popup.</summary>
        public event Action<decimal, decimal> HoursSaved;

        public bool HoursOpen { get => _hoursOpen; set => Set(ref _hoursOpen, value); }
        public string HoursInput { get => _hoursInput; set => Set(ref _hoursInput, value); }
        public string NightInput { get => _nightInput; set => Set(ref _nightInput, value); }

        /// <summary>The night field only makes sense for overtime on a normal day.</summary>
        public bool ShowNight => !IsSpecialDay;

        /// <summary>"Heures supplémentaires" on a normal day, "Heures travaillées" on a rest day / holiday.</summary>
        public string HoursLabel => OptiPaie.Desktop.Localization.TranslationSource.Instance[
            IsSpecialDay ? "Att_Hours_LabelSpecial" : "Att_Hours_LabelOvertime"];

        /// <summary>The rate these hours are paid at (from the work calendar), e.g. "Payées +100 %".</summary>
        public string RateHint => string.Join(" ", RateParts);

        public decimal Hours => _hours;
        public bool HasHours => _hours > 0m;

        /// <summary>What the hours button shows: "h+" when empty, "+2 h" (overtime) or "8 h" (rest day / holiday).</summary>
        public string HoursText => _hours > 0m
            ? (IsSpecialDay ? "" : "+") + _hours.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) + " h"
            : (IsSpecialDay ? "⏱ h" : "h+");

        /// <summary>
        /// The rate hint as separate pieces ("Payées", "+50 %", "·", "nuit", "+75 %"): the screen lays them out
        /// in its own reading order and each number is its own left-to-right piece, so the Arabic screen
        /// never prints "% 50+".
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<string> RateParts { get; set; } = System.Array.Empty<string>();

        public ICommand OpenHoursCommand => _openHoursCommand ?? (_openHoursCommand = new RelayCommand(() =>
        {
            HoursInput = _hours > 0m ? _hours.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : string.Empty;
            HoursOpen = true;
        }));

        public ICommand SaveHoursCommand => _saveHoursCommand ?? (_saveHoursCommand = new RelayCommand(() =>
        {
            decimal h = 0m, n = 0m;
            if (!string.IsNullOrWhiteSpace(HoursInput) && !OptiPaie.Common.Text.FlexibleNumber.TryParse(HoursInput, out h)) h = -1m;
            if (!string.IsNullOrWhiteSpace(NightInput) && !OptiPaie.Common.Text.FlexibleNumber.TryParse(NightInput, out n)) n = -1m;
            HoursSaved?.Invoke(h, n);
        }));

        public ICommand CloseHoursCommand => _closeHoursCommand ?? (_closeHoursCommand = new RelayCommand(() => HoursOpen = false));

        public void SetHours(decimal hours)
        {
            _hours = hours < 0m ? 0m : hours;
            Raise(nameof(Hours)); Raise(nameof(HasHours)); Raise(nameof(HoursText));
        }
    }

    /// <summary>
    /// TODAY — the attendance entry screen. Opens on today, one row per employee EXPECTED that day,
    /// everyone Present by default; the user touches only the exceptions, one click, and it auto-saves.
    /// A live line shows how many are present / absent / on leave / half day, and an always-visible
    /// legend names every status. A rest day or holiday with nobody scheduled is announced plainly —
    /// but an employee whose own weekly pattern says he works that day (a guard on Friday) still shows,
    /// is expected present, and is counted and paid for it. Reads and writes the SAME records the month
    /// matrix and payroll use — nothing re-entered.
    /// </summary>
    public sealed class AttendanceDailyViewModel : ObservableObject
    {
        // The four common statuses are one click away on every row; the rarer three sit behind "more".
        private static readonly AttendanceStatus[] PrimaryStatuses =
        {
            AttendanceStatus.Present,
            AttendanceStatus.Absent,
            AttendanceStatus.Leave,
            AttendanceStatus.HalfDay
        };

        private static readonly AttendanceStatus[] MoreStatuses =
        {
            AttendanceStatus.JustifiedAbsence,
            AttendanceStatus.Late,
            AttendanceStatus.Mission
        };

        private readonly AppServices _services;
        private DateTime _date = DateTime.Today;
        private bool _isRestDay;
        private string _restDayText = string.Empty;
        private bool _hasCompany = true;
        private bool _hasEmployees;
        private string _statusMessage = string.Empty;
        private string _summaryLine = string.Empty;

        public AttendanceDailyViewModel(AppServices services)
        {
            _services = services;
            foreach (AttendanceStatus s in PrimaryStatuses.Concat(MoreStatuses))
                Legend.Add(new LegendItemViewModel(s));

            PrevDayCommand = new RelayCommand(() => Date = Date.AddDays(-1));
            NextDayCommand = new RelayCommand(() => Date = Date.AddDays(1));
            TodayCommand = new RelayCommand(() => Date = DateTime.Today);
        }

        /// <summary>
        /// Everyone employed that day, in ONE list (1.59.0): the people expected at work with their status chips,
        /// then the people who do not work that day (their own week, or a holiday) as « Repos », each with one
        /// "hours" button - a person who came anyway is paid at the rest-day / holiday rate. Nobody is hidden.
        /// </summary>
        public ObservableCollection<DailyRowViewModel> Rows { get; } = new ObservableCollection<DailyRowViewModel>();
        public ObservableCollection<LegendItemViewModel> Legend { get; } = new ObservableCollection<LegendItemViewModel>();

        public DateTime Date
        {
            get => _date;
            set { if (Set(ref _date, value.Date)) { Raise(nameof(DateText)); Load(); } }
        }

        /// <summary>The day, large and clear, in the active language.</summary>
        public string DateText
        {
            get
            {
                CultureInfo c = _services.Localization != null && _services.Localization.IsRightToLeft
                    ? CultureInfo.GetCultureInfo("ar-DZ")
                    : CultureInfo.GetCultureInfo("fr-FR");
                string t = Date.ToString("dddd d MMMM yyyy", c);
                // French writes « Samedi 5 décembre 2026 »: only the first letter is a capital (ToTitleCase made « Décembre »).
                return t.Length == 0 ? t : char.ToUpper(t[0], c) + t.Substring(1);
            }
        }

        public bool IsRestDay { get => _isRestDay; private set => Set(ref _isRestDay, value); }
        public string RestDayText { get => _restDayText; private set => Set(ref _restDayText, value); }
        public bool HasCompany { get => _hasCompany; private set => Set(ref _hasCompany, value); }

        /// <summary>True when the company has at least one employee (independent of who is scheduled
        /// today). Distinguishes "no employees at all" (empty state) from "a rest day" (banner).</summary>
        public bool HasEmployees { get => _hasEmployees; private set => Set(ref _hasEmployees, value); }

        /// <summary>True when there is a list to show (at least one employee employed that day).</summary>
        public bool HasRows => Rows.Count > 0;

        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
        public string SummaryLine { get => _summaryLine; private set => Set(ref _summaryLine, value); }

        public ICommand PrevDayCommand { get; }
        public ICommand NextDayCommand { get; }
        public ICommand TodayCommand { get; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public void Load()
        {
            Rows.Clear();

            Company company = _services.CompanyContext.Active;
            HasCompany = company != null;
            if (company == null)
            {
                HasEmployees = false;
                IsRestDay = false; RestDayText = string.Empty;
                Raise(nameof(HasRows)); Recompute();
                return;
            }

            // The company calendar + the day's holiday (advisory — a failure never blocks entry).
            CompanyWorkCalendar cal = null;
            Holiday holiday = null;
            try
            {
                cal = _services.WorkCalendar?.GetSettings(company.Id);
                holiday = _services.Holidays?.GetForYear(company.Id, Date.Year)
                    ?.FirstOrDefault(h => h.HolidayDate.Date == Date.Date);
            }
            catch { /* ignore */ }

            bool isHoliday = holiday != null;
            DayOfWeek dow = Date.DayOfWeek;

            // Today's records (one query), keyed by employee: the status, and the hours already entered.
            var records = _services.Attendance.GetCompanyDay(company.Id, Date)
                .GroupBy(r => r.EmployeeId)
                .ToDictionary(g => g.Key, g => g.First());
            var byEmployee = records.ToDictionary(kv => kv.Key, kv => kv.Value.Status);

            // 1.52.0: only the people employed ON THIS DATE - nobody before his hire date, nobody after his
            // exit date (a person who left is not « present by default » any more).
            List<Employee> employees = _services.Employees.GetByCompany(company.Id, true)
                .Where(e => OptiPaie.Core.Payroll.EmploymentWindow.IsEmployedOn(e, Date))
                .OrderBy(e => (e.LastNameFr + " " + e.FirstNameFr).Trim(), StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            HasEmployees = employees.Count > 0;
            var rest = new List<DailyRowViewModel>();

            foreach (Employee e in employees)
            {
                // Expected today unless it is a public holiday, or a rest day under HIS effective pattern
                // (own weekly schedule when set, otherwise the company calendar). A guard whose own pattern
                // works Friday is expected on Friday even though it is the company's rest day.
                bool expected = !isHoliday && (cal == null || e.WorksOn(dow, cal));
                string name = (e.LastNameFr + " " + e.FirstNameFr).Trim();
                string dept = string.IsNullOrWhiteSpace(e.Department) ? "—" : e.Department;
                records.TryGetValue(e.Id, out AttendanceRecord rec);

                if (!expected)
                {
                    // Not his working day (his week, or a holiday): « Repos » + one "hours" button, nothing else.
                    var special = new DailyRowViewModel(e.Id, name, dept, AttendanceStatus.Rest,
                        Array.Empty<AttendanceStatus>(), Array.Empty<AttendanceStatus>())
                    {
                        IsSpecialDay = true,
                        IsRest = true,
                        RestLabel = isHoliday ? L("Att_Today_RestHoliday") : L("Att_Today_RestPill"),
                        RateParts = cal == null ? Array.Empty<string>() : new[]
                        {
                            L("Att_Hours_PaidAt"),
                            "+" + (isHoliday ? cal.EffectiveHolidayPercent : cal.EffectiveRestDayPercent).ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + " %"
                        }
                    };
                    special.SetHours(rec != null && rec.Status == AttendanceStatus.RestWorked
                        ? (rec.WorkedHours > 0m ? rec.WorkedHours : StandardHours()) : 0m);
                    special.HoursSaved += (h, n) => SaveHours(special, h, n);
                    rest.Add(special);
                    continue;
                }

                AttendanceStatus st = byEmployee.TryGetValue(e.Id, out AttendanceStatus s) ? s : AttendanceStatus.Present;
                var row = new DailyRowViewModel(e.Id, name, dept, st, PrimaryStatuses, MoreStatuses)
                {
                    RateParts = cal == null ? Array.Empty<string>() : new[]
                    {
                        L("Att_Hours_PaidAt"),
                        "+" + cal.EffectiveOvertimePercent.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + " %",
                        "·",
                        L("Att_Hours_NightShort"),
                        "+" + cal.EffectiveNightOvertimePercent.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + " %"
                    }
                };
                row.SetHours(rec?.OvertimeHours ?? 0m);
                row.Picked += status => SetStatus(row, status);
                row.HoursSaved += (h, n) => SaveHours(row, h, n);
                Rows.Add(row);
            }

            // The people at rest come after the people at work, in the same list.
            bool nobodyExpected = Rows.Count == 0;
            foreach (DailyRowViewModel r in rest) Rows.Add(r);

            // Banner only when nobody is expected today: a holiday, or a company rest day with no one
            // scheduled. The list stays visible under it (everyone « Repos », the hours button on each).
            if (nobodyExpected && HasEmployees)
            {
                IsRestDay = true;
                if (isHoliday)
                {
                    bool rtl = _services.Localization != null && _services.Localization.IsRightToLeft;
                    string hn = rtl ? holiday.NameAr : null;
                    RestDayText = L("Att_Today_Holiday") + (string.IsNullOrWhiteSpace(hn) ? string.Empty : " — " + hn);
                }
                else
                {
                    RestDayText = L("Att_Today_RestDay");
                }
            }
            else
            {
                IsRestDay = false;
                RestDayText = string.Empty;
            }

            Raise(nameof(HasRows));
            Recompute();
        }

        private decimal StandardHours()
        {
            try { return _services.Attendance.GetSettings().StandardHours; }
            catch { return 8m; }
        }

        /// <summary>Saves the hours typed in a row's popup (0 / empty removes them). One call, auto-saved.</summary>
        private void SaveHours(DailyRowViewModel row, decimal hours, decimal night)
        {
            if (hours < 0m || night < 0m)
            {
                StatusMessage = L("Att_Hours_Invalid");
                return;
            }

            Result result = _services.Attendance.SetDayHours(row.EmployeeId, Date, hours, night, row.IsSpecialDay);
            if (result.IsFailure)
            {
                StatusMessage = OptiPaie.Desktop.Localization.ServiceText.Show(result.Error);
                return;
            }

            row.SetHours(hours);
            row.HoursOpen = false;
            row.NightInput = string.Empty;
            StatusMessage = row.Name + " · " + (hours > 0m
                ? hours.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + " h " + (row.IsSpecialDay ? L("Att_Hours_SavedSpecial") : L("Att_Hours_SavedOvertime"))
                : L("Att_Hours_Removed"));
        }

        private void SetStatus(DailyRowViewModel row, AttendanceStatus status)
        {
            Company company = _services.CompanyContext.Active;
            if (company == null) return;

            Result result = status == AttendanceStatus.Present
                ? _services.Attendance.ClearDay(row.EmployeeId, Date)   // Present is the default → remove the exception
                : _services.Attendance.SetDayStatus(row.EmployeeId, Date, status);

            if (result.IsFailure)
            {
                StatusMessage = OptiPaie.Desktop.Localization.ServiceText.Show(result.Error);
                return;
            }

            row.SetStatus(status);
            row.MoreOpen = false;   // a pick closes the "more" popup
            Recompute();
            StatusMessage = string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["Att_Today_Saved"], row.Name, AttendanceAppearance.Label(status));
        }

        private void Recompute()
        {
            int present = Rows.Count(r => !r.IsRest && r.Status == AttendanceStatus.Present);
            int absent = Rows.Count(r => !r.IsRest && r.Status == AttendanceStatus.Absent);
            int leave = Rows.Count(r => !r.IsRest && (r.Status == AttendanceStatus.Leave || r.Status == AttendanceStatus.JustifiedAbsence));
            int half = Rows.Count(r => !r.IsRest && r.Status == AttendanceStatus.HalfDay);
            int rest = Rows.Count(r => r.IsRest);

            SummaryLine = string.Format("{0} {1}   ·   {2} {3}   ·   {4} {5}   ·   {6} {7}",
                L("Att_Today_Present"), present,
                L("Att_Today_Absent"), absent,
                L("Att_Today_Leave"), leave,
                L("Att_Today_Half"), half)
                + (rest > 0 ? string.Format("   ·   {0} {1}", L("Att_Today_RestCount"), rest) : string.Empty);
        }
    }
}
