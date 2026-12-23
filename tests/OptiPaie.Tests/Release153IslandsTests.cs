using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Documents;
using OptiPaie.Services.ImportExport;
using OptiPaie.Services.Validation;
using QuestPDF.Fluent;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.53.0 « make the islands real, and make the first day easy »: the import of a messy file, the
    /// one-step hire, equipment, training and evaluation connected to the profile, the exit, the
    /// end-of-service paper, the reports, the main screen and payroll - through the screens' services.
    /// </summary>
    [TestFixture]
    public sealed class Release153IslandsTests
    {
        private const int Year = 2026, Month = 10;
        private string _dir;
        private UnitOfWorkFactory _uow;
        private long _companyId;
        private EmployeeService _employees;
        private ContractService _contracts;
        private PayrollService _payroll;
        private BatchPayrollService _batch;
        private StandingPayService _standing;
        private AssetService _assets;
        private TrainingService _training;
        private PerformanceService _perf;
        private DashboardService _dashboard;
        private ReportService _reports;
        private EmployeeImportExportService _io;
        private LeaveService _leave;
        private ArchiveService _archive;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-153-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "t.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);

            var companies = new CompanyService(_uow, new CompanyValidator(), AccessContext.Unrestricted);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _contracts = new ContractService(_uow, AccessContext.Unrestricted);
            var attendance = new AttendanceService(_uow, AccessContext.Unrestricted);
            _leave = new LeaveService(_uow, AccessContext.Unrestricted);
            var loans = new LoanService(_uow, AccessContext.Unrestricted);
            _archive = new ArchiveService(_uow);
            _payroll = new PayrollService(_uow, new ConfigurationService(_uow), new PayrollCalculationEngine(), AccessContext.Unrestricted);
            var cal = new WorkCalendarService(_uow, new HolidayService(_uow, AccessContext.Unrestricted), AccessContext.Unrestricted);
            _standing = new StandingPayService(_uow, attendance, cal, AccessContext.Unrestricted);
            _batch = new BatchPayrollService(
                _employees, new PayrollElementService(_uow, new PayrollElementValidator(), AccessContext.Unrestricted),
                loans, attendance, _payroll, _contracts, _archive, _ => true, AccessContext.Unrestricted, cal, _standing);
            _assets = new AssetService(_uow, AccessContext.Unrestricted);
            _training = new TrainingService(_uow, AccessContext.Unrestricted);
            _perf = new PerformanceService(_uow, AccessContext.Unrestricted);
            var ats = new AtsService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _dashboard = new DashboardService(companies, _employees, _contracts, _leave, loans, attendance, ats, _assets, _training)
            {
                MonthClose = new MonthCloseService(_uow),
                WorkCalendar = cal
            };
            _reports = new ReportService(companies, _employees, attendance, _leave, loans, ats, _assets, _training, AccessContext.Unrestricted)
            {
                Performance = _perf,
                Contracts = _contracts
            };
            _io = new EmployeeImportExportService(_uow, new EmployeeValidator(), AccessContext.Unrestricted);
            _companyId = companies.Create(new Company { NameFr = "SARL Iles", Nif = "000000000000153" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_dir, true); } catch { /* best effort */ }
        }

        // ================================================================ PART 1 - the import

        /// <summary>The proof file: 50 employees, written the way a customer's file looks - his own
        /// column names, an unknown column, missing cells, unreadable dates and two duplicates.</summary>
        public static ImportTable MessyFile()
        {
            var headers = new List<string> { "Matricule", "NOM", "Prénom", "Né(e) le", "N° SS", "Embauche", "Fonction", "Salaire", "Contrat", "Fin CDD", "Reliquat congé", "Couleur préférée" };
            var rows = new List<IReadOnlyList<string>>();
            for (int i = 1; i <= 50; i++)
            {
                string nss = (850000000000 + i).ToString();
                string birth = (1970 + i % 30) + "-0" + (1 + i % 9) + "-1" + (i % 9);
                string hire = (i % 3 == 0 ? "15/0" + (1 + i % 9) + "/2019" : "2020-0" + (1 + i % 9) + "-01");
                string contract = i % 10 == 0 ? "CDD" : "CDI";
                string end = i % 10 == 0 ? "31/12/2026" : "";
                rows.Add(new List<string> { "M" + i, "NOM" + i.ToString("00"), "Prenom" + i, birth, nss, hire, "Agent", (35000 + i * 100).ToString(), contract, end, (i % 5 == 0 ? "12,5" : ""), "bleu" });
            }
            // missing cells
            ((List<string>)rows[6])[1] = "";            // row 8: no last name
            ((List<string>)rows[20])[7] = "";           // row 22: no salary
            ((List<string>)rows[33])[5] = "";           // row 35: no hire date
            // unreadable dates
            ((List<string>)rows[13])[3] = "31/02/1990"; // row 15: birth date that does not exist
            ((List<string>)rows[40])[5] = "hier";       // row 42: hire date as a word
            // a CDD without its end date
            ((List<string>)rows[29])[9] = "";           // row 31 (i = 30, CDD)
            // two duplicates inside the file: same NSS as row 2, and same name + hire date as row 4 (no NSS)
            ((List<string>)rows[2])[4] = "";            // row 4 has no NSS
            rows.Add(new List<string> { "M51", "NOM01", "Prenom1", "1971-02-11", "850000000001", "2020-02-01", "Agent", "35100", "CDI", "", "", "vert" });
            rows.Add(new List<string> { "M52", "nom03", "PRENOM3", "", "", "15/04/2019", "Agent", "35300", "CDI", "", "", "rouge" });
            return new ImportTable(headers, rows);
        }

        public static Dictionary<string, string> MessyMapping() => new Dictionary<string, string>
        {
            [EmployeeImportColumns.LastNameFr] = "NOM",
            [EmployeeImportColumns.FirstNameFr] = "Prénom",
            [EmployeeImportColumns.BirthDate] = "Né(e) le",
            [EmployeeImportColumns.Nss] = "N° SS",
            [EmployeeImportColumns.HireDate] = "Embauche",
            [EmployeeImportColumns.Poste] = "Fonction",
            [EmployeeImportColumns.BaseSalary] = "Salaire",
            [EmployeeImportColumns.Contract] = "Contrat",
            [EmployeeImportColumns.ContractEnd] = "Fin CDD",
            [EmployeeImportColumns.OpeningLeave] = "Reliquat congé",
        };

        [Test]
        public void MessyFile_Preview_ListsEachProblemRow_ThenImport_ThenReImport_CreatesNoDuplicate()
        {
            ImportTable file = MessyFile();
            Dictionary<string, string> map = MessyMapping();

            ImportPreview preview = _io.BuildPreview(_companyId, file, map);
            Assert.That(preview.MissingColumns, Is.Empty);
            Assert.That(preview.TotalRows, Is.EqualTo(52));
            // 1.68.0 (was: 6 refused, 44 created): only row 8 (no last name) stops. The unreadable birth date is left empty,
            // the missing salary, missing or unreadable hire date and the CDD without an end are completed and their
            // contract waits as a draft; each is noted on its row.
            Assert.That(preview.ErrorCount, Is.EqualTo(1), string.Join("\n", preview.Issues.Select(i => i.RowNumber + " " + i.Message)));
            Assert.That(preview.DuplicateCount, Is.EqualTo(2));
            Assert.That(preview.NewCount, Is.EqualTo(49));
            Assert.That(preview.IgnoredColumns, Is.EquivalentTo(new[] { "Matricule", "Couleur préférée" }), "unknown columns are named and ignored");
            Assert.That(preview.CanImport, Is.True);
            // WHICH rows, with the reason in plain words
            string NoteOf(int row) => string.Join(" | ", preview.Rows.Single(r => r.RowNumber == row).Notes.Select(n => n.Column + ": " + n.Message));
            Assert.That(NoteOf(15), Does.Contain("Date de naissance").And.Contain("laissée vide"));
            Assert.That(NoteOf(42), Does.Contain("Date de recrutement").And.Contain("brouillon"));
            Assert.That(NoteOf(22), Does.Contain("Salaire de base").And.Contain("mis à 0"));
            Assert.That(NoteOf(31), Does.Contain("CDD sans date de fin"));
            Assert.That(NoteOf(35), Does.Contain("Date de recrutement").And.Contain("absente"));
            Assert.That(preview.Issues.Single().RowNumber, Is.EqualTo(8));
            Assert.That(preview.Rows.Single(r => r.RowNumber == 52).Note, Does.Contain("même N° de sécurité sociale que la ligne 2"));
            Assert.That(preview.Rows.Single(r => r.RowNumber == 53).Note, Does.Contain("même nom et même date de recrutement que la ligne 4"));

            // Nothing written by the preview.
            Assert.That(_employees.GetByCompany(_companyId, true), Is.Empty);

            Result<ImportSummary> done = _io.Commit(_companyId, file, map, DuplicateResolution.SkipDuplicates, "messy.xlsx");
            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.Created, Is.EqualTo(49));
            Assert.That(done.Value.ActiveContracts, Is.EqualTo(45), "every complete row is ready to be paid; the 4 completed ones wait as drafts");
            Assert.That(done.Value.OpeningBalances, Is.EqualTo(10), "the opening leave balance column was read");
            Assert.That(_employees.GetByCompany(_companyId, true).Count, Is.EqualTo(49));
            Employee cdd = _employees.GetByCompany(_companyId, true).Single(e => e.LastNameFr == "NOM10");
            Assert.That(_contracts.GetByEmployee(cdd.Id).Single().EndDate.Value.Date, Is.EqualTo(new DateTime(2026, 12, 31)));
            Assert.That(_leave.GetOpeningBalances(_companyId).Single(o => o.EmployeeId == cdd.Id).Days, Is.EqualTo(12.5m));

            // The SAME file again: nothing is created twice.
            ImportPreview again = _io.BuildPreview(_companyId, file, map);
            Assert.That(again.NewCount, Is.EqualTo(0));
            Assert.That(again.DuplicateCount, Is.EqualTo(51));
            Result<ImportSummary> second = _io.Commit(_companyId, file, map, DuplicateResolution.SkipDuplicates, "messy.xlsx");
            Assert.That(second.IsSuccess, Is.True, second.Error);
            Assert.That(second.Value.Created, Is.EqualTo(0));
            Assert.That(_employees.GetByCompany(_companyId, true).Count, Is.EqualTo(49), "no duplicate on re-import");
        }

        [Test]
        public void ACustomersOwnColumnNames_MatchWithoutChoosingAnything_AndAnIgnoredColumnStaysIgnored()
        {
            ImportPreview auto = _io.BuildPreview(_companyId, MessyFile(), null);
            Assert.That(auto.MissingColumns, Is.Empty);
            Assert.That(new[] { auto.NewCount, auto.DuplicateCount, auto.ErrorCount }, Is.EqualTo(new[] { 49, 2, 1 }), "same result as the hand-made mapping");
            Assert.That(auto.IgnoredColumns, Is.EquivalentTo(new[] { "Matricule", "Couleur préférée" }));

            // One usual name never points at two fields.
            foreach (string header in new[] { "N° SS", "Embauche", "Salaire", "Fonction", "Né(e) le", "Fin CDD", "Reliquat congé", "Service", "Contrat", "NOM", "Prénom", "Nom (arabe)", "Date de sortie" })
                Assert.That(EmployeeImportColumns.All.Count(c => EmployeeImportColumns.FindHeader(c, new[] { header }) == 0), Is.EqualTo(1), header);

            // The user leaves the leave balance out on purpose: it is not matched again behind his back.
            Dictionary<string, string> map = MessyMapping();
            map[EmployeeImportColumns.OpeningLeave] = string.Empty;
            Assert.That(_io.Commit(_companyId, MessyFile(), map, DuplicateResolution.SkipDuplicates, "f.xlsx").Value.OpeningBalances, Is.EqualTo(0));
        }

        [Test]
        public void Duplicate_ByNameAndHireDate_WhenThereIsNoNss()
        {
            Hire("BENALI", 40000m, new DateTime(2021, 3, 1));
            var t = new ImportTable(new[] { "Nom", "Prénom", "Date de recrutement", "Salaire de base" },
                new List<IReadOnlyList<string>> { new[] { "benali ", "test", "01/03/2021", "40000" }, new[] { "BENALI", "Test", "02/03/2021", "40000" } });
            ImportPreview p = _io.BuildPreview(_companyId, t, null);
            Assert.That(p.DuplicateCount, Is.EqualTo(1), "same name + same hire date = same person");
            Assert.That(p.NewCount, Is.EqualTo(1), "same name, another hire date = another person");
        }

        // ================================================================ PART 2 - one-step hire

        [Test]
        public void NewEmployee_GetsAnActiveContract_AndIsPaid_WithoutASecondScreen()
        {
            long id = _employees.Create(Person("NOUVEAU", 45000m, new DateTime(2026, 10, 1), ContractType.Cdi)).Value;
            Result<long> c = _contracts.CreateFromEmployee(id, null, asDraft: false);
            Assert.That(c.IsSuccess, Is.True, c.Error);
            Assert.That(_contracts.Get(c.Value).Status, Is.EqualTo(ContractStatus.Active));

            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            Assert.That(run.Succeeded, Is.EqualTo(1), string.Join("; ", run.Results.Select(r => r.Message)));
            Payslip slip = _archive.GetPayslipsByEmployee(id).Single();
            Assert.That(slip.SalaireBrut, Is.EqualTo(45000m));
        }

        [Test]
        public void Cdd_EndDate_IsNeverDefaulted_AndIsRequired()
        {
            long id = _employees.Create(Person("TEMPO", 40000m, new DateTime(2026, 10, 1), ContractType.Cdd)).Value;
            Result<long> refused = _contracts.CreateFromEmployee(id, null, asDraft: false);
            Assert.That(refused.IsFailure, Is.True);
            Assert.That(refused.ErrorCode, Is.EqualTo(ContractRules.CddEndRequiredCode));
            Assert.That(_contracts.GetByEmployee(id), Is.Empty, "nothing written");

            long draft = _contracts.CreateFromEmployee(id, null, asDraft: true).Value;
            Assert.That(_contracts.Get(draft).EndDate, Is.Null, "a draft CDD has no invented end date");
            Assert.That(_contracts.Activate(draft).ErrorCode, Is.EqualTo(ContractRules.CddEndRequiredCode), "activation needs the end date");

            long other = _employees.Create(Person("TEMPO2", 40000m, new DateTime(2026, 10, 1), ContractType.Cdd)).Value;
            Result<long> ok = _contracts.CreateFromEmployee(other, new DateTime(2027, 3, 31), asDraft: false);
            Assert.That(ok.IsSuccess, Is.True, ok.Error);
            Assert.That(_contracts.Get(ok.Value).EndDate.Value.Date, Is.EqualTo(new DateTime(2027, 3, 31)));
        }

        // ================================================================ PART 3 - equipment

        [Test]
        public void Equipment_ValueOnProfile_LeaverHoldingIt_IsOverdue_OnReport_AndMainScreen()
        {
            long ali = Hire("ALI", 40000m, new DateTime(2020, 1, 1));
            long laptop = _assets.Save(new Asset { CompanyId = _companyId, Name = "Ordinateur portable", Category = AssetCategory.Laptop, Status = AssetStatus.Available, PurchaseValue = 85000m, SerialNumber = "SN-1" }).Value;
            long phone = _assets.Save(new Asset { CompanyId = _companyId, Name = "Téléphone", Category = AssetCategory.Phone, Status = AssetStatus.Available, PurchaseValue = 30000m }).Value;
            Assert.That(_assets.Assign(laptop, ali, new DateTime(2024, 3, 1), "Bon", null).IsSuccess);
            Assert.That(_assets.Assign(phone, ali, new DateTime(2025, 1, 15), "Bon", null).IsSuccess);

            AssetAssignmentSummary held = _assets.GetHeldByEmployee(ali).Single(a => a.AssetId == laptop);
            Assert.That(held.PurchaseValue, Is.EqualTo(85000m));
            Assert.That(held.AssignedDate.Date, Is.EqualTo(new DateTime(2024, 3, 1)));
            Assert.That(held.HolderLeft, Is.False);

            long contract = _contracts.GetByEmployee(ali).Single().ContractId;
            Assert.That(_contracts.Terminate(contract, DateTime.Today.AddDays(-2), "Démission").IsSuccess);

            Assert.That(_assets.GetHeldByCompany(_companyId).All(a => a.HolderLeft), Is.True);
            ReportTable r = _reports.Build(ReportService.AssetHolders, _companyId, Year, Month);
            Assert.That(r.Subtitle, Does.Contain("en retard : 2 article(s)"));
            Assert.That(r.Rows.Count, Is.EqualTo(3), "2 items + the total line");
            Assert.That(r.Rows[0][5], Does.StartWith("EN RETARD"));

            PulseItem line = _dashboard.BuildMonth(_companyId, null, null).Pulse
                .Single(p => p.Kind == PulseItem.EquipmentNotReturned);
            Assert.That(line.Count, Is.EqualTo(1));
            Assert.That(line.Month, Is.EqualTo(2), "two items");
            Assert.That(line.Amount, Is.EqualTo(115000m));
        }

        [Test]
        public void EndOfService_DeductsOnlyTheTickedItems_UpToWhatIsLeft()
        {
            var items = new List<ExitEquipmentLine>
            {
                new ExitEquipmentLine { Name = "Ordinateur", Value = 85000m, Deduct = false },
                new ExitEquipmentLine { Name = "Téléphone", Value = 30000m, Deduct = true },
            };
            LeaveSettlementDocument.EquipmentSplit(50000m, 10000m, items, out decimal ticked, out decimal taken, out decimal owed);
            Assert.That(ticked, Is.EqualTo(30000m), "only the ticked item");
            Assert.That(taken, Is.EqualTo(30000m));
            Assert.That(owed, Is.EqualTo(0m));

            items[0].Deduct = true; // 115 000 ticked, 40 000 left after loans
            LeaveSettlementDocument.EquipmentSplit(50000m, 10000m, items, out ticked, out taken, out owed);
            Assert.That(taken, Is.EqualTo(40000m));
            Assert.That(owed, Is.EqualTo(75000m), "the rest is named as owed, never taken from pay");

            foreach (ExitEquipmentLine i in items) i.Deduct = false;
            LeaveSettlementDocument.EquipmentSplit(50000m, 0m, items, out ticked, out taken, out owed);
            Assert.That(taken, Is.EqualTo(0m), "nothing ticked = nothing deducted");

            // The paper renders with the equipment section (French and Arabic).
            var s = new FinalSettlement { EmployeeName = "ALI Test", ExitDate = new DateTime(2026, 10, 28), Amount = 50000m, ShowSalary = true };
            items[1].Deduct = true;
            foreach (bool ar in new[] { false, true })
            {
                string path = Path.Combine(_dir, "solde-" + ar + ".pdf");
                var doc = new LeaveSettlementDocument(s, "SARL Iles", null, ar, null) { Equipment = items };
                Assert.DoesNotThrow(() => Document.Create(doc.Compose).GeneratePdf(path));
                Assert.That(new FileInfo(path).Length, Is.GreaterThan(1000));
            }
        }

        // ================================================================ PART 4 - training

        [Test]
        public void Training_ExpiryOnProfile_MainScreenLine_ExpiringReport_AndYearlyCost()
        {
            long a = Hire("AMINE", 40000m, new DateTime(2020, 1, 1));
            long b = Hire("BILAL", 40000m, new DateTime(2020, 1, 1));
            long session = _training.Save(new TrainingSession { CompanyId = _companyId, Title = "Habilitation électrique", Provider = "INPED", Status = TrainingStatus.Completed, StartDate = new DateTime(2026, 3, 10), EndDate = new DateTime(2026, 3, 12), Cost = 100000m }).Value;
            long other = _training.Save(new TrainingSession { CompanyId = _companyId, Title = "Excel", Provider = "Interne", Status = TrainingStatus.Completed, StartDate = new DateTime(2026, 5, 4), Cost = 25000.01m }).Value;
            Assert.That(_training.Enroll(session, a).IsSuccess);
            Assert.That(_training.Enroll(session, b).IsSuccess);
            Assert.That(_training.Enroll(other, a).IsSuccess);
            Assert.That(_training.Enroll(other, b).IsSuccess);

            long pa = _training.GetParticipants(session).Single(p => p.EmployeeId == a).ParticipantId;
            long pb = _training.GetParticipants(session).Single(p => p.EmployeeId == b).ParticipantId;
            Assert.That(_training.SetExpiry(pa, DateTime.Today.AddDays(20)).IsSuccess);
            Assert.That(_training.SetExpiry(pb, DateTime.Today.AddDays(200)).IsSuccess);

            TrainingHistoryItem h = _training.GetEmployeeHistory(a).Single(x => x.SessionId == session);
            Assert.That(h.ExpiryDate.Value.Date, Is.EqualTo(DateTime.Today.AddDays(20)));
            Assert.That(h.Cost, Is.EqualTo(100000m));
            Assert.That(h.Provider, Is.EqualTo("INPED"));

            PulseItem line = _dashboard.BuildMonth(_companyId, null, null).Pulse
                .Single(p => p.Kind == PulseItem.TrainingExpiring);
            Assert.That(line.Count, Is.EqualTo(1), "only the one within 30 days");

            ReportTable exp = _reports.Build(ReportService.TrainingExpiry, _companyId, 2026, 1);
            Assert.That(exp.Rows.Count, Is.EqualTo(2));
            Assert.That(exp.Rows[0][4], Is.EqualTo("expire dans 20 j"));

            ReportTable cost = _reports.Build(ReportService.TrainingCost, _companyId, 2026, 1);
            Assert.That(cost.Rows.Last()[5], Is.EqualTo(125000.01m.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))), "company total = the sessions' costs");
            decimal shares = _training.GetCosts(_companyId, 2026).Sum(x => x.Share);
            Assert.That(shares, Is.EqualTo(125000.01m), "shares add up to the centime");
            Assert.That(_training.GetCosts(_companyId, 2025), Is.Empty);

            // The attestation de formation renders, in French only (1.65.0).
            string path = Path.Combine(_dir, "att.pdf");
            var model = new TrainingAttestationModel { CompanyName = "SARL Iles", CompanyNameAr = "شركة الجزر", EmployeeName = "AMINE Test", EmployeeNameAr = "أمين", Title = h.Title, Provider = h.Provider, StartDate = h.StartDate, EndDate = h.EndDate, ResultFr = "Terminé", ResultAr = "مكتمل", ExpiryDate = h.ExpiryDate, IssueDate = DateTime.Today };
            Assert.DoesNotThrow(() => Document.Create(new TrainingAttestationDocument(model).Compose).GeneratePdf(path));
            string raw = File.ReadAllText(path, System.Text.Encoding.GetEncoding("ISO-8859-1"));
            Assert.That(raw, Does.Contain("IBMPlexSansArabic"));
            Assert.That(System.Text.RegularExpressions.Regex.Matches(raw, @"/Type\s*/Page\b(?!s)").Count, Is.EqualTo(1), "one page: the French one");
            string keep = Environment.GetEnvironmentVariable("PAPERS_OUT");
            if (!string.IsNullOrEmpty(keep)) File.Copy(path, Path.Combine(keep, "attestation-formation.pdf"), true);
        }

        // ================================================================ PART 5 - evaluation

        [Test]
        public void Evaluation_HistoryWithAuthor_SheetPrints_AndATypedPrime_ReachesThePayslip()
        {
            long id = Hire("SAMIR", 40000m, new DateTime(2020, 1, 1));
            long evalId = DoneEvaluation(id, "Mme Responsable", 80m);

            EvaluationSummary e = _perf.GetByEmployee(id).Single();
            Assert.That(e.Evaluator, Is.EqualTo("Mme Responsable"));
            Assert.That(e.EvaluatedDate, Is.Not.Null);

            StandingElementSummary prime = _standing.GetPrimes(_companyId).First();
            Assert.That(EvaluationPrime.Create(_standing, _perf, null, _companyId, evalId, prime.ElementId, 0m, Year, Month).IsFailure, Is.True, "an amount must be typed");
            Result ok = EvaluationPrime.Create(_standing, _perf, null, _companyId, evalId, prime.ElementId, 7500m, Year, Month);
            Assert.That(ok.IsSuccess, Is.True, ok.Error);
            Assert.That(EvaluationPrime.Create(_standing, _perf, null, _companyId, evalId, prime.ElementId, 1000m, Year, Month).ErrorCode,
                Is.EqualTo("EvalPrime_AlreadyHas"), "never overwrites a prime he still receives");

            BatchPayrollResult run = _batch.Run(_companyId, Year, Month);
            Assert.That(run.Succeeded, Is.EqualTo(1));
            Payslip oct = _archive.GetPayslipsByEmployee(id).Single();
            Assert.That(oct.SalaireBrut, Is.EqualTo(47500m), "40 000 + the typed 7 500, through the prime rubrique");

            // One month only: November is back to the base.
            _batch.Run(_companyId, Year, Month + 1);
            Payslip nov = _archive.GetPayslipsByEmployee(id).Single(p => p.Id != oct.Id);
            Assert.That(nov.SalaireBrut, Is.EqualTo(40000m));

            // The evaluation sheet renders in each language, one page each (1.65.0).
            EvaluationDetail d = _perf.GetEvaluationDetail(evalId);
            var model = new EvaluationSheetModel
            {
                CompanyName = "SARL Iles", EmployeeName = d.EmployeeName, PeriodName = d.PeriodName, EvaluatedDate = d.Evaluation.EvaluatedDate,
                Evaluator = d.Evaluation.Evaluator, TotalScore = d.Evaluation.TotalScore, BandFr = "Très bien", BandAr = "جيد جدًا",
                Lines = d.Scores.Select(s => new EvaluationSheetLine { Criterion = s.CriterionName, WeightPercent = s.WeightPercent, Score = s.NormalizedScore }).ToList()
            };
            string keep = Environment.GetEnvironmentVariable("PAPERS_OUT");
            foreach (bool arabic in new[] { false, true })
            {
                string path = Path.Combine(_dir, arabic ? "fiche-ar.pdf" : "fiche-fr.pdf");
                Assert.DoesNotThrow(() => Document.Create(new EvaluationSheetDocument(model, arabic).Compose).GeneratePdf(path));
                Assert.That(System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(path, System.Text.Encoding.GetEncoding("ISO-8859-1")), @"/Type\s*/Page\b(?!s)").Count, Is.EqualTo(1));
                if (!string.IsNullOrEmpty(keep)) File.Copy(path, Path.Combine(keep, Path.GetFileName(path)), true);
            }
        }

        [Test]
        public void EvaluationsReport_ListsDoneAndNotDone_ForThePeriod()
        {
            long a = Hire("FAIT", 40000m, new DateTime(2020, 1, 1));
            Hire("PASFAIT", 40000m, new DateTime(2020, 1, 1));
            DoneEvaluation(a, "Chef", 70m);
            ReportTable r = _reports.Build(ReportService.Evaluations, _companyId, 2026, 1);
            Assert.That(r.Subtitle, Does.Contain("1 faite(s) · 1 non faite(s)"));
            Assert.That(r.Rows.Single(x => x[1].StartsWith("PASFAIT"))[3], Is.EqualTo("NON FAITE"));
            Assert.That(r.Rows.Single(x => x[1].StartsWith("FAIT"))[6], Is.EqualTo("Chef"));
        }

        // ================================================================ PART 6 - personnel register

        [Test]
        public void PersonnelRegister_InHiringOrder_FromExistingDataOnly()
        {
            long late = Hire("DERNIER", 40000m, new DateTime(2023, 5, 1));
            long first = Hire("PREMIER", 40000m, new DateTime(2018, 2, 1));
            Employee f = _employees.Get(first);
            f.BirthDate = new DateTime(1980, 4, 2); f.BirthPlace = "Oran"; f.Category = "Maîtrise";
            Assert.That(_employees.Update(f).IsSuccess);
            long c = _contracts.GetByEmployee(late).Single().ContractId;
            Assert.That(_contracts.Terminate(c, new DateTime(2026, 6, 30), "Fin de mission").IsSuccess);

            IReadOnlyList<PersonnelRegisterRow> reg = _reports.GetPersonnelRegister(_companyId);
            Assert.That(reg.Select(r => r.NameFr), Is.EqualTo(new[] { "PREMIER Test", "DERNIER Test" }));
            Assert.That(reg[0].Order, Is.EqualTo(1));
            Assert.That(reg[0].Qualification, Is.EqualTo("Maîtrise"));
            Assert.That(reg[0].BirthPlace, Is.EqualTo("Oran"));
            Assert.That(reg[1].ExitDate.Value.Date, Is.EqualTo(new DateTime(2026, 6, 30)));
            Assert.That(reg[1].ExitReason, Is.EqualTo("Fin de mission"));

            ReportTable t = _reports.Build(ReportService.PersonnelRegister, _companyId, 2026, 1);
            Assert.That(t.Columns.Count, Is.EqualTo(9));
            foreach (bool ar in new[] { false, true })
            {
                string path = Path.Combine(_dir, "registre-" + ar + ".pdf");
                Assert.DoesNotThrow(() => Document.Create(new PersonnelRegisterDocument(reg, "SARL Iles", ar).Compose).GeneratePdf(path));
            }
        }

        // ================================================================ helpers

        private Employee Person(string last, decimal salary, DateTime hire, ContractType type) => new Employee
        {
            CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
            Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
            ContractType = type, HireDate = hire, BaseSalary = salary, IsActive = true
        };

        private long Hire(string last, decimal salary, DateTime hire)
        {
            long id = _employees.Create(Person(last, salary, hire, ContractType.Cdi)).Value;
            Assert.That(_contracts.CreateFromEmployee(id, null, false).IsSuccess);
            return id;
        }

        private long DoneEvaluation(long employeeId, string evaluator, decimal score)
        {
            long period = _perf.SavePeriod(new EvalPeriod { CompanyId = _companyId, Name = "Année 2026", Cadence = PeriodCadence.Yearly, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31) }).Value;
            long evalId = _perf.CreateEvaluation(period, employeeId, null).Value;
            EvaluationDetail d = _perf.GetEvaluationDetail(evalId);
            d.Evaluation.Evaluator = evaluator;
            d.Evaluation.EvaluatedDate = new DateTime(2026, 9, 30);
            var scores = d.Scores.ToList();
            if (scores.Count == 0)
                scores.Add(new EvaluationScore { EvaluationId = evalId, CriterionName = "Qualité du travail", WeightPercent = 100m, ScoreType = ScoreType.Percent, RawValue = score });
            foreach (EvaluationScore s in scores)
            {
                if (s.ScoreType == ScoreType.Stars5) s.RawValue = 4m; else s.RawValue = score;
                if (s.Category == CriterionCategory.Kpi) { s.KpiTarget = 100m; s.KpiActual = score; }
                s.NormalizedScore = _perf.ComputeLineScore(s);
            }
            Result saved = _perf.SaveEvaluation(d.Evaluation, scores);
            Assert.That(saved.IsSuccess, Is.True, saved.Error);
            Result done = _perf.CompleteEvaluation(evalId);
            Assert.That(done.IsSuccess, Is.True, done.Error);
            return evalId;
        }

        [Test]
        public void Import_WithTheRealJournal_WritesEveryEntry_AndDoesNotWaitOnItsOwnTransaction()
        {
            // The sandbox proof found it: the journal writes on its own connection, so recorded INSIDE the
            // import's write transaction every entry waited the 30 s busy timeout and was then lost.
            var journal = new AuditService(_uow, OptiPaie.Common.Logging.NullLogger.Instance);
            _io.Audit = journal;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Result<ImportSummary> done = _io.Commit(_companyId, MessyFile(), MessyMapping(), DuplicateResolution.SkipDuplicates, "personnel.xlsx");
            clock.Stop();

            Assert.That(done.IsSuccess, Is.True, done.Error);
            Assert.That(done.Value.Created, Is.EqualTo(49));
            Assert.That(clock.Elapsed.TotalSeconds, Is.LessThan(20), "49 employees + 49 contracts: no 30 s wait per journal entry");
            long anyone = _employees.GetByCompany(_companyId).First().Id;
            Assert.That(journal.GetForEntity("Employee", anyone).Count, Is.EqualTo(1), "each new employee is journaled");
            long contractId = _contracts.GetByEmployee(anyone).First().ContractId;
            Assert.That(journal.GetForEntity("Contract", contractId).Count, Is.EqualTo(1), "each active contract is journaled");
            Assert.That(journal.GetForEntity("EmployeeImport", _companyId).Count, Is.EqualTo(1), "and the import itself, once");
        }
    }
}
