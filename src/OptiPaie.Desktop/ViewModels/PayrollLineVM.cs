using System;
using System.Globalization;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// One editable worksheet line (base salary or an element), modelled like an
    /// accountant's payroll grid: Libellé · Base · Taux · Gain · Retenue.
    ///
    /// Taux supports two modes, auto-detected from the text the user types:
    ///   "2"    → multiplier   → Amount = Base × 2        (23 000 × 2 = 46 000)
    ///   "10%"  → percentage   → Amount = Base × 10 / 100 (10 000 × 10% = 1 000)
    /// Empty Taux → Amount = Base. Everything refreshes instantly.
    /// </summary>
    public sealed class PayrollLineVM : ObservableObject
    {
        private readonly Action _changed;
        private string _rubrique;
        private string _base;
        private string _taux;

        public PayrollLineVM(Action changed)
        {
            _changed = changed;
        }

        public bool IsBaseSalary { get; set; }
        public bool IsManual { get; set; }

        /// <summary>
        /// True for the automatic "Remboursement prêt" line added by the Loans module.
        /// The engine still treats it as an ordinary manual deduction; this flag only
        /// tells the worksheet to record the recovery against the loan when payroll is
        /// saved.
        /// </summary>
        public bool IsLoan { get; set; }

        /// <summary>1.59.0: the advance/loan this line withholds (0 = none) - the line opens it.</summary>
        public long LoanId { get; set; }

        /// <summary>« échéance 2 sur 3 · voir l'avance › » under the label of a loan line.</summary>
        public string LoanLinkText { get; set; }

        public bool HasLoanLink => LoanId > 0;
        public long ElementId { get; set; }
        public bool IsGain { get; set; }

        /// <summary>
        /// For a line the payroll added by itself (a standing prime or paid hours): the EXACT entry the
        /// month run sends for it, so the worksheet and the month run compute the same. Any edit of
        /// Base or Taux turns the line into a one-month override (this is cleared) — the employee's
        /// standing list is never touched. Removing the line drops it for this month only.
        /// </summary>
        public OptiPaie.Core.Dtos.PayrollElementEntry StandingEntry { get; set; }

        /// <summary>True while the line is the automatic one (shown with a small "auto" hint).</summary>
        public bool IsStanding => StandingEntry != null;

        public string Rubrique
        {
            get => _rubrique;
            set { if (Set(ref _rubrique, value)) { _rubriqueAr = null; Raise(nameof(RubriqueDisplay)); } }
        }

        private string _rubriqueAr;

        /// <summary>1.65.0: the Arabic name of a catalogue item, shown on the Arabic screen only. Typing another
        /// label drops it. What is stored, sent to the engine and printed stays <see cref="Rubrique"/> (French).
        /// Set it after <see cref="Rubrique"/>.</summary>
        public string RubriqueAr
        {
            get => _rubriqueAr;
            set { if (Set(ref _rubriqueAr, value)) Raise(nameof(RubriqueDisplay)); }
        }

        /// <summary>
        /// What the grid shows. A label with no Arabic letter is wrapped in Unicode LRE…PDF marks so the
        /// right-to-left (Arabic) screen keeps it as one left-to-right run — "Heures supplémentaires +50 %"
        /// never turns into "% Heures supplémentaires +50". Display only: the label stored, sent to the
        /// engine and printed is <see cref="Rubrique"/> itself, without any mark.
        /// </summary>
        public string RubriqueDisplay
        {
            get
            {
                // The two lines the PROGRAM writes (loan instalment, advance) read in Arabic on the Arabic
                // screen; the label sent to the engine and printed stays the French one (the payslip is French).
                if (IsLoan && OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft)
                {
                    switch ((_rubrique ?? string.Empty).Trim())
                    {
                        case OptiPaie.Core.Payroll.LoanLines.LoanLabel: return "استرجاع قرض";
                        case OptiPaie.Core.Payroll.LoanLines.AdvanceLabel: return "استرجاع تسبيق على الأجر";
                    }
                }
                return OptiPaie.Desktop.Localization.UiNames.Item(_rubrique, _rubriqueAr) ?? string.Empty;
            }
        }

        /// <summary>
        /// Base as free text — bound directly to the grid (no value converter), exactly like
        /// <see cref="Taux"/>. A raw string never rejects a keystroke, so the comma (26,5) or dot
        /// (26.5) is always accepted whatever the Windows locale; the numeric value is parsed on the
        /// fly by <see cref="BaseValue"/>. (A decimal binding + converter got the separator eaten
        /// mid-typing inside the DataGrid — the exact blocker the client hit.)
        /// </summary>
        public string Base
        {
            get => _base;
            set { if (Set(ref _base, value)) { DropStanding(); _engineAmount = null; RaiseAmounts(); _changed?.Invoke(); } }
        }

        private void DropStanding()
        {
            if (StandingEntry == null) return;
            StandingEntry = null;
            Raise(nameof(IsStanding));
        }

        /// <summary>The Base text as a number — comma or dot accepted; 0 when blank/invalid.</summary>
        public decimal BaseValue =>
            OptiPaie.Common.Text.FlexibleNumber.TryParse(_base, out decimal b) ? b : 0m;

        /// <summary>Rate text — "2" (multiplier) or "10%" (percentage).</summary>
        public string Taux
        {
            get => _taux;
            set { if (Set(ref _taux, value)) { DropStanding(); _engineAmount = null; RaiseAmounts(); _changed?.Invoke(); } }
        }

        /// <summary>
        /// The RAW worksheet amount (Base × Taux). This is the ENGINE INPUT — what
        /// <c>BuildRequest</c> sends as the base override / line amount — and is never prorated
        /// here. The engine does any proration. Displayed figures use <see cref="Gain"/>/<see
        /// cref="Retenue"/>, which prefer the engine's own computed amount (see <see cref="SetEngineAmount"/>).
        /// </summary>
        public decimal Amount
        {
            get
            {
                decimal b = BaseValue;
                decimal? factor = ParseFactor(_taux);
                return factor.HasValue ? b * factor.Value : b;
            }
        }

        private decimal? _engineAmount;

        /// <summary>
        /// Pushes back the EXACT amount the engine computed for this line (prorated for a partial
        /// month) after each recompute, so the worksheet's Gain/Retenue columns show the same
        /// figures as the fiche, the totals, the archived bulletin and the CNAS base — never the
        /// raw, un-prorated Base×Taux. It is display-only: <see cref="Amount"/> (the engine input)
        /// is untouched. Cleared on any Base/Taux edit so a fresh keystroke shows the typed value
        /// until the next recompute sets it again.
        /// </summary>
        public void SetEngineAmount(decimal? amount)
        {
            _engineAmount = amount;
            RaiseAmounts();
        }

        /// <summary>What is shown in the Gain/Retenue column: the engine's amount when known,
        /// otherwise the raw Base×Taux (before the first recompute).</summary>
        private decimal DisplayAmount => _engineAmount ?? Amount;

        public decimal? Gain => IsGain ? DisplayAmount : (decimal?)null;
        public decimal? Retenue => IsGain ? (decimal?)null : DisplayAmount;

        public bool CanRemove => !IsBaseSalary;

        private void RaiseAmounts()
        {
            Raise(nameof(Amount));
            Raise(nameof(Gain));
            Raise(nameof(Retenue));
        }

        /// <summary>
        /// What the payslip prints in Base / Taux for a worksheet line with a Taux: the base as the
        /// quantity, and the rate as a percentage ("15 %") or a multiplier ("13"). Nothing when the Taux
        /// is empty (the line prints its amount, as before). Display only.
        /// </summary>
        public static void DisplayFactors(string baseText, string taux, out decimal? quantity, out decimal? rate, out decimal? unitPrice)
        {
            quantity = rate = unitPrice = null;
            decimal? factor = ParseFactor(taux);
            if (!factor.HasValue || string.IsNullOrWhiteSpace(baseText)) return;
            if (!OptiPaie.Common.Text.FlexibleNumber.TryParse(baseText.Trim().Replace(" ", string.Empty).Replace("\u00A0", string.Empty).Replace("\u202F", string.Empty), out decimal b)) return;
            quantity = b;
            if (taux.Trim().EndsWith("%")) rate = factor.Value;
            else unitPrice = factor.Value;
        }

        /// <summary>Turns the Taux text into a multiplier factor: "10%" → 0.10, "2" → 2, empty → none.</summary>
        public static decimal? ParseFactor(string taux)
        {
            if (string.IsNullOrWhiteSpace(taux))
            {
                return null;
            }

            string s = taux.Trim();
            bool percent = s.EndsWith("%");
            string number = percent ? s.Substring(0, s.Length - 1) : s;

            // Accept comma OR dot as the decimal separator, whatever the Windows locale.
            if (OptiPaie.Common.Text.FlexibleNumber.TryParse(number, out decimal value))
            {
                return percent ? value / 100m : value;
            }

            return null;
        }
    }
}
