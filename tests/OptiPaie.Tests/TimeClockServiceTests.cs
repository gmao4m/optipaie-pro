using System;
using System.Globalization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.PayrollEngine;
using OptiPaie.Services;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.57.0 Parts 4, 8, 9, 10 — the whole import on a TEMPORARY database (never the live data folder),
    /// against the protocol simulator: 30 employees, a full month (November 2026), late arrivals, a missing
    /// punch, double punches, a night shift, an absence, a rest day worked, a leave with punches, a human-typed
    /// day, a closed month, a cleared log, a second program holding the device, two doors.
    /// PROVEN AGAINST A SIMULATOR (the device side), on the REAL database code (the OptiPaie side).
    /// </summary>
    [TestFixture]
    public class TimeClockServiceTests
    {
        internal static readonly DateTime MonthStart = new DateTime(2026, 11, 1); // a Sunday, 1 Nov = holiday
        internal static readonly DateTime MonthEnd = new DateTime(2026, 11, 30);

        private string _dir;
        private IUnitOfWorkFactory _uow;
        private TimeClockService _svc;
        private AttendanceService _attendance;
        private FakeMonthClose _close;
        private long _company;
        private readonly List<long> _emp = new List<long>();

        internal sealed class FakeMonthClose : IMonthCloseService
        {
            public List<(int Year, int Month)> Closed { get; } = new List<(int, int)>();
            public IReadOnlyList<(int Year, int Month)> GetClosedMonths(long companyId) => Closed;
            public IReadOnlyList<(long EmployeeId, string Name, DateTime ExitDate)> GetLeaversWithoutPaper(long companyId, DateTime from, DateTime to) => new List<(long, string, DateTime)>();
            public PayrollJournal BuildJournal(long companyId, int year, int? month) => throw new NotSupportedException();
            public TaxTotals BuildTaxTotals(long companyId, int year, int? month) => throw new NotSupportedException();
            public PaymentLists BuildPaymentLists(long companyId, int year, int month) => throw new NotSupportedException();
            public void ExportJournalXlsx(PayrollJournal journal, string path, bool arabic) => throw new NotSupportedException();
            public void ExportTaxXlsx(TaxTotals totals, string path, bool arabic) => throw new NotSupportedException();
            public void ExportPaymentsXlsx(PaymentLists lists, PaymentChannel channel, string path, bool arabic) => throw new NotSupportedException();
            public void ExportPaymentsCsv(PaymentLists lists, PaymentChannel channel, string path) => throw new NotSupportedException();
        }

        /// <summary>The 30 Latin-named employees of the matching roster (no homonym, no Arabic-only, no leaver).</summary>
        internal static List<NameMatcher.Person> Thirty() =>
            NameMatchingTests.Roster().Where(p => p.LastFr != null && p.Active && p.Id != 8).Take(30).ToList();

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-timeclock-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            _attendance = new AttendanceService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _close = new FakeMonthClose();
            _svc = new TimeClockService(_uow, _close, _attendance, OptiPaie.Core.Security.AccessContext.Unrestricted)
            {
                Today = () => new DateTime(2026, 12, 2),
                SearchOnlyKnown = true
            };
            _emp.Clear();
            using (IUnitOfWork uow = _uow.Create())
            {
                uow.BeginTransaction();
                _company = uow.Companies.Insert(new Company { NameFr = "SARL Pointeuse", Nif = "000000000000000" });
                foreach (NameMatcher.Person p in Thirty())
                    _emp.Add(uow.Employees.Insert(new Employee
                    {
                        CompanyId = _company, LastNameFr = p.LastFr, FirstNameFr = p.FirstFr, LastNameAr = p.LastAr, FirstNameAr = p.FirstAr,
                        Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                        HireDate = new DateTime(2020, 1, 1), BaseSalary = 45000m, IsActive = true
                    }));
                uow.Holidays.Insert(new Holiday { CompanyId = null, HolidayDate = MonthStart, NameAr = "عيد الثورة" });
                uow.Commit();
            }
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private static bool Working(DateTime d) => d.DayOfWeek != DayOfWeek.Friday && d.DayOfWeek != DayOfWeek.Saturday && d != MonthStart;

        /// <summary>
        /// The month on the device. k = index in <see cref="Thirty"/>:
        /// 1 late twice · 2 one missing punch · 3 double punches · 4 night shift · 5 absent once · 6 works a Friday · 7 punches during a leave.
        /// </summary>
        internal static ZkSimulator Month(int maxSessions = 1, DateTime? clearedBefore = null)
        {
            var sim = new ZkSimulator { MaxSessions = maxSessions };
            List<NameMatcher.Person> people = Thirty();
            for (int k = 0; k < people.Count; k++)
                sim.AddUser((200 + k).ToString(), (people[k].LastFr + " " + people[k].FirstFr).ToUpperInvariant());
            for (DateTime d = MonthStart; d <= MonthEnd; d = d.AddDays(1))
            {
                for (int k = 0; k < people.Count; k++)
                {
                    string n = (200 + k).ToString();
                    if (k == 6 && d == new DateTime(2026, 11, 6)) { sim.AddPunch(n, d.AddHours(9)); sim.AddPunch(n, d.AddHours(13)); continue; }
                    if (!Working(d)) continue;
                    if (k == 5 && d.Day == 5) continue;
                    if (k == 4)
                    {
                        sim.AddPunch(n, d.AddHours(21).AddMinutes(55));
                        sim.AddPunch(n, d.AddDays(1).AddHours(6).AddMinutes(3));
                        continue;
                    }
                    DateTime arrive = d.AddHours(7).AddMinutes(52 + k % 7);
                    if (k == 1 && (d.Day == 2 || d.Day == 3)) arrive = d.AddHours(8).AddMinutes(30);
                    sim.AddPunch(n, arrive);
                    if (k == 3) sim.AddPunch(n, arrive.AddSeconds(25));
                    if (k == 2 && d.Day == 4) continue;
                    sim.AddPunch(n, d.AddHours(17).AddMinutes(1 + k % 5));
                }
            }
            if (clearedBefore.HasValue) sim.Punches.RemoveAll(p => p.Time < clearedBefore.Value);
            return sim;
        }

        private ClockDevice Link(ZkSimulator sim)
        {
            ClockInfo info = _svc.Probe("127.0.0.1", sim.Port, 0);
            Assert.That(info.Reach, Is.EqualTo(ClockReach.Ok));
            long id = _svc.LinkDevice(_company, info, 0, "Entrée").Value;
            return _svc.GetDevices(_company).Single(d => d.Id == id);
        }

        private void NightShiftFor(long employeeId)
        {
            WeekSetup s = _svc.GetSetup(_company, MonthStart);
            var mine = new EmployeePlan { EmployeeId = employeeId, Days = Enumerable.Range(0, 7).Select(i => (DayPlan)null).ToList() };
            for (int i = 0; i < 5; i++) mine.Days[i] = new DayPlan { Kind = DayKind.Full, Start = "22:00", End = "06:00", BreakMinutes = 0 };
            s.Employees.Add(mine);
            Assert.That(_svc.SaveSetup(_company, s).IsSuccess, Is.True);
        }

        private AttendanceRecord Day(int k, int day)
        {
            using (IUnitOfWork uow = _uow.Create()) return uow.Attendance.GetByEmployeeAndDate(_emp[k], new DateTime(2026, 11, day));
        }

        private int AttendanceCount()
        {
            using (IUnitOfWork uow = _uow.Create()) return uow.Attendance.GetByCompanyRange(_company, MonthStart, MonthEnd).Count(r => !r.IsDeleted);
        }

        // ------------------------------------------------------------------ the full month

        [Test]
        public void AFullMonth_IsImported_IntoTheSameAttendanceRecords_AndASecondImportChangesNothing()
        {
            using (ZkSimulator sim = Month())
            {
                ClockDevice dev = Link(sim);
                NightShiftFor(_emp[4]);
                // An approved leave (written by the leave module) on the 9th-10th, with punches on the 9th.
                using (IUnitOfWork uow = _uow.Create())
                    foreach (int day in new[] { 9, 10 })
                        uow.Attendance.Upsert(new AttendanceRecord { EmployeeId = _emp[7], WorkDate = new DateTime(2026, 11, day), Status = AttendanceStatus.Leave, Notes = "[Congé] Annuel" });

                ClockReading r = _svc.ReadDevice(dev);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(sim.ActiveSessions, Is.EqualTo(0));

                MatchReport m = _svc.Match(_company, new[] { r });
                Assert.That(m.Automatic.Count(), Is.EqualTo(30), "every device name is exactly an employee's name: "
                    + string.Join(" ; ", m.Rows.Where(x => !x.Verdict.IsAutomatic).Select(x => x.Verdict.User.Name + "=" + x.Verdict.Level + "/" + x.Verdict.Reason)));
                Assert.That(m.EmployeesWithoutDeviceUser, Is.Empty);

                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.Employees, Is.EqualTo(30));
                Assert.That(p.Conflicts, Is.EqualTo(0));
                Assert.That(p.Days.Single(d => d.EmployeeId == _emp[2] && d.Date.Day == 4).Action, Is.EqualTo(DayPlanAction.ToSettle));
                Assert.That(p.Days.Single(d => d.EmployeeId == _emp[7] && d.Date.Day == 9).Action, Is.EqualTo(DayPlanAction.Protected));
                Assert.That(AttendanceCount(), Is.EqualTo(2), "nothing saved before the user confirms (the two leave days only)");

                ImportOutcome o = _svc.Commit(p, new[] { r }).Value;
                Assert.That(o.DaysWritten, Is.EqualTo(p.ToWrite));
                Assert.That(o.PunchesRecorded, Is.EqualTo(sim.Punches.Count), "every punch kept in our own record (double punches too: each exact second)");
                Assert.That(o.LinksSaved, Is.EqualTo(30));

                // What the days say.
                Assert.That(Day(0, 2).Status, Is.EqualTo(AttendanceStatus.Present));
                Assert.That(Day(0, 2).CheckIn, Is.EqualTo("07:52"));
                Assert.That(Day(1, 2).Status, Is.EqualTo(AttendanceStatus.Late));
                // 1.71.0 — past the tolerance, lateness counts from the start time (one rule for the device and the hand). Was: Is.EqualTo(20).
                Assert.That(Day(1, 2).LateMinutes, Is.EqualTo(30));
                Assert.That(Day(2, 4), Is.Null, "a missing punch invents nothing (left as it is until settled)");
                Assert.That(Day(3, 2).Status, Is.EqualTo(AttendanceStatus.Present), "double punches are one event");
                Assert.That(Day(4, 2).CheckIn, Is.EqualTo("21:55"));
                Assert.That(Day(4, 2).CheckOut, Is.EqualTo("06:03"), "the night shift belongs to the day it started");
                Assert.That(Day(4, 2).WorkedHours, Is.EqualTo(8.13m));
                Assert.That(Day(5, 5).Status, Is.EqualTo(AttendanceStatus.Absent));
                Assert.That(Day(6, 6).Status, Is.EqualTo(AttendanceStatus.RestWorked));
                Assert.That(Day(6, 6).WorkedHours, Is.EqualTo(4m));
                Assert.That(Day(7, 9).Status, Is.EqualTo(AttendanceStatus.Leave), "the approved leave is not contradicted");
                Assert.That(Day(0, 1), Is.Null, "the public holiday without punch is left alone");

                // Importing again changes nothing.
                ClockReading again = _svc.ReadDevice(dev);
                ClockImportPreview p2 = _svc.Preview(_company, new[] { again }, MonthStart, MonthEnd);
                Assert.That(p2.ToWrite, Is.EqualTo(0));
                Assert.That(p2.NewPunches, Is.EqualTo(0));
                ImportOutcome o2 = _svc.Commit(p2, new[] { again }).Value;
                Assert.That(o2.DaysWritten, Is.EqualTo(0));
                Assert.That(o2.PunchesRecorded, Is.EqualTo(0));

                // Law 1: the device was only read.
                Assert.That(sim.Refused, Is.Empty);
                Assert.That(sim.Punches.Count, Is.GreaterThan(1000), "the device log is never cleared");

                // The month reaches payroll through the existing mechanism only.
                AttendanceSummary absent = _attendance.GetMonthlySummary(_emp[5], 2026, 11);
                Assert.That(absent.AbsentDays, Is.EqualTo(1m));
                Assert.That(_attendance.GetMonthlySummary(_emp[0], 2026, 11).AbsentDays, Is.EqualTo(0m));
                PaidHours rest = _attendance.GetPaidHours(_emp[6], 2026, 11, new HashSet<DateTime> { MonthStart });
                Assert.That(rest, Is.Not.Null);
            }
        }

        [Test]
        public void AMissingPunch_IsSettledInOneClick_WithTheUsersChoice()
        {
            using (ZkSimulator sim = Month())
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, new DateTime(2026, 11, 4), new DateTime(2026, 11, 4));
                PreviewDay d = p.Days.Single(x => x.EmployeeId == _emp[2]);
                d.Settle = SettleChoice.TypedTime;
                d.TypedTime = "17:00";
                Assert.That(_svc.Commit(p, new[] { r }).IsSuccess, Is.True);
                AttendanceRecord rec = Day(2, 4);
                Assert.That(rec.Status, Is.EqualTo(AttendanceStatus.Present));
                Assert.That(rec.CheckOut, Is.EqualTo("17:00"));
                Assert.That(rec.Notes, Does.Contain("17:00"), "the typed time is visible: nothing silently invented");
            }
        }

        // ------------------------------------------------------------------ the human-typed day

        [Test]
        public void AHumanTypedDay_IsNeverOverwritten_BothAreShown_AndTheUserChoosesPerDay()
        {
            using (ZkSimulator sim = Month())
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                // The manager typed: employee 0 absent on the 3rd, employee 9 on mission the 10th... and present 09:00-15:00 on the 11th.
                Assert.That(_attendance.Save(new AttendanceRecord { EmployeeId = _emp[0], WorkDate = new DateTime(2026, 11, 3), Status = AttendanceStatus.Absent }).IsSuccess, Is.True);
                Assert.That(_attendance.Save(new AttendanceRecord { EmployeeId = _emp[9], WorkDate = new DateTime(2026, 11, 11), Status = AttendanceStatus.Present, CheckIn = "09:00", CheckOut = "15:00" }).IsSuccess, Is.True);
                string before3 = Snapshot(_emp[0], 3), before11 = Snapshot(_emp[9], 11);

                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                PreviewDay c3 = p.Days.Single(d => d.EmployeeId == _emp[0] && d.Date.Day == 3);
                PreviewDay c11 = p.Days.Single(d => d.EmployeeId == _emp[9] && d.Date.Day == 11);
                Assert.That(c3.Action, Is.EqualTo(DayPlanAction.Conflict));
                Assert.That(c3.Existing.Status, Is.EqualTo(AttendanceStatus.Absent));
                Assert.That(c3.Device.Status, Is.EqualTo(AttendanceStatus.Present), "side by side: the person's day and the device's day");
                Assert.That(c3.UseDevice, Is.False, "the person's day is kept by default");
                Assert.That(c11.Action, Is.EqualTo(DayPlanAction.Conflict));

                c11.UseDevice = true; // the user picks the device for the 11th only
                _svc.Commit(p, new[] { r });
                Assert.That(Snapshot(_emp[0], 3), Is.EqualTo(before3), "never overwritten without the user's choice");
                Assert.That(Snapshot(_emp[9], 11), Is.Not.EqualTo(before11));
                Assert.That(Day(9, 11).CheckIn, Is.Not.EqualTo("09:00"));

                // Next import: the person's day is still a conflict (asked again), never silently replaced.
                ClockImportPreview p2 = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p2.Days.Single(d => d.EmployeeId == _emp[0] && d.Date.Day == 3).Action, Is.EqualTo(DayPlanAction.Conflict));
                Assert.That(p2.Days.Single(d => d.EmployeeId == _emp[9] && d.Date.Day == 11).Action, Is.EqualTo(DayPlanAction.Nothing));
            }
        }

        [Test]
        public void ADayChangedByAPersonAfterThePreview_IsKept()
        {
            using (ZkSimulator sim = Month())
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                _attendance.Save(new AttendanceRecord { EmployeeId = _emp[0], WorkDate = new DateTime(2026, 11, 2), Status = AttendanceStatus.Absent });
                ImportOutcome o = _svc.Commit(p, new[] { r }).Value;
                Assert.That(o.SkippedChangedMeanwhile, Is.EqualTo(1));
                Assert.That(Day(0, 2).Status, Is.EqualTo(AttendanceStatus.Absent));
            }
        }

        private string Snapshot(long emp, int day)
        {
            using (IUnitOfWork uow = _uow.Create())
            {
                AttendanceRecord a = uow.Attendance.GetByEmployeeAndDate(emp, new DateTime(2026, 11, day));
                return a == null ? "none" : a.Status + "|" + a.CheckIn + "|" + a.CheckOut + "|" + a.WorkedHours + "|" + a.Notes;
            }
        }

        // ------------------------------------------------------------------ closed month, cleared log, busy, two doors, dry run

        [Test]
        public void AClosedMonth_IsNeverChanged_AndTheWeekAppliesFromTheNextOpenMonth()
        {
            _close.Closed.Add((2026, 11));
            using (ZkSimulator sim = Month())
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.ToWrite, Is.EqualTo(0));
                Assert.That(p.ClosedDays, Is.GreaterThan(500));
                Assert.That(p.Messages.Any(x => x.Contains("clôturé")), Is.True);
                Assert.That(_svc.Commit(p, new[] { r }).Value.DaysWritten, Is.EqualTo(0));
                Assert.That(AttendanceCount(), Is.EqualTo(0));

                WeekSetup s = _svc.GetSetup(_company, MonthStart);
                s.Days[0].Start = "07:00";
                Assert.That(_svc.SaveSetup(_company, s).Value, Is.EqualTo(new DateTime(2026, 12, 1)));
                Assert.That(_svc.GetSetup(_company, new DateTime(2026, 11, 15)).Days[0].Start, Is.EqualTo("08:00"), "November keeps its week");
                Assert.That(_svc.GetSetup(_company, new DateTime(2026, 12, 6)).Days[0].Start, Is.EqualTo("07:00"));
            }
        }

        [Test]
        public void AClearedLog_ReadsFromThatDayOnward_AndInventsNoAbsenceBefore()
        {
            using (ZkSimulator sim = Month(clearedBefore: new DateTime(2026, 11, 16)))
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.Messages.Any(x => x.Contains("16/11/2026") && x.Contains("à partir de cette date")), Is.True);
                Assert.That(p.Days.Where(d => d.Date.Day < 16).All(d => d.Action == DayPlanAction.Nothing), Is.True, "no absence invented before the log starts");
                Assert.That(p.Days.Any(d => d.Date.Day >= 16 && d.Action == DayPlanAction.New), Is.True);
            }
        }

        [Test]
        public void OurOwnRecord_KeepsTheMonth_AfterSomeoneClearsTheDevice()
        {
            using (ZkSimulator sim = Month())
            {
                ClockDevice dev = Link(sim);
                ClockReading r = _svc.ReadDevice(dev);
                _svc.Commit(_svc.Preview(_company, new[] { r }, MonthStart, MonthEnd), new[] { r });
                int written = AttendanceCount();

                sim.Punches.RemoveAll(x => x.Time < new DateTime(2026, 11, 20)); // the other program cleared its log
                ClockReading after = _svc.ReadDevice(dev);
                ClockImportPreview p = _svc.Preview(_company, new[] { after }, MonthStart, MonthEnd);
                Assert.That(p.ToWrite, Is.EqualTo(0), "our record still holds the first days: nothing becomes absent");
                Assert.That(AttendanceCount(), Is.EqualTo(written));
            }
        }

        [Test]
        public void ALogEmptiedBetweenTwoOfOurReadings_InventsNoAbsenceForTheLostDays()
        {
            // Audit 2026-12-09: we read up to the 10th; the other program then downloads and CLEARS the device, so the
            // device now starts on the 16th. The 11th-13th were working days nobody can speak for: before the fix every
            // employee was written « Absent » for them (and lost the days on the payslip).
            using (ZkSimulator sim = Month())
            {
                var full = sim.Punches.ToList();
                sim.Punches.RemoveAll(x => x.Time >= new DateTime(2026, 11, 11));
                ClockDevice dev = Link(sim);
                ClockReading first = _svc.ReadDevice(dev);
                _svc.Commit(_svc.Preview(_company, new[] { first }, MonthStart, new DateTime(2026, 11, 10)), new[] { first });

                sim.Punches.Clear();
                sim.Punches.AddRange(full.Where(x => x.Time >= new DateTime(2026, 11, 16)));   // emptied, then new punches
                ClockReading after = _svc.ReadDevice(dev);
                ClockImportPreview p = _svc.Preview(_company, new[] { after }, new DateTime(2026, 11, 11), MonthEnd);

                Assert.That(p.Days.Where(d => d.Date.Day >= 11 && d.Date.Day <= 15).All(d => d.Action == DayPlanAction.Nothing), Is.True,
                    "the emptied days are not decided: no absence invented");
                Assert.That(p.Messages.Any(m => m.Contains("vidée") && m.Contains("11/11/2026") && m.Contains("15/11/2026")), Is.True, "the user is told which days are lost");
                Assert.That(p.Days.Any(d => d.Date.Day == 17 && d.Action == DayPlanAction.New && d.Result.Finding == DayFinding.Absent), Is.False);
                Assert.That(p.Days.Any(d => d.Date.Day >= 16 && d.Action == DayPlanAction.New), Is.True, "the days the device holds are still imported");
                // a real absence on a day the device holds is still found (k = 5 is absent on the 5th only, so check a held day stays exact)
                Assert.That(p.Days.Where(d => d.Date.Day >= 16 && d.Result.Finding == DayFinding.Absent).Count(), Is.EqualTo(0));
            }
        }

        [Test]
        public void ADeviceHeldByAnotherProgram_GivesOneCalmSentence_AndChangesNothing()
        {
            using (ZkSimulator sim = Month(maxSessions: 1))
            {
                ClockDevice dev = Link(sim);
                using (var other = new ZkSimulator.OtherProgram(sim.Port))
                {
                    var before = other.ReadNow();
                    ClockReading r = _svc.ReadDevice(dev);
                    Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Busy));
                    Assert.That(r.Problem, Does.Contain("USB"));
                    ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                    Assert.That(p.ToWrite, Is.EqualTo(0));
                    Assert.That(other.StillConnected, Is.True);
                    Assert.That(other.ReadNow(), Is.EqualTo(before), "the other program keeps its line and all its data");
                }
            }
        }

        [Test]
        public void TwoDoors_MergeIntoOneDay()
        {
            using (var a = new ZkSimulator { Serial = "DOORA00001" })
            using (var b = new ZkSimulator { Serial = "DOORB00002" })
            {
                a.AddUser("507", "BENALI MOHAMED");
                b.AddUser("531", "BENALI MOHAMED");
                a.AddPunch("507", new DateTime(2026, 11, 2, 7, 58, 0));     // in by the front door
                b.AddPunch("531", new DateTime(2026, 11, 2, 17, 4, 0));   // out by the warehouse
                ClockReading ra = _svc.ReadDevice(Link(a)), rb = _svc.ReadDevice(Link(b));
                ClockImportPreview p = _svc.Preview(_company, new[] { ra, rb }, new DateTime(2026, 11, 2), new DateTime(2026, 11, 2));
                PreviewDay d = p.Days.Single(x => x.EmployeeId == _emp[0]);
                Assert.That(d.Device.CheckIn, Is.EqualTo("07:58"));
                Assert.That(d.Device.CheckOut, Is.EqualTo("17:04"));
            }
        }

        [Test]
        public void TheDryRunOfOneDay_ShowsNames_AndSavesNothing()
        {
            using (ZkSimulator sim = Month())
            {
                ClockReading r = _svc.ReadDevice(Link(sim));
                Assert.That(_svc.HasImportedBefore(_company), Is.False);
                ClockImportPreview day = _svc.Preview(_company, new[] { r }, new DateTime(2026, 11, 2), new DateTime(2026, 11, 2));
                Assert.That(day.Days.Count, Is.EqualTo(30));
                Assert.That(day.Days.All(d => !string.IsNullOrWhiteSpace(d.EmployeeName)), Is.True);
                Assert.That(AttendanceCount(), Is.EqualTo(0));
                using (IUnitOfWork uow = _uow.Create())
                {
                    Assert.That(uow.TimeClock.CountPunches(_company), Is.EqualTo(0), "not even our own record before the confirmation");
                    Assert.That(uow.TimeClock.GetLinks(_company), Is.Empty);
                }
                Assert.That(_svc.HasImportedBefore(_company), Is.False);
            }
        }

        [Test]
        public void AnUnmatchedDeviceUser_SendsNothingAnywhere_UntilLinked_ThenFollowsForEver()
        {
            using (var sim = new ZkSimulator())
            {
                sim.AddUser("900", "BELGACEM DJAMEL"); // a spelling variant: proposed, not automatic
                sim.AddPunch("900", new DateTime(2026, 11, 2, 8, 0, 0));
                sim.AddPunch("900", new DateTime(2026, 11, 2, 17, 0, 0));
                ClockReading r = _svc.ReadDevice(Link(sim));
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, new DateTime(2026, 11, 2), new DateTime(2026, 11, 2));
                Assert.That(p.ToWrite, Is.EqualTo(0));
                Assert.That(p.UnmatchedUsers, Is.EqualTo(1));

                MatchRow row = _svc.Match(_company, new[] { r }).Proposed.Single();
                long belkacem = _emp[Thirty().FindIndex(x => x.LastFr == "BELKACEM")];
                Assert.That(row.Verdict.EmployeeId, Is.EqualTo(belkacem));
                Assert.That(_svc.Confirm(_company, r.SourceKey, row.Verdict.User, belkacem).IsSuccess, Is.True);

                ClockImportPreview p2 = _svc.Preview(_company, new[] { r }, new DateTime(2026, 11, 2), new DateTime(2026, 11, 2));
                Assert.That(p2.ToWrite, Is.EqualTo(1));
                Assert.That(_svc.Match(_company, new[] { r }).Rows.Single().Verdict.Reason, Is.EqualTo(MatchReason.AlreadyLinked));

                // Ignore for ever, then undo.
                Assert.That(_svc.Ignore(_company, r.SourceKey, row.Verdict.User).IsSuccess, Is.True);
                Assert.That(_svc.Match(_company, new[] { r }).Ignored.Count(), Is.EqualTo(1));
                Assert.That(_svc.Forget(_company, r.SourceKey, "900").IsSuccess, Is.True);
                Assert.That(_svc.Match(_company, new[] { r }).Ignored, Is.Empty);
            }
        }

        [Test]
        public void TheSameNumberWithANewName_IsAskedAgain()
        {
            using (var sim = new ZkSimulator())
            {
                sim.AddUser("900", "BENALI MOHAMED");
                ClockDevice dev = Link(sim);
                ClockReading r = _svc.ReadDevice(dev);
                _svc.Confirm(_company, r.SourceKey, r.Users[0], _emp[0]);
                sim.Users[0].Name = "TALEB YASMINE"; // the number was given to someone else on the device
                MatchRow row = _svc.Match(_company, new[] { _svc.ReadDevice(dev) }).Rows.Single();
                Assert.That(row.Verdict.IsAutomatic, Is.False);
                Assert.That(row.Verdict.Reason, Is.EqualTo(MatchReason.NameChangedOnDevice));
            }
        }

        [Test]
        public void NotHim_IsRememberedForEver_AndTheUserChoosesInstead()
        {
            using (var sim = new ZkSimulator())
            {
                sim.AddUser("900", "BENALI MOHAMED");
                sim.AddPunch("900", new DateTime(2026, 11, 2, 8, 0, 0));
                sim.AddPunch("900", new DateTime(2026, 11, 2, 16, 0, 0));
                ClockDevice dev = Link(sim);
                ClockReading r = _svc.ReadDevice(dev);
                MatchRow auto = _svc.Match(_company, new[] { r }).Rows.Single();
                Assert.That(auto.Verdict.IsAutomatic && auto.Verdict.EmployeeId == _emp[0], Is.True, "an exact name links by itself");

                Assert.That(_svc.Reject(_company, r.SourceKey, r.Users[0], _emp[0]).IsSuccess, Is.True);
                MatchRow after = _svc.Match(_company, new[] { _svc.ReadDevice(dev) }).Rows.Single();
                Assert.That(after.Verdict.IsAutomatic, Is.False);
                Assert.That(after.Verdict.Reason, Is.EqualTo(MatchReason.RejectedByUser));
                Assert.That(after.Verdict.Candidates.Any(c => c.EmployeeId == _emp[0]), Is.False, "the refused employee is not proposed again");
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.Days.Any(d => d.EmployeeId == _emp[0] && d.Action != DayPlanAction.Nothing), Is.False, "nothing goes to the refused employee");

                // The user then chooses someone: that choice holds.
                Assert.That(_svc.Confirm(_company, r.SourceKey, r.Users[0], _emp[1]).IsSuccess, Is.True);
                MatchRow chosen = _svc.Match(_company, new[] { r }).Rows.Single();
                Assert.That(chosen.Verdict.EmployeeId, Is.EqualTo(_emp[1]));
                Assert.That(chosen.Verdict.IsAutomatic, Is.True);
            }
        }

        [Test]
        public void ACustomerWhoNeverUsesTheFeature_HasEmptyTables_AndNoImportFlag()
        {
            using (IUnitOfWork uow = _uow.Create())
            {
                Assert.That(uow.TimeClock.GetDevices(_company), Is.Empty);
                Assert.That(uow.TimeClock.GetLinks(_company), Is.Empty);
                Assert.That(uow.TimeClock.CountPunches(_company), Is.EqualTo(0));
            }
            Assert.That(_svc.HasImportedBefore(_company), Is.False);
            Assert.That(AttendanceCount(), Is.EqualTo(0));
        }

        [Test]
        public void AFile_FromTheSameDevice_IsTheSameDoor_AndDoesNotDoubleCount()
        {
            using (ZkSimulator sim = Month())
            {
                ClockDevice dev = Link(sim);
                ClockReading r = _svc.ReadDevice(dev);
                _svc.Commit(_svc.Preview(_company, new[] { r }, MonthStart, MonthEnd), new[] { r });

                // The same punches exported to a USB stick (attlog named by the serial).
                string path = Path.Combine(_dir, sim.Serial + "_attlog.dat");
                File.WriteAllLines(path, sim.Punches.Select(x => x.Number + "\t" + x.Time.ToString("yyyy-MM-dd HH:mm:ss") + "\t1\t0\t1\t0"));
                ClockFiles.Result f = _svc.ReadFile(_company, path);
                Assert.That(f.Reading.SourceKey, Is.EqualTo(dev.SourceKey));
                ClockImportPreview p = _svc.Preview(_company, new[] { f.Reading }, MonthStart, MonthEnd);
                Assert.That(p.NewPunches, Is.EqualTo(0));
                Assert.That(p.ToWrite, Is.EqualTo(0));
            }
        }
            // ------------------------------------------------------------------ 1.70.0 — the one big button

        private int StoredPunches()
        {
            using (IUnitOfWork uow = _uow.Create()) return uow.TimeClock.CountPunches(_company);
        }

        [Test]
        public void A170_PunchesAreKeptAtRead_UnknownNumbersAreCountedNotDropped_AndThreePullsChangeNothing()
        {
            using (ZkSimulator sim = Month())
            {
                // Two numbers nobody in the company has: their punches must be kept and counted, never dropped.
                sim.AddUser("901", "OUVRIER INCONNU");
                sim.AddUser("902", "");
                for (int day = 2; day <= 6; day++)
                {
                    sim.AddPunch("901", new DateTime(2026, 11, day, 8, 0, 0));
                    sim.AddPunch("901", new DateTime(2026, 11, day, 16, 0, 0));
                }
                sim.AddPunch("902", new DateTime(2026, 11, 9, 8, 5, 0));
                ClockDevice dev = Link(sim);

                ClockReading r = _svc.ReadDevice(dev);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(StoredPunches(), Is.Zero, "reading alone stores nothing (as before)");

                // The big button keeps every punch at once, untouched.
                Assert.That(_svc.KeepPunches(_company, r), Is.EqualTo(sim.Punches.Count));
                Assert.That(StoredPunches(), Is.EqualTo(sim.Punches.Count));

                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.UnknownPunches, Is.EqualTo(11), "10 punches of n° 901 and 1 of n° 902, counted, not dropped");
                Assert.That(p.UnknownNumbers, Is.EqualTo(2));
                Assert.That(p.PeriodPunches, Is.EqualTo(sim.Punches.Count - 11 - sim.Punches.Count(x => x.Time >= MonthEnd.AddDays(1))));
                Assert.That(p.PeriodEmployees, Is.EqualTo(30));

                int days = _svc.Commit(p, new[] { r }).Value.DaysWritten;
                int count = AttendanceCount();
                Assert.That(days, Is.GreaterThan(500));

                // Pull twice more: nothing new is kept, nothing new is written.
                for (int i = 0; i < 2; i++)
                {
                    ClockReading again = _svc.ReadDevice(dev);
                    Assert.That(_svc.KeepPunches(_company, again), Is.Zero, "the same punch is never kept twice");
                    ClockImportPreview q = _svc.Preview(_company, new[] { again }, MonthStart, MonthEnd);
                    Assert.That(q.ToWrite, Is.Zero, "a second and third pull has nothing to add");
                    Assert.That(_svc.Commit(q, new[] { again }).Value.DaysWritten, Is.Zero);
                }
                Assert.That(StoredPunches(), Is.EqualTo(sim.Punches.Count));
                Assert.That(AttendanceCount(), Is.EqualTo(count));

                // The unknown number is tied once to an employee: his punches now count, and it is remembered.
                ClockUser who = r.Users.Single(u => u.Number == "901");
                Assert.That(_svc.Confirm(_company, r.SourceKey, who, _emp[29]).IsSuccess, Is.True);
                ClockImportPreview after = _svc.Preview(_company, new[] { _svc.ReadDevice(dev) }, MonthStart, MonthEnd);
                Assert.That(after.UnknownPunches, Is.EqualTo(1), "only n° 902 still waits");
                Assert.That(after.UnknownNumbers, Is.EqualTo(1));
            }
        }

        [Test]
        public void A170_WhyNothingArrived_ANumberTiedToNobodyGivesNoDay_TheKeptPunchesStillWaitForIt()
        {
            // The device's names are not the employees' names (a real K40 holds short names such as « LI »):
            // before 1.70.0 the read worked and then nothing appeared anywhere.
            using (ZkSimulator sim = new ZkSimulator())
            {
                sim.AddUser("1", "LI");
                sim.AddUser("2", "AM");
                for (int day = 2; day <= 5; day++)
                    foreach (string n in new[] { "1", "2" })
                    {
                        sim.AddPunch(n, new DateTime(2026, 11, day, 7, 55, 0));
                        sim.AddPunch(n, new DateTime(2026, 11, day, 17, 2, 0));
                    }
                ClockDevice dev = Link(sim);
                ClockReading r = _svc.ReadDevice(dev);
                Assert.That(r.Users.Count, Is.EqualTo(2));
                Assert.That(r.Punches.Count, Is.EqualTo(16));
                _svc.KeepPunches(_company, r);

                ClockImportPreview p = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(p.ToWrite, Is.Zero, "the root cause: punches of a number tied to nobody make no day");
                Assert.That(p.UnknownPunches, Is.EqualTo(16), "…but they are now counted and shown, with one choice per number");

                Assert.That(_svc.Confirm(_company, r.SourceKey, r.Users.Single(u => u.Number == "1"), _emp[0]).IsSuccess, Is.True);
                Assert.That(_svc.Confirm(_company, r.SourceKey, r.Users.Single(u => u.Number == "2"), _emp[1]).IsSuccess, Is.True);
                ClockImportPreview q = _svc.Preview(_company, new[] { r }, MonthStart, MonthEnd);
                Assert.That(q.UnknownPunches, Is.Zero);
                Assert.That(q.PeriodEmployees, Is.EqualTo(2));
                Assert.That(q.Days.Count(d => d.Result != null && d.Result.PunchCount == 2), Is.EqualTo(8), "4 days each, entry and exit");
                Assert.That(_svc.Commit(q, new[] { r }).Value.DaysWritten, Is.GreaterThanOrEqualTo(8));
                Assert.That(Day(0, 2).CheckIn, Is.EqualTo("07:55"));
                Assert.That(Day(0, 2).CheckOut, Is.EqualTo("17:02"));
            }
        }
    
        // ------------------------------------------------------------------ 1.70.0 — urgent brief of 2026-12-30: she must see everything

        /// <summary>
        /// Her reality, all at once: a device on the wall since August holding tens of thousands of punches, its people
        /// known only by short names that match nobody, and its clock 3 days ahead.
        /// </summary>
        [Test]
        public void A170_HerDevice_EverythingIsShown_UnknownNumbersAreRows_WrongClockNeverEmpties_ThreePullsKeepOnce_DiagnosticHasNoName()
        {
            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = "A8N5201660229", PunchCapacity = 80000, ClockOffset = TimeSpan.FromDays(3) })
            {
                string[] shortNames = { "LI", "LA", "BE", "AM", "DJ", "KA", "SA", "NO", "RI", "YA", "MO", "HA", "ZE", "TO", "CH", "" };
                for (int u = 0; u < shortNames.Length; u++) sim.AddUser((11 + u).ToString(CultureInfo.InvariantCulture), shortNames[u]);
                // 03/08/2026 → 29/12/2026, six days a week, 16 people, about 10 punches a day each (lunch, prayers, doors).
                for (DateTime d = new DateTime(2026, 8, 3); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
                {
                    if (d.DayOfWeek == DayOfWeek.Friday) continue;
                    for (int u = 0; u < shortNames.Length; u++)
                        for (int k = 0; k < 10; k++)
                            sim.AddPunch((11 + u).ToString(CultureInfo.InvariantCulture), d.AddHours(7).AddMinutes(u + k * 61));
                }
                int held = sim.Punches.Count;
                Assert.That(held, Is.GreaterThan(20000), "tens of thousands of punches");
                ClockDevice dev = Link(sim);

                var sw = System.Diagnostics.Stopwatch.StartNew();
                ClockReading r = _svc.ReadDevice(dev);
                long readMs = sw.ElapsedMilliseconds;
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Punches.Count, Is.EqualTo(held), "every punch read");
                Assert.That(r.Info.ClockOffsetMinutes, Is.InRange(3 * 1440 - 2, 3 * 1440 + 2), "the clock is 3 days ahead");
                Assert.That(_svc.KeepPunches(_company, r), Is.EqualTo(held));

                // The default is EVERYTHING the device holds, not the current month.
                sw.Restart();
                ClockHistory h = _svc.History(_company, new[] { r }, null, null);
                long historyMs = sw.ElapsedMilliseconds;
                Assert.That(h.HeldPunches, Is.EqualTo(held));
                Assert.That(h.PeriodPunches, Is.EqualTo(held), "the table covers all of it");
                Assert.That(h.Oldest, Is.EqualTo(new DateTime(2026, 8, 3, 7, 0, 0)));
                Assert.That(h.From, Is.EqualTo(new DateTime(2026, 8, 3)));
                Assert.That(h.To, Is.EqualTo(new DateTime(2026, 12, 29)));
                // Short names match nobody: every punch is still a row, marked, counted — none dropped.
                Assert.That(h.UnknownPunches, Is.EqualTo(held));
                Assert.That(h.UnknownNumbers, Is.EqualTo(16));
                Assert.That(h.Rows.Sum(x => x.Count), Is.EqualTo(held), "no punch is missing from the table");
                Assert.That(h.Rows.All(x => !x.Known), Is.True);

                // A period that holds nothing: the history still knows how much the device holds and from when to when.
                ClockHistory empty = _svc.History(_company, new[] { r }, new DateTime(2026, 1, 1), new DateTime(2026, 1, 31));
                Assert.That(empty.PeriodPunches, Is.Zero);
                Assert.That(empty.Rows, Is.Empty);
                Assert.That(empty.HeldPunches, Is.EqualTo(held), "what the empty sentence says");
                Assert.That(empty.Newest, Is.Not.Null);

                // One number tied by hand: its punches become an employee's rows, with « already in attendance » or not.
                Assert.That(_svc.Confirm(_company, r.SourceKey, r.Users.Single(x => x.Number == "11"), _emp[0]).IsSuccess, Is.True);
                ClockHistory tied = _svc.History(_company, new[] { r }, null, null);
                Assert.That(tied.MatchedNumbers, Is.EqualTo(1));
                Assert.That(tied.UnknownNumbers, Is.EqualTo(15));
                Assert.That(tied.MatchedPunches + tied.UnknownPunches, Is.EqualTo(held));
                Assert.That(tied.Days, Is.GreaterThan(100));
                Assert.That(tied.DaysInAttendance, Is.Zero, "nothing was put in the attendance yet: history is not new work");

                // The clock: one correction moves the times shown by 3 days; the punches kept are untouched.
                Assert.That(_svc.SetClockShift(_company, r.SourceKey, -r.Info.ClockOffsetMinutes.Value).IsSuccess, Is.True);
                ClockHistory shifted = _svc.History(_company, new[] { r }, null, null);
                Assert.That(shifted.Oldest.Value, Is.EqualTo(h.Oldest.Value.AddMinutes(-r.Info.ClockOffsetMinutes.Value)));
                Assert.That(shifted.HeldPunches, Is.EqualTo(held));
                Assert.That(StoredPunches(), Is.EqualTo(held), "the correction never rewrites a punch");
                ClockImportPreview pv = _svc.Preview(_company, new[] { r }, new DateTime(2026, 11, 1), new DateTime(2026, 11, 30));
                Assert.That(pv.Days.Where(x => x.EmployeeId == _emp[0] && x.Result != null && x.Result.PunchCount > 0).Min(x => x.Date),
                            Is.EqualTo(new DateTime(2026, 11, 1)), "the import uses the corrected days too");

                // Three pulls: each punch kept once.
                for (int i = 0; i < 2; i++) Assert.That(_svc.KeepPunches(_company, _svc.ReadDevice(dev)), Is.Zero);
                Assert.That(StoredPunches(), Is.EqualTo(held), "after three pulls");

                // The diagnostic: counts and device numbers, never a name or an identity number.
                string diag = _svc.Diagnostic(_company, new[] { r }, pv, "Pointeuse injoignable — test", null, "1.70.0-test");
                TestContext.WriteLine(diag);
                StringAssert.Contains("A8N5201660229", diag);
                StringAssert.Contains(held.ToString(CultureInfo.InvariantCulture), diag);
                StringAssert.Contains("Écart d'horloge", diag);
                StringAssert.Contains("Pointeuse injoignable", diag);
                using (IUnitOfWork uow = _uow.Create())
                    foreach (Employee e in uow.Employees.GetByCompany(_company, true))
                        foreach (string n in new[] { e.LastNameFr, e.FirstNameFr, e.LastNameAr, e.FirstNameAr, e.Nss, e.NationalId }.Where(x => !string.IsNullOrWhiteSpace(x) && x.Length >= 3))
                            Assert.That(diag, Does.Not.Contain(n), "no employee name or identity number");
                foreach (string n in shortNames.Where(x => x.Length > 0))
                    Assert.That(System.Text.RegularExpressions.Regex.IsMatch(diag, "\\b" + n + "\\b"), Is.False, "no device name either: " + n);
                TestContext.WriteLine("read " + held + " punches in " + readMs + " ms; history of all of them in " + historyMs + " ms; rows " + h.Rows.Count);
            }
        }
}
}
