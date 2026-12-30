using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.TimeClock;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Tests
{
    /// <summary>1.57.0 Part 8 — punches into days: arrival/departure, late, early, overtime, missing, absent, night shift, leave.</summary>
    [TestFixture]
    public class PunchDaysTests
    {
        // Sunday..Thursday working, 08:00-17:00 with one hour of break = 8 h.
        private static readonly bool[] SunThu = { true, true, true, true, true, false, false };
        private static readonly DateTime Sun = new DateTime(2026, 11, 1); // a Sunday

        private static List<WeekSetup> Week() => new List<WeekSetup> { PunchDays.DefaultSetup(SunThu) };

        private static PunchDays.DayContext Ctx() => new PunchDays.DayContext { CoveredFrom = Sun.AddDays(-30), LastDecidable = Sun.AddDays(60) };

        private static DayResult One(DateTime day, params string[] times) => One(day, Week(), Ctx(), times);

        private static DayResult One(DateTime day, List<WeekSetup> week, PunchDays.DayContext ctx, params string[] times)
        {
            var punches = times.Select(t => day + TimeSpan.Parse(t)).ToList();
            return PunchDays.Build(7, punches, day, day, week, ctx).Single();
        }

        [Test]
        public void ANormalDay_FirstIsArrival_LastIsDeparture_BreakDeducted()
        {
            DayResult r = One(Sun, "07:58", "12:31", "13:29", "17:02");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.Worked));
            Assert.That(r.FirstPunch, Is.EqualTo("07:58"));
            Assert.That(r.LastPunch, Is.EqualTo("17:02"));
            Assert.That(r.WorkedHours, Is.EqualTo(8.07m));
            Assert.That(r.LateMinutes, Is.EqualTo(0));
            Assert.That(r.OvertimeHours, Is.EqualTo(0m));
            Assert.That(r.Flagged, Is.False);
        }

        [Test]
        public void Late_BeyondTheTolerance_CountsFromTheToleranceOn()
        {
            Assert.That(One(Sun, "08:09", "17:00").LateMinutes, Is.EqualTo(0), "within 10 minutes");
            DayResult r = One(Sun, "08:25", "17:00");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.Late));
            // 1.71.0 — past the tolerance, lateness counts from the start time (one rule for the device and the hand). Was: Is.EqualTo(15).
            Assert.That(r.LateMinutes, Is.EqualTo(25));
        }

        [Test]
        public void LeftEarly_AndBoth()
        {
            Assert.That(One(Sun, "08:00", "16:30").Finding, Is.EqualTo(DayFinding.LeftEarly));
            Assert.That(One(Sun, "08:40", "16:30").Finding, Is.EqualTo(DayFinding.LateAndLeftEarly));
        }

        [Test]
        public void Overtime_CountsOnlyFromTheShortestBlock()
        {
            Assert.That(One(Sun, "08:00", "17:20").OvertimeHours, Is.EqualTo(0m), "20 minutes < the 30-minute block");
            DayResult r = One(Sun, "08:00", "19:00");
            Assert.That(r.OvertimeHours, Is.EqualTo(2m));
            Assert.That(r.NightHours, Is.EqualTo(0m));
            DayResult late = One(Sun, "08:00", "23:00");
            Assert.That(late.OvertimeHours, Is.EqualTo(6m));
            Assert.That(late.NightHours, Is.EqualTo(2m), "21:00-23:00 is night");
        }

        [Test]
        public void DoublePunches_WithinAMinute_AreOneEvent()
        {
            DayResult r = One(Sun, "07:59:10", "07:59:40", "17:01:00", "17:01:30");
            Assert.That(r.PunchCount, Is.EqualTo(2));
            Assert.That(r.Flagged, Is.False);
        }

        [Test]
        public void AMissingPunch_IsFlagged_AndNothingIsInvented()
        {
            DayResult r = One(Sun, "07:55");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.MissingPunch));
            Assert.That(r.Flagged, Is.True);
            Assert.That(r.LastPunch, Is.Null);
            Assert.That(r.WorkedHours, Is.EqualTo(0m), "no hour invented");
        }

        [Test]
        public void NoPunchOnAWorkingDay_IsAbsent_Flagged_ButOnlyWhereTheDeviceCanSpeak()
        {
            DayResult r = One(Sun);
            Assert.That(r.Finding, Is.EqualTo(DayFinding.Absent));
            Assert.That(r.Flagged, Is.True);

            // A cleared log: before the first day the device covers, nothing is inferred.
            var ctx = Ctx();
            ctx.CoveredFrom = Sun.AddDays(1);
            Assert.That(One(Sun, Week(), ctx).Finding, Is.EqualTo(DayFinding.NotScheduled));

            // The setting « no punch = absent » off.
            List<WeekSetup> w = Week();
            w[0].Rules.NoPunchMeansAbsent = false;
            Assert.That(One(Sun, w, Ctx()).Finding, Is.EqualTo(DayFinding.NotScheduled));
        }

        [Test]
        public void ApprovedLeave_IsNeverContradicted()
        {
            var ctx = Ctx();
            ctx.LeaveDays.Add(Sun);
            DayResult r = One(Sun, Week(), ctx, "08:00", "17:00");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.OnLeave));
            Assert.That(r.Flagged, Is.True);
            Assert.That(One(Sun, Week(), ctx).Finding, Is.EqualTo(DayFinding.OnLeave), "no punch on leave is not an absence");
        }

        [Test]
        public void RestDayAndHoliday_Punches_AreWorkedHoursForTheExistingMechanism()
        {
            DateTime fri = Sun.AddDays(5);
            DayResult r = One(fri, "09:00", "13:30");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.RestDayWorked));
            Assert.That(r.WorkedHours, Is.EqualTo(4.5m));
            Assert.That(One(fri).Finding, Is.EqualTo(DayFinding.NotScheduled), "a rest day without punch is not an absence");

            var ctx = Ctx();
            ctx.Holidays.Add(Sun);
            DayResult h = One(Sun, Week(), ctx, "08:00", "12:00");
            Assert.That(h.Finding, Is.EqualTo(DayFinding.HolidayWorked));
            Assert.That(h.WorkedHours, Is.EqualTo(4m));
            Assert.That(One(Sun, Week(), ctx).Finding, Is.EqualTo(DayFinding.NotScheduled));
        }

        [Test]
        public void ANightShift_AfterMidnight_BelongsToTheDayItStarted()
        {
            List<WeekSetup> w = Week();
            var mine = new EmployeePlan { EmployeeId = 7, Days = Enumerable.Range(0, 7).Select(i => (DayPlan)null).ToList() };
            for (int i = 0; i < 5; i++) mine.Days[i] = new DayPlan { Kind = DayKind.Full, Start = "22:00", End = "06:00", BreakMinutes = 0 };
            w[0].Employees.Add(mine);

            var punches = new List<DateTime> { Sun.AddHours(21).AddMinutes(55), Sun.AddDays(1).AddHours(6).AddMinutes(3),
                                               Sun.AddDays(1).AddHours(22), Sun.AddDays(2).AddHours(6) };
            List<DayResult> days = PunchDays.Build(7, punches, Sun, Sun.AddDays(1), w, Ctx());
            Assert.That(days[0].Date, Is.EqualTo(Sun));
            Assert.That(days[0].Finding, Is.EqualTo(DayFinding.Worked));
            Assert.That(days[0].FirstPunch, Is.EqualTo("21:55"));
            Assert.That(days[0].LastPunch, Is.EqualTo("06:03"));
            Assert.That(days[0].WorkedHours, Is.EqualTo(8.13m));
            Assert.That(days[1].Finding, Is.EqualTo(DayFinding.Worked), "Monday's shift is its own day, not Sunday's morning");
        }

        [Test]
        public void ASplitDay_DeductsTheGapBetweenTheTwoHalves()
        {
            List<WeekSetup> w = Week();
            w[0].Days[0] = new DayPlan { Kind = DayKind.Full, Start = "08:00", End = "17:00", Split = true, SplitEnd = "12:00", SplitStart = "13:00" };
            DayResult r = One(Sun, w, Ctx(), "08:00", "12:00", "13:00", "17:00");
            Assert.That(r.WorkedHours, Is.EqualTo(8m));
            Assert.That(r.OvertimeHours, Is.EqualTo(0m));
        }

        [Test]
        public void ADateRangeOverride_Ramadan_ReplacesTheWeek()
        {
            List<WeekSetup> w = Week();
            var ramadan = new PlanOverride { Label = "Ramadan", From = Sun, To = Sun.AddDays(29) };
            for (int i = 0; i < 7; i++) ramadan.Days.Add(new DayPlan { Kind = SunThu[i] ? DayKind.Full : DayKind.Rest, Start = "08:00", End = "14:00", BreakMinutes = 0 });
            w[0].Overrides.Add(ramadan);
            DayResult r = One(Sun, w, Ctx(), "08:00", "14:00");
            Assert.That(r.Finding, Is.EqualTo(DayFinding.Worked));
            Assert.That(r.EarlyMinutes, Is.EqualTo(0));
            Assert.That(One(Sun.AddDays(35), w, Ctx(), "08:00", "14:00").Finding, Is.EqualTo(DayFinding.LeftEarly), "after Ramadan the week applies again");
        }

        [Test]
        public void AVersionStarting_AfterAClosedMonth_DoesNotChangeTheDaysBefore()
        {
            List<WeekSetup> w = Week();
            WeekSetup later = PunchDays.DefaultSetup(SunThu, "07:00");
            later.EffectiveFrom = Sun.AddDays(30);
            w.Add(later);
            Assert.That(One(Sun, w, Ctx(), "08:00", "17:00").LateMinutes, Is.EqualTo(0), "the old week still rules the old days");
            Assert.That(One(Sun.AddDays(35), w, Ctx(), "08:00", "16:00").LateMinutes, Is.EqualTo(60), "the new week from its first day"); // 1.71.0 — past the tolerance, lateness counts from the start time (one rule for the device and the hand). Was: 50.
        }

        [Test]
        public void TodayAndOutOfEmployment_AreNotDecided()
        {
            var ctx = Ctx();
            ctx.LastDecidable = Sun.AddDays(-1);
            Assert.That(One(Sun, Week(), ctx, "08:00").Finding, Is.EqualTo(DayFinding.NotScheduled));
            ctx = Ctx();
            ctx.EmployedFrom = Sun.AddDays(1);
            Assert.That(One(Sun, Week(), ctx).Finding, Is.EqualTo(DayFinding.NotScheduled));
        }

        [Test]
        public void TheEmployeesOwnWeek_FromHisFile_IsRespected()
        {
            var ctx = Ctx();
            ctx.OwnWorkDays = new[] { false, true, true, true, true, true, false }; // works Mon..Fri, rests Sunday
            Assert.That(One(Sun, Week(), ctx).Finding, Is.EqualTo(DayFinding.NotScheduled), "his rest day");
            Assert.That(One(Sun.AddDays(5), Week(), ctx, "08:00", "17:00").Finding, Is.EqualTo(DayFinding.Worked), "Friday is his working day");
        }
    }
}
