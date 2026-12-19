using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One prime in the left list: its name and how many employees have it.</summary>
    public sealed class StandingPrimeItem : ObservableObject
    {
        private int _count;

        public StandingPrimeItem(StandingElementSummary s, bool arabic)
        {
            ElementId = s.ElementId;
            Name = arabic ? s.NameAr : s.NameFr;
            _count = s.AssignedCount;
            Prorates = s.Prorates;
        }

        public long ElementId { get; }
        public string Name { get; }
        public bool Prorates { get; set; }
        public int Count { get => _count; set { if (Set(ref _count, value)) Raise(nameof(CountText)); } }
        public string CountText => _count > 0 ? _count.ToString(CultureInfo.InvariantCulture) : string.Empty;
    }

    /// <summary>One employee for the selected prime: tick for a bulk action, or type the value in place.</summary>
    public sealed class StandingRowItem : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly Action<StandingRowItem> _commit;
        private bool _isChecked;
        private string _valueText;
        private string _committed;

        public StandingRowItem(StandingAssignmentRow r, Action<StandingRowItem> commit)
        {
            _commit = commit;
            EmployeeId = r.EmployeeId;
            Name = r.EmployeeName;
            Department = string.IsNullOrWhiteSpace(r.Department) ? "—" : r.Department;
            BaseText = r.BaseSalary.ToString("N2", Fr);
            Load(r);
        }

        public long EmployeeId { get; }
        public string Name { get; }
        public string Department { get; }
        public string BaseText { get; }
        public DateTime? StartMonth { get; private set; }
        public DateTime? EndMonth { get; private set; }
        public bool HasPrime => !string.IsNullOrEmpty(_committed);
        public string PeriodText { get; private set; }

        public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }

        /// <summary>"5000" or "15%". Committed on Enter / leaving the cell; empty = removed.</summary>
        public string ValueText { get => _valueText; set => Set(ref _valueText, value); }

        public void Commit()
        {
            string now = (_valueText ?? string.Empty).Trim();
            if (string.Equals(now, _committed ?? string.Empty, StringComparison.Ordinal)) return;
            _commit?.Invoke(this);
        }

        public void Load(StandingAssignmentRow r)
        {
            string text = string.Empty;
            if (r.Mode == StandingValueMode.PercentOfBase && r.Percent.HasValue) text = r.Percent.Value.ToString("0.##", Fr) + "%";
            else if (r.Mode == StandingValueMode.Amount && r.Amount.HasValue) text = r.Amount.Value.ToString("0.##", Fr);
            _committed = text;
            _valueText = text;
            StartMonth = r.StartMonth;
            EndMonth = r.EndMonth;
            PeriodText = Period(r);
            Raise(nameof(ValueText)); Raise(nameof(HasPrime)); Raise(nameof(PeriodText));
        }

        private static string Period(StandingAssignmentRow r)
        {
            if (r.Mode == null) return string.Empty;
            string from = r.StartMonth.HasValue ? r.StartMonth.Value.ToString("MM/yyyy", Fr) : null;
            string to = r.EndMonth.HasValue ? r.EndMonth.Value.ToString("MM/yyyy", Fr) : null;
            if (from == null && to == null) return "∞";
            return (from ?? "…") + OptiPaie.Desktop.Localization.UiArrow.Between + (to ?? "…");
        }
    }

    /// <summary>A month choice ("—" = no limit).</summary>
    public sealed class MonthChoice
    {
        public MonthChoice(DateTime? month, string label) { Month = month; Label = label; }
        public DateTime? Month { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }

    /// <summary>
    /// « Primes fixes » — the primes that come back every month. Pick a prime on the left; every employee
    /// is listed on the right with its value for that prime. Type a value in a row (5000 or 15%) and
    /// press Enter: saved. Or tick several (or « Tout cocher »), type one value, « Appliquer aux cochés ».
    /// The month run then applies them by itself; nothing is typed again.
    /// </summary>
    public sealed class StandingPrimesViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AppServices _services;
        private readonly long _companyId;
        private readonly bool _arabic;
        private StandingPrimeItem _selected;
        private string _bulkValue = string.Empty;
        private MonthChoice _startChoice;
        private MonthChoice _endChoice;
        private string _message = string.Empty;
        private bool _loadingProrate;

        public StandingPrimesViewModel(AppServices services, long companyId)
        {
            _services = services;
            _companyId = companyId;
            _arabic = services.Localization != null && services.Localization.IsRightToLeft;

            MonthChoices = BuildMonths();
            _startChoice = MonthChoices[0];
            _endChoice = MonthChoices[0];

            ApplyCommand = new RelayCommand(ApplyChecked);
            RemoveCommand = new RelayCommand(RemoveChecked);
            CheckAllCommand = new RelayCommand(CheckAll);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());

            foreach (StandingElementSummary s in services.StandingPay.GetPrimes(companyId))
                Primes.Add(new StandingPrimeItem(s, _arabic));
            SelectedPrime = Primes.FirstOrDefault();
        }

        public Action RequestClose { get; set; }

        public ObservableCollection<StandingPrimeItem> Primes { get; } = new ObservableCollection<StandingPrimeItem>();
        public ObservableCollection<StandingRowItem> Rows { get; } = new ObservableCollection<StandingRowItem>();
        public IReadOnlyList<MonthChoice> MonthChoices { get; }

        /// <summary>Only Admin / Payroll may change primes; others see them read-only.</summary>
        public bool CanManage => Composition.ScreenAccess.CanEdit(_services, "payroll-elements");
        public bool IsReadOnlyMode => !CanManage;

        public StandingPrimeItem SelectedPrime
        {
            get => _selected;
            set
            {
                if (!Set(ref _selected, value)) return;
                LoadRows();
                _loadingProrate = true;
                Raise(nameof(Prorates));
                Raise(nameof(SelectedTitle));
                _loadingProrate = false;
            }
        }

        public string SelectedTitle => _selected?.Name ?? string.Empty;

        /// <summary>Visible and explicit: does a fixed amount of this prime follow the days worked?</summary>
        public bool Prorates
        {
            get => _selected?.Prorates ?? false;
            set
            {
                if (_selected == null || _loadingProrate || _selected.Prorates == value) return;
                Result r = _services.StandingPay.SetProration(_selected.ElementId, value);
                if (r.IsFailure) { Message = OptiPaie.Desktop.Localization.ServiceText.Show(r.Error); Raise(nameof(Prorates)); return; }
                _selected.Prorates = value;
                Raise(nameof(Prorates));
                Message = value ? L("Prime_ProrateOn") : L("Prime_ProrateOff");
            }
        }

        public string BulkValue { get => _bulkValue; set => Set(ref _bulkValue, value); }
        public MonthChoice StartChoice { get => _startChoice; set => Set(ref _startChoice, value); }
        public MonthChoice EndChoice { get => _endChoice; set => Set(ref _endChoice, value); }
        public string Message { get => _message; private set => Set(ref _message, value); }

        public ICommand ApplyCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand CheckAllCommand { get; }
        public ICommand CloseCommand { get; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private IReadOnlyList<MonthChoice> BuildMonths()
        {
            CultureInfo c = _arabic ? CultureInfo.GetCultureInfo("ar-DZ") : Fr;
            var list = new List<MonthChoice> { new MonthChoice(null, "—") };
            DateTime first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-12);
            for (int i = 0; i < 36; i++)
            {
                DateTime m = first.AddMonths(i);
                list.Add(new MonthChoice(m, m.ToString("MMMM yyyy", c)));
            }
            return list;
        }

        private void LoadRows()
        {
            Rows.Clear();
            if (_selected == null) return;
            foreach (StandingAssignmentRow r in _services.StandingPay.GetAssignments(_companyId, _selected.ElementId))
                Rows.Add(new StandingRowItem(r, CommitRow));
        }

        private void RefreshRows(IEnumerable<long> employeeIds)
        {
            var ids = new HashSet<long>(employeeIds);
            Dictionary<long, StandingAssignmentRow> fresh = _services.StandingPay
                .GetAssignments(_companyId, _selected.ElementId).ToDictionary(r => r.EmployeeId);
            foreach (StandingRowItem row in Rows.Where(r => ids.Contains(r.EmployeeId)))
            {
                if (fresh.TryGetValue(row.EmployeeId, out StandingAssignmentRow r)) row.Load(r);
            }
            _selected.Count = Rows.Count(r => r.HasPrime);
        }

        /// <summary>Typed in a row then Enter: saved for that employee (empty = removed).</summary>
        private void CommitRow(StandingRowItem row)
        {
            if (_selected == null || !CanManage) return;
            string text = (row.ValueText ?? string.Empty).Trim();
            Result result;
            if (text.Length == 0)
            {
                result = _services.StandingPay.Unassign(_selected.ElementId, new[] { row.EmployeeId });
            }
            else if (_services.StandingPay.TryParseValue(text, out StandingValue value))
            {
                // A row keeps its own months; a new one takes the months chosen at the top.
                DateTime? start = row.HasPrime ? row.StartMonth : _startChoice?.Month;
                DateTime? end = row.HasPrime ? row.EndMonth : _endChoice?.Month;
                result = _services.StandingPay.Assign(_selected.ElementId, new[] { row.EmployeeId }, value, start, end);
            }
            else
            {
                Message = L("Prime_ValueInvalid");
                return;
            }

            if (result.IsFailure) { Message = OptiPaie.Desktop.Localization.ServiceText.Show(result.Error); return; }
            RefreshRows(new[] { row.EmployeeId });
            Message = row.Name + " · " + _selected.Name + " : " + (text.Length == 0 ? L("Prime_Removed") : text);
        }

        private void CheckAll()
        {
            bool all = Rows.Count > 0 && Rows.All(r => r.IsChecked);
            foreach (StandingRowItem r in Rows) r.IsChecked = !all;
        }

        private void ApplyChecked()
        {
            if (_selected == null) return;
            List<long> ids = Rows.Where(r => r.IsChecked).Select(r => r.EmployeeId).ToList();
            if (ids.Count == 0) { Message = L("Prime_NoneChecked"); return; }
            if (!_services.StandingPay.TryParseValue(_bulkValue, out StandingValue value)) { Message = L("Prime_ValueInvalid"); return; }

            Result result = _services.StandingPay.Assign(_selected.ElementId, ids, value, _startChoice?.Month, _endChoice?.Month);
            if (result.IsFailure) { Message = OptiPaie.Desktop.Localization.ServiceText.Show(result.Error); return; }
            RefreshRows(ids);
            Message = string.Format(Fr, L("Prime_Applied"), _selected.Name, ids.Count);
        }

        private void RemoveChecked()
        {
            if (_selected == null) return;
            List<long> ids = Rows.Where(r => r.IsChecked && r.HasPrime).Select(r => r.EmployeeId).ToList();
            if (ids.Count == 0) { Message = L("Prime_NoneChecked"); return; }
            Result result = _services.StandingPay.Unassign(_selected.ElementId, ids);
            if (result.IsFailure) { Message = OptiPaie.Desktop.Localization.ServiceText.Show(result.Error); return; }
            RefreshRows(ids);
            Message = string.Format(Fr, L("Prime_RemovedMany"), _selected.Name, ids.Count);
        }
    }
}
