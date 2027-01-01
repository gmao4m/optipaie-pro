using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>
    /// 1.71.0 — the pointage rebuild (brief « ONE SETTINGS PLACE, ONE HONEST CONNECTION STATE, AUTOMATIC SYNC,
    /// MANUAL EDITING ALWAYS ALLOWED »):
    /// <list type="bullet">
    /// <item>the settings that are not the working week (one JSON per company): automatic sync, automatic insert (OFF),
    /// one device or two, « Compter à partir du », the start time confirmed;</item>
    /// <item>the automatic sync: read, keep only the new punches, and write days only when the customer asked for it —
    /// never a day a person changed;</item>
    /// <item>the days changed by hand: found, marked, and put back to the device's value in one click when she wants.</item>
    /// </list>
    /// </summary>
    public sealed partial class TimeClockService
    {
        private static string PrefsKey(long companyId) => "timeclock.prefs." + companyId;
        private static string SyncKey(long companyId) => "timeclock.sync." + companyId;

        /// <summary>One sync at a time in this program (the device serves one client at a time anyway).</summary>
        private static readonly object SyncGate = new object();

        public PointagePrefs GetPrefs(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return Prefs(uow, companyId);
        }

        private static PointagePrefs Prefs(IUnitOfWork uow, long companyId) => LoadSetting<PointagePrefs>(uow, PrefsKey(companyId)) ?? new PointagePrefs();

        public Result SavePrefs(long companyId, PointagePrefs prefs)
        {
            Require();
            if (prefs == null) return Result.Fail("Réglages manquants. / الإعدادات ناقصة.");
            using (IUnitOfWork uow = _uowFactory.Create()) SaveSetting(uow, PrefsKey(companyId), prefs);
            Audit.Record("TimeClockSetup", companyId, AuditAction.Updated,
                "Réglages du pointage : synchronisation " + (prefs.AutoSync ? "automatique" : "manuelle")
                + ", présence " + (prefs.AutoInsert ? "automatique" : "à la demande")
                + ", mode " + prefs.Mode + ", présence " + prefs.RecordMode
                + (prefs.CountFrom.HasValue ? ", compter à partir du " + prefs.CountFrom.Value.ToString("dd/MM/yyyy", Inv) : string.Empty));
            return Result.Ok();
        }

        public DateTime? CountFrom(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return CountFrom(uow, companyId);
        }

        private static DateTime? CountFrom(IUnitOfWork uow, long companyId)
        {
            PointagePrefs prefs = Prefs(uow, companyId);
            if (prefs.CountFrom.HasValue) return prefs.CountFrom.Value.Date;
            // By default: the first day of the month TWELVE months before the first device was linked — the year of
            // history a customer imports when she links her device counts; punches from years before (a device used with another program, or a clock never set: her 2020 punches) stay stored, out of the
            // figures, one click away (« Compter à partir du »).
            DateTime? linked = uow.TimeClock.GetDevices(companyId).Where(d => !d.IsDeleted && d.CreatedAtUtc.HasValue)
                                  .Select(d => (DateTime?)d.CreatedAtUtc.Value.ToLocalTime().Date).DefaultIfEmpty(null).Min();
            return linked.HasValue ? new DateTime(linked.Value.Year, linked.Value.Month, 1).AddMonths(-12) : (DateTime?)null;
        }

        public DeviceMode ResolvedMode(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return ResolvedMode(uow, companyId);
        }

        private DeviceMode ResolvedMode(IUnitOfWork uow, long companyId) => ResolvedMode(uow, companyId, null);

        /// <summary>The same, with the punches just read (not yet kept) counted too.</summary>
        private DeviceMode ResolvedMode(IUnitOfWork uow, long companyId, IEnumerable<StoredPunch> justRead)
        {
            PointagePrefs prefs = Prefs(uow, companyId);
            if (prefs.Mode != DeviceMode.Auto) return prefs.Mode;
            // Automatic: two devices (or more) = an entry and an exit; one device = decided from the last 90 days of
            // punches — when most person-days hold a single punch, it is a device at the entrance only.
            List<ClockDevice> devices = uow.TimeClock.GetDevices(companyId).Where(d => !d.IsDeleted).ToList();
            if (devices.Count >= 2) return DeviceMode.EntryAndExit;
            DateTime to = Today().AddDays(1), from = Today().AddDays(-90);
            var seen = new HashSet<string>();
            var perDay = uow.TimeClock.GetPunches(companyId, from, to)
                .Concat((justRead ?? Enumerable.Empty<StoredPunch>()).Where(x => x.Time >= from && x.Time < to))
                .Where(x => seen.Add(x.SourceKey + "|" + (x.UserNumber ?? "").Trim() + "|" + x.Time.Ticks))
                .GroupBy(x => (x.SourceKey, Number: (x.UserNumber ?? "").Trim().ToUpperInvariant(), x.Time.Date))
                .Select(g => Events(g.Select(x => x.Time)))
                .ToList();
            if (perDay.Count < 20) return DeviceMode.EntryAndExit; // too little to say: the behaviour of 1.70.0
            int single = perDay.Count(n => n == 1);
            return single * 10 >= perDay.Count * 6 ? DeviceMode.EntryOnly : DeviceMode.EntryAndExit;
        }

        /// <summary>Punches of one person on one day, a double punch (under a minute) counted once.</summary>
        private static int Events(IEnumerable<DateTime> times)
        {
            int n = 0;
            DateTime? last = null;
            foreach (DateTime t in times.OrderBy(x => x))
            {
                if (last.HasValue && (t - last.Value).TotalSeconds < 60) continue;
                n++;
                last = t;
            }
            return n;
        }

        public TimeSpan? UsualArrival(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                DateTime to = Today().AddDays(1), from = Today().AddDays(-90);
                DateTime? cf = CountFrom(uow, companyId);
                if (cf.HasValue && cf.Value > from) from = cf.Value;
                List<TimeSpan> firsts = uow.TimeClock.GetPunches(companyId, from, to)
                    .GroupBy(x => (x.SourceKey, Number: (x.UserNumber ?? "").Trim().ToUpperInvariant(), x.Time.Date))
                    .Select(g => g.Min(x => x.Time).TimeOfDay)
                    .Where(t => t >= new TimeSpan(4, 0, 0) && t <= new TimeSpan(13, 0, 0)) // a morning arrival, not a night shift
                    .OrderBy(t => t).ToList();
                if (firsts.Count < 20) return null;
                return firsts[firsts.Count / 2];
            }
        }

        public bool[] UsualWorkDays(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                DateTime to = Today().AddDays(1), from = Today().AddDays(-91);
                DateTime? cf = CountFrom(uow, companyId);
                if (cf.HasValue && cf.Value > from && cf.Value < to.AddDays(-14)) from = cf.Value;
                var days = uow.TimeClock.GetPunches(companyId, from, to)
                    .GroupBy(x => (x.SourceKey, Number: (x.UserNumber ?? "").Trim().ToUpperInvariant(), x.Time.Date))
                    .Select(g => g.Key.Date).ToList();
                if (days.Count < 20) return null;
                var perDow = new int[7];
                foreach (DateTime d in days) perDow[(int)d.DayOfWeek]++;
                int max = perDow.Max();
                // A day where fewer than a quarter as many people punch as on the busiest day is a rest day.
                return perDow.Select(n => n * 4 >= max).ToArray();
            }
        }

        public int CountPunchesBefore(long companyId, DateTime day)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
                return uow.TimeClock.GetPunches(companyId, new DateTime(1990, 1, 1), day.Date).Count();
        }

        public bool StartConfirmed(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
                return Prefs(uow, companyId).StartConfirmed || (LoadSetting<List<WeekSetup>>(uow, SetupKey(companyId))?.Count ?? 0) > 0;
        }

        public Result SaveStart(long companyId, string start, int toleranceMinutes, bool[] workDays)
        {
            Require();
            TimeSpan? st = PunchDays.Parse(start);
            if (!st.HasValue) return Result.Fail("L'heure d'arrivée n'est pas valable (format HH:mm, par exemple 08:00). / ساعة الوصول غير صالحة (الصيغة HH:mm، مثلا 08:00).");
            if (toleranceMinutes < 0 || toleranceMinutes > 240) return Result.Fail("La tolérance doit être entre 0 et 240 minutes. / التسامح يجب أن يكون بين 0 و 240 دقيقة.");
            if (workDays != null && (workDays.Length != 7 || !workDays.Any(x => x)))
                return Result.Fail("Choisissez au moins un jour travaillé. / اختر يوم عمل واحدا على الأقل.");
            string hhmm = st.Value.ToString(@"hh\:mm", Inv);

            WeekSetup w = GetSetup(companyId, Today());
            DayPlan template = (w.Days.FirstOrDefault(d => d != null && d.Kind == DayKind.Full) ?? w.Days.FirstOrDefault(d => d != null && d.Kind != DayKind.Rest) ?? new DayPlan { Kind = DayKind.Full }).Clone();
            for (int i = 0; i < 7; i++)
            {
                DayPlan d = w.Days.Count == 7 && w.Days[i] != null ? w.Days[i] : new DayPlan { Kind = DayKind.Rest };
                if (workDays != null)
                {
                    if (!workDays[i]) d = new DayPlan { Kind = DayKind.Rest, Start = d.Start, End = d.End };
                    else if (d.Kind == DayKind.Rest) d = template.Clone();
                }
                if (d.Kind != DayKind.Rest) d = Shifted(d, st.Value);
                if (w.Days.Count == 7) w.Days[i] = d; else w.Days.Add(d);
            }
            w.Rules = w.Rules ?? new PunchRules();
            w.Rules.LateToleranceMinutes = toleranceMinutes;
            w.Confirmed = true;
            Result<DateTime> saved = SaveSetup(companyId, w);
            if (saved.IsFailure) return Result.Fail(saved.Error);

            // The screens typed by hand use the same start and tolerance (one rule for lateness, everywhere).
            if (_attendance != null)
            {
                try
                {
                    var a = _attendance.GetSettings();
                    a.StandardStart = hhmm;
                    a.LateToleranceMinutes = toleranceMinutes;
                    _attendance.SaveSettings(a);
                }
                catch (Exception) { /* the device week is saved; the manual screens keep their own until saved there */ }
            }
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                // ONE week everywhere: the days chosen here are also the company's « Calendrier de travail » (the month
                // table, its rates and the workable days read it). Only the days change; the rest of the calendar stays.
                if (workDays != null)
                {
                    CompanyWorkCalendar cal = uow.WorkCalendar.GetByCompany(companyId) ?? new CompanyWorkCalendar { CompanyId = companyId };
                    bool[] now = { cal.WorkSun, cal.WorkMon, cal.WorkTue, cal.WorkWed, cal.WorkThu, cal.WorkFri, cal.WorkSat };
                    if (!now.SequenceEqual(workDays))
                    {
                        cal.CompanyId = companyId;
                        cal.WorkSun = workDays[0]; cal.WorkMon = workDays[1]; cal.WorkTue = workDays[2]; cal.WorkWed = workDays[3];
                        cal.WorkThu = workDays[4]; cal.WorkFri = workDays[5]; cal.WorkSat = workDays[6];
                        uow.WorkCalendar.Upsert(cal);
                    }
                }
                PointagePrefs p = Prefs(uow, companyId);
                p.StartConfirmed = true;
                SaveSetting(uow, PrefsKey(companyId), p);
            }
            return Result.Ok();
        }

        /// <summary>The same day moved to a new start, its length kept (a half-day stays a half-day).</summary>
        private static DayPlan Shifted(DayPlan d, TimeSpan newStart)
        {
            DayPlan c = d.Clone();
            TimeSpan? s = PunchDays.Parse(d.Start), e = PunchDays.Parse(d.End);
            if (!s.HasValue || !e.HasValue) { c.Start = newStart.ToString(@"hh\:mm", Inv); return c; }
            TimeSpan delta = newStart - s.Value;
            c.Start = newStart.ToString(@"hh\:mm", Inv);
            c.End = Wrap(e.Value + delta).ToString(@"hh\:mm", Inv);
            if (d.Split)
            {
                TimeSpan? se = PunchDays.Parse(d.SplitEnd), ss = PunchDays.Parse(d.SplitStart);
                if (se.HasValue) c.SplitEnd = Wrap(se.Value + delta).ToString(@"hh\:mm", Inv);
                if (ss.HasValue) c.SplitStart = Wrap(ss.Value + delta).ToString(@"hh\:mm", Inv);
            }
            return c;
        }

        private static TimeSpan Wrap(TimeSpan t)
        {
            while (t < TimeSpan.Zero) t += TimeSpan.FromDays(1);
            while (t >= TimeSpan.FromDays(1)) t -= TimeSpan.FromDays(1);
            return t;
        }

        // ------------------------------------------------------------------ automatic sync

        public ClockSyncState GetSyncState(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return LoadSetting<ClockSyncState>(uow, SyncKey(companyId));
        }

        public ClockSyncState SyncNow(long companyId, CancellationToken token)
        {
            Require();
            if (!Monitor.TryEnter(SyncGate)) return GetSyncState(companyId); // a sync is already running: its result will be the state
            try
            {
                List<ClockDevice> devices = GetDevices(companyId).Where(d => !d.IsDeleted).ToList();
                if (devices.Count == 0) return null;
                ClockSyncState state = GetSyncState(companyId) ?? new ClockSyncState();
                state.LastTryUtc = DateTime.UtcNow;
                state.Devices = devices.Count;
                var good = new List<ClockReading>();
                var problems = new List<string>();
                int fresh = 0;
                foreach (ClockDevice d in devices)
                {
                    if (token.IsCancellationRequested) break;
                    ClockReading r = ReadDeviceReported(companyId, d, token);
                    if (r == null || !r.Ok)
                    {
                        problems.Add(SyncProblem(d, r));
                        continue;
                    }
                    good.Add(r);
                    fresh += KeepPunches(companyId, r);
                    try
                    {
                        using (IUnitOfWork uow = _uowFactory.Create())
                        {
                            ClockDevice now = uow.TimeClock.GetDevice(d.Id);
                            if (now != null) { now.LastReadUtc = DateTime.UtcNow; uow.TimeClock.SaveDevice(now); }
                        }
                    }
                    catch (Exception) { /* the date of the last read is advisory */ }
                    state.Model = r.Info.Model ?? d.Model;
                    state.Serial = r.Info.SerialNumber ?? d.SerialNumber;
                    state.Address = d.Address;
                    state.People = r.Users.Count;
                    state.Punches = r.Punches.Count;
                    state.Oldest = r.Punches.Count > 0 ? r.Punches.Min(x => x.Time) : (DateTime?)null;
                    state.Newest = r.Punches.Count > 0 ? r.Punches.Max(x => x.Time) : (DateTime?)null;
                }
                state.NewPunches = fresh;
                state.DaysWritten = 0;
                if (good.Count > 0)
                {
                    state.LastOkUtc = DateTime.UtcNow;
                    if (GetPrefs(companyId).AutoInsert) state.DaysWritten = AutoInsert(companyId, good);
                }
                state.Problem = problems.Count == 0 ? null : string.Join(Environment.NewLine, problems);
                using (IUnitOfWork uow = _uowFactory.Create()) SaveSetting(uow, SyncKey(companyId), state);
                return state;
            }
            catch (Exception)
            {
                // A sync never breaks the program: the next one tries again.
                return GetSyncState(companyId);
            }
            finally { Monitor.Exit(SyncGate); }
        }

        /// <summary>The plain sentence of a failed automatic read, with what to do (FR / AR).</summary>
        private static string SyncProblem(ClockDevice d, ClockReading r)
        {
            string name = string.IsNullOrWhiteSpace(d.Name) ? (d.Model ?? "la pointeuse") : d.Name;
            switch (r?.Info?.Reach ?? ClockReach.Unreachable)
            {
                case ClockReach.Busy:
                    return "« " + name + " » est occupée par un autre programme : nouvel essai dans 15 minutes, rien à faire. / « " + name + " » يستعمله برنامج آخر: محاولة جديدة بعد 15 دقيقة، لا شيء تفعله.";
                case ClockReach.NeedsCode:
                    return "« " + name + " » demande un code de communication : tapez-le dans Réglages du pointage. / « " + name + " » يطلب رمز اتصال: أدخله في إعدادات الحضور.";
                case ClockReach.TimedOut:
                    return "« " + name + " » a mis trop de temps à répondre : nouvel essai dans 15 minutes. / « " + name + " » تأخر في الرد: محاولة جديدة بعد 15 دقيقة.";
                case ClockReach.Unreachable:
                    return "« " + name + " » ne répond pas à l'adresse " + d.Address + " : vérifiez qu'elle est allumée et branchée au réseau, puis appuyez sur « Réessayer ». / « " + name + " » لا يرد على العنوان " + d.Address + ": تأكد أنه مشغّل وموصول بالشبكة، ثم اضغط « إعادة المحاولة ».";
                default:
                    return "« " + name + " » n'a pas pu être lue : appuyez sur « Réessayer », ou prenez le fichier de la clé USB. / تعذرت قراءة « " + name + " »: اضغط « إعادة المحاولة »، أو خذ الملف من مفتاح USB.";
            }
        }

        /// <summary>
        /// « Mettre automatiquement dans la présence »: the new days of the current period only. A day a person changed
        /// (any day whose record differs from what the device wrote) is never touched; a forgotten punch waits for her.
        /// </summary>
        private int AutoInsert(long companyId, List<ClockReading> good)
        {
            DateTime today = Today();
            DateTime to = today.AddDays(-1);
            DateTime from = today.Day <= 5 ? new DateTime(today.Year, today.Month, 1).AddMonths(-1) : new DateTime(today.Year, today.Month, 1);
            DateTime? cf = CountFrom(companyId);
            if (cf.HasValue && cf.Value > from) from = cf.Value;
            if (to < from) return 0;
            ClockImportPreview preview = Preview(companyId, good, from, to);
            foreach (PreviewDay d in preview.Days)
            {
                if (d.Action == DayPlanAction.Conflict) d.UseDevice = false;               // hers
                if (d.Action == DayPlanAction.ToSettle) d.Settle = SettleChoice.LeaveAsIs; // waits for a person
            }
            if (preview.ToWrite == 0) return 0;
            Result<ImportOutcome> r = Commit(preview, good);
            return r.IsSuccess ? r.Value.DaysWritten : 0;
        }

        // ------------------------------------------------------------------ the days a person changed

        public IReadOnlyList<HandDay> HandDays(long companyId, DateTime from, DateTime to)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                List<long> emps = uow.Employees.GetByCompany(companyId, true).Select(e => e.Id).ToList();
                if (emps.Count == 0) return new List<HandDay>();
                var written = uow.TimeClock.GetWrittenDays(emps, from.Date, to.Date);
                if (written.Count == 0) return new List<HandDay>();
                var records = uow.Attendance.GetByEmployeesAndDateRange(emps, from.Date, to.Date).Where(r => !r.IsDeleted)
                                 .GroupBy(r => (r.EmployeeId, r.WorkDate.Date)).ToDictionary(g => g.Key, g => g.First());
                var list = new List<HandDay>();
                foreach (WrittenDay w in written)
                {
                    if (!records.TryGetValue((w.EmployeeId, w.WorkDate.Date), out AttendanceRecord rec)) continue;
                    if (ValuesOf(rec).Fingerprint() == w.Fingerprint) continue;
                    list.Add(new HandDay { EmployeeId = w.EmployeeId, Date = w.WorkDate.Date, DeviceText = DeviceText(w.Fingerprint), ChangedAtUtc = rec.UpdatedAtUtc });
                }
                // 1.73.0: who — the journal line the attendance service writes for a hand change of a device day
                foreach (var g in list.GroupBy(h => h.EmployeeId))
                {
                    List<AuditEntry> lines = uow.Audit.GetForEntity(OptiPaie.Services.AttendanceService.HandEditEntity, g.Key).ToList();
                    if (lines.Count == 0) continue;
                    foreach (HandDay h in g)
                    {
                        string day = h.Date.ToString("dd/MM/yyyy", Inv);
                        AuditEntry last = lines.Where(a => a.Summary != null && a.Summary.StartsWith(day, StringComparison.Ordinal))
                                               .OrderByDescending(a => a.CreatedAtUtc).FirstOrDefault();
                        if (last == null) continue;
                        h.ChangedBy = last.Actor;
                        if (!h.ChangedAtUtc.HasValue || last.CreatedAtUtc > h.ChangedAtUtc.Value) h.ChangedAtUtc = last.CreatedAtUtc;
                    }
                }
                return list;
            }
        }

        /// <summary>« Présent 07:52 » from a written fingerprint (status|in|out|hours|late|ot|night).</summary>
        internal static string DeviceText(string fingerprint)
        {
            string[] f = (fingerprint ?? string.Empty).Split('|');
            if (f.Length < 5 || !int.TryParse(f[0], NumberStyles.Integer, Inv, out int st)) return string.Empty;
            var s = (AttendanceStatus)st;
            string word;
            switch (s)
            {
                case AttendanceStatus.Present: word = "Présent / حاضر"; break;
                case AttendanceStatus.Late: word = "En retard / متأخر"; break;
                case AttendanceStatus.Absent: word = "Absent / غائب"; break;
                case AttendanceStatus.HalfDay: word = "Demi-journée / نصف يوم"; break;
                case AttendanceStatus.RestWorked: word = "Repos travaillé / يوم راحة مع عمل"; break;
                default: word = s.ToString(); break;
            }
            string times = (string.IsNullOrEmpty(f[1]) ? string.Empty : " " + f[1]) + (string.IsNullOrEmpty(f[2]) ? string.Empty : "–" + f[2]);
            string late = f[4] != "0" && !string.IsNullOrEmpty(f[4]) ? " (+" + f[4] + " min)" : string.Empty;
            int slash = word.IndexOf(" / ", StringComparison.Ordinal);
            return word.Substring(0, slash) + times + late + " / " + word.Substring(slash + 3) + times + late;
        }

        public Result RevertToDevice(long companyId, long employeeId, DateTime date)
        {
            Require();
            ClockImportPreview preview = Preview(companyId, null, date.Date, date.Date);
            PreviewDay day = preview.Days.FirstOrDefault(d => d.EmployeeId == employeeId && d.Date == date.Date);
            if (day == null || day.Device == null)
                return Result.Fail("La pointeuse n'a rien pour ce jour : il reste tel que vous l'avez saisi. / ليس لدى الجهاز شيء لهذا اليوم: يبقى كما أدخلته.");
            if (day.Action == DayPlanAction.ClosedMonth)
                return Result.Fail("Ce jour est dans un mois clôturé : il ne change plus. / هذا اليوم في شهر مغلق: لا يتغير.");
            if (day.Action == DayPlanAction.Protected)
                return Result.Fail("Ce jour est un congé ou une mission : il reste tel quel. / هذا اليوم عطلة أو مهمة: يبقى كما هو.");
            if (day.Action == DayPlanAction.Nothing) return Result.Ok();
            day.UseDevice = true;
            preview.Days.RemoveAll(d => !ReferenceEquals(d, day));
            Result<ImportOutcome> r = Commit(preview, null);
            if (r.IsFailure) return Result.Fail(r.Error);
            return r.Value.DaysWritten == 1 ? Result.Ok()
                : Result.Fail("Le jour a changé entre-temps : rien n'a été modifié. / تغيّر اليوم في هذه الأثناء: لم يتغير شيء.");
        }
    }
}
