using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.ImportExport;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// Employee bulk import/export. Proves: a clean file imports fully with correct values and
    /// company; a file with errors writes NOTHING and reports each row+column; duplicates are never
    /// silently created (skip or stop); unusual-length identifiers are accepted; export→re-import
    /// round-trips with no loss and no duplicates; existing employees are untouched; and the import
    /// cannot reach another company's data. Each imported employee also gets a draft contract, exactly
    /// like manual entry.
    /// </summary>
    [TestFixture]
    public sealed class EmployeeImportExportTests
    {
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private CompanyService _companies;
        private EmployeeService _employees;
        private EmployeeImportExportService _io;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-import-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            _companies = new CompanyService(_uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _io = new EmployeeImportExportService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _companyId = _companies.Create(new Company { NameFr = "SARL Import", Nif = "000000000000000" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        // ---------------------------------------------------------------- helpers

        private IReadOnlyList<string> Headers() => _io.Columns.Select(c => c.Header).ToList();

        private IReadOnlyList<string> Row(IDictionary<string, string> values)
        {
            return _io.Columns.Select(c => values.TryGetValue(c.Key, out string v) ? v : string.Empty).ToList();
        }

        private static Dictionary<string, string> Person(string last, string first, string hire = "2020-01-01",
            string salary = "50000", string nss = null, string birth = null)
        {
            var d = new Dictionary<string, string>
            {
                [EmployeeImportColumns.LastNameFr] = last,
                [EmployeeImportColumns.FirstNameFr] = first,
                [EmployeeImportColumns.HireDate] = hire,
                [EmployeeImportColumns.BaseSalary] = salary,
            };
            if (nss != null) d[EmployeeImportColumns.Nss] = nss;
            if (birth != null) d[EmployeeImportColumns.BirthDate] = birth;
            return d;
        }

        [Test]
        public void Import_IsDenied_ForAnUnauthorizedRole_AndWritesZeroRows()
        {
            // A read-only, enforced context: no EditEmployees permission.
            var denied = new EmployeeImportExportService(_uow, new EmployeeValidator(),
                new NoPermAccess());

            ImportTable table = Table(Person("BENALI", "Karim"), Person("ZERAD", "Sara"));

            Assert.Throws<OptiPaie.Core.Security.AccessDeniedException>(
                () => denied.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "staff.xlsx"));

            // Nothing was written — not a single row.
            Assert.That(_employees.GetByCompany(_companyId, true).Count, Is.EqualTo(0));
        }

        private sealed class NoPermAccess : OptiPaie.Core.Security.IAccessContext
        {
            public bool IsEnforced => true;
            public OptiPaie.Core.Enums.UserRole CurrentRole => OptiPaie.Core.Enums.UserRole.ReadOnly;
            public bool IsOwner => false;
            public long? CurrentUserId => null;
        }

        private ImportTable Table(params IDictionary<string, string>[] people)
        {
            return new ImportTable(Headers(), people.Select(Row).ToList());
        }

        private List<Employee> ActiveEmployees(long companyId)
        {
            using (IUnitOfWork uow = _uow.Create()) return uow.Employees.GetByCompany(companyId, true).ToList();
        }

        // ---------------------------------------------------------------- tests

        [Test]
        public void Import200FromTemplate_AllCreated_CorrectValues_CorrectCompany()
        {
            var people = new List<IDictionary<string, string>>();
            for (int i = 1; i <= 200; i++)
                people.Add(Person("NOM" + i, "Prenom" + i, "2021-06-15", (40000 + i).ToString(), nss: (100000000000 + i).ToString()));
            ImportTable table = Table(people.ToArray());

            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.MissingColumns, Is.Empty);
            Assert.That(preview.NewCount, Is.EqualTo(200));
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            Assert.That(preview.CanImport, Is.True);

            Result<ImportSummary> result = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "staff.xlsx");
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(result.Value.Created, Is.EqualTo(200));

            List<Employee> all = ActiveEmployees(_companyId);
            Assert.That(all.Count, Is.EqualTo(200));
            Assert.That(all.All(e => e.CompanyId == _companyId), Is.True, "every imported employee belongs to the active company");
            Employee sample = all.First(e => e.LastNameFr == "NOM42");
            Assert.That(sample.FirstNameFr, Is.EqualTo("Prenom42"));
            Assert.That(sample.BaseSalary, Is.EqualTo(40042m));
            Assert.That(sample.HireDate.Date, Is.EqualTo(new DateTime(2021, 6, 15)));

            // Each imported employee got a draft contract (parity with manual entry).
            using (IUnitOfWork uow = _uow.Create())
            {
                int withContract = all.Count(e => uow.Contracts.GetByEmployee(e.Id).Any(c => c.Status == ContractStatus.Active));
                Assert.That(withContract, Is.EqualTo(200), "each imported employee still employed gets an ACTIVE contract (1.53.0)");
            }
        }

        /// <summary>
        /// 1.65.0 (owner's rule): the payslip is always French. 1.66.1: that rule COMPLETES the record, it never refuses
        /// it - an Arabic name in the French column creates the employee, the Arabic name stands in, and his card asks
        /// for the French form. (Old expectation, 1.65.0-1.66.0: ErrorCount 1, only « ZERAD » created.)
        /// </summary>
        [Test]
        public void A_name_in_Arabic_letters_in_the_French_column_creates_the_employee_and_asks_for_the_French_form()
        {
            IDictionary<string, string> arabic = Person("بن علي", "كريم");
            ImportTable table = Table(Person("ZERAD", "Sara"), arabic);

            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            Assert.That(preview.Rows.Single(r => r.RowNumber == 3).Notes.Select(n => n.Message), Has.Some.Contains("lettres françaises"));

            Result<ImportSummary> result = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "staff.xlsx");
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(ActiveEmployees(_companyId).Select(e => e.LastNameFr), Is.EquivalentTo(new[] { "ZERAD", "بن علي" }));
            Employee ar = ActiveEmployees(_companyId).Single(e => e.LastNameFr == "بن علي");
            Assert.That(ar.LastNameAr, Is.EqualTo("بن علي"), "the Arabic name is kept in the Arabic field too");
            Assert.That(_employees.ToCheck(ar.Id), Does.Contain("lettres françaises"));
        }

        [Test]
        public void An_employee_already_saved_with_an_Arabic_name_can_still_be_changed()
        {
            // saved before 1.65.0: straight in the table
            long id;
            using (var uow = _uow.Create())
                id = uow.Employees.Insert(new Employee
                {
                    CompanyId = _companyId, LastNameFr = "بن علي", FirstNameFr = "كريم", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2022, 1, 1), BaseSalary = 50000m, IsActive = true
                });
            Employee e = _employees.Get(id);
            e.BaseSalary = 52000m;
            Result saved = _employees.Update(e);
            Assert.That(saved.IsSuccess, Is.True, saved.Error);
            Assert.That(_employees.Get(id).LastNameFr, Is.EqualTo("بن علي"), "the name stays as it was typed");
        }

        [Test]
        public void FileWithErrors_ImportsTheGoodRows_AndListsEachBadRowWithItsColumn()
        {
            var people = new List<IDictionary<string, string>>();
            for (int i = 1; i <= 60; i++) people.Add(Person("NOM" + i, "Prenom" + i));
            // Row 3 (file row 4): missing last name. Row 17 (row 18): bad salary. Row 50 (row 51): bad date.
            people[2][EmployeeImportColumns.LastNameFr] = "";
            people[16][EmployeeImportColumns.BaseSalary] = "abc";
            people[49][EmployeeImportColumns.HireDate] = "32/13/2020";
            ImportTable table = Table(people.ToArray());

            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            // 1.68.0 (was: 3 refused, 57 created): only the row without a name stops; the bad salary and the bad date
            // are completed (0 / today), noted on their row, and their contract waits as a draft - never paid on a guess.
            Assert.That(preview.ErrorCount, Is.EqualTo(1));
            Assert.That(preview.NewCount, Is.EqualTo(59));
            Assert.That(preview.CanImport, Is.True, "rows with a problem no longer block the others (1.53.0)");
            // file rows are 2-based (header = row 1)
            Assert.That(preview.Issues.Single().RowNumber, Is.EqualTo(4), "missing last name reported on its row");
            Assert.That(preview.Rows.Single(r => r.RowNumber == 18).Notes.Any(), Is.True, "bad salary noted on its row");
            Assert.That(preview.Rows.Single(r => r.RowNumber == 51).Notes.Any(), Is.True, "bad date noted on its row");
            Assert.That(preview.Issues.All(x => !string.IsNullOrWhiteSpace(x.Column)), Is.True, "each issue names a column");
            Assert.That(preview.Rows.SelectMany(r => r.Notes).All(x => !string.IsNullOrWhiteSpace(x.Column)), Is.True, "each note names a column");

            Result<ImportSummary> result = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "bad.xlsx");
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(result.Value.Created, Is.EqualTo(59));
            Assert.That(result.Value.NotImported, Is.EqualTo(1));
            Assert.That(result.Value.ActiveContracts, Is.EqualTo(57), "the two completed rows wait with a draft contract");
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(59), "every row with a name was written");
            Employee nom17 = ActiveEmployees(_companyId).Single(e => e.LastNameFr == "NOM17");
            Assert.That(nom17.BaseSalary, Is.EqualTo(0m), "the unreadable salary is 0, to finish in his file");

            // The user fixes the nameless row and imports the SAME file again: only it is added.
            people[2][EmployeeImportColumns.LastNameFr] = "NOM3";
            Result<ImportSummary> again = _io.Commit(_companyId, Table(people.ToArray()), null, DuplicateResolution.SkipDuplicates, "bad.xlsx");
            Assert.That(again.IsSuccess, Is.True, again.Error);
            Assert.That(again.Value.Created, Is.EqualTo(1));
            Assert.That(again.Value.SkippedDuplicates, Is.EqualTo(59));
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(60), "no duplicate on re-import");
        }

        [Test]
        public void Duplicate_AgainstExisting_IsSkipped_NeverDuplicated()
        {
            _io.Commit(_companyId, Table(Person("BENALI", "Karim", nss: "123456789012")), null, DuplicateResolution.SkipDuplicates, "a.xlsx");

            // Same NSS, different typed name → still the same person.
            ImportTable again = Table(
                Person("BENALI", "Karim", nss: "123456789012"),
                Person("NOUVEAU", "Salah", nss: "999888777666"));

            ImportPreview preview = _io.BuildPreview(_companyId, again, null);
            Assert.That(preview.DuplicateCount, Is.EqualTo(1));
            Assert.That(preview.NewCount, Is.EqualTo(1));

            Result<ImportSummary> skip = _io.Commit(_companyId, again, null, DuplicateResolution.SkipDuplicates, "a.xlsx");
            Assert.That(skip.IsSuccess, Is.True, skip.Error);
            Assert.That(skip.Value.Created, Is.EqualTo(1));
            Assert.That(skip.Value.SkippedDuplicates, Is.EqualTo(1));
            Assert.That(ActiveEmployees(_companyId).Count(e => e.Nss == "123456789012"), Is.EqualTo(1), "never duplicated");
        }

        [Test]
        public void Duplicate_WithStopResolution_WritesNothing()
        {
            _io.Commit(_companyId, Table(Person("BENALI", "Karim", nss: "123456789012")), null, DuplicateResolution.SkipDuplicates, "a.xlsx");
            int before = ActiveEmployees(_companyId).Count;

            ImportTable again = Table(
                Person("BENALI", "Karim", nss: "123456789012"),
                Person("NOUVEAU", "Salah", nss: "999888777666"));

            Result<ImportSummary> stop = _io.Commit(_companyId, again, null, DuplicateResolution.Stop, "a.xlsx");
            Assert.That(stop.IsSuccess, Is.False, "Stop refuses when duplicates exist");
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(before), "nothing written on Stop");
        }

        [Test]
        public void DuplicateWithinFile_IsDetected()
        {
            ImportTable table = Table(
                Person("AaA", "Bbb", nss: "111222333444"),
                Person("AaA", "Bbb", nss: "111222333444"));
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.NewCount, Is.EqualTo(1));
            Assert.That(preview.DuplicateCount, Is.EqualTo(1));
        }

        [Test]
        public void UnusualLengthIdentifiers_AreAccepted()
        {
            // NSS / national id of odd lengths must NOT be rejected (import matches manual entry).
            ImportTable table = Table(new Dictionary<string, string>
            {
                [EmployeeImportColumns.LastNameFr] = "ODD",
                [EmployeeImportColumns.FirstNameFr] = "Length",
                [EmployeeImportColumns.HireDate] = "2022-01-01",
                [EmployeeImportColumns.BaseSalary] = "30000",
                [EmployeeImportColumns.Nss] = "7",                        // 1 digit
                [EmployeeImportColumns.NationalId] = "123456789012345678", // 18 digits
            });
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            Result<ImportSummary> result = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "odd.xlsx");
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(ActiveEmployees(_companyId).Single().Nss, Is.EqualTo("7"));
        }

        [Test]
        public void ExportThenReimport_RoundTrips_NoLoss_NoDuplicates()
        {
            _io.Commit(_companyId, Table(
                Person("BENALI", "Karim", "2019-03-01", "55000", nss: "123456789012", birth: "1985-05-20"),
                Person("CHERIF", "Amine", "2020-11-10", "47250.50", nss: "222333444555")),
                null, DuplicateResolution.SkipDuplicates, "seed.xlsx");

            string file = Path.Combine(_dir, "export.xlsx");
            _io.Export(_companyId, file, ImportFileFormat.Xlsx);
            Assert.That(File.Exists(file), Is.True);

            ImportTable reread = _io.Read(file);
            Assert.That(reread.Rows.Count, Is.EqualTo(2));

            // Re-importing the exact export detects both as duplicates → creates nothing.
            ImportPreview preview = _io.BuildPreview(_companyId, reread, null);
            Assert.That(preview.DuplicateCount, Is.EqualTo(2), "an export re-imports as all-duplicate");
            Assert.That(preview.NewCount, Is.EqualTo(0));

            Result<ImportSummary> result = _io.Commit(_companyId, reread, null, DuplicateResolution.SkipDuplicates, "export.xlsx");
            Assert.That(result.IsSuccess, Is.True, result.Error);
            Assert.That(result.Value.Created, Is.EqualTo(0));
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(2), "no duplicates created on round-trip");

            // Values survived the round-trip.
            Employee karim = ActiveEmployees(_companyId).First(e => e.LastNameFr == "BENALI");
            Assert.That(karim.BaseSalary, Is.EqualTo(55000m));
            Assert.That(karim.BirthDate.Value.Date, Is.EqualTo(new DateTime(1985, 5, 20)));
        }

        [Test]
        public void Import_CannotTouchAnotherCompany()
        {
            long other = _companies.Create(new Company { NameFr = "SARL Autre", Nif = "111111111111111" }).Value;
            _io.Commit(other, Table(Person("EXISTANT", "Autre", nss: "555555555555")), null, DuplicateResolution.SkipDuplicates, "o.xlsx");

            // Import the same NSS into OUR company: must be NEW here (duplicate scope is per-company),
            // and must not appear in, or alter, the other company.
            ImportTable table = Table(Person("EXISTANT", "Autre", nss: "555555555555"));
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.NewCount, Is.EqualTo(1), "another company's employee is not a duplicate here");

            _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "o.xlsx");
            Assert.That(ActiveEmployees(other).Count, Is.EqualTo(1), "the other company is unchanged");
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(1));
        }

        [Test]
        public void ExistingEmployees_AreUnaffectedByImport()
        {
            Result<long> created = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = "ANCIEN", FirstNameFr = "Employe",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = new DateTime(2015, 1, 1), BaseSalary = 99000m, IsActive = true
            });
            Assert.That(created.IsSuccess, Is.True, created.Error);
            long existingId = created.Value;

            _io.Commit(_companyId, Table(Person("NOUVEAU", "Recrue")), null, DuplicateResolution.SkipDuplicates, "n.xlsx");

            Employee existing = _employees.Get(existingId);
            Assert.That(existing.BaseSalary, Is.EqualTo(99000m), "existing employee untouched");
            Assert.That(existing.LastNameFr, Is.EqualTo("ANCIEN"));
            Assert.That(ActiveEmployees(_companyId).Count, Is.EqualTo(2));
        }

        [Test]
        public void Template_HasEveryExpectedColumn_AndOneExampleRow()
        {
            string file = Path.Combine(_dir, "template.xlsx");
            _io.WriteTemplate(file, ImportFileFormat.Xlsx);
            ImportTable t = _io.Read(file);
            Assert.That(t.Headers.Count, Is.EqualTo(_io.Columns.Count));
            Assert.That(t.Rows.Count, Is.EqualTo(1), "exactly one example row");
            // The template re-imports cleanly as one new employee (the example is valid).
            ImportPreview preview = _io.BuildPreview(_companyId, t, null);
            Assert.That(preview.MissingColumns, Is.Empty);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
        }

        [Test]
        public void CsvRoundTrips_Too()
        {
            _io.Commit(_companyId, Table(Person("CSV", "Test", nss: "321321321321")), null, DuplicateResolution.SkipDuplicates, "s.xlsx");
            string file = Path.Combine(_dir, "export.csv");
            _io.Export(_companyId, file, ImportFileFormat.Csv);
            ImportTable reread = _io.Read(file);
            ImportPreview preview = _io.BuildPreview(_companyId, reread, null);
            Assert.That(preview.DuplicateCount, Is.EqualTo(1), "csv export re-imports as duplicate");
        }
    }
}
