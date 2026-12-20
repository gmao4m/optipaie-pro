using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.ViewModels.Attendance;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// The three attendance reports, reachable in one click from the attendance screen and generated
    /// as print-ready PDFs with the same look as the payroll reports:
    ///   1 the company monthly sheet (employees × days, one letter per day, with a legend);
    ///   2 the per-employee monthly summary (days due / worked / absent / leave / half / late / deduction);
    ///   3 the whole-company period totals.
    /// The figures come from the SAME attendance records and the SAME pre-run review payroll uses.
    /// </summary>
    public sealed class AttendanceReportsViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private int _selectedYear;
        private int _selectedMonth;

        public AttendanceReportsViewModel(AppServices services, int year, int month)
        {
            _services = services;
            _selectedYear = year;
            _selectedMonth = month;

            for (int m = 1; m <= 12; m++) Months.Add(new MonthOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, Fr.DateTimeFormat.GetMonthName(m))));
            for (int y = DateTime.Today.Year - 5; y <= DateTime.Today.Year + 1; y++) Years.Add(y);

            SheetCommand = new RelayCommand(ExportSheet);
            SummaryCommand = new RelayCommand(ExportSummary);
            PeriodCommand = new RelayCommand(ExportPeriod);
        }

        public ObservableCollection<MonthOption> Months { get; } = new ObservableCollection<MonthOption>();
        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();

        public int SelectedYear { get => _selectedYear; set => Set(ref _selectedYear, value); }
        public int SelectedMonth { get => _selectedMonth; set => Set(ref _selectedMonth, value); }

        public ICommand SheetCommand { get; }
        public ICommand SummaryCommand { get; }
        public ICommand PeriodCommand { get; }

        public Action RequestClose { get; set; }

        private string PeriodLabel => OptiPaie.Desktop.Localization.UiMonths.Name(_selectedMonth, Fr.DateTimeFormat.GetMonthName(_selectedMonth)) + " " + _selectedYear + PeriodDates;

        /// <summary>1.67.0: « · 15/11/2026 – 14/12/2026 » after the month, for a company with its own period.</summary>
        private string PeriodDates
        {
            get
            {
                OptiPaie.Core.Payroll.PayWindow w = PayPeriodText.Of(_services, _services.CompanyContext.Active?.Id, _selectedYear, _selectedMonth);
                return w.IsCalendarMonth ? string.Empty : "   ·   " + PayPeriodText.Day(w.From) + " – " + PayPeriodText.Day(w.To);
            }
        }
        private static string L(string k) => OptiPaie.Desktop.Localization.TranslationSource.Instance[k];

        /// <summary>1.65.0: the three prints follow the program language (they stay inside the company).</summary>
        private bool Arabic => _services.Localization.IsRightToLeft;

        // ---- 1 · company sheet ----------------------------------------------

        private void ExportSheet()
        {
            AttendanceSheetModel model = BuildSheetModel();
            if (model == null) return;
            Save(p => Document.Create(new AttendanceSheetDocument(model, Arabic).Compose).GeneratePdf(p),
                "Feuille_presence_" + _selectedYear + "_" + _selectedMonth.ToString("00"));
        }

        /// <summary>Builds the company monthly sheet model (public so a render harness can reuse it).</summary>
        public AttendanceSheetModel BuildSheetModel()
        {
            Company company = _services.CompanyContext.Active;
            if (company == null) return null;

            OptiPaie.Core.Payroll.PayWindow window = PayPeriodText.Of(_services, company.Id, _selectedYear, _selectedMonth);
            int days = window.Days;
            CompanyWorkCalendar cal = _services.WorkCalendar?.GetSettings(company.Id);
            var holidays = _services.Holidays?.GetForYear(company.Id, _selectedYear)
                ?.Select(h => h.HolidayDate.Date).ToHashSet() ?? new HashSet<DateTime>();
            foreach (int year in new[] { window.From.Year, window.To.Year }) // a period over two years has both years' holidays
                if (year != _selectedYear && _services.Holidays != null)
                    holidays.UnionWith(_services.Holidays.GetForYear(company.Id, year).Select(h => h.HolidayDate.Date));

            var records = _services.Attendance.GetCompanyMonth(company.Id, _selectedYear, _selectedMonth)
                .GroupBy(r => r.EmployeeId)
                .ToDictionary(g => g.Key, g => g.ToDictionary(r => r.WorkDate.Date, r => r));

            bool arabic = Arabic;
            var model = new AttendanceSheetModel
            {
                // 1.65.0: in Arabic, the company's Arabic name (when filled), Arabic letters and legend.
                CompanyName = arabic ? ArabicPdf.Pick(company.NameAr, company.NameFr) : company.NameFr,
                PeriodLabel = PeriodLabel,
                Year = _selectedYear,
                Month = _selectedMonth,
                Days = days,
                FirstDay = window.From,
                PeriodDates = PeriodDates,
                Legend = AttendanceSheetDocument.Legend(arabic)
            };
            // The letter of a work day with nothing recorded (present by default): « P » in French, « ح » in Arabic.
            string presentByDefault = arabic ? AttendanceAppearance.Letter(AttendanceStatus.Present, false) : "P";

            foreach (Employee e in _services.Employees.GetByCompany(company.Id)
                         .OrderBy(e => (e.LastNameFr + " " + e.FirstNameFr).Trim(), StringComparer.CurrentCultureIgnoreCase))
            {
                records.TryGetValue(e.Id, out Dictionary<DateTime, AttendanceRecord> byDay);
                var cells = new string[days];
                for (int d = 1; d <= days; d++)
                {
                    DateTime date = window.From.AddDays(d - 1);
                    // A rest day for THIS employee uses his own weekly pattern when set (a guard who works
                    // Friday is not blank on Fridays), otherwise the company calendar; holidays are rest for all.
                    bool rest = holidays.Contains(date.Date) || (cal != null && !e.WorksOn(date.DayOfWeek, cal));
                    if (byDay != null && byDay.TryGetValue(date, out AttendanceRecord rec)
                        // 1.59.0: an « absent » on HIS rest day is no absence (the payroll ignores it too).
                        && !(rest && (rec.Status == AttendanceStatus.Absent || rec.Status == AttendanceStatus.HalfDay)
                             && (rec.Notes == null || !rec.Notes.StartsWith("[Congé]", StringComparison.Ordinal))))
                        cells[d - 1] = AttendanceAppearance.Letter(rec.Status, false);
                    else
                        cells[d - 1] = rest ? string.Empty : presentByDefault; // present by default on a work day
                }
                string name = arabic
                    ? ArabicPdf.FullName(e.LastNameAr, e.FirstNameAr, e.LastNameFr, e.FirstNameFr)
                    : (e.LastNameFr + " " + e.FirstNameFr).Trim();
                model.Rows.Add(new AttendanceSheetRow { Name = name, Day = cells });
            }

            return model;
        }

        // ---- 2 & 3 · summary + period totals --------------------------------

        /// <summary>Builds the per-employee/period summary model (public so a render harness can reuse it).</summary>
        public AttendanceSummaryModel BuildSummaryModel()
        {
            Company company = _services.CompanyContext.Active;
            bool arabic = Arabic;
            var model = new AttendanceSummaryModel
            {
                CompanyName = arabic && company != null ? ArabicPdf.Pick(company.NameAr, company.NameFr) : company?.NameFr,
                PeriodLabel = PeriodLabel,
                PeriodDates = PeriodDates,
                Year = _selectedYear,
                Month = _selectedMonth
            };
            if (company == null) return model;

            // 1.65.0: in Arabic, each employee under his Arabic name when it is filled.
            Dictionary<long, string> arabicNames = arabic
                ? _services.Employees.GetByCompany(company.Id)
                    .GroupBy(e => e.Id).ToDictionary(g => g.Key, g => ArabicPdf.FullName(g.First().LastNameAr, g.First().FirstNameAr, g.First().LastNameFr, g.First().FirstNameFr))
                : null;

            var late = _services.Attendance.GetCompanyMonthlySummary(company.Id, _selectedYear, _selectedMonth)
                .GroupBy(s => s.EmployeeId).ToDictionary(g => g.Key, g => g.First().LateCount);

            foreach (PayrollReviewRow r in _services.Batch.BuildReview(company.Id, _selectedYear, _selectedMonth))
            {
                late.TryGetValue(r.EmployeeId, out int lateCount);
                model.Rows.Add(new AttendanceSummaryRow
                {
                    Name = arabicNames != null && arabicNames.TryGetValue(r.EmployeeId, out string nameAr) ? nameAr : r.Employee,
                    DaysDue = r.DaysDue,
                    Worked = r.Worked,
                    Absent = r.Absent,
                    Leave = r.Leave,
                    Half = r.Half,
                    Late = lateCount,
                    Deduction = r.Deduction
                });
            }

            model.Totals = new AttendanceSummaryRow
            {
                DaysDue = model.Rows.Sum(x => x.DaysDue),
                Worked = model.Rows.Sum(x => x.Worked),
                Absent = model.Rows.Sum(x => x.Absent),
                Leave = model.Rows.Sum(x => x.Leave),
                Half = model.Rows.Sum(x => x.Half),
                Late = model.Rows.Sum(x => x.Late),
                Deduction = model.Rows.Sum(x => x.Deduction)
            };
            return model;
        }

        private void ExportSummary()
        {
            AttendanceSummaryModel m = BuildSummaryModel();
            Save(p => Document.Create(new AttendanceSummaryDocument(m, Arabic).Compose).GeneratePdf(p),
                "Recap_presence_" + _selectedYear + "_" + _selectedMonth.ToString("00"));
        }

        private void ExportPeriod()
        {
            AttendanceSummaryModel m = BuildSummaryModel();
            Save(p => Document.Create(new AttendancePeriodSummaryDocument(m, Arabic).Compose).GeneratePdf(p),
                "Synthese_presence_" + _selectedYear + "_" + _selectedMonth.ToString("00"));
        }

        private void Save(Action<string> generate, string defaultName)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Document PDF (*.pdf)|*.pdf", FileName = defaultName + ".pdf" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                generate(dialog.FileName);
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dialog.FileName) { UseShellExecute = true }); }
                catch { Dialogs.Info(L("Common_FileSaved") + Environment.NewLine + dialog.FileName); }
            }
            catch (Exception ex)
            {
                _services.Logger?.Error("Rapport présence", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }
    }
}
