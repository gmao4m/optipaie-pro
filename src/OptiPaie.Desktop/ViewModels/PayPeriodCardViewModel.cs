using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// 1.67.0 « Période de paie », the one setting of the pay month (Paramètres, nowhere else). It belongs to the company
    /// on screen. Before saving it shows the three periods around the change, each with its days, and what to do.
    /// </summary>
    public sealed class PayPeriodCardViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AppServices _services;
        private long _companyId;
        private PayPeriodChoice _saved = new PayPeriodChoice();
        private bool _isCustom, _inStartMonth, _loading;
        private int _startDay = 15;
        private PayPeriodStartOption _start;
        private string _message = string.Empty, _company = string.Empty, _check = string.Empty, _todo = string.Empty, _refusal = string.Empty;
        private bool _canSave;

        public PayPeriodCardViewModel(AppServices services)
        {
            _services = services;
            for (int d = 2; d <= 28; d++) StartDays.Add(d);
            SaveCommand = new RelayCommand(Save, () => _canSave);
        }

        public ObservableCollection<int> StartDays { get; } = new ObservableCollection<int>();
        public ObservableCollection<PayPeriodStartOption> Starts { get; } = new ObservableCollection<PayPeriodStartOption>();
        public ObservableCollection<PayPeriodRow> Rows { get; } = new ObservableCollection<PayPeriodRow>();
        public ICommand SaveCommand { get; }

        public bool IsAvailable => _services.PayPeriods != null && _companyId > 0;
        public bool CanEdit => ScreenAccess.CanEdit(_services, "settings");
        public string CompanyText => string.Format(T("Period_Company"), _company);

        public bool IsCalendar { get => !_isCustom; set { if (value) SetCustom(false); } }
        public bool IsCustom { get => _isCustom; set { if (value) SetCustom(true); } }

        private void SetCustom(bool custom)
        {
            if (_isCustom == custom) return;
            _isCustom = custom;
            Raise(nameof(IsCalendar)); Raise(nameof(IsCustom));
            Changed();
        }

        public int StartDay
        {
            get => _startDay;
            set { if (value >= 2 && value <= 28 && Set(ref _startDay, value)) { Raise(nameof(EndDay)); Changed(); } }
        }

        /// <summary>The end is always the day before the start: a period has no hole and no day twice.</summary>
        public int EndDay => _startDay - 1;

        public bool InEndMonth { get => !_inStartMonth; set { if (value && _inStartMonth) { _inStartMonth = false; RaiseMonth(); } } }
        public bool InStartMonth { get => _inStartMonth; set { if (value && !_inStartMonth) { _inStartMonth = true; RaiseMonth(); } } }
        private void RaiseMonth() { Raise(nameof(InEndMonth)); Raise(nameof(InStartMonth)); Changed(); }

        public string DeclaredEndText => string.Format(T("Period_DeclaredEnd"), _startDay, EndDay);
        public string DeclaredStartText => string.Format(T("Period_DeclaredStart"), _startDay, EndDay);

        public PayPeriodStartOption Start { get => _start; set { if (Set(ref _start, value)) Changed(); } }
        public bool HasStarts => Starts.Count > 0 && !Starts[0].FromTheStart && IsChange;

        /// <summary>Something on the card differs from what is saved.</summary>
        public bool IsChange => _isCustom == _saved.IsCalendar || (_isCustom && (_startDay != _saved.StartDay || _inStartMonth != _saved.InStartMonth));

        public bool HasRows => Rows.Count > 0;
        public string Check { get => _check; private set => Set(ref _check, value); }
        public string Todo { get => _todo; private set => Set(ref _todo, value); }
        public string Refusal { get => _refusal; private set => Set(ref _refusal, value); }
        public string Message { get => _message; private set => Set(ref _message, value); }

        public void Load()
        {
            _loading = true;
            try
            {
                var company = _services.CompanyContext?.Active;
                _companyId = company?.Id ?? 0;
                _company = company == null ? string.Empty : _services.Localization.IsRightToLeft && !string.IsNullOrWhiteSpace(company.NameAr) ? company.NameAr : company.NameFr;
                Starts.Clear();
                Rows.Clear();
                if (IsAvailable)
                {
                    _saved = _services.PayPeriods.GetChoice(_companyId);
                    _isCustom = !_saved.IsCalendar;
                    if (_isCustom) { _startDay = _saved.StartDay; _inStartMonth = _saved.InStartMonth; }
                    foreach (PayPeriodStart s in _services.PayPeriods.GetStarts(_companyId))
                        Starts.Add(new PayPeriodStartOption(s, MonthName(s.Year, s.Month)));
                    _start = Starts.FirstOrDefault(s => !s.AlreadyPaid);
                }
            }
            finally { _loading = false; }
            foreach (string p in new[] { nameof(IsAvailable), nameof(CanEdit), nameof(CompanyText), nameof(IsCalendar), nameof(IsCustom),
                nameof(StartDay), nameof(EndDay), nameof(InEndMonth), nameof(InStartMonth), nameof(Start) }) Raise(p);
            Message = string.Empty;
            Changed();
        }

        private PayPeriodChoice Choice() => new PayPeriodChoice
        {
            StartDay = _isCustom ? _startDay : 1,
            InStartMonth = _isCustom && _inStartMonth,
            FromYear = _start?.Year ?? 0,
            FromMonth = _start?.Month ?? 0
        };

        private void Changed()
        {
            if (_loading) return;
            Raise(nameof(DeclaredEndText)); Raise(nameof(DeclaredStartText)); Raise(nameof(IsChange)); Raise(nameof(HasStarts));
            Rows.Clear();
            Check = Todo = Refusal = string.Empty;
            _canSave = false;

            if (IsAvailable && _start != null && IsChange)
            {
                PayPeriodSwitch change = _services.PayPeriods.Preview(_companyId, Choice());
                if (change.Refusal != null)
                    Refusal = _services.Localization.IsRightToLeft ? change.Refusal.Ar : change.Refusal.Fr;
                else
                    Show(change);
                _canSave = change.Refusal == null && CanEdit;
            }
            else if (IsAvailable && !_saved.IsCalendar) ShowInForce();
            Raise(nameof(HasRows));
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>Nothing changed on the card: the months as they are paid today.</summary>
        private void ShowInForce()
        {
            PayWindow now = _services.PayPeriods.GetWindowOfDay(_companyId, DateTime.Today);
            var m = new DateTime(now.Year, now.Month, 1);
            for (int i = -1; i <= 1; i++)
            {
                DateTime x = m.AddMonths(i);
                Rows.Add(Row(_services.PayPeriods.GetWindow(_companyId, x.Year, x.Month), string.Empty));
            }
        }

        private void Show(PayPeriodSwitch c)
        {
            if (!c.FromTheStart)
            {
                foreach (PayWindow w in c.StillToPay.Where(w => w.From < c.Last.From)) Rows.Add(Row(w, T("Period_StillToPay")));
                Rows.Add(Row(c.Last, T(c.LastPaid ? "Period_AlreadyPaid" : "Period_StillToPay")));
            }
            Rows.Add(Row(c.First, c.FromTheStart ? string.Empty
                : c.First.IsShort ? string.Format(T("Period_Short"), c.First.Days, c.First.FullDays)
                : c.First.IsLong ? string.Format(T("Period_Long"), c.First.ExtraDays) : T("Period_Normal")));
            Rows.Add(Row(c.Next, T("Period_Normal")));

            // Counted day by day over the periods shown, never assumed.
            Check = string.Format(T("Period_Check"), PayPeriodText.Day(c.Last.From), PayPeriodText.Day(c.Next.To), c.DaysCounted, c.DaysTwice, c.DaysMissing);
            var todo = new List<string>();
            if (c.FromTheStart) todo.Add(T("Period_TodoFromStart"));
            else
            {
                string month = MonthName(c.First.Year, c.First.Month).ToLower(Fr); // inside a sentence
                foreach (PayWindow w in c.StillToPay) todo.Add(string.Format(T("Period_TodoPayFirst"), MonthName(w.Year, w.Month).ToLower(Fr)));
                if (c.First.IsShort) todo.Add(string.Format(T("Period_TodoShort"), month, c.First.Days, PayPeriodText.Day(c.First.To), PayPeriodText.Day(c.Next.From)));
                else if (c.First.IsLong) todo.Add(string.Format(T("Period_TodoLong"), month, c.First.Days, c.First.ExtraDays, PayPeriodText.Day(c.First.ExtraFrom), PayPeriodText.Day(c.First.ExtraTo)));
                todo.Add(T("Period_TodoTell"));
            }
            Todo = string.Join(Environment.NewLine, todo);
        }

        private PayPeriodRow Row(PayWindow w, string note) => new PayPeriodRow
        {
            Month = MonthName(w.Year, w.Month),
            Dates = PayPeriodText.Day(w.From) + " – " + PayPeriodText.Day(w.To),
            Days = string.Format(T("Period_Days"), w.Days),
            Note = note
        };

        private void Save()
        {
            PayPeriodChoice choice = Choice();
            string sentence = choice.IsCalendar
                ? string.Format(T("Period_AskCalendar"), _company)
                : string.Format(T("Period_AskCustom"), _company, choice.StartDay, choice.StartDay - 1);
            if (!_start.FromTheStart) sentence += Environment.NewLine + string.Format(T("Period_AskFrom"), _start.Label.ToLower(Fr));
            if (!Dialogs.Ask(sentence, T("Period_Save"), T("Common_Cancel"))) return;

            Result r = _services.PayPeriods.Save(_companyId, choice);
            if (r.IsFailure) { Dialogs.Error(r.Error); return; }
            Load();
            Message = T("Period_Saved");
        }

        private static string MonthName(int year, int month)
        {
            string name = Fr.DateTimeFormat.GetMonthName(month);
            return UiMonths.Name(month, char.ToUpper(name[0], Fr) + name.Substring(1)) + " " + year;
        }

        private static string T(string key) => TranslationSource.Instance[key];
    }

    public sealed class PayPeriodRow
    {
        public string Month { get; set; }
        public string Dates { get; set; }
        public string Days { get; set; }
        public string Note { get; set; }
    }

    public sealed class PayPeriodStartOption
    {
        public PayPeriodStartOption(PayPeriodStart s, string label) { Year = s.Year; Month = s.Month; AlreadyPaid = s.AlreadyPaid; FromTheStart = s.FromTheStart; Label = label; }
        public int Year { get; }
        public int Month { get; }
        public bool AlreadyPaid { get; }
        public bool FromTheStart { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }
}
