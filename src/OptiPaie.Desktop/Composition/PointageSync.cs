using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using OptiPaie.Core.Entities;
using OptiPaie.Core.TimeClock;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Desktop.Composition
{
    /// <summary>
    /// 1.71.0 — the automatic synchronisation of the fingerprint devices, and the one honest line that says where it
    /// stands (« Pointeuse K40 connectée — dernière lecture il y a 3 minutes »).
    /// <list type="bullet">
    /// <item>runs when the program opens, then every 15 minutes, off the main thread: never a freeze, never a popup;</item>
    /// <item>reads only (the device is never written to), keeps only the new punches;</item>
    /// <item>writes into the attendance only when « Mettre automatiquement dans la présence » is on — never a day
    /// changed by hand;</item>
    /// <item>steps aside while the device window is open (the device serves one client at a time).</item>
    /// </list>
    /// </summary>
    public static class PointageSync
    {
        public static TimeSpan Every = TimeSpan.FromMinutes(15);

        private static AppServices _services;
        private static DispatcherTimer _timer;
        private static int _running;
        private static CancellationTokenSource _life = new CancellationTokenSource();

        /// <summary>The device window is open: the automatic read waits (one client at a time).</summary>
        public static bool WindowOpen { get; set; }

        /// <summary>Raised on the main thread after each sync (the status line refreshes).</summary>
        public static event Action Changed;

        public static void Start(AppServices services)
        {
            if (services?.TimeClock == null || _timer != null) return;
            _services = services;
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Every };
            _timer.Tick += (s, e) => _ = RunAsync();
            _timer.Start();
            _ = RunAsync(); // at once, when the program opens
        }

        public static void Stop()
        {
            try { _timer?.Stop(); _life.Cancel(); } catch (Exception) { }
            _timer = null;
            _life = new CancellationTokenSource();
        }

        /// <summary>One sync now (the « Réessayer » of the status line). Never throws.</summary>
        public static async Task RunAsync()
        {
            AppServices s = _services;
            if (s?.TimeClock == null || WindowOpen) return;
            Company c = s.CompanyContext?.Active;
            if (c == null) return;
            if (Interlocked.Exchange(ref _running, 1) == 1) return;
            try
            {
                long id = c.Id;
                ITimeClockService clock = s.TimeClock;
                CancellationToken token = _life.Token;
                await Task.Run(() =>
                {
                    try
                    {
                        if (clock.GetDevices(id).Count == 0) return;
                        PointagePrefs prefs = clock.GetPrefs(id);
                        if (!prefs.AutoSync) return;
                        if (prefs.RecordMode == RecordMode.Manual) return; // 1.73.0: « saisie manuelle » = no device reading at all
                        clock.SyncNow(id, token);
                    }
                    catch (Exception ex) { s.Logger?.Error("Pointage: automatic sync", ex); }
                }).ConfigureAwait(true);
            }
            catch (Exception) { /* never reaches the screen */ }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
                Raise();
            }
        }

        public static void Raise()
        {
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Changed?.Invoke()));
        }

        // ------------------------------------------------------------------ the status line

        /// <summary>What the attendance screen shows where « Lier une pointeuse » used to be. Never says « Lier » when a device is linked.</summary>
        public sealed class Line
        {
            public bool Linked { get; set; }
            public bool Problem { get; set; }
            public string Text { get; set; }
            public string Detail { get; set; }
        }

        public static Line Describe(ITimeClockService clock, long companyId, bool arabic, DateTime nowUtc)
        {
            string One(string fr, string ar) => arabic ? ar : fr;
            var line = new Line();
            IReadOnlyList<ClockDevice> devices;
            try { devices = clock?.GetDevices(companyId) ?? new List<ClockDevice>(); }
            catch (Exception) { devices = new List<ClockDevice>(); }
            devices = devices.Where(d => !d.IsDeleted).ToList();
            if (devices.Count == 0)
            {
                line.Text = One("Lier une pointeuse", "ربط جهاز البصمة");
                return line;
            }
            line.Linked = true;
            ClockSyncState st = null;
            PointagePrefs prefs = null;
            try { st = clock.GetSyncState(companyId); prefs = clock.GetPrefs(companyId); } catch (Exception) { }
            ClockDevice first = devices[0];
            string model = devices.Count > 1 ? (arabic ? devices.Count + " أجهزة بصمة" : devices.Count + " pointeuses")
                                             : (arabic ? "جهاز البصمة " : "Pointeuse ") + (st?.Model ?? first.Model ?? first.Name ?? string.Empty).Trim();
            DateTime? lastOk = st?.LastOkUtc ?? first.LastReadUtc;
            bool failed = st?.Problem != null && st.LastTryUtc.HasValue && (!st.LastOkUtc.HasValue || st.LastTryUtc.Value > st.LastOkUtc.Value);
            if (failed)
            {
                line.Problem = true;
                line.Text = model + One(" ne répond pas — Réessayer", " لا يرد — إعادة المحاولة");
                line.Detail = Plain(st.Problem, arabic)
                              + (lastOk.HasValue ? Environment.NewLine + One("Dernière lecture réussie : ", "آخر قراءة ناجحة: ") + Ago(lastOk.Value, nowUtc, arabic) : string.Empty)
                              + Environment.NewLine + One("Le programme continue de fonctionner normalement.", "البرنامج يواصل العمل بشكل عادي.");
                return line;
            }
            line.Text = model + One(" connectée — ", " متصل — ")
                        + (lastOk.HasValue ? One("dernière lecture ", "آخر قراءة ") + Ago(lastOk.Value, nowUtc, arabic)
                                           : One("pas encore lue", "لم يُقرأ بعد"));
            var detail = new List<string>();
            if (st != null)
            {
                if (!string.IsNullOrEmpty(st.Serial)) detail.Add(One("N° de série ", "الرقم التسلسلي ") + st.Serial + " · " + (st.Address ?? first.Address));
                if (st.People > 0 || st.Punches > 0)
                    detail.Add(st.People + One(" personnes · ", " شخص · ") + st.Punches.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + One(" pointages", " بصمة")
                               + (st.Oldest.HasValue && st.Newest.HasValue ? " · " + st.Oldest.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " → " + st.Newest.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty));
                if (st.NewPunches > 0) detail.Add(One("Nouveaux pointages à la dernière lecture : ", "بصمات جديدة في آخر قراءة: ") + st.NewPunches);
            }
            detail.Add(prefs != null && !prefs.AutoSync
                ? One("Lecture automatique arrêtée (Réglages du pointage).", "القراءة التلقائية متوقفة (إعدادات الحضور).")
                : One("Lecture automatique toutes les 15 minutes. Cliquez pour ouvrir la pointeuse.", "قراءة تلقائية كل 15 دقيقة. اضغط لفتح جهاز البصمة."));
            line.Detail = string.Join(Environment.NewLine, detail);
            return line;
        }

        /// <summary>« il y a 3 minutes » / « منذ 3 دقائق ».</summary>
        public static string Ago(DateTime utc, DateTime nowUtc, bool arabic)
        {
            TimeSpan d = nowUtc - utc;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalMinutes < 1) return arabic ? "الآن" : "à l'instant";
            if (d.TotalMinutes < 60) { int m = (int)d.TotalMinutes; return arabic ? "منذ " + m + " دقيقة" : "il y a " + m + " minute" + (m > 1 ? "s" : string.Empty); }
            if (d.TotalHours < 24) { int h = (int)d.TotalHours; return arabic ? "منذ " + h + " ساعة" : "il y a " + h + " heure" + (h > 1 ? "s" : string.Empty); }
            DateTime local = utc.ToLocalTime();
            return (arabic ? "يوم " : "le ") + local.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        private static string Plain(string bilingual, bool arabic)
        {
            if (string.IsNullOrEmpty(bilingual)) return string.Empty;
            return string.Join(Environment.NewLine, bilingual.Split(new[] { Environment.NewLine, "\n" }, StringSplitOptions.RemoveEmptyEntries).Select(l =>
            {
                int i = l.IndexOf(" / ", StringComparison.Ordinal);
                return i < 0 ? l : (arabic ? l.Substring(i + 3) : l.Substring(0, i));
            }));
        }
    }
}
