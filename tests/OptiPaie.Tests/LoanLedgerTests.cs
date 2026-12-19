using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Payroll;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// The advances-and-loans fix (0048), on real SQLite and the real payroll chain (month run,
    /// payroll service with the in-transaction loan recorder, payslip revision):
    ///   1. an advance larger than the net never blocks the payslip — capped, the rest carried;
    ///   2. two advances in one month are two payslip lines, each with its own number and balance;
    ///   3. a month repaid by hand is not withheld again;
    ///   4. a payslip deduction cannot be removed from the loan, a repaid loan cannot be deleted;
    ///   5. a leaver's balance is taken from the end-of-service amount and the loan closed, once;
    ///   6. a month already issued is kept with a reason, or redone with its deductions given back first;
    ///   7. the payslip and its loan record are saved together or not at all.
    /// Every test ends with the ledger proof: granted = recovered + written off + remaining, and
    /// every payslip's recovery lines equal what the loans recorded for it.
    /// </summary>
    [TestFixture]
    public sealed class LoanLedgerTests
    {
        private string _directory;
        private IUnitOfWorkFactory _uow;
        private IEmployeeService _employees;
        private IContractService _contracts;
        private LoanService _loans;
        private IArchiveService _archive;
        private PayrollService _payroll;
        private BatchPayrollService _batch;
        private PayslipRevisionService _revision;
        private long _companyId;

        // A past year, so every month is payable whatever today's date.
        private static readonly int Year = DateTime.Today.Year - 1;

        [SetUp]
        public void SetUp()
        {
            _directory = Path.Combine(Path.GetTempPath(), "optipaie-ledger-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_directory, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();

            _uow = new UnitOfWorkFactory(factory);
            var access = OptiPaie.Core.Security.AccessContext.Unrestricted;
            var companies = new CompanyService(_uow, new CompanyValidator(), access);
            _employees = new EmployeeService(_uow, new EmployeeValidator(), access);
            _contracts = new ContractService(_uow, access);
            var elements = new PayrollElementService(_uow, new PayrollElementValidator(), access);
            _loans = new LoanService(_uow, access);
            var attendance = new AttendanceService(_uow, access);
            _archive = new ArchiveService(_uow);
            var config = new ConfigurationService(_uow);
            _payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), access) { LoanRecorder = _loans };
            _revision = new PayslipRevisionService(_uow, _payroll, config, _loans, access);
            _batch = new BatchPayrollService(_employees, elements, _loans, attendance, _payroll, _contracts, _archive, _ => true, access)
            {
                CancelPayslip = (id, reason) => _revision.Cancel(id, reason)
            };

            _companyId = companies.Create(new Company { NameFr = "SARL Ledger", Nif = "000000000000000" }).Value;
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_directory, true); } catch (IOException) { }
        }

        private long AddEmployee(string last, decimal salary)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _companyId, LastNameFr = last, FirstNameFr = "Test", Poste = "Agent",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash,
                ContractType = ContractType.Cdi, HireDate = new DateTime(Year - 3, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            _contracts.Activate(_contracts.CreateDraftFromEmployee(id).Value);
            return id;
        }

        private long Grant(long employeeId, LoanType type, decimal principal, decimal installment, int month)
        {
            var r = _loans.Save(new Loan
            {
                EmployeeId = employeeId, Type = type, Principal = principal, MonthlyInstallment = installment,
                StartYear = Year, StartMonth = month
            });
            Assert.That(r.IsSuccess, Is.True, r.Error);
            return r.Value;
        }

        private Payslip SlipOf(long employeeId, int month)
        {
            foreach (Payslip p in _archive.GetPayslipsByEmployee(employeeId).Where(x => x.Status == PayslipStatus.Active))
            {
                PayrollRun run = _archive.GetRun(p.RunId);
                if (run.PeriodYear == Year && run.PeriodMonth == month) return _archive.GetPayslip(p.Id);
            }

            return null;
        }

        private static decimal Recovery(Payslip p) => p.Details
            .Where(d => d.ElementType == ElementType.Deduction && LoanLines.IsRecovery(d.LabelFr)).Sum(d => d.Amount);

        private void AssertLedgerCloses()
        {
            LoanLedgerCheck check = _loans.CheckCompany(_companyId);
            Assert.That(check.Problems, Is.Empty, string.Join(" | ", check.Problems));
            Assert.That(check.TotalGranted, Is.EqualTo(check.TotalDeductedOnPayslips + check.TotalRepaidByHand
                + check.TotalTakenAtExit + check.TotalWrittenOff + check.TotalRemaining));
            Assert.That(check.TotalOnLivePayslips, Is.EqualTo(check.TotalDeductedOnPayslips));
            // 1.51.0: data written by this version never needs the rollback repair (no false alarm).
            LedgerRepairResult repair = _loans.RepairLedger(false);
            Assert.That(repair.Fixes, Is.EqualTo(0), string.Join(" | ", repair.Lines));
        }

        // ------------------------------------------------------------------ 1.64.0 — the screen's one read

        [Test]
        public void CompanyBook_GivesExactlyWhatThePerLoanReadsGive_ForEveryLoan()
        {
            long a = AddEmployee("AMRANI", 60000m);
            long b = AddEmployee("BENALI", 45000m);
            long c = AddEmployee("CHERIF", 52000m);
            long loanA = Grant(a, LoanType.Loan, 30000m, 10000m, 6);
            Grant(a, LoanType.Advance, 8000m, 8000m, 7);
            long loanB = Grant(b, LoanType.Loan, 24000m, 6000m, 6);
            Grant(c, LoanType.Advance, 5000m, 5000m, 6);
            Assert.That(_loans.SetDeferral(loanA, Year, 7, true).IsSuccess, Is.True);
            Assert.That(_loans.AddManualRepayment(loanB, Year, 7, 6000m).IsSuccess, Is.True);
            _batch.Run(_companyId, Year, 6);
            _batch.Run(_companyId, Year, 7);
            _batch.Run(_companyId, Year, 8);

            IReadOnlyList<LoanBookRow> book = _loans.GetCompanyBook(_companyId);
            IReadOnlyList<LoanSummary> listed = _loans.GetByCompany(_companyId);
            Assert.That(book.Count, Is.EqualTo(4));
            Assert.That(book.Select(r => r.Loan.Id), Is.EqualTo(listed.Select(s => s.LoanId)), "same loans, same order");

            foreach (LoanBookRow row in book)
            {
                long id = row.Loan.Id;
                AssertSame(row.Summary, _loans.GetSummary(id), "summary of loan " + id, ignore: "EmployeeName");
                AssertSame(row.Summary, listed.Single(s => s.LoanId == id), "listed summary of loan " + id);
                AssertSame(row.Loan, _loans.Get(id), "loan " + id);
                List<LoanRepayment> reps = _loans.GetRepayments(id).ToList();
                Assert.That(row.Repayments.Count, Is.EqualTo(reps.Count), "repayments of loan " + id);
                for (int i = 0; i < reps.Count; i++) AssertSame(row.Repayments[i], reps[i], "repayment " + i + " of loan " + id);
                List<LoanScheduleLine> sched = _loans.GetSchedule(id).ToList();
                Assert.That(row.Schedule.Count, Is.EqualTo(sched.Count), "schedule of loan " + id);
                for (int i = 0; i < sched.Count; i++) AssertSame(row.Schedule[i], sched[i], "schedule line " + i + " of loan " + id);
            }
            AssertLedgerCloses();
        }

        private static void AssertSame(object x, object y, string what, string ignore = null)
        {
            Assert.That(x, Is.Not.Null, what);
            Assert.That(y, Is.Not.Null, what);
            foreach (System.Reflection.PropertyInfo prop in x.GetType().GetProperties())
            {
                if (prop.Name == ignore || prop.GetIndexParameters().Length > 0) continue;
                Assert.That(prop.GetValue(x), Is.EqualTo(prop.GetValue(y)), what + " · " + prop.Name);
            }
        }

        // ------------------------------------------------------------------ 1. the cap

        [Test]
        public void AdvanceLargerThanNet_PayslipIsPaid_TheRestIsCarried_ThenTaken()
        {
            long emp = AddEmployee("TOUATI", 40000m);
            long loan = Grant(emp, LoanType.Advance, 60000m, 60000m, 6);

            BatchPayrollResult june = _batch.Run(_companyId, Year, 6);
            Assert.That(june.Succeeded, Is.EqualTo(1), june.Results.Single().Message);
            Payslip p6 = SlipOf(emp, 6);
            Assert.That(p6.NetSalaire, Is.GreaterThanOrEqualTo(0m), "never a negative net");
            Assert.That(p6.NetSalaire, Is.EqualTo(0m), "the advance takes everything the net allows, no more");
            decimal taken6 = Recovery(p6);
            Assert.That(taken6, Is.GreaterThan(0m));
            Assert.That(june.Results.Single().Message, Does.Contain("reportés"), "the cap is said, never silent");

            PayslipLoanLine box6 = p6.LoanLines.Single();
            Assert.That(box6.Withheld, Is.EqualTo(taken6));
            Assert.That(box6.Postponed, Is.EqualTo(60000m - taken6), "the carry is printed on the payslip");
            Assert.That(box6.BalanceAfter, Is.EqualTo(60000m - taken6));
            Assert.That(_loans.GetSummary(loan).Carry, Is.EqualTo(60000m - taken6));

            // July takes the carried rest (the advance's instalment is the whole amount), and settles it.
            _batch.Run(_companyId, Year, 7);
            Payslip p7 = SlipOf(emp, 7);
            Assert.That(Recovery(p7), Is.EqualTo(60000m - taken6));
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(0m));
            Assert.That(_loans.GetSummary(loan).Carry, Is.EqualTo(0m), "the carry is caught up");
            Assert.That(_loans.Get(loan).Status, Is.EqualTo(LoanStatus.Settled));

            // June: the employee is not lost - the payment screen names him with his real net (0: nothing
            // to transfer). July: he is on the transfer list with the payslip's net.
            PaymentLists june6 = new MonthCloseService(_uow).BuildPaymentLists(_companyId, Year, 6);
            Assert.That(june6.Problems.Any(n => n.Fr.Contains("TOUATI") && n.Fr.Contains("nul")), Is.True);
            Assert.That(june6.PayslipsNet, Is.EqualTo(p6.NetSalaire));
            PaymentLists july = new MonthCloseService(_uow).BuildPaymentLists(_companyId, Year, 7);
            Assert.That(july.Lists.Values.SelectMany(l => l.Rows).Single(r => r.EmployeeId == emp).Net, Is.EqualTo(p7.NetSalaire));
            AssertLedgerCloses();
        }

        [Test]
        public void LoanCapped_CarryIsAddedToTheNextInstalment()
        {
            long emp = AddEmployee("FERHAT", 30000m);
            long loan = Grant(emp, LoanType.Loan, 60000m, 30000m, 6); // 30 000 a month on a ~26 000 net

            _batch.Run(_companyId, Year, 6);
            decimal taken6 = Recovery(SlipOf(emp, 6));
            decimal carry = 30000m - taken6;
            Assert.That(carry, Is.GreaterThan(0m));
            Assert.That(_loans.GetMonthlyDue(emp, Year, 7).Single().Due, Is.EqualTo(Math.Min(30000m + carry, 60000m - taken6)),
                "next month asks the instalment plus the carry");
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 2. one line per advance

        [Test]
        public void TwoAdvancesInOneMonth_AreTwoLines_EachWithItsNumberAndBalance()
        {
            long emp = AddEmployee("GHERBI", 48000m);
            Grant(emp, LoanType.Advance, 5000m, 5000m, 6);
            Grant(emp, LoanType.Advance, 7000m, 7000m, 6);

            _batch.Run(_companyId, Year, 6);
            Payslip p = SlipOf(emp, 6);
            var lines = p.Details.Where(d => LoanLines.IsAdvance(d.LabelFr)).Select(d => d.Amount).ToList();
            Assert.That(lines, Is.EqualTo(new[] { 5000m, 7000m }), "two lines, not one of 12 000");
            Assert.That(p.LoanLines.Count, Is.EqualTo(2));
            Assert.That(p.LoanLines.All(l => l.InstallmentNo == 1 && l.InstallmentCount == 1 && l.BalanceAfter == 0m), Is.True);
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 3. repaid by hand

        [Test]
        public void MonthRepaidByHand_IsNotWithheldAgain()
        {
            long emp = AddEmployee("MEZIANE", 92000m);
            long loan = Grant(emp, LoanType.Loan, 20000m, 10000m, 6);
            Assert.That(_loans.AddManualRepayment(loan, Year, 6, 10000m).IsSuccess, Is.True);

            _batch.Run(_companyId, Year, 6);
            Assert.That(Recovery(SlipOf(emp, 6)), Is.EqualTo(0m), "June was paid in cash: nothing withheld");
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(10000m));

            _batch.Run(_companyId, Year, 7);
            Assert.That(Recovery(SlipOf(emp, 7)), Is.EqualTo(10000m));
            Assert.That(_loans.GetSummary(loan).Repaid, Is.EqualTo(20000m), "20 000 recovered for a 20 000 loan, not 30 000");
            Assert.That(_loans.Get(loan).Status, Is.EqualTo(LoanStatus.Settled));
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 4. no erasing money taken

        [Test]
        public void DeductionOnAPayslip_CannotBeRemovedOrDeleted_FromTheLoan()
        {
            long emp = AddEmployee("MEDJANI", 65000m);
            long loan = Grant(emp, LoanType.Loan, 30000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);

            Assert.That(_loans.RemoveRepayment(_loans.GetRepayments(loan).Single().Id).ErrorCode, Is.EqualTo("Loan_RepaymentOnPayslip"));
            Assert.That(_loans.Delete(loan).ErrorCode, Is.EqualTo("Loan_DeleteRecovered"));
            Assert.That(_loans.GetSummary(loan).Repaid, Is.EqualTo(10000m));
            Assert.That(_loans.GetMonthlyDue(emp, Year, 7).Single().Due, Is.EqualTo(10000m), "no fourth instalment appears");
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 5. the leaver

        [Test]
        public void Leaver_BalanceTakenFromTheEndOfServiceAmount_LoanClosed_Once()
        {
            long emp = AddEmployee("SLIMANI", 68000m);
            long loan = Grant(emp, LoanType.Loan, 40000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(30000m));

            ExitLoanSettlement s = _loans.SettleForExit(emp, new DateTime(Year, 6, 30), 56666.67m);
            Assert.That(s.OutstandingBefore, Is.EqualTo(30000m));
            Assert.That(s.Withheld, Is.EqualTo(30000m));
            Assert.That(s.NotCovered, Is.EqualTo(0m));
            Assert.That(_loans.Get(loan).Status, Is.EqualTo(LoanStatus.Settled), "closed on the end-of-service document");
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(0m));

            int movements = _loans.GetMovements(loan).Count;
            ExitLoanSettlement reprint = _loans.SettleForExit(emp, new DateTime(Year, 6, 30), 56666.67m);
            Assert.That(reprint.AlreadyRecorded, Is.True);
            Assert.That(reprint.Withheld, Is.EqualTo(30000m));
            Assert.That(_loans.GetMovements(loan).Count, Is.EqualTo(movements), "a reprint writes nothing");
            AssertLedgerCloses();
        }

        [Test]
        public void Leaver_NotCoveredRest_IsNamed_AndTheLoanIsClosed()
        {
            long emp = AddEmployee("SAADI", 48000m);
            long loan = Grant(emp, LoanType.Loan, 40000m, 10000m, 6);

            ExitLoanSettlement s = _loans.SettleForExit(emp, new DateTime(Year, 6, 30), 15000m);
            Assert.That(s.Withheld, Is.EqualTo(15000m));
            Assert.That(s.NotCovered, Is.EqualTo(25000m));
            Assert.That(_loans.Get(loan).Status, Is.EqualTo(LoanStatus.Cancelled));
            Assert.That(_loans.GetMonthlyDue(emp, Year, 7), Is.Empty, "a closed loan asks nothing of payroll any more");
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 6. month already issued

        [Test]
        public void MonthAlreadyIssued_KeptWithAReason_OrRedoneWithItsDeductionsGivenBackFirst()
        {
            long emp = AddEmployee("HADDAD", 39000m);
            long loan = Grant(emp, LoanType.Advance, 10000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);

            BatchPayrollPlan plan = _batch.Plan(_companyId, Year, 6);
            Assert.That(plan.AlreadyIssuedCount, Is.EqualTo(1));
            Assert.That(plan.Employees.Single().Reason, Does.Contain("déjà émis"));

            BatchPayrollResult kept = _batch.Run(_companyId, Year, 6);
            Assert.That(kept.Failed, Is.EqualTo(0));
            Assert.That(kept.Results.Single().Code, Is.EqualTo(BatchPayrollService.AlreadyIssuedCode));

            long before = SlipOf(emp, 6).Id;
            BatchPayrollResult redone = _batch.Run(_companyId, Year, 6, null, true);
            Assert.That(redone.Succeeded, Is.EqualTo(1), redone.Results.Single().Message);
            Assert.That(SlipOf(emp, 6).Id, Is.Not.EqualTo(before));
            Assert.That(_loans.GetSummary(loan).Repaid, Is.EqualTo(10000m), "taken once, not twice");
            Assert.That(_loans.GetMovements(loan).Count(m => m.Kind == LoanMovementKind.Reversed), Is.EqualTo(1));
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 7. atomic save

        private sealed class ExplodingRecorder : IPayrollLoanRecorder
        {
            public decimal RecordForPayslip(IUnitOfWork uow, long employeeId, int year, int month, long payslipId,
                decimal loanWithheld, decimal advanceWithheld, bool netCapped)
            {
                throw new InvalidOperationException("crash between the payslip and the loan record");
            }
        }

        [Test]
        public void CrashWhileRecordingTheLoan_NoPayslip_NoDeduction()
        {
            long emp = AddEmployee("BOUDIAF", 42000m);
            long loan = Grant(emp, LoanType.Loan, 30000m, 10000m, 6);
            _payroll.LoanRecorder = new ExplodingRecorder();

            BatchPayrollResult r = _batch.Run(_companyId, Year, 6);
            Assert.That(r.Succeeded, Is.EqualTo(0));
            Assert.That(r.Results.Single().Code, Is.EqualTo(OptiPaie.Core.Constants.PayrollErrorCodes.PersistFailed));
            Assert.That(SlipOf(emp, 6), Is.Null, "no payslip withholding money without its loan record");
            Assert.That(_loans.GetRepayments(loan), Is.Empty);
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(30000m));

            _payroll.LoanRecorder = _loans;
            Assert.That(_batch.Run(_companyId, Year, 6).Succeeded, Is.EqualTo(1), "the month runs normally once the fault is gone");
            Assert.That(_loans.GetSummary(loan).Repaid, Is.EqualTo(10000m));
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 1.49.0: the minimum kept

        [Test]
        public void MinimumKept_DefaultOneThird_PayslipPaysAThird_RestCarried_OnTheBankListEveryMonth()
        {
            _payroll.RecoveryFloor = _loans; // as the program wires it
            long emp = AddEmployee("TOUATI", 55000m);
            _employees.Get(emp);
            long loan = Grant(emp, LoanType.Advance, 60000m, 60000m, 6);

            BatchPayrollResult june = _batch.Run(_companyId, Year, 6);
            Assert.That(june.Succeeded, Is.EqualTo(1));
            Payslip p6 = SlipOf(emp, 6);
            decimal taken = Recovery(p6);
            decimal netBefore = p6.NetSalaire + taken;
            Assert.That(p6.NetSalaire, Is.EqualTo(Math.Round(netBefore / 3m, 2, MidpointRounding.AwayFromZero)),
                "the worker keeps exactly one third of his net");
            Assert.That(june.Results.Single().Message, Does.Contain("Minimum garanti"));
            Assert.That(p6.LoanLines.Single().Postponed, Is.EqualTo(60000m - taken), "the carry is printed");

            // He is on the TRANSFER list with his real net, every month.
            PaymentLists l6 = new MonthCloseService(_uow).BuildPaymentLists(_companyId, Year, 6);
            Assert.That(l6.Lists.Values.SelectMany(l => l.Rows).Single(r => r.EmployeeId == emp).Net, Is.EqualTo(p6.NetSalaire));
            _batch.Run(_companyId, Year, 7);
            Payslip p7 = SlipOf(emp, 7);
            Assert.That(p7.NetSalaire, Is.GreaterThanOrEqualTo(Math.Round((p7.NetSalaire + Recovery(p7)) / 3m, 2, MidpointRounding.AwayFromZero)));
            PaymentLists l7 = new MonthCloseService(_uow).BuildPaymentLists(_companyId, Year, 7);
            Assert.That(l7.Lists.Values.SelectMany(l => l.Rows).Single(r => r.EmployeeId == emp).Net, Is.EqualTo(p7.NetSalaire));
            AssertLedgerCloses();
        }

        [Test]
        public void MinimumKept_Setting_PercentAndDinarFloor_AndValidation()
        {
            Assert.That(_loans.GetRecoveryFloor(_companyId).IsDefault, Is.True);
            Assert.That(_loans.GetRecoveryFloor(_companyId).Percent, Is.EqualTo(RecoveryFloor.DefaultPercent));
            Assert.That(_loans.MinimumKept(_companyId, 44236.50m), Is.EqualTo(14745.50m), "an exact third");

            Assert.That(_loans.SaveRecoveryFloor(_companyId, 50m, 30000m).IsSuccess, Is.True);
            Assert.That(_loans.MinimumKept(_companyId, 40000m), Is.EqualTo(30000m), "the dinar floor wins when higher");
            Assert.That(_loans.MinimumKept(_companyId, 80000m), Is.EqualTo(40000m), "the percentage wins when higher");
            Assert.That(_loans.MinimumKept(_companyId, 20000m), Is.EqualTo(20000m), "never more than the net");
            Assert.That(_loans.SaveRecoveryFloor(_companyId, 100m, null).IsFailure, Is.True);
            Assert.That(_loans.SaveRecoveryFloor(_companyId, 10m, -1m).IsFailure, Is.True);
        }

        [Test]
        public void MinimumKept_ALoanThatFits_IsNotTouched()
        {
            _payroll.RecoveryFloor = _loans;
            long emp = AddEmployee("FERHAT", 47000m);
            Grant(emp, LoanType.Loan, 30000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);
            Assert.That(Recovery(SlipOf(emp, 6)), Is.EqualTo(10000m), "10 000 leaves far more than a third: withheld in full");
        }

        [Test]
        public void Plan_NamesWhoTheMinimumHolds_BeforeTheRun()
        {
            _payroll.RecoveryFloor = _loans;
            long emp = AddEmployee("TOUATI", 55000m);
            Grant(emp, LoanType.Advance, 60000m, 60000m, 6);
            BatchEmployeeCheck c = _batch.Plan(_companyId, Year, 6).Employees.Single();
            Assert.That(c.Capped, Is.True);
            Assert.That(c.ProjectedNet, Is.GreaterThan(0m));
            Assert.That(c.RecoveryDue - c.RecoveryWithheld, Is.GreaterThan(0m));
        }

        [Test]
        public void LoanLineOnAMonthRepaidInCash_IsRefused_NeverWithheldWithoutRecord()
        {
            // The single-employee screen used to keep the loan line of the month shown before when the
            // month changed (1.49.0 reloads it). Whatever the path, a payslip that withholds loan money no
            // loan is due to receive is refused, never saved.
            long emp = AddEmployee("AMRANI", 60000m);
            long loan = Grant(emp, LoanType.Loan, 120000m, 10000m, 6);
            Assert.That(_loans.AddManualRepayment(loan, Year, 6, 10000m).IsSuccess, Is.True);
            var request = _batch.BuildRequest(_companyId, emp, Year, 6);
            request.Elements.Add(new PayrollElementEntry
            {
                ElementId = 0, LineAmount = 10000m, IsManual = true, ManualLabel = LoanLines.LoanLabel, ManualType = ElementType.Deduction
            });
            OptiPaie.Core.Primitives.Result<long> r = _payroll.Generate(request);
            Assert.That(r.IsFailure, Is.True);
            Assert.That(r.ErrorCode, Is.EqualTo(OptiPaie.Core.Constants.PayrollErrorCodes.RecoveryUnmatched));
            Assert.That(SlipOf(emp, 6), Is.Null);
            Assert.That(_loans.GetSummary(loan).Repaid, Is.EqualTo(10000m), "only the cash repayment");
        }

        // ------------------------------------------------------------------ the ledger

        [Test]
        public void Ledger_EveryMovementRecorded_BalanceComputed()
        {
            long emp = AddEmployee("CHERIF", 43000m);
            long loan = Grant(emp, LoanType.Advance, 20000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);

            Loan l = _loans.Get(loan);
            l.Principal = 24000m;
            Assert.That(_loans.Save(l).IsSuccess, Is.True);
            Assert.That(_loans.SetStatus(loan, LoanStatus.Cancelled).IsSuccess, Is.True);

            var kinds = _loans.GetMovements(loan).Select(m => m.Kind).ToList();
            Assert.That(kinds, Is.EqualTo(new[] { LoanMovementKind.Granted, LoanMovementKind.Deducted, LoanMovementKind.Adjusted, LoanMovementKind.Cancelled }));
            LoanLedgerTotals t = LoanLedgerMath.Totals(_loans.GetMovements(loan));
            Assert.That(t.Granted, Is.EqualTo(24000m));
            Assert.That(t.DeductedOnPayslips, Is.EqualTo(10000m));
            Assert.That(t.WrittenOff, Is.EqualTo(14000m));
            Assert.That(t.Remaining, Is.EqualTo(0m));
            Assert.That(_loans.SetStatus(loan, LoanStatus.Active).IsFailure, Is.True, "a cancelled loan is final");
            AssertLedgerCloses();
        }

        [Test]
        public void Plan_ShowsEveryDeduction_AndTheProjectedNet_BeforeTheRun()
        {
            long emp = AddEmployee("TOUATI", 40000m);
            Grant(emp, LoanType.Advance, 60000m, 60000m, 6);
            long other = AddEmployee("FERHAT", 47000m);
            Grant(other, LoanType.Loan, 30000m, 10000m, 6);
            _batch.NetFloor = () => 20000m;

            BatchPayrollPlan plan = _batch.Plan(_companyId, Year, 6);
            BatchEmployeeCheck t = plan.Employees.Single(e => e.EmployeeId == emp);
            Assert.That(t.RecoveryDue, Is.EqualTo(60000m));
            Assert.That(t.Capped, Is.True);
            Assert.That(t.ProjectedNet, Is.EqualTo(0m));
            Assert.That(t.BelowFloor, Is.True);
            BatchEmployeeCheck f = plan.Employees.Single(e => e.EmployeeId == other);
            Assert.That(f.RecoveryDue, Is.EqualTo(10000m));
            Assert.That(f.Capped, Is.False);

            // What the plan announced is what the run does.
            _batch.Run(_companyId, Year, 6);
            Assert.That(SlipOf(other, 6).NetSalaire, Is.EqualTo(f.ProjectedNet));
            Assert.That(Recovery(SlipOf(emp, 6)), Is.EqualTo(t.RecoveryWithheld));
        }

        // ------------------------------------------------------------------ 1.50.0: postpone one instalment

        [Test]
        public void Postponed_Month_WithholdsNothing_IsCarriedToTheNextMonth_ShownEverywhere_NeverLost()
        {
            long emp = AddEmployee("HADDAD", 60000m);
            long loan = Grant(emp, LoanType.Loan, 30000m, 10000m, 6);

            Assert.That(_loans.SetDeferral(loan, Year, 6, true).IsSuccess, Is.True);
            LoanDue june = _loans.GetMonthlyDue(emp, Year, 6).Single();
            Assert.That(june.Deferred, Is.True);
            Assert.That(june.Due, Is.EqualTo(0m), "a postponed month asks nothing");
            Assert.That(june.WouldBeDue, Is.EqualTo(10000m));
            Assert.That(_loans.SetDeferral(loan, Year, 6, true).IsSuccess, Is.True, "asking twice changes nothing");

            _batch.Run(_companyId, Year, 6);
            Payslip p6 = SlipOf(emp, 6);
            Assert.That(Recovery(p6), Is.EqualTo(0m));
            PayslipLoanLine box = p6.LoanLines.Single();
            Assert.That(box.Deferred, Is.True);
            Assert.That(box.Withheld, Is.EqualTo(0m));
            Assert.That(box.Postponed, Is.EqualTo(10000m), "the payslip says what was postponed");
            Assert.That(box.BalanceAfter, Is.EqualTo(30000m));

            LoanSummary s = _loans.GetSummary(loan);
            Assert.That(s.Outstanding, Is.EqualTo(30000m), "nothing lost");
            Assert.That(s.IsLate, Is.False, "postponed on purpose is not late");
            Assert.That(s.Carry, Is.EqualTo(10000m));
            Assert.That(s.NextMonth, Is.EqualTo(7));

            var plan = _loans.GetSchedule(loan).ToList();
            Assert.That(plan.First().Deferred, Is.True);
            Assert.That(plan.First().Month, Is.EqualTo(6));
            Assert.That(plan.First().Postponed, Is.EqualTo(10000m));
            Assert.That(plan[1].Month, Is.EqualTo(7));
            Assert.That(plan[1].Amount, Is.EqualTo(20000m), "the postponed instalment is taken the next month");

            // July takes it with July's own instalment; August ends the loan.
            _batch.Run(_companyId, Year, 7);
            Assert.That(Recovery(SlipOf(emp, 7)), Is.EqualTo(20000m));
            _batch.Run(_companyId, Year, 8);
            Assert.That(Recovery(SlipOf(emp, 8)), Is.EqualTo(10000m));
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(0m));
            Assert.That(_loans.Get(loan).Status, Is.EqualTo(LoanStatus.Settled));
            AssertLedgerCloses();
        }

        [Test]
        public void Postponement_Undone_BeforeTheRun_TakesTheInstalment_AndAPaidMonthCannotBePostponed()
        {
            long emp = AddEmployee("TOUATI", 60000m);
            long loan = Grant(emp, LoanType.Advance, 10000m, 10000m, 6);

            Assert.That(_loans.SetDeferral(loan, Year, 6, true).IsSuccess, Is.True);
            Assert.That(_loans.SetDeferral(loan, Year, 6, false).IsSuccess, Is.True);
            Assert.That(_loans.GetMonthlyDue(emp, Year, 6).Single().Due, Is.EqualTo(10000m), "ticked again: taken this month");
            Assert.That(_loans.GetSummary(loan).Carry, Is.EqualTo(0m));

            _batch.Run(_companyId, Year, 6);
            Assert.That(Recovery(SlipOf(emp, 6)), Is.EqualTo(10000m));
            var late = _loans.SetDeferral(loan, Year, 6, true);
            Assert.That(late.IsFailure, Is.True, "a month already withheld cannot be postponed");
            AssertLedgerCloses();
        }

        [Test]
        public void MonthReport_ThreeFigures_AreTheTotalsOfTheTable_ToTheDinar()
        {
            long a = AddEmployee("AMRANI", 60000m);
            long b = AddEmployee("BENALI", 60000m);
            long c = AddEmployee("CHERIF", 60000m);
            Grant(a, LoanType.Loan, 30000m, 10000m, 6);
            long cash = Grant(b, LoanType.Advance, 8000m, 8000m, 7);
            Grant(c, LoanType.Advance, 5000m, 5000m, 6);

            _batch.Run(_companyId, Year, 6);
            Assert.That(_loans.AddManualRepayment(cash, Year, 7, 8000m).IsSuccess, Is.True);
            _batch.Run(_companyId, Year, 7);

            LoanMonthReport july = _loans.BuildMonthReport(_companyId, Year, 7);
            Assert.That(july.RepaidOnPayslips, Is.EqualTo(10000m), "AMRANI's July instalment");
            Assert.That(july.RepaidByHand, Is.EqualTo(8000m), "BENALI paid in cash");
            Assert.That(july.RepaidThisMonth, Is.EqualTo(18000m));
            Assert.That(july.RepaidThisMonth, Is.EqualTo(july.Rows.Sum(r => r.Repaid)));
            Assert.That(july.GrantedThisMonth, Is.EqualTo(july.Rows.Sum(r => r.Granted)));
            Assert.That(july.GrantedThisMonth, Is.EqualTo(8000m), "only BENALI's advance starts in July, whatever day it was typed");
            Assert.That(july.OwedToday, Is.EqualTo(july.Rows.Sum(r => r.Owed)));
            Assert.That(july.OwedToday, Is.EqualTo(10000m), "AMRANI owes the last instalment; the others are settled");
            Assert.That(july.OwedToday, Is.EqualTo(_loans.CheckCompany(_companyId).TotalRemaining), "the same balance as the ledger check");
            Assert.That(july.Rows.Single(r => r.EmployeeId == a).NextMonth, Is.EqualTo(8));
            // BENALI repaid in July: closed but listed. CHERIF finished in June and has nothing in July: not listed.
            Assert.That(july.Rows.Count(r => !r.IsOpen), Is.EqualTo(1));
            Assert.That(july.Rows.Any(r => r.EmployeeId == c), Is.False);

            LoanMonthReport june = _loans.BuildMonthReport(_companyId, Year, 6);
            Assert.That(june.GrantedThisMonth, Is.EqualTo(35000m), "AMRANI 30 000 + CHERIF 5 000: first deduction in June");
            Assert.That(june.RepaidOnPayslips, Is.EqualTo(15000m));
            Assert.That(june.RepaidThisMonth, Is.EqualTo(june.Rows.Sum(r => r.Repaid)));
            AssertLedgerCloses();
        }

        // ------------------------------------------------------------------ 1.51.0: the rollback guard

        [Test]
        public void OlderProgramUsedAfterTheUpgrade_LedgerRepaired_FromTheRows_NothingTakenTwice()
        {
            long a = AddEmployee("AMRANI", 60000m);
            long b = AddEmployee("SAADI", 60000m);
            long loanA = Grant(a, LoanType.Loan, 30000m, 10000m, 6);
            long loanB = Grant(b, LoanType.Loan, 40000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6); // June: this version, ledger in line

            // July with an OLDER program: it writes the repayment rows only (no ledger lines) -
            // AMRANI's July instalment on his payslip, SAADI repays July by hand, a new advance.
            using (var c = new OptiPaie.Data.Context.SqliteConnectionFactory(System.IO.Path.Combine(_directory, "test.db")).CreateOpenConnection())
            {
                Dapper.SqlMapper.Execute(c, "INSERT INTO LoanRepayments (LoanId, Year, Month, Amount, IsManual, CreatedAtUtc, IsDeleted) VALUES (@l, @y, 7, '10000', 0, '2026-07-31', 0)", new { l = loanA, y = Year });
                Dapper.SqlMapper.Execute(c, "INSERT INTO LoanRepayments (LoanId, Year, Month, Amount, IsManual, CreatedAtUtc, IsDeleted) VALUES (@l, @y, 7, '10000', 1, '2026-07-31', 0)", new { l = loanB, y = Year });
                Dapper.SqlMapper.Execute(c, "INSERT INTO Loans (EmployeeId, Type, Status, Principal, MonthlyInstallment, StartYear, StartMonth, Reason, CreatedAtUtc, IsDeleted, RowVersion) VALUES (@e, 2, 1, '5000', '5000', @y, 8, 'old', '2026-07-31', 0, 0)", new { e = a, y = Year });
            }

            Assert.That(_loans.GetSummary(loanA).Outstanding, Is.EqualTo(20000m), "before the repair the ledger ignores July: too high");
            LedgerRepairResult check = _loans.RepairLedger(false);
            Assert.That(check.Fixes, Is.EqualTo(3));

            // August: the month calculation repairs by itself before computing.
            var dueA = _loans.GetMonthlyDue(a, Year, 8);   // each employee is repaired when his month is computed
            _loans.GetMonthlyDue(b, Year, 8);
            Assert.That(_loans.GetSummary(loanA).Outstanding, Is.EqualTo(10000m), "the true balance: 30 000 - June - July");
            Assert.That(_loans.GetSummary(loanB).Outstanding, Is.EqualTo(20000m), "SAADI's July cash counted");
            Assert.That(dueA.Where(d => d.LoanId == loanA).Single().Due, Is.EqualTo(10000m), "one instalment, never July's again");
            Assert.That(_loans.RepairLedger(false).Fixes, Is.EqualTo(0), "repaired once, nothing left");

            _batch.Run(_companyId, Year, 8);
            Assert.That(Recovery(SlipOf(a, 8)), Is.EqualTo(15000m), "AMRANI: last loan instalment 10 000 + the old program's advance 5 000");
            Assert.That(_loans.GetSummary(loanA).Outstanding, Is.EqualTo(0m));
            Assert.That(_loans.GetSummary(loanB).Outstanding, Is.EqualTo(10000m));
            // (The July row was written here without a real payslip behind it, so only the balance rule
            // is checked - the payslip-lines comparison needs the old program's real payslip.)
            LoanLedgerCheck closing = _loans.CheckCompany(_companyId);
            Assert.That(closing.TotalGranted, Is.EqualTo(closing.TotalDeductedOnPayslips + closing.TotalRepaidByHand
                + closing.TotalTakenAtExit + closing.TotalWrittenOff + closing.TotalRemaining));
            Assert.That(_loans.RepairLedger(false).Fixes, Is.EqualTo(0));
        }

        [Test]
        public void OlderProgramCancelledAPayslipDeduction_LedgerGivesItBack()
        {
            long a = AddEmployee("HADDAD", 60000m);
            long loan = Grant(a, LoanType.Loan, 30000m, 10000m, 6);
            _batch.Run(_companyId, Year, 6);
            using (var c = new OptiPaie.Data.Context.SqliteConnectionFactory(System.IO.Path.Combine(_directory, "test.db")).CreateOpenConnection())
                Dapper.SqlMapper.Execute(c, "UPDATE LoanRepayments SET IsDeleted = 1 WHERE LoanId = @l", new { l = loan });

            Assert.That(_loans.EnsureLedgerInLine().Fixes, Is.EqualTo(1));
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(30000m));
            Assert.That(_loans.RepairLedger(false).Fixes, Is.EqualTo(0));
        }

        [Test]
        public void Postponed_Month_DeletingItsPayslip_KeepsThePostponement()
        {
            long emp = AddEmployee("GHERBI", 60000m);
            long loan = Grant(emp, LoanType.Loan, 20000m, 10000m, 6);
            _loans.SetDeferral(loan, Year, 6, true);
            _batch.Run(_companyId, Year, 6);

            Payslip p6 = SlipOf(emp, 6);
            Assert.That(_revision.Cancel(p6.Id, "test").IsSuccess, Is.True);
            Assert.That(_loans.GetMonthlyDue(emp, Year, 6).Single().Deferred, Is.True, "the employer's decision survives the payslip");

            _batch.Run(_companyId, Year, 6);
            Assert.That(Recovery(SlipOf(emp, 6)), Is.EqualTo(0m));
            Assert.That(_loans.GetSummary(loan).Outstanding, Is.EqualTo(20000m));
            AssertLedgerCloses();
        }
    }
}
