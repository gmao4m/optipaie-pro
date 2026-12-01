using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One employee row of the opening-balance screen (typed values are kept as text).</summary>
    public sealed class LeaveOpeningRowVM : ObservableObject
    {
        private string _days;
        private string _south;

        public LeaveOpeningRowVM(LeaveOpeningRow row)
        {
            EmployeeId = row.EmployeeId;
            EmployeeName = row.EmployeeName;
            HireText = row.HireDate.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
            _days = row.Days.HasValue ? row.Days.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            _south = row.SouthExtraDays.HasValue ? row.SouthExtraDays.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;
            PreviousDate = row.AsOfDate;
        }

        public long EmployeeId { get; }
        public string EmployeeName { get; }
        public string HireText { get; }
        public DateTime? PreviousDate { get; }

        /// <summary>Remaining annual leave on the chosen date (empty = no opening balance).</summary>
        public string Days { get => _days; set => Set(ref _days, value); }

        /// <summary>Southern-wilaya extra days per year for this employee (empty = the company's value).</summary>
        public string South { get => _south; set => Set(ref _south, value); }
    }

    /// <summary>
    /// « Soldes d'ouverture » — the remaining leave of every employee on one date, typed in one pass
    /// (like the primes screen) when a company starts using the program. From the next day on the
    /// program accrues on top of it. Saved in one transaction; a refused row names the employee.
    /// </summary>
    public sealed class LeaveOpeningViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly Company _company;
        private DateTime _asOf;
        private string _allValue = string.Empty;
        private string _status = string.Empty;

        public LeaveOpeningViewModel(AppServices services, Company company)
        {
            _services = services;
            _company = company;

            // Default date: the last day of the previous month (a clean month boundary).
            DateTime first = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            _asOf = first.AddDays(-1);

            foreach (LeaveOpeningRow r in services.Leave.GetOpeningBalances(company.Id)) Rows.Add(new LeaveOpeningRowVM(r));
            DateTime? existing = Rows.Where(r => r.PreviousDate.HasValue).Select(r => r.PreviousDate.Value).OrderByDescending(d => d).FirstOrDefault();
            if (existing.HasValue && existing.Value != default(DateTime)) _asOf = existing.Value.Date;

            ApplyAllCommand = new RelayCommand(ApplyAll, () => !string.IsNullOrWhiteSpace(_allValue));
            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));
            _status = string.Format(L("LeaveOpen_Count"), Rows.Count);
        }

        public Action<bool> RequestClose { get; set; }

        public string CompanyName => _company?.NameFr;

        public ObservableCollection<LeaveOpeningRowVM> Rows { get; } = new ObservableCollection<LeaveOpeningRowVM>();

        public DateTime AsOf { get => _asOf; set => Set(ref _asOf, value.Date); }

        /// <summary>A value to give every employee at once (then corrected row by row if needed).</summary>
        public string AllValue
        {
            get => _allValue;
            set { if (Set(ref _allValue, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        public string Status { get => _status; private set => Set(ref _status, value); }

        public ICommand ApplyAllCommand { get; }
        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }

        private void ApplyAll()
        {
            foreach (LeaveOpeningRowVM r in Rows) r.Days = _allValue.Trim();
        }

        private void Save()
        {
            var inputs = new List<LeaveOpeningInput>();
            foreach (LeaveOpeningRowVM r in Rows)
            {
                decimal? days = null, south = null;
                if (!string.IsNullOrWhiteSpace(r.Days))
                {
                    if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(r.Days, out decimal d))
                    {
                        Dialogs.Error(r.EmployeeName + " : « " + r.Days + " » n'est pas un nombre de jours." + Environment.NewLine
                            + r.EmployeeName + " : « " + r.Days + " » ليس عددًا صحيحًا من الأيام.");
                        return;
                    }
                    days = d;
                }
                if (!string.IsNullOrWhiteSpace(r.South))
                {
                    if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(r.South, out decimal s))
                    {
                        Dialogs.Error(r.EmployeeName + " : « " + r.South + " » n'est pas un nombre de jours." + Environment.NewLine
                            + r.EmployeeName + " : « " + r.South + " » ليس عددًا صحيحًا من الأيام.");
                        return;
                    }
                    south = s;
                }
                inputs.Add(new LeaveOpeningInput { EmployeeId = r.EmployeeId, Days = days, SouthExtraDays = south });
            }

            Result result = _services.Leave.SaveOpeningBalances(_company.Id, _asOf, inputs);
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            RequestClose?.Invoke(true);
        }

        private static string L(string key) => TranslationSource.Instance[key];
    }
}
