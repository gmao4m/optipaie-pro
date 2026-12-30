using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Core.TimeClock;
using OptiPaie.Services.ImportExport;

namespace OptiPaie.Services.TimeClock
{
    /// <summary>1.57.0 — the fingerprint-clock feature behind the one « Lier une pointeuse » button.</summary>
    public interface ITimeClockService
    {
        // devices
        IReadOnlyList<ClockDevice> GetDevices(long companyId);
        List<ClockInfo> Search(long companyId, CancellationToken token = default(CancellationToken));
        ClockInfo Probe(string address, int port, int commKey);
        Result<long> LinkDevice(long companyId, ClockInfo info, int commKey, string name);
        Result RemoveDevice(long deviceId);
        ClockReading ReadDevice(ClockDevice device);
        Result SetDeviceClock(ClockDevice device);

        // 1.58.0 — the same, bounded by a hard time limit, never throwing, each with its technical report
        SearchOutcome SearchReported(long companyId, CancellationToken token);
        ClockReading ProbeReported(long companyId, string address, int port, int commKey, CancellationToken token);
        ClockReading ReadDeviceReported(long companyId, ClockDevice device, CancellationToken token);
        ClockCallOutcome SetDeviceClockReported(long companyId, ClockDevice device, CancellationToken token);
        ClockFiles.Result ReadFileReported(long companyId, string path);

        // files
        ClockFiles.Result ReadFile(long companyId, string path);
        ClockFiles.Result ApplyFileMapping(long companyId, ClockFiles.Result file, IReadOnlyDictionary<string, int> mapping);

        // matching
        MatchReport Match(long companyId, IEnumerable<ClockReading> readings);
        Result Confirm(long companyId, string sourceKey, ClockUser user, long employeeId);
        Result Ignore(long companyId, string sourceKey, ClockUser user);
        Result Forget(long companyId, string sourceKey, string userNumber);
        /// <summary>« Ce n'est pas lui »: this device user is never linked to that employee by itself again.</summary>
        Result Reject(long companyId, string sourceKey, ClockUser user, long employeeId);

        // week
        List<WeekSetup> GetSetupVersions(long companyId);
        WeekSetup GetSetup(long companyId, DateTime date);
        DateTime FirstOpenDay(long companyId);
        Result<DateTime> SaveSetup(long companyId, WeekSetup setup);

        // import
        /// <summary>1.70.0 — every punch read is kept at once, untouched, in our own record (the same punch twice is kept once).
        /// Returns how many were new.</summary>
        int KeepPunches(long companyId, ClockReading reading);
        bool HasImportedBefore(long companyId);
        ClockImportPreview Preview(long companyId, IEnumerable<ClockReading> readings, DateTime from, DateTime to);
        Result<ImportOutcome> Commit(ClockImportPreview preview, IEnumerable<ClockReading> readings);

        // 1.70.0 — see everything
        /// <summary>Everything the devices gave us, one row per person (or unknown number) and day. <paramref name="from"/> and
        /// <paramref name="to"/> null = all of it. Never filters a punch out.</summary>
        ClockHistory History(long companyId, IEnumerable<ClockReading> readings, DateTime? from, DateTime? to);
        /// <summary>The correction added to a device's times (minutes), for a device whose clock is known to be wrong.</summary>
        int GetClockShift(long companyId, string sourceKey);
        Result SetClockShift(long companyId, string sourceKey, int minutes);
        /// <summary>The « Rapport de diagnostic »: counts and device numbers only, never a name or an identity number.</summary>
        string Diagnostic(long companyId, IEnumerable<ClockReading> readings, ClockImportPreview insertPreview, string lastProblem, DeviceReport lastReport, string programVersion);

        // 1.71.0 — one settings place, automatic sync, the human is always right
        PointagePrefs GetPrefs(long companyId);
        Result SavePrefs(long companyId, PointagePrefs prefs);
        /// <summary>The day the figures start from (« Compter à partir du »): the saved one, else the first day of the month the first device was linked.</summary>
        DateTime? CountFrom(long companyId);
        /// <summary>The device mode in force (« Automatique » resolved from the punches).</summary>
        DeviceMode ResolvedMode(long companyId);
        /// <summary>Usual arrival time seen in the punches (median first punch of the day), for the start-time suggestion; null when too few.</summary>
        TimeSpan? UsualArrival(long companyId);
        /// <summary>Reads every linked device now (bounded, never throws), keeps the new punches, and — only if
        /// « Mettre automatiquement dans la présence » is on — writes the new days, never a day changed by hand.</summary>
        ClockSyncState SyncNow(long companyId, CancellationToken token);
        ClockSyncState GetSyncState(long companyId);
        /// <summary>Days the device wrote and a person changed afterwards.</summary>
        IReadOnlyList<HandDay> HandDays(long companyId, DateTime from, DateTime to);
        /// <summary>« Reprendre la valeur de la pointeuse » for one day changed by hand.</summary>
        Result RevertToDevice(long companyId, long employeeId, DateTime date);
        /// <summary>The working days seen in the punches (Sunday first), null when too few to say.</summary>
        bool[] UsualWorkDays(long companyId);
        /// <summary>Punches kept from before a day (stored, out of the figures).</summary>
        int CountPunchesBefore(long companyId, DateTime day);
        /// <summary>The start time and the week were confirmed by the customer (until then they are the defaults, said on screen).</summary>
        bool StartConfirmed(long companyId);
        /// <summary>« Réglages du pointage »: one start time and one tolerance for the device AND the screens typed by hand,
        /// optionally the working days; marks them confirmed.</summary>
        Result SaveStart(long companyId, string start, int toleranceMinutes, bool[] workDays);
    }

    public sealed partial class TimeClockService : ITimeClockService
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        private const string TagNote = "[Pointeuse]";

        private readonly IUnitOfWorkFactory _uowFactory;
        private readonly IMonthCloseService _monthClose;
        private readonly IAttendanceService _attendance;
        private readonly IAccessContext _access;

        public TimeClockService(IUnitOfWorkFactory unitOfWorkFactory, IMonthCloseService monthClose = null,
                                IAttendanceService attendance = null, IAccessContext access = null)
        {
            _uowFactory = unitOfWorkFactory ?? throw new ArgumentNullException(nameof(unitOfWorkFactory));
            _monthClose = monthClose;
            _attendance = attendance;
            _access = access;
        }

        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        /// <summary>« Today » (tests move it). The import never decides today: it is still in progress.</summary>
        public Func<DateTime> Today { get; set; } = () => DateTime.Today;

        /// <summary>Tests: search only the linked addresses (127.0.0.1), not the PC's networks.</summary>
        public bool SearchOnlyKnown { get; set; }

        /// <summary>Tests: the simulator listens on its own port.</summary>
        public int SearchPort { get; set; } = 4370;

        /// <summary>1.58.0 — where every technical report is kept on this PC (tests use a temporary folder).</summary>
        public DeviceReportStore ReportStore { get; set; } = new DeviceReportStore();

        /// <summary>1.58.0 — the hard limits: past them the attempt is abandoned cleanly, whatever the device does.</summary>
        public int HardLimitSearchMs { get; set; } = 60000;
        public int HardLimitProbeMs { get; set; } = 35000;
        public int HardLimitReadMs { get; set; } = 150000;
        public int HardLimitClockMs { get; set; } = 20000;

        /// <summary>1.58.0 — the most time the first attempt (every variant in turn) may take.</summary>
        public int VariantBudgetMs { get; set; } = 30000;

        /// <summary>1.58.0 — how long one answer is waited for.</summary>
        public int AnswerTimeoutMs { get; set; } = 2500;

        private void Require() => AccessPolicy.Require(_access, Permission.ManageAttendance);

        // ================================================================== devices

        public IReadOnlyList<ClockDevice> GetDevices(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return uow.TimeClock.GetDevices(companyId);
        }

        public List<ClockInfo> Search(long companyId, CancellationToken token = default(CancellationToken))
        {
            Require();
            IReadOnlyList<ClockDevice> known = GetDevices(companyId);
            var o = new ClockDiscovery.Options { OnlyKnown = SearchOnlyKnown, Port = SearchPort };
            o.Known.AddRange(known.Select(d => d.Address).Where(a => !string.IsNullOrWhiteSpace(a)));
            o.CommKeyFor = a => known.FirstOrDefault(d => d.Address == a)?.CommKey ?? 0;
            return ClockDiscovery.Search(o, token);
        }

        public ClockInfo Probe(string address, int port, int commKey)
        {
            Require();
            address = (address ?? string.Empty).Trim();
            ClockReading r = ZkClock.ReadAll(address, port, commKey, false, withUsers: false, withPunches: false);
            if (r.Info.Reach == ClockReach.Unreachable)
            {
                ClockReading u = ZkClock.ReadAll(address, port, commKey, true, withUsers: false, withPunches: false, timeoutMs: 2000);
                if (u.Info.Reach != ClockReach.Unreachable) { u.Info.Udp = true; r = u; }
            }
            r.Info.Address = address;
            r.Info.Port = port;
            return r.Info;
        }

        public Result<long> LinkDevice(long companyId, ClockInfo info, int commKey, string name)
        {
            Require();
            if (info == null || string.IsNullOrWhiteSpace(info.Address))
                return Result.Fail<long>("Adresse manquante. / العنوان ناقص.");
            string key = !string.IsNullOrWhiteSpace(info.SerialNumber) ? "sn:" + info.SerialNumber.Trim() : "ip:" + info.Address.Trim();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                // The same device again (moved to another address): updated, never doubled.
                ClockDevice d = uow.TimeClock.GetDevices(companyId).FirstOrDefault(x => x.SourceKey == key)
                                ?? new ClockDevice { CompanyId = companyId, SourceKey = key };
                d.Address = info.Address.Trim();
                d.Port = info.Port > 0 ? info.Port : 4370;
                d.Udp = info.Udp;
                d.CommKey = commKey;
                d.SerialNumber = info.SerialNumber ?? d.SerialNumber;
                d.Model = info.Model ?? d.Model;
                d.Name = string.IsNullOrWhiteSpace(name) ? (d.Name ?? info.Model) : name.Trim();
                long id = uow.TimeClock.SaveDevice(d);
                Audit.Record("TimeClockDevice", id, AuditAction.Created, "Pointeuse liée : " + d.Display);
                return Result.Ok(id);
            }
        }

        public Result RemoveDevice(long deviceId)
        {
            Require();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                ClockDevice d = uow.TimeClock.GetDevice(deviceId);
                if (d == null) return Result.Ok();
                uow.TimeClock.DeleteDevice(deviceId);
                Audit.Record("TimeClockDevice", deviceId, AuditAction.Deleted, "Pointeuse retirée : " + d.Display);
                return Result.Ok();
            }
        }

        /// <summary>Connect for a second, read users and punches, let go. Never throws.</summary>
        public ClockReading ReadDevice(ClockDevice device)
        {
            Require();
            ClockReading r = ZkClock.ReadAll(device.Address, device.Port, device.CommKey, device.Udp);
            // Another device answering at this address: nothing is read from it.
            if (r.Info.Reach == ClockReach.Ok && !string.IsNullOrWhiteSpace(device.SerialNumber) && !string.IsNullOrWhiteSpace(r.Info.SerialNumber)
                && !string.Equals(device.SerialNumber.Trim(), r.Info.SerialNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var other = new ClockReading { Info = r.Info, SourceKey = device.SourceKey };
                other.Problem = "Un autre appareil répond à cette adresse (numéro de série différent). Rien n'a été lu : vérifiez l'adresse. / جهاز آخر يرد على هذا العنوان (رقم تسلسلي مختلف). لم نقرأ شيئا: تحقق من العنوان.";
                return other;
            }
            r.SourceKey = device.SourceKey;
            return r;
        }

        public Result SetDeviceClock(ClockDevice device)
        {
            Require();
            using (var c = new ZkClock(device.Address, device.Port, device.CommKey, device.Udp))
            {
                if (c.Connect(out string problem) != ClockReach.Ok) return Result.Fail(problem);
                bool ok = c.SetClock(DateTime.Now, customerPressedTheButton: true);
                if (!ok) return Result.Fail(ZkClock.Plain.Strange);
            }
            Audit.Record("TimeClockDevice", device.Id, AuditAction.Updated, "Horloge de la pointeuse mise à l'heure (bouton) : " + device.Display);
            return Result.Ok();
        }

        // ================================================================== 1.58.0 — bounded, reported attempts

        private static string VariantKey(long companyId) => "timeclock.variant." + companyId;

        private Dictionary<string, string> Variants(long companyId)
            => Load<Dictionary<string, string>>(VariantKey(companyId)) ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The variant that worked last time for this device (by its key, then by its address).</summary>
        private static ClockVariants.Variant RememberedIn(Dictionary<string, string> map, string sourceKey, string address)
        {
            if (map == null) return null;
            if (sourceKey != null && map.TryGetValue(sourceKey, out string id)) return ClockVariants.Find(id);
            if (address != null && map.TryGetValue("ip:" + address.Trim(), out id)) return ClockVariants.Find(id);
            return null;
        }

        private void Remember(long companyId, ClockVariants.Variant v, params string[] keys)
        {
            if (v == null) return;
            try
            {
                Dictionary<string, string> map = Variants(companyId);
                bool changed = false;
                foreach (string k in keys.Where(k => !string.IsNullOrWhiteSpace(k)))
                {
                    if (map.TryGetValue(k, out string old) && old == v.Id) continue;
                    map[k] = v.Id;
                    changed = true;
                }
                if (changed) Save(VariantKey(companyId), map);
            }
            catch (Exception)
            {
                // Remembering is a convenience: never a reason to fail.
            }
        }

        /// <summary>
        /// Runs device work on its own thread under a HARD time limit. Past it the work is cancelled (its lines are
        /// closed) and abandoned; the caller gets <paramref name="onTimeout"/>. Nothing ever escapes.
        /// </summary>
        private static T Bounded<T>(Func<CancellationToken, T> work, int hardMs, CancellationToken outer, Func<T> onTimeout, Func<Exception, T> onError, Action<Task> afterTimeout = null)
        {
            var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
            Task<T> task;
            try
            {
                task = Task.Factory.StartNew(() => work(cts.Token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                task.ContinueWith(t => { var _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex)
            {
                return onError(ex);
            }
            bool done;
            try { done = task.Wait(Math.Max(1000, hardMs), outer); }
            catch (OperationCanceledException) { done = false; }
            catch (AggregateException) { done = true; }
            if (!done)
            {
                try { cts.Cancel(); } catch (Exception) { }
                // A short grace so the abandoned work stops writing into the report before it is read.
                try { task.Wait(1500); } catch (Exception) { }
                afterTimeout?.Invoke(task);
                return onTimeout();
            }
            if (task.IsFaulted) return onError(task.Exception?.GetBaseException());
            return task.Result;
        }

        /// <summary>Names the report must never contain: every name the device gave and every employee's name (used only to mask).</summary>
        private List<string> ScrubList(long companyId, IEnumerable<ClockReading> readings)
        {
            var names = new List<string>();
            foreach (ClockReading r in readings ?? Enumerable.Empty<ClockReading>())
            {
                if (r == null) continue;
                names.AddRange(r.Users.Select(u => u.Name));
            }
            try
            {
                using (IUnitOfWork uow = _uowFactory.Create())
                {
                    foreach (Employee e in uow.Employees.GetByCompany(companyId, includeInactive: true))
                    {
                        names.Add(e.LastNameFr);
                        names.Add(e.FirstNameFr);
                        names.Add(e.LastNameAr);
                        names.Add(e.FirstNameAr);
                    }
                    Company c = uow.Companies.GetById(companyId);
                    if (c != null) { names.Add(c.NameFr); names.Add(c.NameAr); names.Add(c.ManagerName); }
                }
            }
            catch (Exception) { }
            return names.Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        }

        /// <summary>Closes the report: total time, text (cleaned and scrubbed), saved on this PC. Never throws.</summary>
        private void Close(long companyId, DeviceReport report, Stopwatch sw, IEnumerable<ClockReading> readings)
        {
            try
            {
                report.TotalMs = sw.ElapsedMilliseconds;
                report.Errors = report.Errors.Select(DeviceReports.Clean).ToList();
                report.SavedText = DeviceReports.ToText(report, ScrubList(companyId, readings));
                report.SavedPath = ReportStore?.Save(report, report.SavedText);
            }
            catch (Exception ex)
            {
                report.SavedText = report.SavedText ?? "{ \"kind\": \"" + report.Kind + "\", \"error\": \"" + ex.GetType().Name + "\" }";
            }
        }

        private static ClockReading Abandoned(string address, int port, string problem, ClockReach reach)
        {
            var r = new ClockReading { Problem = problem, SourceKey = "ip:" + address };
            r.Info.Address = address;
            r.Info.Port = port;
            r.Info.Reach = reach;
            return r;
        }

        public SearchOutcome SearchReported(long companyId, CancellationToken token)
        {
            Require();
            var sw = Stopwatch.StartNew();
            var report = DeviceReports.New("search");
            var outcome = new SearchOutcome { Report = report };
            IReadOnlyList<ClockDevice> known = GetDevices(companyId);
            Dictionary<string, string> map = Variants(companyId);
            outcome.Found = Bounded(t =>
                {
                    var o = new ClockDiscovery.Options { OnlyKnown = SearchOnlyKnown, Port = SearchPort, Report = report, BudgetMs = Math.Max(5000, HardLimitSearchMs - 15000) };
                    o.Known.AddRange(known.Select(d => d.Address).Where(a => !string.IsNullOrWhiteSpace(a)));
                    o.CommKeyFor = a => known.FirstOrDefault(d => d.Address == a)?.CommKey ?? 0;
                    o.RememberedFor = a => RememberedIn(map, known.FirstOrDefault(d => d.Address == a)?.SourceKey, a);
                    return ClockDiscovery.Search(o, t);
                },
                HardLimitSearchMs, token,
                () =>
                {
                    report.Errors.Add("search: hard limit " + HardLimitSearchMs + " ms reached" + (token.IsCancellationRequested ? " (window closed)" : string.Empty) + ", abandoned");
                    outcome.Problem = token.IsCancellationRequested ? null : ZkClock.Plain.TimedOut;
                    return new List<ClockInfo>();
                },
                ex =>
                {
                    report.Errors.Add(DeviceReports.Error("search", ex));
                    return new List<ClockInfo>();
                }) ?? new List<ClockInfo>();
            report.DevicesFound = outcome.Found.Count;
            report.Worked = outcome.Found.Count > 0;
            report.Outcome = token.IsCancellationRequested ? "cancelled" : outcome.Found.Count > 0 ? "found" : outcome.Problem != null ? "timed_out" : "nothing_found";
            if (outcome.Found.Count == 1)
            {
                ClockInfo i = outcome.Found[0];
                report.Address = i.Address; report.Port = i.Port; report.Model = i.Model; report.Firmware = i.Firmware; report.Serial = i.SerialNumber;
                report.UsersOnDevice = i.UserCount; report.PunchesOnDevice = i.PunchCount; report.ClockOffsetMinutes = i.ClockOffsetMinutes;
            }
            foreach (ClockInfo i in outcome.Found)
            {
                string line = known.FirstOrDefault(d => d.Address == i.Address)?.SourceKey;
                ClockVariants.Variant worked = i.Reach == ClockReach.Ok ? ClockVariants.All.FirstOrDefault(v => v.Udp == i.Udp && v.Set == ZkCommandSet.Buffered && report.Steps.Any(s => s.Address == i.Address + ":" + i.Port && s.Variant == v.Line && s.Result.StartsWith("ok", StringComparison.Ordinal))) : null;
                if (worked != null)
                {
                    // Only the connection part is known from a search; the command set is learned on the first read.
                    ClockVariants.Variant had = RememberedIn(map, line, i.Address);
                    if (had == null || had.Line != worked.Line) Remember(companyId, worked, "ip:" + i.Address);
                    report.Succeeded = report.Succeeded ?? worked.Line;
                }
            }
            Close(companyId, report, sw, null);
            return outcome;
        }

        public ClockReading ProbeReported(long companyId, string address, int port, int commKey, CancellationToken token)
        {
            Require();
            var sw = Stopwatch.StartNew();
            var report = DeviceReports.New("address");
            address = (address ?? string.Empty).Trim();
            port = port > 0 ? port : 4370;
            report.Address = address;
            report.Port = port;
            ClockVariants.Variant remembered = RememberedIn(Variants(companyId), null, address);
            ClockVariants.Attempt a = Bounded(t => ClockVariants.Reach(address, port, commKey, remembered, identifyOnly: true, report: report, token: t,
                                                                       totalBudgetMs: VariantBudgetMs, answerTimeoutMs: AnswerTimeoutMs),
                HardLimitProbeMs, token,
                () =>
                {
                    report.Errors.Add("address: hard limit " + HardLimitProbeMs + " ms reached, abandoned");
                    return new ClockVariants.Attempt { Reading = Abandoned(address, port, ZkClock.Plain.TimedOut, ClockReach.TimedOut) };
                },
                ex =>
                {
                    report.Errors.Add(DeviceReports.Error("address", ex));
                    return new ClockVariants.Attempt { Reading = Abandoned(address, port, ZkClock.Plain.Strange, ClockReach.Strange) };
                });
            ClockReading r = a.Reading;
            r.Info.Address = address;
            r.Info.Port = port;
            if (a.Succeeded != null)
            {
                r.Info.Udp = a.Succeeded.Udp;
                Remember(companyId, a.Succeeded, "ip:" + address);
            }
            DeviceReports.Describe(report, r);
            report.Succeeded = a.Succeeded?.Line;
            r.Report = report;
            Close(companyId, report, sw, new[] { r });
            return r;
        }

        public ClockReading ReadDeviceReported(long companyId, ClockDevice device, CancellationToken token)
        {
            Require();
            var sw = Stopwatch.StartNew();
            var report = DeviceReports.New("read");
            report.Address = device?.Address;
            report.Port = device?.Port;
            if (device == null || string.IsNullOrWhiteSpace(device.Address))
            {
                ClockReading none = Abandoned(device?.Address ?? string.Empty, device?.Port ?? 4370, ZkClock.Plain.Unreachable, ClockReach.Unreachable);
                report.Outcome = "unreachable";
                report.Errors.Add("read: the linked device has no address");
                none.Report = report;
                Close(companyId, report, sw, null);
                return none;
            }
            ClockVariants.Variant remembered = RememberedIn(Variants(companyId), device.SourceKey, device.Address);
            if (remembered == null && device.Udp) remembered = ClockVariants.All.First(v => v.Udp);
            ClockVariants.Attempt a = Bounded(t => ClockVariants.Reach(device.Address, device.Port, device.CommKey, remembered, identifyOnly: false, report: report, token: t,
                                                                       totalBudgetMs: Math.Max(VariantBudgetMs, HardLimitReadMs - 10000), answerTimeoutMs: AnswerTimeoutMs),
                HardLimitReadMs, token,
                () =>
                {
                    report.Errors.Add("read: hard limit " + HardLimitReadMs + " ms reached" + (token.IsCancellationRequested ? " (window closed)" : string.Empty) + ", abandoned");
                    return new ClockVariants.Attempt { Reading = Abandoned(device.Address, device.Port, ZkClock.Plain.TimedOut, ClockReach.TimedOut) };
                },
                ex =>
                {
                    report.Errors.Add(DeviceReports.Error("read", ex));
                    return new ClockVariants.Attempt { Reading = Abandoned(device.Address, device.Port, ZkClock.Plain.Interrupted, ClockReach.Strange) };
                });
            ClockReading r = a.Reading;

            // Another device answering at this address: nothing is read from it.
            if (r.Info.Reach == ClockReach.Ok && !string.IsNullOrWhiteSpace(device.SerialNumber) && !string.IsNullOrWhiteSpace(r.Info.SerialNumber)
                && !string.Equals(device.SerialNumber.Trim(), r.Info.SerialNumber.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                var other = new ClockReading { SourceKey = device.SourceKey, Problem = ZkClock.Plain.OtherDevice };
                other.Info.Address = r.Info.Address;
                other.Info.Port = r.Info.Port;
                other.Info.Model = r.Info.Model;
                other.Info.Firmware = r.Info.Firmware;
                other.Info.SerialNumber = r.Info.SerialNumber;
                other.Info.Reach = ClockReach.OtherDevice;
                report.Errors.Add("read: serial number differs from the linked device (expected " + Mask(device.SerialNumber) + ")");
                DeviceReports.Describe(report, other);
                report.UsersRead = null;
                report.PunchesRead = null;
                report.Outcome = "other_device";
                other.Report = report;
                Close(companyId, report, sw, new[] { r });
                return other;
            }

            r.SourceKey = device.SourceKey;
            if (a.Succeeded != null && r.Ok)
            {
                Remember(companyId, a.Succeeded, device.SourceKey, "ip:" + device.Address);
                if (a.Succeeded.Udp != device.Udp)
                {
                    try
                    {
                        using (IUnitOfWork uow = _uowFactory.Create())
                        {
                            ClockDevice d = uow.TimeClock.GetDevice(device.Id);
                            if (d != null) { d.Udp = a.Succeeded.Udp; uow.TimeClock.SaveDevice(d); device.Udp = d.Udp; }
                        }
                    }
                    catch (Exception) { }
                }
            }
            DeviceReports.Describe(report, r);
            r.Report = report;
            Close(companyId, report, sw, new[] { r });
            return r;
        }

        private static string Mask(string serial)
            => string.IsNullOrEmpty(serial) ? serial : serial.Substring(0, Math.Min(4, serial.Length)) + "…(" + serial.Length + ")";

        public ClockCallOutcome SetDeviceClockReported(long companyId, ClockDevice device, CancellationToken token)
        {
            Require();
            var sw = Stopwatch.StartNew();
            var report = DeviceReports.New("clock");
            report.Address = device?.Address;
            report.Port = device?.Port;
            var outcome = new ClockCallOutcome { Report = report };
            if (device == null || string.IsNullOrWhiteSpace(device.Address))
            {
                outcome.Result = Result.Fail(ZkClock.Plain.Unreachable);
                report.Outcome = "unreachable";
                Close(companyId, report, sw, null);
                return outcome;
            }
            ClockVariants.Variant v = RememberedIn(Variants(companyId), device.SourceKey, device.Address)
                                      ?? (device.Udp ? ClockVariants.All.First(x => x.Udp) : ClockVariants.All[0]);
            var step = new DeviceReportStep { Variant = v.Line, Address = device.Address + ":" + device.Port };
            report.Steps.Add(step);
            outcome.Result = Bounded(t =>
                {
                    var stepWatch = Stopwatch.StartNew();
                    using (var c = new ZkClock(device.Address, device.Port, device.CommKey, v.Udp, AnswerTimeoutMs, v.Framing, v.Set, t, Math.Max(3000, HardLimitClockMs - 2000)))
                    {
                        try
                        {
                            ClockReach reach = c.Connect(out string problem);
                            if (reach != ClockReach.Ok)
                            {
                                step.Result = reach.ToString().ToLowerInvariant();
                                report.Outcome = DeviceReports.OutcomeOf(new ClockReading { Info = { Reach = reach } });
                                return Result.Fail(problem);
                            }
                            ClockInfo info = c.ReadInfo();
                            report.Model = info.Model; report.Firmware = info.Firmware; report.Serial = info.SerialNumber;
                            report.ClockOffsetMinutes = info.ClockOffsetMinutes;
                            bool ok = c.SetClock(DateTime.Now, customerPressedTheButton: true);
                            step.Result = ok ? "ok" : "clock_refused";
                            report.Outcome = ok ? "ok" : "strange";
                            return ok ? Result.Ok() : Result.Fail(ZkClock.Plain.Strange);
                        }
                        finally
                        {
                            c.Disconnect();
                            step.Exchanges = c.Trace.ToList();
                            step.Ms = stepWatch.ElapsedMilliseconds;
                        }
                    }
                },
                HardLimitClockMs, token,
                () =>
                {
                    report.Errors.Add("clock: hard limit " + HardLimitClockMs + " ms reached, abandoned");
                    report.Outcome = "timed_out";
                    return Result.Fail(ZkClock.Plain.TimedOut);
                },
                ex =>
                {
                    report.Errors.Add(DeviceReports.Error("clock", ex));
                    report.Outcome = "strange";
                    return Result.Fail(ZkClock.Plain.Strange);
                });
            report.Worked = outcome.Result.IsSuccess;
            if (report.Worked)
            {
                report.Succeeded = v.Line;
                Audit.Record("TimeClockDevice", device.Id, AuditAction.Updated, "Horloge de la pointeuse mise à l'heure (bouton) : " + device.Display);
            }
            Close(companyId, report, sw, null);
            return outcome;
        }

        public ClockFiles.Result ReadFileReported(long companyId, string path)
        {
            Require();
            var sw = Stopwatch.StartNew();
            var report = DeviceReports.New("file");
            ClockFiles.Result f;
            try
            {
                f = ReadFile(companyId, path);
            }
            catch (Exception ex)
            {
                report.Errors.Add(DeviceReports.Error("file", ex));
                f = new ClockFiles.Result();
                f.NotUnderstood.Add("Le fichier ne peut pas être ouvert. / لا يمكن فتح الملف.");
            }
            report.File = DeviceReports.FileFacts(path, f);
            if (f.Reading.Punches.Count > 0 || f.Reading.Users.Count > 0) DeviceReports.Describe(report, f.Reading);
            report.Outcome = f.NotUnderstood.Count > 0 && !f.NeedsMapping ? "file_not_understood" : f.NeedsMapping ? "file_needs_columns" : "ok";
            report.Worked = report.Outcome == "ok";
            report.Address = null;
            report.Port = null;
            f.Reading.Report = report;
            Close(companyId, report, sw, new[] { f.Reading });
            return f;
        }

        // ================================================================== files

        private static string MapKey(long companyId) => "timeclock.filemap." + companyId;

        public ClockFiles.Result ReadFile(long companyId, string path)
        {
            Require();
            Dictionary<string, string> remembered = Load<Dictionary<string, string>>(MapKey(companyId));
            return ClockFiles.Read(path, p => EmployeeImportExportService.ReadFile(p, keepTime: true), remembered);
        }

        public ClockFiles.Result ApplyFileMapping(long companyId, ClockFiles.Result file, IReadOnlyDictionary<string, int> mapping)
        {
            Require();
            ClockFiles.ApplyMapping(file, mapping);
            if (file.NotUnderstood.Count == 0 && file.Table != null)
            {
                var remember = file.Mapping.Where(kv => kv.Value >= 0 && kv.Value < file.Table.Headers.Count)
                                           .ToDictionary(kv => kv.Key, kv => file.Table.Headers[kv.Value]);
                Save(MapKey(companyId), remember);
            }
            return file;
        }

        // ================================================================== matching

        private static string LearnedKey(long companyId) => "timeclock.learned." + companyId;

        private sealed class Ctx
        {
            public List<Employee> Employees;
            public List<ClockLink> Links;
            public NameMatcher.Learned Learned;
            public NameMatcher Matcher;
            public List<ClockDevice> Devices;
        }

        private Ctx Load(IUnitOfWork uow, long companyId)
        {
            var c = new Ctx
            {
                Employees = uow.Employees.GetByCompany(companyId, includeInactive: true).Where(e => !e.IsDeleted).ToList(),
                Links = uow.TimeClock.GetLinks(companyId).ToList(),
                Learned = LoadSetting<NameMatcher.Learned>(uow, LearnedKey(companyId)) ?? new NameMatcher.Learned(),
                Devices = uow.TimeClock.GetDevices(companyId).ToList()
            };
            DateTime cutoff = Today().AddDays(-62);
            var people = c.Employees.Select(e => new NameMatcher.Person
            {
                Id = e.Id,
                LastFr = e.LastNameFr,
                FirstFr = e.FirstNameFr,
                LastAr = e.LastNameAr,
                FirstAr = e.FirstNameAr,
                Active = e.IsActive || (e.ExitDate.HasValue && e.ExitDate.Value.Date >= cutoff)
            });
            c.Matcher = new NameMatcher(people, c.Links, c.Learned);
            return c;
        }

        private static string NameOf(Employee e)
        {
            string fr = ((e.LastNameFr ?? "") + " " + (e.FirstNameFr ?? "")).Trim();
            return fr.Length > 0 ? fr : ((e.LastNameAr ?? "") + " " + (e.FirstNameAr ?? "")).Trim();
        }

        /// <summary>The device users of a reading, plus any number seen only in the punches (files without names).</summary>
        private static List<ClockUser> UsersOf(ClockReading r)
        {
            var users = r.Users.ToList();
            foreach (string n in r.Punches.Select(p => p.UserNumber).Distinct())
                if (!users.Any(u => string.Equals((u.Number ?? "").Trim(), (n ?? "").Trim(), StringComparison.OrdinalIgnoreCase)))
                    users.Add(new ClockUser { Number = n, Name = string.Empty });
            return users;
        }

        private static string DoorName(Ctx c, string key)
        {
            ClockDevice d = c.Devices.FirstOrDefault(x => x.SourceKey == key);
            if (d != null) return d.Display;
            return key != null && key.StartsWith("file:", StringComparison.Ordinal) ? "Fichier " + key.Substring(5) : key;
        }

        public MatchReport Match(long companyId, IEnumerable<ClockReading> readings)
        {
            Require();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                Ctx c = Load(uow, companyId);
                return BuildReport(c, readings);
            }
        }

        private static MatchReport BuildReport(Ctx c, IEnumerable<ClockReading> readings)
        {
            var report = new MatchReport();
            Dictionary<long, Employee> byId = c.Employees.ToDictionary(e => e.Id);
            foreach (IGrouping<string, ClockReading> door in (readings ?? Enumerable.Empty<ClockReading>()).Where(r => r != null && r.SourceKey != null).GroupBy(r => r.SourceKey))
            {
                var users = new List<ClockUser>();
                foreach (ClockReading r in door)
                    foreach (ClockUser u in UsersOf(r))
                        if (!users.Any(x => string.Equals(x.Number, u.Number, StringComparison.OrdinalIgnoreCase))) users.Add(u);
                var counts = door.SelectMany(r => r.Punches).GroupBy(p => (p.UserNumber ?? "").Trim()).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (MatchVerdict v in c.Matcher.MatchAll(door.Key, users))
                {
                    ClockLink own = c.Links.FirstOrDefault(l => l.SourceKey == door.Key && string.Equals(l.UserNumber, (v.User.Number ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                    report.Rows.Add(new MatchRow
                    {
                        SourceKey = door.Key,
                        DoorName = DoorName(c, door.Key),
                        Verdict = v,
                        EmployeeName = v.EmployeeId.HasValue && byId.TryGetValue(v.EmployeeId.Value, out Employee e) ? NameOf(e) : null,
                        Confirmed = own != null && own.ByUser && !own.Ignored && own.EmployeeId == v.EmployeeId && v.EmployeeId.HasValue,
                        PunchCount = counts.TryGetValue((v.User.Number ?? "").Trim(), out int n) ? n : 0
                    });
                }
            }
            var pointed = new HashSet<long>(report.Rows.Where(r => !r.Verdict.Ignored && r.Verdict.EmployeeId.HasValue).Select(r => r.Verdict.EmployeeId.Value));
            foreach (ClockLink l in c.Links.Where(l => !l.Ignored && l.EmployeeId.HasValue)) pointed.Add(l.EmployeeId.Value);
            foreach (Employee e in c.Employees.Where(e => e.IsActive && !pointed.Contains(e.Id)).OrderBy(NameOf, StringComparer.OrdinalIgnoreCase))
                report.EmployeesWithoutDeviceUser.Add((e.Id, NameOf(e)));
            return report;
        }

        public Result Confirm(long companyId, string sourceKey, ClockUser user, long employeeId)
        {
            Require();
            if (user == null || string.IsNullOrWhiteSpace(sourceKey)) return Result.Fail("Choix incomplet. / اختيار ناقص.");
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                Employee e = uow.Employees.GetById(employeeId);
                if (e == null || e.IsDeleted || e.CompanyId != companyId) return Result.Fail("Employé introuvable. / الموظف غير موجود.");
                uow.TimeClock.SaveLink(new ClockLink
                {
                    CompanyId = companyId,
                    SourceKey = sourceKey,
                    UserNumber = (user.Number ?? "").Trim(),
                    DeviceName = user.Name,
                    Card = user.Card,
                    EmployeeId = employeeId,
                    ByUser = true,
                    Level = (int)MatchLevel.Certain,
                    Reason = "ByUser"
                });
                // Learn the PATTERN (truncation length of this device, spelling pairs) for the next ones.
                NameMatcher.Learned learned = LoadSetting<NameMatcher.Learned>(uow, LearnedKey(companyId)) ?? new NameMatcher.Learned();
                NameMatcher.Learn(learned, sourceKey, user, new NameMatcher.Person { Id = e.Id, LastFr = e.LastNameFr, FirstFr = e.FirstNameFr, LastAr = e.LastNameAr, FirstAr = e.FirstNameAr });
                SaveSetting(uow, LearnedKey(companyId), learned);
                Audit.Record("TimeClockLink", employeeId, AuditAction.Assigned, "Utilisateur de la pointeuse n° " + user.Number + " (" + user.Name + ") lié à " + NameOf(e));
                return Result.Ok();
            }
        }

        public Result Ignore(long companyId, string sourceKey, ClockUser user)
        {
            Require();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                uow.TimeClock.SaveLink(new ClockLink
                {
                    CompanyId = companyId, SourceKey = sourceKey, UserNumber = (user.Number ?? "").Trim(),
                    DeviceName = user.Name, Card = user.Card, EmployeeId = null, Ignored = true, ByUser = true, Reason = "Ignored"
                });
                Audit.Record("TimeClockLink", 0, AuditAction.StatusChanged, "Utilisateur de la pointeuse n° " + user.Number + " (" + user.Name + ") ignoré");
                return Result.Ok();
            }
        }

        public Result Reject(long companyId, string sourceKey, ClockUser user, long employeeId)
        {
            Require();
            if (user == null || string.IsNullOrWhiteSpace(sourceKey)) return Result.Fail("Choix incomplet. / اختيار ناقص.");
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                uow.BeginTransaction();
                string number = (user.Number ?? "").Trim();
                NameMatcher.Learned learned = LoadSetting<NameMatcher.Learned>(uow, LearnedKey(companyId)) ?? new NameMatcher.Learned();
                string key = NameMatcher.RejectKey(sourceKey, number, employeeId);
                if (!learned.Rejected.Contains(key)) learned.Rejected.Add(key);
                SaveSetting(uow, LearnedKey(companyId), learned);
                ClockLink own = uow.TimeClock.GetLinks(companyId).FirstOrDefault(l => string.Equals(l.SourceKey, sourceKey, StringComparison.OrdinalIgnoreCase)
                                                                                  && string.Equals(l.UserNumber, number, StringComparison.OrdinalIgnoreCase));
                if (own != null && own.EmployeeId == employeeId) uow.TimeClock.DeleteLink(companyId, sourceKey, number);
                uow.Commit();
                Audit.Record("TimeClockLink", employeeId, AuditAction.StatusChanged, "Utilisateur de la pointeuse n° " + number + " (" + user.Name + ") : « ce n'est pas lui »");
                return Result.Ok();
            }
        }

        /// <summary>Undo an « ignore for ever » or a link: the device user is matched again next time.</summary>
        public Result Forget(long companyId, string sourceKey, string userNumber)
        {
            Require();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                uow.TimeClock.DeleteLink(companyId, sourceKey, userNumber);
                Audit.Record("TimeClockLink", 0, AuditAction.Deleted, "Lien de l'utilisateur de la pointeuse n° " + userNumber + " retiré");
                return Result.Ok();
            }
        }

        // ================================================================== week setup

        private static string SetupKey(long companyId) => "timeclock.setup." + companyId;

        public List<WeekSetup> GetSetupVersions(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return Versions(uow, companyId);
        }

        private List<WeekSetup> Versions(IUnitOfWork uow, long companyId)
        {
            List<WeekSetup> v = LoadSetting<List<WeekSetup>>(uow, SetupKey(companyId));
            if (v != null && v.Count > 0) return v.OrderBy(x => x.EffectiveFrom).ToList();
            // Nothing set yet: the company's own working days and the attendance hours (most companies change nothing).
            CompanyWorkCalendar cal = uow.WorkCalendar.GetByCompany(companyId) ?? new CompanyWorkCalendar();
            bool[] days = { cal.WorkSun, cal.WorkMon, cal.WorkTue, cal.WorkWed, cal.WorkThu, cal.WorkFri, cal.WorkSat };
            var s = _attendance?.GetSettings();
            return new List<WeekSetup> { PunchDays.DefaultSetup(days, s?.StandardStart ?? "08:00", s?.StandardHours ?? 8m) };
        }

        public WeekSetup GetSetup(long companyId, DateTime date)
        {
            List<WeekSetup> v = GetSetupVersions(companyId);
            return PunchDays.VersionFor(v, date) ?? v.First();
        }

        public DateTime FirstOpenDay(long companyId)
        {
            List<OptiPaie.Core.Payroll.PayWindow> closed = ClosedPeriods(companyId);
            return closed.Count == 0 ? new DateTime(2000, 1, 1) : closed.Max(w => w.To).AddDays(1);
        }

        /// <summary>The days already paid, one period per paid month (1.67.0: not always the calendar month).</summary>
        private List<OptiPaie.Core.Payroll.PayWindow> ClosedPeriods(long companyId)
        {
            try
            {
                var months = (_monthClose?.GetClosedMonths(companyId) ?? new List<(int Year, int Month)>()).ToList();
                if (months.Count == 0) return new List<OptiPaie.Core.Payroll.PayWindow>();
                using (IUnitOfWork uow = _uowFactory.Create())
                    return months.Select(m => PayWindows.Of(uow, companyId, m.Year, m.Month)).ToList();
            }
            catch (Exception) { return new List<OptiPaie.Core.Payroll.PayWindow>(); }
        }

        /// <summary>Saves the week. It applies from the first day of the first month that is not closed: a closed month never changes.</summary>
        public Result<DateTime> SaveSetup(long companyId, WeekSetup setup)
        {
            Require();
            if (setup == null || setup.Days == null || setup.Days.Count != 7) return Result.Fail<DateTime>("Semaine incomplète. / الأسبوع ناقص.");
            foreach (DayPlan d in setup.Days.Concat(setup.Overrides.SelectMany(o => o.Days ?? new List<DayPlan>())).Concat(setup.Employees.SelectMany(e => e.Days ?? new List<DayPlan>())).Where(d => d != null && d.Kind != DayKind.Rest))
            {
                if (!PunchDays.Parse(d.Start).HasValue || !PunchDays.Parse(d.End).HasValue)
                    return Result.Fail<DateTime>("Une heure n'est pas valable (format HH:mm). / إحدى الساعات غير صالحة (الصيغة HH:mm).");
            }
            DateTime from = FirstOpenDay(companyId);
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                List<WeekSetup> v = Versions(uow, companyId).Where(x => x.EffectiveFrom < from).ToList();
                setup.EffectiveFrom = from;
                v.Add(setup);
                SaveSetting(uow, SetupKey(companyId), v);
            }
            Audit.Record("TimeClockSetup", companyId, AuditAction.Updated, "Semaine de travail de la pointeuse enregistrée (à partir du " + from.ToString("dd/MM/yyyy", Inv) + ")");
            return Result.Ok(from);
        }

        // ================================================================== preview + import

        private static string ImportedKey(long companyId) => "timeclock.imported." + companyId;

        public int KeepPunches(long companyId, ClockReading reading)
        {
            Require();
            if (reading == null || reading.Problem != null || string.IsNullOrEmpty(reading.SourceKey) || reading.Punches.Count == 0) return 0;
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                uow.BeginTransaction();
                int added = uow.TimeClock.AddPunches(companyId, reading.Punches.Select(cp => new StoredPunch
                {
                    SourceKey = reading.SourceKey, UserNumber = (cp.UserNumber ?? "").Trim(), Time = cp.Time, State = cp.State
                }).ToList());
                uow.Commit();
                return added;
            }
        }

        public bool HasImportedBefore(long companyId)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return uow.AppSettings.Get(ImportedKey(companyId)) != null;
        }

        private static string PunchKey(string door, string number, DateTime t) => door + "|" + (number ?? "").Trim().ToUpperInvariant() + "|" + t.ToString("yyyy-MM-dd HH:mm:ss", Inv);

        private static bool IsProtected(AttendanceRecord r) =>
            r.Status == AttendanceStatus.Leave || r.Status == AttendanceStatus.JustifiedAbsence || r.Status == AttendanceStatus.Mission
            || (r.Notes ?? string.Empty).StartsWith("[Congé]", StringComparison.Ordinal);

        private static DayValues ValuesOf(AttendanceRecord r) => new DayValues
        {
            Status = r.Status,
            CheckIn = string.IsNullOrWhiteSpace(r.CheckIn) ? null : r.CheckIn,
            CheckOut = string.IsNullOrWhiteSpace(r.CheckOut) ? null : r.CheckOut,
            WorkedHours = r.WorkedHours,
            LateMinutes = r.LateMinutes,
            OvertimeHours = r.OvertimeHours,
            NightHours = r.NightHours,
            Notes = r.Notes
        };

        private static bool PresentLike(AttendanceStatus s) => s == AttendanceStatus.Present || s == AttendanceStatus.Late;

        private static DayValues FromResult(DayResult r)
        {
            switch (r.Finding)
            {
                case DayFinding.Worked:
                case DayFinding.Late:
                case DayFinding.LeftEarly:
                case DayFinding.LateAndLeftEarly:
                    string note = TagNote;
                    if (r.LateMinutes > 0) note += " Retard " + r.LateMinutes + " min / تأخر " + r.LateMinutes + " د";
                    if (r.EarlyMinutes > 0) note += " Départ anticipé " + r.EarlyMinutes + " min / خروج مبكر " + r.EarlyMinutes + " د";
                    if (r.Flagged) note += " (à vérifier / للتحقق)";
                    return new DayValues
                    {
                        Status = r.LateMinutes > 0 ? AttendanceStatus.Late : AttendanceStatus.Present,
                        CheckIn = r.FirstPunch,
                        CheckOut = r.LastPunch,
                        WorkedHours = r.WorkedHours,
                        LateMinutes = r.LateMinutes,
                        OvertimeHours = r.OvertimeHours,
                        NightHours = r.NightHours > 0 ? r.NightHours : (decimal?)null,
                        Notes = note
                    };
                case DayFinding.Absent:
                    return new DayValues { Status = AttendanceStatus.Absent, Notes = TagNote + " Aucun pointage / لا توجد بصمة" };
                case DayFinding.RestDayWorked:
                case DayFinding.HolidayWorked:
                    return new DayValues
                    {
                        Status = AttendanceStatus.RestWorked,
                        CheckIn = r.FirstPunch,
                        CheckOut = r.LastPunch,
                        WorkedHours = r.WorkedHours,
                        Notes = TagNote + (r.Finding == DayFinding.HolidayWorked ? " Jour férié travaillé / عطلة رسمية مع عمل" : " Repos travaillé / يوم راحة مع عمل")
                    };
                default:
                    return null;
            }
        }

        private sealed class Plan
        {
            public Ctx C;
            public List<WeekSetup> Versions;
            public Dictionary<long, Employee> ById;
            public Dictionary<long, PunchDays.DayContext> Contexts = new Dictionary<long, PunchDays.DayContext>();
            public Dictionary<long, List<DateTime>> PunchesOf = new Dictionary<long, List<DateTime>>();
            public List<StoredPunch> Pending = new List<StoredPunch>();
            public List<MatchVerdict> AutoLinks = new List<MatchVerdict>();
            public Dictionary<MatchVerdict, string> DoorOf = new Dictionary<MatchVerdict, string>();
        }

        private static bool GapHasWorkingDay(List<WeekSetup> versions, HashSet<DateTime> holidays, DateTime from, DateTime firstPunchDay)
        {
            for (DateTime d = from; d < firstPunchDay; d = d.AddDays(1))
            {
                if (holidays.Contains(d)) continue;
                WeekSetup v = PunchDays.VersionFor(versions, d) ?? versions.First();
                DayPlan plan = v.Days.Count == 7 ? v.Days[(int)d.DayOfWeek] : null;
                if (plan != null && plan.Kind != DayKind.Rest) return true;
            }
            return false;
        }

        private Plan Build(IUnitOfWork uow, long companyId, List<ClockReading> readings, DateTime from, DateTime to, ClockImportPreview preview)
        {
            var p = new Plan { C = Load(uow, companyId), Versions = Versions(uow, companyId) };
            // 1.71.0 — the device mode and « Compter à partir du » apply to every version of the week.
            bool entryOnly = ResolvedMode(uow, companyId, readings.Where(r => r.Problem == null)
                .SelectMany(r => r.Punches.Select(cp => new StoredPunch { SourceKey = r.SourceKey, UserNumber = cp.UserNumber, Time = cp.Time }))) == DeviceMode.EntryOnly;
            foreach (WeekSetup v in p.Versions) (v.Rules = v.Rules ?? new PunchRules()).EntryOnly = entryOnly;
            DateTime? countFrom = CountFrom(uow, companyId);
            p.ById = p.C.Employees.ToDictionary(e => e.Id);
            WeekSetup rulesSetup = PunchDays.VersionFor(p.Versions, to) ?? p.Versions.First();
            PunchRules rules = rulesSetup.Rules ?? new PunchRules();

            // Every punch read now (pending until the user confirms) + our own record.
            // 1.70.0 — a device whose clock is known to be wrong has its times corrected (« shift ») for the days; the
            // punches themselves stay exactly as read.
            Dictionary<string, int> shift = Shifts(uow, companyId);
            int maxShift = shift.Values.Select(Math.Abs).DefaultIfEmpty(0).Max();
            DateTime wFrom = from.Date.AddDays(-1), wTo = to.Date.AddDays(2);
            var all = new Dictionary<string, StoredPunch>();
            foreach (StoredPunch s in uow.TimeClock.GetPunches(companyId, wFrom.AddMinutes(-maxShift), wTo.AddMinutes(maxShift))) all[PunchKey(s.SourceKey, s.UserNumber, s.Time)] = s;
            var ledgerKeys = new HashSet<string>(all.Keys);
            foreach (ClockReading r in readings.Where(r => r.Problem == null))
                foreach (ClockPunch cp in r.Punches)
                {
                    var sp = new StoredPunch { SourceKey = r.SourceKey, UserNumber = (cp.UserNumber ?? "").Trim(), Time = cp.Time, State = cp.State };
                    p.Pending.Add(sp);
                    string k = PunchKey(sp.SourceKey, sp.UserNumber, sp.Time);
                    DateTime st = Sh(shift, sp);
                    if (st >= wFrom && st < wTo && !all.ContainsKey(k)) all[k] = sp;
                }
            if (preview != null)
            {
                var seen = new HashSet<string>();
                preview.NewPunches = p.Pending.Count(s => !ledgerKeys.Contains(PunchKey(s.SourceKey, s.UserNumber, s.Time)) && seen.Add(PunchKey(s.SourceKey, s.UserNumber, s.Time)));
            }

            // Who is who: re-checked before every import.
            var doorUsers = new Dictionary<string, Dictionary<string, long>>();
            int unmatched = 0;
            // Employees a device user with punches is only PROPOSED for: until the user answers, some of their punches
            // may be waiting there, so a day without a punch is not an absence for them.
            var waiting = new HashSet<long>();
            var doors = readings.Select(r => r.SourceKey).Concat(all.Values.Select(s => s.SourceKey)).Where(k => k != null).Distinct().ToList();
            foreach (string door in doors)
            {
                var users = new List<ClockUser>();
                foreach (ClockReading r in readings.Where(r => r.SourceKey == door))
                    foreach (ClockUser u in UsersOf(r))
                        if (!users.Any(x => string.Equals(x.Number, u.Number, StringComparison.OrdinalIgnoreCase))) users.Add(u);
                foreach (string n in all.Values.Where(s => s.SourceKey == door).Select(s => s.UserNumber).Distinct())
                    if (!users.Any(x => string.Equals(x.Number, n, StringComparison.OrdinalIgnoreCase)))
                    {
                        ClockLink l = p.C.Links.FirstOrDefault(x => x.SourceKey == door && string.Equals(x.UserNumber, n, StringComparison.OrdinalIgnoreCase));
                        users.Add(new ClockUser { Number = n, Name = l?.DeviceName ?? string.Empty, Card = l?.Card });
                    }
                var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
                foreach (MatchVerdict v in p.C.Matcher.MatchAll(door, users))
                {
                    bool hasPunches = all.Values.Any(s => s.SourceKey == door && string.Equals(s.UserNumber, v.User.Number, StringComparison.OrdinalIgnoreCase));
                    if (v.IsAutomatic)
                    {
                        map[(v.User.Number ?? "").Trim()] = v.EmployeeId.Value;
                        if (v.Reason != MatchReason.AlreadyLinked) { p.AutoLinks.Add(v); p.DoorOf[v] = door; }
                    }
                    else if (!v.Ignored && hasPunches)
                    {
                        unmatched++;
                        if (v.EmployeeId.HasValue) waiting.Add(v.EmployeeId.Value);
                    }
                }
                doorUsers[door] = map;
            }
            if (preview != null) preview.UnmatchedUsers = unmatched;

            // 1.70.0 — what the period holds, said in one sentence: punches of known people, and punches of numbers
            // not yet tied to anybody (kept, never dropped: they wait for « Relier »).
            if (preview != null)
            {
                var known = new HashSet<long>();
                var unknownUsers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (StoredPunch s in all.Values.Where(x => Sh(shift, x) >= from.Date && Sh(shift, x) < to.Date.AddDays(1)))
                {
                    if (doorUsers.TryGetValue(s.SourceKey, out var m) && m.TryGetValue(s.UserNumber, out long e)) { preview.PeriodPunches++; known.Add(e); }
                    else { preview.UnknownPunches++; unknownUsers.Add(s.SourceKey + "|" + s.UserNumber); }
                }
                preview.PeriodEmployees = known.Count;
                preview.UnknownNumbers = unknownUsers.Count;
            }

            foreach (StoredPunch s in all.Values)
            {
                if (!doorUsers.TryGetValue(s.SourceKey, out var map) || !map.TryGetValue(s.UserNumber, out long emp)) continue;
                if (!p.PunchesOf.TryGetValue(emp, out var list)) p.PunchesOf[emp] = list = new List<DateTime>();
                list.Add(Sh(shift, s));
            }

            // What each door can speak for: from its first punch (ours or the device's) onward, EXCEPT the days no
            // reading ever held. When the device now starts after the last punch we already stored from it, its log
            // was emptied in between (another program's "clear after download"); when a door is not read now, we know
            // nothing after its last stored punch. A day in such a gap with no punch must not become an absence.
            var coverage = new Dictionary<string, DateTime>();
            var gaps = new Dictionary<string, KeyValuePair<DateTime, DateTime?>>();   // door -> (last known day, first day held again)
            var readDoors = new HashSet<string>(readings.Where(r => r.Problem == null).Select(r => r.SourceKey));
            foreach (string door in doors)
            {
                DateTime? ledgerFirst = uow.TimeClock.FirstPunch(companyId, door);
                DateTime? ledgerLast = uow.TimeClock.LastPunch(companyId, door);
                DateTime? deviceFirst = null;
                foreach (StoredPunch s in p.Pending.Where(x => x.SourceKey == door))
                    if (!deviceFirst.HasValue || s.Time < deviceFirst.Value) deviceFirst = s.Time;
                DateTime? first = ledgerFirst;
                if (deviceFirst.HasValue && (!first.HasValue || deviceFirst.Value < first.Value)) first = deviceFirst;
                if (first.HasValue) coverage[door] = first.Value.AddMinutes(shift.TryGetValue(door, out int dm) ? dm : 0).Date;
                if (ledgerLast.HasValue)
                {
                    if (!readDoors.Contains(door) || !deviceFirst.HasValue)
                        gaps[door] = new KeyValuePair<DateTime, DateTime?>(ledgerLast.Value.Date, null);
                    else if (deviceFirst.Value > ledgerLast.Value && deviceFirst.Value.Date > ledgerLast.Value.Date.AddDays(1))
                        gaps[door] = new KeyValuePair<DateTime, DateTime?>(ledgerLast.Value.Date, deviceFirst.Value.Date);
                }
            }

            var holidays = new HashSet<DateTime>(uow.Holidays.GetForCompanyRange(companyId, from.Date.AddDays(-1), to.Date).Where(h => !h.IsDeleted).Select(h => h.HolidayDate.Date));
            if (preview != null)
            {
                foreach (ClockReading r in readings.Where(r => r.Problem == null && !r.SourceKey.StartsWith("file:", StringComparison.Ordinal)))
                {
                    // Said only when the log starts after a real working day of the period (a holiday or a weekend
                    // before the first punch is not a gap).
                    if (coverage.TryGetValue(r.SourceKey, out DateTime cov) && cov > from.Date && GapHasWorkingDay(p.Versions, holidays, from.Date, cov))
                        preview.Messages.Add("Le journal de « " + DoorName(p.C, r.SourceKey) + " » commence le " + cov.ToString("dd/MM/yyyy", Inv)
                            + " : nous pouvons lire à partir de cette date. Avant, rien n'est supposé (pas d'absence inventée). / سجل « " + DoorName(p.C, r.SourceKey) + " » يبدأ في "
                            + cov.ToString("dd/MM/yyyy", Inv) + ": نقرأ ابتداء من هذا التاريخ. قبله لا نفترض شيئا (لا غياب مخترع).");
                    int? off = r.Info.ClockOffsetMinutes;
                    if (off.HasValue && Math.Abs(off.Value) >= rules.ClockWarnMinutes)
                    {
                        // 1.70.0 — said in days or hours when it is large (« 3 jours », not « 4320 minutes »).
                        int m = Math.Abs(off.Value);
                        string fr = m >= 1440 ? (m / 1440) + " jour(s)" : m >= 120 ? (m / 60) + " heures" : m + " minutes";
                        string ar = m >= 1440 ? (m / 1440) + " يوم" : m >= 120 ? (m / 60) + " ساعة" : m + " دقيقة";
                        preview.Messages.Add("L'horloge de « " + DoorName(p.C, r.SourceKey) + " » a " + fr + " d'écart avec l'ordinateur : les heures lues peuvent être décalées. Vous pouvez la régler avec le bouton « Mettre l'heure à jour ». / ساعة « "
                            + DoorName(p.C, r.SourceKey) + " » تختلف بـ " + ar + " عن الحاسوب: قد تكون الساعات المقروءة منزاحة. يمكنك ضبطها بزر « ضبط الساعة ».");
                    }
                }
                foreach (var g in gaps.Where(g => readDoors.Contains(g.Key) && g.Value.Value.HasValue))
                {
                    DateTime gFrom = g.Value.Key.AddDays(1), gTo = g.Value.Value.Value.AddDays(-1);
                    if (gTo < from.Date || gFrom > to.Date) continue;
                    preview.Messages.Add("La mémoire de « " + DoorName(p.C, g.Key) + " » a été vidée depuis notre dernière lecture (sans doute par un autre programme) : du "
                        + gFrom.ToString("dd/MM/yyyy", Inv) + " au " + gTo.ToString("dd/MM/yyyy", Inv) + ", nous n'avons aucun pointage. Ces jours ne sont pas décidés (aucune absence inventée) : saisissez-les à la main. / ذاكرة « "
                        + DoorName(p.C, g.Key) + " » مُسحت منذ آخر قراءة لنا (غالبا من برنامج آخر): من " + gFrom.ToString("dd/MM/yyyy", Inv) + " إلى " + gTo.ToString("dd/MM/yyyy", Inv)
                        + " ليس لدينا أي بصمة. هذه الأيام لا تُحسم (لا غياب مخترع): أدخلها يدويا.");
                }
                foreach (string notice in readings.Select(r => r.Notice).Where(n => !string.IsNullOrEmpty(n)).Distinct())
                    preview.Messages.Add(notice);
                if (unmatched > 0)
                    preview.Messages.Add(unmatched + " utilisateur(s) de la pointeuse ne sont pas encore reliés : leurs pointages ne vont nulle part tant que vous ne les reliez pas (étape « Correspondances »). / "
                        + unmatched + " مستخدم(ين) في الجهاز غير مربوطين بعد: بصماتهم لا تذهب إلى أي مكان حتى تربطهم (خطوة « المطابقة »).");
            }

            // The day context of each employee.
            foreach (long emp in p.PunchesOf.Keys.ToList().Concat(doorUsers.Values.SelectMany(m => m.Values)).Distinct())
            {
                if (!p.ById.TryGetValue(emp, out Employee e)) continue;
                DateTime? cov = null;
                var empDoors = doorUsers.Where(d => d.Value.ContainsValue(emp)).Select(d => d.Key).ToList();
                foreach (string dk in empDoors)
                    if (coverage.TryGetValue(dk, out DateTime c0) && (!cov.HasValue || c0 < cov.Value)) cov = c0;
                // A day is spoken for when at least one of his doors held it.
                HashSet<DateTime> notCovered = null;
                if (cov.HasValue)
                    for (DateTime d = from.Date; d <= to.Date; d = d.AddDays(1))
                    {
                        bool held = false;
                        foreach (string dk in empDoors)
                        {
                            if (!coverage.TryGetValue(dk, out DateTime c1) || d < c1) continue;
                            if (gaps.TryGetValue(dk, out var g) && d > g.Key && (!g.Value.HasValue || d < g.Value.Value)) continue;
                            held = true; break;
                        }
                        if ((!held || waiting.Contains(emp)) && d >= cov.Value) (notCovered = notCovered ?? new HashSet<DateTime>()).Add(d);
                    }
                p.Contexts[emp] = new PunchDays.DayContext
                {
                    Holidays = holidays,
                    EmployedFrom = e.HireDate == default(DateTime) ? (DateTime?)null : e.HireDate.Date,
                    EmployedTo = e.ExitDate?.Date,
                    CoveredFrom = cov,
                    NotCovered = notCovered,
                    LastDecidable = Today().AddDays(-1),
                    CountFrom = countFrom,
                    OwnWorkDays = e.UsesOwnSchedule ? new[] { e.SchedSun, e.SchedMon, e.SchedTue, e.SchedWed, e.SchedThu, e.SchedFri, e.SchedSat } : null
                };
            }
            return p;
        }

        public ClockImportPreview Preview(long companyId, IEnumerable<ClockReading> readings, DateTime from, DateTime to)
        {
            Require();
            var list = (readings ?? Enumerable.Empty<ClockReading>()).Where(r => r != null).ToList();
            var preview = new ClockImportPreview { CompanyId = companyId, From = from.Date, To = to.Date };
            if (to.Date < from.Date) return preview;
            List<OptiPaie.Core.Payroll.PayWindow> closed = ClosedPeriods(companyId);

            using (IUnitOfWork uow = _uowFactory.Create())
            {
                Plan p = Build(uow, companyId, list, from, to, preview);
                List<long> emps = p.Contexts.Keys.ToList();
                var existing = uow.Attendance.GetByEmployeesAndDateRange(emps, from.Date, to.Date).Where(r => !r.IsDeleted)
                                   .GroupBy(r => (r.EmployeeId, r.WorkDate.Date)).ToDictionary(g => g.Key, g => g.First());
                var written = uow.TimeClock.GetWrittenDays(emps, from.Date, to.Date).ToDictionary(d => (d.EmployeeId, d.WorkDate.Date), d => d.Fingerprint);
                bool anyClosed = false;

                foreach (long emp in emps.OrderBy(id => NameOf(p.ById[id]), StringComparer.OrdinalIgnoreCase))
                {
                    PunchDays.DayContext ctx = p.Contexts[emp];
                    foreach (var kv in existing.Where(x => x.Key.EmployeeId == emp && IsProtected(x.Value))) ctx.LeaveDays.Add(kv.Key.Item2);
                    List<DayResult> days = PunchDays.Build(emp, p.PunchesOf.TryGetValue(emp, out var ps) ? ps : new List<DateTime>(), from, to, p.Versions, ctx);
                    foreach (DayResult r in days)
                    {
                        existing.TryGetValue((emp, r.Date), out AttendanceRecord rec);
                        var day = new PreviewDay
                        {
                            EmployeeId = emp,
                            EmployeeName = NameOf(p.ById[emp]),
                            Date = r.Date,
                            Result = r,
                            Existing = rec != null ? ValuesOf(rec) : null,
                            ExistingFingerprint = rec != null ? ValuesOf(rec).Fingerprint() : null
                        };
                        Decide(day, rec, written.TryGetValue((emp, r.Date), out string fp) ? fp : null);
                        if (day.Action != DayPlanAction.Nothing && day.Action != DayPlanAction.Protected && closed.Any(w => w.Contains(r.Date)))
                        {
                            day.Action = DayPlanAction.ClosedMonth;
                            anyClosed = true;
                        }
                        preview.Days.Add(day);
                    }
                }
                if (anyClosed)
                    preview.Messages.Add("Certains jours sont dans un mois clôturé : ils ne sont jamais modifiés. / بعض الأيام في شهر مغلق: لا تتغير أبدا.");
            }
            return preview;
        }

        private static void Decide(PreviewDay day, AttendanceRecord rec, string writtenFingerprint)
        {
            DayResult r = day.Result;
            if (rec != null && IsProtected(rec))
            {
                day.Action = r.PunchCount > 0 ? DayPlanAction.Protected : DayPlanAction.Nothing;
                return;
            }
            if (r.Finding == DayFinding.NotScheduled) { day.Action = DayPlanAction.Nothing; return; }
            if (r.Finding == DayFinding.OnLeave) { day.Action = DayPlanAction.Protected; return; }
            if (r.Finding == DayFinding.MissingPunch) { day.Action = DayPlanAction.ToSettle; day.Settle = SettleChoice.LeaveAsIs; return; }

            day.Device = FromResult(r);
            if (day.Device == null) { day.Action = DayPlanAction.Nothing; return; }
            if (rec == null) { day.Action = DayPlanAction.New; return; }

            string now = day.ExistingFingerprint;
            if (now == day.Device.Fingerprint()) { day.Action = DayPlanAction.Nothing; return; }
            if (writtenFingerprint != null && writtenFingerprint == now) { day.Action = DayPlanAction.Refresh; return; }
            bool noTimes = day.Existing.CheckIn == null && day.Existing.CheckOut == null && string.IsNullOrWhiteSpace(day.Existing.Notes)
                           && day.Existing.OvertimeHours == 0m && day.Existing.LateMinutes == 0;
            if (noTimes && day.Existing.Status == AttendanceStatus.Present && PresentLike(day.Device.Status)) { day.Action = DayPlanAction.Complete; return; }
            day.Action = DayPlanAction.Conflict;
            day.UseDevice = false; // the person's day is kept unless the user chooses the device's, day by day
        }

        public Result<ImportOutcome> Commit(ClockImportPreview preview, IEnumerable<ClockReading> readings)
        {
            Require();
            if (preview == null) return Result.Fail<ImportOutcome>("Aperçu manquant. / المعاينة ناقصة.");
            var list = (readings ?? Enumerable.Empty<ClockReading>()).Where(r => r != null).ToList();
            List<OptiPaie.Core.Payroll.PayWindow> closed = ClosedPeriods(preview.CompanyId);
            var outcome = new ImportOutcome();
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                uow.BeginTransaction();
                try
                {
                    Plan p = Build(uow, preview.CompanyId, list, preview.From, preview.To, null);

                    // 1. Our own record of the punches (the device keeps all of its own).
                    outcome.PunchesRecorded = uow.TimeClock.AddPunches(preview.CompanyId, p.Pending);

                    // 2. The automatic links become permanent (the user number is the link).
                    foreach (MatchVerdict v in p.AutoLinks)
                    {
                        uow.TimeClock.SaveLink(new ClockLink
                        {
                            CompanyId = preview.CompanyId, SourceKey = p.DoorOf[v], UserNumber = (v.User.Number ?? "").Trim(),
                            DeviceName = v.User.Name, Card = v.User.Card, EmployeeId = v.EmployeeId, ByUser = false,
                            Level = (int)v.Level, Reason = v.Reason.ToString()
                        });
                        outcome.LinksSaved++;
                    }

                    // 3. The days, into the SAME attendance records the manual screen uses.
                    foreach (PreviewDay d in preview.Days)
                    {
                        DayValues values = ValuesToWrite(d, p);
                        if (values == null) continue;
                        if (closed.Any(w => w.Contains(d.Date))) continue;
                        AttendanceRecord now = uow.Attendance.GetByEmployeeAndDate(d.EmployeeId, d.Date);
                        if (now != null && now.IsDeleted) now = null;
                        string nowFp = now != null ? ValuesOf(now).Fingerprint() : null;
                        if (nowFp != d.ExistingFingerprint || (now != null && IsProtected(now)))
                        {
                            outcome.SkippedChangedMeanwhile++; // someone changed the day since the preview: theirs is kept
                            continue;
                        }
                        uow.Attendance.Upsert(new AttendanceRecord
                        {
                            EmployeeId = d.EmployeeId,
                            WorkDate = d.Date,
                            Status = values.Status,
                            CheckIn = values.CheckIn,
                            CheckOut = values.CheckOut,
                            WorkedHours = values.WorkedHours,
                            LateMinutes = values.LateMinutes,
                            OvertimeHours = values.OvertimeHours,
                            NightHours = values.NightHours,
                            Notes = values.Notes
                        });
                        uow.TimeClock.SaveWrittenDay(new WrittenDay { EmployeeId = d.EmployeeId, WorkDate = d.Date, Fingerprint = values.Fingerprint() });
                        outcome.DaysWritten++;
                    }

                    // 4. When each device was last read.
                    foreach (ClockDevice dev in p.C.Devices.Where(x => list.Any(r => r.SourceKey == x.SourceKey && r.Problem == null)))
                    {
                        dev.LastReadUtc = DateTime.UtcNow;
                        uow.TimeClock.SaveDevice(dev);
                    }
                    uow.AppSettings.Upsert(ImportedKey(preview.CompanyId), DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", Inv));
                    uow.Commit();
                }
                catch (Exception ex)
                {
                    try { uow.Rollback(); } catch (Exception) { }
                    return Result.Fail<ImportOutcome>("L'import n'a pas été enregistré ; rien n'a changé. (" + ex.Message + ") / لم يُحفظ الاستيراد؛ لم يتغير شيء.");
                }
            }
            Audit.Record("TimeClockImport", preview.CompanyId, AuditAction.Created,
                "Import pointeuse " + preview.From.ToString("dd/MM/yyyy", Inv) + " – " + preview.To.ToString("dd/MM/yyyy", Inv)
                + " : " + outcome.DaysWritten + " jour(s), " + outcome.PunchesRecorded + " pointage(s) nouveaux");
            return Result.Ok(outcome);
        }

        /// <summary>What a preview day writes, or null for « nothing ».</summary>
        private static DayValues ValuesToWrite(PreviewDay d, Plan p)
        {
            switch (d.Action)
            {
                case DayPlanAction.New:
                case DayPlanAction.Refresh:
                case DayPlanAction.Complete:
                    return d.Device;
                case DayPlanAction.Conflict:
                    return d.UseDevice ? d.Device : null;
                case DayPlanAction.ToSettle:
                    return Settle(d, p);
                default:
                    return null;
            }
        }

        private static DayValues Settle(PreviewDay d, Plan p)
        {
            string tag = TagNote + " Pointage manquant réglé / بصمة ناقصة سُوّيت";
            switch (d.Settle)
            {
                case SettleChoice.Absent:
                    return new DayValues { Status = AttendanceStatus.Absent, Notes = tag };
                case SettleChoice.HalfDay:
                    return new DayValues { Status = AttendanceStatus.HalfDay, CheckIn = d.Result.FirstPunch, Notes = tag };
                case SettleChoice.PresentNormalDay:
                {
                    WeekSetup s = PunchDays.VersionFor(p.Versions, d.Date) ?? p.Versions.First();
                    DayPlan plan = PunchDays.PlanFor(s, d.EmployeeId, d.Date, p.Contexts.TryGetValue(d.EmployeeId, out var c) ? c.OwnWorkDays : null);
                    TimeSpan st = PunchDays.Parse(plan.Start) ?? new TimeSpan(8, 0, 0), en = PunchDays.Parse(plan.End) ?? new TimeSpan(17, 0, 0);
                    double minutes = (en - st).TotalMinutes;
                    if (minutes <= 0) minutes += 24 * 60;
                    minutes -= plan.Split ? ((PunchDays.Parse(plan.SplitStart) ?? TimeSpan.Zero) - (PunchDays.Parse(plan.SplitEnd) ?? TimeSpan.Zero)).TotalMinutes : plan.BreakMinutes;
                    return new DayValues
                    {
                        Status = AttendanceStatus.Present,
                        CheckIn = d.Result.FirstPunch,
                        WorkedHours = Math.Round((decimal)Math.Max(0, minutes) / 60m, 2),
                        Notes = tag
                    };
                }
                case SettleChoice.TypedTime:
                {
                    TimeSpan? typed = PunchDays.Parse(d.TypedTime), known = PunchDays.Parse(d.Result.FirstPunch);
                    if (!typed.HasValue || !known.HasValue) return null;
                    DateTime a = d.Date + known.Value, b = d.Date + typed.Value;
                    if (b < a && (a - b).TotalHours > 12) b = b.AddDays(1); // a night shift's morning
                    var ctx = p.Contexts.TryGetValue(d.EmployeeId, out var c0) ? c0 : new PunchDays.DayContext();
                    var one = new PunchDays.DayContext
                    {
                        Holidays = ctx.Holidays, EmployedFrom = ctx.EmployedFrom, EmployedTo = ctx.EmployedTo,
                        CoveredFrom = d.Date, LastDecidable = d.Date, OwnWorkDays = ctx.OwnWorkDays
                    };
                    DayResult r = PunchDays.Build(d.EmployeeId, new[] { a, b }, d.Date, d.Date, p.Versions, one).FirstOrDefault();
                    DayValues v = r != null ? FromResult(r) : null;
                    if (v != null) v.Notes = tag + " (" + d.TypedTime + ")";
                    return v;
                }
                default:
                    return null;
            }
        }

        // ================================================================== 1.70.0 — see everything

        private static string ShiftKey(long companyId) => "timeclock.shift." + companyId;

        private static Dictionary<string, int> Shifts(IUnitOfWork uow, long companyId) =>
            LoadSetting<Dictionary<string, int>>(uow, ShiftKey(companyId)) ?? new Dictionary<string, int>();

        private static DateTime Sh(Dictionary<string, int> shift, StoredPunch s) =>
            s.SourceKey != null && shift.TryGetValue(s.SourceKey, out int m) && m != 0 ? s.Time.AddMinutes(m) : s.Time;

        public int GetClockShift(long companyId, string sourceKey)
        {
            using (IUnitOfWork uow = _uowFactory.Create())
                return sourceKey != null && Shifts(uow, companyId).TryGetValue(sourceKey, out int m) ? m : 0;
        }

        public Result SetClockShift(long companyId, string sourceKey, int minutes)
        {
            Require();
            if (string.IsNullOrEmpty(sourceKey)) return Result.Fail("Pointeuse inconnue. / جهاز غير معروف.");
            if (Math.Abs(minutes) > 3 * 366 * 1440) return Result.Fail("Correction trop grande (plus de 3 ans). / تصحيح كبير جدا (أكثر من 3 سنوات).");
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                Dictionary<string, int> all = Shifts(uow, companyId);
                if (minutes == 0) all.Remove(sourceKey); else all[sourceKey] = minutes;
                SaveSetting(uow, ShiftKey(companyId), all);
            }
            Audit.Record("TimeClockShift", companyId, AuditAction.Updated, "Correction des heures de la pointeuse : " + minutes + " min");
            return Result.Ok();
        }

        public ClockHistory History(long companyId, IEnumerable<ClockReading> readings, DateTime? from, DateTime? to)
        {
            Require();
            var list = (readings ?? Enumerable.Empty<ClockReading>()).Where(r => r != null && r.Problem == null).ToList();
            var h = new ClockHistory { ImpossibleDates = list.Sum(r => r.ImpossibleDates) };
            using (IUnitOfWork uow = _uowFactory.Create())
            {
                Ctx c = Load(uow, companyId);
                Dictionary<string, int> shift = Shifts(uow, companyId);
                foreach (var kv in shift) h.Shifts[kv.Key] = kv.Value;

                // Our own record (everything ever read) + what was just read, each punch once.
                var all = new Dictionary<string, StoredPunch>();
                foreach (StoredPunch sp in uow.TimeClock.GetPunches(companyId, new DateTime(1990, 1, 1), new DateTime(2200, 1, 1)))
                    all[PunchKey(sp.SourceKey, sp.UserNumber, sp.Time)] = sp;
                foreach (ClockReading r in list)
                    foreach (ClockPunch cp in r.Punches)
                    {
                        var sp = new StoredPunch { SourceKey = r.SourceKey, UserNumber = (cp.UserNumber ?? "").Trim(), Time = cp.Time, State = cp.State };
                        string k = PunchKey(sp.SourceKey, sp.UserNumber, sp.Time);
                        if (!all.ContainsKey(k)) all[k] = sp;
                    }
                h.HeldPunches = all.Count;
                if (all.Count == 0) { h.From = (from ?? DateTime.Today).Date; h.To = (to ?? DateTime.Today).Date; return h; }
                var timed = all.Values.Select(sp => new { P = sp, T = Sh(shift, sp) }).ToList();
                h.Oldest = timed.Min(x => x.T);
                h.Newest = timed.Max(x => x.T);
                // 1.71.0 — by default the table starts at « Compter à partir du » (older punches stay stored, counted,
                // one click away); never past the newest punch, so the screen is never empty because of it.
                DateTime? cf = CountFrom(uow, companyId);
                if (cf.HasValue && cf.Value > h.Oldest.Value && cf.Value <= h.Newest.Value)
                {
                    h.CountFrom = cf.Value;
                    h.OlderPunches = timed.Count(x => x.T < cf.Value);
                }
                h.From = (from ?? h.CountFrom ?? h.Oldest.Value).Date;
                h.To = (to ?? h.Newest.Value).Date;

                // Who is who: the same rule as the import (confirmed links + certain automatic matches).
                var who = new Dictionary<string, MatchVerdict>(StringComparer.OrdinalIgnoreCase);
                var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string door in all.Values.Select(x => x.SourceKey).Where(k => k != null).Distinct())
                {
                    var users = new List<ClockUser>();
                    foreach (ClockReading r in list.Where(r => r.SourceKey == door))
                        foreach (ClockUser u in UsersOf(r))
                            if (!users.Any(x => string.Equals(x.Number, u.Number, StringComparison.OrdinalIgnoreCase))) users.Add(u);
                    foreach (string n in all.Values.Where(x => x.SourceKey == door).Select(x => x.UserNumber).Distinct(StringComparer.OrdinalIgnoreCase))
                        if (!users.Any(x => string.Equals(x.Number, n, StringComparison.OrdinalIgnoreCase)))
                        {
                            ClockLink l = c.Links.FirstOrDefault(x => x.SourceKey == door && string.Equals(x.UserNumber, n, StringComparison.OrdinalIgnoreCase));
                            users.Add(new ClockUser { Number = n, Name = l?.DeviceName ?? string.Empty, Card = l?.Card });
                        }
                    foreach (MatchVerdict v in c.Matcher.MatchAll(door, users))
                    {
                        string key = door + "|" + (v.User.Number ?? "").Trim();
                        who[key] = v;
                        names[key] = v.User.Name;
                    }
                }
                var byId = c.Employees.ToDictionary(e => e.Id);

                var inPeriod = timed.Where(x => x.T.Date >= h.From && x.T.Date <= h.To).ToList();
                h.PeriodPunches = inPeriod.Count;
                var matchedNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unknownNumbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var g in inPeriod.GroupBy(x => (Door: x.P.SourceKey ?? "", Number: (x.P.UserNumber ?? "").Trim().ToUpperInvariant(), Day: x.T.Date)))
                {
                    string key = g.Key.Door + "|" + g.First().P.UserNumber.Trim();
                    who.TryGetValue(key, out MatchVerdict v);
                    long? emp = v != null && v.IsAutomatic && v.EmployeeId.HasValue && byId.ContainsKey(v.EmployeeId.Value) ? v.EmployeeId : null;
                    var row = new HistoryRow
                    {
                        SourceKey = g.Key.Door, Number = g.First().P.UserNumber.Trim(), Date = g.Key.Day,
                        DeviceName = names.TryGetValue(key, out string dn) ? dn : null,
                        EmployeeId = emp, EmployeeName = emp.HasValue ? NameOf(byId[emp.Value]) : null,
                        Ignored = !emp.HasValue && v != null && v.Ignored,
                        First = g.Min(x => x.T), Last = g.Max(x => x.T), Count = g.Count()
                    };
                    h.Rows.Add(row);
                    if (row.Known) { h.MatchedPunches += row.Count; matchedNumbers.Add(key); }
                    else if (row.Ignored) h.IgnoredPunches += row.Count;
                    else { h.UnknownPunches += row.Count; unknownNumbers.Add(key); }
                }
                h.MatchedNumbers = matchedNumbers.Count;
                h.UnknownNumbers = unknownNumbers.Count;
                h.UnknownNumberList.AddRange(unknownNumbers.Select(k => k.Substring(k.IndexOf('|') + 1)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));

                // Which of those days are already in the attendance.
                List<long> emps = h.Rows.Where(r => r.Known).Select(r => r.EmployeeId.Value).Distinct().ToList();
                if (emps.Count > 0)
                {
                    var done = new HashSet<(long, DateTime)>(uow.Attendance.GetByEmployeesAndDateRange(emps, h.From, h.To)
                        .Where(r => !r.IsDeleted).Select(r => (r.EmployeeId, r.WorkDate.Date)));
                    foreach (HistoryRow r in h.Rows.Where(r => r.Known)) r.InAttendance = done.Contains((r.EmployeeId.Value, r.Date));
                }
                var knownDays = h.Rows.Where(r => r.Known).GroupBy(r => (r.EmployeeId.Value, r.Date)).ToList();
                h.Days = knownDays.Count;
                h.DaysInAttendance = knownDays.Count(g => g.Any(r => r.InAttendance));
                h.Employees = emps.Count;
                h.Rows.Sort((a, b) =>
                {
                    int k = (a.Known ? 0 : 1).CompareTo(b.Known ? 0 : 1);
                    if (k != 0) return k;
                    k = string.Compare(a.EmployeeName ?? a.Number, b.EmployeeName ?? b.Number, StringComparison.OrdinalIgnoreCase);
                    return k != 0 ? k : b.Date.CompareTo(a.Date);
                });
            }
            return h;
        }

        public string Diagnostic(long companyId, IEnumerable<ClockReading> readings, ClockImportPreview insertPreview, string lastProblem, DeviceReport lastReport, string programVersion)
        {
            var list = (readings ?? Enumerable.Empty<ClockReading>()).Where(r => r != null).ToList();
            ClockHistory h = History(companyId, list, null, null);
            var sb = new System.Text.StringBuilder();
            Action<string, object> line = (k, v) => sb.Append(k).Append(" : ").Append(v == null ? "—" : Convert.ToString(v, Inv)).Append("\r\n");
            sb.Append("OptiraRH PRO — rapport de diagnostic de la pointeuse (aucun nom, aucun numéro d'identité)\r\n");
            line("Créé le", DateTime.Now.ToString("yyyy-MM-dd HH:mm", Inv));
            line("Version du programme", programVersion);
            line("Windows", Environment.OSVersion.VersionString);
            IReadOnlyList<ClockDevice> devices = GetDevices(companyId);
            line("Pointeuses reliées", devices.Count);
            int i = 0;
            foreach (ClockDevice d in devices)
            {
                i++;
                ClockReading r = list.LastOrDefault(x => x.SourceKey == d.SourceKey && x.Problem == null);
                sb.Append("\r\n[Pointeuse ").Append(i).Append("]\r\n");
                line("Modèle", d.Model);
                line("Numéro de série", d.SerialNumber);
                line("Port", d.Port + (d.Udp ? " (UDP)" : " (TCP)"));
                line("Lue cette fois", r != null ? "oui" : "non");
                if (r != null)
                {
                    line("Firmware", r.Info.Firmware);
                    line("Personnes dans la pointeuse", r.Info.UserCount);
                    line("Pointages dans la pointeuse", r.Info.PunchCount);
                    line("Capacité", r.Info.PunchCapacity);
                    line("Personnes lues", r.Users.Count);
                    line("Pointages lus", r.Punches.Count);
                    line("Pointages à date impossible mis de côté", r.ImpossibleDates);
                    if (r.Punches.Count > 0)
                    {
                        line("Plus ancien pointage lu", r.Punches.Min(p => p.Time).ToString("yyyy-MM-dd HH:mm", Inv));
                        line("Plus récent pointage lu", r.Punches.Max(p => p.Time).ToString("yyyy-MM-dd HH:mm", Inv));
                    }
                    line("Écart d'horloge (minutes, + = la pointeuse avance)", r.Info.ClockOffsetMinutes);
                }
                line("Correction des heures appliquée (minutes)", h.Shifts.TryGetValue(d.SourceKey ?? "", out int sh) ? sh : 0);
            }
            sb.Append("\r\n[Dans le programme]\r\n");
            line("Pointages gardés", h.HeldPunches);
            line("Plus ancien gardé (heures corrigées)", h.Oldest?.ToString("yyyy-MM-dd HH:mm", Inv));
            line("Plus récent gardé (heures corrigées)", h.Newest?.ToString("yyyy-MM-dd HH:mm", Inv));
            line("Reliés à un employé (pointages)", h.MatchedPunches);
            line("Reliés à un employé (numéros)", h.MatchedNumbers);
            line("Non reliés (pointages)", h.UnknownPunches);
            line("Non reliés (numéros)", h.UnknownNumbers);
            line("Numéros non reliés", h.UnknownNumberList.Count == 0 ? "—" : string.Join(", ", h.UnknownNumberList.Take(60)));
            line("Ignorés (pointages)", h.IgnoredPunches);
            line("Jours d'employés reliés", h.Days);
            line("dont déjà dans la présence", h.DaysInAttendance);
            if (insertPreview != null)
            {
                line("Période de présence", insertPreview.From.ToString("yyyy-MM-dd", Inv) + " au " + insertPreview.To.ToString("yyyy-MM-dd", Inv));
                line("Jours produits", insertPreview.Days.Count(d => d.Result != null && d.Result.Finding != DayFinding.NotScheduled));
                line("Jours à ajouter", insertPreview.ToWrite);
                line("Jours modifiés à la main (gardés)", insertPreview.Conflicts);
                line("Jours protégés / mois clôturés", insertPreview.Protected + " / " + insertPreview.ClosedDays);
            }
            // 1.71.0 — the settings that explain the figures (no name, no identity number).
            PointagePrefs prefs = GetPrefs(companyId);
            WeekSetup week = GetSetup(companyId, Today());
            DayPlan firstDay = week.Days.FirstOrDefault(d => d != null && d.Kind != DayKind.Rest);
            sb.Append("\r\n[Réglages du pointage]\r\n");
            line("Mode", prefs.Mode + " → " + ResolvedMode(companyId));
            line("Heure d'arrivée", (firstDay?.Start ?? "—") + (prefs.StartConfirmed ? " (confirmée)" : " (par défaut, pas encore confirmée)"));
            line("Tolérance de retard (min)", (week.Rules ?? new PunchRules()).LateToleranceMinutes);
            line("Arrivée habituelle vue dans les pointages", UsualArrival(companyId)?.ToString(@"hh\:mm", Inv) ?? "—");
            line("Compter à partir du", CountFrom(companyId)?.ToString("yyyy-MM-dd", Inv) ?? "tout");
            line("Plus anciens, gardés hors des chiffres", h.OlderPunches);
            line("Synchronisation automatique", prefs.AutoSync ? "oui" : "non");
            line("Présence automatique", prefs.AutoInsert ? "oui" : "non");
            ClockSyncState sync = GetSyncState(companyId);
            if (sync != null)
            {
                line("Dernière synchronisation réussie", sync.LastOkUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv) ?? "jamais");
                line("Dernier essai", sync.LastTryUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", Inv) ?? "—");
            }
            sb.Append("\r\n[Dernière erreur]\r\n");
            line("Message", string.IsNullOrEmpty(lastProblem) ? (sync?.Problem ?? "aucune") : lastProblem);
            if (lastReport != null)
            {
                line("Opération", lastReport.Kind);
                line("Résultat", lastReport.Outcome);
                line("Durée (ms)", lastReport.TotalMs);
                foreach (string e in lastReport.Errors ?? new List<string>()) line("Erreur", e);
                foreach (DeviceReportStep st in lastReport.Steps ?? new List<DeviceReportStep>()) line("Essai " + st.Variant, st.Result + " (" + st.Ms + " ms)");
            }
            return sb.ToString();
        }

        // ================================================================== settings (JSON in AppSettings)

        private T Load<T>(string key) where T : class
        {
            using (IUnitOfWork uow = _uowFactory.Create()) return LoadSetting<T>(uow, key);
        }

        private void Save(string key, object value)
        {
            using (IUnitOfWork uow = _uowFactory.Create()) SaveSetting(uow, key, value);
        }

        private static T LoadSetting<T>(IUnitOfWork uow, string key) where T : class
        {
            AppSetting s = uow.AppSettings.Get(key);
            if (s == null || string.IsNullOrWhiteSpace(s.SettingValue)) return null;
            try { return JsonConvert.DeserializeObject<T>(s.SettingValue); }
            catch (Exception) { return null; }
        }

        private static void SaveSetting(IUnitOfWork uow, string key, object value)
        {
            uow.AppSettings.Upsert(key, JsonConvert.SerializeObject(value));
        }
    }
}
