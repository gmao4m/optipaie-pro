using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// Employees module: a clean searchable list on the left and a profile on the right
    /// (no data grid). Add/edit happens in a focused dialog; delete is confirmed.
    /// </summary>
    public sealed class EmployeesViewModel : ObservableObject, IActivable
    {
        private readonly AppServices _services;
        private readonly System.Action<string> _navigate;
        private readonly List<Employee> _all = new List<Employee>();

        private Company _selectedCompany;
        private Employee _selectedEmployee;
        private string _search = string.Empty;

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public EmployeesViewModel(AppServices services, System.Action<string> navigate = null)
        {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this, () => string.IsNullOrWhiteSpace(Search) ? 0 : 1, () => Search = string.Empty, nameof(Search));

            _services = services;
            _navigate = navigate;
            Companies = new ObservableCollection<Company>();
            Employees = new ObservableCollection<Employee>();

            NewCommand = new RelayCommand(New);
            EditCommand = new RelayCommand(Edit);
            DeleteCommand = new RelayCommand(Delete);
            EndContractCommand = new RelayCommand(EndContract, () => _selectedEmployee != null);
            ChooseCommand = new RelayCommand(() => IsChoosing = !IsChoosing);
            ChosenChangedCommand = new RelayCommand(RaiseChosen);
            DeleteChosenCommand = new RelayCommand(DeleteChosen, () => ChosenCount > 0);
            BinCommand = new RelayCommand(OpenBin);
            OpenProfileCommand = new RelayCommand(OpenProfile, () => _selectedEmployee != null);
            ImportCommand = new RelayCommand(Import);
            ExportCommand = new RelayCommand(Export);
            DownloadTemplateCommand = new RelayCommand(DownloadTemplate);
        }

        public ObservableCollection<Company> Companies { get; }
        public ObservableCollection<Employee> Employees { get; }

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) LoadEmployees(); }
        }

        public Employee SelectedEmployee
        {
            get => _selectedEmployee;
            set { if (Set(ref _selectedEmployee, value)) Raise(nameof(HasSelection)); }
        }

        public bool HasSelection => _selectedEmployee != null;

        public string Search
        {
            get => _search;
            set { if (Set(ref _search, value)) ApplyFilter(); }
        }

        public ICommand NewCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand DeleteCommand { get; }
        /// <summary>1.67.0: a real employee who left. Never reached from « Supprimer ».</summary>
        public ICommand EndContractCommand { get; }
        public ICommand ChooseCommand { get; }
        public ICommand ChosenChangedCommand { get; }
        public ICommand DeleteChosenCommand { get; }
        public ICommand BinCommand { get; }
        public ICommand OpenProfileCommand { get; }
        public ICommand ImportCommand { get; }
        public ICommand ExportCommand { get; }
        public ICommand DownloadTemplateCommand { get; }

        /// <summary>The signed-in role may create/edit/delete employees (hides New/Import/Edit/Delete).</summary>
        public bool CanEditEmployees => Composition.ScreenAccess.CanEdit(_services, "employees");

        private void OpenProfile()
        {
            if (_selectedEmployee == null) return;
            var profile = new EmployeeProfileViewModel(_services, _selectedEmployee.Id, _navigate);
            Dialogs.ShowEmployeeProfile(profile);
            if (profile.ListChanged) { LoadEmployees(); StatusMessage = profile.DeletedMessage; }
        }

        // ---- 1.67.0: several at once, and the 30-day bin

        private bool _isChoosing;
        public bool IsChoosing
        {
            get => _isChoosing;
            set
            {
                if (!Set(ref _isChoosing, value)) return;
                foreach (Employee e in _all) e.IsChosen = false;
                StatusMessage = null;
                ApplyFilter();
                RaiseChosen();
                Raise(nameof(ChooseText));
            }
        }

        public string ChooseText => L(_isChoosing ? "Emp_ChooseStop" : "Emp_Choose");
        public int ChosenCount => _all.Count(e => e.IsChosen);
        public string ChosenText => ChosenCount == 0 ? L("Emp_ChooseHint") : EmployeeActions.Plural(L("Emp_Chosen"), ChosenCount);

        private void RaiseChosen()
        {
            Raise(nameof(ChosenCount));
            Raise(nameof(ChosenText));
            CommandManager.InvalidateRequerySuggested();
        }

        private string _binText;
        public string BinText { get => _binText; private set => Set(ref _binText, value); }

        private string _statusMessage;
        public string StatusMessage { get => _statusMessage; private set { if (Set(ref _statusMessage, value)) Raise(nameof(HasStatusMessage)); } }
        public bool HasStatusMessage => !string.IsNullOrEmpty(_statusMessage);

        private void RefreshBin()
        {
            int n = 0;
            if (SelectedCompany != null && CanEditEmployees && !OptiPaie.Core.Online.SectionGuard.OnlineCopy) n = _services.Employees.GetBin(SelectedCompany.Id).Count;
            BinText = n == 0 ? L("Bin_Title") : string.Format(L("Bin_Button"), n);
        }

        private void OpenBin()
        {
            if (SelectedCompany == null) { Dialogs.Error(L("Cnas_NoCompany")); return; }
            StatusMessage = null;
            Dialogs.ShowEmployeeBin(new EmployeeBinViewModel(_services, SelectedCompany.Id));
            LoadEmployees();
        }

        private void EndContract()
        {
            if (SelectedEmployee == null) return;
            StatusMessage = null;
            long id = SelectedEmployee.Id;
            if (!EmployeeActions.EndContract(_services, id)) return;
            LoadEmployees();
            Employee left = _services.Employees.Get(id);
            if (left?.ExitDate != null)
                StatusMessage = string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["Emp_EndDone"], (left.LastNameFr + " " + left.FirstNameFr).Trim(),
                    left.ExitDate.Value.ToString("dd/MM/yyyy", System.Globalization.CultureInfo.InvariantCulture));
        }

        private void DeleteChosen() => DeleteAll(_all.Where(e => e.IsChosen).Select(e => e.Id).ToList());

        private void DeleteAll(List<long> ids)
        {
            string done = EmployeeActions.Delete(_services, ids);
            if (done == null) return;
            IsChoosing = false;
            LoadEmployees();
            StatusMessage = done;
        }

        private string L(string key) => _services.Localization.GetString(key);

        private static OptiPaie.Core.Dtos.ImportFileFormat FormatOf(string path) =>
            path.EndsWith(".csv", System.StringComparison.OrdinalIgnoreCase)
                ? OptiPaie.Core.Dtos.ImportFileFormat.Csv : OptiPaie.Core.Dtos.ImportFileFormat.Xlsx;

        private void DownloadTemplate()
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv",
                FileName = "modele_employes.xlsx"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                _services.EmployeeImportExport.WriteTemplate(dlg.FileName, FormatOf(dlg.FileName));
                Dialogs.Info(L("Employees_TemplateSaved") + "\n" + dlg.FileName);
            }
            catch (System.Exception ex) { Dialogs.ErrorWithLog(L("Employees_IoError"), ex); }
        }

        private void Export()
        {
            if (SelectedCompany == null) { Dialogs.Error(L("Cnas_NoCompany")); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv",
                FileName = "employes_" + System.DateTime.Now.ToString("yyyyMMdd") + ".xlsx"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                _services.EmployeeImportExport.Export(SelectedCompany.Id, dlg.FileName, FormatOf(dlg.FileName));
                Dialogs.Info(L("Employees_ExportDone") + "\n" + dlg.FileName);
            }
            catch (System.Exception ex) { Dialogs.ErrorWithLog(L("Employees_IoError"), ex); }
        }

        private void Import()
        {
            if (SelectedCompany == null) { Dialogs.Error(L("Cnas_NoCompany")); return; }

            // Step 1 — choose file.
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Excel/CSV (*.xlsx;*.csv)|*.xlsx;*.csv|Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv"
            };
            if (dlg.ShowDialog() != true) return;

            OptiPaie.Core.Dtos.ImportTable table;
            try { table = _services.EmployeeImportExport.Read(dlg.FileName); }
            catch (System.Exception ex)
            {
                // 1.68.0: a damaged or non-Excel file is one plain sentence (the details go to the log, not on screen).
                try { _services.Logger?.Error("Import employés : fichier illisible", ex); } catch { }
                Dialogs.Error(L("Import_FileUnreadable"));
                return;
            }
            // 1.68.0: a file with no title row keeps its first employee (its columns are named « Colonne A, B… »).
            table = OptiPaie.Services.ImportExport.EmployeeImportExportService.ForEmployees(table, L("Import_NoTitleRow"));

            // Step 2 — map columns + review preview, Step 3 — confirm: all handled in one window.
            // A file whose headers differ from the template is NOT refused; the window's mapping step
            // lets the user match their columns to ours (auto-matched where possible, remembered per company).
            if (Dialogs.ShowEmployeeImport(new EmployeeImportViewModel(_services, SelectedCompany.Id, dlg.FileName, table)))
            {
                LoadEmployees();
            }
        }

        public void OnActivated()
        {
            // The active company comes from the single global selector in the header.
            _selectedCompany = _services.CompanyContext.Active;
            Raise(nameof(SelectedCompany));
            StatusMessage = null;
            IsChoosing = false;
            LoadEmployees();
        }

        private void LoadEmployees()
        {
            _all.Clear();
            if (SelectedCompany != null)
            {
                _all.AddRange(_services.Employees.GetByCompany(SelectedCompany.Id, true));
                // 1.63.0: the « Sans contrat » pill on the row (this month's kind).
                DateTime today = DateTime.Today;
                IReadOnlyDictionary<long, bool> without = _services.Employees.WithoutContractIn(SelectedCompany.Id, today.Year, today.Month);
                foreach (Employee e in _all)
                    e.WithoutContractNow = without.TryGetValue(e.Id, out bool w) && w;
            }

            ApplyFilter();
            RaiseChosen();
            RefreshBin();
        }

        private void ApplyFilter()
        {
            long? keepId = _selectedEmployee?.Id;

            IEnumerable<Employee> filtered = _all;
            if (!string.IsNullOrWhiteSpace(_search))
            {
                string q = _search.Trim().ToLowerInvariant();
                filtered = _all.Where(e =>
                    ((e.LastNameFr ?? string.Empty) + " " + (e.FirstNameFr ?? string.Empty)).ToLowerInvariant().Contains(q)
                    || ((e.LastNameAr ?? string.Empty) + " " + (e.FirstNameAr ?? string.Empty)).ToLowerInvariant().Contains(q)
                    || (e.Poste ?? string.Empty).ToLowerInvariant().Contains(q));
            }

            Employees.Clear();
            foreach (Employee e in filtered)
            {
                Employees.Add(e);
            }

            SelectedEmployee = Employees.FirstOrDefault(e => e.Id == keepId) ?? Employees.FirstOrDefault();
        }

        private void New()
        {
            if (SelectedCompany == null)
            {
                Dialogs.Error("Créez d'abord une entreprise, puis ajoutez des employés.");
                return;
            }

            var employee = new Employee
            {
                CompanyId = SelectedCompany.Id,
                IsActive = true,
                Gender = Core.Enums.Gender.Male,
                ContractType = Core.Enums.ContractType.Cdi,
                MaritalStatus = Core.Enums.MaritalStatus.Single,
                PaymentMode = Core.Enums.PaymentMode.BankTransfer,
                HireDate = System.DateTime.Today
            };

            if (Dialogs.ShowEmployeeEditor(new EmployeeEditViewModel(_services, employee, true)))
            {
                LoadEmployees();
            }
        }

        private void Edit()
        {
            if (SelectedEmployee == null)
            {
                return;
            }

            Employee full = _services.Employees.Get(SelectedEmployee.Id);
            if (full == null)
            {
                return;
            }

            if (Dialogs.ShowEmployeeEditor(new EmployeeEditViewModel(_services, full, false)))
            {
                LoadEmployees();
            }
        }

        private void Delete()
        {
            if (SelectedEmployee == null)
            {
                return;
            }

            DeleteAll(new List<long> { SelectedEmployee.Id });
        }
    }
}
