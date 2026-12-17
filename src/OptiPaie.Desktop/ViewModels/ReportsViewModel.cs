using System;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// The Reports Center: pick a report and a period, preview it, and export to PDF or
    /// Excel-friendly CSV. Every report shares one uniform table shape, so the preview,
    /// the PDF and the CSV all work the same way. Read-only.
    /// </summary>
    public sealed class ReportsViewModel : ObservableObject, IActivable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;

        private Company _selectedCompany;
        private ReportDescriptor _selectedReport;
        private int _selectedYear = DateTime.Today.Year;
        private int _selectedMonth = DateTime.Today.Month;
        private DataView _preview;
        private string _title = string.Empty;
        private string _subtitle = string.Empty;
        private string _statusMessage = string.Empty;
        private ReportTable _current;

        public ReportsViewModel(AppServices services)
        {
            _services = services;

            foreach (ReportDescriptor r in _services.Reports.GetReports()) Reports.Add(r);
            for (int y = DateTime.Today.Year - 5; y <= DateTime.Today.Year + 1; y++) Years.Add(y);
            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            _selectedReport = Reports.FirstOrDefault();

            GenerateCommand = new RelayCommand(Generate);
            ExportPdfCommand = new RelayCommand(ExportPdf, () => _current != null && _current.Rows.Count > 0);
            ExportCsvCommand = new RelayCommand(ExportCsv, () => _current != null && _current.Rows.Count > 0);
        }

        public ObservableCollection<Company> Companies { get; } = new ObservableCollection<Company>();
        public ObservableCollection<ReportDescriptor> Reports { get; } = new ObservableCollection<ReportDescriptor>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) Generate(); }
        }

        public ReportDescriptor SelectedReport
        {
            get => _selectedReport;
            set { if (Set(ref _selectedReport, value)) { Raise(nameof(MonthEnabled)); Generate(); } }
        }

        public int SelectedYear { get => _selectedYear; set { if (Set(ref _selectedYear, value)) Generate(); } }
        public int SelectedMonth { get => _selectedMonth; set { if (Set(ref _selectedMonth, value)) Generate(); } }

        /// <summary>Month picker is only relevant for month-scoped reports.</summary>
        public bool MonthEnabled => _selectedReport != null && _selectedReport.NeedsMonth;

        public DataView Preview { get => _preview; private set => Set(ref _preview, value); }
        public string Title { get => _title; private set => Set(ref _title, value); }
        public string Subtitle { get => _subtitle; private set => Set(ref _subtitle, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public ICommand GenerateCommand { get; }
        public ICommand ExportPdfCommand { get; }
        public ICommand ExportCsvCommand { get; }

        public void OnActivated()
        {
            // The active company comes from the single global selector in the header.
            _selectedCompany = _services.CompanyContext.Active;
            Raise(nameof(SelectedCompany));
            RefreshCatalog();
            Generate();
        }

        /// <summary>
        /// Rebuilds the report library for the active company, so company-specific sections
        /// (like the CACOBATPH declarations) appear only where they apply. The current
        /// selection is preserved when the same report is still available.
        /// </summary>
        private void RefreshCatalog()
        {
            string previousKey = _selectedReport != null ? _selectedReport.Key : null;

            Reports.Clear();
            var catalog = _selectedCompany != null
                ? _services.Reports.GetReports(_selectedCompany.Id)
                : _services.Reports.GetReports();
            // 1.64.0: report names in Arabic on an Arabic screen (the key and the month rule are the same).
            bool ar = _services.Localization.IsRightToLeft;
            foreach (ReportDescriptor r in catalog)
                Reports.Add(ar ? new ReportDescriptor(r.Key, OptiPaie.Desktop.Localization.ReportArabic.Name(r.Title), r.Category, r.NeedsMonth) : r);

            _selectedReport = Reports.FirstOrDefault(r => r.Key == previousKey) ?? Reports.FirstOrDefault();
            Raise(nameof(SelectedReport));
            Raise(nameof(MonthEnabled));
        }

        private void Generate()
        {
            if (_selectedCompany == null || _selectedReport == null)
            {
                Preview = null;
                _current = null;
                return;
            }

            ReportTable table = _services.Reports.Build(_selectedReport.Key, _selectedCompany.Id, _selectedYear, _selectedMonth);
            _current = table;
            // 1.64.0: on an Arabic screen the report's words are shown in Arabic (figures untouched).
            ReportTable shown = _services.Localization.IsRightToLeft ? OptiPaie.Desktop.Localization.ReportArabic.Table(table) : table;
            Title = shown.Title;
            Subtitle = shown.Subtitle;
            Preview = ToDataView(shown);
            StatusMessage = string.Format(_services.Localization.GetString("Reports_RowCount"), table.Rows.Count);
        }

        private static DataView ToDataView(ReportTable table)
        {
            var dt = new DataTable();
            var used = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (string col in table.Columns)
            {
                string name = col;
                int i = 2;
                while (!used.Add(name)) name = col + " " + i++;
                dt.Columns.Add(name, typeof(string));
            }

            foreach (var row in table.Rows)
            {
                dt.Rows.Add(row.ToArray());
            }

            return dt.DefaultView;
        }

        private void ExportPdf()
        {
            // 1.53.0: the personnel register prints through the Arabic-capable engine, in the program's
            // language (French or Arabic), not through the generic French report sheet.
            if (_selectedReport != null && _selectedReport.Key == OptiPaie.Services.ReportService.PersonnelRegister && _selectedCompany != null)
            {
                OptiPaie.Desktop.Documents.HrPrinters.PrintPersonnelRegister(_services, _selectedCompany.Id);
                return;
            }

            string path = AskPath("Document PDF (*.pdf)|*.pdf", ".pdf");
            if (path == null) return;

            try
            {
                // 1.65.0: an internal report follows the program language (the CACOBATPH declarations stay French).
                bool arabic = PrintsInArabic(_selectedReport?.Key, _services.Localization.IsRightToLeft);
                var document = new ReportDocument(ForExport(_current, arabic, _selectedCompany), arabic);
                Document.Create(document.Compose).GeneratePdf(path);
                Open(path);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Export PDF rapport", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }

        private void ExportCsv()
        {
            string path = AskPath("Fichier CSV (*.csv)|*.csv", ".csv");
            if (path == null) return;

            try
            {
                bool arabic = PrintsInArabic(_selectedReport?.Key, _services.Localization.IsRightToLeft);
                File.WriteAllText(path, Csv(ForExport(_current, arabic, _selectedCompany)), new UTF8Encoding(true)); // BOM for Excel accents (and Arabic)
                Open(path);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Export CSV rapport", ex);
                Dialogs.ErrorWithLog("Impossible de générer le fichier. تعذّر إنشاء الملف.", ex);
            }
        }

        private string AskPath(string filter, string extension)
        {
            var dialog = new SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                Filter = filter,
                FileName = "Rapport_" + (_selectedReport != null ? _selectedReport.Key : "hr") + "_" +
                           _selectedYear.ToString("0000", CultureInfo.InvariantCulture) + extension
            };
            return dialog.ShowDialog() == true ? dialog.FileName : null;
        }

        private void Open(string path)
        {
            try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
            catch (Exception ex)
            {
                _services.Logger.Warn("Ouverture du fichier impossible : " + ex.Message);
                Dialogs.Info("Fichier enregistré :" + Environment.NewLine + path);
            }
        }

        /// <summary>
        /// 1.65.0: a report printed or exported from an Arabic program comes out in Arabic — except the two
        /// CACOBATPH declarations, which leave the company and stay in French.
        /// </summary>
        public static bool PrintsInArabic(string reportKey, bool programInArabic) =>
            programInArabic
            && reportKey != OptiPaie.Services.ReportService.DasCacobatph
            && reportKey != OptiPaie.Services.ReportService.DacCacobatph;

        /// <summary>
        /// The table to print or export: as built (French) or, in Arabic, the same Arabic table the screen shows,
        /// with the company's Arabic name (when filled) in place of its French one in the subtitle.
        /// </summary>
        public static ReportTable ForExport(ReportTable table, bool arabic, Company company)
        {
            if (!arabic || table == null) return table;
            ReportTable ar = OptiPaie.Desktop.Localization.ReportArabic.Table(table);
            if (company != null && !string.IsNullOrWhiteSpace(company.NameAr) && !string.IsNullOrEmpty(company.NameFr)
                && ar.Subtitle != null && ar.Subtitle.StartsWith(company.NameFr, StringComparison.Ordinal))
                ar.Subtitle = company.NameAr.Trim() + ar.Subtitle.Substring(company.NameFr.Length);
            return ar;
        }

        /// <summary>The CSV text of a table: one header line, one line per row, « ; » between cells.</summary>
        public static string Csv(ReportTable table)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(";", table.Columns.Select(Escape)));
            foreach (var row in table.Rows)
            {
                sb.AppendLine(string.Join(";", row.Select(Escape)));
            }
            return sb.ToString();
        }

        private static string Escape(string v)
        {
            if (string.IsNullOrEmpty(v)) return string.Empty;
            string s = v;
            // Neutralise CSV/DDE formula injection: a leading '=', '+', '@', or a '-' not followed by a
            // digit makes Excel/Calc treat the cell as a formula. Prefix an apostrophe so it stays text
            // (a real negative number like -1500 is left numeric so it can still be summed).
            char c = s[0];
            if (c == '=' || c == '+' || c == '@' || (c == '-' && !(s.Length > 1 && char.IsDigit(s[1]))))
                s = "'" + s;
            // RFC-4180: quote and double embedded quotes when the value holds the ';' delimiter, a quote
            // or a line break — preserving ';' verbatim instead of flattening it to a space.
            if (s.IndexOf(';') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\r') >= 0 || s.IndexOf('\n') >= 0)
                s = "\"" + s.Replace("\"", "\"\"") + "\"";
            return s;
        }
    }
}
