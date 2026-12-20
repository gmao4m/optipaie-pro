using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One employee in the bin.</summary>
    public sealed class EmployeeBinRow
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        public EmployeeBinRow(EmployeeBinEntry e) { Entry = e; }
        public EmployeeBinEntry Entry { get; }
        public string Name => Entry.Name;
        public string Counts => Entry.Owned == null ? string.Empty : EmployeeActions.Counts(new[] { Entry.Owned });

        public string DeletedOn
        {
            get
            {
                string on = string.Format(Fr, L("Bin_DeletedOn"), Utc.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Fr));
                return string.IsNullOrWhiteSpace(Entry.DeletedBy) ? on : on + " · " + Entry.DeletedBy;
            }
        }

        public string DaysLeft => EmployeeActions.Plural(L("Bin_DaysLeft"),
            Math.Max(1, OptiPaie.Services.EmployeeService.BinDays - (int)(DateTime.UtcNow - Utc).TotalDays));

        private DateTime Utc => DateTime.SpecifyKind(Entry.DeletedAtUtc, DateTimeKind.Utc);
        private static string L(string key) => TranslationSource.Instance[key];
    }

    /// <summary>1.67.0 « Corbeille »: the employees erased in the last 30 days, to put back with everything they had.</summary>
    public sealed class EmployeeBinViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly long _companyId;
        private string _message;

        public EmployeeBinViewModel(AppServices services, long companyId)
        {
            _services = services;
            _companyId = companyId;
            RestoreCommand = new RelayCommand(p => Restore(p as EmployeeBinRow));
            PurgeCommand = new RelayCommand(p => Purge(p as EmployeeBinRow));
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
            Load();
        }

        public ObservableCollection<EmployeeBinRow> Rows { get; } = new ObservableCollection<EmployeeBinRow>();
        public bool IsEmpty => Rows.Count == 0;

        /// <summary>An online user's PC keeps no bin: the administrator's PC does.</summary>
        public bool IsOnline => OptiPaie.Core.Online.SectionGuard.OnlineCopy;
        public string EmptyText => L(IsOnline ? "Bin_Online" : "Bin_Empty");
        public string Message { get => _message; private set { if (Set(ref _message, value)) Raise(nameof(HasMessage)); } }
        public bool HasMessage => !string.IsNullOrEmpty(_message);
        public Action RequestClose { get; set; }
        public ICommand RestoreCommand { get; }
        public ICommand PurgeCommand { get; }
        public ICommand CloseCommand { get; }

        private void Load()
        {
            Rows.Clear();
            if (!IsOnline) foreach (EmployeeBinEntry e in _services.Employees.GetBin(_companyId)) Rows.Add(new EmployeeBinRow(e));
            Raise(nameof(IsEmpty));
        }

        private void Restore(EmployeeBinRow row)
        {
            if (row == null) return;
            Result r = _services.Employees.RestoreFromBin(row.Entry.Id);
            if (r.IsFailure) { Dialogs.Error(r.Error); Load(); return; }
            Message = string.Format(L(row.Entry.Owned?.PaidMonths.Count > 0 ? "Bin_Restored_Paid" : "Bin_Restored"), row.Name);
            Load();
        }

        private void Purge(EmployeeBinRow row)
        {
            if (row == null || !Dialogs.AskDanger(string.Format(L("Bin_PurgeAsk"), row.Name), L("Bin_Purge"), L("Common_Cancel"))) return;
            _services.Employees.DeleteFromBin(row.Entry.Id);
            Message = null;
            Load();
        }

        private static string L(string key) => TranslationSource.Instance[key];
    }
}
