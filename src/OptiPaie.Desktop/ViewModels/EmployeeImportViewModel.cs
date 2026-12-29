using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Primitives;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Services.ImportExport;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One line of the mapping step: our field (left) ↔ a column from the user's file (right).</summary>
    public sealed class ImportMappingRow : ObservableObject
    {
        private readonly Action _changed;
        private string _selectedHeader;

        public ImportMappingRow(string key, string label, bool required, IReadOnlyList<string> available, string selected, Action changed)
        {
            Key = key; Label = label; Required = required;
            Available = available;
            _selectedHeader = selected;
            _changed = changed;
        }

        public string Key { get; }
        public string Label { get; }
        public bool Required { get; }

        /// <summary>The file's detected headers, plus an empty "(ignore)" entry at the top.</summary>
        public IReadOnlyList<string> Available { get; }

        /// <summary>The chosen source header, or empty to leave the field unmapped.</summary>
        public string SelectedHeader
        {
            get => _selectedHeader;
            set { if (Set(ref _selectedHeader, value)) { Raise(nameof(IsUnmappedRequired)); _changed?.Invoke(); } }
        }

        public bool IsMapped => !string.IsNullOrEmpty(_selectedHeader) && _selectedHeader != Ignore;

        /// <summary>The « leave this field out » choice of the list.</summary>
        public const string Ignore = "—";

        /// <summary>Required but nothing chosen → blocks the import (highlighted in the UI).</summary>
        public bool IsUnmappedRequired => Required && !IsMapped;
    }

    /// <summary>
    /// Import an employee file with column mapping. One screen: map your columns (auto-matched by
    /// name, FR/AR), see the live preview (new / duplicates / errors, each problem located), pick how
    /// to treat duplicates, confirm. Validate-before-write and the atomic all-or-nothing commit are
    /// the service's — unchanged. The last mapping is remembered per company.
    /// </summary>
    public sealed class EmployeeImportViewModel : ObservableObject
    {
        private const string Ignore = ImportMappingRow.Ignore;

        private readonly AppServices _services;
        private readonly long _companyId;
        private readonly string _filePath;
        private readonly ImportTable _table;
        private bool _loading;

        private int _newCount, _dupCount, _errCount, _completedCount;
        private string _status = string.Empty;
        private string _ignoredText = string.Empty;
        private string _calculatedText = string.Empty;

        public EmployeeImportViewModel(AppServices services, long companyId, string filePath, ImportTable table)
        {
            _services = services;
            _companyId = companyId;
            _filePath = filePath;
            _table = table;

            Mapping = new ObservableCollection<ImportMappingRow>();
            Issues = new ObservableCollection<ImportIssue>();
            Duplicates = new ObservableCollection<ImportIssue>();
            ToCreate = new ObservableCollection<ImportIssue>();
            Completed = new ObservableCollection<ImportIssue>();
            ConfirmCommand = new RelayCommand(Confirm);
            CancelCommand = new RelayCommand(() => RequestClose?.Invoke(false));

            BuildMappingRows();
            Recompute();
        }

        public Action<bool> RequestClose { get; set; }

        public ObservableCollection<ImportMappingRow> Mapping { get; }
        /// <summary>Rows with a problem: NOT imported, each with its row, column and reason in plain words.</summary>
        public ObservableCollection<ImportIssue> Issues { get; }

        /// <summary>Rows already present (or repeated in the file): skipped, each with why.</summary>
        public ObservableCollection<ImportIssue> Duplicates { get; }

        /// <summary>The preview proper: the employees that « Importer » will create, row by row (the window said
        /// « regardez l'aperçu » but showed nothing when the file had no problem).</summary>
        public ObservableCollection<ImportIssue> ToCreate { get; }
        public bool HasToCreate => ToCreate.Count > 0;

        /// <summary>1.68.0: the values the import completes by itself (row · column — what was done), to finish in the file.</summary>
        public ObservableCollection<ImportIssue> Completed { get; }
        public bool HasCompleted => Completed.Count > 0;

        /// <summary>1.68.0: « Colonnes calculées par le programme… » - brut, retenue SS, net: read, never stored.</summary>
        public string CalculatedText { get => _calculatedText; private set => Set(ref _calculatedText, value); }
        public bool HasCalculated => !string.IsNullOrEmpty(_calculatedText);

        /// <summary>« Colonnes ignorées : … » — columns of the file that match none of ours.</summary>
        public string IgnoredText { get => _ignoredText; private set => Set(ref _ignoredText, value); }
        public bool HasIgnored => !string.IsNullOrEmpty(_ignoredText);
        public ICommand ConfirmCommand { get; }
        public ICommand CancelCommand { get; }

        public string Title => L("Import_Title");
        public string Subtitle => L("Import_Subtitle");
        public string FileName => System.IO.Path.GetFileName(_filePath);

        // 1.68.0: no « lines to correct » count that stops everything: only the rows without a name are left out.
        public string SummaryText => string.Format(L("Import_Summary2"), _newCount, _dupCount, _completedCount)
            + (_errCount > 0 ? string.Format(L("Import_SummaryNoName"), _errCount) : string.Empty);
        public bool HasErrors => _errCount > 0;
        public bool HasDuplicates => _dupCount > 0;
        public bool HasIssues => Issues.Count > 0;
        public bool HasDuplicateLines => Duplicates.Count > 0;

        /// <summary>Required fields still unmapped — blocks import, named in the warning.</summary>
        public IReadOnlyList<string> UnmappedRequired => Mapping.Where(m => m.IsUnmappedRequired && !TwinMapped(m.Key)).Select(m => m.Label).ToList();

        /// <summary>1.66.1: « Nom » is satisfied by « Nom (arabe) » too (and « Prénom » by « Prénom (arabe) »).</summary>
        private bool TwinMapped(string key)
        {
            string twin = OptiPaie.Services.ImportExport.EmployeeImportColumns.NameTwin(key);
            return twin != null && Mapping.Any(m => m.Key == twin && m.IsMapped);
        }
        public bool HasUnmappedRequired => UnmappedRequired.Count > 0;
        public string UnmappedRequiredText => HasUnmappedRequired
            ? string.Format(L("Import_RequiredMissing"), string.Join(", ", UnmappedRequired)) : string.Empty;

        public string Status { get => _status; private set => Set(ref _status, value); }

        /// <summary>1.68.0: the « Importer » button is NEVER disabled. Whatever the file holds, the press answers with one
        /// sentence when there is nothing to create (name columns not chosen, no new row) instead of a greyed button.</summary>
        public bool CanConfirm => true;

        private void BuildMappingRows()
        {
            var headers = new List<string> { Ignore };
            headers.AddRange(_table.Headers);

            IReadOnlyDictionary<string, string> saved = LoadSavedMapping();

            var rows = new List<ImportMappingRow>();
            foreach (ImportColumn col in _services.EmployeeImportExport.Columns)
            {
                string selected = AutoMatch(col, saved);
                rows.Add(new ImportMappingRow(col.Key, _services.Localization.IsRightToLeft ? col.HeaderAr : col.HeaderFr, col.Required, headers,
                    string.IsNullOrEmpty(selected) ? Ignore : selected, OnMappingChanged));
            }
            // What still needs the user comes first, not under the scroll bar.
            foreach (ImportMappingRow row in rows.OrderByDescending(r => r.IsUnmappedRequired)) Mapping.Add(row);
        }

        private string AutoMatch(ImportColumn col, IReadOnlyDictionary<string, string> saved)
        {
            // 1) a remembered choice from last time (if that header is still in the file)
            if (saved != null && saved.TryGetValue(col.Key, out string s) && _table.Headers.Any(h => Norm(h) == Norm(s)))
                return _table.Headers.First(h => Norm(h) == Norm(s));

            // 2) our own column names (French, Arabic) and the usual names companies give them
            int i = EmployeeImportColumns.FindHeader(col, _table.Headers);
            return i >= 0 ? _table.Headers[i] : string.Empty;
        }

        private static string Norm(string s) => (s ?? string.Empty).Trim().Replace("  ", " ").ToLowerInvariant();

        /// <summary>The services answer « français / العربية »: shows only the program's language.</summary>
        private string OneLanguage(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            for (int i = text.IndexOf(" / ", StringComparison.Ordinal); i >= 0; i = text.IndexOf(" / ", i + 3, StringComparison.Ordinal))
            {
                if (i + 3 < text.Length && text[i + 3] >= '؀' && text[i + 3] <= 'ۿ')
                    return _services.Localization.IsRightToLeft ? text.Substring(i + 3) : text.Substring(0, i);
            }
            return text;
        }

        private void OnMappingChanged()
        {
            if (_loading) return;
            Recompute();
        }

        private IReadOnlyDictionary<string, string> CurrentMapping()
        {
            var map = new Dictionary<string, string>();
            foreach (ImportMappingRow row in Mapping)
                map[row.Key] = row.IsMapped ? row.SelectedHeader : string.Empty; // blank = the user left it out
            return map;
        }

        private void Recompute()
        {
            _loading = true;
            try
            {
                ImportPreview preview = _services.EmployeeImportExport.BuildPreview(_companyId, _table, CurrentMapping());
                _newCount = preview.NewCount;
                _dupCount = preview.DuplicateCount;
                _errCount = preview.ErrorCount;
                _completedCount = preview.CompletedCount;

                Issues.Clear();
                foreach (ImportIssue i in preview.Issues.Take(300)) Issues.Add(new ImportIssue(i.RowNumber, OneLanguage(i.Column), OneLanguage(i.Message)));
                Duplicates.Clear();
                foreach (ImportRowPreview r in preview.Rows.Where(x => x.Status == ImportRowStatus.Duplicate).Take(300))
                    Duplicates.Add(new ImportIssue(r.RowNumber, r.DisplayName, OneLanguage(r.Note)));
                ToCreate.Clear();
                foreach (ImportRowPreview r in preview.Rows.Where(x => x.Status == ImportRowStatus.New).Take(300))
                    ToCreate.Add(new ImportIssue(r.RowNumber, r.DisplayName, string.Empty));
                Completed.Clear();
                foreach (ImportRowPreview r in preview.Rows.Where(x => x.Status == ImportRowStatus.New))
                    foreach (ImportIssue n in r.Notes)
                    {
                        if (Completed.Count >= 500) break;
                        Completed.Add(new ImportIssue(n.RowNumber, OneLanguage(n.Column), OneLanguage(n.Message)));
                    }
                IgnoredText = preview.IgnoredColumns.Count > 0
                    ? string.Format(L("Import_IgnoredColumns"), string.Join(", ", preview.IgnoredColumns)) : string.Empty;
                CalculatedText = preview.CalculatedColumns.Count > 0
                    ? string.Format(L("Import_CalculatedColumns"), string.Join(", ", preview.CalculatedColumns)) : string.Empty;

                RaiseAll();
            }
            finally { _loading = false; }
        }

        private void Confirm()
        {
            // 1.68.0: the button is always there; what cannot be done is said in one sentence after the press.
            if (_table.Rows.All(r => r == null || r.All(string.IsNullOrWhiteSpace)))
            {
                Dialogs.Info(L("Import_FileEmpty"));
                return;
            }
            if (HasUnmappedRequired)
            {
                Dialogs.Info(L("Import_ChooseNames"));
                return;
            }
            if (_newCount == 0)
            {
                Dialogs.Info(string.Format(L("Import_NothingToCreate"), _dupCount, _errCount));
                return;
            }

            // Duplicates are always skipped (never written twice): one button, no second question.
            Result<ImportSummary> result = _services.EmployeeImportExport.Commit(
                _companyId, _table, CurrentMapping(), DuplicateResolution.SkipDuplicates, FileName);

            if (result.IsFailure)
            {
                Dialogs.Error(OneLanguage(result.Error));
                return;
            }

            SaveMapping();
            ImportSummary s = result.Value;
            int completed = s.Rows.Where(r => r.Status == ImportRowStatus.New).Sum(r => r.Notes.Count);
            string done = string.Format(L("Import_Done2"), s.Created, s.ActiveContracts, completed, s.OpeningBalances,
                s.SkippedDuplicates, s.NotImported);
            if (Dialogs.Ask(done + "\n\n" + L("Import_ReportAsk"), L("Import_ReportSave"), L("Import_ReportSkip")))
            {
                SaveReport(done, s);
            }
            RequestClose?.Invoke(true);
        }

        /// <summary>1.68.0: the report as a text file the customer keeps: each employee created with the values to finish
        /// beneath it, then the rows already present and the rows left out - by row number, in the program's language.</summary>
        public IReadOnlyList<string> ReportLines(string done, ImportSummary s)
        {
            var lines = new List<string>
            {
                L("Import_ReportTitle") + " — " + FileName + " — " + DateTime.Now.ToString("dd/MM/yyyy HH:mm"),
                done,
                string.Empty,
                L("Import_ReportCreated")
            };
            foreach (ImportRowPreview r in s.Rows.Where(x => x.Status == ImportRowStatus.New))
            {
                lines.Add(L("Import_RowWord") + " " + r.RowNumber + " · " + r.DisplayName
                    + (r.Notes.Count == 0 ? " — " + L("Import_ReportNothingToFinish") : string.Empty));
                foreach (ImportIssue n in r.Notes) lines.Add("    " + OneLanguage(n.Column) + " — " + OneLanguage(n.Message));
            }
            List<ImportRowPreview> dups = s.Rows.Where(x => x.Status == ImportRowStatus.Duplicate).ToList();
            if (dups.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add(L("Import_ReportDuplicates"));
                foreach (ImportRowPreview r in dups) lines.Add(L("Import_RowWord") + " " + r.RowNumber + " · " + r.DisplayName + " — " + OneLanguage(r.Note));
            }
            List<ImportRowPreview> left = s.Rows.Where(x => x.Status == ImportRowStatus.Error).ToList();
            if (left.Count > 0)
            {
                lines.Add(string.Empty);
                lines.Add(L("Import_ReportNotImported"));
                foreach (ImportRowPreview r in left)
                    foreach (ImportIssue i in r.Issues) lines.Add(L("Import_RowWord") + " " + r.RowNumber + " · " + OneLanguage(i.Column) + " — " + OneLanguage(i.Message));
            }
            return lines;
        }

        private void SaveReport(string done, ImportSummary s)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Texte (*.txt)|*.txt",
                FileName = "rapport-import-employes-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + ".txt"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                System.IO.File.WriteAllLines(dlg.FileName, ReportLines(done, s), new System.Text.UTF8Encoding(true));
                Dialogs.Info(L("Import_ReportSaved") + "\n" + dlg.FileName);
            }
            catch (Exception ex) { Dialogs.ErrorWithLog(L("Employees_IoError"), ex); }
        }

        // -- per-company remembered mapping (settings, no migration) --
        private string MapKey => "EmployeeImport.Mapping." + _companyId;

        private IReadOnlyDictionary<string, string> LoadSavedMapping()
        {
            var map = new Dictionary<string, string>();
            try
            {
                string raw = _services.Settings.Get(MapKey, string.Empty);
                foreach (string line in (raw ?? string.Empty).Split('\n'))
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0) map[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
            }
            catch { /* best-effort */ }
            return map;
        }

        private void SaveMapping()
        {
            try
            {
                string serialized = string.Join("\n", CurrentMapping().Where(kv => kv.Value.Length > 0).Select(kv => kv.Key + "=" + kv.Value));
                _services.Settings.Set(MapKey, serialized);
            }
            catch { /* best-effort */ }
        }

        private void RaiseAll()
        {
            Raise(nameof(SummaryText)); Raise(nameof(HasErrors)); Raise(nameof(HasDuplicates)); Raise(nameof(HasIssues));
            Raise(nameof(HasDuplicateLines)); Raise(nameof(HasIgnored)); Raise(nameof(HasToCreate));
            Raise(nameof(HasCompleted)); Raise(nameof(HasCalculated));
            Raise(nameof(UnmappedRequired)); Raise(nameof(HasUnmappedRequired)); Raise(nameof(UnmappedRequiredText));
            Raise(nameof(CanConfirm));
        }

        private string L(string key) => _services.Localization.GetString(key);
    }
}
