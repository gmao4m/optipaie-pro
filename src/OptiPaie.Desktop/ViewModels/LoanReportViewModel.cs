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
    /// <summary>One line of the « Avances et prêts » table (already formatted).</summary>
    public sealed class LoanReportLine
    {
        public string EmployeeName { get; set; }
        public string Granted { get; set; }
        public string Repaid { get; set; }
        public string Owed { get; set; }
        public string Next { get; set; }
        public bool IsTotal { get; set; }
    }

    /// <summary>
    /// 1.50.0 — « Suivi des avances »: three figures, each alone (granted this month, repaid this month,
    /// still owed today by the whole company), then one table. A month, a name search and an
    /// open / closed filter. Printable in French or Arabic (the program's language) and exportable.
    /// The figures are the totals of the table's columns (the service builds both from one pass).
    /// </summary>
    public sealed class LoanReportViewModel : ObservableObject, IActivable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private LoanMonthReport _report;
        private int _year = DateTime.Today.Year;
        private int _month = DateTime.Today.Month;
        private string _search = string.Empty;
        private FilterOption _filter;
        private string _status = string.Empty;

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public LoanReportViewModel(AppServices services)
        {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this,
                () => (string.IsNullOrWhiteSpace(Search) ? 0 : 1) + (SelectedFilter != null && SelectedFilter.Key != "all" ? 1 : 0),
                () => { Search = string.Empty; SelectedFilter = Filters0(); }, nameof(Search), nameof(SelectedFilter));

            _services = services;
            for (int y = DateTime.Today.Year - 3; y <= DateTime.Today.Year + 1; y++) Years.Add(y);
            bool ar = services.Localization.IsRightToLeft;
            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, LoanMonthReportDocument.MonthName(m, ar)));
            Filters.Add(new FilterOption("all", L("LoanReport_All")));
            Filters.Add(new FilterOption("open", L("LoanReport_Open")));
            Filters.Add(new FilterOption("closed", L("LoanReport_Closed")));
            _filter = Filters[0];

            PrintCommand = new RelayCommand(Print, () => _report != null);
            ExportCommand = new RelayCommand(Export, () => _report != null);
        }

        public sealed class FilterOption
        {
            public FilterOption(string key, string label) { Key = key; Label = label; }
            public string Key { get; }
            public string Label { get; }
        }

        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<FilterOption> Filters { get; } = new ObservableCollection<FilterOption>();
        public ObservableCollection<LoanReportLine> Lines { get; } = new ObservableCollection<LoanReportLine>();

        public int SelectedYear { get => _year; set { if (Set(ref _year, value)) Load(); } }
        public int SelectedMonth { get => _month; set { if (Set(ref _month, value)) Load(); } }
        public string Search { get => _search; set { if (Set(ref _search, value ?? string.Empty)) Fill(); } }
        public FilterOption SelectedFilter { get => _filter; set { if (Set(ref _filter, value)) Fill(); } }
        private FilterOption Filters0() => Filters.Count > 0 ? Filters[0] : null;

        public string GrantedText => _report != null ? _report.GrantedThisMonth.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—";   // 1.73.0: every amount carries its unit
        public string RepaidText => _report != null ? _report.RepaidThisMonth.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—";   // 1.73.0: every amount carries its unit
        public string OwedText => _report != null ? _report.OwedToday.ToString("N2", Fr) + " " + OptiPaie.Desktop.Localization.UiMoney.Da : "—";   // 1.73.0: every amount carries its unit

        public string RepaidDetail => _report == null ? string.Empty : string.Format(Fr, L("LoanReport_RepaidDetail"),
            _report.RepaidOnPayslips.ToString("N2", Fr), _report.RepaidByHand.ToString("N2", Fr), _report.RepaidAtExit.ToString("N2", Fr));

        public string StatusMessage { get => _status; private set => Set(ref _status, value); }

        public ICommand PrintCommand { get; }
        public ICommand ExportCommand { get; }

        public void OnActivated() => Load();

        private void Load()
        {
            var company = _services.CompanyContext.Active;
            if (company == null) return;
            _report = _services.Loans.BuildMonthReport(company.Id, _year, _month);
            Raise(nameof(GrantedText)); Raise(nameof(RepaidText)); Raise(nameof(OwedText)); Raise(nameof(RepaidDetail));
            Fill();
        }

        /// <summary>The rows the screen shows (search + filter), the same the print and export use.</summary>
        private List<LoanMonthReportRow> Visible()
        {
            if (_report == null) return new List<LoanMonthReportRow>();
            IEnumerable<LoanMonthReportRow> rows = _report.Rows;
            if (!string.IsNullOrWhiteSpace(_search))
                rows = rows.Where(r => (r.EmployeeName ?? string.Empty).IndexOf(_search.Trim(), StringComparison.CurrentCultureIgnoreCase) >= 0);
            if (_filter != null && _filter.Key == "open") rows = rows.Where(r => r.IsOpen);
            if (_filter != null && _filter.Key == "closed") rows = rows.Where(r => !r.IsOpen);
            return rows.ToList();
        }

        private void Fill()
        {
            Lines.Clear();
            List<LoanMonthReportRow> rows = Visible();
            foreach (LoanMonthReportRow r in rows)
            {
                Lines.Add(new LoanReportLine
                {
                    EmployeeName = r.EmployeeName,
                    Granted = r.Granted.ToString("N2", Fr),
                    Repaid = r.Repaid.ToString("N2", Fr),
                    Owed = r.Owed.ToString("N2", Fr),
                    Next = r.NextYear.HasValue ? r.NextMonth.Value.ToString("00") + "/" + r.NextYear.Value + "  ·  " + r.NextAmount.ToString("N2", Fr) : "—"
                });
            }

            if (rows.Count > 0)
            {
                Lines.Add(new LoanReportLine
                {
                    IsTotal = true,
                    EmployeeName = L("LoanReport_Total"),
                    Granted = rows.Sum(r => r.Granted).ToString("N2", Fr),
                    Repaid = rows.Sum(r => r.Repaid).ToString("N2", Fr),
                    Owed = rows.Sum(r => r.Owed).ToString("N2", Fr),
                    Next = string.Empty
                });
            }

            StatusMessage = rows.Count == 0 ? L("LoanReport_Empty") : string.Empty;
        }

        private string FileBase() =>
            (_services.Localization.IsRightToLeft ? "Tasbiqat_" : "Avances_") + _year + "-" + _month.ToString("00");

        private void Print()
        {
            bool ar = _services.Localization.IsRightToLeft;
            var dialog = new SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "PDF (*.pdf)|*.pdf", FileName = FileBase() + ".pdf" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                new LoanMonthReportDocument(_report, ar, Visible()).GeneratePdf(dialog.FileName);
                if (Dialogs.Confirm(string.Format(Fr, L("LoanReport_Saved"), dialog.FileName) + Environment.NewLine + L("LoanReport_OpenNow")))
                {
                    try { OptiPaie.Desktop.Common.ShellOpen.Start(dialog.FileName); }
                    catch { /* opening is best-effort */ }
                }
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Loan month report print", ex);
                Dialogs.ErrorWithLog(L("LoanReport_Failed"), ex);
            }
        }

        private void Export()
        {
            bool ar = _services.Localization.IsRightToLeft;
            var dialog = new SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Excel (*.xlsx)|*.xlsx", FileName = FileBase() + ".xlsx" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                LoanMonthReportExport.ToXlsx(_report, Visible(), ar, dialog.FileName);
                Dialogs.Info(string.Format(Fr, L("LoanReport_Saved"), dialog.FileName));
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Loan month report export", ex);
                Dialogs.ErrorWithLog(L("LoanReport_Failed"), ex);
            }
        }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];
    }
}
