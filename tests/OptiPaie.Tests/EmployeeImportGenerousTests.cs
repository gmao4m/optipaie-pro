using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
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
    /// 1.68.0 - the employee import never stops on a value. Only the family name and the first name are required;
    /// everything else the file cannot give is completed and noted on its row. Proofs P2-P9 of the import brief.
    /// </summary>
    [TestFixture]
    public sealed class EmployeeImportGenerousTests
    {
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private EmployeeImportExportService _io;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-import-gen-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            var companies = new CompanyService(_uow, new CompanyValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _io = new EmployeeImportExportService(_uow, new EmployeeValidator(), OptiPaie.Core.Security.AccessContext.Unrestricted);
            _companyId = companies.Create(new Company { NameFr = "SARL Import", Nif = "000000000000000" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private List<Employee> All() => _employees.GetByCompany(_companyId, true).ToList();

        private static string H(string key) => EmployeeImportColumns.ByKey(key).Header;

        /// <summary>A real .xlsx written by Excel's own library: header row, then each row's cells as text.</summary>
        private string Xlsx(string name, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<object>> rows, Action<IXLWorksheet> tweak = null)
        {
            string path = Path.Combine(_dir, name);
            using (var wb = new XLWorkbook())
            {
                IXLWorksheet ws = wb.AddWorksheet("Employés");
                for (int c = 0; c < headers.Count; c++) ws.Cell(1, c + 1).SetValue(headers[c]);
                int r = 2;
                foreach (IReadOnlyList<object> row in rows)
                {
                    for (int c = 0; c < row.Count; c++)
                    {
                        object v = row[c];
                        IXLCell cell = ws.Cell(r, c + 1);
                        if (v == null) continue;
                        if (v is DateTime d) cell.SetValue(d);
                        else if (v is double n) cell.SetValue(n);
                        else if (v is int i) cell.SetValue(i);
                        else cell.SetValue(v.ToString());
                    }
                    r++;
                }
                tweak?.Invoke(ws);
                wb.SaveAs(path);
            }
            return path;
        }

        // ------------------------------------------------------------------ P2 - our own template comes back in

        [Test]
        public void P2_the_programs_own_template_filled_as_its_headings_say_imports_with_zero_errors_and_zero_completed_values()
        {
            string template = Path.Combine(_dir, "modele.xlsx");
            _io.WriteTemplate(template, ImportFileFormat.Xlsx);
            ImportTable t = _io.Read(template);
            Assert.That(t.Headers, Is.EqualTo(EmployeeImportColumns.All.Select(c => c.Header).ToList()), "the template prints every column the import reads");

            // Fill it the way a person reads the headings and the words the program itself shows on screen.
            var rows = new List<IReadOnlyList<string>> { t.Rows[0] };
            var screen = new Dictionary<string, string>
            {
                [EmployeeImportColumns.LastNameFr] = "ZERAD", [EmployeeImportColumns.FirstNameFr] = "Sara",
                [EmployeeImportColumns.Gender] = "Féminin", [EmployeeImportColumns.BirthDate] = "1990-07-21",
                [EmployeeImportColumns.Nss] = "000123456789", [EmployeeImportColumns.HireDate] = "2021-02-01",
                [EmployeeImportColumns.Contract] = "CDD", [EmployeeImportColumns.ContractEnd] = "2027-01-31",
                [EmployeeImportColumns.Marital] = "Célibataire", [EmployeeImportColumns.Dependents] = "0",
                [EmployeeImportColumns.BaseSalary] = "42 000,00", [EmployeeImportColumns.Payment] = "Virement bancaire",
                [EmployeeImportColumns.Active] = "Oui", [EmployeeImportColumns.Panier] = "4 400,00",
                [EmployeeImportColumns.Transport] = "4400", [EmployeeImportColumns.Kind] = "Avec contrat",
            };
            rows.Add(EmployeeImportColumns.All.Select(c => screen.TryGetValue(c.Key, out string v) ? v : string.Empty).ToList());
            var filled = new ImportTable(t.Headers, rows);

            ImportPreview preview = _io.BuildPreview(_companyId, filled, null);
            string notes = string.Join("\n", preview.Rows.SelectMany(r => r.Notes).Select(n => n.RowNumber + " " + n.Column + " " + n.Message));
            Assert.That(preview.ErrorCount, Is.EqualTo(0), string.Join("\n", preview.Issues.Select(i => i.Message)));
            Assert.That(preview.CompletedCount, Is.EqualTo(0), notes);
            Assert.That(preview.IgnoredColumns, Is.Empty);
            Assert.That(preview.NewCount, Is.EqualTo(2));

            Result<ImportSummary> done = _io.Commit(_companyId, filled, null, DuplicateResolution.SkipDuplicates, "modele.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.ActiveContracts, Is.EqualTo(2));
            Employee sara = All().Single(e => e.LastNameFr == "ZERAD");
            Assert.That(sara.Gender, Is.EqualTo(Gender.Female));
            Assert.That(sara.Nss, Is.EqualTo("000123456789"));
            Assert.That(sara.BaseSalary, Is.EqualTo(42000m));
            Assert.That(sara.PaymentMode, Is.EqualTo(PaymentMode.BankTransfer));

            // Panier and transport became his standing primes (a fixed monthly amount).
            using (IUnitOfWork uow = _uow.Create())
            {
                List<PayrollElement> els = uow.PayrollElements.GetAll().ToList();
                long panier = els.Single(x => x.InternalCode == "PRIME_PANIER").Id;
                long transport = els.Single(x => x.InternalCode == "PRIME_TRANSPORT").Id;
                Assert.That(uow.EmployeeElements.GetByEmployeeAndElement(sara.Id, panier).Amount, Is.EqualTo(4400m));
                Assert.That(uow.EmployeeElements.GetByEmployeeAndElement(sara.Id, transport).Amount, Is.EqualTo(4400m));
            }

            // And the export of what was imported comes back in too: everything already present, nothing ignored.
            string export = Path.Combine(_dir, "export.xlsx");
            _io.Export(_companyId, export, ImportFileFormat.Xlsx);
            ImportPreview back = _io.BuildPreview(_companyId, _io.Read(export), null);
            Assert.That(new[] { back.NewCount, back.DuplicateCount, back.ErrorCount }, Is.EqualTo(new[] { 0, 2, 0 }));
            Assert.That(back.IgnoredColumns, Is.Empty);
        }

        // ------------------------------------------------------------------ the customer's case, rebuilt with no personal data

        [Test]
        public void The_customers_words_Masculin_Feminin_VIR_and_non_defini_create_every_employee()
        {
            var headers = EmployeeImportColumns.All.Select(c => c.Header).ToList();
            object[] Row(string last, string sexe) => EmployeeImportColumns.All.Select(c =>
            {
                switch (c.Key)
                {
                    case EmployeeImportColumns.LastNameFr: return (object)last;
                    case EmployeeImportColumns.FirstNameFr: return "Prenom";
                    case EmployeeImportColumns.Gender: return sexe;
                    case EmployeeImportColumns.BirthDate: return new DateTime(1990, 5, 4);
                    case EmployeeImportColumns.HireDate: return new DateTime(2022, 3, 1);
                    case EmployeeImportColumns.Contract: return "CDI";
                    case EmployeeImportColumns.Marital: return "Marié(e)";
                    case EmployeeImportColumns.Dependents: return "غير محدد";
                    case EmployeeImportColumns.BaseSalary: return 45000;
                    case EmployeeImportColumns.Payment: return "VIR";
                    case EmployeeImportColumns.Active: return "Oui";
                    case EmployeeImportColumns.ContractEnd: return "غير محدد";
                    default: return null;
                }
            }).ToArray();
            string path = Xlsx("client.xlsx", headers, new[] { Row("UN", "Masculin"), Row("DEUX", "Féminin"), Row("TROIS", "Féminin ") });

            ImportPreview preview = _io.BuildPreview(_companyId, _io.Read(path), null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0), string.Join("\n", preview.Issues.Select(i => i.Message)));
            Assert.That(preview.NewCount, Is.EqualTo(3));
            Assert.That(preview.CompletedCount, Is.EqualTo(0), "« غير محدد » means « not given »: an empty cell, nothing to note");
            Result<ImportSummary> done = _io.Commit(_companyId, _io.Read(path), null, DuplicateResolution.SkipDuplicates, "client.xlsx");
            Assert.That(done.Value.Created, Is.EqualTo(3));
            Assert.That(done.Value.ActiveContracts, Is.EqualTo(3));
            Assert.That(All().Select(e => e.Gender), Is.EquivalentTo(new[] { Gender.Male, Gender.Female, Gender.Female }));
            Assert.That(All().All(e => e.PaymentMode == PaymentMode.BankTransfer && e.Dependents == 0), Is.True);
        }

        // ------------------------------------------------------------------ P3 - every way of writing the sex

        [Test]
        public void P3_every_accepted_spelling_of_the_sex_is_read_and_three_nonsense_values_still_create_the_employee()
        {
            string[] men = { "Masculin", "Masculine", "Homme", "H", "M", "Mâle", "Male", "1", "ذكر", "مذكر", "رجل", "MASCULIN", "homme", "  Masculin  " };
            string[] women = { "Féminin", "Feminin", "Femme", "F", "Female", "2", "أنثى", "مؤنث", "امرأة", "FÉMININ", "femme", "Féminine" };
            string[] nonsense = { "xyz", "?", "Autre" };
            var rows = new List<IReadOnlyList<string>>();
            int n = 0;
            foreach (string s in men.Concat(women).Concat(nonsense))
            {
                n++;
                rows.Add(new[] { "NOM" + n, "Prenom", s });
            }
            var table = new ImportTable(new[] { "Nom", "Prénom", "Sexe" }, rows);

            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            Assert.That(preview.NewCount, Is.EqualTo(rows.Count), "every row creates an employee");
            List<ImportIssue> sexNotes = preview.Rows.SelectMany(r => r.Notes).Where(x => x.Column == H(EmployeeImportColumns.Gender)).ToList();
            Assert.That(sexNotes.Select(x => x.RowNumber), Is.EquivalentTo(new[] { rows.Count - 1, rows.Count, rows.Count + 1 }), "only the three nonsense rows are noted");

            Result<ImportSummary> done = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "sexe.xlsx");
            Assert.That(done.Value.Created, Is.EqualTo(rows.Count));
            Dictionary<string, Gender> byName = All().ToDictionary(e => e.LastNameFr, e => e.Gender);
            for (int i = 1; i <= men.Length; i++) Assert.That(byName["NOM" + i], Is.EqualTo(Gender.Male), men[i - 1]);
            for (int i = 0; i < women.Length; i++) Assert.That(byName["NOM" + (men.Length + i + 1)], Is.EqualTo(Gender.Female), women[i]);
        }

        // ------------------------------------------------------------------ 1.66.1 - a sex never given stays on the card

        [Test]
        public void A_sex_never_given_is_Homme_listed_by_row_and_kept_on_the_employees_card_until_it_is_saved()
        {
            // Rows 2-3: blank cell; row 4: unreadable; row 5: given. Then a file with no « Sexe » column at all.
            var table = new ImportTable(new[] { "Nom", "Prénom", "Sexe" }, new List<IReadOnlyList<string>>
            {
                new[] { "BLANC", "Un", "" }, new[] { "VIDE", "Deux", "   " }, new[] { "FLOU", "Trois", "xyz" }, new[] { "DONNE", "Quatre", "Femme" }
            });
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            List<int> sexRows = preview.Rows.SelectMany(r => r.Notes).Where(x => x.Column == H(EmployeeImportColumns.Gender)).Select(x => x.RowNumber).ToList();
            Assert.That(sexRows, Is.EquivalentTo(new[] { 2, 3, 4 }), "every sex not given or unreadable is listed by its row");

            Result<ImportSummary> done = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "sexe.xlsx");
            Assert.That(done.Value.Created, Is.EqualTo(4));
            Assert.That(done.Value.Rows.Where(r => r.Notes.Any(n => n.Column == H(EmployeeImportColumns.Gender))).Select(r => r.RowNumber),
                Is.EquivalentTo(new[] { 2, 3, 4 }), "the after-import list names the same rows");

            foreach (Employee e in All())
            {
                string onCard = _employees.ToCheck(e.Id);
                if (e.LastNameFr == "DONNE")
                {
                    Assert.That(e.Gender, Is.EqualTo(Gender.Female));
                    Assert.That(onCard, Does.Not.Contain("Sexe"), "the sex was given: nothing about it on his card");
                    continue;
                }
                Assert.That(e.Gender, Is.EqualTo(Gender.Male), e.LastNameFr);
                Assert.That(onCard, Does.Contain("Sexe").And.Contain("à vérifier"), e.LastNameFr + ": the note lives on his card");
            }

            // Seen and saved: the card no longer shows it.
            Employee blanc = All().Single(e => e.LastNameFr == "BLANC");
            _employees.ClearToCheck(blanc.Id);
            Assert.That(_employees.ToCheck(blanc.Id), Is.Empty);

            // No « Sexe » column at all: every row is listed and every card carries it.
            var noColumn = new ImportTable(new[] { "Nom", "Prénom" }, new List<IReadOnlyList<string>> { new[] { "SANSCOL", "Cinq" }, new[] { "SANSCOL", "Six" } });
            Result<ImportSummary> second = _io.Commit(_companyId, noColumn, null, DuplicateResolution.SkipDuplicates, "sans-sexe.xlsx");
            Assert.That(second.Value.Created, Is.EqualTo(2));
            Assert.That(second.Value.Rows.Count(r => r.Notes.Any(n => n.Column == H(EmployeeImportColumns.Gender))), Is.EqualTo(2));
            foreach (Employee e in All().Where(e => e.LastNameFr == "SANSCOL"))
                Assert.That(_employees.ToCheck(e.Id), Does.Contain("Sexe"));
        }

        // ------------------------------------------------------------------ 1.66.1 - a list written in Arabic

        private static readonly string[] ArabicHeaders = { "Nom (arabe)", "Prénom (arabe)", "Sexe", "Date de recrutement", "Salaire de base" };

        [Test]
        public void A_file_where_every_employee_has_only_an_Arabic_name_creates_every_employee_and_lists_them_all()
        {
            var rows = new List<IReadOnlyList<object>>
            {
                new object[] { "بن علي", "كريم", "ذكر", new DateTime(2024, 3, 1), 45000.0 },
                new object[] { "بوزيد", "سارة", "أنثى", new DateTime(2023, 9, 15), 52000.0 },
                new object[] { "حداد", "يوسف", "ذكر", new DateTime(2025, 1, 6), 38000.0 },
                new object[] { "مرابط", "أمينة", "أنثى", new DateTime(2022, 11, 2), 61000.0 },
            };
            string path = Xlsx("arabe.xlsx", ArabicHeaders, rows);

            ImportPreview preview = _io.BuildPreview(_companyId, _io.Read(path), null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0), "no row is refused for a name written in Arabic: "
                + string.Join(" | ", preview.Rows.SelectMany(r => r.Issues).Select(i => i.RowNumber + " " + i.Column + " " + i.Message)));
            Assert.That(preview.NewCount, Is.EqualTo(4));

            Result<ImportSummary> done = _io.Commit(_companyId, _io.Read(path), null, DuplicateResolution.SkipDuplicates, "arabe.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.Created, Is.EqualTo(4));
            Assert.That(done.Value.Rows.Where(r => r.Notes.Any(n => n.Message.Contains("lettres françaises"))).Select(r => r.RowNumber),
                Is.EquivalentTo(new[] { 2, 3, 4, 5 }), "every one is listed as needing a French form");

            foreach (Employee e in All())
            {
                Assert.That(e.LastNameAr, Is.Not.Empty, "the Arabic name is stored in the Arabic fields");
                Assert.That(e.FirstNameAr, Is.Not.Empty);
                Assert.That(e.FrenchNameIsArabic(), Is.True, "the Arabic name stands in until the French form is typed");
                Assert.That(_employees.ToCheck(e.Id), Does.Contain("lettres françaises"), "his card says it");
            }
        }

        [Test]
        public void A_file_mixing_French_only_Arabic_only_and_both_creates_all_three_and_lists_only_the_Arabic_only_one()
        {
            var headers = new[] { "Nom", "Prénom", "Nom (arabe)", "Prénom (arabe)", "Sexe" };
            var table = new ImportTable(headers, new List<IReadOnlyList<string>>
            {
                new[] { "BENALI", "Karim", "", "", "Homme" },         // French only
                new[] { "", "", "بوزيد", "سارة", "Femme" },           // Arabic only
                new[] { "HADDAD", "Youcef", "حداد", "يوسف", "Homme" }, // both
                new[] { "مرابط", "أمينة", "", "", "Femme" },          // Arabic typed in the French columns
                new[] { "", "", "", "", "Homme" },                    // no name in any script: the one refusal
            });

            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(1), "only the row with no name at all is refused");
            Assert.That(preview.Rows.Single(r => r.Status == ImportRowStatus.Error).RowNumber, Is.EqualTo(6));

            Result<ImportSummary> done = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "mixte.xlsx");
            Assert.That(done.Value.Created, Is.EqualTo(4));
            List<Employee> all = All();
            Employee fr = all.Single(e => e.LastNameFr == "BENALI");
            Employee both = all.Single(e => e.LastNameFr == "HADDAD");
            Employee ar = all.Single(e => e.LastNameAr == "بوزيد");
            Employee typed = all.Single(e => e.LastNameAr == "مرابط");
            Assert.That(fr.FrenchNameIsArabic() || both.FrenchNameIsArabic(), Is.False);
            Assert.That(both.LastNameAr, Is.EqualTo("حداد"));
            Assert.That(ar.FrenchNameIsArabic(), Is.True);
            Assert.That(typed.FirstNameAr, Is.EqualTo("أمينة"), "Arabic typed in the French column moves to the Arabic name");
            Assert.That(_employees.ToCheck(fr.Id), Does.Not.Contain("lettres françaises"));
            Assert.That(_employees.ToCheck(both.Id), Does.Not.Contain("lettres françaises"));
            Assert.That(_employees.ToCheck(ar.Id), Does.Contain("lettres françaises"));
            Assert.That(_employees.ToCheck(typed.Id), Does.Contain("lettres françaises"));
        }

        // ------------------------------------------------------------------ P4 - only the titles

        [Test]
        public void P4_a_file_with_only_its_titles_reads_without_a_crash_and_the_import_says_why_in_one_sentence()
        {
            string path = Xlsx("vide.xlsx", EmployeeImportColumns.All.Select(c => c.Header).ToList(), new List<IReadOnlyList<object>>());
            ImportTable t = _io.Read(path);
            ImportPreview preview = _io.BuildPreview(_companyId, t, null);
            Assert.That(preview.TotalRows, Is.EqualTo(0));
            Result<ImportSummary> done = _io.Commit(_companyId, t, null, DuplicateResolution.SkipDuplicates, "vide.xlsx");
            Assert.That(done.IsSuccess, Is.False);
            Assert.That(done.Error, Does.StartWith("Le fichier ne contient aucune ligne d'employé"));
            Assert.That(All(), Is.Empty);
        }

        // ------------------------------------------------------------------ P5 - no titles, titles in another order

        [Test]
        public void P5_a_file_with_no_title_row_keeps_its_first_employee_and_the_mapping_lets_it_through()
        {
            string path = Xlsx("sans-titres.xlsx", new[] { "BENALI", "Karim", "15/03/2020", "50000" },
                new[] { new object[] { "ZERAD", "Sara", "01/09/2021", "42000" } });
            ImportTable t = EmployeeImportExportService.ForEmployees(_io.Read(path));
            Assert.That(t.Headers, Is.EqualTo(new[] { "Colonne A", "Colonne B", "Colonne C", "Colonne D" }));
            Assert.That(t.Rows.Count, Is.EqualTo(2), "the first employee is not lost as a title row");

            ImportPreview unmapped = _io.BuildPreview(_companyId, t, null);
            Assert.That(unmapped.MissingColumns.Count, Is.EqualTo(2), "the screen asks for the name columns");

            var map = new Dictionary<string, string>
            {
                [EmployeeImportColumns.LastNameFr] = "Colonne A", [EmployeeImportColumns.FirstNameFr] = "Colonne B",
                [EmployeeImportColumns.HireDate] = "Colonne C", [EmployeeImportColumns.BaseSalary] = "Colonne D",
            };
            Result<ImportSummary> done = _io.Commit(_companyId, t, map, DuplicateResolution.SkipDuplicates, "sans-titres.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.Created, Is.EqualTo(2));
            Assert.That(All().Single(e => e.LastNameFr == "BENALI").HireDate.Date, Is.EqualTo(new DateTime(2020, 3, 15)));

            // A normal file is never changed by that check.
            ImportTable normal = new ImportTable(new[] { "Nom", "Prénom" }, new List<IReadOnlyList<string>> { new[] { "A", "B" } });
            Assert.That(EmployeeImportExportService.ForEmployees(normal), Is.SameAs(normal));
        }

        [Test]
        public void P5_titles_in_another_order_match_by_name()
        {
            var table = new ImportTable(new[] { "Salaire de base", "Sexe", "Prénom", "Date de recrutement", "Nom" },
                new List<IReadOnlyList<string>> { new[] { "50000", "Femme", "Sara", "2021-09-01", "ZERAD" } });
            Result<ImportSummary> done = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "ordre.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Employee e = All().Single();
            Assert.That(new object[] { e.LastNameFr, e.FirstNameFr, e.Gender, e.BaseSalary }, Is.EqualTo(new object[] { "ZERAD", "Sara", Gender.Female, 50000m }));
            Assert.That(done.Value.ActiveContracts, Is.EqualTo(1));
        }

        // ------------------------------------------------------------------ P6 - identifiers keep every character

        [Test]
        public void P6_identifiers_keep_their_leading_zeros_byte_for_byte()
        {
            const string twelve = "000412345678";        // 12 digits beginning with three zeros (made up)
            const string eighteen = "000123456789012345"; // 18 digits: beyond a double's 15 exact digits
            var headers = new[] { "Nom", "Prénom", "N° sécurité sociale", "N° pièce d'identité", "RIB" };
            string path = Xlsx("ids.xlsx", headers, new[]
            {
                new object[] { "TEXTE", "A", twelve, eighteen, "007 99999 0000012345 67" },  // text cells, as the customer's file
                new object[] { "APOS", "B", "'" + "000512345678", "'" + eighteen.Replace("0001", "0002"), "" },
                new object[] { "FORMAT", "C", 712345678d, 0d, "" },                          // numbers shown with a zero-pad format
                new object[] { "NOMBRE", "D", 612345678d, 123456789012345678d, "" },         // plain numbers
            }, ws =>
            {
                ws.Cell(4, 3).Style.NumberFormat.Format = "000000000000";
                ws.Cell(4, 4).Style.NumberFormat.Format = "000000000000";
            });

            ImportTable t = _io.Read(path);
            ImportPreview preview = _io.BuildPreview(_companyId, t, null);
            Result<ImportSummary> done = _io.Commit(_companyId, t, null, DuplicateResolution.SkipDuplicates, "ids.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Dictionary<string, Employee> e = All().ToDictionary(x => x.LastNameFr);

            Assert.That(e["TEXTE"].Nss, Is.EqualTo(twelve));
            Assert.That(e["TEXTE"].NationalId, Is.EqualTo(eighteen));
            Assert.That(e["TEXTE"].Rib, Is.EqualTo("007 99999 0000012345 67"), "inner spaces kept as typed");
            Assert.That(e["APOS"].Nss, Is.EqualTo("000512345678"), "Excel's leading apostrophe is removed, the zeros stay");
            Assert.That(e["FORMAT"].Nss, Is.EqualTo("000712345678"), "a number shown with zeros keeps them");
            Assert.That(e["FORMAT"].NationalId, Is.EqualTo("000000000000"));
            Assert.That(e["NOMBRE"].Nss, Is.EqualTo("612345678"), "never « 6,12E+08 »");
            Assert.That(e["NOMBRE"].NationalId, Does.Not.Contain("E"), "never scientific notation");
            // A plain number in an identifier column may already have lost its zeros inside Excel: it is said.
            Assert.That(preview.Rows.Single(r => r.RowNumber == 5).Notes.Any(n => n.Column == H(EmployeeImportColumns.Nss)), Is.True);
            string[] ids = { H(EmployeeImportColumns.Nss), H(EmployeeImportColumns.NationalId), H(EmployeeImportColumns.Rib) };
            Assert.That(preview.Rows.Single(r => r.RowNumber == 2).Notes.Where(n => ids.Contains(n.Column)), Is.Empty, "text identifiers need no note");
        }

        // ------------------------------------------------------------------ P7 - dates

        [Test]
        public void P7_dates_in_every_accepted_form_are_read_day_first_and_the_ambiguous_ones_are_noted()
        {
            var cases = new (string Raw, DateTime Expected, bool Noted)[]
            {
                ("25/12/2020", new DateTime(2020, 12, 25), false),
                ("25-12-2020", new DateTime(2020, 12, 25), false),
                ("2020-12-25", new DateTime(2020, 12, 25), false),
                ("25.12.2020", new DateTime(2020, 12, 25), false),
                ("05/04/2020", new DateTime(2020, 4, 5), true),   // could be 4 May: day first, and said
                ("25/12/20", new DateTime(2020, 12, 25), true),    // two-digit year: said
                ("44190", new DateTime(2020, 12, 25), false),      // an Excel serial written as text
                ("12/25/2020", new DateTime(2020, 12, 25), true),  // month first: impossible day-first, read and said
            };
            var rows = cases.Select((c, i) => (IReadOnlyList<string>)new[] { "D" + i, "P", c.Raw }).ToList();
            var table = new ImportTable(new[] { "Nom", "Prénom", "Date de recrutement" }, rows);
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "dates.xlsx");
            Dictionary<string, Employee> e = All().ToDictionary(x => x.LastNameFr);
            for (int i = 0; i < cases.Length; i++)
            {
                Assert.That(e["D" + i].HireDate.Date, Is.EqualTo(cases[i].Expected), cases[i].Raw);
                bool noted = preview.Rows.Single(r => r.RowNumber == i + 2).Notes.Any(n => n.Column == H(EmployeeImportColumns.HireDate));
                Assert.That(noted, Is.EqualTo(cases[i].Noted), cases[i].Raw);
            }

            // A real Excel date cell (the customer's file) is a date, never ambiguous.
            string path = Xlsx("vraie-date.xlsx", new[] { "Nom", "Prénom", "Date de naissance" }, new[] { new object[] { "CELL", "P", new DateTime(1988, 2, 3) } });
            ImportPreview cell = _io.BuildPreview(_companyId, _io.Read(path), null);
            Assert.That(cell.Rows.Single().Notes.Where(n => n.Column == H(EmployeeImportColumns.BirthDate)), Is.Empty);
        }

        [Test]
        public void An_unreadable_or_future_hire_date_creates_the_employee_with_a_draft_contract()
        {
            var table = new ImportTable(new[] { "Nom", "Prénom", "Date de recrutement", "Salaire de base" },
                new List<IReadOnlyList<string>>
                {
                    new[] { "ILLISIBLE", "P", "hier", "50000" },
                    new[] { "FUTUR", "P", DateTime.Today.AddYears(1).ToString("yyyy-MM-dd"), "50000" },
                    new[] { "SANSSALAIRE", "P", "2020-01-01", "à voir" },
                });
            Result<ImportSummary> done = _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "x.xlsx");
            Assert.That(done.Value.Created, Is.EqualTo(3));
            Assert.That(done.Value.ActiveContracts, Is.EqualTo(0), "nobody is paid on a date or a salary the file did not give");
            Assert.That(done.Value.Rows.Where(r => r.Status == ImportRowStatus.New).All(r => r.Notes.Count > 0), Is.True);
        }

        // ------------------------------------------------------------------ counts and money

        [Test]
        public void Counts_and_money_are_read_generously_and_never_refuse_the_row()
        {
            var table = new ImportTable(new[] { "Nom", "Prénom", "Personnes à charge", "Salaire de base" },
                new List<IReadOnlyList<string>>
                {
                    new[] { "A", "P", "", "50 900" },
                    new[] { "B", "P", "3 enfants", "50900.00" },
                    new[] { "C", "P", "-2", "50 900,00 DA" },
                    new[] { "D", "P", "beaucoup", "50\u00a0900,00 دج" },
                    new[] { "E", "P", "٣", "50900" },
                });
            ImportPreview preview = _io.BuildPreview(_companyId, table, null);
            Assert.That(preview.ErrorCount, Is.EqualTo(0));
            _io.Commit(_companyId, table, null, DuplicateResolution.SkipDuplicates, "x.xlsx");
            Dictionary<string, Employee> e = All().ToDictionary(x => x.LastNameFr);
            Assert.That(e.Values.All(x => x.BaseSalary == 50900m), Is.True);
            Assert.That(new[] { e["A"].Dependents, e["B"].Dependents, e["C"].Dependents, e["D"].Dependents, e["E"].Dependents }, Is.EqualTo(new[] { 0, 3, 0, 0, 3 }));
            bool CountNoted(int row) => preview.Rows.Single(r => r.RowNumber == row).Notes.Any(n => n.Column == H(EmployeeImportColumns.Dependents));
            Assert.That(CountNoted(2), Is.False, "an empty count is not an error and not a note");
            Assert.That(CountNoted(4), Is.True, "a negative count is noted");
            Assert.That(CountNoted(5), Is.True, "an unreadable count is noted");
            Assert.That(preview.Rows.All(r => r.Notes.All(n => n.Column != H(EmployeeImportColumns.BaseSalary))), Is.True, "every way of writing 50 900 is read");
        }

        // ------------------------------------------------------------------ duplicates

        [Test]
        public void A_duplicate_by_name_and_birth_date_is_already_present_not_changed()
        {
            var first = new ImportTable(new[] { "Nom", "Prénom", "Date de naissance", "Salaire de base" },
                new List<IReadOnlyList<string>> { new[] { "BENALI", "Karim", "1985-03-12", "50000" } });
            _io.Commit(_companyId, first, null, DuplicateResolution.SkipDuplicates, "a.xlsx");
            var again = new ImportTable(new[] { "Nom", "Prénom", "Date de naissance", "Salaire de base" },
                new List<IReadOnlyList<string>> { new[] { "benali ", "KARIM", "12/03/1985", "99999" } });
            ImportPreview p = _io.BuildPreview(_companyId, again, null);
            Assert.That(p.DuplicateCount, Is.EqualTo(1));
            Assert.That(p.Rows.Single().Note, Does.StartWith("déjà présent, non modifié"));
            Result<ImportSummary> r = _io.Commit(_companyId, again, null, DuplicateResolution.SkipDuplicates, "a.xlsx");
            Assert.That(r.Value.Created, Is.EqualTo(0));
            Assert.That(All().Single().BaseSalary, Is.EqualTo(50000m), "not changed");
        }

        // ------------------------------------------------------------------ the computed columns

        [Test]
        public void Brut_retenue_and_net_are_named_as_computed_by_the_program_not_as_ignored()
        {
            var table = new ImportTable(new[] { "Nom", "Prénom", "Salaire brut total (DA)", "Retenue sécurité sociale (DA)", "Net à payer (DA)", "Couleur" },
                new List<IReadOnlyList<string>> { new[] { "A", "B", "50900", "4581", "50315,30", "bleu" } });
            ImportPreview p = _io.BuildPreview(_companyId, table, null);
            Assert.That(p.CalculatedColumns, Is.EquivalentTo(new[] { "Salaire brut total (DA)", "Retenue sécurité sociale (DA)", "Net à payer (DA)" }));
            Assert.That(p.IgnoredColumns, Is.EquivalentTo(new[] { "Couleur" }));
        }

        // ------------------------------------------------------------------ P8 - 300 rows

        [Test]
        public void P8_three_hundred_rows_import_quickly()
        {
            var headers = EmployeeImportColumns.All.Select(c => c.Header).ToList();
            var rows = new List<IReadOnlyList<object>>();
            for (int i = 1; i <= 300; i++)
                rows.Add(EmployeeImportColumns.All.Select(c =>
                {
                    switch (c.Key)
                    {
                        case EmployeeImportColumns.LastNameFr: return (object)("NOM" + i);
                        case EmployeeImportColumns.FirstNameFr: return "Prenom";
                        case EmployeeImportColumns.Gender: return i % 2 == 0 ? "Féminin" : "Masculin";
                        case EmployeeImportColumns.BirthDate: return new DateTime(1970 + i % 30, 1 + i % 12, 1 + i % 28);
                        case EmployeeImportColumns.Nss: return (100000000000L + i).ToString("000000000000");
                        case EmployeeImportColumns.HireDate: return new DateTime(2015 + i % 10, 1 + i % 12, 1);
                        case EmployeeImportColumns.BaseSalary: return 30000 + i;
                        case EmployeeImportColumns.Panier: return 4400;
                        case EmployeeImportColumns.Transport: return 4400;
                        default: return null;
                    }
                }).ToList());
            string path = Xlsx("300.xlsx", headers, rows);

            long memBefore = GC.GetTotalMemory(true);
            var clock = Stopwatch.StartNew();
            ImportTable t = _io.Read(path);
            ImportPreview preview = _io.BuildPreview(_companyId, t, null);
            double previewSeconds = clock.Elapsed.TotalSeconds;
            Result<ImportSummary> done = _io.Commit(_companyId, t, null, DuplicateResolution.SkipDuplicates, "300.xlsx");
            clock.Stop();
            long peak = Process.GetCurrentProcess().PeakWorkingSet64;
            TestContext.Out.WriteLine("P8: 300 rows - read+preview " + previewSeconds.ToString("0.00") + " s, total " + clock.Elapsed.TotalSeconds.ToString("0.00")
                + " s, managed memory +" + ((GC.GetTotalMemory(false) - memBefore) / 1048576.0).ToString("0.0") + " MB, process peak " + (peak / 1048576.0).ToString("0") + " MB");

            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.Created, Is.EqualTo(300));
            Assert.That(preview.CompletedCount, Is.EqualTo(0));
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(30));
        }

        // ------------------------------------------------------------------ P9 - a damaged file

        [Test]
        public void P9_a_file_that_is_not_excel_but_named_xlsx_fails_to_read_with_an_exception_the_screen_turns_into_one_sentence()
        {
            string path = Path.Combine(_dir, "faux.xlsx");
            File.WriteAllText(path, "ceci n'est pas un classeur Excel");
            Assert.That(() => _io.Read(path), Throws.InstanceOf<Exception>(), "Read throws; the Employees screen catches it and shows « Import_FileUnreadable »");

            string truncated = Path.Combine(_dir, "coupe.xlsx");
            _io.WriteTemplate(truncated, ImportFileFormat.Xlsx);
            byte[] bytes = File.ReadAllBytes(truncated);
            File.WriteAllBytes(truncated, bytes.Take(bytes.Length / 2).ToArray());
            Assert.That(() => _io.Read(truncated), Throws.InstanceOf<Exception>());
        }
    }
}
