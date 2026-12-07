using System;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.TimeClock;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>
    /// 1.57.0 — the fingerprint-clock protocol against the simulator (<see cref="ZkSimulator"/>), and the
    /// four laws that are provable at this level: we only read (law 1), we connect for a second and let go
    /// (law 2), and another program's connection and data are never touched (coexistence).
    /// PROVEN ONLY AGAINST A SIMULATOR — the simulator was written from public protocol facts.
    /// </summary>
    [TestFixture]
    public class ZkProtocolTests
    {
        internal static ZkSimulator Build(int employees = 5, int maxSessions = 1)
        {
            var sim = new ZkSimulator { MaxSessions = maxSessions };
            for (int i = 1; i <= employees; i++) sim.AddUser(i.ToString(), "EMPLOYE " + i, i == 1 ? "0012345678" : null);
            var day = new DateTime(2026, 11, 2);
            for (int i = 1; i <= employees; i++)
            {
                sim.AddPunch(i.ToString(), day.AddHours(8).AddMinutes(i));
                sim.AddPunch(i.ToString(), day.AddHours(17).AddMinutes(i));
            }
            return sim;
        }

        [Test]
        public void Checksum_RoundTrips_AndTimeEncodingRoundTrips()
        {
            byte[] p = ZkProtocol.Build(ZkProtocol.CmdConnect, 0, ZkProtocol.ReplyMax - 1, null, out ushort sent);
            Assert.That(ZkProtocol.ChecksumValid(p), Is.True);
            ZkProtocol.Packet parsed = ZkProtocol.Parse(p);
            Assert.That(parsed.Command, Is.EqualTo(ZkProtocol.CmdConnect));
            Assert.That(parsed.Reply, Is.EqualTo(sent));

            var t = new DateTime(2026, 2, 28, 23, 59, 58);
            Assert.That(ZkProtocol.DecodeTime(ZkProtocol.EncodeTime(t)), Is.EqualTo(t));
        }

        [TestCase(72, 40)]
        [TestCase(28, 16)]
        [TestCase(28, 8)]
        public void ReadAll_ReadsUsersAndPunches_InEveryRecordSize(int userSize, int punchSize)
        {
            using (ZkSimulator sim = Build())
            {
                sim.UserRecordSize = userSize;
                sim.PunchRecordSize = punchSize;
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Info.Model, Is.EqualTo("MB360"));
                Assert.That(r.SourceKey, Is.EqualTo("sn:CKUH204560123"));
                Assert.That(r.Users.Select(u => u.Number), Is.EquivalentTo(new[] { "1", "2", "3", "4", "5" }));
                // The old 28-byte record keeps only 8 characters of the name: real truncation, handled by the matcher.
                Assert.That(r.Users[0].Name, Is.EqualTo(userSize == 72 ? "EMPLOYE 1" : "EMPLOYE"));
                Assert.That(r.Punches.Count, Is.EqualTo(10));
                Assert.That(r.Punches.Any(p => p.UserNumber == "3" && p.Time == new DateTime(2026, 11, 2, 8, 3, 0)), Is.True);
                Assert.That(sim.ActiveSessions, Is.EqualTo(0), "law 2: the line is released at once");
            }
        }

        [Test]
        public void Law1_OnlyReadCommandsAreSent_AndNothingIsRefused()
        {
            using (ZkSimulator sim = Build())
            {
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(sim.Refused, Is.Empty, "no delete / change command ever reached the device");
                Assert.That(sim.ClockWrites, Is.EqualTo(0));
                Assert.That(sim.BadChecksums, Is.EqualTo(0), "every packet is accepted by a checksum-checking device");
                foreach (ushort c in sim.Received)
                    Assert.That(ZkProtocol.Allowed.Contains(c) && c != ZkProtocol.CmdSetTime, Is.True, "unexpected command " + c);
                Assert.That(sim.Users.Count, Is.EqualTo(5));
                Assert.That(sim.Punches.Count, Is.EqualTo(10), "the device log is never cleared");
            }
        }

        [Test]
        public void Law1_TheClient_RefusesToSendAnythingDestructive()
        {
            using (ZkSimulator sim = Build())
            using (var clock = new ZkClock("127.0.0.1", sim.Port))
            {
                Assert.That(clock.Connect(out string _), Is.EqualTo(ClockReach.Ok));
                // Clear log 15, clear data 14, delete user 18, set user 8, disable device 1003, write LCD 66.
                foreach (ushort forbidden in new ushort[] { 15, 14, 18, 8, 1003, 66, 1004, 1013 })
                    Assert.That(ZkProtocol.Allowed.Contains(forbidden), Is.False, "command " + forbidden + " must not be in the whitelist");
                Assert.That(clock.SetClock(DateTime.Now, customerPressedTheButton: false), Is.False);
                Assert.That(sim.ClockWrites, Is.EqualTo(0));
            }
        }

        [Test]
        public void TheClock_IsWrittenOnlyWhenTheCustomerPressesTheButton()
        {
            using (ZkSimulator sim = Build())
            {
                sim.ClockOffset = TimeSpan.FromHours(1);
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false, withUsers: false, withPunches: false);
                Assert.That(r.Info.ClockOffsetMinutes, Is.InRange(59, 61), "an hour-off clock is detected");
                Assert.That(sim.ClockWrites, Is.EqualTo(0), "reading never fixes the clock by itself");

                using (var clock = new ZkClock("127.0.0.1", sim.Port))
                {
                    Assert.That(clock.Connect(out string _), Is.EqualTo(ClockReach.Ok));
                    Assert.That(clock.SetClock(DateTime.Now, customerPressedTheButton: true), Is.True);
                }
                Assert.That(sim.ClockWrites, Is.EqualTo(1));
                Assert.That(Math.Abs(sim.ClockOffset.TotalMinutes), Is.LessThan(1));
            }
        }

        [Test]
        public void CommKey_Wrong_AsksForTheCode_Right_Reads()
        {
            using (ZkSimulator sim = Build())
            {
                sim.CommKey = 123456;
                ClockReading bad = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                Assert.That(bad.Info.Reach, Is.EqualTo(ClockReach.NeedsCode));
                Assert.That(bad.Users, Is.Empty);
                ClockReading good = ZkClock.ReadAll("127.0.0.1", sim.Port, 123456, false);
                Assert.That(good.Ok, Is.True, good.Problem);
                Assert.That(good.Punches.Count, Is.EqualTo(10));
            }
        }

        [Test]
        public void NothingListening_IsUnreachable_InAPlainSentence()
        {
            int port;
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); port = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop();
            ClockReading r = ZkClock.ReadAll("127.0.0.1", port, 0, false, timeoutMs: 800);
            Assert.That(r.Info.Reach, Is.EqualTo(ClockReach.Unreachable));
            Assert.That(r.Problem, Does.Not.Contain("Exception").And.Not.Contain("socket"));
        }

        [Test]
        public void ClearedLog_ReadsEmpty_WithoutError()
        {
            using (ZkSimulator sim = Build())
            {
                sim.Punches.Clear();
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Punches, Is.Empty);
                Assert.That(r.Users.Count, Is.EqualTo(5));
            }
        }

        [Test]
        public void ALargeLog_IsReadInChunks()
        {
            using (ZkSimulator sim = Build(30))
            {
                var start = new DateTime(2026, 10, 1);
                for (int d = 0; d < 60; d++)
                    for (int u = 1; u <= 30; u++)
                        for (int k = 0; k < 2; k++)
                            sim.AddPunch(u.ToString(), start.AddDays(d).AddHours(k == 0 ? 8 : 16).AddMinutes(u));
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false, timeoutMs: 6000);
                Assert.That(r.Ok, Is.True, r.Problem);
                Assert.That(r.Punches.Count, Is.EqualTo(sim.Punches.Count)); // 60 + 3 600 = 3 660 × 40 B > one chunk
            }
        }

        // ------------------------------------------------------------------ coexistence (Part 4)

        [Test]
        public void SingleSessionDevice_HeldByAnotherProgram_IsBusy_AndTheOtherProgramLosesNothing()
        {
            using (ZkSimulator sim = Build(maxSessions: 1))
            using (var other = new ZkSimulator.OtherProgram(sim.Port))
            {
                Assert.That(other.Reach, Is.EqualTo(ClockReach.Ok));
                var before = other.ReadNow();

                ClockReading ours = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false, timeoutMs: 1200);
                Assert.That(ours.Info.Reach, Is.EqualTo(ClockReach.Busy), "a silent device is BUSY, never « not found »");
                Assert.That(ours.Problem, Is.EqualTo(ZkClock.Plain.Busy));
                Assert.That(ours.Problem, Does.Contain("USB"), "one calm sentence with the alternatives");

                Assert.That(other.StillConnected, Is.True);
                Assert.That(other.ReadNow(), Is.EqualTo(before), "the other program still reads all its users and punches");
                Assert.That(sim.Refused, Is.Empty);
                Assert.That(sim.Punches.Count, Is.EqualTo(10));
            }
        }

        [Test]
        public void TwoSessionDevice_WeReadWhileTheOtherHoldsItsLine_AndItIsUnaffected()
        {
            using (ZkSimulator sim = Build(maxSessions: 2))
            using (var other = new ZkSimulator.OtherProgram(sim.Port))
            {
                var before = other.ReadNow();
                for (int i = 0; i < 3; i++)
                {
                    ClockReading ours = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                    Assert.That(ours.Ok, Is.True, ours.Problem);
                    Assert.That(ours.Punches.Count, Is.EqualTo(10));
                }
                Assert.That(other.StillConnected, Is.True);
                Assert.That(other.ReadNow(), Is.EqualTo(before));
                Assert.That(sim.ActiveSessions, Is.EqualTo(1), "only the other program's line stays open: ours is released");
                Assert.That(sim.Refused, Is.Empty);
            }
        }

        [Test]
        public void AfterTheOtherProgramLetsGo_WeRead()
        {
            using (ZkSimulator sim = Build(maxSessions: 1))
            {
                using (var other = new ZkSimulator.OtherProgram(sim.Port))
                    Assert.That(ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false, timeoutMs: 1000).Info.Reach, Is.EqualTo(ClockReach.Busy));
                ClockReading r = ZkClock.ReadAll("127.0.0.1", sim.Port, 0, false);
                Assert.That(r.Ok, Is.True, r.Problem);
            }
        }

        // ------------------------------------------------------------------ discovery

        [Test]
        public void Discovery_ListsAFreeDevice_AndABusyOne_NeverSaysNothingFound()
        {
            using (ZkSimulator free = Build())
            using (ZkSimulator busy = Build())
            using (var other = new ZkSimulator.OtherProgram(busy.Port))
            {
                busy.Serial = "BUSY0001";
                // The search knocks on one port; run it once per simulator port.
                var o1 = new ClockDiscovery.Options { Port = free.Port, OnlyKnown = true, TryUdp = false };
                o1.Known.Add("127.0.0.1");
                var f1 = ClockDiscovery.Search(o1);
                Assert.That(f1.Count, Is.EqualTo(1));
                Assert.That(f1[0].Reach, Is.EqualTo(ClockReach.Ok));
                Assert.That(f1[0].Model, Is.EqualTo("MB360"));
                Assert.That(f1[0].UserCount, Is.EqualTo(5));

                var o2 = new ClockDiscovery.Options { Port = busy.Port, OnlyKnown = true, TryUdp = false };
                o2.Known.Add("127.0.0.1");
                var f2 = ClockDiscovery.Search(o2);
                Assert.That(f2.Count, Is.EqualTo(1), "a busy device is listed");
                Assert.That(f2[0].Reach, Is.EqualTo(ClockReach.Busy));
                Assert.That(other.StillConnected, Is.True);
                Assert.That(free.ActiveSessions, Is.EqualTo(0));
            }
        }
    }
}
