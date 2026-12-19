using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One payroll month offered in the evaluation-prime dialog.</summary>
    public sealed class PrimeMonthOption
    {
        public PrimeMonthOption(DateTime first, string label) { First = first; Label = label; }
        public DateTime First { get; }
        public string Label { get; }
    }

    /// <summary>
    /// 1.53.0 - « a result that can become a prime ». From ONE completed evaluation the user picks a
    /// prime rubrique, TYPES the amount and the payroll month, then confirms. Nothing is computed from
    /// the score. The prime then flows into payroll through the existing primes mechanism.
    /// </summary>
    public sealed class EvaluationPrimeViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AppServices _services;
        private readonly long _companyId;
        private readonly EvaluationSummary _evaluation;
        private StandingElementSummary _selectedPrime;
        private PrimeMonthOption _selectedMonth;
        private string _amountText = string.Empty;

        public EvaluationPrimeViewModel(AppServices services, long companyId, EvaluationSummary evaluation)
        {
            _services = services;
            _companyId = companyId;
            _evaluation = evaluation;
            Primes = _services.StandingPay.GetPrimes(companyId).ToList();
            _selectedPrime = Primes.Count == 1 ? Primes[0] : null; // the user chooses: never a rubrique picked for him
            DateTime now = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            Months = Enumerable.Range(-1, 7).Select(i => now.AddMonths(i))
                .Select(m => new PrimeMonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m.Month, Fr.TextInfo.ToTitleCase(m.ToString("MMMM", Fr))) + " " + m.Year)).ToList();
            _selectedMonth = Months[1];
            ConfirmCommand = new RelayCommand(Confirm);
            CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));
        }

        public Action<bool> RequestClose { get; set; }
        public ICommand ConfirmCommand { get; }
        public ICommand CancelCommand { get; }

        public string Heading => _evaluation.EmployeeName + " · " + (_evaluation.PeriodName ?? string.Empty) + " · "
            + _evaluation.TotalScore.ToString("0.#", Fr) + " / 100";

        public IReadOnlyList<StandingElementSummary> Primes { get; }
        public bool HasPrimes => Primes.Count > 0;
        public StandingElementSummary SelectedPrime { get => _selectedPrime; set => Set(ref _selectedPrime, value); }

        public IReadOnlyList<PrimeMonthOption> Months { get; }
        public PrimeMonthOption SelectedMonth { get => _selectedMonth; set => Set(ref _selectedMonth, value); }

        /// <summary>Typed by the user. Empty by default: the program proposes no amount.</summary>
        public string AmountText { get => _amountText; set => Set(ref _amountText, value); }

        private void Confirm()
        {
            if (_selectedPrime == null) { Dialogs.Error(L(HasPrimes ? "EvalPrime_Choose" : "EvalPrime_NoPrime")); return; }
            if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(_amountText, out decimal amount) || amount <= 0m)
            {
                Dialogs.Error(L("EvalPrime_AmountInvalid"));
                return;
            }
            if (_selectedMonth == null) return;
            string ask = string.Format(Fr, L("EvalPrime_Confirm"), OptiPaie.Desktop.Localization.UiNames.Item(_selectedPrime.NameFr, _selectedPrime.NameAr), amount.ToString("N2", Fr),
                _evaluation.EmployeeName, _selectedMonth.Label);
            if (!Dialogs.Confirm(ask)) return;

            Result r = OptiPaie.Services.EvaluationPrime.Create(_services.StandingPay, _services.Performance, _services.Audit,
                _companyId, _evaluation.EvaluationId, _selectedPrime.ElementId, amount, _selectedMonth.First.Year, _selectedMonth.First.Month);
            if (r.IsFailure) { Dialogs.Error(r.Error); return; }
            Dialogs.Info(string.Format(Fr, L("EvalPrime_Done"), _selectedMonth.Label));
            RequestClose?.Invoke(true);
        }

        private string L(string key) => _services.Localization.GetString(key);
    }
}
