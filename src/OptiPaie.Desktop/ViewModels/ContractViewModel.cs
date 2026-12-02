using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One contract as shown in the list, with its derived expiry position.</summary>
    public sealed class ContractRowViewModel
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly bool _canSeeSalary;

        public ContractRowViewModel(ContractSummary summary, string employeeName, bool canSeeSalary = true)
        {
            Summary = summary;
            EmployeeName = employeeName;
            _canSeeSalary = canSeeSalary;
        }

        public ContractSummary Summary { get; }
        public long Id => Summary.ContractId;
        public string EmployeeName { get; }
        public string TypeLabel => EnumLabels.ContractLabel(Summary.Type);
        public string StatusLabel => ContractLabels.Status(Summary.Status);
        public string Position => Summary.Position;
        public string SalaryText => OptiPaie.Core.Security.SalaryVisibility.Text(Summary.BaseSalary, _canSeeSalary, Fr);
        public string StartText => Summary.StartDate.ToString("dd/MM/yyyy", Fr);
        public string EndText => Summary.EndDate.HasValue ? Summary.EndDate.Value.ToString("dd/MM/yyyy", Fr) : "—";

        public string ExpiryText
        {
            get
            {
                if (!Summary.DaysUntilExpiry.HasValue) return "—";
                string d = OptiPaie.Desktop.Localization.TranslationSource.Instance["Common_DaysAbbrev"];
                if (Summary.IsOverdue) return OptiPaie.Desktop.Localization.TranslationSource.Instance["Contract_ExpiryOverdue"] + " " + (-Summary.DaysUntilExpiry.Value) + " " + d;
                if (Summary.Status == ContractStatus.Active) return OptiPaie.Desktop.Localization.TranslationSource.Instance["Contract_ExpiryIn"] + " " + Summary.DaysUntilExpiry.Value + " " + d;
                return "—";
            }
        }

        public bool IsActive => Summary.Status == ContractStatus.Active;
        public bool IsDraft => Summary.Status == ContractStatus.Draft;
        public bool CanRenew => Summary.Status == ContractStatus.Active || Summary.Status == ContractStatus.Expired;

        /// <summary>An active fixed-term contract entering its last 30 days (but not yet overdue).</summary>
        public bool IsExpiringSoon =>
            Summary.Status == ContractStatus.Active && !Summary.IsOverdue &&
            Summary.DaysUntilExpiry.HasValue && Summary.DaysUntilExpiry.Value <= 30;

        public bool IsOverdue => Summary.IsOverdue;

        /// <summary>Semantic colour bucket for the status pill (drives the DataGrid template).</summary>
        public string StatusKind
        {
            get
            {
                switch (Summary.Status)
                {
                    case ContractStatus.Active: return "success";
                    case ContractStatus.Expired: return "danger";
                    case ContractStatus.Renewed: return "accent";
                    default: return "neutral"; // Draft, Terminated
                }
            }
        }

        /// <summary>Semantic colour bucket for the CDI/CDD type badge.</summary>
        public string TypeKind
        {
            get
            {
                switch (Summary.Type)
                {
                    case ContractType.Cdi: return "accent";   // permanent — the stable contract
                    case ContractType.Cdd: return "pending";  // fixed-term — watch the end date
                    default: return "neutral";                // apprenticeship, internship, …
                }
            }
        }
    }

    /// <summary>Localized labels for the contract status enum (resolved for the active language).</summary>
    public static class ContractLabels
    {
        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        public static string Status(ContractStatus status)
        {
            switch (status)
            {
                case ContractStatus.Draft: return L("Enum_ContractStatus_Draft");
                case ContractStatus.Active: return L("Enum_ContractStatus_Active");
                case ContractStatus.Expired: return L("Enum_ContractStatus_Expired");
                case ContractStatus.Terminated: return L("Enum_ContractStatus_Terminated");
                case ContractStatus.Renewed: return L("Enum_ContractStatus_Renewed");
                default: return string.Empty;
            }
        }
    }

    /// <summary>
    /// Contrats — employment contracts of a company. Activating a contract writes its
    /// salary, type and position onto the shared employee, so payroll uses the terms in
    /// force. Fixed-term contracts nearing their end are surfaced as alerts.
    /// </summary>
    public sealed class ContractViewModel : ObservableObject, IActivable
    {
        private const int AlertWindowDays = 30;

        private readonly AppServices _services;

        /// <summary>The role may create/edit/delete contracts (hides New/Edit/Delete buttons).</summary>
        public bool CanManage => OptiPaie.Desktop.Composition.ScreenAccess.CanEdit(_services, "contracts");
        private readonly Dictionary<long, string> _employeeNames = new Dictionary<long, string>();

        private Company _selectedCompany;
        private ContractRowViewModel _selectedContract;
        private string _activeCountText = "0";
        private string _expiringCountText = "0";
        private string _statusMessage = string.Empty;

        public ContractViewModel(AppServices services)
        {
            _services = services;

            NewCommand = new RelayCommand(New);
            EditCommand = new RelayCommand(Edit, () => _selectedContract != null && _selectedContract.IsDraft);
            ActivateCommand = new RelayCommand(Activate, () => _selectedContract != null && _selectedContract.IsDraft);
            TerminateCommand = new RelayCommand(Terminate, () => _selectedContract != null && _selectedContract.IsActive);
            RenewCommand = new RelayCommand(Renew, () => _selectedContract != null && _selectedContract.CanRenew);
            PdfCommand = new RelayCommand(ExportPdf, () => _selectedContract != null);
            DeleteCommand = new RelayCommand(Delete, () => _selectedContract != null && !_selectedContract.IsActive);
        }

        public ObservableCollection<Company> Companies { get; } = new ObservableCollection<Company>();
        public ObservableCollection<ContractRowViewModel> Contracts { get; } = new ObservableCollection<ContractRowViewModel>();

        public Company SelectedCompany
        {
            get => _selectedCompany;
            set { if (Set(ref _selectedCompany, value)) Load(); }
        }

        public ContractRowViewModel SelectedContract
        {
            get => _selectedContract;
            set => Set(ref _selectedContract, value);
        }

        public string ActiveCountText { get => _activeCountText; private set => Set(ref _activeCountText, value); }
        public string ExpiringCountText { get => _expiringCountText; private set => Set(ref _expiringCountText, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        public ICommand NewCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand ActivateCommand { get; }
        public ICommand TerminateCommand { get; }
        public ICommand RenewCommand { get; }
        public ICommand PdfCommand { get; }
        public ICommand DeleteCommand { get; }

        public void OnActivated()
        {
            // The active company comes from the single global selector in the header.
            _selectedCompany = _services.CompanyContext.Active;
            Raise(nameof(SelectedCompany));
            Load();
        }

        private void Load()
        {
            Contracts.Clear();
            _employeeNames.Clear();

            if (_selectedCompany == null)
            {
                ActiveCountText = ExpiringCountText = "0";
                return;
            }

            foreach (Employee employee in _services.Employees.GetByCompany(_selectedCompany.Id))
            {
                _employeeNames[employee.Id] = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
            }

            int active = 0;
            foreach (ContractSummary summary in _services.Contracts.GetByCompany(_selectedCompany.Id))
            {
                _employeeNames.TryGetValue(summary.EmployeeId, out string name);
                Contracts.Add(new ContractRowViewModel(summary, name ?? "—",
                    OptiPaie.Core.Security.SalaryVisibility.CanSee(_services.Authorization)));
                if (summary.Status == ContractStatus.Active) active++;
            }

            int expiring = _services.Contracts.GetExpiring(_selectedCompany.Id, AlertWindowDays).Count;

            SelectedContract = Contracts.FirstOrDefault();
            ActiveCountText = active.ToString();
            ExpiringCountText = expiring.ToString();
            StatusMessage = string.Format(L("Contract_Status_Line"), Contracts.Count, active)
                + (expiring > 0 ? string.Format(L("Contract_Status_ToRenew"), expiring, AlertWindowDays) : string.Empty);
        }

        private void New()
        {
            if (_selectedCompany == null)
            {
                Dialogs.Info(L("Contract_Msg_SelectCompany"));
                return;
            }

            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            if (employees.Count == 0)
            {
                Dialogs.Info(L("Contract_Msg_NoActiveEmployees"));
                return;
            }

            ShowEditor(new ContractEditViewModel(_services, employees, null));
        }

        private void Edit()
        {
            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            ShowEditor(new ContractEditViewModel(_services, employees, _services.Contracts.Get(_selectedContract.Id)));
        }

        private void ShowEditor(ContractEditViewModel vm)
        {
            var window = new ContractEditWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() == true)
            {
                Load();
                StatusMessage = L("Contract_Msg_Saved");
            }
        }

        private void Activate()
        {
            if (!Dialogs.Confirm(L("Contract_Confirm_Activate")))
            {
                return;
            }

            Run(_services.Contracts.Activate(_selectedContract.Id), L("Contract_Msg_Activated"));
        }

        private void Terminate()
        {
            EmploymentContract full = _services.Contracts.Get(_selectedContract.Id);
            var vm = new ContractTerminateViewModel(full?.NoticeDays);
            var window = new ContractTerminateWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() != true) return;

            // Capture before Run() reloads and clears the selection.
            long employeeId = _selectedContract.Summary.EmployeeId;
            string employeeName = _selectedContract.EmployeeName;

            bool terminated = Run(_services.Contracts.Terminate(_selectedContract.Id, vm.EffectiveDate, vm.Reason, vm.NoticeDaysValue),
                L("Contract_Msg_Terminated"));
            if (!terminated) return; // a failed termination must NOT pop the exit-clearance box

            // Cross-module exit clearance (Contrats → Matériel): list the assets this employee
            // still holds so they are recovered on departure. Reads the real Assets data.
            ShowExitClearance(employeeId, employeeName);

            // 0048: a leaver with loans or advances still owed - offer the end-of-service paper now,
            // which closes them (taken from the end-of-service amount, any rest named as owed).
            decimal owed = _services.Loans.GetOutstanding(employeeId);
            if (owed > 0m && Dialogs.Confirm(string.Format(CultureInfo.GetCultureInfo("fr-FR"), L("Contract_ExitLoansConfirm"),
                    employeeName, owed.ToString("N2", CultureInfo.GetCultureInfo("fr-FR")))))
            {
                OptiPaie.Desktop.Documents.ExitSettlementPrinter.Print(_services, employeeId,
                    _services.CompanyContext.Active != null ? _services.CompanyContext.Active.NameFr : string.Empty);
            }
        }

        private void ShowExitClearance(long employeeId, string employeeName)
        {
            IReadOnlyList<OptiPaie.Core.Dtos.AssetAssignmentSummary> held = _services.Assets.GetHeldByEmployee(employeeId);
            if (held == null || held.Count == 0)
            {
                return;
            }

            var fr = CultureInfo.GetCultureInfo("fr-FR");
            var lines = held.Select(a => string.Format(L("Contract_Clearance_Item"), a.AssetName, a.AssignedDate.ToString("dd/MM/yyyy", fr)));
            string message =
                string.Format(L("Contract_Clearance_Header"), employeeName) + "\r\n\r\n" +
                string.Format(L("Contract_Clearance_Body"), held.Count) + "\r\n\r\n" +
                string.Join("\r\n", lines) + "\r\n\r\n" +
                L("Contract_Clearance_Footer");

            Dialogs.Info(message, L("Contract_Clearance_Title"));
        }

        private void Renew()
        {
            EmploymentContract current = _services.Contracts.Get(_selectedContract.Id);
            var vm = new ContractRenewViewModel(current);
            var window = new ContractRenewWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() != true) return;

            Result<long> result = _services.Contracts.Renew(
                _selectedContract.Id, vm.NewStart, vm.NewEnd, vm.NewSalary);

            if (result.IsFailure)
            {
                Dialogs.Error(OptiPaie.Desktop.Localization.ResultText.Localize(_services.Localization, result.Error, result.ErrorCode));
                return;
            }

            Load();
            StatusMessage = L("Contract_Msg_Renewed");
        }

        private void ExportPdf()
        {
            EmploymentContract contract = _services.Contracts.Get(_selectedContract.Id);
            Employee employee = _services.Employees.Get(contract.EmployeeId);
            if (employee == null) return;

            var dialog = new SaveFileDialog
            {
                Filter = "Document PDF (*.pdf)|*.pdf",
                FileName = "Contrat_" + Sanitize(_selectedContract.EmployeeName) + ".pdf"
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                var document = new ContractDocument(new ContractDocumentModel
                {
                    Company = _selectedCompany,
                    Employee = employee,
                    Contract = contract,
                    ShowSalary = OptiPaie.Core.Security.SalaryVisibility.CanSee(_services.Authorization)
                });

                Document.Create(document.Compose).GeneratePdf(dialog.FileName);
                Open(dialog.FileName);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Export PDF contrat", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }

        private void Delete()
        {
            if (!Dialogs.Confirm(L("Contract_Confirm_Delete")))
            {
                return;
            }

            Run(_services.Contracts.Delete(_selectedContract.Id), L("Contract_Msg_Deleted"));
        }

        private bool Run(Result result, string success)
        {
            if (result.IsFailure)
            {
                Dialogs.Error(OptiPaie.Desktop.Localization.ResultText.Localize(_services.Localization, result.Error, result.ErrorCode));
                return false;
            }

            Load();
            StatusMessage = success;
            return true;
        }

        private static string L(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private void Open(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _services.Logger.Warn("Ouverture du PDF impossible : " + ex.Message);
                Dialogs.Info(L("Contract_Msg_FileSaved") + Environment.NewLine + path);
            }
        }

        private static string Sanitize(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "Employe";
            var chars = value.Where(c => Array.IndexOf(System.IO.Path.GetInvalidFileNameChars(), c) < 0 && c != ' ')
                .DefaultIfEmpty('_').ToArray();
            return new string(chars);
        }
    }
}
