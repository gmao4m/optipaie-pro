using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.71.0 — the pointage rebuild, proven on a TEMPORARY database (never the live folder):
    /// P3 a day changed by hand is never overwritten by a re-import (and goes back to the device's value in one click);
    /// P4 the automatic sync keeps only new punches, three syncs change nothing, it writes nothing unless asked;
    /// P6 one device at the entrance: zero day flagged for a missing exit; P7 lateness 07:29 / 08:14 / 08:40;
    /// P8 the old punches stay stored and out of the figures.
    /// </summary>
    [TestFixture]
    public class TimeClock171Tests
    {
        private const string Door = "A8N5201660229";
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private AttendanceService _attendance;
        private TimeClockService _svc;
        private long _company;
        private readonly List<long> _emp = new List<long>();
        private static readonly string[][] People = { new[] { "BENALI", "KARIM" }, new[] { "HAMIDI", "SAMIRA" }, new[] { "MEZIANE", "NABIL" } };

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-171-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            _attendance = new AttendanceService(_uow, OptiPaie.Core.Security.AccessContext.Unrestricted);
            _svc = new TimeClockService(_uow, new TimeClockServiceTests.FakeMonthClose(), _attendance, OptiPaie.Core.Security.AccessContext.Unrestricted)
            {
                Today = () => new DateTime(2026, 12, 30), SearchOnlyKnown = true,
                ReportStore = new DeviceReportStore(Path.Combine(_dir, "reports"))
            };
            _emp.Clear();
            using (IUnitOfWork uow = _uow.Create())
            {
                uow.BeginTransaction();
                _company = uow.Companies.Insert(new Company { NameFr = "SARL Atlas", Nif = "000000000000171" });
                foreach (string[] p in People)
                    _emp.Add(uow.Employees.Insert(new Employee
                    {
                        CompanyId = _company, LastNameFr = p[0], FirstNameFr = p[1], Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 45000m, IsActive = true
                    }));
                uow.Commit();
            }
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        private static bool Working(DateTime d) => d.DayOfWeek != DayOfWeek.Friday && d.DayOfWeek != DayOfWeek.Saturday;

        /// <summary>December 2026 as an entry-only K40 holds it: one punch a working day, at 07:50 + k minutes.</summary>
        private ClockReading December(Func<int, DateTime, TimeSpan?> arrival = null, int punchesPerDay = 1)
        {
            var r = new ClockReading { SourceKey = Door, Info = { Reach = ClockReach.Ok, Model = "K40/ID", SerialNumber = Door } };
            for (int k = 0; k < People.Length; k++) r.Users.Add(new ClockUser { Number = (11 + k).ToString(CultureInfo.InvariantCulture), Name = People[k][0] + " " + People[k][1] });
            for (DateTime d = new DateTime(2026, 12, 1); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
            {
                if (!Working(d)) continue;
                for (int k = 0; k < People.Length; k++)
                {
                    TimeSpan? t = arrival != null ? arrival(k, d) : new TimeSpan(7, 50 + k, 0);
                    if (!t.HasValue) continue;
                    r.Punches.Add(new ClockPunch { UserNumber = (11 + k).ToString(CultureInfo.InvariantCulture), Time = d + t.Value });
                    if (punchesPerDay > 1) r.Punches.Add(new ClockPunch { UserNumber = (11 + k).ToString(CultureInfo.InvariantCulture), Time = d + new TimeSpan(16, 30 + k, 0) });
                }
            }
            return r;
        }

        private void Link(ClockReading r)
        {
            for (int k = 0; k < People.Length; k++) Assert.That(_svc.Confirm(_company, Door, r.Users[k], _emp[k]).IsSuccess);
        }

        private void Device(DateTime linkedOn)
        {
            using (IUnitOfWork uow = _uow.Create())
                uow.TimeClock.SaveDevice(new ClockDevice { CompanyId = _company, Name = "K40/ID", Model = "K40/ID", SerialNumber = Door, SourceKey = Door, Address = "192.168.100.100", Port = 4370, CreatedAtUtc = linkedOn });
            // 1.73.0: the repository stamps the link date with the real clock; the tests mean « linked on linkedOn »
            // (P8 began failing on 1 January 2027 when « now » moved a year past the test's December 2026).
            using (var c = new SqliteConnectionFactory(Path.Combine(_dir, "test.db")).CreateOpenConnection())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "UPDATE TimeClockDevices SET CreatedAtUtc = @d WHERE SourceKey = @k;";
                cmd.Parameters.AddWithValue("@d", linkedOn.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
                cmd.Parameters.AddWithValue("@k", Door);
                cmd.ExecuteNonQuery();
            }
        }

        private int Import(ClockReading r, DateTime from, DateTime to)
        {
            ClockImportPreview p = _svc.Preview(_company, new[] { r }, from, to);
            Result<ImportOutcome> o = _svc.Commit(p, new[] { r });
            Assert.That(o.IsSuccess, o.Error);
            return o.Value.DaysWritten;
        }

        private AttendanceRecord Day(int k, DateTime d)
        {
            using (IUnitOfWork uow = _uow.Create())
                return uow.Attendance.GetByEmployeesAndDateRange(new List<long> { _emp[k] }, d, d).FirstOrDefault(x => !x.IsDeleted);
        }

        [Test]
        public void P7_Lateness_PastTheTolerance_CountsFromTheStart()
        {
            var rules = new PunchRules { LateToleranceMinutes = 15 };
            DateTime eight = new DateTime(2026, 12, 6, 8, 0, 0);
            Assert.That(PunchDays.LateMinutes(new DateTime(2026, 12, 6, 7, 29, 0), eight, rules), Is.EqualTo(0), "07:29 is on time");
            Assert.That(PunchDays.LateMinutes(new DateTime(2026, 12, 6, 8, 14, 0), eight, rules), Is.EqualTo(0), "08:14 is within the tolerance");
            Assert.That(PunchDays.LateMinutes(new DateTime(2026, 12, 6, 8, 15, 0), eight, rules), Is.EqualTo(0), "08:15 is exactly the tolerance: on time");
            Assert.That(PunchDays.LateMinutes(new DateTime(2026, 12, 6, 8, 40, 0), eight, rules), Is.EqualTo(40), "08:40 is « En retard, 40 min » (1.70.0 said 25)");

            // Through the real import, on an entry-only device, start 08:00 and tolerance 15 saved in « Réglages du pointage ».
            Device(new DateTime(2026, 12, 1));
            Assert.That(_svc.SaveStart(_company, "08:00", 15, null).IsSuccess);
            ClockReading r = December((k, d) => k == 0 ? new TimeSpan(7, 29, 0) : k == 1 ? new TimeSpan(8, 40, 0) : new TimeSpan(8, 14, 0));
            Link(r);
            Import(r, new DateTime(2026, 12, 6), new DateTime(2026, 12, 6));
            AttendanceRecord a = Day(0, new DateTime(2026, 12, 6)), b = Day(1, new DateTime(2026, 12, 6)), c = Day(2, new DateTime(2026, 12, 6));
            TestContext.WriteLine("07:29 → " + a.Status + " " + a.LateMinutes + " | 08:40 → " + b.Status + " " + b.LateMinutes + " | 08:14 → " + c.Status + " " + c.LateMinutes);
            Assert.That(a.Status, Is.EqualTo(AttendanceStatus.Present)); Assert.That(a.LateMinutes, Is.EqualTo(0));
            Assert.That(b.Status, Is.EqualTo(AttendanceStatus.Late)); Assert.That(b.LateMinutes, Is.EqualTo(40));
            Assert.That(c.Status, Is.EqualTo(AttendanceStatus.Present)); Assert.That(c.LateMinutes, Is.EqualTo(0));

            // The day typed by hand follows the same rule (one rule everywhere): SaveStart wrote the attendance settings too.
            Assert.That(_attendance.GetSettings().StandardStart, Is.EqualTo("08:00"));
            Assert.That(_attendance.GetSettings().LateToleranceMinutes, Is.EqualTo(15));
            Result<long> typed = _attendance.Save(new AttendanceRecord { EmployeeId = _emp[0], WorkDate = new DateTime(2026, 12, 7), Status = AttendanceStatus.Present, CheckIn = "08:40", CheckOut = "16:00" });
            Assert.That(typed.IsSuccess, typed.Error);
            Assert.That(Day(0, new DateTime(2026, 12, 7)).LateMinutes, Is.EqualTo(40), "typed 08:40 = 40 min late too");
        }

        [Test]
        public void P6_OneDeviceAtTheEntrance_APunchMeansPresent_NoMissingExit()
        {
            Device(new DateTime(2026, 12, 1));
            ClockReading r = December();
            Link(r);
            _svc.KeepPunches(_company, r);
            Assert.That(_svc.ResolvedMode(_company), Is.EqualTo(DeviceMode.EntryOnly), "one punch a day: decided by itself");
            ClockImportPreview p = _svc.Preview(_company, new[] { r }, new DateTime(2026, 12, 1), new DateTime(2026, 12, 29));
            int missing = p.Days.Count(d => d.Result != null && d.Result.Finding == DayFinding.MissingPunch);
            int toSettle = p.Days.Count(d => d.Action == DayPlanAction.ToSettle);
            int worked = p.Days.Count(d => d.Result != null && (d.Result.Finding == DayFinding.Worked || d.Result.Finding == DayFinding.Late));
            TestContext.WriteLine("entry-only December: worked " + worked + ", missing exit " + missing + ", waiting " + toSettle + ", overtime " + p.Days.Sum(d => d.Result?.OvertimeHours ?? 0));
            Assert.That(missing, Is.EqualTo(0), "no day flagged for a missing exit");
            Assert.That(toSettle, Is.EqualTo(0));
            Assert.That(worked, Is.EqualTo(21 * People.Length), "21 working days × 3");
            Assert.That(p.Days.Where(d => d.Result != null && d.Result.Finding == DayFinding.Worked).All(d => d.Result.WorkedHours == 8m), "hours from the planned day");
            Assert.That(p.Days.Sum(d => d.Result?.OvertimeHours ?? 0), Is.EqualTo(0m), "overtime is never invented");

            // The same punches with the mode forced to « arrivée et départ »: the 1.70.0 behaviour (a missing exit each day).
            PointagePrefs prefs = _svc.GetPrefs(_company); prefs.Mode = DeviceMode.EntryAndExit; _svc.SavePrefs(_company, prefs);
            ClockImportPreview old = _svc.Preview(_company, new[] { r }, new DateTime(2026, 12, 1), new DateTime(2026, 12, 29));
            Assert.That(old.Days.Count(d => d.Result != null && d.Result.Finding == DayFinding.MissingPunch), Is.EqualTo(21 * People.Length));
        }

        [Test]
        public void P3_ADayChangedByHand_IsNeverOverwritten_AndGoesBackInOneClick()
        {
            Device(new DateTime(2026, 12, 1));
            ClockReading r = December();
            Link(r);
            DateTime from = new DateTime(2026, 12, 1), to = new DateTime(2026, 12, 29);
            int first = Import(r, from, to);
            Assert.That(first, Is.EqualTo(21 * People.Length));

            // She changes three days by hand, on the ordinary screen.
            var mine = new[] { (0, new DateTime(2026, 12, 2), AttendanceStatus.Absent, (string)null), (1, new DateTime(2026, 12, 9), AttendanceStatus.Present, "09:15"), (2, new DateTime(2026, 12, 16), AttendanceStatus.Mission, "08:00") };
            foreach (var (k, d, st, ci) in mine)
            {
                AttendanceRecord rec = Day(k, d);
                rec.Status = st; rec.CheckIn = ci; rec.CheckOut = ci == null ? null : "17:00";
                Result<long> s = _attendance.Save(rec);
                Assert.That(s.IsSuccess, "a day from the device can always be changed by hand: " + s.Error);
            }
            Assert.That(_svc.HandDays(_company, from, to).Count, Is.EqualTo(3), "marked « modifié à la main »");

            // The same month imported twice more: her three days keep her values.
            for (int i = 0; i < 2; i++)
            {
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, from, to);
                // Two are « modifié à la main » (Conflict, kept); the mission is Protected (the device never overrides a mission).
                var hers = mine.Select(m => p.Days.First(x => x.EmployeeId == _emp[m.Item1] && x.Date == m.Item2)).ToList();
                Assert.That(p.Conflicts, Is.EqualTo(2), "her two worked days are seen, and kept");
                Assert.That(hers.All(d => !d.UseDevice && (d.Action == DayPlanAction.Conflict || d.Action == DayPlanAction.Protected)), "kept by default, silently");
                Assert.That(p.ToWrite, Is.EqualTo(0), "nothing else to write: the rest is already the device's");
                Assert.That(_svc.Commit(p, new[] { r }).IsSuccess);
            }
            Assert.That(Day(0, new DateTime(2026, 12, 2)).Status, Is.EqualTo(AttendanceStatus.Absent));
            Assert.That(Day(1, new DateTime(2026, 12, 9)).CheckIn, Is.EqualTo("09:15"));
            Assert.That(Day(2, new DateTime(2026, 12, 16)).Status, Is.EqualTo(AttendanceStatus.Mission));
            TestContext.WriteLine("after 2 more imports: " + string.Join(", ", mine.Select(m => Day(m.Item1, m.Item2).Status + " " + Day(m.Item1, m.Item2).CheckIn)));

            // « Reprendre la pointeuse » on one of them: the device's value comes back; the two others stay hers.
            IReadOnlyList<HandDay> hand = _svc.HandDays(_company, from, to);
            Assert.That(hand.First(h => h.EmployeeId == _emp[1]).DeviceText, Does.StartWith("Présent 07:51"));
            Assert.That(_svc.RevertToDevice(_company, _emp[1], new DateTime(2026, 12, 9)).IsSuccess);
            Assert.That(Day(1, new DateTime(2026, 12, 9)).CheckIn, Is.EqualTo("07:51"));
            Assert.That(_svc.HandDays(_company, from, to).Count, Is.EqualTo(2));
        }

        [Test]
        public void P8_OldPunches_StayStored_OutOfTheFigures()
        {
            Device(new DateTime(2026, 12, 3, 10, 0, 0, DateTimeKind.Utc)); // linked in December 2026
            ClockReading r = December();
            // 2020: a clock never set (or years of use with another program).
            for (DateTime d = new DateTime(2020, 12, 3); d <= new DateTime(2021, 1, 31); d = d.AddDays(1))
                if (Working(d)) for (int k = 0; k < People.Length; k++) r.Punches.Add(new ClockPunch { UserNumber = (11 + k).ToString(CultureInfo.InvariantCulture), Time = d.AddHours(8) });
            Link(r);
            int kept = _svc.KeepPunches(_company, r);
            Assert.That(kept, Is.EqualTo(r.Punches.Count), "everything is kept");
            Assert.That(_svc.CountFrom(_company), Is.EqualTo(new DateTime(2025, 12, 1)), "by default: twelve months before the month the device was linked");
            ClockHistory h = _svc.History(_company, null, null, null);
            int old = r.Punches.Count(p => p.Time < new DateTime(2025, 12, 1));
            TestContext.WriteLine("kept " + h.HeldPunches + ", shown from " + h.From.ToString("dd/MM/yyyy") + ", older kept out of the figures " + h.OlderPunches);
            Assert.That(h.HeldPunches, Is.EqualTo(r.Punches.Count), "still stored");
            Assert.That(h.OlderPunches, Is.EqualTo(old));
            Assert.That(h.From, Is.EqualTo(new DateTime(2025, 12, 1)));
            Assert.That(h.PeriodPunches, Is.EqualTo(r.Punches.Count - old));
            Assert.That(_svc.CountPunchesBefore(_company, new DateTime(2025, 12, 1)), Is.EqualTo(old));

            // The 2020 days are never written into the attendance, even if asked.
            ClockImportPreview p2020 = _svc.Preview(_company, new[] { r }, new DateTime(2020, 12, 1), new DateTime(2021, 1, 31));
            Assert.That(p2020.ToWrite, Is.EqualTo(0));
            // « Tout afficher » still shows them.
            Assert.That(_svc.History(_company, null, new DateTime(2020, 12, 3), null).PeriodPunches, Is.EqualTo(r.Punches.Count));
            // A customer who wants them can move the date back.
            PointagePrefs prefs = _svc.GetPrefs(_company); prefs.CountFrom = new DateTime(2020, 12, 1); _svc.SavePrefs(_company, prefs);
            Assert.That(_svc.History(_company, null, null, null).OlderPunches, Is.EqualTo(0));
        }

        [Test]
        public void P4_AutomaticSync_KeepsOnlyNewPunches_ThreeSyncsChangeNothing_WritesNothingUnlessAsked()
        {
            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = Door })
            {
                for (int k = 0; k < People.Length; k++) sim.AddUser((11 + k).ToString(CultureInfo.InvariantCulture), People[k][0] + " " + People[k][1]);
                foreach (ClockPunch p in December().Punches) sim.AddPunch(p.UserNumber, p.Time);
                ClockInfo info = _svc.Probe("127.0.0.1", sim.Port, 0);
                Assert.That(_svc.LinkDevice(_company, info, 0, "K40/ID").IsSuccess);

                ClockSyncState s1 = _svc.SyncNow(_company, CancellationToken.None);
                ClockSyncState s2 = _svc.SyncNow(_company, CancellationToken.None);
                ClockSyncState s3 = _svc.SyncNow(_company, CancellationToken.None);
                int held;
                using (IUnitOfWork uow = _uow.Create()) held = uow.TimeClock.CountPunches(_company);
                TestContext.WriteLine("sync 1: " + s1.NewPunches + " new · sync 2: " + s2.NewPunches + " · sync 3: " + s3.NewPunches + " · kept " + held + " · problem " + (s1.Problem ?? "none"));
                Assert.That(s1.Problem, Is.Null);
                Assert.That(s1.NewPunches, Is.EqualTo(sim.Punches.Count));
                Assert.That(s2.NewPunches + s3.NewPunches, Is.EqualTo(0), "three syncs in a row change nothing");
                Assert.That(held, Is.EqualTo(sim.Punches.Count));
                Assert.That(s3.LastOkUtc, Is.Not.Null);
                Assert.That(s3.Model, Is.EqualTo("K40/ID"));
                Assert.That(s3.People, Is.EqualTo(People.Length));
                Assert.That(_svc.GetSyncState(_company).LastOkUtc, Is.EqualTo(s3.LastOkUtc), "the status line reads it back");
                using (IUnitOfWork uow = _uow.Create())
                    Assert.That(uow.Attendance.GetByCompanyRange(_company, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)).Count(x => !x.IsDeleted), Is.EqualTo(0), "syncing is not importing");

                // A day she changed by hand, then « Mettre automatiquement dans la présence » turned on: her day is not touched.
                Assert.That(_attendance.Save(new AttendanceRecord { EmployeeId = _emp[0], WorkDate = new DateTime(2026, 12, 29), Status = AttendanceStatus.Mission, CheckIn = "08:00", CheckOut = "16:00" }).IsSuccess);
                PointagePrefs prefs = _svc.GetPrefs(_company); prefs.AutoInsert = true; _svc.SavePrefs(_company, prefs);
                ClockSyncState s4 = _svc.SyncNow(_company, CancellationToken.None);
                TestContext.WriteLine("auto insert: " + s4.DaysWritten + " days written");
                Assert.That(s4.DaysWritten, Is.GreaterThan(0));
                Assert.That(Day(0, new DateTime(2026, 12, 29)).Status, Is.EqualTo(AttendanceStatus.Mission), "her day is never touched");
                ClockSyncState s5 = _svc.SyncNow(_company, CancellationToken.None);
                Assert.That(s5.DaysWritten, Is.EqualTo(0), "nothing new: nothing written");
            }
        }

        [Test]
        public void P4b_TheDeviceIsOff_APlainSentence_TheProgramKeepsWorking()
        {
            using (IUnitOfWork uow = _uow.Create())
                uow.TimeClock.SaveDevice(new ClockDevice { CompanyId = _company, Name = "K40/ID", Model = "K40/ID", SerialNumber = Door, SourceKey = Door, Address = "127.0.0.1", Port = 1, CreatedAtUtc = DateTime.UtcNow });
            _svc.HardLimitReadMs = 8000; _svc.VariantBudgetMs = 4000; _svc.AnswerTimeoutMs = 800;
            ClockSyncState s = _svc.SyncNow(_company, CancellationToken.None);
            TestContext.WriteLine(s.Problem);
            Assert.That(s.Problem, Does.Contain("ne répond pas").Or.Contain("trop de temps"));
            Assert.That(s.LastOkUtc, Is.Null);
            Assert.That(s.Problem, Does.Not.Contain("Exception"));
        }

        /// <summary>
        /// P5 — a REPRODUCTION of her shape (her own database is not on this machine): 12 people, one K40 at the entrance,
        /// one punch a day, a company that really starts at 08:30 and works Saturday to Wednesday, 3 real absences in
        /// December, and the device's old punches from December 2020. « Before » = the settings as a customer who never
        /// set them has them (08:00, 10 min, Sunday to Thursday) and the 1.70.0 reading of one punch a day (« arrivée et
        /// départ »); « after » = 1.71.0 with the start and the days proposed from the punches accepted, tolerance 15 min.
        /// </summary>
        [Test]
        public void P5_HerShape_December_BeforeAndAfter()
        {
            string[] names = { "BENALI KARIM", "HAMIDI SAMIRA", "MEZIANE NABIL", "LARBI AMINA", "DJABRI YACINE", "AMRANI SOUAD", "BELKACEM RIAD", "TOUATI NADIA", "SAIDI FARID", "KHELIFI LINDA", "BOUZID OMAR", "REZKI MERIEM" };
            _emp.Clear();
            using (IUnitOfWork uow = _uow.Create())
            {
                uow.BeginTransaction();
                foreach (string n in names)
                    _emp.Add(uow.Employees.Insert(new Employee
                    {
                        CompanyId = _company, LastNameFr = n.Split(' ')[0], FirstNameFr = n.Split(' ')[1], Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 45000m, IsActive = true
                    }));
                uow.Commit();
            }
            Device(new DateTime(2026, 11, 20, 9, 0, 0, DateTimeKind.Utc));
            var r = new ClockReading { SourceKey = Door, Info = { Reach = ClockReach.Ok, Model = "K40/ID", SerialNumber = Door } };
            for (int k = 0; k < names.Length; k++) r.Users.Add(new ClockUser { Number = (11 + k).ToString(CultureInfo.InvariantCulture), Name = names[k] });
            Func<DateTime, bool> works = d => d.DayOfWeek != DayOfWeek.Thursday && d.DayOfWeek != DayOfWeek.Friday;
            var absences = new HashSet<(int, int)> { (3, 8), (7, 15), (9, 22) };
            int i = 0;
            for (DateTime d = new DateTime(2026, 12, 1); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
            {
                if (!works(d)) continue;
                for (int k = 0; k < names.Length; k++)
                    if (!absences.Contains((k, d.Day)))
                        r.Punches.Add(new ClockPunch { UserNumber = (11 + k).ToString(CultureInfo.InvariantCulture), Time = d + new TimeSpan(8, 12, 0).Add(TimeSpan.FromMinutes((k * 7 + i * 13) % 40)) });
                i++;
            }
            for (DateTime d = new DateTime(2020, 12, 3); d <= new DateTime(2020, 12, 31); d = d.AddDays(1))
                for (int k = 0; k < names.Length; k++) r.Punches.Add(new ClockPunch { UserNumber = (11 + k).ToString(CultureInfo.InvariantCulture), Time = d.AddHours(8) });
            for (int k = 0; k < names.Length; k++) Assert.That(_svc.Confirm(_company, Door, r.Users[k], _emp[k]).IsSuccess);
            _svc.KeepPunches(_company, r);

            DateTime from = new DateTime(2026, 12, 1), to = new DateTime(2026, 12, 29);
            string Figures(string label)
            {
                ClockImportPreview p = _svc.Preview(_company, new[] { r }, from, to);
                WeekSetup w = _svc.GetSetup(_company, to);
                var mine = p.Days.Where(x => _emp.Contains(x.EmployeeId)).ToList();
                int possible = 0;
                for (DateTime d = from; d <= to; d = d.AddDays(1)) if (w.Days[(int)d.DayOfWeek].Kind != DayKind.Rest) possible += names.Length;
                int Count(params DayFinding[] f) => mine.Count(x => x.Result != null && f.Contains(x.Result.Finding) && w.Days[(int)x.Date.DayOfWeek].Kind != DayKind.Rest);
                int present = Count(DayFinding.Worked, DayFinding.Late, DayFinding.LeftEarly, DayFinding.LateAndLeftEarly);
                int late = Count(DayFinding.Late, DayFinding.LateAndLeftEarly);
                int absent = Count(DayFinding.Absent);
                int missing = mine.Count(x => x.Result != null && x.Result.Finding == DayFinding.MissingPunch);
                int restWorked = mine.Count(x => x.Result != null && x.Result.Finding == DayFinding.RestDayWorked) + mine.Count(x => x.Result != null && x.Result.Finding == DayFinding.MissingPunch && w.Days[(int)x.Date.DayOfWeek].Kind == DayKind.Rest);
                string Pc(int a) => possible == 0 ? "0 %" : Math.Round(a * 100m / possible, 1).ToString("0.0", CultureInfo.GetCultureInfo("fr-FR")) + " %";
                string line = label + ": " + possible + " jours ouvrés (" + names.Length + " × " + possible / names.Length + ") · présence " + Pc(present) + " (" + present + " j) · retard " + Pc(late) + " (" + late + " j)"
                              + " · absence " + Pc(absent) + " (" + absent + " j) · sortie manquante / à régler " + missing + " j · pointés un jour de repos " + restWorked + " j · avant le « compter à partir du » " + _svc.History(_company, null, null, null).OlderPunches + " pointages";
                TestContext.WriteLine(line);
                return line;
            }

            // BEFORE — never set (08:00, 10 min, Sunday-Thursday), one punch read as « arrivée et départ » (1.70.0), all history counted.
            PointagePrefs prefs = _svc.GetPrefs(_company); prefs.Mode = DeviceMode.EntryAndExit; prefs.CountFrom = new DateTime(2020, 12, 1); _svc.SavePrefs(_company, prefs);
            Assert.That(_svc.StartConfirmed(_company), Is.False);
            string before = Figures("AVANT");
            // AFTER — the screen proposes the start and the days from the punches; she accepts; tolerance 15 min; mode automatic; count from the month the device was linked.
            TimeSpan usual = _svc.UsualArrival(_company).Value;
            bool[] days = _svc.UsualWorkDays(_company);
            TestContext.WriteLine("proposed: arrival " + usual.ToString(@"hh\:mm") + " · days " + string.Join("", days.Select(b => b ? "1" : "0")) + " (Sun..Sat)");
            Assert.That(days, Is.EqualTo(new[] { true, true, true, true, false, false, true }), "Saturday to Wednesday, read from the punches");
            string start = TimeSpan.FromMinutes((int)usual.TotalMinutes / 15 * 15).ToString(@"hh\:mm");
            Assert.That(_svc.SaveStart(_company, start, 15, days).IsSuccess);
            prefs = _svc.GetPrefs(_company); prefs.Mode = DeviceMode.Auto; prefs.CountFrom = null; _svc.SavePrefs(_company, prefs);
            Assert.That(_svc.ResolvedMode(_company), Is.EqualTo(DeviceMode.EntryOnly));
            string after = Figures("APRÈS (" + start + ", 15 min, samedi-mercredi)");
            Assert.That(after, Does.Contain("absence 1,2 % (3 j)"), "only the 3 real absences (3 of 252 days)");
            Assert.That(after, Does.Contain("sortie manquante / à régler 0 j"));
            File.WriteAllText(Path.Combine(TestContext.CurrentContext.WorkDirectory, "p5-december.txt"), before + Environment.NewLine + after + Environment.NewLine);
        }

        [Test]
        public void StartTime_UsualArrivalAndDays_FromThePunches()
        {
            Device(new DateTime(2026, 10, 1));
            ClockReading r = December((k, d) => new TimeSpan(8, 25 + k * 2, 0));
            Link(r);
            _svc.KeepPunches(_company, r);
            Assert.That(_svc.StartConfirmed(_company), Is.False, "never confirmed: the screen says the values are the defaults");
            Assert.That(_svc.UsualArrival(_company), Is.EqualTo(new TimeSpan(8, 27, 0)));
            bool[] days = _svc.UsualWorkDays(_company);
            Assert.That(days, Is.EqualTo(new[] { true, true, true, true, true, false, false }), "Sunday to Thursday");
            Assert.That(_svc.SaveStart(_company, "08:30", 10, days).IsSuccess);
            Assert.That(_svc.StartConfirmed(_company), Is.True);
            WeekSetup w = _svc.GetSetup(_company, new DateTime(2026, 12, 30));
            Assert.That(w.Days[0].Start, Is.EqualTo("08:30"));
            Assert.That(w.Days[0].End, Is.EqualTo("17:30"), "the day keeps its length");
            Assert.That(w.Days[5].Kind, Is.EqualTo(DayKind.Rest));
        }

        // ------------------------------------------------------------------ 1.73.0

        /// <summary>A journal that keeps its lines in the database, signed by one user (the real one signs with the session user).</summary>
        private sealed class SignedAudit : OptiPaie.Core.Auditing.IAuditSink
        {
            private readonly IUnitOfWorkFactory _f; private readonly string _who;
            public SignedAudit(IUnitOfWorkFactory f, string who) { _f = f; _who = who; }
            public void Record(string entityType, long entityId, OptiPaie.Core.Auditing.AuditAction action, string summary, string oldValue = null, string newValue = null)
            {
                using (IUnitOfWork u = _f.Create())
                    u.Audit.Insert(new AuditEntry { EntityType = entityType, EntityId = entityId, Action = action, Summary = summary, Actor = _who, CreatedAtUtc = DateTime.UtcNow });
            }
        }

        private (long Days, long Punches) Counts()
        {
            using (var c = new SqliteConnectionFactory(Path.Combine(_dir, "test.db")).CreateOpenConnection())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT (SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted = 0), (SELECT COUNT(*) FROM TimeClockPunches)";
                using (var r = cmd.ExecuteReader()) { r.Read(); return (r.GetInt64(0), r.GetInt64(1)); }
            }
        }

        [Test]
        public void P173_SwitchingTheRecordMode_LosesNoRow()
        {
            Device(new DateTime(2026, 12, 1));
            ClockReading r = December();
            Link(r);
            DateTime from = new DateTime(2026, 12, 1), to = new DateTime(2026, 12, 29);
            Import(r, from, to);
            // days entered by hand as well (manual mode)
            Assert.That(_attendance.SetDayStatusBulk(new[] { new AttendanceDayStatus(_emp[0], new DateTime(2026, 11, 30), AttendanceStatus.Absent),
                                                           new AttendanceDayStatus(_emp[1], new DateTime(2026, 11, 29), AttendanceStatus.Present) }).IsSuccess);
            var before = Counts();
            Assert.That(before.Days, Is.GreaterThan(0)); Assert.That(before.Punches, Is.GreaterThan(0));
            foreach (RecordMode m in new[] { RecordMode.Manual, RecordMode.Device, RecordMode.Both, RecordMode.Manual, RecordMode.Device })
            {
                PointagePrefs p = _svc.GetPrefs(_company); p.RecordMode = m;
                Assert.That(_svc.SavePrefs(_company, p).IsSuccess);
                Assert.That(_svc.GetPrefs(_company).RecordMode, Is.EqualTo(m));
                Assert.That(Counts(), Is.EqualTo(before), "mode " + m + ": same attendance days, same punches");
            }
            TestContext.WriteLine($"attendance days {before.Days}, punches {before.Punches} — unchanged through Manual > Device > Both > Manual > Device");
        }

        [Test]
        public void P173_ACorrectedDeviceDay_SaysWhoAndWhen_AndKeepsTheDeviceValue()
        {
            _attendance.Audit = new SignedAudit(_uow, "Karim (RH)");
            Device(new DateTime(2026, 12, 1));
            ClockReading r = December();
            Link(r);
            DateTime from = new DateTime(2026, 12, 1), to = new DateTime(2026, 12, 29);
            Import(r, from, to);
            Assert.That(_attendance.SetDayStatus(_emp[1], new DateTime(2026, 12, 9), AttendanceStatus.Absent).IsSuccess, "always allowed");
            // a day the device never wrote: no journal line (nothing to compare with)
            Assert.That(_attendance.SetDayStatus(_emp[1], new DateTime(2026, 11, 20), AttendanceStatus.Absent).IsSuccess);
            HandDay h = _svc.HandDays(_company, from, to).Single();
            Assert.That(h.ChangedBy, Is.EqualTo("Karim (RH)"));
            Assert.That(h.ChangedAtUtc, Is.Not.Null);
            Assert.That(h.DeviceText, Does.StartWith("Présent 07:51"), "the device's value stays beside it");
            using (IUnitOfWork u = _uow.Create())
                Assert.That(u.Audit.GetForEntity(AttendanceService.HandEditEntity, _emp[1]).Count(), Is.EqualTo(1), "only the device day is journaled");
            TestContext.WriteLine($"{h.Date:dd/MM/yyyy}: changed by {h.ChangedBy} at {h.ChangedAtUtc:u}; device had « {h.DeviceText} »");
        }
    }
}
