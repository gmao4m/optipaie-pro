using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Dtos;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>A month that has saved payslips (or "the whole year" of it).</summary>
    public sealed class CloseMonthItem
    {
        public CloseMonthItem(int year, int month, string label) { Year = year; Month = month; Label = label; }
        public int Year { get; }
        public int Month { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }

    /// <summary>One payment channel shown as a choice ("Banque · 12 · 540 000,00 DA").</summary>
    /// <summary>One named problem, shown as two lines (screen language first), each in its own direction.</summary>
    public sealed class ProblemLine
    {
        public string First { get; set; }
        public string Second { get; set; }
        public System.Windows.FlowDirection FirstFlow { get; set; }
        public System.Windows.FlowDirection SecondFlow { get; set; }
    }

    public sealed class ChannelItem : ObservableObject
    {
        private bool _isSelected;
        private string _label;
        public ChannelItem(PaymentChannel channel, string label) { Channel = channel; _label = label; }
        public PaymentChannel Channel { get; }
        public string Label { get => _label; set => Set(ref _label, value); }
        public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    }

    /// <summary>
    /// « Clôture du mois » — the month-end papers, produced from the payslips already saved: the livre de paie
    /// (month or year), the IRG / CNAS totals, and the bank / CCP / cash / cheque lists. Opens on the most
    /// recent closed month with the livre de paie already produced; nothing to configure. Read-only: nothing
    /// is recalculated. A page that does not reconcile is shown with the reason and never printed.
    /// </summary>
    public sealed class MonthCloseViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AppServices _services;
        private readonly long _companyId;
        private readonly bool _arabic;
        private CloseMonthItem _month;
        private bool _wholeYear;
        private int _tab;
        private PayrollJournal _journal;
        private TaxTotals _tax;
        private PaymentLists _payments;
        private ChannelItem _channel;
        private string _status = string.Empty;
        private string _problems = string.Empty;

        public MonthCloseViewModel(AppServices services, long companyId)
        {
            _services = services;
            _companyId = companyId;
            _arabic = services.Localization != null && services.Localization.IsRightToLeft;

            CultureInfo c = _arabic ? CultureInfo.GetCultureInfo("ar-DZ") : Fr;
            foreach ((int y, int m) in services.MonthClose.GetClosedMonths(companyId))
            {
                Months.Add(new CloseMonthItem(y, m, c.TextInfo.ToTitleCase(new DateTime(y, m, 1).ToString("MMMM yyyy", c))));
            }

            foreach (PaymentChannel ch in new[] { PaymentChannel.Bank, PaymentChannel.Ccp, PaymentChannel.Cash, PaymentChannel.Cheque })
            {
                var item = new ChannelItem(ch, ChannelName(ch));
                Channels.Add(item);
            }

            ExportPdfCommand = new RelayCommand(ExportPdf, () => CanExport);
            ExportExcelCommand = new RelayCommand(ExportExcel, () => CanExport);
            ExportCsvCommand = new RelayCommand(ExportCsv, () => CanExport && _tab == 2);
            SelectChannelCommand = new RelayCommand(o => SelectedChannel = o as ChannelItem);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());

            _channel = Channels[0];
            _channel.IsSelected = true;
            _month = Months.FirstOrDefault();
            Produce();
        }

        public Action RequestClose { get; set; }

        public ObservableCollection<CloseMonthItem> Months { get; } = new ObservableCollection<CloseMonthItem>();
        public ObservableCollection<ChannelItem> Channels { get; } = new ObservableCollection<ChannelItem>();
        public ObservableCollection<JournalRow> JournalRows { get; } = new ObservableCollection<JournalRow>();
        public ObservableCollection<TaxRow> TaxRows { get; } = new ObservableCollection<TaxRow>();
        public ObservableCollection<PaymentRow> PaymentRows { get; } = new ObservableCollection<PaymentRow>();
        public ObservableCollection<ProblemLine> ProblemLines { get; } = new ObservableCollection<ProblemLine>();

        public bool HasMonths => Months.Count > 0;

        public CloseMonthItem SelectedMonth
        {
            get => _month;
            set { if (Set(ref _month, value)) Produce(); }
        }

        /// <summary>The livre de paie and the tax totals for the whole year of the selected month.</summary>
        public bool WholeYear
        {
            get => _wholeYear;
            set { if (Set(ref _wholeYear, value)) Produce(); }
        }

        /// <summary>0 = livre de paie, 1 = IRG et cotisations, 2 = paiements.</summary>
        public int SelectedTab
        {
            get => _tab;
            set { if (Set(ref _tab, value)) { Refresh(); } }
        }

        public ChannelItem SelectedChannel
        {
            get => _channel;
            set
            {
                if (value == null || ReferenceEquals(value, _channel)) return;
                if (_channel != null) _channel.IsSelected = false;
                _channel = value;
                _channel.IsSelected = true;
                Raise(nameof(SelectedChannel));
                FillPayments();
                Refresh();
            }
        }

        public string Status { get => _status; private set => Set(ref _status, value); }
        public string Problems { get => _problems; private set { if (Set(ref _problems, value)) Raise(nameof(HasProblems)); } }
        public bool HasProblems => !string.IsNullOrEmpty(_problems);

        // ---- totals shown on screen
        public string JournalTotals => _journal == null ? string.Empty : string.Format(Fr,
            "{0} {1}  ·  {2} {3:N2}  ·  {4} {5:N2}  ·  {6} {7:N2}  ·  {8} {9:N2}",
            L("Close_Payslips"), _journal.Totals.Payslips, L("Close_Brut"), _journal.Totals.Brut,
            L("Close_Cnas"), _journal.Totals.CnasEmployee, L("Close_Irg"), _journal.Totals.Irg, L("Close_Net"), _journal.Totals.Net);

        public string IrgTotal => _tax == null ? "—" : _tax.Totals.Irg.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string ImposableTotal => _tax == null ? "—" : _tax.Totals.Imposable.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string CnasEmployeeTotal => _tax == null ? "—" : _tax.Totals.CnasEmployee.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string CnasEmployerTotal => _tax == null ? "—" : _tax.Totals.CnasEmployer.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string CnasTotal => _tax == null ? "—" : (_tax.Totals.CnasEmployee + _tax.Totals.CnasEmployer).ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string CotisableTotal => _tax == null ? "—" : _tax.Totals.Cotisable.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da;
        public string DacCheck => _tax == null || !_tax.DacChecked ? string.Empty
            : (_tax.Reconciled ? L("Close_DacOk") : L("Close_DacKo"));

        public string ChannelTotal
        {
            get
            {
                if (_payments == null || _channel == null) return string.Empty;
                PaymentList l = _payments.Get(_channel.Channel);
                // In a right-to-left line a Latin "DA" jumps before the number; Arabic gets «دج».
                return string.Format(Fr, "{0} {1}  ·  {2} {3:N2} {4}", L("Close_Beneficiaries"), l.Count, L("Close_Total"), l.Total,
                    _arabic ? "دج" : "DA");
            }
        }

        public bool IsPaymentsTab => _tab == 2;

        /// <summary>The payment lists are monthly; the year applies to the livre de paie and the tax totals.</summary>
        public bool CanChooseYear => _tab != 2;

        public bool CanExport
        {
            get
            {
                if (_month == null) return false;
                switch (_tab)
                {
                    case 0: return _journal != null && !_journal.IsEmpty && _journal.Reconciled;
                    case 1: return _tax != null && !_tax.IsEmpty && _tax.Reconciled;
                    default: return _payments != null && _channel != null && _payments.Get(_channel.Channel).Count > 0;
                }
            }
        }

        public ICommand ExportPdfCommand { get; }
        public ICommand ExportExcelCommand { get; }
        public ICommand ExportCsvCommand { get; }
        public ICommand SelectChannelCommand { get; }
        public ICommand CloseCommand { get; }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private string ChannelName(PaymentChannel c)
        {
            switch (c)
            {
                case PaymentChannel.Ccp: return L("Close_ChannelCcp");
                case PaymentChannel.Cash: return L("Close_ChannelCash");
                case PaymentChannel.Cheque: return L("Close_ChannelCheque");
                default: return L("Close_ChannelBank");
            }
        }

        // ------------------------------------------------------------------ producing

        private void Produce()
        {
            JournalRows.Clear(); TaxRows.Clear(); PaymentRows.Clear();
            _journal = null; _tax = null; _payments = null;
            if (_month == null)
            {
                Status = L("Close_NoMonth");
                Problems = string.Empty;
                Refresh();
                return;
            }

            int? month = _wholeYear ? (int?)null : _month.Month;
            _journal = _services.MonthClose.BuildJournal(_companyId, _month.Year, month);
            _tax = _services.MonthClose.BuildTaxTotals(_companyId, _month.Year, month);
            _payments = _services.MonthClose.BuildPaymentLists(_companyId, _month.Year, _month.Month);

            foreach (JournalRow r in _journal.Rows) JournalRows.Add(r);
            foreach (TaxRow r in _tax.Rows) TaxRows.Add(r);
            foreach (ChannelItem c in Channels)
            {
                PaymentList l = _payments.Get(c.Channel);
                c.Label = ChannelName(c.Channel) + "  ·  " + l.Count;
            }
            FillPayments();
            Refresh();
        }

        private void FillPayments()
        {
            PaymentRows.Clear();
            if (_payments == null || _channel == null) return;
            foreach (PaymentRow r in _payments.Get(_channel.Channel).Rows) PaymentRows.Add(r);
        }

        private void Refresh()
        {
            List<PayrollNotice> problems;
            switch (_tab)
            {
                case 0: problems = _journal == null ? null : _journal.Problems.Concat(_journal.Warnings).ToList(); break;
                case 1: problems = _tax == null ? null : _tax.Problems.Concat(_tax.Notes).ToList(); break;
                default: problems = _payments == null ? null : _payments.Problems.Concat(_payments.Notes).ToList(); break;
            }
            Problems = problems == null || problems.Count == 0 ? string.Empty
                : string.Join(Environment.NewLine, problems.Select(p => _arabic ? p.Ar + "  ·  " + p.Fr : p.Fr + "  ·  " + p.Ar));
            // Arabic and French never share a line: a mixed line comes out with its punctuation reversed.
            ProblemLines.Clear();
            var rtl = System.Windows.FlowDirection.RightToLeft; var ltr = System.Windows.FlowDirection.LeftToRight;
            // 1.64.0: each warning in the screen's language only (the Arabic screen showed the French copy under it).
            foreach (PayrollNotice p in problems ?? new List<PayrollNotice>())
                ProblemLines.Add(_arabic
                    ? new ProblemLine { First = string.IsNullOrEmpty(p.Ar) ? p.Fr : p.Ar, FirstFlow = rtl, Second = string.Empty, SecondFlow = ltr }
                    : new ProblemLine { First = p.Fr, FirstFlow = ltr, Second = string.Empty, SecondFlow = rtl });

            if (_month != null)
            {
                bool ok = _tab == 0 ? _journal?.Reconciled ?? false : _tab == 1 ? _tax?.Reconciled ?? false : true;
                Status = _tab == 2 ? (_payments != null && _payments.Problems.Count > 0 ? L("Close_PaymentsNamed") : L("Close_PaymentsOk"))
                    : ok ? L("Close_Reconciled") : L("Close_NotReconciled");
            }

            foreach (string p in new[] { nameof(JournalTotals), nameof(IrgTotal), nameof(ImposableTotal), nameof(CnasEmployeeTotal),
                         nameof(CnasEmployerTotal), nameof(CnasTotal), nameof(CotisableTotal), nameof(DacCheck), nameof(ChannelTotal),
                         nameof(CanExport), nameof(IsPaymentsTab), nameof(CanChooseYear), nameof(HasMonths) })
                Raise(p);
            CommandManager.InvalidateRequerySuggested();
        }

        // ------------------------------------------------------------------ export

        private string FileBase()
        {
            string period = _wholeYear && _tab != 2 ? _month.Year.ToString(CultureInfo.InvariantCulture)
                : _month.Year.ToString(CultureInfo.InvariantCulture) + "-" + _month.Month.ToString("00", CultureInfo.InvariantCulture);
            switch (_tab)
            {
                case 0: return "livre-de-paie_" + period;
                case 1: return "irg-cnas_" + period;
                default: return _channel.Channel.ToString().ToLowerInvariant() + "_" + period;
            }
        }

        private string AskPath(string filter, string ext)
        {
            var dialog = new SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = filter, FileName = FileBase() + ext };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        /// <summary>
        /// The language of the PAPER (owner's rule, guide-book batch): a document that leaves the company is
        /// always French - the livre de paie (inspector) and the bank / CCP lists (the bank, Algérie Poste).
        /// What stays in the office follows the program: the cash and cheque lists. The IRG / CNAS totals keep
        /// following the program until the owner decides (it is a worksheet, but read for the G50 and CNAS).
        /// </summary>
        private bool PaperArabic()
        {
            if (!_arabic) return false;
            if (_tab == 0) return false;
            if (_tab == 1) return true;
            return _channel.Channel == PaymentChannel.Cash || _channel.Channel == PaymentChannel.Cheque;
        }

        private void ExportPdf()
        {
            if (!CanExport) return;
            string path = AskPath("PDF (*.pdf)|*.pdf", ".pdf");
            if (path == null) return;
            try
            {
                switch (_tab)
                {
                    case 0: new PayrollJournalDocument(_journal, PaperArabic()).GeneratePdf(path); break;
                    case 1: new TaxTotalsDocument(_tax, PaperArabic()).GeneratePdf(path); break;
                    default: new PaymentListDocument(_payments, _channel.Channel, PaperArabic()).GeneratePdf(path); break;
                }
                Status = L("Close_Saved") + "  " + path;
            }
            catch (Exception ex)
            {
                Dialogs.Error(L("Close_SaveFailed") + Environment.NewLine + ex.Message);
            }
        }

        private void ExportExcel()
        {
            if (!CanExport) return;
            string path = AskPath("Excel (*.xlsx)|*.xlsx", ".xlsx");
            if (path == null) return;
            try
            {
                switch (_tab)
                {
                    case 0: _services.MonthClose.ExportJournalXlsx(_journal, path, PaperArabic()); break;
                    case 1: _services.MonthClose.ExportTaxXlsx(_tax, path, PaperArabic()); break;
                    default: _services.MonthClose.ExportPaymentsXlsx(_payments, _channel.Channel, path, PaperArabic()); break;
                }
                Status = L("Close_Saved") + "  " + path;
            }
            catch (Exception ex)
            {
                Dialogs.Error(L("Close_SaveFailed") + Environment.NewLine + ex.Message);
            }
        }

        private void ExportCsv()
        {
            if (!CanExport || _tab != 2) return;
            string path = AskPath("CSV (*.csv)|*.csv", ".csv");
            if (path == null) return;
            try
            {
                _services.MonthClose.ExportPaymentsCsv(_payments, _channel.Channel, path);
                Status = L("Close_Saved") + "  " + path;
            }
            catch (Exception ex)
            {
                Dialogs.Error(L("Close_SaveFailed") + Environment.NewLine + ex.Message);
            }
        }
    }
}
