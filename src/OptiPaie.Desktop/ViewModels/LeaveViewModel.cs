using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Leave;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.Documents;
using QuestPDF.Fluent;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One leave request as shown in the list.</summary>
    public sealed class LeaveRowViewModel
    {
        public LeaveRowViewModel(LeaveRequest request, string employeeName,
            IReadOnlyDictionary<long, LeaveTypeDefinition> types, PaymentCategory? actualPayer = null)
        {
            Request = request;
            EmployeeName = employeeName;

            // Who actually pays (from the service) — a « CNAS » type in a company that keeps the salary
            // shows the employer, never a label that contradicts the money.
            PaymentCategory cat = actualPayer ?? LeaveTypeResolver.Category(request.LeaveTypeId, request.Type, types);
            bool decrements = LeaveTypeResolver.Decrements(request.LeaveTypeId, request.Type, types);
            PaymentLabel = TranslationSource.Instance[LeaveTypeResolver.PaymentKey(cat)];
            PaymentKind = LeaveTypeResolver.PaymentKind(cat);
            DecrementsLabel = TranslationSource.Instance[LeaveTypeResolver.DecrementKey(decrements)];
            DecrementsKind = LeaveTypeResolver.DecrementKind(decrements);
        }

        public LeaveRequest Request { get; }
        public long Id => Request.Id;
        public long EmployeeId => Request.EmployeeId;
        public string EmployeeName { get; }
        public string TypeLabel => LeaveLabels.Type(Request.Type);
        public bool IsDraft => Request.IsDraft;

        /// <summary>« مدفوعة من طرف صاحب العمل / الضمان الاجتماعي / غير مدفوعة » badge for this request.</summary>
        public string PaymentLabel { get; }
        public string PaymentKind { get; }

        /// <summary>« تُخصم من الرصيد / لا تُخصم » badge for this request.</summary>
        public string DecrementsLabel { get; }
        public string DecrementsKind { get; }

        /// <summary>A draft is shown as "Brouillon" even though it is stored at Status=Pending.</summary>
        public string StatusLabel => IsDraft
            ? TranslationSource.Instance["Enum_LeaveStatus_Draft"]
            : LeaveLabels.Status(Request.Status);

        public string Period =>
            Request.StartDate.ToString("dd/MM/yyyy") + OptiPaie.Desktop.Localization.UiArrow.Between + Request.EndDate.ToString("dd/MM/yyyy");
        public string DaysText => Request.Days.ToString("0.##", CultureInfo.InvariantCulture);
        public string Reason => Request.Reason;

        // --- state predicates: only the transitions valid in the current state ---
        /// <summary>Live (submitted, undecided) — the only state that can be approved/refused/returned.</summary>
        public bool IsLivePending => Request.Status == LeaveStatus.Pending && !IsDraft;
        public bool IsApproved => Request.Status == LeaveStatus.Approved;

        public bool CanSubmit => IsDraft;                                   // Brouillon → En attente
        public bool CanApprove => IsLivePending;
        public bool CanReject => IsLivePending;
        public bool CanReturn => IsLivePending;                            // En attente → Brouillon
        public bool CanCancel => IsApproved;                              // Approuvée → Annulée
        public bool CanEdit => Request.Status == LeaveStatus.Pending;      // editable while draft or pending
        public bool CanDelete => true;

        /// <summary>Semantic colour bucket for the status pill (shared with the other lists).</summary>
        public string StatusKind
        {
            get
            {
                if (IsDraft) return "neutral"; // a draft has not entered the decision flow yet
                switch (Request.Status)
                {
                    case LeaveStatus.Approved: return "success"; // granted
                    case LeaveStatus.Pending: return "pending";  // awaiting decision
                    case LeaveStatus.Rejected: return "danger";  // refused
                    default: return "neutral";                   // cancelled
                }
            }
        }
    }

    /// <summary>Localized labels for the leave enums (resolved for the active language).</summary>
    public static class LeaveLabels
    {
        private static string L(string key) => TranslationSource.Instance[key];

        public static string Type(LeaveType type)
        {
            switch (type)
            {
                case LeaveType.Annual: return L("Enum_LeaveType_Annual");
                case LeaveType.Sick: return L("Enum_LeaveType_Sick");
                case LeaveType.Unpaid: return L("Enum_LeaveType_Unpaid");
                case LeaveType.Maternity: return L("Enum_LeaveType_Maternity");
                case LeaveType.Special: return L("Enum_LeaveType_Special");
                default: return L("Enum_LeaveType_Other");
            }
        }

        public static string Status(LeaveStatus status)
        {
            switch (status)
            {
                case LeaveStatus.Pending: return L("Enum_LeaveStatus_Pending");
                case LeaveStatus.Approved: return L("Enum_LeaveStatus_Approved");
                case LeaveStatus.Rejected: return L("Enum_LeaveStatus_Rejected");
                case LeaveStatus.Cancelled: return L("Enum_LeaveStatus_Cancelled");
                default: return string.Empty;
            }
        }
    }

    /// <summary>A leave type with its localized label (for combo boxes).</summary>
    public sealed class LeaveTypeOption
    {
        /// <summary>Legacy enum-only option (fallback when no configurable type exists).</summary>
        public LeaveTypeOption(LeaveType value) { Value = value; Label = LeaveLabels.Type(value); }

        /// <summary>A configurable type from the catalogue — carries its id so the request records it.</summary>
        public LeaveTypeOption(LeaveTypeDefinition def, bool rtl)
        {
            Value = def.BaseType;          // keeps the legacy Type column (1..5) satisfied
            DefinitionId = def.Id;
            string ar = def.LabelAr, fr = def.LabelFr;
            string label = rtl ? (string.IsNullOrWhiteSpace(ar) ? fr : ar)
                               : (string.IsNullOrWhiteSpace(fr) ? ar : fr);
            Label = string.IsNullOrWhiteSpace(label) ? LeaveLabels.Type(def.BaseType) : label;
        }

        public LeaveType Value { get; }

        /// <summary>Id of the configurable type, or null for a legacy enum option.</summary>
        public long? DefinitionId { get; }

        public string Label { get; }
    }

    /// <summary>Leave taken over a period, grouped by department and type.</summary>
    public sealed class LeaveTakenDeptRow
    {
        public string Department { get; set; }
        public string Type { get; set; }
        public int Employees { get; set; }
        public decimal Days { get; set; }
        public string DaysText => Days.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"));
    }

    /// <summary>A status bucket for the list filter.</summary>
    public sealed class LeaveStatusFilter
    {
        public LeaveStatusFilter(string key, string label) { Key = key; Label = label; }
        public string Key { get; }
        public string Label { get; }
    }

    public sealed class EmployeeFilterOption
    {
        public EmployeeFilterOption(long id, string name) { Id = id; Name = name; }
        public long Id { get; }
        public string Name { get; }
    }

    public sealed class MonthFilterOption
    {
        public MonthFilterOption(int month, string label) { Month = month; Label = label; }
        public int Month { get; } // 0 = all
        public string Label { get; }
    }

    /// <summary>
    /// Congés — requests of one company for one year, filtered by status/employee/period,
    /// with the annual-leave position of the selected employee. Only the transitions valid in
    /// the current state are offered, and approving writes the days straight into Attendance.
    /// </summary>
    public sealed class LeaveViewModel : ObservableObject, IActivable, IReloadable
    {
        private readonly AppServices _services;

        /// <summary>The role may create/edit/delete leave (hides New/Edit/Delete buttons).</summary>
        public bool CanManage => OptiPaie.Desktop.Composition.ScreenAccess.CanEdit(_services, "leave");
        private readonly Dictionary<long, string> _employeeNames = new Dictionary<long, string>();
        private readonly List<LeaveRowViewModel> _allRows = new List<LeaveRowViewModel>();
        private readonly Dictionary<long, LeaveTypeDefinition> _types = new Dictionary<long, LeaveTypeDefinition>();

        private Company _selectedCompany;
        private int _selectedYear = DateTime.Today.Year;
        private LeaveRowViewModel _selectedRequest;
        private LeaveStatusFilter _selectedStatusFilter;
        private EmployeeFilterOption _selectedEmployeeFilter;
        private MonthFilterOption _selectedMonthFilter;
        private string _pendingText = "0", _takenText = "0", _availableText = "0", _unpaidText = "0";
        private string _carriedText = "0", _earnedText = "0", _recoveryText = "0";
        private bool _hasRecovery;
        private int _selectedTab;
        private DateTime _asOfDate = DateTime.Today;
        private LeaveBalance _selectedBalance;
        private DateTime _takenFrom = new DateTime(DateTime.Today.Year, 1, 1);
        private DateTime _takenTo = DateTime.Today;
        private string _balancesStatus = string.Empty, _takenStatus = string.Empty;
        private string _balanceCaption = string.Empty;
        private string _statusMessage = string.Empty;
        private bool _canCreate;
        private string _createHint = string.Empty;

        /// <summary>1.73.0 — « N filtres actifs — Effacer », the same on every list.</summary>
        public OptiPaie.Desktop.Mvvm.FilterState FilterBar { get; private set; }

        public LeaveViewModel(AppServices services)
        {
            FilterBar = new OptiPaie.Desktop.Mvvm.FilterState(this,
                () => (SelectedStatusFilter != null && SelectedStatusFilter.Key != "all" ? 1 : 0) + (SelectedEmployeeFilter != null && SelectedEmployeeFilter.Id != 0 ? 1 : 0)
                      + (SelectedMonthFilter != null && SelectedMonthFilter.Month != 0 ? 1 : 0),
                () => { SelectedStatusFilter = StatusFilters.FirstOrDefault(); SelectedEmployeeFilter = EmployeeFilters.FirstOrDefault(); SelectedMonthFilter = MonthFilters.FirstOrDefault(); },
                nameof(SelectedStatusFilter), nameof(SelectedEmployeeFilter), nameof(SelectedMonthFilter));

            _services = services;

            for (int y = DateTime.Today.Year - 5; y <= DateTime.Today.Year + 1; y++) Years.Add(y);

            BuildStatusFilters();
            BuildMonthFilters();
            _selectedStatusFilter = StatusFilters[0];
            _selectedMonthFilter = MonthFilters[0];

            NewCommand = new RelayCommand(New, () => _canCreate);
            EditCommand = new RelayCommand(Edit, () => _selectedRequest != null && _selectedRequest.CanEdit);
            SubmitCommand = new RelayCommand(Submit, () => _selectedRequest != null && _selectedRequest.CanSubmit);
            ApproveCommand = new RelayCommand(Approve, () => _selectedRequest != null && _selectedRequest.CanApprove);
            RejectCommand = new RelayCommand(Reject, () => _selectedRequest != null && _selectedRequest.CanReject);
            ReturnCommand = new RelayCommand(ReturnToDraft, () => _selectedRequest != null && _selectedRequest.CanReturn);
            CancelCommand = new RelayCommand(CancelRequest, () => _selectedRequest != null && _selectedRequest.CanCancel);
            DeleteCommand = new RelayCommand(Delete, () => _selectedRequest != null);
            BalancesCommand = new RelayCommand(OpenBalances);
            SettingsCommand = new RelayCommand(OpenSettings);
            TypesCommand = new RelayCommand(OpenTypes);
            HolidaysCommand = new RelayCommand(OpenHolidays);
            AccrualCommand = new RelayCommand(OpenAccrual, () => _selectedRequest != null);
            CalendarCommand = new RelayCommand(OpenCalendar);
            PrintDecisionCommand = new RelayCommand(PrintDecision, () => _selectedRequest != null && _selectedRequest.IsApproved);
            PrintBalanceCertCommand = new RelayCommand(PrintBalanceCert, () => _selectedRequest != null);
            PrintSettlementCommand = new RelayCommand(PrintSettlement, () => _selectedRequest != null);

            // 1.48: approve straight from the row (2 clicks), balances tab, leave-taken tab, opening balances.
            ApproveNowCommand = new RelayCommand(p => ApproveNow(p as LeaveRowViewModel), p => (p as LeaveRowViewModel)?.CanApprove ?? (_selectedRequest != null && _selectedRequest.CanApprove));
            OpeningCommand = new RelayCommand(OpenOpening, () => CanManage);
            ExportBalancesPdfCommand = new RelayCommand(ExportBalancesPdf, () => BalanceRows.Count > 0);
            ExportBalancesExcelCommand = new RelayCommand(ExportBalancesExcel, () => BalanceRows.Count > 0);
            AttestationCommand = new RelayCommand(PrintAttestation, () => _selectedBalance != null);
            ExportTakenPdfCommand = new RelayCommand(ExportTakenPdf, () => TakenRows.Count > 0);
            ExportTakenExcelCommand = new RelayCommand(ExportTakenExcel, () => TakenRows.Count > 0);
        }

        // ================================================================ 1.48 — balances, taken, opening

        public string CarriedText { get => _carriedText; private set => Set(ref _carriedText, value); }
        public string EarnedText { get => _earnedText; private set => Set(ref _earnedText, value); }

        /// <summary>1.64.0: the year's right (the part of « Disponible » the screen did not show).</summary>
        public string YearRightText { get => _yearRightText; private set => Set(ref _yearRightText, value); }
        private string _yearRightText = "0";

        /// <summary>1.64.0: « Disponible = reliquat + droit − pris − réservé », with the numbers, so the user can add it up.</summary>
        public string BalanceFormula { get => _balanceFormula; private set => Set(ref _balanceFormula, value); }
        private string _balanceFormula = string.Empty;
        public string RecoveryText { get => _recoveryText; private set => Set(ref _recoveryText, value); }
        public bool HasRecovery { get => _hasRecovery; private set => Set(ref _hasRecovery, value); }

        /// <summary>0 = requests, 1 = balances of everyone, 2 = leave taken.</summary>
        public int SelectedTab
        {
            get => _selectedTab;
            set
            {
                if (!Set(ref _selectedTab, value)) return;
                if (value == 1) LoadBalances();
                else if (value == 2) LoadTaken();
            }
        }

        public ObservableCollection<LeaveBalance> BalanceRows { get; } = new ObservableCollection<LeaveBalance>();
        public ObservableCollection<LeaveTakenRow> TakenRows { get; } = new ObservableCollection<LeaveTakenRow>();
        public ObservableCollection<LeaveTakenDeptRow> TakenByDepartment { get; } = new ObservableCollection<LeaveTakenDeptRow>();

        public DateTime AsOfDate
        {
            get => _asOfDate;
            set { if (Set(ref _asOfDate, value.Date)) LoadBalances(); }
        }

        public LeaveBalance SelectedBalance
        {
            get => _selectedBalance;
            set { if (Set(ref _selectedBalance, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        public DateTime TakenFrom { get => _takenFrom; set { if (Set(ref _takenFrom, value.Date)) LoadTaken(); } }
        public DateTime TakenTo { get => _takenTo; set { if (Set(ref _takenTo, value.Date)) LoadTaken(); } }
        public string BalancesStatus { get => _balancesStatus; private set => Set(ref _balancesStatus, value); }
        public string TakenStatus { get => _takenStatus; private set => Set(ref _takenStatus, value); }

        public ICommand ApproveNowCommand { get; }
        public ICommand OpeningCommand { get; }
        public ICommand ExportBalancesPdfCommand { get; }
        public ICommand ExportBalancesExcelCommand { get; }
        public ICommand AttestationCommand { get; }
        public ICommand ExportTakenPdfCommand { get; }
        public ICommand ExportTakenExcelCommand { get; }

        private bool Arabic => _services.Localization.IsRightToLeft;

        /// <summary>Every employee's balance at the chosen date — the SAME calculation as the card and the reports.</summary>
        private void LoadBalances()
        {
            BalanceRows.Clear();
            if (_selectedCompany == null) { BalancesStatus = string.Empty; return; }
            var active = new HashSet<long>(_services.Employees.GetByCompany(_selectedCompany.Id, false).Select(e => e.Id));
            foreach (LeaveBalance b in _services.Leave.GetCompanyBalancesAsOf(_selectedCompany.Id, _asOfDate)
                         .Where(x => active.Contains(x.EmployeeId)).OrderBy(x => x.EmployeeName))
                BalanceRows.Add(b);
            SelectedBalance = BalanceRows.FirstOrDefault();
            BalancesStatus = string.Format(L("Leave_BalancesStatus"), BalanceRows.Count, Num(BalanceRows.Sum(r => r.Available)));
            CommandManager.InvalidateRequerySuggested();
        }

        private void LoadTaken()
        {
            TakenRows.Clear();
            TakenByDepartment.Clear();
            if (_selectedCompany == null) { TakenStatus = string.Empty; return; }
            DateTime from = _takenFrom <= _takenTo ? _takenFrom : _takenTo;
            DateTime to = _takenFrom <= _takenTo ? _takenTo : _takenFrom;
            IReadOnlyList<LeaveTakenRow> rows = _services.Leave.GetLeaveTaken(_selectedCompany.Id, from, to);
            foreach (LeaveTakenRow r in rows) { r.DisplayType = TypeOf(r); TakenRows.Add(r); }
            foreach (var g in rows.GroupBy(r => new { D = string.IsNullOrWhiteSpace(r.Department) ? L("Leave_NoDepartment") : r.Department, T = TypeOf(r) })
                         .OrderBy(g => g.Key.D).ThenBy(g => g.Key.T))
            {
                TakenByDepartment.Add(new LeaveTakenDeptRow
                {
                    Department = g.Key.D,
                    Type = g.Key.T,
                    Employees = g.Select(x => x.EmployeeId).Distinct().Count(),
                    Days = g.Sum(x => x.Days)
                });
            }
            TakenStatus = string.Format(L("Leave_TakenStatus"), rows.Select(r => r.EmployeeId).Distinct().Count(), Num(rows.Sum(r => r.Days)));
            CommandManager.InvalidateRequerySuggested();
        }

        public string TypeOf(LeaveTakenRow r) => Arabic && !string.IsNullOrWhiteSpace(r.TypeLabelAr) ? r.TypeLabelAr : r.TypeLabelFr;

        private void ApproveNow(LeaveRowViewModel row)
        {
            // The button carries ITS row (mouse, keyboard or screen reader alike), never just the selection.
            row = row ?? _selectedRequest;
            if (row == null || !row.CanApprove) return;
            // Approving is reversible (Annuler), so the row button acts at once: no extra confirmation click.
            Run(_services.Leave.Approve(row.Id, null), L("Leave_ApprovedMsg"));
        }

        private void OpenOpening()
        {
            if (_selectedCompany == null) { Dialogs.Info(L("Leave_NeedCompany")); return; }
            var vm = new LeaveOpeningViewModel(_services, _selectedCompany);
            var window = new LeaveOpeningWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;
            if (window.ShowDialog() == true)
            {
                Load();
                LoadBalances();
                StatusMessage = L("LeaveOpen_SavedMsg");
            }
        }

        private void ExportBalancesPdf()
        {
            List<LeaveBalance> rows = BalanceRows.ToList();
            bool ar = Arabic;
            SaveFile("Document PDF (*.pdf)|*.pdf", "Soldes_conges_" + _asOfDate.ToString("yyyy-MM-dd") + ".pdf",
                p => Document.Create(new LeaveBalancesReportDocument(_selectedCompany, _asOfDate, rows, ar).Compose).GeneratePdf(p));
        }

        private void ExportBalancesExcel()
        {
            List<LeaveBalance> rows = BalanceRows.ToList();
            bool ar = Arabic;
            SaveFile("Classeur Excel (*.xlsx)|*.xlsx", "Soldes_conges_" + _asOfDate.ToString("yyyy-MM-dd") + ".xlsx",
                p => LeaveReportExcel.SaveBalances(p, _selectedCompany, _asOfDate, rows, ar));
        }

        private void ExportTakenPdf()
        {
            List<LeaveTakenRow> rows = TakenRows.ToList();
            bool ar = Arabic;
            SaveFile("Document PDF (*.pdf)|*.pdf", "Conges_pris_" + _takenFrom.ToString("yyyy-MM-dd") + ".pdf",
                p => Document.Create(new LeaveTakenReportDocument(_selectedCompany, _takenFrom, _takenTo, rows, ar).Compose).GeneratePdf(p));
        }

        private void ExportTakenExcel()
        {
            List<LeaveTakenRow> rows = TakenRows.ToList();
            bool ar = Arabic;
            SaveFile("Classeur Excel (*.xlsx)|*.xlsx", "Conges_pris_" + _takenFrom.ToString("yyyy-MM-dd") + ".xlsx",
                p => LeaveReportExcel.SaveTaken(p, _selectedCompany, _takenFrom, _takenTo, rows, ar));
        }

        private void PrintAttestation()
        {
            if (_selectedBalance == null) return;
            PrintAttestationFor(_selectedBalance.EmployeeId, _asOfDate);
        }

        private void PrintAttestationFor(long employeeId, DateTime asOf)
        {
            Employee emp = _services.Employees.Get(employeeId);
            LeaveBalance b = _services.Leave.GetBalanceAsOf(employeeId, asOf);
            const bool ar = false; // the employee takes it outside the company: always French (owner's rule of 2026-12-19)
            string name = emp == null ? "employe" : (emp.LastNameFr + "_" + emp.FirstNameFr).Replace(' ', '_');
            SaveFile("Document PDF (*.pdf)|*.pdf", "Attestation_solde_" + name + ".pdf",
                p => Document.Create(new LeaveBalanceAttestationDocument(_selectedCompany, emp, b, ar).Compose).GeneratePdf(p));
        }

        private void SaveFile(string filter, string defaultName, Action<string> generate)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = filter, FileName = defaultName };
            if (dialog.ShowDialog() != true) return;
            try
            {
                generate(dialog.FileName);
                try { OptiPaie.Desktop.Common.ShellOpen.Start(dialog.FileName); }
                catch { Dialogs.Info(L("Common_FileSaved") + Environment.NewLine + dialog.FileName); }
            }
            catch (Exception ex)
            {
                _services.Logger?.Error("Export congés", ex);
                Dialogs.ErrorWithLog("Impossible de générer le fichier. تعذّر إنشاء الملف.", ex);
            }
        }

        public ObservableCollection<int> Years { get; } = new ObservableCollection<int>();
        public ObservableCollection<LeaveRowViewModel> Requests { get; } = new ObservableCollection<LeaveRowViewModel>();
        public ObservableCollection<LeaveStatusFilter> StatusFilters { get; } = new ObservableCollection<LeaveStatusFilter>();
        public ObservableCollection<EmployeeFilterOption> EmployeeFilters { get; } = new ObservableCollection<EmployeeFilterOption>();
        public ObservableCollection<MonthFilterOption> MonthFilters { get; } = new ObservableCollection<MonthFilterOption>();

        public int SelectedYear
        {
            get => _selectedYear;
            set { if (Set(ref _selectedYear, value)) Load(); }
        }

        public LeaveStatusFilter SelectedStatusFilter
        {
            get => _selectedStatusFilter;
            set { if (Set(ref _selectedStatusFilter, value)) ApplyFilter(); }
        }

        public EmployeeFilterOption SelectedEmployeeFilter
        {
            get => _selectedEmployeeFilter;
            set { if (Set(ref _selectedEmployeeFilter, value)) ApplyFilter(); }
        }

        public MonthFilterOption SelectedMonthFilter
        {
            get => _selectedMonthFilter;
            set { if (Set(ref _selectedMonthFilter, value)) ApplyFilter(); }
        }

        public LeaveRowViewModel SelectedRequest
        {
            get => _selectedRequest;
            set
            {
                if (!Set(ref _selectedRequest, value)) return;
                UpdateBalance();
                RaiseActionFlags();
            }
        }

        public string PendingText { get => _pendingText; private set => Set(ref _pendingText, value); }
        public string TakenText { get => _takenText; private set => Set(ref _takenText, value); }
        public string AvailableText { get => _availableText; private set => Set(ref _availableText, value); }
        public string UnpaidText { get => _unpaidText; private set => Set(ref _unpaidText, value); }
        public string BalanceCaption { get => _balanceCaption; private set => Set(ref _balanceCaption, value); }
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }

        /// <summary>Whether "طلب جديد" can open the form (drives the button's enabled state).</summary>
        public bool CanCreate { get => _canCreate; private set => Set(ref _canCreate, value); }

        /// <summary>Persistent explanation shown when the request cannot be created (never a fleeting pop-up).</summary>
        public string CreateHint { get => _createHint; private set => Set(ref _createHint, value); }

        // Contextual availability of each action, for the current selection (drive button visibility).
        public bool CanSubmit => _selectedRequest != null && _selectedRequest.CanSubmit;
        public bool CanApprove => _selectedRequest != null && _selectedRequest.CanApprove;
        public bool CanReject => _selectedRequest != null && _selectedRequest.CanReject;
        public bool CanReturn => _selectedRequest != null && _selectedRequest.CanReturn;
        public bool CanCancel => _selectedRequest != null && _selectedRequest.CanCancel;
        public bool CanEdit => _selectedRequest != null && _selectedRequest.CanEdit;

        public ICommand NewCommand { get; }
        public ICommand EditCommand { get; }
        public ICommand SubmitCommand { get; }
        public ICommand ApproveCommand { get; }
        public ICommand RejectCommand { get; }
        public ICommand ReturnCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand DeleteCommand { get; }
        public ICommand BalancesCommand { get; }
        public ICommand SettingsCommand { get; }
        public ICommand TypesCommand { get; }
        public ICommand HolidaysCommand { get; }
        public ICommand AccrualCommand { get; }
        public ICommand CalendarCommand { get; }
        public ICommand PrintDecisionCommand { get; }
        public ICommand PrintBalanceCertCommand { get; }
        public ICommand PrintSettlementCommand { get; }

        public void OnActivated()
        {
            _selectedCompany = _services.CompanyContext.Active;
            // The screen always opens on the requests (a pending request is one click away).
            if (_selectedTab != 0) { _selectedTab = 0; Raise(nameof(SelectedTab)); }
            Load();
        }

        public void ReloadInPlace() => Load();

        private void Load()
        {
            _allRows.Clear();
            _employeeNames.Clear();
            UpdateCanCreate();

            if (_selectedCompany == null)
            {
                ApplyFilter();
                return;
            }

            foreach (Employee employee in _services.Employees.GetByCompany(_selectedCompany.Id))
            {
                _employeeNames[employee.Id] = (employee.LastNameFr + " " + employee.FirstNameFr).Trim();
            }

            _types.Clear();
            foreach (LeaveTypeDefinition t in _services.Leave.GetTypes(_selectedCompany.Id)) _types[t.Id] = t;

            IReadOnlyDictionary<long, PaymentCategory> payers = _services.Leave.GetEffectivePayers(_selectedCompany.Id, _selectedYear);
            foreach (LeaveRequest request in _services.Leave.GetByCompanyYear(_selectedCompany.Id, _selectedYear))
            {
                _employeeNames.TryGetValue(request.EmployeeId, out string name);
                payers.TryGetValue(request.Id, out PaymentCategory payer);
                _allRows.Add(new LeaveRowViewModel(request, name ?? "—", _types, payers.ContainsKey(request.Id) ? payer : (PaymentCategory?)null));
            }

            RebuildEmployeeFilter();
            ApplyFilter();
            if (_selectedTab == 1) LoadBalances();
            else if (_selectedTab == 2) LoadTaken();
        }

        /// <summary>Applies the status/employee/period filters to the loaded rows.</summary>
        private void ApplyFilter()
        {
            Requests.Clear();

            IEnumerable<LeaveRowViewModel> rows = _allRows;

            string statusKey = _selectedStatusFilter?.Key ?? "all";
            if (statusKey != "all") rows = rows.Where(r => MatchesStatus(r, statusKey));

            long employeeId = _selectedEmployeeFilter?.Id ?? 0;
            if (employeeId > 0) rows = rows.Where(r => r.EmployeeId == employeeId);

            int month = _selectedMonthFilter?.Month ?? 0;
            if (month > 0) rows = rows.Where(r => r.Request.StartDate.Month <= month && r.Request.EndDate.Month >= month);

            foreach (LeaveRowViewModel row in rows) Requests.Add(row);

            SelectedRequest = Requests.FirstOrDefault();

            int pending = _allRows.Count(r => r.IsLivePending);
            StatusMessage = string.Format(L("Leave_ListCount"), Requests.Count, _allRows.Count, pending);
            UpdateBalance();
        }

        private static bool MatchesStatus(LeaveRowViewModel r, string key)
        {
            switch (key)
            {
                case "draft": return r.IsDraft;
                case "pending": return r.IsLivePending;
                case "approved": return r.Request.Status == LeaveStatus.Approved;
                case "rejected": return r.Request.Status == LeaveStatus.Rejected;
                case "cancelled": return r.Request.Status == LeaveStatus.Cancelled;
                default: return true;
            }
        }

        /// <summary>Employee fiche: the annual-leave position (acquis / consommé / réservé / disponible) of the selected employee.</summary>
        private void UpdateBalance()
        {
            // The card follows the selected request, else the employee chosen in the filter — so an
            // employee who never made a request shows his REAL balance (the same number as the report).
            long employeeId = _selectedRequest?.Request.EmployeeId ?? (_selectedEmployeeFilter?.Id ?? 0L);
            if (employeeId <= 0)
            {
                PendingText = TakenText = AvailableText = UnpaidText = CarriedText = EarnedText = RecoveryText = YearRightText = "0";
                BalanceFormula = string.Empty;
                HasRecovery = false;
                BalanceCaption = L("Leave_SelectRequestForBalance");
                return;
            }

            LeaveBalance balance = _services.Leave.GetBalance(employeeId, _selectedYear);
            _employeeNames.TryGetValue(employeeId, out string name);

            CarriedText = Num(balance.Carried);
            EarnedText = Num(balance.EarnedToDate);
            PendingText = Num(balance.Pending);
            TakenText = Num(balance.Taken);
            AvailableText = Num(balance.Available);
            YearRightText = Num(balance.Entitlement);
            BalanceFormula = string.Format(L("Leave_BalanceFormula"), Num(balance.Carried), Num(balance.Entitlement),
                Num(balance.Taken), Num(balance.Pending), Num(balance.Available));
            UnpaidText = Num(balance.UnpaidDays);
            RecoveryText = Num(balance.RecoveryAvailable);
            HasRecovery = balance.RecoveryEarned > 0m || balance.RecoveryUsed > 0m;
            BalanceCaption = string.Format(L("Leave_BalanceCaption2"), name ?? _selectedRequest?.EmployeeName ?? string.Empty,
                Num(balance.Entitlement), balance.AsOf.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
        }

        private void RaiseActionFlags()
        {
            Raise(nameof(CanSubmit));
            Raise(nameof(CanApprove));
            Raise(nameof(CanReject));
            Raise(nameof(CanReturn));
            Raise(nameof(CanCancel));
            Raise(nameof(CanEdit));
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateCanCreate()
        {
            bool hasCompany = _selectedCompany != null;
            int active = hasCompany ? _services.Employees.GetByCompany(_selectedCompany.Id, false).Count : 0;
            CanCreate = LeaveCreateGate.CanCreate(hasCompany, active);
            string code = LeaveCreateGate.ReasonCode(hasCompany, active);
            CreateHint = string.IsNullOrEmpty(code) ? string.Empty : L(code);
            CommandManager.InvalidateRequerySuggested();
        }

        private void New()
        {
            // The button is disabled with a persistent reason when it cannot act; this stays as a guard.
            if (!CanCreate) { StatusMessage = CreateHint; return; }

            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            ShowEditor(new LeaveEditViewModel(_services, employees, null));
        }

        private void Edit()
        {
            if (_selectedRequest == null) return;
            IReadOnlyList<Employee> employees = _services.Employees.GetByCompany(_selectedCompany.Id, false);
            ShowEditor(new LeaveEditViewModel(_services, employees, _selectedRequest.Request));
        }

        private void ShowEditor(LeaveEditViewModel vm)
        {
            var window = new LeaveEditWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() == true)
            {
                Load();
                StatusMessage = L("Leave_SavedMsg");
            }
        }

        private void Submit()
        {
            if (_selectedRequest == null) return;
            Run(_services.Leave.Submit(_selectedRequest.Id), L("Leave_SubmittedMsg"));
        }

        private void Approve()
        {
            if (_selectedRequest == null) return;
            if (!Dialogs.Confirm(L("Leave_ConfirmApprove"))) return;

            Run(_services.Leave.Approve(_selectedRequest.Id, null),
                L("Leave_ApprovedMsg"));
        }

        private void Reject()
        {
            if (_selectedRequest == null) return;
            // The mandatory motive prompt is itself the confirmation step for a refusal.
            string motif = Dialogs.Prompt(L("Leave_ActReject"), L("Leave_MotifReject"), null, required: true);
            if (motif == null) return;

            Run(_services.Leave.Reject(_selectedRequest.Id, motif), L("Leave_RejectedMsg"));
        }

        private void ReturnToDraft()
        {
            if (_selectedRequest == null) return;
            string motif = Dialogs.Prompt(L("Leave_ActReturn"), L("Leave_MotifReturn"), null, required: false);
            if (motif == null) return; // cancelled

            Run(_services.Leave.ReturnToDraft(_selectedRequest.Id, motif), L("Leave_ReturnedToDraftMsg"));
        }

        private void CancelRequest()
        {
            if (_selectedRequest == null) return;
            string motif = Dialogs.Prompt(L("Leave_ActCancel"), L("Leave_MotifCancel"), null, required: true);
            if (motif == null) return;

            Run(_services.Leave.Cancel(_selectedRequest.Id, motif),
                L("Leave_CancelledMsg"));
        }

        private void Delete()
        {
            if (_selectedRequest == null) return;
            if (!Dialogs.Confirm(L("Leave_ConfirmDelete"))) return;

            Run(_services.Leave.Delete(_selectedRequest.Id), L("Leave_DeletedMsg"));
        }

        private void Run(Result result, string success)
        {
            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                return;
            }

            Load();
            StatusMessage = success;
        }

        private void OpenSettings()
        {
            // Scope the regulatory options to the ACTIVE company (they are per-company). Without a
            // company there is nothing to scope to — the dialog still edits the global fields.
            var vm = new LeaveSettingsViewModel(_services.Leave, _selectedCompany?.Id ?? 0L);
            var window = new LeaveSettingsWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;

            if (window.ShowDialog() == true)
            {
                Load();
                StatusMessage = L("Leave_SettingsSavedMsg");
            }
        }

        private void OpenTypes()
        {
            if (_selectedCompany == null) { Dialogs.Info(L("Leave_NeedCompany")); return; }

            var vm = new LeaveTypesViewModel(_services, _selectedCompany.Id);
            var window = new LeaveTypesWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
            Load(); // configured types may have changed → refresh the badges
        }

        private void OpenHolidays()
        {
            if (_selectedCompany == null) { Dialogs.Info(L("Leave_NeedCompany")); return; }

            var vm = new HolidaysViewModel(_services, _selectedCompany.Id);
            var window = new HolidaysWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
            Load(); // holidays may have changed → refresh
        }

        private void OpenBalances()
        {
            if (_selectedCompany == null)
            {
                Dialogs.Info(L("Common_SelectCompanyFirst"));
                return;
            }

            var vm = new LeaveBalancesViewModel(_services, _selectedCompany, _selectedYear);
            var window = new LeaveBalancesWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        private void OpenAccrual()
        {
            if (_selectedRequest == null) return;
            var vm = new AccrualDetailViewModel(_services, _selectedRequest.Request.EmployeeId, _selectedRequest.EmployeeName, _selectedYear);
            var window = new AccrualDetailWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        private void OpenCalendar()
        {
            if (_selectedCompany == null) { Dialogs.Info(L("Leave_NeedCompany")); return; }
            var vm = new AbsenceCalendarViewModel(_services, _selectedCompany, _selectedYear);
            var window = new AbsenceCalendarWindow { DataContext = vm, Owner = Application.Current.MainWindow };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        private void PrintDecision()
        {
            if (_selectedRequest == null || !_selectedRequest.IsApproved) return;
            LeaveRequest r = _selectedRequest.Request;
            Employee who = _services.Employees.Get(r.EmployeeId);
            var model = new LeaveDecisionModel
            {
                CompanyName = _selectedCompany != null ? _selectedCompany.NameFr : string.Empty,
                CompanyNameAr = _selectedCompany?.NameAr,
                EmployeeNameAr = who == null ? null : (who.LastNameAr + " " + who.FirstNameAr).Trim(),
                EmployeeName = _selectedRequest.EmployeeName,
                TypeLabel = _selectedRequest.TypeLabel,
                PaymentLabel = _selectedRequest.PaymentLabel,
                StartDate = r.StartDate,
                EndDate = r.EndDate,
                Days = r.Days,
                DecisionDate = r.DecidedAtUtc ?? DateTime.Now
            };
            SavePdf(p => Document.Create(new LeaveDecisionDocument(model, Arabic).Compose).GeneratePdf(p), "Decision_conge");
        }

        private void PrintBalanceCert()
        {
            if (_selectedRequest == null) return;
            PrintAttestationFor(_selectedRequest.Request.EmployeeId, DateTime.Today);
        }

        private void PrintBalanceCertLegacy()
        {
            if (_selectedRequest == null) return;
            LeaveBalance b = _services.Leave.GetBalance(_selectedRequest.Request.EmployeeId, _selectedYear);
            var model = new LeaveBalanceCertificateModel
            {
                CompanyName = _selectedCompany != null ? _selectedCompany.NameFr : string.Empty,
                EmployeeName = _selectedRequest.EmployeeName,
                Year = _selectedYear,
                Entitlement = b.Entitlement,
                Taken = b.Taken,
                Pending = b.Pending,
                Available = b.Available
            };
            SavePdf(p => Document.Create(new LeaveBalanceCertificateDocument(model).Compose).GeneratePdf(p), "Attestation_solde");
        }

        private void PrintSettlement()
        {
            if (_selectedRequest == null) return;
            // 0048: the same end-of-service paper as the contract termination, loans included.
            string company = _selectedCompany != null ? _selectedCompany.NameFr : string.Empty;
            OptiPaie.Desktop.Documents.ExitSettlementPrinter.Print(_services, _selectedRequest.Request.EmployeeId, company);
        }

        private void SavePdf(Action<string> generate, string defaultName)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default, Filter = "Document PDF (*.pdf)|*.pdf", FileName = defaultName + ".pdf" };
            if (dialog.ShowDialog() != true) return;

            try
            {
                generate(dialog.FileName);
                try { OptiPaie.Desktop.Common.ShellOpen.Start(dialog.FileName); }
                catch { Dialogs.Info(L("Common_FileSaved") + Environment.NewLine + dialog.FileName); }
            }
            catch (Exception ex)
            {
                _services.Logger?.Error("Impression congé", ex);
                Dialogs.ErrorWithLog("Impossible de générer le PDF. تعذّر إنشاء ملف PDF.", ex);
            }
        }

        private void BuildStatusFilters()
        {
            StatusFilters.Add(new LeaveStatusFilter("all", L("Common_All")));
            StatusFilters.Add(new LeaveStatusFilter("draft", L("Enum_LeaveStatus_Draft")));
            StatusFilters.Add(new LeaveStatusFilter("pending", L("Enum_LeaveStatus_Pending")));
            StatusFilters.Add(new LeaveStatusFilter("approved", L("Enum_LeaveStatus_Approved")));
            StatusFilters.Add(new LeaveStatusFilter("rejected", L("Enum_LeaveStatus_Rejected")));
            StatusFilters.Add(new LeaveStatusFilter("cancelled", L("Enum_LeaveStatus_Cancelled")));
        }

        private void BuildMonthFilters()
        {
            MonthFilters.Add(new MonthFilterOption(0, L("Common_All")));
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            for (int m = 1; m <= 12; m++)
            {
                MonthFilters.Add(new MonthFilterOption(m, OptiPaie.Desktop.Localization.UiMonths.Name(m, fr.DateTimeFormat.GetMonthName(m))));
            }
        }

        private void RebuildEmployeeFilter()
        {
            long previous = _selectedEmployeeFilter?.Id ?? 0;
            EmployeeFilters.Clear();
            EmployeeFilters.Add(new EmployeeFilterOption(0, L("Common_All")));
            foreach (KeyValuePair<long, string> pair in _employeeNames.OrderBy(p => p.Value))
            {
                EmployeeFilters.Add(new EmployeeFilterOption(pair.Key, pair.Value));
            }

            _selectedEmployeeFilter = EmployeeFilters.FirstOrDefault(e => e.Id == previous) ?? EmployeeFilters[0];
            Raise(nameof(SelectedEmployeeFilter));
        }

        private static string L(string key) => TranslationSource.Instance[key];
        // French decimals (« 27,5 »), like every other figure on screen.
        private static string Num(decimal value) => value.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR"));
    }
}
