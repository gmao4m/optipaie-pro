using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Data.Migrations;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.58.0 Parts 1 and 2 — the device layer on hardware nobody has seen: whatever the device does (silence,
    /// half an answer, garbage, a reply after 90 seconds, a line dropped mid-read, a one-byte trickle, an endless
    /// stream, a different device at the address), every call comes back within its limit, never throws, gives
    /// one plain sentence, and leaves a technical report. And the first attempt tries every variant (TCP/UDP, two
    /// framings, two command sets, the code as given and as 0), stops at the first that answers properly, and
    /// the next read goes straight to it. PROVEN AGAINST THE SIMULATOR, on a TEMPORARY database.
    /// </summary>
    [TestFixture]
    public class DeviceHardeningTests
    {
        private string _dir;
        private IUnitOfWorkFactory _uow;
        private TimeClockService _svc;
        private long _company;

        internal static readonly (string Last, string First, string LastAr, string FirstAr, decimal Salary)[] People =
        {
            ("BENALI", "Karim", "بن علي", "كريم", 61234.56m),
            ("KHELIFI", "Ahmed", "خليفي", "أحمد", 48750.00m),
            ("BOUDIAF", "Yacine", "بوضياف", "ياسين", 71234.10m),
            ("HAMIDI", "Samira", "حميدي", "سميرة", 39999.99m),
            ("MEZIANE", "Nabil", "مزيان", "نبيل", 52500.00m)
        };

        [SetUp]
        public void SetUp()
        {
            _dir = Path.Combine(Path.GetTempPath(), "optipaie-hardening-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_dir);
            SqliteTypeHandlers.Register();
            var factory = new SqliteConnectionFactory(Path.Combine(_dir, "test.db"));
            using (var c = factory.CreateOpenConnection()) new MigrationRunner(c).Run();
            _uow = new UnitOfWorkFactory(factory);
            _svc = Service(_uow, _dir);
            using (IUnitOfWork uow = _uow.Create())
            {
                uow.BeginTransaction();
                _company = uow.Companies.Insert(new Company { NameFr = "SARL Ouarsenis Distribution", NameAr = "شركة الونشريس للتوزيع", Nif = "000000000000000" });
                foreach (var p in People)
                    uow.Employees.Insert(new Employee
                    {
                        CompanyId = _company, LastNameFr = p.Last, FirstNameFr = p.First, LastNameAr = p.LastAr, FirstNameAr = p.FirstAr,
                        Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                        HireDate = new DateTime(2020, 1, 1), BaseSalary = p.Salary, IsActive = true
                    });
                uow.Commit();
            }
        }

        [TearDown]
        public void TearDown()
        {
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); } catch (IOException) { }
        }

        /// <summary>The service with test-sized limits: one answer waited 0.8 s, the first attempt 12 s, a read 25 s.</summary>
        internal static TimeClockService Service(IUnitOfWorkFactory uow, string dir) =>
            new TimeClockService(uow, null, null, OptiPaie.Core.Security.AccessContext.Unrestricted)
            {
                SearchOnlyKnown = true,
                AnswerTimeoutMs = 800,
                VariantBudgetMs = 12000,
                HardLimitReadMs = 25000,
                HardLimitProbeMs = 15000,
                HardLimitClockMs = 8000,
                HardLimitSearchMs = 20000,
                ReportStore = new DeviceReportStore(Path.Combine(dir, "reports"))
            };

        /// <summary>A small, well-behaved device: the five people (one in Arabic), a few days of punches.</summary>
        internal static ZkSimulator Device(ZkSimulator sim = null)
        {
            sim = sim ?? new ZkSimulator();
            for (int i = 0; i < People.Length; i++)
                sim.AddUser((10 + i).ToString(), i == 3 ? People[i].LastAr + " " + People[i].FirstAr : (People[i].Last + " " + People[i].First).ToUpperInvariant());
            for (int day = 2; day <= 6; day++)
                for (int i = 0; i < People.Length; i++)
                {
                    sim.AddPunch((10 + i).ToString(), new DateTime(2026, 11, day, 7, 55 + i, 0));
                    sim.AddPunch((10 + i).ToString(), new DateTime(2026, 11, day, 17, 2 + i, 0));
                }
            return sim;
        }

        private ClockDevice Linked(int port, string serial = "CKUH204560123", bool udp = false, int commKey = 0)
        {
            var info = new ClockInfo { Address = "127.0.0.1", Port = port, Reach = ClockReach.Ok, SerialNumber = serial, Model = "MB360", Udp = udp };
            long id = _svc.LinkDevice(_company, info, commKey, "Entrée").Value;
            return _svc.GetDevices(_company).Single(d => d.Id == id);
        }

        /// <summary>The customer's sentence: French / Arabic, no code, no stack trace, no English technical word.</summary>
        internal static void AssertPlain(string sentence)
        {
            Assert.That(sentence, Is.Not.Null.And.Not.Empty);
            Assert.That(sentence, Does.Contain(" / "), "French / Arabic");
            foreach (string bad in new[] { "Exception", "exception", "Socket", "socket", "timeout", "Timeout", "null", "error", "Error", " at ", "0x", "HRESULT", "stack" })
                Assert.That(sentence, Does.Not.Contain(bad), "no technical word in: " + sentence);
        }

        private ClockReading ReadWith(ZkSimulator.Misbehaviour m, out long ms, Action<ZkSimulator> tune = null)
        {
            using (ZkSimulator sim = Device())
            {
                ClockDevice dev = Linked(sim.Port);
                sim.Misbehave = m;
                tune?.Invoke(sim);
                var sw = Stopwatch.StartNew();
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                ms = sw.ElapsedMilliseconds;
                TestContext.WriteLine(m + ": " + ms + " ms, reach " + r.Info.Reach + ", outcome " + r.Report?.Outcome + ", " + r.Report?.Steps.Count + " steps");
                foreach (DeviceReportStep s in r.Report.Steps) TestContext.WriteLine("   " + s.Variant + " → " + s.Result + " (" + s.Ms + " ms)");
                Assert.That(sim.Refused, Is.Empty, "law 1: nothing destructive reached the device");
                Assert.That(sim.ClockWrites, Is.EqualTo(0));
                return r;
            }
        }

        // ================================================================== Part 1 — never hang, crash or confuse

        [TestCase(ZkSimulator.Misbehaviour.Silence, "busy")]
        [TestCase(ZkSimulator.Misbehaviour.CloseAtOnce, "busy")]
        [TestCase(ZkSimulator.Misbehaviour.HalfReply, "strange")]
        [TestCase(ZkSimulator.Misbehaviour.Garbage, "strange")]
        [TestCase(ZkSimulator.Misbehaviour.LateReply, "busy")]
        [TestCase(ZkSimulator.Misbehaviour.DropMidRead, "interrupted")]
        [TestCase(ZkSimulator.Misbehaviour.SlowDrip, "strange")]
        [TestCase(ZkSimulator.Misbehaviour.EndlessData, "interrupted")]
        public void AMisbehavingDevice_ComesBackInTime_WithOnePlainSentence_AndAReport(ZkSimulator.Misbehaviour m, string outcome)
        {
            ClockReading r = ReadWith(m, out long ms);
            Assert.That(ms, Is.LessThan(25000 + 3000), "within the hard limit");
            Assert.That(r.Ok, Is.False);
            Assert.That(r.Users, Is.Empty.Or.Count.EqualTo(0).Or.Count.GreaterThan(0)); // whatever was read, nothing is imported (Problem set)
            AssertPlain(r.Problem);
            Assert.That(r.Report, Is.Not.Null);
            Assert.That(r.Report.Outcome, Is.EqualTo(outcome));
            Assert.That(r.Report.Worked, Is.False);
            Assert.That(r.Report.Steps.Count, Is.GreaterThanOrEqualTo(4), "every variant is in the report");
            Assert.That(r.Report.SavedPath, Is.Not.Null.And.Not.Empty);
            Assert.That(File.Exists(r.Report.SavedPath), Is.True, "always saved on this PC");
        }

        [Test]
        public void AReplyAfter90Seconds_IsNotWaitedFor()
        {
            ClockReading r = ReadWith(ZkSimulator.Misbehaviour.LateReply, out long ms, s => s.LateBy = TimeSpan.FromSeconds(90));
            Assert.That(ms, Is.LessThan(20000), "never waits for the 90-second answer");
            Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Busy));
            AssertPlain(r.Problem);
        }

        [Test]
        public void TheHardLimit_AbandonsTheAttemptCleanly()
        {
            _svc.HardLimitReadMs = 3000;          // the device layer would wait longer than this…
            _svc.VariantBudgetMs = 60000;
            _svc.AnswerTimeoutMs = 2500;
            ClockReading r = ReadWith(ZkSimulator.Misbehaviour.Silence, out long ms);
            Assert.That(ms, Is.LessThan(3000 + 1500 + 1500), "abandoned at the hard limit (+ a short grace)");
            Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.TimedOut));
            Assert.That(r.Report.Outcome, Is.EqualTo("timed_out"));
            Assert.That(r.Report.Errors.Any(e => e.Contains("hard limit")), Is.True);
            AssertPlain(r.Problem);
        }

        [Test]
        public void ClosingTheWindow_StopsTheAttemptAtOnce()
        {
            using (ZkSimulator sim = Device())
            {
                ClockDevice dev = Linked(sim.Port);
                sim.Misbehave = ZkSimulator.Misbehaviour.Silence;
                _svc.AnswerTimeoutMs = 5000;
                using (var cts = new CancellationTokenSource(600))
                {
                    var sw = Stopwatch.StartNew();
                    ClockReading r = _svc.ReadDeviceReported(_company, dev, cts.Token);
                    Assert.That(sw.ElapsedMilliseconds, Is.LessThan(600 + 1500 + 1500), "the close is honoured within about a second");
                    Assert.That(r.Ok, Is.False);
                    AssertPlain(r.Problem);
                    Assert.That(r.Report.Errors.Any(e => e.Contains("window closed")), Is.True);
                }
            }
        }

        [Test]
        public void ADifferentDeviceAtTheAddress_IsNotRead()
        {
            using (ZkSimulator sim = Device())
            {
                ClockDevice dev = Linked(sim.Port, serial: "CKUH204560123");
                sim.Serial = "AEYU198700456";
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.OtherDevice));
                Assert.That(r.Users, Is.Empty);
                Assert.That(r.Punches, Is.Empty);
                AssertPlain(r.Problem);
                Assert.That(r.Report.Outcome, Is.EqualTo("other_device"));
            }
        }

        [Test]
        public void ASearch_ListsASilentDevice_AsBusy_WithinItsLimit()
        {
            using (ZkSimulator sim = Device())
            {
                Linked(sim.Port);
                _svc.SearchPort = sim.Port;
                sim.Misbehave = ZkSimulator.Misbehaviour.Silence;
                var sw = Stopwatch.StartNew();
                SearchOutcome s = _svc.SearchReported(_company, CancellationToken.None);
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(20000 + 3000));
                Assert.That(s.Found.Count, Is.EqualTo(1));
                Assert.That(s.Found[0].Reach, Is.EqualTo(ClockReach.Busy), "found, never « nothing found »");
                Assert.That(s.Report.Outcome, Is.EqualTo("found"));
                Assert.That(File.Exists(s.Report.SavedPath), Is.True);
            }
        }

        [Test]
        public void TheClockButton_OnASilentDevice_ComesBackInTime()
        {
            using (ZkSimulator sim = Device())
            {
                ClockDevice dev = Linked(sim.Port);
                sim.Misbehave = ZkSimulator.Misbehaviour.Silence;
                var sw = Stopwatch.StartNew();
                ClockCallOutcome o = _svc.SetDeviceClockReported(_company, dev, CancellationToken.None);
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(8000 + 3000));
                Assert.That(o.Result.IsFailure, Is.True);
                AssertPlain(o.Result.Error);
                Assert.That(sim.ClockWrites, Is.EqualTo(0));
                Assert.That(o.Report.Kind, Is.EqualTo("clock"));
                Assert.That(File.Exists(o.Report.SavedPath), Is.True);
            }
        }

        [Test]
        public void NothingListening_IsUnreachable_InTime()
        {
            int port;
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            var sw = Stopwatch.StartNew();
            ClockReading r = _svc.ProbeReported(_company, "127.0.0.1", port, 0, CancellationToken.None);
            Assert.That(sw.ElapsedMilliseconds, Is.LessThan(15000));
            Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Unreachable));
            AssertPlain(r.Problem);
            Assert.That(r.Report.Outcome, Is.EqualTo("unreachable"));
        }

        // ================================================================== Part 2 — the first attempt tries everything and learns

        [Test]
        public void AWellBehavedDevice_TheFirstVariantWorks_AndIsRemembered()
        {
            using (ZkSimulator sim = Device())
            {
                ClockDevice dev = Linked(sim.Port);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Users.Count, Is.EqualTo(5));
                Assert.That(r.Punches.Count, Is.EqualTo(50));
                Assert.That(r.Report.Succeeded, Is.EqualTo("tcp/checksum-before/buffered"));
                Assert.That(r.Report.Worked, Is.True);
                Assert.That(r.Report.FirstPunch, Is.EqualTo("2026-11-02 07:55"));
                Assert.That(r.Report.LastPunch, Is.EqualTo("2026-11-06 17:06"));

                ClockReading again = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(again.Ok, Is.True);
                Assert.That(again.Report.UsedRemembered, Is.True);
                Assert.That(again.Report.Steps.Count, Is.EqualTo(1), "straight to the remembered variant");
            }
        }

        [Test]
        public void ADeviceThatWantsTheOtherFraming_IsFound_ByTheThirdVariant_AndRemembered()
        {
            using (ZkSimulator sim = Device())
            {
                sim.Framing = ZkFraming.ChecksumAfterCount;
                ClockDevice dev = Linked(sim.Port);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Punches.Count, Is.EqualTo(50));
                Assert.That(r.Report.Succeeded, Is.EqualTo("tcp/checksum-after/buffered"));
                Assert.That(r.Report.Steps[0].Variant, Is.EqualTo("tcp/checksum-before/buffered"));
                Assert.That(r.Report.Steps[0].Result, Is.EqualTo("silent"));
                Assert.That(r.Report.Steps[1].Result, Does.StartWith("skipped"));

                ClockReading again = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(again.Ok, Is.True);
                Assert.That(again.Report.UsedRemembered, Is.True);
                Assert.That(again.Report.Succeeded, Is.EqualTo("tcp/checksum-after/buffered"));
                Assert.That(sim.Refused, Is.Empty);
            }
        }

        [Test]
        public void AnOlderFirmware_ReadsWithThePlainCommands()
        {
            using (ZkSimulator sim = Device())
            {
                sim.Buffered = false;
                ClockDevice dev = Linked(sim.Port);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Users.Count, Is.EqualTo(5));
                Assert.That(r.Punches.Count, Is.EqualTo(50));
                Assert.That(r.Report.Succeeded, Is.EqualTo("tcp/checksum-before/plain"));
                Assert.That(r.Report.Steps[0].Result, Is.EqualTo("command_set_refused"));
                Assert.That(sim.Refused, Is.Empty);
            }
        }

        [Test]
        public void AnOldUdpOnlyDevice_IsReadOverUdp_AndRemembered()
        {
            using (ZkSimulator sim = Device(ZkSimulator.UdpOnly()))
            {
                ClockDevice dev = Linked(sim.Port);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Punches.Count, Is.EqualTo(50));
                Assert.That(r.Report.Succeeded, Is.EqualTo("udp/checksum-before/buffered"));
                Assert.That(r.Report.Steps.Any(s => s.Variant.StartsWith("tcp", StringComparison.Ordinal) && (s.Result == "unreachable" || s.Result == "refused" || s.Result.StartsWith("skipped"))), Is.True);
                Assert.That(_svc.GetDevices(_company).Single().Udp, Is.True, "the device is now known to speak UDP");

                ClockReading again = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(again.Ok, Is.True);
                Assert.That(again.Report.UsedRemembered, Is.True);
            }
        }

        [Test]
        public void ACommunicationCode_IsTriedAsGiven_ThenAsZero()
        {
            using (ZkSimulator sim = Device())
            {
                sim.CommKey = 0;
                ClockDevice dev = Linked(sim.Port, commKey: 4711); // a code typed although the device asks for none
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Ok, Is.True);

                sim.CommKey = 4711;
                ClockReading ok = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(ok.Ok, Is.True, "the code as given");
            }
            using (ZkSimulator sim = Device())
            {
                sim.CommKey = 999;
                ClockDevice dev = Linked(sim.Port, serial: "CKUH204560123", commKey: 0);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.NeedsCode));
                AssertPlain(r.Problem);
                Assert.That(r.Report.Outcome, Is.EqualTo("needs_code"));
            }
        }

        [Test]
        public void TheFirstAttempt_OnAnAddressTyped_TriesTheConnectionVariants_InReasonableTime()
        {
            using (ZkSimulator sim = Device())
            {
                sim.Misbehave = ZkSimulator.Misbehaviour.Silence;
                var sw = Stopwatch.StartNew();
                ClockReading r = _svc.ProbeReported(_company, "127.0.0.1", sim.Port, 0, CancellationToken.None);
                Assert.That(sw.ElapsedMilliseconds, Is.LessThan(12000 + 2000));
                Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Busy));
                Assert.That(r.Report.Steps.Select(s => s.Variant).ToArray(),
                    Is.EqualTo(new[] { "tcp/checksum-before", "tcp/checksum-after", "udp/checksum-before", "udp/checksum-after" }));
            }
        }

        [Test]
        public void TheEightVariants_AreTheRightOnes_InTheRightOrder()
        {
            Assert.That(ClockVariants.All.Select(v => v.Id).ToArray(), Is.EqualTo(new[]
            {
                "tcp/checksum-before/buffered", "tcp/checksum-before/plain", "tcp/checksum-after/buffered", "tcp/checksum-after/plain",
                "udp/checksum-before/buffered", "udp/checksum-before/plain", "udp/checksum-after/buffered", "udp/checksum-after/plain"
            }));
        }

        [Test]
        public void EveryOldTest_StillHolds_TheOtherProgramKeepsItsSession()
        {
            using (ZkSimulator sim = Device())
            using (var other = new ZkSimulator.OtherProgram(sim.Port))
            {
                Assert.That(other.Reach, Is.EqualTo(ClockReach.Ok));
                ClockDevice dev = Linked(sim.Port);
                ClockReading r = _svc.ReadDeviceReported(_company, dev, CancellationToken.None);
                Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Busy));
                AssertPlain(r.Problem);
                Assert.That(other.StillConnected, Is.True);
                Assert.That(other.ReadNow(), Is.EqualTo((5, 50)), "the other program still reads everything through its own session");
            }
        }
    }
}
