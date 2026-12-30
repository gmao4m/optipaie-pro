using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.57.0 — turns one employee's punches into working days, using the week setup.
    /// It never invents hours: a forgotten punch is a FLAGGED day for the accountant, an empty working day is
    /// a FLAGGED absence, a leave day is never contradicted, a rest day or holiday with punches becomes worked
    /// hours for the existing rest-day / holiday payment. Every rule we could not confirm is a setting
    /// (<see cref="PunchRules"/>).
    /// </summary>
    public static class PunchDays
    {
        /// <summary>The Algerian default week, built from the company's own working days (most companies change nothing).</summary>
        public static WeekSetup DefaultSetup(bool[] workDaysSunToSat, string start = "08:00", decimal standardHours = 8m)
        {
            var setup = new WeekSetup();
            TimeSpan s = Parse(start) ?? new TimeSpan(8, 0, 0);
            TimeSpan e = s + TimeSpan.FromHours((double)standardHours) + TimeSpan.FromMinutes(60);
            for (int i = 0; i < 7; i++)
            {
                bool work = workDaysSunToSat != null && workDaysSunToSat.Length == 7 ? workDaysSunToSat[i] : (i <= 4);
                setup.Days.Add(new DayPlan
                {
                    Kind = work ? DayKind.Full : DayKind.Rest,
                    Start = Hhmm(s),
                    End = Hhmm(e),
                    BreakMinutes = 60
                });
            }
            return setup;
        }

        /// <summary>The setup version that applies on <paramref name="date"/> (newest EffectiveFrom not after it).</summary>
        public static WeekSetup VersionFor(IEnumerable<WeekSetup> versions, DateTime date)
        {
            return (versions ?? Enumerable.Empty<WeekSetup>())
                .Where(v => v.EffectiveFrom.Date <= date.Date)
                .OrderByDescending(v => v.EffectiveFrom)
                .FirstOrDefault();
        }

        /// <summary>The plan of one day for one employee: his own exception first, then a date-range override, then the week.</summary>
        public static DayPlan PlanFor(WeekSetup setup, long employeeId, DateTime date, bool[] ownWorkDays = null)
        {
            int dow = (int)date.DayOfWeek; // 0 = Sunday
            EmployeePlan mine = setup.Employees?.FirstOrDefault(x => x.EmployeeId == employeeId);
            if (mine != null && mine.Days != null && mine.Days.Count == 7 && mine.Days[dow] != null) return mine.Days[dow];

            PlanOverride o = setup.Overrides?.FirstOrDefault(x => x.From.Date <= date.Date && date.Date <= x.To.Date && x.Days != null && x.Days.Count == 7);
            DayPlan basePlan = o != null ? o.Days[dow] : (setup.Days.Count == 7 ? setup.Days[dow] : new DayPlan { Kind = DayKind.Rest });

            // An employee with his own weekly pattern in his file (1.43.0 « Employee.WorksOn »).
            if (ownWorkDays != null && ownWorkDays.Length == 7)
            {
                if (!ownWorkDays[dow]) return new DayPlan { Kind = DayKind.Rest };
                if (basePlan.Kind == DayKind.Rest)
                {
                    DayPlan anyWorking = (o != null ? o.Days : setup.Days).FirstOrDefault(d => d != null && d.Kind == DayKind.Full);
                    return anyWorking != null ? anyWorking.Clone() : new DayPlan { Kind = DayKind.Full };
                }
            }
            return basePlan;
        }

        /// <summary>What we know about the days, per date (holiday, approved leave, out of employment, not covered by the device).</summary>
        public sealed class DayContext
        {
            public ISet<DateTime> Holidays { get; set; } = new HashSet<DateTime>();
            public ISet<DateTime> LeaveDays { get; set; } = new HashSet<DateTime>();
            public DateTime? EmployedFrom { get; set; }
            public DateTime? EmployedTo { get; set; }
            /// <summary>The first day the device (or our own record of its punches) can speak for; before it, nothing is inferred.</summary>
            public DateTime? CoveredFrom { get; set; }
            /// <summary>
            /// Days after <see cref="CoveredFrom"/> that no reading ever held: the device's log was emptied (by another
            /// program) between two of our readings, or the door was not read again. A day in here with no punch is NOT
            /// an absence — nobody can tell.
            /// </summary>
            public ISet<DateTime> NotCovered { get; set; }
            /// <summary>The last day that may be decided (yesterday by default: today is still in progress).</summary>
            public DateTime LastDecidable { get; set; } = DateTime.Today.AddDays(-1);
            public bool[] OwnWorkDays { get; set; }
            /// <summary>1.71.0 — « Compter à partir du »: before this day nothing is decided (old punches stay stored, out of the figures).</summary>
            public DateTime? CountFrom { get; set; }
        }

        /// <summary>
        /// Every day of [from, to] for one employee. <paramref name="punches"/> may include punches just outside
        /// the range (a night shift that ends the next morning).
        /// </summary>
        public static List<DayResult> Build(long employeeId, IEnumerable<DateTime> punches, DateTime from, DateTime to,
                                            IList<WeekSetup> versions, DayContext ctx)
        {
            ctx = ctx ?? new DayContext();
            var results = new List<DayResult>();
            if (versions == null || versions.Count == 0) return results;
            PunchRules firstRules = (VersionFor(versions, from) ?? versions[0]).Rules ?? new PunchRules();

            // One event per double punch.
            var sorted = new List<DateTime>();
            foreach (DateTime p in (punches ?? Enumerable.Empty<DateTime>()).OrderBy(x => x))
            {
                if (sorted.Count > 0 && (p - sorted[sorted.Count - 1]).TotalSeconds < firstRules.DoublePunchSeconds) continue;
                sorted.Add(p);
            }
            var claimed = new bool[sorted.Count];

            for (DateTime day = from.Date.AddDays(-1); day <= to.Date; day = day.AddDays(1))
            {
                WeekSetup setup = VersionFor(versions, day) ?? versions.OrderBy(v => v.EffectiveFrom).First();
                PunchRules rules = setup.Rules ?? new PunchRules();
                DayPlan plan = PlanFor(setup, employeeId, day, ctx.OwnWorkDays);

                TimeSpan start = Parse(plan.Start) ?? new TimeSpan(8, 0, 0);
                TimeSpan end = Parse(plan.End) ?? new TimeSpan(17, 0, 0);
                bool overnight = plan.Kind != DayKind.Rest && end <= start;
                DateTime winFrom, winTo;
                if (overnight)
                {
                    winFrom = day + start - TimeSpan.FromHours(3);
                    winTo = day.AddDays(1) + end + TimeSpan.FromHours(rules.ShiftGraceHours);
                }
                else
                {
                    winFrom = day;
                    winTo = day.AddDays(1);
                }

                var mine = new List<DateTime>();
                for (int i = 0; i < sorted.Count; i++)
                {
                    if (claimed[i] || sorted[i] < winFrom || sorted[i] >= winTo) continue;
                    claimed[i] = true;
                    mine.Add(sorted[i]);
                }
                if (day < from.Date) continue; // the day before only claims its night shift's morning punches
                results.Add(Decide(employeeId, day, plan, start, end, overnight, mine, rules, ctx));
            }
            return results;
        }

        private static DayResult Decide(long employeeId, DateTime day, DayPlan plan, TimeSpan start, TimeSpan end, bool overnight,
                                        List<DateTime> p, PunchRules rules, DayContext ctx)
        {
            var r = new DayResult { EmployeeId = employeeId, Date = day, PunchCount = p.Count };
            if (p.Count > 0) r.FirstPunch = p[0].ToString("HH:mm", CultureInfo.InvariantCulture);
            if (p.Count > 1) r.LastPunch = p[p.Count - 1].ToString("HH:mm", CultureInfo.InvariantCulture);

            bool employed = (!ctx.EmployedFrom.HasValue || day >= ctx.EmployedFrom.Value.Date) && (!ctx.EmployedTo.HasValue || day <= ctx.EmployedTo.Value.Date);
            bool decidable = day <= ctx.LastDecidable.Date;
            bool covered = ctx.CoveredFrom.HasValue && day >= ctx.CoveredFrom.Value.Date
                           && (ctx.NotCovered == null || !ctx.NotCovered.Contains(day));
            bool holiday = ctx.Holidays != null && ctx.Holidays.Contains(day);
            bool leave = ctx.LeaveDays != null && ctx.LeaveDays.Contains(day);

            bool counted = !ctx.CountFrom.HasValue || day >= ctx.CountFrom.Value.Date;
            if (!employed || !decidable || !counted)
            {
                r.Finding = DayFinding.NotScheduled;
                return r;
            }
            if (leave)
            {
                // The device must NOT contradict an approved leave or sickness.
                r.Finding = DayFinding.OnLeave;
                if (p.Count > 0) { r.Flagged = true; r.Note = Notes.PunchesOnLeave; }
                return r;
            }

            bool working = plan.Kind != DayKind.Rest && !holiday;
            if (p.Count == 0)
            {
                if (working && covered && rules.NoPunchMeansAbsent)
                {
                    r.Finding = DayFinding.Absent;
                    r.Flagged = true;
                    r.Note = Notes.NoPunch;
                }
                else r.Finding = DayFinding.NotScheduled;
                return r;
            }
            if (rules.EntryOnly)
                return EntryOnlyDay(r, day, plan, start, end, overnight, p, rules, working, holiday);
            if (p.Count == 1)
            {
                r.Finding = DayFinding.MissingPunch;
                r.Flagged = true;
                r.Note = Notes.MissingPunch;
                return r;
            }

            DateTime first = p[0], last = p[p.Count - 1];
            if (!working)
            {
                r.Finding = holiday ? DayFinding.HolidayWorked : DayFinding.RestDayWorked;
                r.WorkedHours = Hours((last - first).TotalMinutes);
                if (p.Count % 2 == 1) { r.Flagged = true; r.Note = Notes.OddPunches; }
                return r;
            }

            DateTime sStart = day + start;
            DateTime sEnd = overnight ? day.AddDays(1) + end : day + end;
            (DateTime bs, DateTime be) = BreakOf(plan, day, sStart, sEnd);
            double breakLen = (be - bs).TotalMinutes;
            double scheduled = (sEnd - sStart).TotalMinutes - breakLen;
            double worked = (last - first).TotalMinutes - Overlap(first, last, bs, be);
            r.WorkedHours = Hours(worked);

            r.LateMinutes = LateMinutes(first, sStart, rules);
            double earlyBy = (sEnd - last).TotalMinutes - rules.EarlyToleranceMinutes;
            r.EarlyMinutes = earlyBy > 0 ? (int)Math.Ceiling(earlyBy) : 0;

            double extra = worked - scheduled;
            if (extra >= rules.MinOvertimeMinutes && extra > 0)
            {
                r.OvertimeHours = Hours(extra);
                // Night part of the overtime: the time after the scheduled end that falls in the night window.
                DateTime otFrom = last > sEnd ? (first > sEnd ? first : sEnd) : last;
                double night = NightMinutes(otFrom, last, rules);
                r.NightHours = Math.Min(r.OvertimeHours, Hours(night));
            }

            r.Finding = r.LateMinutes > 0 && r.EarlyMinutes > 0 ? DayFinding.LateAndLeftEarly
                      : r.LateMinutes > 0 ? DayFinding.Late
                      : r.EarlyMinutes > 0 ? DayFinding.LeftEarly
                      : DayFinding.Worked;
            if (p.Count % 2 == 1) { r.Flagged = true; r.Note = Notes.OddPunches; }
            return r;
        }

        /// <summary>
        /// 1.71.0 — late only past the tolerance, and then counted from the start time: start 08:00, tolerance 15 min →
        /// 08:14 is on time, 08:40 is 40 min late. (Until 1.70.0 the tolerance was taken off: 08:40 gave 30 min.)
        /// </summary>
        public static int LateMinutes(DateTime arrival, DateTime scheduledStart, PunchRules rules)
        {
            double lateBy = (arrival - scheduledStart).TotalMinutes;
            return lateBy > (rules?.LateToleranceMinutes ?? 0) ? (int)Math.Ceiling(lateBy) : 0;
        }

        /// <summary>
        /// 1.71.0 — one device at the entrance: a punch means present, the first punch is the arrival, no exit is asked
        /// for, the worked hours are the planned day's, overtime is never invented (typed by hand). A punch on a rest
        /// day or a holiday is not turned into paid hours: it waits for a person (one click), like a forgotten punch.
        /// </summary>
        private static DayResult EntryOnlyDay(DayResult r, DateTime day, DayPlan plan, TimeSpan start, TimeSpan end, bool overnight,
                                              List<DateTime> p, PunchRules rules, bool working, bool holiday)
        {
            r.LastPunch = null;
            if (!working)
            {
                r.Finding = DayFinding.MissingPunch;
                r.Flagged = true;
                r.Note = Notes.EntryOnlyRestDay;
                return r;
            }
            DateTime sStart = day + start;
            DateTime sEnd = overnight ? day.AddDays(1) + end : day + end;
            (DateTime bs, DateTime be) = BreakOf(plan, day, sStart, sEnd);
            r.WorkedHours = Hours((sEnd - sStart).TotalMinutes - (be - bs).TotalMinutes);
            r.LateMinutes = LateMinutes(p[0], sStart, rules);
            r.Finding = r.LateMinutes > 0 ? DayFinding.Late : DayFinding.Worked;
            return r;
        }

        private static (DateTime, DateTime) BreakOf(DayPlan plan, DateTime day, DateTime sStart, DateTime sEnd)
        {
            if (plan.Split)
            {
                TimeSpan? a = Parse(plan.SplitEnd), b = Parse(plan.SplitStart);
                if (a.HasValue && b.HasValue && b.Value > a.Value)
                {
                    DateTime bs = day + a.Value, be = day + b.Value;
                    if (bs < sStart) { bs = bs.AddDays(1); be = be.AddDays(1); }
                    return (bs, be);
                }
            }
            if (plan.BreakMinutes > 0)
            {
                DateTime mid = sStart + TimeSpan.FromTicks((sEnd - sStart).Ticks / 2);
                DateTime bs = mid - TimeSpan.FromMinutes(plan.BreakMinutes / 2.0);
                return (bs, bs + TimeSpan.FromMinutes(plan.BreakMinutes));
            }
            return (sStart, sStart);
        }

        private static double Overlap(DateTime a1, DateTime a2, DateTime b1, DateTime b2)
        {
            DateTime s = a1 > b1 ? a1 : b1, e = a2 < b2 ? a2 : b2;
            return e > s ? (e - s).TotalMinutes : 0;
        }

        private static double NightMinutes(DateTime from, DateTime to, PunchRules rules)
        {
            if (to <= from) return 0;
            TimeSpan ns = Parse(rules.NightStart) ?? new TimeSpan(21, 0, 0);
            TimeSpan ne = Parse(rules.NightEnd) ?? new TimeSpan(5, 0, 0);
            double total = 0;
            for (DateTime d = from.Date.AddDays(-1); d <= to.Date; d = d.AddDays(1))
            {
                DateTime s = d + ns;
                DateTime e = ne <= ns ? d.AddDays(1) + ne : d + ne;
                total += Overlap(from, to, s, e);
            }
            return total;
        }

        private static decimal Hours(double minutes) =>
            minutes <= 0 ? 0m : Math.Round((decimal)minutes / 60m, 2, MidpointRounding.AwayFromZero);

        public static TimeSpan? Parse(string hhmm)
        {
            if (string.IsNullOrWhiteSpace(hhmm)) return null;
            TimeSpan t;
            return TimeSpan.TryParseExact(hhmm.Trim(), new[] { @"h\:mm", @"hh\:mm" }, CultureInfo.InvariantCulture, out t) && t < TimeSpan.FromDays(1) ? (TimeSpan?)t : null;
        }

        public static string Hhmm(TimeSpan t) => new DateTime(2000, 1, 1).Add(t).ToString("HH:mm", CultureInfo.InvariantCulture);

        /// <summary>Plain notes (FR / AR) shown beside flagged days.</summary>
        public static class Notes
        {
            public const string MissingPunch = "Pointage manquant (oubli d'entrée ou de sortie) : aucune heure n'a été inventée. À régler en un clic. / بصمة ناقصة (نسيان دخول أو خروج): لم نخترع أي ساعة. تُسوّى بنقرة.";
            public const string NoPunch = "Aucun pointage ce jour de travail : compté absent. Vérifiez. / لا توجد أي بصمة في يوم عمل: يُحسب غائبا. تحقّق.";
            public const string PunchesOnLeave = "Des pointages existent un jour de congé approuvé : le congé est gardé, les pointages sont ignorés. / توجد بصمات في يوم عطلة معتمدة: نحتفظ بالعطلة ونتجاهل البصمات.";
            public const string EntryOnlyRestDay = "Pointage un jour de repos ou férié (pointeuse d'entrée seule) : les heures ne sont pas connues, rien n'est inventé. À saisir à la main. / بصمة في يوم راحة أو عطلة (جهاز دخول فقط): الساعات غير معروفة، لا نخترع شيئا. تُدخل يدويا.";
            public const string OddPunches = "Nombre impair de pointages : première = arrivée, dernière = départ. Vérifiez. / عدد فردي من البصمات: الأولى دخول والأخيرة خروج. تحقّق.";
        }
    }
}
