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
            // 1.64.0: a new employee never shows « 01/01/0001 » - whoever opens the form, the date starts at today.
            if (isNew && employee != null && employee.HireDate == default(DateTime)) employee.HireDate = DateTime.Today;
            Employee = employee;
            // 1.66.1: what the import could not take from the file stays on his card until the card is saved.
            if (!isNew && employee != null && employee.Id > 0) ToCheckText = _services.Employees.ToCheck(employee.Id);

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

            // 1.63.0 « Avec contrat / Sans contrat »: the kind of THIS month; a change applies from a month the
            // user picks, never to a month already paid. A new employee is « avec contrat » unless chosen.
            if (!_isNew && employee.Id > 0)
            {
                DateTime today = DateTime.Today;
                _originalWithout = EmployeeContractKind.IsWithoutContract(_services.Employees.GetContractKinds(employee.Id), today.Year, today.Month);
                _isWithoutContract = _originalWithout;
                DateTime? lastPaid = _services.Employees.LastPaidMonth(employee.Id);
                DateTime earliest = lastPaid.HasValue
                    ? lastPaid.Value.AddMonths(1)
                    : new DateTime(employee.HireDate.Year, employee.HireDate.Month, 1);
                DateTime thisMonth = new DateTime(today.Year, today.Month, 1);
                DateTime last = (earliest > thisMonth ? earliest : thisMonth).AddMonths(12);
                for (DateTime m = earliest; m <= last; m = m.AddMonths(1))
                    KindMonths.Add(new KindMonthOption(m, LoanPlan.MonthName(m.Year, m.Month)));
                DateTime pick = earliest > thisMonth ? earliest : thisMonth;
                _kindFrom = KindMonths.Find(o => o.Month == pick) ?? (KindMonths.Count > 0 ? KindMonths[0] : null);
            }
        }

        // -- « Avec contrat / Sans contrat » (1.63.0) ----------------------------------

        private readonly bool _originalWithout;
        private bool _isWithoutContract;
        private KindMonthOption _kindFrom;

        /// <summary>« Sans contrat »: no CNAS, no IRG, in no official declaration (the sentence under the choice says so).</summary>
        public bool IsWithoutContract
        {
            get => _isWithoutContract;
            set
            {
                if (!Set(ref _isWithoutContract, value)) return;
                Raise(nameof(IsWithContract));
                Raise(nameof(KindChanged));
            }
        }

        public bool IsWithContract
        {
            get => !_isWithoutContract;
            set { if (value) IsWithoutContract = false; }
        }

        /// <summary>An existing employee whose kind is being changed: the « à partir de » month is shown.</summary>
        public bool KindChanged => !_isNew && _isWithoutContract != _originalWithout;

        /// <summary>The months the change may start from: never a month already paid for him.</summary>
        public List<KindMonthOption> KindMonths { get; } = new List<KindMonthOption>();

        public KindMonthOption KindFrom { get => _kindFrom; set => Set(ref _kindFrom, value); }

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

        /// <summary>1.66.1: « À vérifier » - the values the import set in his place (sex not given, name only in Arabic…).</summary>
        public string ToCheckText { get; } = string.Empty;

        public bool HasToCheck => !string.IsNullOrWhiteSpace(ToCheckText);

        /// <summary>New hire, CDD: the end date typed by the user (empty by default, required).</summary>
        public DateTime? ContractEndDate { get => _contractEndDate; set => Set(ref _contractEndDate, value); }

        /// <summary>Unticked by default: the contract is created ACTIVE. Ticked: a draft, finished later in Contrats.</summary>
        public bool ContractAsDraft { get => _contractAsDraft; set => Set(ref _contractAsDraft, value); }

        public string Title => OptiPaie.Desktop.Localization.TranslationSource.Instance[_isNew ? "EmpEdit_TitleNew" : "EmpEdit_TitleEdit"];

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
                bool typedInArabic = !string.IsNullOrWhiteSpace(Employee.LastNameAr) || !string.IsNullOrWhiteSpace(Employee.FirstNameAr);
                Dialogs.Error(typedInArabic ? L("EmpEdit_FrenchNameMissing") : "Le nom et le prénom sont obligatoires.");
                return;
            }

            // 1.65.0: the payslip is always French - Arabic letters in the French field would print on it.
            if (Employee.FrenchNameIsArabic())
            {
                Dialogs.Error(L("EmpEdit_FrenchNameMissing"));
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

            if (KindChanged && _kindFrom == null)
            {
                Dialogs.Error(L("Kind_PickMonth"));
                return;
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
                // « Sans contrat » chosen for a new employee: from his hire month.
                if (_isWithoutContract)
                {
                    Result kind = _services.Employees.SetContractKind(result.Value, true, Employee.HireDate.Year, Employee.HireDate.Month);
                    if (kind.IsFailure) Dialogs.Error(kind.Error);
                }

                // 1.63.0: a hire « sans contrat » gets no contract record and no contract PDF, unless the setting
                // « Contrat à l'embauche » (Paramètres → Employés sans contrat) says otherwise.
                bool contractAtHire = !_isWithoutContract || (_services.WithoutContractRules ?? OptiPaie.Services.WithoutContractRules.Defaults).ContractCreatedAtHire;
                Result<long> contract;
                try
                {
                    contract = contractAtHire
                        ? _services.Contracts.CreateFromEmployee(result.Value, IsCdd ? _contractEndDate : null, _contractAsDraft)
                        : Result.Ok(0L);
                }
                catch (Exception ex)
                {
                    contract = Result.Fail<long>(ex.Message, "Contract_Failed");
                }

                if (contract.IsFailure)
                {
                    Dialogs.Error(L("Employee_ContractNotCreated") + Environment.NewLine + contract.Error);
                }
                else if (_contractAsDraft && contractAtHire)
                {
                    Dialogs.Info(L("Employee_ContractDraftCreated"), L("Employee_ContractCreatedTitle"));
                }
            }
            else
            {
                // The kind first: a month already paid is refused in words, and then nothing is saved.
                if (KindChanged)
                {
                    Result kind = _services.Employees.SetContractKind(Employee.Id, _isWithoutContract, _kindFrom.Month.Year, _kindFrom.Month.Month);
                    if (kind.IsFailure)
                    {
                        Dialogs.Error(kind.Error);
                        return;
                    }
                }

                Result result = _services.Employees.Update(Employee);
                if (!result.IsSuccess)
                {
                    Dialogs.Error(result.Error);
                    return;
                }
                // 1.66.1: the card was seen and saved - the import's « à vérifier » list is done.
                if (HasToCheck) _services.Employees.ClearToCheck(Employee.Id);
            }

            RequestClose?.Invoke(true);
        }

        private string L(string key) => _services.Localization.GetString(key);
    }

    /// <summary>One month of the « à partir de » list.</summary>
    public sealed class KindMonthOption
    {
        public KindMonthOption(DateTime month, string label)
        {
            Month = month;
            Label = label;
        }

        public DateTime Month { get; }
        public string Label { get; }
        public override string ToString() => Label;
    }
}
