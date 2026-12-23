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

        /// <summary>1.63.0: the last column of the export. 1.68.0: an import column too (« Sans contrat » is read back).</summary>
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
                long? panierId, transportId;
                StandingIds(uow, out panierId, out transportId);
                foreach (Employee e in uow.Employees.GetByCompany(companyId, includeInactive: true))
                {
                    // 1.63.0: his kind « now », in the last column; left out entirely when the setting says so.
                    bool without = WithoutContractRules.IsWithoutContractNow(uow.Employees.GetContractKinds(e.Id), e);
                    if (without && !keepWithout) continue;

                    // The CDD end date lives on the contract: export it so the file re-imports as is.
                    DateTime? end = uow.Contracts.GetByEmployee(e.Id)
                        .Where(k => k.Status == ContractStatus.Active).Select(k => k.EndDate).FirstOrDefault();
                    // 1.68.0: the two standing primes the import reads back (a fixed monthly amount).
                    decimal? panier = StandingAmount(uow, e.Id, panierId);
                    decimal? transport = StandingAmount(uow, e.Id, transportId);
                    List<string> row = EmployeeImportColumns.All.Select(c =>
                    {
                        switch (c.Key)
                        {
                            case EmployeeImportColumns.BaseSalary:
                                return showSalary ? EmployeeImportColumns.Cell(e, c.Key) : OptiPaie.Core.Security.SalaryVisibility.Masked;
                            case EmployeeImportColumns.ContractEnd:
                                return end.HasValue ? end.Value.ToString("yyyy-MM-dd", Inv) : string.Empty;
                            case EmployeeImportColumns.Panier:
                                return showSalary ? EmployeeImportColumns.Amount(panier) : string.Empty;
                            case EmployeeImportColumns.Transport:
                                return showSalary ? EmployeeImportColumns.Amount(transport) : string.Empty;
                            case EmployeeImportColumns.Kind:
                                return without ? KindWithout : KindWith;
                            default:
                                return EmployeeImportColumns.Cell(e, c.Key) ?? string.Empty;
                        }
                    }).ToList();
                    rows.Add(row);
                }
            }
            Write(path, format, new ImportTable(HeaderRow(), rows));
        }

        /// <summary>The catalogue's « Prime de Panier » and « Prime de Transport », when present and usable.</summary>
        private static void StandingIds(IUnitOfWork uow, out long? panierId, out long? transportId)
        {
            List<PayrollElement> all = uow.PayrollElements.GetAll(includeDisabled: false).ToList();
            panierId = all.Where(x => x.InternalCode == "PRIME_PANIER" && x.ElementType == ElementType.Gain).Select(x => (long?)x.Id).FirstOrDefault();
            transportId = all.Where(x => x.InternalCode == "PRIME_TRANSPORT" && x.ElementType == ElementType.Gain).Select(x => (long?)x.Id).FirstOrDefault();
        }

        private static decimal? StandingAmount(IUnitOfWork uow, long employeeId, long? elementId)
        {
            if (!elementId.HasValue) return null;
            EmployeeElement a = uow.EmployeeElements.GetByEmployeeAndElement(employeeId, elementId.Value);
            if (a == null || !a.IsActive || (a.Mode ?? StandingValueMode.Amount) != StandingValueMode.Amount) return null;
            return a.Amount;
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

        /// <summary>
        /// 1.68.0 - a file whose first row is already an employee (no title row): none of its « titles » is one of our
        /// columns and one of them is a date or a number, which a title never is. Its columns become « Colonne A, B… »
        /// and that first row is read as an employee, not lost as titles. Any other file is returned unchanged.
        /// </summary>
        public static ImportTable ForEmployees(ImportTable table, string columnWord = "Colonne")
        {
            if (table == null || table.Headers.Count == 0) return table;
            bool knownTitle = table.Headers.Any(h => !string.IsNullOrWhiteSpace(h) && EmployeeImportColumns.IsComputedHeader(h))
                || EmployeeImportColumns.All.Any(c => EmployeeImportColumns.FindHeader(c, table.Headers) >= 0);
            bool looksLikeData = table.Headers.Any(h =>
            {
                string s = EmployeeImportColumns.Clean(h);
                return System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{4}-\d{1,2}-\d{1,2}$|^\d{1,2}[/.\-]\d{1,2}[/.\-]\d{2,4}$|^\d[\d .,]*$");
            });
            if (knownTitle || !looksLikeData) return table;

            var headers = new List<string>();
            for (int i = 0; i < table.Headers.Count; i++) headers.Add(columnWord + " " + ColumnLetters(i));
            var rows = new List<IReadOnlyList<string>> { table.Headers.ToList() };
            rows.AddRange(table.Rows);
            var shifted = new ImportTable(headers, rows);
            foreach ((int Row, int Column) n in table.NumberCells) shifted.NumberCells.Add((n.Row + 1, n.Column));
            return shifted;
        }

        private static string ColumnLetters(int index)
        {
            string s = string.Empty;
            for (int n = index + 1; n > 0; n = (n - 1) / 26) s = (char)('A' + (n - 1) % 26) + s;
            return s;
        }

        // ------------------------------------------------------------------ preview

        /// <summary>One file row once read: the employee it would create, its extras, what stops it (only a missing
        /// name), the values completed on the way, and its status.</summary>
        private sealed class ParsedRow
        {
            public int RowNumber;
            public Employee Employee;
            public ImportExtras Extras;
            public List<ImportIssue> Issues;
            public List<ImportIssue> Notes;
            public ImportRowStatus Status;
            public string Note;
        }

        public ImportPreview BuildPreview(long companyId, ImportTable table, IReadOnlyDictionary<string, string> mapping)
        {
            Guard.AgainstNull(table, nameof(table));
            List<string> missing;
            List<string> ignored;
            List<string> computed;
            List<ParsedRow> parsed = Parse(companyId, table, mapping, out missing, out ignored, out computed);
            return new ImportPreview(ToPreviews(parsed), parsed.SelectMany(p => p.Issues).ToList(), missing, ignored, computed);
        }

        private static List<ImportRowPreview> ToPreviews(IEnumerable<ParsedRow> parsed) =>
            parsed.Select(p => new ImportRowPreview(p.RowNumber, (p.Employee.LastNameFr + " " + p.Employee.FirstNameFr).Trim(),
                p.Status, p.Issues, p.Note, p.Notes)).ToList();

        /// <summary>
        /// The ONE reading of the file, shared by the preview and the commit so the commit writes exactly
        /// what the preview showed.
        ///
        /// 1.68.0 - only the family name and the first name can stop a row. Every other value the file cannot give is
        /// completed (empty, default, or a draft contract when the pay depends on it) and NOTED with its row and column.
        /// A row is already present when its social-security number is known (in the company or earlier in the file);
        /// failing that, the same name with the same birth date; failing that, the same name with the same hire date.
        /// Columns the program computes (brut, retenue SS, net…) are named apart; other unknown columns are ignored and named.
        /// </summary>
        private List<ParsedRow> Parse(long companyId, ImportTable table, IReadOnlyDictionary<string, string> mapping,
            out List<string> missing, out List<string> ignored, out List<string> computed)
        {
            var index = new Dictionary<string, int>();
            missing = new List<string>();
            var requiredUnmapped = new List<ImportColumn>();
            foreach (ImportColumn col in EmployeeImportColumns.All)
            {
                int i = ResolveColumn(col, table.Headers, mapping);
                if (i >= 0) index[col.Key] = i;
                else if (col.Required) requiredUnmapped.Add(col);
            }
            // 1.66.1: a name column is there when its French OR its Arabic form is (a list written in Arabic is legitimate).
            foreach (ImportColumn col in requiredUnmapped)
            {
                string twin = EmployeeImportColumns.NameTwin(col.Key);
                if (twin == null || !index.ContainsKey(twin)) missing.Add(col.Header);
            }
            var used = new HashSet<int>(index.Values);
            ignored = new List<string>();
            computed = new List<string>();
            for (int h = 0; h < table.Headers.Count; h++)
            {
                if (used.Contains(h) || string.IsNullOrWhiteSpace(table.Headers[h])) continue;
                if (EmployeeImportColumns.IsComputedHeader(table.Headers[h])) computed.Add(table.Headers[h].Trim());
                else ignored.Add(table.Headers[h].Trim());
            }

            var rows = new List<ParsedRow>();
            if (missing.Count > 0) return rows; // no name column chosen yet: the screen asks for it

            Known known = LoadKnown(companyId);
            var fileNss = new Dictionary<string, int>(StringComparer.Ordinal);
            var fileBirth = new Dictionary<string, int>(StringComparer.Ordinal);
            var fileHire = new Dictionary<string, int>(StringComparer.Ordinal);
            var fileName = new Dictionary<string, int>(StringComparer.Ordinal);
            DateTime today = DateTime.Today;

            for (int r = 0; r < table.Rows.Count; r++)
            {
                int rowNumber = r + 2; // header is row 1
                IReadOnlyList<string> cells = table.Rows[r];
                if (IsBlankRow(cells)) continue; // tolerate trailing/blank lines

                var issues = new List<ImportIssue>();
                var notes = new List<ImportIssue>();
                // The defaults of an empty cell, also when the file has no such column at all (the database accepts
                // only a real value: there is no « empty » sex, contract, situation or payment).
                var e = new Employee
                {
                    CompanyId = companyId, IsActive = true, Gender = Core.Enums.Gender.Male, ContractType = Core.Enums.ContractType.Cdi,
                    MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.BankTransfer
                };
                var x = new ImportExtras();
                foreach (ImportColumn col in EmployeeImportColumns.All)
                {
                    int ci;
                    bool mapped = index.TryGetValue(col.Key, out ci);
                    // A column the file does not have at all is not noted cell by cell: only the salary, which the pay needs.
                    if (!mapped && col.Key != EmployeeImportColumns.BaseSalary) continue;
                    string raw = mapped && ci < cells.Count ? cells[ci] : string.Empty;
                    bool wasNumber = mapped && table.NumberCells.Contains((r, ci));
                    EmployeeImportColumns.Apply(e, x, col.Key, raw, rowNumber, col.Header, notes, wasNumber);
                }

                Complete(e, x, rowNumber, issues, notes, known, today);

                var p = new ParsedRow { RowNumber = rowNumber, Employee = e, Extras = x, Issues = issues, Notes = notes };
                string nss = NssDigits(e);
                string birth = BirthKey(e);
                string hire = x.HireFromFile ? HireKey(e) : null;
                // Last resort, only for a row with no N° SS, no birth date and no readable hire date: the name alone,
                // so the same file imported twice never creates the person twice.
                string nameOnly = nss.Length == 0 && birth == null && hire == null ? NameKey(e) : null;
                if (issues.Count > 0)
                {
                    p.Status = ImportRowStatus.Error;
                }
                else if (nss.Length > 0 && known.Nss.TryGetValue(nss, out string whoN))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent, non modifié : " + whoN + " (même N° de sécurité sociale) / موجود مسبقًا، لم يُغيَّر (نفس رقم الضمان الاجتماعي)";
                }
                else if (nss.Length > 0 && fileNss.TryGetValue(nss, out int firstN))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même N° de sécurité sociale que la ligne " + firstN + ", non créé deux fois / نفس رقم الضمان الاجتماعي للسطر " + firstN;
                }
                else if (birth != null && known.Birth.TryGetValue(birth, out string whoB))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent, non modifié : " + whoB + " (même nom, même date de naissance) / موجود مسبقًا، لم يُغيَّر (نفس الاسم ونفس تاريخ الميلاد)";
                }
                else if (birth != null && fileBirth.TryGetValue(birth, out int firstB))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même nom et même date de naissance que la ligne " + firstB + ", non créé deux fois / نفس الاسم ونفس تاريخ الميلاد للسطر " + firstB;
                }
                else if (hire != null && known.Hire.TryGetValue(hire, out string whoP))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent, non modifié : " + whoP + " (même nom, même date de recrutement) / موجود مسبقًا، لم يُغيَّر (نفس الاسم ونفس تاريخ التوظيف)";
                }
                else if (hire != null && fileHire.TryGetValue(hire, out int firstP))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même nom et même date de recrutement que la ligne " + firstP + ", non créé deux fois / نفس الاسم ونفس تاريخ التوظيف للسطر " + firstP;
                }
                else if (nameOnly != null && known.Name.TryGetValue(nameOnly, out string whoM))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "déjà présent, non modifié : " + whoM + " (même nom et prénom, ligne sans N° SS ni dates) / موجود مسبقًا، لم يُغيَّر (نفس اللقب والاسم)";
                }
                else if (nameOnly != null && fileName.TryGetValue(nameOnly, out int firstM))
                {
                    p.Status = ImportRowStatus.Duplicate;
                    p.Note = "même nom et prénom que la ligne " + firstM + ", sans N° SS ni dates : non créé deux fois / نفس اللقب والاسم للسطر " + firstM;
                }
                else
                {
                    p.Status = ImportRowStatus.New;
                    if (nss.Length > 0) fileNss[nss] = rowNumber;
                    if (birth != null) fileBirth[birth] = rowNumber;
                    if (hire != null) fileHire[hire] = rowNumber;
                    string name = NameKey(e);
                    if (name != null && !fileName.ContainsKey(name)) fileName[name] = rowNumber;
                }
                rows.Add(p);
            }
            return rows;
        }

        /// <summary>
        /// 1.68.0 - after the cells are read: what only a name can stop, and everything else completed and noted, so the
        /// manual-entry rules (the same validator) are met without refusing the row.
        /// </summary>
        private void Complete(Employee e, ImportExtras x, int rowNumber, List<ImportIssue> issues, List<ImportIssue> notes, Known known, DateTime today)
        {
            string H(string key) => EmployeeImportColumns.ByKey(key).Header;
            string shownToday = today.ToString("dd/MM/yyyy", Inv);

            // The two things a row needs: a name and a first name - in French OR in Arabic letters. 1.66.1: a name
            // written only in Arabic creates the employee; the Arabic name stands in until the French form is typed
            // in his card (the payslip is always French - the owner's rule completes the record, it never refuses it).
            if (string.IsNullOrWhiteSpace(e.LastNameFr) && string.IsNullOrWhiteSpace(e.LastNameAr))
                issues.Add(new ImportIssue(rowNumber, H(EmployeeImportColumns.LastNameFr), "Le nom est vide (ni en français ni en arabe) : la ligne n'est pas importée / اللقب فارغ (لا بالفرنسية ولا بالعربية): السطر لم يُستورد"));
            if (string.IsNullOrWhiteSpace(e.FirstNameFr) && string.IsNullOrWhiteSpace(e.FirstNameAr))
                issues.Add(new ImportIssue(rowNumber, H(EmployeeImportColumns.FirstNameFr), "Le prénom est vide (ni en français ni en arabe) : la ligne n'est pas importée / الاسم فارغ (لا بالفرنسية ولا بالعربية): السطر لم يُستورد"));
            if (issues.Count == 0)
            {
                // Arabic letters typed in the French column belong to the Arabic name when that one is empty.
                if (HasArabicLetter(e.LastNameFr) && string.IsNullOrWhiteSpace(e.LastNameAr)) e.LastNameAr = e.LastNameFr;
                if (HasArabicLetter(e.FirstNameFr) && string.IsNullOrWhiteSpace(e.FirstNameAr)) e.FirstNameAr = e.FirstNameFr;
                if (string.IsNullOrWhiteSpace(e.LastNameFr)) e.LastNameFr = e.LastNameAr;
                if (string.IsNullOrWhiteSpace(e.FirstNameFr)) e.FirstNameFr = e.FirstNameAr;
                if (e.FrenchNameIsArabic())
                {
                    x.FrenchNameStandIn = true;
                    notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.LastNameFr),
                        "nom en lettres françaises absent : le nom arabe est affiché en attendant. Écrivez-le en français dans la fiche avant d'imprimer un bulletin (le bulletin est toujours en français)",
                        "الاسم بالحروف الفرنسية غير موجود: يُعرض الاسم العربي مؤقتًا. اكتبه بالفرنسية في البطاقة قبل طباعة كشف الراتب (الكشف دائمًا بالفرنسية)"));
                }
            }

            // 1.66.1: a sex the file does not give (empty cell, or no « Sexe » column) - « Homme » stands in, noted;
            // the database has no empty sex and the CNAS declarations need one. An unreadable value is noted by the reader.
            if (x.Sex == SexInFile.NotGiven)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.Gender),
                    "non indiqué dans le fichier : « Homme » mis en attendant, à vérifier dans la fiche",
                    "غير مذكور في الملف: وُضع « ذكر » مؤقتًا، تحقق منه في البطاقة"));
            }

            // Hire date: missing, unreadable or still to come - today stands in, and the contract waits as a draft.
            x.HireFromFile = e.HireDate != default(DateTime) && e.HireDate.Date <= today;
            if (!x.HireFromFile)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.HireDate),
                    (e.HireDate == default(DateTime) ? "absente" : "dans le futur (" + e.HireDate.ToString("dd/MM/yyyy", Inv) + ")")
                        + " : mise au " + shownToday + " en attendant, contrat laissé en brouillon (non payé) jusqu'à ce que vous la complétiez",
                    (e.HireDate == default(DateTime) ? "غير موجود" : "في المستقبل (" + e.HireDate.ToString("dd/MM/yyyy", Inv) + ")")
                        + ": وُضع " + shownToday + " مؤقتًا، والعقد تُرك مسودة (لا يُدفع) حتى تكمله"));
                e.HireDate = today;
                x.DraftContract = true;
            }

            // Base salary missing or unreadable: 0, and the contract waits as a draft (never paid on a guessed salary).
            if (!x.SalaryRead)
            {
                x.DraftContract = true;
            }

            if (e.ExitDate.HasValue && e.ExitDate.Value.Date < e.HireDate.Date)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.ExitDate),
                    "avant la date de recrutement : laissée vide, à vérifier", "قبل تاريخ التوظيف: تُرك فارغًا، تحقق منه"));
                e.ExitDate = null;
            }
            if (e.BirthDate.HasValue && (e.BirthDate.Value.Date > today || e.BirthDate.Value.Date > e.HireDate.Date))
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.BirthDate),
                    "après le recrutement ou dans le futur : laissée vide, à vérifier", "بعد التوظيف أو في المستقبل: تُرك فارغًا، تحقق منه"));
                e.BirthDate = null;
            }
            if (x.ContractEnd.HasValue && x.ContractEnd.Value.Date < e.HireDate.Date)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.ContractEnd),
                    "avant la date de recrutement : laissée vide", "قبل تاريخ التوظيف: تُرك فارغًا"));
                x.ContractEnd = null;
            }
            bool stillEmployed = e.IsActive && !e.ExitDate.HasValue;
            if (stillEmployed && e.ContractType == Core.Enums.ContractType.Cdd && !x.ContractEnd.HasValue && !x.WithoutContract)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.ContractEnd),
                    "CDD sans date de fin : contrat laissé en brouillon (non payé) jusqu'à ce que vous la complétiez",
                    "عقد محدد المدة بلا تاريخ نهاية: العقد تُرك مسودة (لا يُدفع) حتى تكمله"));
                x.DraftContract = true;
            }
            if (x.OpeningDays.HasValue && x.OpeningAsOf.HasValue && x.OpeningAsOf.Value.Date < e.HireDate.Date)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.OpeningLeaveAsOf),
                    "avant le recrutement : solde daté du " + e.HireDate.ToString("dd/MM/yyyy", Inv),
                    "قبل التوظيف: الرصيد أُرّخ بـ " + e.HireDate.ToString("dd/MM/yyyy", Inv)));
                x.OpeningAsOf = e.HireDate.Date;
            }
            if (x.Panier.HasValue && !known.PanierId.HasValue)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.Panier),
                    "« Prime de Panier » absente du catalogue des éléments : montant non repris", "« منحة السلة » غير موجودة في قائمة العناصر: المبلغ لم يُؤخذ"));
                x.Panier = null;
            }
            if (x.Transport.HasValue && !known.TransportId.HasValue)
            {
                notes.Add(EmployeeImportColumns.Note(rowNumber, H(EmployeeImportColumns.Transport),
                    "« Prime de Transport » absente du catalogue des éléments : montant non repris", "« منحة النقل » غير موجودة في قائمة العناصر: المبلغ لم يُؤخذ"));
                x.Transport = null;
            }

            // Anything the manual-entry rules would still refuse is a defect of the completion above: never written.
            foreach (ValidationMessage m in _validator.Validate(e).Errors)
            {
                string column = ColumnHeaderFor(m.MemberName);
                if (issues.Any(i => i.Column == column)) continue;
                issues.Add(new ImportIssue(rowNumber, column, BilingualValidation(m)));
            }
        }

        private static bool HasArabicLetter(string s)
        {
            foreach (char c in s ?? string.Empty) if (c >= '\u0600' && c <= '\u06FF') return true;
            return false;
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
            List<string> computed;
            List<ParsedRow> parsed = Parse(companyId, table, mapping, out missing, out ignored, out computed);
            if (missing.Count > 0)
            {
                return Result.Fail<ImportSummary>(
                    "Choisissez d'abord, dans la liste du haut, la colonne de votre fichier qui contient : " + string.Join(", ", missing) +
                    " / اختر أولًا، في القائمة العلوية، عمود ملفك الذي يحتوي على الاسم واللقب.", "Import_MissingColumns");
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
                return parsed.Count == 0
                    ? Result.Fail<ImportSummary>("Le fichier ne contient aucune ligne d'employé sous les titres : rien n'a été importé. " +
                        "/ الملف لا يحتوي على أي سطر موظف تحت العناوين: لم يُستورد شيء.", "Import_Nothing")
                    : Result.Fail<ImportSummary>("Aucune ligne n'a de nom et de prénom : rien n'a été importé. Choisissez la bonne colonne dans la liste du haut. " +
                        "/ لا يوجد سطر فيه لقب واسم: لم يُستورد شيء. اختر العمود الصحيح في القائمة العلوية.", "Import_HasErrors");
            }

            int created = 0, contracts = 0, openings = 0;
            var journal = new DeferredAuditSink(Audit); // written after the commit, never inside it
            WithoutContractRules rules = Rules ?? WithoutContractRules.Defaults;
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Companies.ExistsById(companyId))
                {
                    return Result.Fail<ImportSummary>("Entreprise introuvable.", ErrorCodes.EmployeeCompanyNotFound);
                }
                long? panierId, transportId;
                StandingIds(uow, out panierId, out transportId);

                uow.BeginTransaction();
                try
                {
                    foreach (ParsedRow p in toCreate)
                    {
                        Employee e = p.Employee;
                        e.CompanyId = companyId; // forced to the active company — never from the file
                        Result<long> inserted = EmployeeCreation.InsertValidated(uow, e, _validator, journal,
                            arabicNameStandsIn: p.Extras.FrenchNameStandIn);
                        if (inserted.IsFailure)
                        {
                            uow.Rollback();
                            return Result.Fail<ImportSummary>("Ligne " + p.RowNumber + " : " + inserted.Error, inserted.ErrorCode);
                        }

                        // 1.66.1: what the file did not give stays ON his card (shown when it is opened), not only in
                        // the report the user may close and never see again.
                        if (p.Notes.Count > 0)
                        {
                            uow.AppSettings.Upsert(EmployeeToCheck.Key(inserted.Value),
                                EmployeeToCheck.Text(DateTime.Today, p.Notes.Select(n => n.Column + " : " + n.Message)));
                        }

                        // « Sans contrat » (the export's last column): from his hire month, as the form does.
                        if (p.Extras.WithoutContract)
                        {
                            uow.Employees.InsertContractKind(new EmployeeContractKind
                            {
                                EmployeeId = inserted.Value,
                                FromDate = new DateTime(e.HireDate.Year, e.HireDate.Month, 1),
                                WithoutContract = true,
                                CreatedBy = "Import"
                            });
                        }

                        // Someone still employed gets an ACTIVE contract (paid from the first month, no second
                        // screen); a leaver imported for the record keeps a draft, exactly as before. 1.68.0: so does a
                        // row whose hire date, salary or CDD end the file could not give - never paid on a guessed value.
                        bool stillEmployed = e.IsActive && !e.ExitDate.HasValue;
                        bool contractAtHire = !p.Extras.WithoutContract || rules.ContractCreatedAtHire;
                        if (contractAtHire)
                        {
                            bool active = stillEmployed && !p.Extras.DraftContract;
                            Result<long> contract = EmployeeCreation.InsertContract(uow, inserted.Value, e, p.Extras.ContractEnd, active: active, audit: journal);
                            if (contract.IsFailure)
                            {
                                uow.Rollback();
                                return Result.Fail<ImportSummary>("Ligne " + p.RowNumber + " : " + contract.Error, contract.ErrorCode);
                            }
                            if (active) contracts++;
                        }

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

                        // 1.68.0: the panier / transport columns become his standing primes (a fixed monthly amount that
                        // follows the days worked when the element says so) - the same record as « Primes permanentes ».
                        AddStanding(uow, inserted.Value, panierId, p.Extras.Panier);
                        AddStanding(uow, inserted.Value, transportId, p.Extras.Transport);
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

            int completed = toCreate.Sum(p => p.Notes.Count);
            journal.Flush();
            Audit.Record("EmployeeImport", companyId, AuditAction.Created,
                "Import de " + created + " employé(s)" + (duplicates > 0 ? " (" + duplicates + " déjà présent(s), non modifié(s))" : "") +
                (errors > 0 ? " (" + errors + " ligne(s) sans nom ou prénom non importée(s))" : "") +
                (completed > 0 ? " (" + completed + " valeur(s) complétée(s) automatiquement)" : "") +
                (openings > 0 ? " (" + openings + " solde(s) de congé)" : "") +
                " depuis « " + (fileName ?? "?") + " »",
                null, created.ToString(Inv));

            return Result.Ok(new ImportSummary(created, duplicates)
            {
                NotImported = errors, ActiveContracts = contracts, OpeningBalances = openings, Rows = ToPreviews(parsed)
            });
        }

        private static void AddStanding(IUnitOfWork uow, long employeeId, long? elementId, decimal? amount)
        {
            if (!elementId.HasValue || !amount.HasValue || amount.Value <= 0m) return;
            uow.EmployeeElements.Insert(new EmployeeElement
            {
                EmployeeId = employeeId,
                ElementId = elementId.Value,
                Mode = StandingValueMode.Amount,
                Amount = amount.Value,
                IsActive = true
            });
        }

        // ------------------------------------------------------------------ helpers

        private sealed class Known
        {
            public readonly Dictionary<string, string> Nss = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Birth = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Hire = new Dictionary<string, string>(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Name = new Dictionary<string, string>(StringComparer.Ordinal);
            public long? PanierId;
            public long? TransportId;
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
                    string birth = BirthKey(e);
                    if (birth != null && !k.Birth.ContainsKey(birth)) k.Birth[birth] = who;
                    string hire = HireKey(e);
                    if (hire != null && !k.Hire.ContainsKey(hire)) k.Hire[hire] = who;
                    string name = NameKey(e);
                    if (name != null && !k.Name.ContainsKey(name)) k.Name[name] = who;
                }
                StandingIds(uow, out k.PanierId, out k.TransportId);
            }
            return k;
        }

        internal static string NssDigits(Employee e) => new string((e.Nss ?? string.Empty).Where(char.IsDigit).ToArray());

        /// <summary>Same person = same last name + first name + birth date (case- and space-insensitive).</summary>
        internal static string BirthKey(Employee e)
        {
            string last = Squash(e.LastNameFr), first = Squash(e.FirstNameFr);
            if (last.Length == 0 || !e.BirthDate.HasValue) return null;
            return last + "|" + first + "|b" + e.BirthDate.Value.ToString("yyyy-MM-dd", Inv);
        }

        /// <summary>Failing a birth date: same last name + first name + hire date.</summary>
        private static string HireKey(Employee e)
        {
            string last = Squash(e.LastNameFr), first = Squash(e.FirstNameFr);
            if (last.Length == 0 || e.HireDate == default(DateTime)) return null;
            return last + "|" + first + "|h" + e.HireDate.ToString("yyyy-MM-dd", Inv);
        }

        private static string NameKey(Employee e)
        {
            string last = Squash(e.LastNameFr), first = Squash(e.FirstNameFr);
            return last.Length == 0 ? null : last + "|" + first;
        }

        private static string Squash(string s) =>
            string.Join(" ", EmployeeImportColumns.Clean(s).ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));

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
                for (int c = firstCol; c <= lastCol; c++) headers.Add(CellString(ws.Cell(firstRow, c), keepTime, out _));

                var rows = new List<IReadOnlyList<string>>();
                var numbers = new List<(int, int)>();
                for (int r = firstRow + 1; r <= lastRow; r++)
                {
                    var row = new List<string>();
                    for (int c = firstCol; c <= lastCol; c++)
                    {
                        row.Add(CellString(ws.Cell(r, c), keepTime, out bool plainNumber));
                        if (plainNumber) numbers.Add((rows.Count, c - firstCol));
                    }
                    rows.Add(row);
                }
                var table = new ImportTable(headers, rows);
                foreach ((int, int) n in numbers) table.NumberCells.Add(n);
                return table;
            }
        }

        /// <summary>
        /// A cell as text. 1.68.0: a number is written in full, never as « 1,00012E+17 »; a number Excel shows with
        /// leading zeros (a « 000000000000 » format) keeps them. <paramref name="plainNumber"/>: Excel stored it as a
        /// number without such a format - for an identifier, its leading zeros may already be gone in Excel itself.
        /// </summary>
        private static string CellString(IXLCell cell, bool keepTime, out bool plainNumber)
        {
            plainNumber = false;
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
                    case XLDataType.Number:
                    {
                        double v = cell.GetDouble();
                        string fmt = (cell.Style?.NumberFormat?.Format ?? string.Empty).Trim();
                        if (fmt.Length >= 2 && fmt.All(ch => ch == '0') && v >= 0d && v == Math.Floor(v))
                        {
                            return ((decimal)v).ToString(new string('0', fmt.Length), Inv);
                        }
                        plainNumber = true;
                        return NumberText(v);
                    }
                    case XLDataType.Boolean: return cell.GetBoolean() ? "Oui" : "Non";
                    default: return (cell.GetString() ?? string.Empty).Trim();
                }
            }
            catch
            {
                try { return (cell.GetString() ?? string.Empty).Trim(); }
                catch { return string.Empty; }
            }
        }

        /// <summary>A number in full digits, never in « E+ » notation.</summary>
        private static string NumberText(double v)
        {
            if (v == Math.Floor(v) && Math.Abs(v) < 1e15) return ((long)v).ToString(Inv);
            try { return ((decimal)v).ToString(Inv); }
            catch (OverflowException) { return v.ToString("R", Inv); }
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
