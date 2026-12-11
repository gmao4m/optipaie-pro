using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Online;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Localization;
using OptiPaie.Services.Online;

namespace OptiPaie.Desktop.Composition
{
    /// <summary>
    /// What the online option shows (1.54.0): one question on the administrator's screen when somebody joins, one line
    /// in the header, and the sentence of a save that did not happen. With the option off nothing here does anything.
    /// </summary>
    public static class OnlineUi
    {
        private static string L(string key) => TranslationSource.Instance[key];

        /// <summary>The header line changed, or the data did (true).</summary>
        public static event Action<bool> Changed;

        private static void Raise(bool data) =>
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => Changed?.Invoke(data)));

        // ------------------------------------------------------------------ five minutes without activity

        public static int IdleMinutes = 5;
        private static DateTime _input = DateTime.UtcNow;
        private static bool _idle, _watching;

        /// <summary>A key, a click or the wheel in the program. Moving the mouse alone does not count: a screen left open all day stays idle.</summary>
        private static void WatchInput(AppServices s)
        {
            if (_watching) return;
            _watching = true;
            InputManager.Current.PreProcessInput += (o, e) =>
            {
                InputEventArgs i = e.StagingItem.Input;
                if (!(i is KeyboardEventArgs || i is MouseButtonEventArgs || i is MouseWheelEventArgs)) return;
                _input = DateTime.UtcNow;
                if (_idle) { _idle = false; Away(s, false); }
            };
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            t.Tick += (o, e) =>
            {
                if (_idle || DateTime.UtcNow < _input.AddMinutes(IdleMinutes)) return;
                _idle = true;
                Away(s, true);
            };
            t.Start();
        }

        private static void Away(AppServices s, bool away)
        {
            s.OnlineMember?.Away(away);
            s.OnlineHost?.Away(away);
            Raise(false);
        }

        /// <summary>Connects the option to the program: the saves ask it first. Called at start and after each switch.</summary>
        public static void Attach(AppServices s)
        {
            // 1.61.2: an office with no name of its own travels as "" and is named here, in this PC's language.
            SectionBusyException.Describe = (reason, name) => string.Format(L("Online_Busy_" + reason), string.IsNullOrWhiteSpace(name) ? L("Online_TheAdmin") : name);
            if (s.OnlineMember != null)
            {
                SectionGuard.OnlineCopy = true;
                SectionGuard.BeforeWrite = s.OnlineMember.BeforeWrite;
                SectionGuard.BeginMonthRun = s.OnlineMember.BeginMonthRun;
                return;
            }
            bool on = s.OnlineHost != null && s.OnlineHost.IsOn;
            SectionGuard.BeforeWrite = on ? s.OnlineHost.BeforeWrite : (Action<string>)null;
            SectionGuard.BeginMonthRun = on ? s.OnlineHost.BeginMonthRun : (Func<IMonthRunHold>)null;
        }

        /// <summary>The administrator's PC.</summary>
        public static void StartHost(AppServices s)
        {
            OnlineHost h = s.OnlineHost;
            if (h == null) return;
            h.Backup = () => s.Backup.Backup(BackupType.Manual).IsSuccess;
            h.AdminName = () => OwnerName(s);
            h.MaxCompanies = () => s.LicenseGate.MaxCompanies;
            h.Approve = async (name, pc) =>
            {
                while (!s.Session.IsAdmin) await Task.Delay(2000).ConfigureAwait(false); // only an administrator answers
                // 1.61.0: in the program's language, with the action named on the buttons; brought to the front so the
                // administrator sees it even when the program is behind another window.
                return await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Window main = Application.Current.MainWindow;
                    if (main != null && main.WindowState == WindowState.Minimized) main.WindowState = WindowState.Normal;
                    main?.Activate();
                    return Dialogs.Ask(string.Format(L("Online_JoinAsk"), name, pc), L("Online_JoinAllow"), L("Online_JoinRefuse"));
                }).Task.ConfigureAwait(false);
            };
            h.Changed += Raise;
            WatchInput(s);
            Attach(s);
            h.Start();
        }

        /// <summary>The online user's PC.</summary>
        public static void StartMember(AppServices s, Action closed)
        {
            s.OnlineMember.Saving = on =>
            {
                if (Application.Current.Dispatcher.CheckAccess()) Mouse.OverrideCursor = on ? Cursors.Wait : null;
            };
            s.OnlineMember.Changed += Raise;
            Changed += data =>
            {
                // His permissions were changed by the administrator: the program opens again with the new ones.
                Core.Entities.User now = data ? s.Users.Get(s.OnlineMember.UserId) : null;
                if (now != null && now.Role != s.Session.Current.Role) ((App)Application.Current).Restart();
            };
            s.OnlineMember.Closed += () => Application.Current?.Dispatcher.BeginInvoke(closed);
            s.OnlineMember.NotEntered += list => Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
                Dialogs.Info(L("Online_NotEntered") + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, list))));
            WatchInput(s);
            Attach(s);
            s.OnlineMember.Start();
        }

        /// <summary>The one line of the header (empty = nothing shown).</summary>
        public static string Line(AppServices s, string section)
        {
            bool month = SectionGuard.MonthRunSections.Contains(section)
                && (s.OnlineMember != null ? s.OnlineMember.MonthRunning : s.OnlineHost != null && s.OnlineHost.MonthRunning);
            if (month) return L("Online_Busy_PayrollRunning");
            if (s.OnlineMember == null) return Reminder(s.OnlineHost);
            if (s.OnlineMember.Ended != null) return L("Online_Ended_" + s.OnlineMember.Ended); // one calm sentence: renew
            if (s.OnlineMember.Waiting) return L("Online_Waiting"); // the one sentence: saved, and on its way to the office
            return string.Format(L("Online_AsOf"), s.OnlineMember.AsOf.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        }

        // ------------------------------------------------------------------ 1.55.0, the subscription's end

        /// <summary>Days left until the end of the online subscription (0 = its last day, negative = ended), or null.</summary>
        public static int? DaysLeft(OnlineHost h) =>
            h?.Until == null ? (int?)null : (int)(h.Until.Value.ToLocalTime().Date - DateTime.Today).TotalDays;

        private static bool HostEnded(OnlineHost h) =>
            h.Problem == "subscription_ended" || h.Problem == "module_inactive" || DaysLeft(h) < 0;

        /// <summary>
        /// The administrator's PC: from 30 days before the end, its date; once ended, one calm line. Nothing else changes
        /// on this PC, ever: the subscription only concerns the online users.
        /// </summary>
        private static string Reminder(OnlineHost h)
        {
            if (h == null || !h.IsOn) return string.Empty;
            if (HostEnded(h)) return L("Online_EndedHost");
            int? days = DaysLeft(h);
            if (days == null || days > 30) return string.Empty;
            return string.Format(L("Online_EndsOn"), h.Until.Value.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
        }

        /// <summary>The same line, standing out: 7 days or less before the end, once ended, or an online user stopped.</summary>
        public static bool Urgent(AppServices s)
        {
            if (s.OnlineMember != null) return s.OnlineMember.Ended != null;
            OnlineHost h = s.OnlineHost;
            if (h == null || !h.IsOn) return false;
            return HostEnded(h) || DaysLeft(h) <= 7;
        }

        /// <summary>The one line of the users screen: « Utilisateurs en ligne : 2 sur 3 · jusqu'au 05/12/2027 ». Empty = hidden.</summary>
        public static string Seats(OnlineHost h)
        {
            if (h == null || !h.IsOn || h.Seats == null) return string.Empty;
            int used = h.Users.Count;
            if (HostEnded(h)) return string.Format(L("Online_SeatsEnded"), used, h.Seats.Value);
            return h.Until == null ? string.Format(L("Online_SeatsNoEnd"), used, h.Seats.Value)
                : string.Format(L("Online_Seats"), used, h.Seats.Value, h.Until.Value.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
        }

        /// <summary>The key may be entered now: ended, 30 days or less before the end, or every place is taken.</summary>
        public static bool KeyUseful(OnlineHost h) =>
            h != null && h.IsOn && (HostEnded(h) || DaysLeft(h) <= 30 || h.Seats.HasValue && h.Users.Count >= h.Seats.Value);

        /// <summary>He cannot save here now (somebody else holds the section, or no connection): the screen may follow the data.</summary>
        public static bool IsLocked(AppServices s, string section)
        {
            if (section == null || SectionGuard.BeforeWrite == null) return false;
            if (_idle) return true; // nobody is typing: the screen may follow the others
            return s.OnlineMember != null ? !s.OnlineMember.Connected || s.OnlineMember.IsBusy(section) : s.OnlineHost.IsBusy(section);
        }

        // ------------------------------------------------------------------ the switch in the users screen

        /// <summary>Runs one action of the users screen; a refusal or a missing connection is said in one sentence.</summary>
        public static async Task<bool> Try(AppServices s, Func<Task> work)
        {
            Mouse.OverrideCursor = Cursors.Wait;
            try { await work(); return true; }
            catch (OnlineRefusedException ex) { Mouse.OverrideCursor = null; Dialogs.Info(Reason(ex.Code)); }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException) { Mouse.OverrideCursor = null; Dialogs.Info(L("Online_NoInternet")); }
            finally { Mouse.OverrideCursor = null; Attach(s); }
            return false;
        }

        public static string Reason(string code)
        {
            string text = L("Online_Err_" + code);
            return string.IsNullOrEmpty(text) || text.Contains("Online_Err_") ? L("Online_Err_other") : text;
        }

        /// <summary>Switches a user on; the first time, asks for the subscription's activation key.</summary>
        /// <summary>
        /// 1.61.2: the name the online users read in « … is using this section »: the signed-in user's own name, else the
        /// owner's name (asked once, when he turns on his first online user), else "" = « the administrator » in their language.
        /// It was « Administrateur », in French, on every PC.
        /// </summary>
        public static string OwnerName(AppServices s)
        {
            if (s.Session.Current != null)
                return string.IsNullOrWhiteSpace(s.Session.Current.FullName) ? s.Session.Current.Username : s.Session.Current.FullName;
            return (s.Settings.Get(OwnerNameKey, string.Empty) ?? string.Empty).Trim();
        }

        public const string OwnerNameKey = "Online.OwnerName";

        public static async Task<bool> TurnOn(AppServices s, long userId)
        {
            if (string.IsNullOrWhiteSpace(s.Licensing.Current.LicenseKey)) { Dialogs.Info(L("Online_Err_license_inactive")); return false; }
            if (s.Session.Current == null && string.IsNullOrWhiteSpace(s.Settings.Get(OwnerNameKey, string.Empty)))
            {
                string name = Dialogs.Prompt(L("Online_Title"), L("Online_AskOwnerName"), null, false);
                if (!string.IsNullOrWhiteSpace(name)) s.Settings.Set(OwnerNameKey, name.Trim());
            }
            return await Try(s, async () =>
            {
                try { await s.OnlineHost.TurnOn(userId); }
                catch (OnlineRefusedException ex) when (ex.Code == "module_inactive" || ex.Code == "subscription_ended")
                {
                    // 1.59.0: first one clear sentence - it is an option of the licence - then, only if he has one, the key.
                    Mouse.OverrideCursor = null;
                    if (!Dialogs.Confirm(L(ex.Code == "subscription_ended" ? "Online_NeedOptionEnded" : "Online_NeedOption"))) return;
                    if (await Subscribe(s)) await s.OnlineHost.TurnOn(userId);
                }
            }) && s.OnlineHost.Users.Any(u => u.UserId == userId);
        }

        /// <summary>The same module activation as always: one key.</summary>
        public static async Task<bool> Subscribe(AppServices s)
        {
            Mouse.OverrideCursor = null;
            string key = Dialogs.PromptCode(L("Online_Title"), L("Online_AskKey"));
            if (key == null) return false;
            Mouse.OverrideCursor = Cursors.Wait;
            LicenseResult r = await s.Licensing.ActivateModuleAsync(key, CancellationToken.None);
            if (r.Kind == LicenseResultKind.Offline) throw new HttpRequestException();
            if (!r.IsSuccess) s.Logger.Warn("Online subscription: " + r.Kind + " " + r.Message);
            if (r.Kind == LicenseResultKind.KeyInvalid || r.Kind == LicenseResultKind.KeyUsed || r.Kind == LicenseResultKind.KeyRevoked
                || r.Kind == LicenseResultKind.KeyExpired || r.Kind == LicenseResultKind.KeyWrongLicense)
            {
                Mouse.OverrideCursor = null;
                Dialogs.Info(L("Online_KeyRefused"));
                return false;
            }
            return true; // the server says again whether the subscription is on
        }
    }

    /// <summary>The online user's PC has no licence of its own: the administrator's one covers it.</summary>
    public sealed class OnlineLicence : ILicenseGate, IAccessController
    {
        private readonly MemberFile _file;
        public OnlineLicence(MemberFile file) { _file = file; }

        public bool IsActivated => true;
        public bool IsUsable => true;
        public bool IsEnabled(string moduleKey) => !string.IsNullOrEmpty(moduleKey);
        public int? MaxCompanies => _file.MaxCompanies;
        public bool CanAddCompany(int count) => !MaxCompanies.HasValue || count < MaxCompanies.Value;
        public AccessEvaluation Evaluate() => new AccessEvaluation(AccessState.Licensed, LicenseSnapshot.NotActivated(), null);
    }
}
