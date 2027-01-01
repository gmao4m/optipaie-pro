using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using Cert = OptiPaie.Core.Certificates;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// « Attestations CNAS (ATS · DRT) » — select an employee, auto-fill their identity from
    /// their OptiPaie file, enter the work stoppage (+ the 12-month grid for ATS), and generate
    /// the official CNAS document by filling the real .docx template. The printed document keeps
    /// its official format; only this section's UI carries the emerald/gold identity.
    /// </summary>
    public sealed class AttestationsViewModel : ObservableObject, IActivable
    {
        private readonly AppServices _services;

        private Company _company;
        private Employee _selectedEmployee;
        private string _certType = "ATS";      // "ATS" | "DRT"

        private bool _isWorkStoppage;           // false = ordinary attestation (stoppage dates blank)
        private DateTime _stoppageDate = DateTime.Today;
        private int _numberOfDays = 15;
        private bool _hasResumedWork;

        // Printer calibration for the pre-printed form: a global X/Y shift (mm) memorised per printer.
        private string _selectedPrinter;
        private decimal _offsetX, _offsetY;
        private bool _loadingOffsets;

        // ATS 12-month grid controls. Default window = the last 12 months up to the current month,
        // so the reference table lists the employee's most recent payroll history.
        private DateTime _gridStartDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-11);
        private int _monthCount = 12;

        // Auto-filled, editable identity (so a missing stored field can be completed inline).
        private string _managerName, _employerNumber, _companyName, _companyAddress, _location;
        private string _empLastName, _empFirstName, _nss, _birthPlace, _position, _empAddress;
        private DateTime? _birthDate, _hireDate;

        private string _status = string.Empty;
        private bool _isError;

        public AttestationsViewModel(AppServices services)
        {
            _services = services;
            GenerateCommand = new RelayCommand(Generate, () => _selectedEmployee != null);
            // 1.72.0 audit: it used to do nothing, silently, with no employee chosen; now it waits (greyed) for one.
            BuildGridCommand = new RelayCommand(BuildGrid, () => _company != null && _selectedEmployee != null);
            PrintCalibrationCommand = new RelayCommand(PrintCalibration);
        }

        // ── selection ────────────────────────────────────────────────────────
        public ObservableCollection<Employee> Employees { get; } = new ObservableCollection<Employee>();
        public ObservableCollection<ContributionRow> Contributions { get; } = new ObservableCollection<ContributionRow>();
        public ObservableCollection<string> Printers { get; } = new ObservableCollection<string>();

        public string CompanyDisplay => _company?.NameFr ?? "—";

        public Employee SelectedEmployee
        {
            get => _selectedEmployee;
            set { if (Set(ref _selectedEmployee, value)) { AutoFill(); BuildGrid(); } CommandManager.InvalidateRequerySuggested(); }
        }

        // ── document type ────────────────────────────────────────────────────
        public string CertType
        {
            get => _certType;
            set { if (Set(ref _certType, value)) { Raise(nameof(IsAts)); Raise(nameof(IsDrt)); } }
        }

        public bool IsAts { get => _certType == "ATS"; set { if (value) CertType = "ATS"; } }
        public bool IsDrt { get => _certType == "DRT"; set { if (value) CertType = "DRT"; } }

        // ── work stoppage ────────────────────────────────────────────────────
        /// <summary>OFF by default: an ordinary attestation leaves the « en cas d'arrêt de travail »
        /// dates blank. ON only when the attestation documents an actual work stoppage.</summary>
        public bool IsWorkStoppage { get => _isWorkStoppage; set => Set(ref _isWorkStoppage, value); }
        public DateTime StoppageDate { get => _stoppageDate; set { if (Set(ref _stoppageDate, value)) RaisePreviews(); } }

        // Clamped 0..365 exactly like the source tool's NumericUpDown (a negative count would
        // otherwise print a reprise date earlier than the stoppage on the official certificate).
        public int NumberOfDays { get => _numberOfDays; set { if (Set(ref _numberOfDays, Math.Max(0, Math.Min(365, value)))) RaisePreviews(); } }
        public bool HasResumedWork { get => _hasResumedWork; set { if (Set(ref _hasResumedWork, value)) RaisePreviews(); } }

        // Live feedback of the two computed official dates (Friday+Saturday weekend).
        public string LastWorkedDatePreview =>
            Cert.BusinessDayCalculator.PreviousBusinessDay(_stoppageDate, new Cert.WeekendConfig()).ToString("dd/MM/yyyy");

        public string ResumeDatePreview => !_hasResumedWork ? "—" :
            Cert.BusinessDayCalculator.NextBusinessDayOnOrAfter(_stoppageDate.AddDays(_numberOfDays), new Cert.WeekendConfig())
                .ToString("dd/MM/yyyy");

        // ── ATS grid ─────────────────────────────────────────────────────────
        public DateTime GridStartDate { get => _gridStartDate; set => Set(ref _gridStartDate, value); }
        public int MonthCount { get => _monthCount; set => Set(ref _monthCount, value); }

        // ── identity (auto-filled, editable) ─────────────────────────────────
        public string ManagerName { get => _managerName; set => Set(ref _managerName, value); }
        public string EmployerNumber { get => _employerNumber; set => Set(ref _employerNumber, value); }
        public string CompanyName { get => _companyName; set => Set(ref _companyName, value); }
        public string CompanyAddress { get => _companyAddress; set => Set(ref _companyAddress, value); }
        public string Location { get => _location; set => Set(ref _location, value); }
        public string EmpLastName { get => _empLastName; set => Set(ref _empLastName, value); }
        public string EmpFirstName { get => _empFirstName; set => Set(ref _empFirstName, value); }
        public string Nss { get => _nss; set => Set(ref _nss, value); }
        public DateTime? BirthDate { get => _birthDate; set => Set(ref _birthDate, value); }
        public string BirthPlace { get => _birthPlace; set => Set(ref _birthPlace, value); }
        public string Position { get => _position; set => Set(ref _position, value); }
        public string EmpAddress { get => _empAddress; set => Set(ref _empAddress, value); }
        public DateTime? HireDate { get => _hireDate; set => Set(ref _hireDate, value); }

        public string Status { get => _status; private set => Set(ref _status, value); }
        public bool IsError { get => _isError; private set => Set(ref _isError, value); }

        public ICommand GenerateCommand { get; }
        public ICommand BuildGridCommand { get; }
        public ICommand PrintCalibrationCommand { get; }

        // ── printer calibration (pre-printed form alignment) ─────────────────
        public string SelectedPrinter
        {
            get => _selectedPrinter;
            set { if (Set(ref _selectedPrinter, value)) LoadOffsets(); }
        }

        /// <summary>Global horizontal shift in mm applied to every printed value (per printer).</summary>
        public decimal OffsetX { get => _offsetX; set { if (Set(ref _offsetX, value)) SaveOffsets(); } }
        /// <summary>Global vertical shift in mm applied to every printed value (per printer).</summary>
        public decimal OffsetY { get => _offsetY; set { if (Set(ref _offsetY, value)) SaveOffsets(); } }

        // ── lifecycle ────────────────────────────────────────────────────────
        public void OnActivated()
        {
            _company = _services.CompanyContext.Active;
            Raise(nameof(CompanyDisplay));

            Employees.Clear();
            if (_company != null)
                foreach (Employee e in _services.Employees.GetByCompany(_company.Id, false))
                    Employees.Add(e);

            SelectedEmployee = Employees.Count > 0 ? Employees[0] : null; // setter fills the grid from payroll

            LoadPrinters();
        }

        // ── printer calibration ──────────────────────────────────────────────
        private void LoadPrinters()
        {
            if (Printers.Count > 0) return;
            string current = null;
            try
            {
                foreach (string p in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                    Printers.Add(p);
                current = new System.Drawing.Printing.PrinterSettings().PrinterName;
            }
            catch { /* headless / no print subsystem — offsets still work via the default bucket */ }

            if (Printers.Count == 0) Printers.Add(L("AtsUi_DefaultPrinter"));
            SelectedPrinter = !string.IsNullOrEmpty(current) && Printers.Contains(current) ? current : Printers[0];
        }

        private static string OffsetKey(string printer, char axis) =>
            "ats.offset." + (string.IsNullOrEmpty(printer) ? "default" : printer.Replace('.', '_')) + "." + axis;

        private void LoadOffsets()
        {
            _loadingOffsets = true;
            try
            {
                _offsetX = ParseMm(_services.Settings.Get(OffsetKey(_selectedPrinter, 'x'), "0"));
                _offsetY = ParseMm(_services.Settings.Get(OffsetKey(_selectedPrinter, 'y'), "0"));
                Raise(nameof(OffsetX));
                Raise(nameof(OffsetY));
            }
            finally { _loadingOffsets = false; }
        }

        private void SaveOffsets()
        {
            if (_loadingOffsets || string.IsNullOrEmpty(_selectedPrinter)) return;
            _services.Settings.Set(OffsetKey(_selectedPrinter, 'x'), _offsetX.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _services.Settings.Set(OffsetKey(_selectedPrinter, 'y'), _offsetY.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        private static decimal ParseMm(string s) =>
            OptiPaie.Common.Text.FlexibleNumber.TryParse(s, out decimal v) ? v : 0m;

        private void PrintCalibration()
        {
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "OptiPaie_mire_calage.pdf");
                _services.AtsDrtDocuments.GenerateCalibrationSheet((double)_offsetX, (double)_offsetY, path);
                SetStatus(L("AtsUi_CalibrationDone") + path, false);
                TryOpen(path);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Calibration sheet failed.", ex);
                SetStatus(L("AtsUi_CalibrationFailed"), true);
            }
        }

        private void AutoFill()
        {
            if (_company != null)
            {
                Company mc = _company;
                ManagerName = mc.ManagerName;
                EmployerNumber = Cert.FormattingHelpers.NormalizeDigits(mc.CnasEmployerNumber);
                CompanyName = mc.NameFr;
                CompanyAddress = mc.AddressFr;
                Location = mc.City;
            }

            Employee e = _selectedEmployee;
            if (e == null) return;

            EmpLastName = e.LastNameFr;
            EmpFirstName = e.FirstNameFr;
            Nss = Cert.FormattingHelpers.NormalizeDigits(e.Nss);
            BirthDate = e.BirthDate;
            BirthPlace = e.BirthPlace;
            Position = e.Poste;
            EmpAddress = e.Address;
            HireDate = e.HireDate;
        }

        private void BuildGrid()
        {
            Contributions.Clear();
            if (_company == null || _selectedEmployee == null) return;

            int count = Math.Min(12, Math.Max(1, _monthCount));
            // The ATS/DRT LEAVES the company (CNAS): what the program PRINTS on it is French whatever the
            // program's language (owner's rule, guide-book batch). The table on the SCREEN keeps the
            // program's language (Algerian month names in Arabic). The form's own language choice on this
            // screen is the user's and is not touched.
            bool arabicMonths = false;
            bool arabicScreen = _services.Localization.CurrentLanguage == "ar";

            // Fill the reference table from the employee's ACTUAL payroll history — the SAME persisted
            // contributable base (Payslip.BaseCotisable) the CNAS declarations use. Only months with a
            // payslip are returned as active rows; the renderer strikes unused rows with "/". The grid
            // stays editable so the employer can add a « motif absences » or adjust before printing.
            List<Cert.MonthlyContribution> grid = _services.AtsDrtDocuments
                .BuildContributionsFromPayroll(_company.Id, _selectedEmployee.Id, _gridStartDate, count, arabicMonths);

            for (int i = 0; i < grid.Count; i++)
            {
                Cert.MonthlyContribution row = grid[i];
                if (!row.IsActive) continue;
                DateTime month = _gridStartDate.AddMonths(i);
                string shown = arabicScreen ? OptiPaie.Desktop.Localization.UiMonths.ArabicName(month.Month) + " " + month.Year : row.MonthLabel;
                Contributions.Add(new ContributionRow(row, shown));
            }
            // 1.73.0: an empty table is never left without a word
            GridEmptyNote = Contributions.Count == 0
                ? string.Format(_services.Localization.GetString("AtsUi_GridEmpty"), _gridStartDate.ToString("MM/yyyy"), count)
                : null;
        }

        private string _gridEmptyNote;
        /// <summary>1.73.0: why the table stayed empty (no payslip issued in those months), and what to change.</summary>
        public string GridEmptyNote { get => _gridEmptyNote; private set => Set(ref _gridEmptyNote, value); }

        private void RaisePreviews()
        {
            Raise(nameof(LastWorkedDatePreview));
            Raise(nameof(ResumeDatePreview));
        }

        private void Generate()
        {
            if (_selectedEmployee == null) { SetStatus(L("AtsUi_PickEmployee"), true); return; }

            // These print on an official CNAS document — validate strictly, like the source tool.
            if (!Cert.FormattingHelpers.IsValidNss(_nss))
            { SetStatus(L("AtsUi_BadNss"), true); return; }

            if (_certType == "ATS" && !Cert.FormattingHelpers.IsValidEmployerNumber(_employerNumber))
            { SetStatus(L("AtsUi_BadEmployerNo"), true); return; }

            var certCompany = new Cert.Company
            {
                ManagerName = _managerName,
                EmployerNumber = Cert.FormattingHelpers.NormalizeDigits(_employerNumber),
                CompanyName = _companyName,
                Address = _companyAddress,
                Location = _location
            };

            var certEmployee = new Cert.Employee
            {
                LastName = _empLastName,
                FirstName = _empFirstName,
                SocialSecurityNumber = Cert.FormattingHelpers.NormalizeDigits(_nss),
                BirthDate = _birthDate,
                BirthPlace = _birthPlace,
                Position = _position,
                Address = _empAddress,
                HireDate = _hireDate
            };

            var stoppage = new Cert.WorkStoppage { StoppageDate = _stoppageDate, NumberOfDays = _numberOfDays };
            var weekend = new Cert.WeekendConfig();

            string suggested = (_certType + "_" + (_empLastName ?? "") + "_" + _empFirstName + "_" +
                _stoppageDate.ToString("ddMMyy")).Replace(" ", "_") + ".pdf";
            foreach (char c in Path.GetInvalidFileNameChars()) suggested = suggested.Replace(c, '_');

            var dialog = new SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Document PDF (*.pdf)|*.pdf", FileName = suggested };
            if (dialog.ShowDialog() != true) return;

            try
            {
                // The PDF carries ONLY the values, placed at absolute mm — it prints ON TOP of the
                // blank pre-printed CNAS form. The per-printer offset shifts every value together.
                double ox = (double)_offsetX, oy = (double)_offsetY;
                string pdfPath;
                if (_certType == "ATS")
                {
                    var contribs = new List<Cert.MonthlyContribution>();
                    foreach (ContributionRow r in Contributions) contribs.Add(r.ToModel());
                    pdfPath = _services.AtsDrtDocuments.GenerateAts(
                        certCompany, certEmployee, stoppage, _hasResumedWork, contribs, weekend, ox, oy, dialog.FileName, _isWorkStoppage);
                }
                else
                {
                    pdfPath = _services.AtsDrtDocuments.GenerateDrt(
                        certCompany, certEmployee, stoppage, _hasResumedWork, weekend, ox, oy, dialog.FileName);
                }

                SetStatus(L("AtsUi_Done") + pdfPath, false);
                TryOpen(pdfPath);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("ATS/DRT generation failed.", ex);
                SetStatus(L("AtsUi_Failed"), true);
            }
        }

        private static void TryOpen(string path)
        {
            try { OptiPaie.Desktop.Common.ShellOpen.Start(path); }
            catch { /* opening is best-effort; the file is saved regardless */ }
        }

        private void SetStatus(string message, bool isError) { IsError = isError; Status = message; }

        private string L(string key) => _services.Localization.GetString(key);

        /// <summary>Editable row of the ATS 12-month contribution grid (MSS = 9% live).</summary>
        public sealed class ContributionRow : ObservableObject
        {
            // Numeric cells are raw strings bound directly to the grid (like the payroll worksheet):
            // a string never rejects a keystroke, so comma OR dot is always accepted whatever the
            // Windows locale, and the number is parsed on the fly by FlexibleNumber.
            private string _daysWorked, _contributionBase, _absenceReason;

            public ContributionRow(Cert.MonthlyContribution model, string shownLabel = null)
            {
                PrintLabel = model.MonthLabel;
                MonthLabel = string.IsNullOrEmpty(shownLabel) ? model.MonthLabel : shownLabel;
                IsActive = model.IsActive;
                _daysWorked = Fmt(model.DaysWorked);
                _absenceReason = model.AbsenceReason;
                _contributionBase = Fmt(model.ContributionBase);
            }

            /// <summary>The month as the screen shows it (the program's language).</summary>
            public string MonthLabel { get; }
            /// <summary>The month as the CNAS form prints it: always French.</summary>
            public string PrintLabel { get; }
            public bool IsActive { get; }

            /// <summary>"Nombre de jours travaillés" — a day count (comma or dot accepted).</summary>
            public string DaysWorked { get => _daysWorked; set => Set(ref _daysWorked, value); }
            /// <summary>"Motif absences" — a free-text reason, blank if none.</summary>
            public string AbsenceReason { get => _absenceReason; set => Set(ref _absenceReason, value); }
            /// <summary>"Salaire soumis à cotisations" (comma or dot accepted).</summary>
            public string ContributionBase { get => _contributionBase; set { if (Set(ref _contributionBase, value)) Raise(nameof(EmployeeShare)); } }

            /// <summary>Live employee CNAS share = 9% of the base (same rule as the certificate).</summary>
            public decimal? EmployeeShare => ParseNum(_contributionBase) is decimal b
                ? Math.Round(b * 0.09m, 2) : (decimal?)null;

            public Cert.MonthlyContribution ToModel() => new Cert.MonthlyContribution
            {
                MonthLabel = PrintLabel,
                IsActive = IsActive,
                DaysWorked = ParseNum(_daysWorked),
                AbsenceReason = _absenceReason,
                ContributionBase = ParseNum(_contributionBase)
            };

            private static decimal? ParseNum(string s) =>
                OptiPaie.Common.Text.FlexibleNumber.TryParse(s, out decimal v) ? v : (decimal?)null;

            private static string Fmt(decimal? v) =>
                v.HasValue ? v.Value.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) : string.Empty;
        }
    }
}
