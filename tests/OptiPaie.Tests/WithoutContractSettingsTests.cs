using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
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
    /// 1.63.0 - the owner's decisions on the documents, each one a SETTING (Paramètres → Employés sans contrat):
    /// the defaults, and each document following its setting both ways, on a temporary database through the real
    /// services. Excluded totals are those of the others alone (never a zero for him).
    /// </summary>
    [TestFixture]
    public sealed class WithoutContractSettingsTests
    {
        private static readonly int Year = DateTime.Today.Year - 1;

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private ArchiveService _archive;
        private BatchPayrollService _batch;
        private CnasDeclarationService _cnas;
        private MonthCloseService _close;
        private ReportService _reports;
        private WithoutContractRules _rules;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-nocontract-rules-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            var access = AccessContext.Unrestricted;
            var companies = new CompanyService(_uow, new CompanyValidator(), access);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), access);
            _contracts = new ContractService(_uow, access);
            var loans = new LoanService(_uow, access);
            var attendance = new AttendanceService(_uow, access);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            var payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), access) { LoanRecorder = loans };
            var elements = new PayrollElementService(_uow, new PayrollElementValidator(), access);
            _batch = new BatchPayrollService(_employees, elements, loans, attendance, payroll, _contracts, _archive, _ => true, access);
            _rules = new WithoutContractRules(new SettingsService(_uow));
            _cnas = new CnasDeclarationService(companies, _employees, _archive, config, access) { Rules = _rules };
            _close = new MonthCloseService(_uow, _cnas) { Rules = _rules };
            _reports = new ReportService(companies, _employees, attendance, new LeaveService(_uow, access), loans,
                new AtsService(_uow, new EmployeeValidator(), access), new AssetService(_uow, access), new TrainingService(_uow, access), access)
            {
                Archive = _archive, Contracts = _contracts, Rules = _rules
            };

            _companyId = companies.Create(new Company
            {
                NameFr = "SARL Deux Sortes", Nif = "000916025478931", CnasEmployerNumber = "0910245789"
            }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long Hire(string last, decimal salary, bool withoutContract, bool contractRecord = true, PaymentMode mode = PaymentMode.Cash)
        {
            var hire = new DateTime(Year - 2, 1, 1);
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = mode,
                Nss = "01984000" + (1000 + salary / 1000m).ToString("0000"),
                ContractType = ContractType.Cdi, HireDate = hire, BaseSalary = salary, IsActive = true
            }).Value;
            if (contractRecord) _contracts.Activate(_contracts.CreateDraftFromEmployee(id).Value);
            if (withoutContract) Assert.That(_employees.SetContractKind(id, true, hire.Year, hire.Month).IsSuccess, Is.True);
            return id;
        }

        private Payslip Slip(long employeeId, int month) =>
            _archive.GetPayslipsByEmployee(employeeId).Where(x => x.Status == PayslipStatus.Active)
                .Where(p => { PayrollRun r = _archive.GetRun(p.RunId); return r.PeriodYear == Year && r.PeriodMonth == month; })
                .Select(p => _archive.GetPayslip(p.Id)).FirstOrDefault();

        private static void Say(string line) => TestContext.Progress.WriteLine(line);

        // ------------------------------------------------------------- the settings themselves

        [Test]
        public void The_defaults_are_the_owners_decisions_and_each_setting_has_a_title_and_one_sentence_in_both_languages()
        {
            Assert.That(_rules.InLedger, Is.False, "livre de paie: OUT");
            Assert.That(_rules.InRegister, Is.False, "registre du personnel: OUT");
            Assert.That(_rules.SalaryCertificateAllowed, Is.False, "attestation de salaire: OUT");
            Assert.That(_rules.WorkCertificateAllowed, Is.False, "attestation / certificat de travail: never issued");
            Assert.That(_rules.ContractCreatedAtHire, Is.False, "no contract record / PDF at hire");
            Assert.That(_rules.InPaymentLists, Is.True, "payment lists: IN");
            Assert.That(_rules.ExitSettlementAllowed, Is.True, "solde de tout compte: IN (simple pay sheet)");
            Assert.That(_rules.InExport, Is.True, "Excel export: IN with a column");
            Assert.That(_rules.SwitchIsCnasEntry, Is.True, "switch to avec contrat = CNAS entry");
            Assert.That(WithoutContractRules.Defaults.InLedger, Is.False);

            Assert.That(WithoutContractRules.All.Count, Is.EqualTo(9));
            foreach (WithoutContractRule r in WithoutContractRules.All)
            {
                Assert.That(new[] { r.TitleFr, r.TitleAr, r.SentenceFr, r.SentenceAr }.All(t => !string.IsNullOrWhiteSpace(t)), Is.True, r.Key);
                Assert.That(r.SentenceFr.Count(ch => ch == '.'), Is.LessThanOrEqualTo(1), "one sentence: " + r.Key);
                Say(r.Key + " = " + (r.DefaultOn ? "oui" : "non") + " · " + r.TitleFr + " — " + r.SentenceFr);
            }

            // A change is stored (and read back by a NEW object, as after a restart) and can be undone.
            _rules.Set(WithoutContractRules.Ledger, true);
            Assert.That(new WithoutContractRules(new SettingsService(_uow)).InLedger, Is.True);
            _rules.Set(WithoutContractRules.Ledger, false);
            Assert.That(new WithoutContractRules(new SettingsService(_uow)).InLedger, Is.False);
        }

        // ------------------------------------------------------------- month documents

        [Test]
        public void Livre_de_paie_payment_lists_and_register_follow_their_settings_with_totals_of_the_others_alone()
        {
            long a = Hire("AVEC", 50000m, false);
            long b = Hire("SANS", 40000m, true);
            Assert.That(_batch.Run(_companyId, Year, 3).Succeeded, Is.EqualTo(2));
            Payslip pa = Slip(a, 3), pb = Slip(b, 3);
            Say("avec net " + pa.NetSalaire.ToString("N2") + " · sans net " + pb.NetSalaire.ToString("N2"));

            // Livre de paie: OUT by default - one row, its totals = the other's payslip, still reconciled.
            PayrollJournal j = _close.BuildJournal(_companyId, Year, 3);
            Assert.That(j.Rows.Select(r => r.EmployeeId), Is.EquivalentTo(new[] { a }));
            Assert.That(j.Reconciled, Is.True);
            Assert.That(j.Totals.Net, Is.EqualTo(pa.NetSalaire));
            Assert.That(j.Totals.Brut, Is.EqualTo(pa.SalaireBrut));
            Assert.That(j.ExcludedWithoutContract, Is.EqualTo(1));
            Assert.That(j.Warnings.Any(w => w.Fr.StartsWith("1 employé(s) sans contrat ne sont pas dans le livre de paie")), Is.True);
            Say("livre (défaut) : " + j.Rows.Count + " ligne, net " + j.Totals.Net.ToString("N2"));
            _rules.Set(WithoutContractRules.Ledger, true);
            j = _close.BuildJournal(_companyId, Year, 3);
            Assert.That(j.Rows.Count, Is.EqualTo(2));
            Assert.That(j.Totals.Net, Is.EqualTo(pa.NetSalaire + pb.NetSalaire));
            Assert.That(j.Reconciled, Is.True);
            Say("livre (coché) : " + j.Rows.Count + " lignes, net " + j.Totals.Net.ToString("N2"));

            // Payment lists: IN by default - the boss pays him and sees him; OFF: out, totals without him.
            PaymentLists pay = _close.BuildPaymentLists(_companyId, Year, 3);
            Assert.That(pay.PayslipsNet, Is.EqualTo(pa.NetSalaire + pb.NetSalaire));
            Assert.That(pay.Get(PaymentChannel.Cash).Rows.Select(r => r.EmployeeId), Is.EquivalentTo(new[] { a, b }));
            Assert.That(pay.Notes, Is.Empty);
            _rules.Set(WithoutContractRules.PaymentLists, false);
            pay = _close.BuildPaymentLists(_companyId, Year, 3);
            Assert.That(pay.PayslipsNet, Is.EqualTo(pa.NetSalaire));
            Assert.That(pay.Get(PaymentChannel.Cash).Total + pay.UnassignedNet, Is.EqualTo(pay.PayslipsNet));
            Assert.That(pay.Get(PaymentChannel.Cash).Rows.Select(r => r.EmployeeId), Is.EquivalentTo(new[] { a }));
            Assert.That(pay.Notes.Count, Is.EqualTo(1));
            Assert.That(pay.Problems, Is.Empty, "a setting is information, not a problem");

            // Registre du personnel: OUT by default.
            Assert.That(_reports.GetPersonnelRegister(_companyId).Select(r => r.EmployeeId), Is.EquivalentTo(new[] { a }));
            Assert.That(_reports.GetPersonnelRegister(_companyId).Single().Order, Is.EqualTo(1));
            _rules.Set(WithoutContractRules.Register, true);
            Assert.That(_reports.GetPersonnelRegister(_companyId).Select(r => r.EmployeeId), Is.EquivalentTo(new[] { a, b }));
        }

        // ------------------------------------------------------------- certificates

        [Test]
        public void No_attestation_or_certificat_de_travail_and_no_attestation_de_salaire_for_him_unless_the_setting_allows()
        {
            long a = Hire("AVEC", 50000m, false);
            long b = Hire("SANS", 40000m, true);
            var certs = new WorkCertificateService(_uow, AccessContext.Unrestricted) { Rules = _rules };
            WorkCertificate Make(long id, CertificateType t) => new WorkCertificate { EmployeeId = id, Type = t, IssueDate = DateTime.Today, Body = "Texte libre" };

            foreach (CertificateType t in new[] { CertificateType.WorkCertificate, CertificateType.WorkExperience, CertificateType.SalaryCertificate })
            {
                var refused = certs.Save(Make(b, t));
                Assert.That(refused.IsSuccess, Is.False, t.ToString());
                Assert.That(refused.ErrorCode, Is.EqualTo("Certificate_WithoutContract"));
                Assert.That(certs.Save(Make(a, t)).IsSuccess, Is.True, "the other employee: " + t);
            }
            Say("refusé : " + certs.Save(Make(b, CertificateType.SalaryCertificate)).Error.Replace("\n", " / "));
            Assert.That(certs.Save(Make(b, CertificateType.Custom)).IsSuccess, Is.True, "a free document is not concerned");

            _rules.Set(WithoutContractRules.SalaryCertificate, true);
            Assert.That(certs.Save(Make(b, CertificateType.SalaryCertificate)).IsSuccess, Is.True);
            Assert.That(certs.Save(Make(b, CertificateType.WorkCertificate)).IsSuccess, Is.False, "each setting on its own");
            _rules.Set(WithoutContractRules.WorkCertificate, true);
            Assert.That(certs.Save(Make(b, CertificateType.WorkCertificate)).IsSuccess, Is.True);
            Assert.That(certs.Save(Make(b, CertificateType.WorkExperience)).IsSuccess, Is.True);
        }

        // ------------------------------------------------------------- CNAS entry on the switch

        [Test]
        public void Moving_to_avec_contrat_is_a_CNAS_entry_in_the_movements_of_that_month()
        {
            long b = Hire("SANS", 40000m, true);
            Assert.That(_employees.SetContractKind(b, false, Year, 6).IsSuccess, Is.True);

            IReadOnlyList<CnasMovementRow> june = _cnas.BuildMovements(_companyId, Year, new[] { 6 });
            CnasMovementRow entry = june.Single(r => r.EmployeeId == b);
            Assert.That(entry.IsEntry, Is.True);
            Assert.That(entry.Date, Is.EqualTo(new DateTime(Year, 6, 1)));
            Say("mouvements CNAS " + Year + "-06 : entrée " + entry.LastName + " le " + entry.Date.ToString("dd/MM/yyyy"));
            Assert.That(_cnas.BuildMovements(_companyId, Year, new[] { 5 }).Any(r => r.EmployeeId == b), Is.False);
            Assert.That(_cnas.BuildMovements(_companyId, Year, new[] { 7 }).Any(r => r.EmployeeId == b), Is.False);
            Assert.That(_cnas.BuildMovements(_companyId, Year - 2, new[] { 1 }).Any(r => r.EmployeeId == b), Is.False,
                "his hire « sans contrat » is still no movement");

            _rules.Set(WithoutContractRules.CnasEntry, false);
            Assert.That(_cnas.BuildMovements(_companyId, Year, new[] { 6 }).Any(r => r.EmployeeId == b), Is.False);
        }

        // ------------------------------------------------------------- Excel export

        [Test]
        public void The_employee_export_carries_a_column_saying_which_kind_and_follows_its_setting()
        {
            long a = Hire("AVEC", 50000m, false);
            long b = Hire("SANS", 40000m, true);
            var io = new EmployeeImportExportService(_uow, new EmployeeValidator(), AccessContext.Unrestricted) { Rules = _rules };
            string path = Path.Combine(_dir, "export.xlsx");

            io.Export(_companyId, path, ImportFileFormat.Xlsx);
            ImportTable t = EmployeeImportExportService.ReadFile(path);
            Assert.That(t.Headers.Last(), Is.EqualTo(EmployeeImportExportService.KindHeader));
            Assert.That(t.Rows.Count, Is.EqualTo(2));
            Assert.That(t.Rows.Single(r => r[0] == "SANS").Last(), Is.EqualTo("Sans contrat"));
            Assert.That(t.Rows.Single(r => r[0] == "AVEC").Last(), Is.EqualTo("Avec contrat"));

            // 1.68.0 (was: the kind column was named and left aside): the exported file comes back in with nothing ignored -
            // the kind column is read, so « Sans contrat » survives a round trip.
            ImportPreview preview = io.BuildPreview(_companyId, t, null);
            Assert.That(preview.IgnoredColumns, Is.Empty);
            Assert.That(preview.DuplicateCount, Is.EqualTo(2), "both already present, nothing changed");

            _rules.Set(WithoutContractRules.Export, false);
            io.Export(_companyId, path, ImportFileFormat.Xlsx);
            t = EmployeeImportExportService.ReadFile(path);
            Assert.That(t.Rows.Select(r => r[0]), Is.EquivalentTo(new[] { "AVEC" }));
        }

        // ------------------------------------------------------------- hire, batch, end of service

        [Test]
        public void A_hire_without_contract_has_no_contract_record_and_is_still_paid_by_the_monthly_run()
        {
            long b = Hire("SANS", 40000m, true, contractRecord: false);
            long c = Hire("OUBLI", 45000m, false, contractRecord: false);
            Assert.That(_contracts.GetByEmployee(b), Is.Empty);

            BatchPayrollPlan plan = _batch.Plan(_companyId, Year, 4);
            Assert.That(plan.Employees.Single(x => x.EmployeeId == b).Severity, Is.Not.EqualTo(BatchCheckSeverity.Blocking),
                "« sans contrat » has, by definition, no contract to activate");
            Assert.That(plan.Employees.Single(x => x.EmployeeId == c).Severity, Is.EqualTo(BatchCheckSeverity.Blocking),
                "an employee « avec contrat » with no contract is still stopped, as before");
            Assert.That(_batch.Run(_companyId, Year, 4).Succeeded, Is.EqualTo(1));
            Payslip pb = Slip(b, 4);
            Assert.That(pb.WithoutContract, Is.True);
            Assert.That(pb.Irg + pb.CnasEmployee + pb.CnasEmployer, Is.EqualTo(0m));
            Say("embauché sans contrat, aucun contrat enregistré : payé " + pb.NetSalaire.ToString("N2"));
        }

        [Test]
        public void His_solde_de_tout_compte_is_the_simple_pay_sheet_with_the_same_amounts_as_the_official_paper()
        {
            var s = new FinalSettlement { EmployeeName = "SANS Test", ExitDate = new DateTime(Year, 9, 15), RemainingDays = 6m, Amount = 10000m };
            var loans = new ExitLoanSettlement { Withheld = 3000m, NotCovered = 500m };
            loans.Lines.Add(new ExitLoanLine { LoanId = 1, Type = LoanType.Advance, Outstanding = 3500m, Withheld = 3000m, NotCovered = 500m });
            var equipment = new List<ExitEquipmentLine> { new ExitEquipmentLine { Name = "Téléphone", Value = 2000m, Deduct = true, Since = new DateTime(Year, 1, 1) } };
            var emp = new Employee { Id = 7, LastNameFr = "SANS", FirstNameFr = "Test", LastNameAr = "بدون", FirstNameAr = "اختبار", Poste = "Agent" };

            foreach (bool ar in new[] { false, true })
            {
                PaySheetModel m = PaySheetModel.ExitSettlement(s, emp, "SARL Deux Sortes", "Alger", loans, equipment, ar);
                LeaveSettlementDocument.EquipmentSplit(s.Amount, loans.Withheld, equipment, out decimal _, out decimal taken, out decimal _);
                Assert.That(m.TotalEarned, Is.EqualTo(10000m));
                Assert.That(m.Deductions.Select(d => d.Amount), Is.EqualTo(new[] { 3000m, taken }));
                Assert.That(m.Net, Is.EqualTo(m.TotalEarned - m.TotalDeductions));
                Assert.That(m.Net, Is.EqualTo(5000m));
                Assert.That(m.Facts.Count, Is.EqualTo(2), "exit date + what he still owes on loans");
                Assert.That(m.Year * 100 + m.Month, Is.EqualTo(Year * 100 + 9));
                byte[] pdf = Document.Create(new PaySheetDocument(m).Compose).GeneratePdf();
                Assert.That(pdf.Length, Is.GreaterThan(1000));
                Say((ar ? "AR" : "FR") + " solde simple : gagné " + m.TotalEarned.ToString("N2") + " · retenues " + m.TotalDeductions.ToString("N2")
                    + " · net " + m.Net.ToString("N2") + " · PDF " + pdf.Length + " octets");
            }
        }
    }
}
