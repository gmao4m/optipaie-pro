using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.63.0 - the employee « sans contrat », end to end on a temporary database through the real services:
    /// no CNAS (employee and employer), no IRG; his own deductions, time, advances and loans as for everyone;
    /// out of every official declaration with the totals correct WITHOUT him; a switch from a month, forward only,
    /// that never changes a paid month. Every figure is written to the test output (the proof in the report).
    /// </summary>
    [TestFixture]
    public sealed class WithoutContractTests
    {
        private static readonly int Year = DateTime.Today.Year - 1; // a past year: every month is payable

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private LoanService _loans;
        private AttendanceService _attendance;
        private ArchiveService _archive;
        private PayrollService _payroll;
        private BatchPayrollService _batch;
        private CnasDeclarationService _cnas;
        private MonthCloseService _close;
        private ReportService _reports;
        private AtsDrtDocumentService _ats;
        private long _companyId;

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-nocontract-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            var access = AccessContext.Unrestricted;
            var companies = new CompanyService(_uow, new CompanyValidator(), access);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), access);
            _contracts = new ContractService(_uow, access);
            _loans = new LoanService(_uow, access);
            _attendance = new AttendanceService(_uow, access);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            _payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), access) { LoanRecorder = _loans };
            var elements = new PayrollElementService(_uow, new PayrollElementValidator(), access);
            _batch = new BatchPayrollService(_employees, elements, _loans, _attendance, _payroll, _contracts, _archive, _ => true, access);
            _cnas = new CnasDeclarationService(companies, _employees, _archive, config, access);
            _close = new MonthCloseService(_uow, _cnas);
            _reports = new ReportService(companies, _employees, _attendance, new LeaveService(_uow, access), _loans,
                new AtsService(_uow, new EmployeeValidator(), access), new AssetService(_uow, access), new TrainingService(_uow, access), access)
            {
                Archive = _archive
            };
            _ats = new AtsDrtDocumentService(companies, _employees, _archive);

            _companyId = companies.Create(new Company
            {
                NameFr = "SARL Deux Sortes", Nif = "000916025478931", CnasEmployerNumber = "0910245789",
                BtphSector = true, CacobatphEnabled = true
            }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long Hire(string last, decimal salary, bool withoutContract = false)
        {
            var hire = new DateTime(Year - 2, 1, 1);
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                Nss = "01984000" + (1000 + salary / 1000m).ToString("0000"),
                ContractType = ContractType.Cdi, HireDate = hire, BaseSalary = salary, IsActive = true
            }).Value;
            _contracts.Activate(_contracts.CreateDraftFromEmployee(id).Value);
            if (withoutContract) Assert.That(_employees.SetContractKind(id, true, hire.Year, hire.Month).IsSuccess, Is.True);
            return id;
        }

        private Payslip Slip(long employeeId, int month)
        {
            foreach (Payslip p in _archive.GetPayslipsByEmployee(employeeId).Where(x => x.Status == PayslipStatus.Active))
            {
                PayrollRun run = _archive.GetRun(p.RunId);
                if (run.PeriodYear == Year && run.PeriodMonth == month) return _archive.GetPayslip(p.Id);
            }
            return null;
        }

        private void Run(int month, int expected)
        {
            BatchPayrollResult r = _batch.Run(_companyId, Year, month);
            Assert.That(r.Succeeded, Is.EqualTo(expected), string.Join(" | ", r.Results.Select(x => x.Message)));
        }

        private static void Print(string title, Payslip p)
        {
            TestContext.Progress.WriteLine(title + " : brut " + p.SalaireBrut.ToString("N2") + " · base cotisable " + p.BaseCotisable.ToString("N2")
                + " · CNAS salarié " + p.CnasEmployee.ToString("N2") + " · CNAS employeur " + p.CnasEmployer.ToString("N2")
                + " · base imposable " + p.BaseImposable.ToString("N2") + " · IRG " + p.Irg.ToString("N2")
                + " · net " + p.NetSalaire.ToString("N2") + " · sans contrat " + p.WithoutContract);
            foreach (PayrollDetail d in p.Details)
                TestContext.Progress.WriteLine("    " + (d.ElementType == ElementType.Gain ? "+ " : "- ") + d.LabelFr + "  " + d.Amount.ToString("N2"));
        }

        // ------------------------------------------------------------- the rule of the kind

        [Test]
        public void An_employee_with_no_row_is_with_contract_and_rows_apply_from_their_month_forward()
        {
            Assert.That(EmployeeContractKind.IsWithoutContract(new EmployeeContractKind[0], Year, 5), Is.False);
            var rows = new[]
            {
                new EmployeeContractKind { Id = 1, FromDate = new DateTime(Year, 1, 1), WithoutContract = true },
                new EmployeeContractKind { Id = 2, FromDate = new DateTime(Year, 3, 1), WithoutContract = false }
            };
            Assert.That(EmployeeContractKind.IsWithoutContract(rows, Year - 1, 12), Is.False, "before the first row: avec contrat");
            Assert.That(EmployeeContractKind.IsWithoutContract(rows, Year, 1), Is.True);
            Assert.That(EmployeeContractKind.IsWithoutContract(rows, Year, 2), Is.True);
            Assert.That(EmployeeContractKind.IsWithoutContract(rows, Year, 3), Is.False);

            IReadOnlyList<ContractKindPeriod> periods = EmployeeContractKind.Periods(rows, new DateTime(Year, 1, 10));
            Assert.That(periods.Count, Is.EqualTo(2), "his card shows both periods");
            Assert.That(periods[0].WithoutContract && periods[0].FromMonth == new DateTime(Year, 1, 1) && periods[0].ToMonth == new DateTime(Year, 2, 1), Is.True);
            Assert.That(!periods[1].WithoutContract && periods[1].FromMonth == new DateTime(Year, 3, 1) && periods[1].ToMonth == null, Is.True);
        }

        [Test]
        public void Every_existing_employee_stays_with_contract_and_is_calculated_as_before()
        {
            long a = Hire("ANCIEN", 50000m);
            Assert.That(_employees.GetContractKinds(a), Is.Empty, "no row is written for anyone");
            using (IUnitOfWork u = _uow.Create())
                Assert.That(u.Employees.GetContractKindsForCompany(_companyId), Is.Empty);
            Run(1, 1);
            Payslip p = Slip(a, 1);
            Assert.That(p.WithoutContract, Is.False);
            Assert.That(p.LegalDeductionsApplied, Is.True);
            Assert.That(p.CnasEmployee, Is.GreaterThan(0m));
            Assert.That(p.CnasEmployer, Is.GreaterThan(0m));
        }

        // ------------------------------------------------------------- proof 1: side by side

        [Test]
        public void Proof1_two_employees_same_salary_one_without_contract_side_by_side()
        {
            long with = Hire("AVEC", 50000m);
            long without = Hire("SANS", 50000m, withoutContract: true);
            Run(1, 2);

            Payslip a = Slip(with, 1), b = Slip(without, 1);
            Print("AVEC contrat", a);
            Print("SANS contrat", b);

            Assert.That(b.SalaireBrut, Is.EqualTo(a.SalaireBrut), "same gross: his pay itself does not change");
            Assert.That(a.CnasEmployee, Is.EqualTo(Math.Round(a.BaseCotisable * 0.09m, 2)).Within(0.01m));
            Assert.That(a.CnasEmployer, Is.GreaterThan(0m));
            Assert.That(a.Irg, Is.GreaterThan(0m));
            Assert.That(b.CnasEmployee, Is.EqualTo(0m), "no employee social contribution");
            Assert.That(b.CnasEmployer, Is.EqualTo(0m), "no employer social contribution");
            Assert.That(b.Irg, Is.EqualTo(0m), "no income tax");
            Assert.That(b.NetSalaire, Is.EqualTo(b.SalaireBrut), "no deduction of his own: he receives his gross");
            Assert.That(b.WithoutContract, Is.True);
            Assert.That(b.LegalDeductionsApplied, Is.False);
            Assert.That(a.NetSalaire, Is.EqualTo(a.SalaireBrut - a.CnasEmployee - a.Irg));
        }

        // ------------------------------------------------------------- proof 2: advance + two absences

        [Test]
        public void Proof2_advance_and_two_absences_land_on_him_and_the_money_balances()
        {
            long without = Hire("SANS", 50000m, withoutContract: true);
            long with = Hire("AVEC", 50000m);
            var r = _loans.Save(new Loan
            {
                EmployeeId = without, Type = LoanType.Advance, Principal = 10000m, MonthlyInstallment = 10000m,
                StartYear = Year, StartMonth = 2
            });
            Assert.That(r.IsSuccess, Is.True, r.Error);
            foreach (long id in new[] { without, with })
                _attendance.SetDayStatusBulk(new List<AttendanceDayStatus>
                {
                    new AttendanceDayStatus(id, new DateTime(Year, 2, 3), AttendanceStatus.Absent),
                    new AttendanceDayStatus(id, new DateTime(Year, 2, 4), AttendanceStatus.Absent)
                });
            Run(2, 2);

            Payslip b = Slip(without, 2), a = Slip(with, 2);
            Print("SANS contrat, avance + 2 absences", b);
            Print("AVEC contrat, 2 absences", a);

            decimal advance = b.Details.Where(d => d.ElementType == ElementType.Deduction && LoanLines.IsAdvance(d.LabelFr)).Sum(d => d.Amount);
            // The two absences prorate his base salary exactly as for everyone (no separate line in this set-up).
            decimal absence = 50000m - b.SalaireBrut;
            Assert.That(advance, Is.EqualTo(10000m), "the advance is withheld");
            Assert.That(absence, Is.GreaterThan(0m), "the two absences are withheld");
            Assert.That(b.SalaireBrut, Is.EqualTo(a.SalaireBrut), "his absences are counted exactly as for everyone: same time, same gross");
            TestContext.Progress.WriteLine("2 absences : -" + absence.ToString("N2") + " sur le salaire de base (identique pour les deux)");
            Assert.That(b.CnasEmployee + b.CnasEmployer + b.Irg, Is.EqualTo(0m));

            decimal gains = b.Details.Where(d => d.ElementType == ElementType.Gain).Sum(d => d.Amount);
            decimal deductions = b.Details.Where(d => d.ElementType == ElementType.Deduction).Sum(d => d.Amount);
            Assert.That(b.NetSalaire, Is.EqualTo(gains - deductions), "net = what he earned - his own deductions, to the dinar");
            Assert.That(b.NetSalaire, Is.EqualTo(b.SalaireBrut - advance));

            LoanSummary s = _loans.GetSummary(r.Value);
            Assert.That(s.Repaid, Is.EqualTo(10000m), "the loan ledger received exactly what the payslip withheld");
            Assert.That(s.Outstanding, Is.EqualTo(0m));
            LoanLedgerCheck check = _loans.CheckCompany(_companyId);
            Assert.That(check.Problems, Is.Empty, string.Join(" | ", check.Problems));
            Assert.That(check.TotalGranted, Is.EqualTo(check.TotalDeductedOnPayslips + check.TotalRepaidByHand
                + check.TotalTakenAtExit + check.TotalWrittenOff + check.TotalRemaining), "the money balances to the dinar");
            Assert.That(check.TotalOnLivePayslips, Is.EqualTo(check.TotalDeductedOnPayslips));
            TestContext.Progress.WriteLine("Avance : accordé " + check.TotalGranted.ToString("N2") + " = retenu sur bulletins "
                + check.TotalDeductedOnPayslips.ToString("N2") + " + reste " + check.TotalRemaining.ToString("N2"));
        }

        // ------------------------------------------------------------- proof 3: declarations

        [Test]
        public void Proof3_the_declarations_hold_only_the_contracted_with_correct_totals()
        {
            long a1 = Hire("AVEC1", 50000m);
            long a2 = Hire("AVEC2", 62000m);
            long s1 = Hire("SANS1", 50000m, withoutContract: true);
            long s2 = Hire("SANS2", 41000m, withoutContract: true);
            Run(3, 4);

            List<Payslip> all = new[] { a1, a2, s1, s2 }.Select(id => Slip(id, 3)).ToList();
            List<Payslip> declared = all.Where(p => !p.WithoutContract).ToList();
            foreach (Payslip p in all) Print("Mars", p);

            CnasDacReport dac = _cnas.BuildDac(_companyId, Year, new[] { 3 });
            Assert.That(dac.Effectif, Is.EqualTo(2), "the DAC counts the two contracted employees only");
            Assert.That(dac.Assiette, Is.EqualTo(declared.Sum(p => p.BaseCotisable)), "assiette WITHOUT them (not with a zero)");
            Assert.That(dac.Assiette, Is.LessThan(all.Sum(p => p.BaseCotisable)), "their base would otherwise have been counted");
            Assert.That(dac.FrozenCnasEmployee, Is.EqualTo(declared.Sum(p => p.CnasEmployee)));
            Assert.That(dac.FrozenCnasEmployer, Is.EqualTo(declared.Sum(p => p.CnasEmployer)));
            TestContext.Progress.WriteLine("DAC mars : effectif " + dac.Effectif + " · assiette " + dac.Assiette.ToString("N2")
                + " · CNAS salarié " + dac.FrozenCnasEmployee.ToString("N2") + " · employeur " + dac.FrozenCnasEmployer.ToString("N2"));

            CnasDasReport das = _cnas.BuildDas(_companyId, Year);
            Assert.That(das.Employees.Select(e => e.EmployeeId), Is.EquivalentTo(new[] { a1, a2 }), "the DAS lists the contracted only");

            Assert.That(_cnas.BuildMovements(_companyId, Year - 2, new[] { 1 }).Select(m => m.EmployeeId), Is.EquivalentTo(new[] { a1, a2 }),
                "their hire is no CNAS movement");
            Assert.That(_cnas.CheckReadiness(_companyId, Year).Employees.Select(e => e.EmployeeId), Is.EquivalentTo(new[] { a1, a2 }));

            TaxTotals tax = _close.BuildTaxTotals(_companyId, Year, 3);
            Assert.That(tax.Rows.Select(x => x.EmployeeId), Is.EquivalentTo(new[] { a1, a2 }));
            Assert.That(tax.Totals.Irg, Is.EqualTo(declared.Sum(p => p.Irg)));
            Assert.That(tax.Totals.Cotisable, Is.EqualTo(declared.Sum(p => p.BaseCotisable)));
            Assert.That(tax.Totals.Brut, Is.EqualTo(declared.Sum(p => p.SalaireBrut)));
            Assert.That(tax.Reconciled, Is.True, "the G50 working paper still reconciles with the DAC");
            Assert.That(tax.ExcludedWithoutContract, Is.EqualTo(2));
            Assert.That(tax.Notes.Single().Fr, Does.Contain("2 employé(s) sans contrat"));
            TestContext.Progress.WriteLine("IRG et cotisations mars : IRG " + tax.Totals.Irg.ToString("N2") + " · brut " + tax.Totals.Brut.ToString("N2"));

            // The CACOBATPH declarations (from the roster) leave them out too.
            ReportTable das2 = _reports.Build(ReportService.DasCacobatph, _companyId, Year, 3);
            Assert.That(das2.Rows.Count, Is.EqualTo(3), "two employees + the total line");
            Assert.That(das2.Rows.Last()[4], Is.EqualTo(((50000m + 62000m) * 12m).ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))));

            // The ATS grid of a « sans contrat » month is empty (no CNAS month).
            Assert.That(_ats.BuildContributionsFromPayroll(_companyId, s1, new DateTime(Year, 3, 1), 1, false).Count(c => c.IsActive), Is.EqualTo(0));
            Assert.That(_ats.BuildContributionsFromPayroll(_companyId, a1, new DateTime(Year, 3, 1), 1, false).Count(c => c.IsActive), Is.EqualTo(1));

            // Owner's decisions (settings, defaults): the livre de paie holds only the contracted, the payment
            // lists keep everyone paid (the boss pays him and must see him there).
            PayrollJournal journal = _close.BuildJournal(_companyId, Year, 3);
            Assert.That(journal.Rows.Count, Is.EqualTo(2));
            Assert.That(journal.Totals.Net, Is.EqualTo(all.Where(p => !p.WithoutContract).Sum(p => p.NetSalaire)));
            Assert.That(journal.Reconciled, Is.True);
            Assert.That(_close.BuildPaymentLists(_companyId, Year, 3).PayslipsNet, Is.EqualTo(all.Sum(p => p.NetSalaire)));
        }

        // ------------------------------------------------------------- the report

        [Test]
        public void The_report_gives_their_pay_and_the_company_total_split_in_two()
        {
            long a = Hire("AVEC", 50000m);
            long s1 = Hire("SANS1", 40000m, withoutContract: true);
            long s2 = Hire("SANS2", 30000m, withoutContract: true);
            Run(4, 3);
            ReportTable t = _reports.Build(ReportService.WithoutContract, _companyId, Year, 4);
            foreach (IReadOnlyList<string> row in t.Rows) TestContext.Progress.WriteLine(string.Join(" | ", row));

            var fr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            decimal netA = Slip(a, 4).NetSalaire, net1 = Slip(s1, 4).NetSalaire, net2 = Slip(s2, 4).NetSalaire;
            Assert.That(t.Rows.Count, Is.EqualTo(2 + 3));
            Assert.That(t.Rows[2][0], Is.EqualTo("TOTAL sans contrat (2)"));
            Assert.That(t.Rows[2][3], Is.EqualTo((net1 + net2).ToString("N2", fr)));
            Assert.That(t.Rows[3][0], Is.EqualTo("TOTAL avec contrat (1)"));
            Assert.That(t.Rows[3][3], Is.EqualTo(netA.ToString("N2", fr)));
            Assert.That(t.Rows[4][0], Is.EqualTo("TOTAL entreprise (3)"));
            Assert.That(t.Rows[4][3], Is.EqualTo((netA + net1 + net2).ToString("N2", fr)));
        }

        // ------------------------------------------------------------- proof 4: the switch

        [Test]
        public void Proof4_switch_from_a_month_the_closed_month_is_unchanged_and_the_next_is_taxed()
        {
            long s = Hire("SANS", 50000m, withoutContract: true);
            long other = Hire("AVEC", 50000m);
            Run(5, 2);
            Payslip mayBefore = Slip(s, 5);
            CnasDacReport dacBefore = _cnas.BuildDac(_companyId, Year, new[] { 5 });

            OptiPaie.Core.Primitives.Result refused = _employees.SetContractKind(s, false, Year, 5);
            Assert.That(refused.IsFailure, Is.True, "a paid month never changes");
            Assert.That(refused.ErrorCode, Is.EqualTo("Employee_KindMonthPaid"));
            TestContext.Progress.WriteLine("Refus : " + refused.Error);

            Assert.That(_employees.SetContractKind(s, false, Year, 6).IsSuccess, Is.True);
            Run(6, 2);

            Payslip mayAfter = Slip(s, 5);
            Payslip june = Slip(s, 6);
            Print("Mai (fermé, sans contrat)", mayAfter);
            Print("Juin (avec contrat)", june);
            foreach (var prop in typeof(Payslip).GetProperties().Where(p => p.PropertyType.IsValueType || p.PropertyType == typeof(string)))
                Assert.That(prop.GetValue(mayAfter), Is.EqualTo(prop.GetValue(mayBefore)), "May payslip " + prop.Name + " unchanged");
            Assert.That(mayAfter.Details.Select(d => d.LabelFr + d.Amount), Is.EqualTo(mayBefore.Details.Select(d => d.LabelFr + d.Amount)));

            CnasDacReport dacAfter = _cnas.BuildDac(_companyId, Year, new[] { 5 });
            Assert.That(dacAfter.Effectif == dacBefore.Effectif && dacAfter.Assiette == dacBefore.Assiette, Is.True, "May's DAC unchanged");

            Assert.That(june.WithoutContract, Is.False);
            Assert.That(june.CnasEmployee, Is.EqualTo(Slip(other, 6).CnasEmployee), "June is taxed like anyone with a contract");
            Assert.That(june.Irg, Is.EqualTo(Slip(other, 6).Irg));
            Assert.That(june.NetSalaire, Is.EqualTo(Slip(other, 6).NetSalaire));
            Assert.That(_cnas.BuildDac(_companyId, Year, new[] { 6 }).Effectif, Is.EqualTo(2), "June he is declared");

            IReadOnlyList<ContractKindPeriod> periods = EmployeeContractKind.Periods(_employees.GetContractKinds(s), _employees.Get(s).HireDate);
            Assert.That(periods.Count, Is.EqualTo(2), "his card shows both periods");
            Assert.That(periods[1].FromMonth, Is.EqualTo(new DateTime(Year, 6, 1)));
        }

        [Test]
        public void A_second_change_the_same_way_writes_nothing()
        {
            long s = Hire("SANS", 50000m, withoutContract: true);
            Assert.That(_employees.SetContractKind(s, true, Year, 3).IsSuccess, Is.True);
            Assert.That(_employees.GetContractKinds(s).Count, Is.EqualTo(1));
        }
    }
}
