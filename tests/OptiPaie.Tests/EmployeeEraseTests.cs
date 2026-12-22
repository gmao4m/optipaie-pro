using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Dapper;
using NUnit.Framework;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Data.Repositories;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.Validation;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.67.0 « Supprimer définitivement »: an employee with a row in EVERY table that can hold something about him is
    /// erased; every table is then identical to what it was before he existed; the bin puts all of it back, identical too.
    /// </summary>
    [TestFixture]
    public sealed class EmployeeEraseTests
    {
        private string _dir;
        private SqliteConnectionFactory _factory;
        private IUnitOfWorkFactory _uow;
        private EmployeeService _employees;
        private ContractService _contracts;
        private LoanService _loans;
        private AttendanceService _attendance;
        private LeaveService _leave;
        private AssetService _assets;
        private BatchPayrollService _batch;
        private MonthCloseService _close;
        private PayPeriodService _periods;
        private long _company;
        private long _other, _asset, _candidate;

        private static readonly DateTime M = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).AddMonths(-2);

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-erase-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            _factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = _factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(_factory);

            IAccessContext all = AccessContext.Unrestricted;
            var audit = new AuditService(_uow, OptiPaie.Common.Logging.NullLogger.Instance) { ActorProvider = () => "nadia" };
            _employees = new EmployeeService(_uow, new EmployeeValidator(), all) { Audit = audit, ActorProvider = () => "nadia" };
            _contracts = new ContractService(_uow, all) { Audit = audit };
            _loans = new LoanService(_uow, all) { Audit = audit };
            _attendance = new AttendanceService(_uow, all);
            _leave = new LeaveService(_uow, all) { Audit = audit };
            _assets = new AssetService(_uow, all) { Audit = audit };
            _periods = new PayPeriodService(_uow, all);
            var config = new ConfigurationService(_uow);
            var payroll = new PayrollService(_uow, config, new PayrollCalculationEngine(), all) { LoanRecorder = _loans };
            var cal = new WorkCalendarService(_uow, new HolidayService(_uow, all), all);
            var archive = new ArchiveService(_uow);
            _batch = new BatchPayrollService(_employees, new PayrollElementService(_uow, new PayrollElementValidator(), all),
                _loans, _attendance, payroll, _contracts, archive, _ => true, all, cal) { PayWindowOf = _periods.GetWindow };
            var companies = new CompanyService(_uow, new CompanyValidator(), all);
            _close = new MonthCloseService(_uow, new CnasDeclarationService(companies, _employees, archive, config, all));

            _company = companies.Create(new Company { NameFr = "SARL Essai", Nif = "000000000000009" }).Value;
            _other = Hire("BENALI", "Karim", 60000m);
            _asset = _assets.Save(new Asset { CompanyId = _company, Name = "PC portable", Category = (AssetCategory)1 }).Value;
            using (var c = _factory.CreateOpenConnection())
            {
                c.Execute("INSERT INTO JobPostings (CompanyId, Title, OpenDate, CreatedAtUtc) VALUES (@c, 'Agent', '2026-01-01', '2026-01-01')", new { c = _company });
                c.Execute("INSERT INTO Candidates (PostingId, LastName, AppliedDate, CreatedAtUtc) VALUES (last_insert_rowid(), 'TESTEUR', '2026-01-01', '2026-01-01')");
                _candidate = c.ExecuteScalar<long>("SELECT MAX(Id) FROM Candidates");
                c.Execute("INSERT INTO TrainingSessions (CompanyId, Title, StartDate, CreatedAtUtc) VALUES (@c, 'Sécurité', '2026-01-01', '2026-01-01')", new { c = _company });
                c.Execute("INSERT INTO EvalPeriods (CompanyId, Name, StartDate, EndDate, CreatedAtUtc) VALUES (@c, '2026', '2026-01-01', '2026-12-31', '2026-01-01')", new { c = _company });
            }
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private long Hire(string last, string first, decimal salary)
        {
            long id = _employees.Create(new Employee
            {
                CompanyId = _company, LastNameFr = last, FirstNameFr = first, Poste = "Agent", Gender = Gender.Male,
                MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                HireDate = new DateTime(M.Year - 2, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            _contracts.Activate(_contracts.CreateDraftFromEmployee(id).Value);
            return id;
        }

        /// <summary>One row at least in every table the plan names.</summary>
        private long HireWithEverything(string last)
        {
            long id = Hire(last, "Essai", 45000m);
            _attendance.SetDayStatusBulk(new[]
            {
                new AttendanceDayStatus(id, M.AddDays(1), AttendanceStatus.Absent), new AttendanceDayStatus(id, M.AddDays(2), AttendanceStatus.Present)
            });
            Assert.That(_loans.Save(new Loan { EmployeeId = id, Type = LoanType.Advance, Principal = 6000m, MonthlyInstallment = 3000m, StartYear = M.Year, StartMonth = M.Month }).IsSuccess);
            Result<long> leave = _leave.Save(new LeaveRequest { EmployeeId = id, Type = LeaveType.Annual, StartDate = M.AddDays(8), EndDate = M.AddDays(12), Reason = "essai" });
            Assert.That(leave.IsSuccess, leave.Error);
            _leave.Approve(leave.Value, "ok");
            long asset = _assets.Save(new Asset { CompanyId = _company, Name = "Téléphone", Category = (AssetCategory)1 }).Value;
            using (var c = _factory.CreateOpenConnection())
                c.Execute("DELETE FROM Assets WHERE Id = @asset; DELETE FROM AuditLog WHERE EntityType = 'Asset' AND EntityId = @asset", new { asset });
            Assert.That(_assets.Assign(_asset, id, M, "neuf", null).IsSuccess);

            Result<long> slip = Pay(id, M);
            Assert.That(slip.IsSuccess, slip.Error);
            using (var c = _factory.CreateOpenConnection())
            {
                var p = new { e = id, c = _company, s = slip.Value, n = "7" + id };
                c.Execute("INSERT INTO ArchiveDocuments (PayslipId, LanguageCode, PdfContent, CreatedAtUtc) VALUES (@s, 'fr', X'25504446', '2026-01-01')", p);
                c.Execute("INSERT INTO BehaviorLogs (CompanyId, EmployeeId, IsPositive, Note, OccurredAt, CreatedAtUtc) VALUES (@c, @e, 1, 'l''essai', '2026-01-01', '2026-01-01')", p);
                c.Execute("INSERT INTO TrainingParticipants (SessionId, EmployeeId, CreatedAtUtc) SELECT MAX(Id), @e, '2026-01-01' FROM TrainingSessions", p);
                c.Execute("INSERT INTO Evaluations (PeriodId, EmployeeId, CreatedAtUtc) SELECT MAX(Id), @e, '2026-01-01' FROM EvalPeriods", p);
                c.Execute("INSERT INTO EvaluationScores (EvaluationId, CriterionName) SELECT MAX(Id), 'Qualité' FROM Evaluations", p);
                c.Execute("INSERT INTO TimeClockLinks (CompanyId, SourceKey, UserNumber, EmployeeId, CreatedAtUtc) VALUES (@c, 'SN1', @n, @e, '2026-01-01')", p);
                c.Execute("INSERT INTO TimeClockPunches (CompanyId, SourceKey, UserNumber, PunchTime, ImportedAtUtc) VALUES (@c, 'SN1', @n, '2026-01-02 08:00:00', '2026-01-03')", p);
                c.Execute("INSERT INTO TimeClockDays (EmployeeId, WorkDate, Fingerprint, WrittenAtUtc) VALUES (@e, '2026-01-02', 'x', '2026-01-03')", p);
                c.Execute("INSERT INTO LeaveOpeningBalances (EmployeeId, AsOfDate, Days, CreatedAtUtc) VALUES (@e, '2026-01-01', 5, '2026-01-01')", p);
                c.Execute("INSERT INTO EmployeeContractKinds (EmployeeId, FromDate, WithoutContract, CreatedAtUtc) VALUES (@e, '2020-01-01', 0, '2026-01-01')", p);
                c.Execute("INSERT INTO WorkCertificates (EmployeeId, Type, IssueDate, CreatedAtUtc) VALUES (@e, 1, '2026-01-01', '2026-01-01')", p);
                c.Execute("INSERT INTO EmployeeElements (EmployeeId, ElementId, Amount, CreatedAtUtc) SELECT @e, MIN(Id), 100, '2026-01-01' FROM PayrollElements", p);
                c.Execute("UPDATE Candidates SET HiredEmployeeId = @e WHERE Id = @k", new { e = id, k = _candidate });
            }
            return id;
        }

        private Result<long> Pay(long id, DateTime month)
        {
            BatchPayrollResult r = _batch.Run(_company, month.Year, month.Month);
            BatchEmployeeResult mine = r.Results.Single(x => x.EmployeeId == id);
            return mine.PayslipId > 0 ? Result.Ok(mine.PayslipId) : Result.Fail<long>(mine.Message);
        }

        /// <summary>Every row of every table as text (not the bin, not SQLite's own counters).</summary>
        private Dictionary<string, List<string>> Snapshot()
        {
            var all = new Dictionary<string, List<string>>();
            using (var c = _factory.CreateOpenConnection())
                foreach (string t in c.Query<string>("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' AND name <> 'EmployeeBin' ORDER BY 1").ToList())
                {
                    List<string> cols = c.Query<string>("SELECT name FROM pragma_table_info(@t)", new { t }).ToList();
                    all[t] = c.Query<string>("SELECT " + string.Join("||'|'||", cols.Select(x => "quote(" + x + ")")) + " FROM " + t + " ORDER BY " + (DemoDataServiceTests.NoRowid(c, t) ? "1" : "rowid")).ToList(); // 0056: SyncSeen is WITHOUT ROWID
                }
            return all;
        }

        private static void AssertSame(Dictionary<string, List<string>> now, Dictionary<string, List<string>> then, string what, params string[] except)
        {
            foreach (string t in then.Keys)
            {
                Assert.That(now[t].Count, Is.EqualTo(then[t].Count), what + ": rows of " + t);
                if (!except.Contains(t)) Assert.That(now[t], Is.EqualTo(then[t]), what + ": content of " + t);
            }
        }

        private static string Show(string title, Dictionary<string, List<string>> a, Dictionary<string, List<string>> b, Dictionary<string, List<string>> c) =>
            title + Environment.NewLine + string.Join(Environment.NewLine, a.Keys.Select(t =>
                t.PadRight(24) + a[t].Count.ToString().PadLeft(6) + b[t].Count.ToString().PadLeft(6) + c[t].Count.ToString().PadLeft(6)));

        [Test]
        public void ADelete_ReturnsEveryTable_ToWhatItWasBeforeHeExisted_AndTheBinPutsAllOfItBack()
        {
            Dictionary<string, List<string>> before = Snapshot();
            long id = HireWithEverything("TESTEUR");
            // The month run also paid BENALI: that payslip is his own, so « before » is taken again without it.
            using (var c = _factory.CreateOpenConnection())
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Payslips WHERE EmployeeId = @o", new { o = _other }), Is.EqualTo(1));

            IReadOnlyList<TableRows> counted;
            using (var c = _factory.CreateOpenConnection()) counted = EmployeeEraser.Count(c, null, id);
            Assert.That(counted.Where(r => r.Rows == 0 && r.Table != "PayrollRuns").Select(r => r.Table), Is.Empty, "the test fills every table of the plan");

            Dictionary<string, List<string>> existed = Snapshot();
            Result deleted = _employees.Delete(id);
            Assert.That(deleted.IsSuccess, deleted.Error);
            Dictionary<string, List<string>> after = Snapshot();
            TestContext.WriteLine(Show("table                    avant  avec  après (avec le bulletin de BENALI)", before, existed, after));

            Assert.That(_employees.Get(id), Is.Null);
            foreach (string t in before.Keys)
            {
                // BENALI's own payslip and its month are the only things the run added besides him.
                string[] his = { "Payslips", "PayrollRuns", "PayrollDetails", "PayslipLeaveDays" };
                if (his.Contains(t)) continue;
                Assert.That(after[t].Count, Is.EqualTo(before[t].Count), "rows of " + t);
            }
            using (var c = _factory.CreateOpenConnection())
            {
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM Payslips WHERE EmployeeId <> @o", new { o = _other }), Is.EqualTo(0));
                Assert.That(c.ExecuteScalar<long>("SELECT COUNT(*) FROM PayrollDetails WHERE PayslipId NOT IN (SELECT Id FROM Payslips)"), Is.EqualTo(0));
                Assert.That(c.ExecuteScalar<string>("SELECT HiredEmployeeId FROM Candidates WHERE Id = @k", new { k = _candidate }), Is.Null);
                Assert.That(c.ExecuteScalar<long>("SELECT Status FROM Assets WHERE Id = @a", new { a = _asset }), Is.EqualTo(1), "the computer is available again");
                Assert.That(c.Query("PRAGMA foreign_key_check").Count(), Is.EqualTo(0));
                foreach (KeyValuePair<string, List<string>> t in after) Assert.That(t.Value.Any(x => x.Contains("TESTEUR Essai")), Is.False, "his name is still in " + t.Key);
            }

            EmployeeBinEntry line = _employees.GetBin(_company).Single();
            Assert.That(line.Name, Is.EqualTo("TESTEUR Essai"));
            Assert.That(line.DeletedBy, Is.EqualTo("nadia"));
            Result restored = _employees.RestoreFromBin(line.Id);
            Assert.That(restored.IsSuccess, restored.Error);
            Dictionary<string, List<string>> back = Snapshot();
            // One journal line more: « rétabli depuis la corbeille ».
            Assert.That(back["AuditLog"].Count, Is.EqualTo(existed["AuditLog"].Count + 1));
            back.Remove("AuditLog"); existed.Remove("AuditLog");
            foreach (string t in existed.Keys) Assert.That(back[t].OrderBy(x => x), Is.EqualTo(existed[t].OrderBy(x => x)), "restored content of " + t);
            Assert.That(_employees.GetBin(_company), Is.Empty);
        }

        [Test]
        public void OnlyHim_TheMonthItselfDisappears_AndTheThreeCountsMatchExactly()
        {
            _employees.Delete(_other);
            using (var c = _factory.CreateOpenConnection()) c.Execute("DELETE FROM EmployeeBin");
            Dictionary<string, List<string>> before = Snapshot();
            long id = HireWithEverything("TESTEUR");
            Dictionary<string, List<string>> with = Snapshot();
            Assert.That(_employees.Delete(id).IsSuccess);
            Dictionary<string, List<string>> after = Snapshot();
            TestContext.WriteLine(Show("table                    avant  avec  après", before, with, after));
            AssertSame(after, before, "after the delete", "Assets"); // the computer: « available » again, with its own « changed on » date

            // His month is gone; he comes back with it.
            Assert.That(_close.GetClosedMonths(_company), Is.Empty);
            Assert.That(_employees.RestoreFromBin(_employees.GetBin(_company).Single().Id).IsSuccess);
            Assert.That(_close.GetClosedMonths(_company).Single(), Is.EqualTo((M.Year, M.Month)));
        }

        [Test]
        public void TheClosedMonth_IsRecomputedWithoutHim_AndTheMoneyStillCloses()
        {
            PayrollJournal alone;
            long id = HireWithEverything("TESTEUR");
            PayrollJournal with = _close.BuildJournal(_company, M.Year, M.Month);
            Assert.That(with.Rows.Count, Is.EqualTo(2));
            EmployeeOwned owned = _employees.GetOwned(id);
            Assert.That(owned.PaidMonths, Is.EqualTo(new[] { M }), "the sentence names the month whose totals change");
            Assert.That(owned.Payslips, Is.EqualTo(1));
            Assert.That(owned.Contracts, Is.EqualTo(1));
            Assert.That(owned.Loans, Is.EqualTo(1));

            _employees.Delete(id);
            alone = _close.BuildJournal(_company, M.Year, M.Month);
            Assert.That(alone.Rows.Count, Is.EqualTo(1), "not a zero in his place: no line at all");
            Assert.That(alone.Problems, Is.Empty);
            Assert.That(alone.Rows.Any(r => r.Name.Contains("TESTEUR")), Is.False);
            Assert.That(alone.Totals.Net, Is.EqualTo(alone.Rows.Sum(r => r.Net)));
            Assert.That(alone.Totals.Net, Is.LessThan(with.Totals.Net));
            Assert.That(_loans.GetByCompany(_company), Is.Empty);
        }

        [Test]
        public void Five_GoInOneAction_AndAFailureKeepsThemAll()
        {
            long[] ids = Enumerable.Range(1, 5).Select(i => Hire("FAUX" + i, "Test", 40000m)).ToArray();
            using (var c = _factory.CreateOpenConnection())
                c.Execute("CREATE TRIGGER stop_it BEFORE DELETE ON Employees WHEN OLD.Id = " + ids[4] + " BEGIN SELECT RAISE(ABORT, 'x'); END;");
            Assert.That(() => _employees.Delete(ids), Throws.Exception);
            Assert.That(_employees.GetByCompany(_company).Count, Is.EqualTo(6), "all or none");
            using (var c = _factory.CreateOpenConnection()) c.Execute("DROP TRIGGER stop_it");

            Assert.That(_employees.Delete(ids).IsSuccess);
            Assert.That(_employees.GetByCompany(_company).Single().Id, Is.EqualTo(_other));
            Assert.That(_employees.GetBin(_company).Count, Is.EqualTo(5));
        }

        [Test]
        public void TheBin_KeepsThirtyDays()
        {
            long id = Hire("VIEUX", "Test", 40000m);
            _employees.Delete(id);
            using (var c = _factory.CreateOpenConnection())
                c.Execute("UPDATE EmployeeBin SET DeletedAtUtc = @d", new { d = DateTime.UtcNow.AddDays(-29).ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) });
            Assert.That(_employees.GetBin(_company).Count, Is.EqualTo(1));
            using (var c = _factory.CreateOpenConnection())
                c.Execute("UPDATE EmployeeBin SET DeletedAtUtc = @d", new { d = DateTime.UtcNow.AddDays(-31).ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) });
            Assert.That(_employees.GetBin(_company), Is.Empty);
        }

        [Test]
        public void AMonthPaidAgainMeanwhile_TakesHimBackIntoIt()
        {
            long id = Hire("RETOUR", "Test", 40000m);
            Assert.That(Pay(id, M).IsSuccess);
            _employees.Delete(id);
            _employees.Delete(_other); // the month is empty now: gone
            long third = Hire("TROISIEME", "Test", 50000m);
            Assert.That(Pay(third, M).IsSuccess); // the same month, another number
            EmployeeBinEntry line = _employees.GetBin(_company).Single(b => b.EmployeeId == id);
            Result r = _employees.RestoreFromBin(line.Id);
            Assert.That(r.IsSuccess, r.Error);
            Assert.That(_close.BuildJournal(_company, M.Year, M.Month).Rows.Count, Is.EqualTo(2));
        }

        [Test]
        public void ARestore_ThatWouldPayDaysTwice_IsRefusedInWords()
        {
            long id = Hire("PERIODE", "Test", 40000m);
            using (var c = _factory.CreateOpenConnection()) c.Execute("DELETE FROM EmployeeBin");
            _employees.Delete(_other);
            Assert.That(Pay(id, M).IsSuccess);
            _employees.Delete(id); // no payslip is left: the company may choose its period from the start
            Result set = _periods.Save(_company, new PayPeriodChoice { StartDay = 15, FromYear = 2000, FromMonth = 1 });
            Assert.That(set.IsSuccess, set.Error);
            Result r = _employees.RestoreFromBin(_employees.GetBin(_company).Single(b => b.EmployeeId == id).Id);
            Assert.That(r.IsFailure);
            Assert.That(r.ErrorCode, Is.EqualTo("EmployeeBin_PeriodChanged"));
            Assert.That(_employees.GetBin(_company).Count, Is.EqualTo(2), "still in the bin");
        }

        /// <summary>A table added one day must join the plan: this test says which one was forgotten.</summary>
        [Test]
        public void EveryTableThatPointsAtAnEmployee_OrAtWhatHeOwns_IsInThePlan()
        {
            var planned = new HashSet<string>(EmployeeEraser.Plan.Select(p => p.Key)) { "EmployeeBin" };
            string[] links = { "EmployeeId", "PayslipId", "LoanId", "EvaluationId", "HiredEmployeeId" };
            var missing = new List<string>();
            using (var c = _factory.CreateOpenConnection())
                foreach (string t in c.Query<string>("SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'").ToList())
                    if (t != "Candidates" && !planned.Contains(t) && c.Query<string>("SELECT name FROM pragma_table_info(@t)", new { t }).Any(links.Contains)) missing.Add(t);
            Assert.That(missing, Is.Empty);
        }
    }
}
