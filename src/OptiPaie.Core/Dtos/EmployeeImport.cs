using System.Collections.Generic;

namespace OptiPaie.Core.Dtos
{
    /// <summary>File format for employee import/export.</summary>
    public enum ImportFileFormat
    {
        Xlsx = 1,
        Csv = 2
    }

    /// <summary>What to do when the file contains an employee that already exists (or repeats within the file).</summary>
    public enum DuplicateResolution
    {
        /// <summary>Import the new employees, skip the duplicates.</summary>
        SkipDuplicates = 1,

        /// <summary>Write nothing; let the user fix the file first.</summary>
        Stop = 2
    }

    /// <summary>Per-row outcome after validation.</summary>
    public enum ImportRowStatus
    {
        /// <summary>A new, valid employee that will be created.</summary>
        New = 1,

        /// <summary>Matches an existing employee (or an earlier row): handled per <see cref="DuplicateResolution"/>.</summary>
        Duplicate = 2,

        /// <summary>Has one or more problems: NOT imported, listed with its reason in plain words.
        /// The other rows still import; the user fixes the file and imports it again (no duplicates).</summary>
        Error = 3
    }

    /// <summary>One importable/exportable employee column (field + bilingual header + the kind of value).</summary>
    public sealed class ImportColumn
    {
        public ImportColumn(string key, string headerFr, string headerAr, bool required, string example)
        {
            Key = key; HeaderFr = headerFr; HeaderAr = headerAr; Required = required; Example = example;
        }

        public string Key { get; }
        public string HeaderFr { get; }
        public string HeaderAr { get; }
        public bool Required { get; }
        public string Example { get; }

        /// <summary>The bilingual header written to the template/export, e.g. "Nom / اللقب".</summary>
        public string Header => HeaderFr + " / " + HeaderAr;
    }

    /// <summary>A raw, parsed table (a header row + data rows of strings) read from xlsx/csv.</summary>
    public sealed class ImportTable
    {
        public ImportTable(IReadOnlyList<string> headers, IReadOnlyList<IReadOnlyList<string>> rows)
        {
            Headers = headers ?? new List<string>();
            Rows = rows ?? new List<IReadOnlyList<string>>();
        }

        public IReadOnlyList<string> Headers { get; }
        public IReadOnlyList<IReadOnlyList<string>> Rows { get; }

        /// <summary>1.68.0: the cells Excel stored as a NUMBER (row index in <see cref="Rows"/>, column index). An
        /// identifier stored as a number may have lost its leading zeros in Excel itself: the import says so.</summary>
        public ISet<(int Row, int Column)> NumberCells { get; } = new HashSet<(int Row, int Column)>();
    }

    /// <summary>One problem found in a row, located to a column, with a bilingual message.</summary>
    public sealed class ImportIssue
    {
        public ImportIssue(int rowNumber, string column, string message)
        {
            RowNumber = rowNumber; Column = column; Message = message;
        }

        /// <summary>1-based row number as the user sees it in the file (header is row 1; first data row is 2).</summary>
        public int RowNumber { get; }
        public string Column { get; }
        public string Message { get; }
    }

    /// <summary>One previewed row: its status, a display name, and any issues.</summary>
    public sealed class ImportRowPreview
    {
        public ImportRowPreview(int rowNumber, string displayName, ImportRowStatus status, IReadOnlyList<ImportIssue> issues, string note = null,
            IReadOnlyList<ImportIssue> notes = null)
        {
            RowNumber = rowNumber; DisplayName = displayName; Status = status; Issues = issues ?? new List<ImportIssue>(); Note = note;
            Notes = notes ?? new List<ImportIssue>();
        }

        /// <summary>1.68.0: values the import completed by itself (empty, unreadable, converted, left out). They never stop
        /// the row: the employee is created and these are listed so they can be finished in his file.</summary>
        public IReadOnlyList<ImportIssue> Notes { get; }

        /// <summary>For a duplicate: why, in plain words (« déjà présent : même N° de sécurité sociale »).</summary>
        public string Note { get; }

        public int RowNumber { get; }
        public string DisplayName { get; }
        public ImportRowStatus Status { get; }
        public IReadOnlyList<ImportIssue> Issues { get; }
    }

    /// <summary>The full dry-run result shown before anything is written.</summary>
    public sealed class ImportPreview
    {
        public ImportPreview(
            IReadOnlyList<ImportRowPreview> rows,
            IReadOnlyList<ImportIssue> issues,
            IReadOnlyList<string> missingColumns,
            IReadOnlyList<string> ignoredColumns = null,
            IReadOnlyList<string> calculatedColumns = null)
        {
            Rows = rows ?? new List<ImportRowPreview>();
            Issues = issues ?? new List<ImportIssue>();
            MissingColumns = missingColumns ?? new List<string>();
            IgnoredColumns = ignoredColumns ?? new List<string>();
            CalculatedColumns = calculatedColumns ?? new List<string>();
        }

        /// <summary>1.68.0: columns of the file that the program computes itself (brut, retenue SS, net…): read and
        /// not stored, because a stored total that disagrees with the computation would corrupt a payslip.</summary>
        public IReadOnlyList<string> CalculatedColumns { get; }

        /// <summary>1.68.0: every value completed by the import, on the rows it will create.</summary>
        public int CompletedCount
        {
            get
            {
                int n = 0;
                foreach (ImportRowPreview r in Rows) if (r.Status == ImportRowStatus.New) n += r.Notes.Count;
                return n;
            }
        }

        /// <summary>Columns of the user's file that match none of ours: read, then ignored (never an error).</summary>
        public IReadOnlyList<string> IgnoredColumns { get; }

        public IReadOnlyList<ImportRowPreview> Rows { get; }

        /// <summary>Every per-row issue, flattened (row + column + message).</summary>
        public IReadOnlyList<ImportIssue> Issues { get; }

        /// <summary>Required columns that could not be found/mapped in the file.</summary>
        public IReadOnlyList<string> MissingColumns { get; }

        public int TotalRows => Rows.Count;
        public int NewCount => Count(ImportRowStatus.New);
        public int DuplicateCount => Count(ImportRowStatus.Duplicate);
        public int ErrorCount => Count(ImportRowStatus.Error);

        /// <summary>True when the import can proceed: required columns resolved and at least one new
        /// employee to create. Rows with a problem do not block it: they are skipped and listed.</summary>
        public bool CanImport => MissingColumns.Count == 0 && NewCount > 0;

        private int Count(ImportRowStatus s)
        {
            int n = 0;
            foreach (ImportRowPreview r in Rows) if (r.Status == s) n++;
            return n;
        }
    }

    /// <summary>What a committed import actually did.</summary>
    public sealed class ImportSummary
    {
        public ImportSummary(int created, int skippedDuplicates)
        {
            Created = created; SkippedDuplicates = skippedDuplicates;
        }

        public int Created { get; }
        public int SkippedDuplicates { get; }

        /// <summary>Rows with a problem, listed in the preview and left out.</summary>
        public int NotImported { get; set; }

        /// <summary>Employees created with an ACTIVE contract (paid from their first month).</summary>
        public int ActiveContracts { get; set; }

        /// <summary>Opening leave balances written from the file.</summary>
        public int OpeningBalances { get; set; }

        /// <summary>1.68.0: what each row became (created with the values the import completed, already present, or
        /// left out for want of a name) - the report the customer can read and keep.</summary>
        public IReadOnlyList<ImportRowPreview> Rows { get; set; } = new List<ImportRowPreview>();
    }
}
