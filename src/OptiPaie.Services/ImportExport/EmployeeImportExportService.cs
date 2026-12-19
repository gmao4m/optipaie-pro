using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services.ImportExport
{
    /// <summary>
    /// Imports/exports employees for the ACTIVE company. See <see cref="IEmployeeImportExportService"/>.
    /// The validation/duplicate/commit pipeline is format-agnostic (works on an <see cref="ImportTable"/>),
    /// so it is fully unit-tested via CSV with no Excel dependency; xlsx is a thin ClosedXML adapter.
    /// </summary>
    public sealed class EmployeeImportExportService : IEmployeeImportExportService
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IValidator<Employee> _validator;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public EmployeeImportExportService(IUnitOfWorkFactory unitOfWorkFactory, IValidator<Employee> validator, OptiPaie.Core.Security.IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _validator = Guard.AgainstNull(validator, nameof(validator));
            _access = access;
        }

        /// <summary>Audit sink (records who/when/how-many/which-file). Best-effort; wired by composition.</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        /// <summary>1.63.0: where employees « sans contrat » appear (Paramètres → Employés sans contrat).</summary>
        public WithoutContractRules Rules { get; set; } = WithoutContractRules.Defaults;

        /// <summary>1.63.0: the last column of the export (not an import column: a re-import names it and leaves it aside).</summary>
        public const string KindHeader = "Avec ou sans contrat / بعقد أو بدون عقد";
        public const string KindWith = "Avec contrat";
        public const string KindWithout = "Sans contrat";

        public IReadOnlyList<ImportColumn> Columns => EmployeeImportColumns.All;

        // ------------------------------------------------------------------ template / export

        public void WriteTemplate(string path, ImportFileFormat format)
        {
            var rows = new List<IReadOnlyList<string>>
            {
                EmployeeImportColumns.All.Select(c => c.Example).ToList()
            };
            Write(path, format, new ImportTable(HeaderRow(), rows));
        }

        public void Export(long companyId, string path, ImportFileFormat format)
        {
            // Salary is the ONE door-independent gate: an export produced by a role without
            // ViewSalary carries the masked placeholder in the « Salaire de base » column, never
            // the figure. Every other column is unchanged.
            bool showSalary = OptiPaie.Core.Security.SalaryVisibility.CanSee(_access);

            var rows = new List<IReadOnlyList<string>>();
            bool keepWithout = (Rules ?? WithoutContractRules.Defaults).InExport;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                foreach (Employee e in uow.Employees.GetByCompany(companyId, includeInactive: true))
                {
                    // 1.63.0: his kind « now », in the last column; left out entirely when the setting says so.
                    bool without = WithoutContractRules.IsWithoutContractNow(uow.Employees.GetContractKinds(e.Id), e);
                    if (without && !keepWithout) continue;

                    // The CDD end date lives on the contract: export it so the file re-imports as is.
                    DateTime? end = uow.Contracts.GetByEmployee(e.Id)
                        .Where(k => k.Status == ContractStatus.Active).Select(k => k.EndDate).FirstOrDefault();
                    List<string> row = EmployeeImportColumns.All.Select(c =>
                        c.Key == EmployeeImportColumns.BaseSalary && !showSalary
                            ? OptiPaie.Core.Security.SalaryVisibility.Masked
                            : c.Key == EmployeeImportColumns.ContractEnd
                                ? (end.HasValue ? end.Value.ToString("yyyy-MM-dd", Inv) : string.Empty)
                                : EmployeeImportColumns.Cell(e, c.Key) ?? string.Empty).ToList();
                    row.Add(without ? KindWithout : KindWith);
                    rows.Add(row);
                }
            }
            List<string> header = HeaderRow();
            header.Add(KindHeader);
            Write(path, format, new ImportTable(header, rows));
        }

        private static List<string> HeaderRow() => EmployeeImportColumns.All.Select(c => c.Header).ToList();

        // ------------------------------------------------------------------ read

        public ImportTable Read(string path) => ReadFile(path);

        /// <summary>The same reader without a service instance (1.57.0: the fingerprint-file import reuses it).</summary>
        /// <param name="keepTime">Excel date cells keep their time of day (punch times). Off for the employee import.</param>
        public static ImportTable ReadFile(string path, bool keepTime = false)
        {
            Guard.AgainstNull(path, nameof(path));
            return IsCsv(path) ? ReadCsv(path) : ReadXlsx(path, keepTime);
        }

        private static bool IsCsv(string path) =>
            path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

        private static void Write(string path, ImportFileFormat format, ImportTable table)
        {
            if (format == ImportFileFormat.Csv) WriteCsv(path, table);
            else WriteXlsx(path, table);
        }

        // ------------------------------------------------------------------ preview

        /// <summary>One file row once read: the employee it would create, its extras, problems and status.</summary>
        private sealed class ParsedRow
        {
            public int RowNumber;
            public Employee Employee;
            public ImportExtras Extras;
            public List<ImportIssue> Issues;
            public ImportRowStatus Status;
            public string Note;
        }

        public ImportPreview BuildPreview(long companyId, ImportTable table, IReadOnlyDictionary<string, string> mapping)
        {
            Guard.AgainstNull(table, nameof(table));
            List<string> missing;
            List<string> ignored;
            List<ParsedRow> parsed = Parse(companyId, table, mapping, out missing, out ignored);

            var rowPreviews = new List<ImportRowPreview>();
            var allIssues = new List<ImportIssue>();
            foreach (ParsedRow p in parsed)
            {
                allIssues.AddRange(p.Issues);
                rowPreviews.Add(new ImportRowPreview(p.RowNumber,
                    (p.Employee.LastNameFr + " " + p.Employee.FirstNameFr).Trim(), p.Status, p.Issues, p.Note));
            }
            return new ImportPreview(rowPreviews, allIssues, missing, ignored);
        }

        /// <summary>
        /// The ONE reading of the file, shared by the preview and the commit so the commit writes exactly
        /// what the preview showed. A row is a duplicate when its social-security number is already known
        /// (in the company or earlier in the file); failing that, when the same name with the same hire
        /// date is. Columns of the file that match none of ours are ignored and named.
        /// </summary>
        private List<ParsedRow> Parse(long companyId, ImportTable table, IReadOnlyDictionary<string, string> mapping,
            out List<string> missing, out List<string> ignored)
        {
            var index = new Dictionary<string, int>();
            missing = new List<string>();
            foreach (ImportColumn col in EmployeeImportColumns.All)
            {
                int i = ResolveColumn(col, table.Headers, mapping);
                if (i >= 0) index[col.Key] = i;
                else if (col.Required) missing.Add(col.Header);
            }
            var used = new HashSet<int>(index.Values);
            ignored = new List<string>();
            for (int h = 0; h < table.Headers.Count; h++)
            {
                if (!used.Contains(h) && !string.IsNullOrWhiteSpace(table.Headers[h])) ignored.Add(table.Headers[h].Trim());
            }

            var rows = new List<ParsedRow>();
            if (missing.Count > 0) return rows; // can't meaningfully read rows without the required columns

            Known known = LoadKnown(companyId);
            var fileNss = new Dictionary<string, int>(StringComparer.Ordinal);
            var filePerson = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int r = 0; r < table.Rows.Count; r++)
            {
                int rowNumber = r + 2; // header is row 1
                IReadOnlyList<string> cells = table.Rows[r];
                if (IsBlankRow(cells)) continue; // tolerate trailing/blank lines

                var issues = new List<ImportIssue>();
                var e = new Employee { CompanyId = companyId, IsActive = true };
                var x = new ImportExtras();
                foreach (ImportColumn col in EmployeeImportColumns.All)
                {
                    string raw = index.TryGetValue(col.Key, out int ci) && ci < cells.Count ? cells[ci] : string.Empty;
                    if (EmployeeImportColumns.IsExtra(col.Key)) EmployeeImportColumns.ApplyExtra(x, col.Key, raw, rowNumber, col.Header, issues);
                    else EmployeeImportColumns.Apply(e, col.Key, raw, rowNumber, col.Header, issues);
                }

                // Same rules as manual entry — nothing stricter.
                // A cell already reported as unreadable is not reported a second time as « obligatoire ».
                foreach (ValidationMessage m in _validator.Validate(e).Errors)
                {
                    string column = ColumnHeaderFor(m.MemberName);
                    if (issues.Any(i => i.Column == column)) continue;
                    issues.Add(new ImportIssue(rowNumber, column, BilingualValidation(m)));
                }
                if (e.FrenchNameIsArabic())
                {
                    issues.Add(new ImportIssue(rowNumber, EmployeeImportColumns.ByKey(EmployeeImportColumns.LastNameFr).Header, EmployeeCreation.FrenchNameNeeded));
                }
                bool stillEmployed = e.IsActive && !e.ExitDate.HasValue;
                if (stillEmployed && e.ContractType == Core.Enums.ContractType.Cdd && !x.ContractEnd.HasValue)
                {
                    issues.Add(new ImportIssue(rowNumber, EmployeeImportColumns.ByKey(EmployeeImportColumns.ContractEnd).Header,
                        "Fin de contrat manquante : elle est obligatoire pour un CDD / تاريخ نهاية العقد ناقص: إجباري لعقد محدد المدة"));
                }
                if (x.ContractEnd.HasValue && e.HireDate != default(DateTime) && x.ContractEnd.Value < e.HireDate.Date)
                {
                    issues.Add(new ImportIssue(rowNumber, EmployeeImportColumns.ByKey(EmployeeImportColumns.ContractEnd).Header,
                        "La fin de contrat précède la date de recrutement / نهاية العقد قبل تاريخ التوظيف"));
                }
                if (x.OpeningDays.HasValue)
                {
                    DateTime asOf = (x.OpeningAsOf ?? DateTime.Today).Date;
                    if (e.HireDate != default(DateTime) && asOf < e.HireDate.Date)
                    {
                        issues.Add(new ImportIssue(rowNumber, EmployeeImportColumns.ByKey(EmployeeImportColumns.OpeningLeaveAsOf).Header,
                            "Le solde de congé est daté d'avant le recrutement / تاريخ رصيد العطلة قبل تاريخ التوظيف"));
                    }
                }

                var p = new ParsedRow { RowNumber = rowNumber, Employee = e, Extras = x, Issues = issues };
                string nss = NssDigits(e);
                string person = PersonKey(e);
                if (issues.Count > 0)
                {
                    p.Status = ImportRowStatus.Error;
                }
                else if (nss.Length > 0 && known.Nss.TryGetValue(nss, out string whoN))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent : " + whoN + " (même N° de sécurité sociale) / موجود مسبقًا (نفس رقم الضمان الاجتماعي)";
                }
                else if (nss.Length > 0 && fileNss.TryGetValue(nss, out int firstN))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même N° de sécurité sociale que la ligne " + firstN + " / نفس رقم الضمان الاجتماعي للسطر " + firstN;
                }
                else if (person != null && known.Person.TryGetValue(person, out string whoP))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent : " + whoP + " (même nom, même date de recrutement) / موجود مسبقًا (نفس الاسم ونفس تاريخ التوظيف)";
                }
                else if (person != null && filePerson.TryGetValue(person, out int firstP))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même nom et même date de recrutement que la ligne " + firstP + " / نفس الاسم ونفس تاريخ التوظيف للسطر " + firstP;
                }
                else
                {
                    p.Status = ImportRowStatus.New;
                    if (nss.Length > 0) fileNss[nss] = rowNumber;
                    if (person != null) filePerson[person] = rowNumber;
                }
                rows.Add(p);
            }
            return rows;
        }

        // ------------------------------------------------------------------ commit (atomic)

        public Result<ImportSummary> Commit(long companyId, ImportTable table, IReadOnlyDictionary<string, string> mapping,
            DuplicateResolution resolution, string fileName)
        {
            // A bulk import creates many employees in one action: check the permission ONCE, before
            // anything is read or written, so an unauthorized import writes nothing at all.
            OptiPaie.Core.Security.AccessPolicy.Require(_access, OptiPaie.Core.Security.Permission.EditEmployees);
            Guard.AgainstNull(table, nameof(table));

            // Re-read exactly what the preview showed.
            List<string> missing;
            List<string> ignored;
            List<ParsedRow> parsed = Parse(companyId, table, mapping, out missing, out ignored);
            if (missing.Count > 0)
            {
                return Result.Fail<ImportSummary>(
                    "Colonnes obligatoires manquantes : " + string.Join(", ", missing) +
                    " / أعمدة إلزامية ناقصة.", "Import_MissingColumns");
            }
            int duplicates = parsed.Count(p => p.Status == ImportRowStatus.Duplicate);
            int errors = parsed.Count(p => p.Status == ImportRowStatus.Error);
            if (resolution == DuplicateResolution.Stop && duplicates > 0)
            {
                return Result.Fail<ImportSummary>(
                    "Le fichier contient " + duplicates + " doublon(s) — importation arrêtée. " +
                    "الملف يحتوي على تكرارات — تم إيقاف الاستيراد.", "Import_HasDuplicates");
            }
            List<ParsedRow> toCreate = parsed.Where(p => p.Status == ImportRowStatus.New).ToList();
            if (toCreate.Count == 0 && duplicates == 0)
            {
                return errors > 0
                    ? Result.Fail<ImportSummary>(
                        "Aucune ligne importable : " + errors + " ligne(s) à corriger — rien n'a été importé. " +
                        "لا يوجد سطر قابل للاستيراد — لم يتم استيراد أي شيء.", "Import_HasErrors")
                    : Result.Fail<ImportSummary>("Aucun employé à importer. / لا يوجد موظف للاستيراد.", "Import_Nothing");
            }

            int created = 0, contracts = 0, openings = 0;
            var journal = new DeferredAuditSink(Audit); // written after the commit, never inside it
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Companies.ExistsById(companyId))
                {
                    return Result.Fail<ImportSummary>("Entreprise introuvable.", ErrorCodes.EmployeeCompanyNotFound);
                }

                uow.BeginTransaction();
                try
                {
                    foreach (ParsedRow p in toCreate)
                    {
                        Employee e = p.Employee;
                        e.CompanyId = companyId; // forced to the active company — never from the file
                        Result<long> inserted = EmployeeCreation.InsertValidated(uow, e, _validator, journal);
                        if (inserted.IsFailure)
                        {
                            uow.Rollback();
                            return Result.Fail<ImportSummary>("Ligne " + p.RowNumber + " : " + inserted.Error, inserted.ErrorCode);
                        }

                        // Someone still employed gets an ACTIVE contract (paid from the first month, no second
                        // screen); a leaver imported for the record keeps a draft, exactly as before.
                        bool stillEmployed = e.IsActive && !e.ExitDate.HasValue;
                        Result<long> contract = EmployeeCreation.InsertContract(uow, inserted.Value, e, p.Extras.ContractEnd, active: stillEmployed, audit: journal);
                        if (contract.IsFailure)
                        {
                            uow.Rollback();
                            return Result.Fail<ImportSummary>("Ligne " + p.RowNumber + " : " + contract.Error, contract.ErrorCode);
                        }
                        if (stillEmployed) contracts++;

                        if (p.Extras.OpeningDays.HasValue)
                        {
                            uow.LeaveExtras.UpsertOpening(new LeaveOpeningBalance
                            {
                                EmployeeId = inserted.Value,
                                AsOfDate = (p.Extras.OpeningAsOf ?? DateTime.Today).Date,
                                Days = p.Extras.OpeningDays
                            });
                            openings++;
                        }
                        created++;
                    }

                    uow.Commit();
                }
                catch (Exception)
                {
                    uow.Rollback();
                    return Result.Fail<ImportSummary>("Erreur lors de l'importation — rien n'a été écrit. / خطأ أثناء الاستيراد.", "Import_Failed");
                }
            }

            journal.Flush();
            Audit.Record("EmployeeImport", companyId, AuditAction.Created,
                "Import de " + created + " employé(s)" + (duplicates > 0 ? " (" + duplicates + " doublon(s) ignoré(s))" : "") +
                (errors > 0 ? " (" + errors + " ligne(s) à corriger non importée(s))" : "") +
                (openings > 0 ? " (" + openings + " solde(s) de congé)" : "") +
                " depuis « " + (fileName ?? "?") + " »",
                null, created.ToString(Inv));

            return Result.Ok(new ImportSummary(created, duplicates) { NotImported = errors, ActiveContracts = contracts, OpeningBalances = openings });
        }

        // ------------------------------------------------------------------ helpers

        private sealed class Known
        {
            public readonly Dictionary<string, string> Nss = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Person = new Dictionary<string, string>(StringComparer.Ordinal);
        }

        private Known LoadKnown(long companyId)
        {
            var k = new Known();
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                foreach (Employee e in uow.Employees.GetByCompany(companyId, includeInactive: true))
                {
                    string who = (e.LastNameFr + " " + e.FirstNameFr).Trim();
                    string nss = NssDigits(e);
                    if (nss.Length > 0 && !k.Nss.ContainsKey(nss)) k.Nss[nss] = who;
                    string person = PersonKey(e);
                    if (person != null && !k.Person.ContainsKey(person)) k.Person[person] = who;
                }
            }
            return k;
        }

        private static string NssDigits(Employee e) => new string((e.Nss ?? string.Empty).Where(char.IsDigit).ToArray());

        /// <summary>Same person = same last name + first name + hire date (case- and space-insensitive).</summary>
        private static string PersonKey(Employee e)
        {
            string last = Squash(e.LastNameFr), first = Squash(e.FirstNameFr);
            if (last.Length == 0 || e.HireDate == default(DateTime)) return null;
            return last + "|" + first + "|" + e.HireDate.ToString("yyyy-MM-dd", Inv);
        }

        private static string Squash(string s) =>
            string.Join(" ", (s ?? string.Empty).Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));

        private static int ResolveColumn(ImportColumn col, IReadOnlyList<string> headers, IReadOnlyDictionary<string, string> mapping)
        {
            // A field present in the mapping is the user's explicit choice; blank = « ignore this field ».
            if (mapping != null && mapping.TryGetValue(col.Key, out string mapped))
            {
                return string.IsNullOrWhiteSpace(mapped) ? -1 : IndexOfHeader(headers, mapped);
            }
            return EmployeeImportColumns.FindHeader(col, headers);
        }

        private static int IndexOfHeader(IReadOnlyList<string> headers, string target)
        {
            string t = Normalize(target);
            for (int i = 0; i < headers.Count; i++)
            {
                if (Normalize(headers[i]) == t) return i;
            }
            return -1;
        }

        private static string Normalize(string s) =>
            (s ?? string.Empty).Trim().Replace("  ", " ").ToLowerInvariant();

        private static bool IsBlankRow(IReadOnlyList<string> cells) =>
            cells == null || cells.All(c => string.IsNullOrWhiteSpace(c));

        private static string ColumnHeaderFor(string memberName)
        {
            ImportColumn c = EmployeeImportColumns.ByKey(memberName);
            return c != null ? c.Header : (string.IsNullOrEmpty(memberName) ? "—" : memberName);
        }

        private static string BilingualValidation(ValidationMessage m)
        {
            switch (m.Code)
            {
                case ErrorCodes.EmployeeLastNameRequired: return "Le nom est obligatoire / اللقب إجباري";
                case ErrorCodes.EmployeeFirstNameRequired: return "Le prénom est obligatoire / الاسم إجباري";
                case ErrorCodes.EmployeeBaseSalaryInvalid: return "Le salaire de base ne peut pas être négatif / الأجر القاعدي لا يمكن أن يكون سالبًا";
                case ErrorCodes.EmployeeHireDateRequired: return "La date de recrutement est obligatoire / تاريخ التوظيف إجباري";
                case ErrorCodes.EmployeeHireDateInFuture: return "La date de recrutement ne peut pas être dans le futur / تاريخ التوظيف لا يمكن أن يكون في المستقبل";
                case ErrorCodes.EmployeeExitBeforeHire: return "La date de sortie ne peut pas précéder le recrutement / تاريخ المغادرة قبل التوظيف";
                case ErrorCodes.EmployeeBirthDateInvalid: return "Date de naissance invalide / تاريخ ميلاد غير صالح";
                default: return (m.DefaultMessage ?? "Valeur invalide") + " / قيمة غير صالحة";
            }
        }

        // ------------------------------------------------------------------ xlsx (ClosedXML)

        private static ImportTable ReadXlsx(string path, bool keepTime = false)
        {
            using (var wb = new XLWorkbook(path))
            {
                IXLWorksheet ws = wb.Worksheets.FirstOrDefault();
                IXLRange used = ws?.RangeUsed();
                if (ws == null || used == null) return new ImportTable(new List<string>(), new List<IReadOnlyList<string>>());

                int firstRow = used.FirstRow().RowNumber();
                int lastRow = used.LastRow().RowNumber();
                int firstCol = used.FirstColumn().ColumnNumber();
                int lastCol = used.LastColumn().ColumnNumber();

                var headers = new List<string>();
                for (int c = firstCol; c <= lastCol; c++) headers.Add(CellString(ws.Cell(firstRow, c), keepTime));

                var rows = new List<IReadOnlyList<string>>();
                for (int r = firstRow + 1; r <= lastRow; r++)
                {
                    var row = new List<string>();
                    for (int c = firstCol; c <= lastCol; c++) row.Add(CellString(ws.Cell(r, c), keepTime));
                    rows.Add(row);
                }
                return new ImportTable(headers, rows);
            }
        }

        private static string CellString(IXLCell cell, bool keepTime = false)
        {
            if (cell == null) return string.Empty;
            try
            {
                switch (cell.DataType)
                {
                    case XLDataType.DateTime:
                        if (keepTime)
                        {
                            DateTime d = cell.GetDateTime();
                            if (d.Date <= new DateTime(1900, 1, 1)) return d.ToString("HH:mm:ss", Inv); // a time-only cell
                            return d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", Inv) : d.ToString("yyyy-MM-dd HH:mm:ss", Inv);
                        }
                        return cell.GetDateTime().ToString("yyyy-MM-dd", Inv);
                    case XLDataType.TimeSpan when keepTime: return new DateTime(2000, 1, 1).Add(cell.GetTimeSpan()).ToString("HH:mm:ss", Inv);
                    case XLDataType.Number: return cell.GetDouble().ToString(Inv);
                    case XLDataType.Boolean: return cell.GetBoolean() ? "Oui" : "Non";
                    default: return (cell.GetString() ?? string.Empty).Trim();
                }
            }
            catch
            {
                return (cell.GetString() ?? string.Empty).Trim();
            }
        }

        private static void WriteXlsx(string path, ImportTable table)
        {
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.AddWorksheet("Employés");
                for (int c = 0; c < table.Headers.Count; c++)
                {
                    IXLCell cell = ws.Cell(1, c + 1);
                    cell.Value = table.Headers[c];
                    cell.Style.Font.Bold = true;
                }
                for (int r = 0; r < table.Rows.Count; r++)
                {
                    for (int c = 0; c < table.Rows[r].Count; c++)
                    {
                        IXLCell cell = ws.Cell(r + 2, c + 1);
                        cell.Style.NumberFormat.Format = "@"; // text — never let Excel reinterpret NSS/dates
                        cell.Value = table.Rows[r][c] ?? string.Empty;
                    }
                }
                try { ws.Columns().AdjustToContents(); } catch { /* cosmetic */ }
                wb.SaveAs(path);
            }
        }

        // ------------------------------------------------------------------ csv

        private static ImportTable ReadCsv(string path)
        {
            string text = File.ReadAllText(path, DetectEncoding(path));
            List<List<string>> records = ParseCsv(text);
            if (records.Count == 0) return new ImportTable(new List<string>(), new List<IReadOnlyList<string>>());
            var headers = records[0].Select(h => (h ?? string.Empty).Trim()).ToList();
            var rows = records.Skip(1).Select(r => (IReadOnlyList<string>)r).ToList();
            return new ImportTable(headers, rows);
        }

        private static Encoding DetectEncoding(string path)
        {
            byte[] bom = new byte[3];
            using (FileStream fs = File.OpenRead(path)) { fs.Read(bom, 0, 3); }
            if (bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return new UTF8Encoding(true);
            return new UTF8Encoding(false);
        }

        private static void WriteCsv(string path, ImportTable table)
        {
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", table.Headers.Select(CsvField)));
            foreach (IReadOnlyList<string> row in table.Rows)
            {
                sb.AppendLine(string.Join(",", row.Select(CsvField)));
            }
            // UTF-8 WITH BOM so Excel opens the Arabic headers/values correctly.
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }

        private static string CsvField(string value)
        {
            string v = value ?? string.Empty;
            if (v.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
            {
                return "\"" + v.Replace("\"", "\"\"") + "\"";
            }
            return v;
        }

        private static List<List<string>> ParseCsv(string text)
        {
            var records = new List<List<string>>();
            var field = new StringBuilder();
            var record = new List<string>();
            bool inQuotes = false;

            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                if (inQuotes)
                {
                    if (ch == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                        else inQuotes = false;
                    }
                    else field.Append(ch);
                }
                else
                {
                    switch (ch)
                    {
                        case '"': inQuotes = true; break;
                        case ',': record.Add(field.ToString()); field.Clear(); break;
                        case '\r': break;
                        case '\n':
                            record.Add(field.ToString()); field.Clear();
                            records.Add(record); record = new List<string>();
                            break;
                        default: field.Append(ch); break;
                    }
                }
            }
            // last field/record (no trailing newline)
            if (field.Length > 0 || record.Count > 0)
            {
                record.Add(field.ToString());
                records.Add(record);
            }
            return records;
        }
    }
}
