using System;
using System.Collections.Generic;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>Edit dialog view model for an employee. Binds directly to the entity.</summary>
    public sealed class EmployeeEditViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly bool _isNew;

        public EmployeeEditViewModel(AppServices services, Employee employee, bool isNew)
        {
            _services = services;
            _isNew = isNew;
            Employee = employee;

            SaveCommand = new RelayCommand(Save);
            CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));

            var departments = employee.CompanyId > 0
                ? new List<string>(_services.Departments.GetNamesForCompany(employee.CompanyId))
                : new List<string>();

            // Always keep the employee's current department in the list, so an already-set
            // value (e.g. a legacy import) still shows in the dropdown instead of blanking out.
            string current = employee.Department?.Trim();
            if (!string.IsNullOrEmpty(current) &&
                !departments.Exists(d => string.Equals(d, current, StringComparison.OrdinalIgnoreCase)))
            {
                departments.Insert(0, current);
            }

            Departments = departments;
        }

        public Employee Employee { get; }

        public bool IsNew => _isNew;

        private DateTime? _contractEndDate;
        private bool _contractAsDraft;

        /// <summary>The contract type, through the VM so the CDD end-date field shows/hides as it changes.</summary>
        public OptiPaie.Core.Enums.ContractType ContractType
        {
            get => Employee.ContractType;
            set { Employee.ContractType = value; Raise(nameof(ContractType)); Raise(nameof(IsCdd)); }
        }

        public bool IsCdd => Employee.ContractType == OptiPaie.Core.Enums.ContractType.Cdd;

        /// <summary>New hire, CDD: the end date typed by the user (empty by default, required).</summary>
        public DateTime? ContractEndDate { get => _contractEndDate; set => Set(ref _contractEndDate, value); }

        /// <summary>Unticked by default: the contract is created ACTIVE. Ticked: a draft, finished later in Contrats.</summary>
        public bool ContractAsDraft { get => _contractAsDraft; set => Set(ref _contractAsDraft, value); }

        public string Title => _isNew ? "Nouvel employé" : "Modifier l'employé";

        /// <summary>The active company's departments — the dropdown offered for the employee's Department.</summary>
        public IReadOnlyList<string> Departments { get; }

        public List<EnumOption> Genders { get; } = EnumLabels.Genders();
        public List<EnumOption> Contracts { get; } = EnumLabels.Contracts();
        public List<EnumOption> Maritals { get; } = EnumLabels.Maritals();
        public List<EnumOption> Payments { get; } = EnumLabels.Payments();

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }

        /// <summary>Set by the dialog host to close the window with a result.</summary>
        public Action<bool> RequestClose { get; set; }

        private void Save()
        {
            if (string.IsNullOrWhiteSpace(Employee.LastNameFr) || string.IsNullOrWhiteSpace(Employee.FirstNameFr))
            {
                Dialogs.Error("Le nom et le prénom sont obligatoires.");
                return;
            }

            if (Employee.CompanyId <= 0)
            {
                Dialogs.Error("L'employé doit être rattaché à une entreprise.");
                return;
            }

            if (Employee.HireDate == default(DateTime))
            {
                Employee.HireDate = DateTime.Today;
            }

            if (_isNew)
            {
                // A CDD's end date is typed, never invented — checked BEFORE anything is written.
                if (IsCdd && !_contractAsDraft && !_contractEndDate.HasValue)
                {
                    Dialogs.Error(L("Employee_ContractEndMissing"));
                    return;
                }
                if (_contractEndDate.HasValue && _contractEndDate.Value.Date < Employee.HireDate.Date)
                {
                    Dialogs.Error(L("Employee_ContractEndBeforeHire"));
                    return;
                }

                // The contract is written right after: both, or neither.
                OptiPaie.Core.Online.SectionGuard.Check(OptiPaie.Core.Security.Permission.ManageContracts);
                Result<long> result = _services.Employees.Create(Employee);
                if (!result.IsSuccess)
                {
                    Dialogs.Error(result.Error);
                    return;
                }

                // One step: the hire's contract is created with the employee — ACTIVE (paid from this
                // month, nothing to finish elsewhere) unless the user chose a draft.
                Result<long> contract;
                try
                {
                    contract = _services.Contracts.CreateFromEmployee(result.Value, IsCdd ? _contractEndDate : null, _contractAsDraft);
                }
                catch (Exception ex)
                {
                    contract = Result.Fail<long>(ex.Message, "Contract_Failed");
                }
                if (contract.IsFailure)
                {
                    Dialogs.Error(L("Employee_ContractNotCreated") + Environment.NewLine + contract.Error);
                }
                else if (_contractAsDraft)
                {
                    Dialogs.Info(L("Employee_ContractDraftCreated"), L("Employee_ContractCreatedTitle"));
                }
            }
            else
            {
                Result result = _services.Employees.Update(Employee);
                if (!result.IsSuccess)
                {
                    Dialogs.Error(result.Error);
                    return;
                }
            }

            RequestClose?.Invoke(true);
        }

        private string L(string key) => _services.Localization.GetString(key);
    }
}
