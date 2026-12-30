using System;
using System.Collections.Generic;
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
                WarnOnce(s);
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
                SectionGuard.MonthAllowed = s.OnlineMember.MonthAllowed; // 1.68.0: one PC per month, also offline; 1.69.1: asks the server before saying no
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
            h.Synced += () => Raise(false);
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
            s.OnlineMember.Synced += () => Raise(false);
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
            OptiPaie.Services.Online.Sync.SyncStatus st = s.OnlineMember.Status;
            if (s.OnlineMember.Ended != null)
                return st.Waiting > 0 ? string.Format(L("Sync_EndedWaiting"), st.Waiting) : L("Online_Ended_" + s.OnlineMember.Ended); // typed work still leaves
            if (s.OnlineMember.Waiting)
            {
                int people = s.OnlineMember.WaitingEmployees; // 1.66.2: « Nouveaux employés en attente : N », kept
                return people > 0 ? L("Online_Waiting") + " " + string.Format(L("Online_WaitingEmployees"), people) : L("Online_Waiting");
            }
            return SyncLine(s.OnlineMember, st);
        }

        /// <summary>
        /// 1.68.0, the online user's strip in one line: connected or not, what waits, the last delivery, and what needs him
        /// (a refusal, a decision, a clock far off, another version). A click opens the details (« Renvoyer », the list).
        /// </summary>
        public static string SyncLine(OnlineMember m, OptiPaie.Services.Online.Sync.SyncStatus st)
        {
            var parts = new List<string>();
            bool line = m.SyncProblem == null && m.LastSyncUtc != null;
            parts.Add(m.Connected ? L("Sync_Online") : line ? L("Sync_OfficeClosed") : L("Sync_Offline"));
            if (st.VersionProblem != null) parts.Add(st.VersionNeeded != null ? string.Format(L("Sync_VersionUpdate"), st.VersionNeeded) : L("Sync_Version"));
            if (st.Waiting > 0) parts.Add(string.Format(L(st.Waiting == 1 ? "Sync_WaitingOne" : "Sync_WaitingMany"), st.Waiting));
            if (m.WaitingEmployees > 0) parts.Add(string.Format(L("Online_WaitingEmployees"), m.WaitingEmployees).TrimEnd('.')); // the 1.66.2 line, kept
            else parts.Add(L("Sync_AllDelivered"));
            if (st.LastDeliveredUtc != null) parts.Add(string.Format(L("Sync_LastDelivery"), st.LastDeliveredUtc.Value.ToLocalTime().ToString("dd/MM HH:mm", CultureInfo.InvariantCulture)));
            if (st.Decisions > 0) parts.Add(string.Format(L("Sync_DecisionsWaiting"), st.Decisions));
            if (st.Refused > 0) parts.Add(string.Format(L("Sync_RefusedCount"), st.Refused));
            if (st.ClockFar) parts.Add(L("Sync_ClockFar"));
            return string.Join(" · ", parts);
        }

        // ------------------------------------------------------------------ 1.55.0, the subscription's end

        /// <summary>Days left until the end of the online subscription (0 = its last day, negative = ended), or null.</summary>
        public static int? DaysLeft(OnlineHost h) =>
            h?.Until == null ? (int?)null : (int)(h.Until.Value.ToLocalTime().Date - DateTime.Today).TotalDays;

        private static bool HostEnded(OnlineHost h) =>
            h.Problem == "subscription_ended" || h.Problem == "module_inactive" || DaysLeft(h) < 0 && !SomeGoOn(h);

        /// <summary>1.66.0: only a part of the places ends on that day, the others have a later date.</summary>
        private static bool SomeGoOn(OnlineHost h) => h.Ending < h.Seats;

        /// <summary>How many days before the end of some places the administrator is told, once.</summary>
        public const int WarnDays = 15;
        private const string WarnedKey = "Activation.OnlineWarned";

        /// <summary>
        /// 1.66.0: one message, once per end date, on the administrator's PC only, when he is at the main window (never over
        /// another window): how many places end, when, who would stop, and that the program itself goes on.
        /// </summary>
        private static void WarnOnce(AppServices s)
        {
            OnlineHost h = s.OnlineHost;
            if (h == null || !h.IsOn || h.Problem != null || h.Seats == null || _idle || !s.Session.IsAdmin) return;
            int? days = DaysLeft(h);
            if (days == null || days < 0 || days > WarnDays) return;
            if (Application.Current.Windows.Cast<Window>().Count(w => w.IsVisible) != 1) return;
            string end = Day(h.Until.Value);
            if (s.Settings.Get(WarnedKey, string.Empty) == end) return;
            s.Settings.Set(WarnedKey, end); // written first: told once, whatever happens next
            string[] stop = h.Users.Skip(h.Seats.Value - h.Ending.Value).Select(u => Name(s, u.UserId)).Where(n => n.Length > 0).ToArray();
            Dialogs.Info(Warning(h.Seats.Value, h.Ending.Value, end, stop));
        }

        private static string Name(AppServices s, long userId)
        {
            Core.Entities.User u = s.Users.Get(userId);
            return u == null ? string.Empty : string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName;
        }

        /// <summary>The words of the one message before some places end.</summary>
        public static string Warning(int seats, int ending, string day, string[] stop)
        {
            string text = ending < seats ? string.Format(L("Online_WarnSome"), day, ending, seats, seats - ending) : string.Format(L("Online_WarnAll"), day, seats);
            if (stop.Length > 0) text += Environment.NewLine + Environment.NewLine + string.Format(L("Online_WarnWho"), string.Join(L("Common_ListSeparator"), stop));
            return text + Environment.NewLine + Environment.NewLine + L("Online_WarnHow");
        }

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
            if (days < 0) return string.Empty; // a part ended this night, the others go on: the server says the next date in a moment
            return SomeGoOn(h) ? string.Format(L("Online_EndsSome"), h.Ending, h.Seats, Day(h.Until.Value)) : string.Format(L("Online_EndsOn"), Day(h.Until.Value));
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
            if (DaysLeft(h) < 0) return string.Format(L("Online_SeatsNoEnd"), used, h.Seats.Value - h.Ending.Value);
            return SeatsText(used, h.Seats.Value, h.Until, h.Ending.Value);
        }

        /// <summary>« Utilisateurs en ligne : 2 sur 4 — les 2 premiers jusqu'au 19/06/2027 », or one date when all end together.</summary>
        private static string SeatsText(int used, int seats, DateTime? until, int ending)
        {
            if (until == null || ending <= 0) return string.Format(L("Online_SeatsNoEnd"), used, seats);
            if (ending >= seats) return string.Format(L("Online_Seats"), used, seats, Day(until.Value));
            return string.Format(L(ending == 1 ? "Online_SeatsFirstOne" : "Online_SeatsFirst"), used, seats, ending, Day(until.Value));
        }

        /// <summary>The key may be entered now: ended, 30 days or less before the end, or every place is taken.</summary>
        public static bool KeyUseful(OnlineHost h) =>
            h != null && h.IsOn && (HostEnded(h) || DaysLeft(h) <= 30 || h.Seats.HasValue && h.Users.Count >= h.Seats.Value);

        /// <summary>He cannot save here now (somebody else holds the section, or no connection): the screen may follow the data.</summary>
        public static bool IsLocked(AppServices s, string section)
        {
            if (section == null || SectionGuard.BeforeWrite == null) return false;
            if (_idle) return true; // nobody is typing: the screen may follow the others
            // 1.68.0: offline he works as usual (his saves wait in his change log): the screen never reloads under his hands.
            // 1.69.0: somebody else in the same section no longer stops anybody, so both may be typing: the screen follows
            // the others only while nobody types here (_idle above), never because another person is in the section.
            return false;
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

        /// <summary>
        /// One key, typed once. Accepted: one sentence says how many online users he has and until when. Refused: one sentence
        /// says why, and the box comes back with what he typed. 1.66.0: his LICENCE key typed here is recognised at once.
        /// </summary>
        public static async Task<bool> Subscribe(AppServices s)
        {
            string typed = null;
            for (;;)
            {
                Mouse.OverrideCursor = null;
                typed = Dialogs.PromptCode(L("Online_Title"), L("Online_AskKey"), typed);
                if (typed == null) return false;
                if (OnlineKey.IsLicenceKey(typed)) { Dialogs.Info(L("Online_KeyIsLicence")); continue; }

                Mouse.OverrideCursor = Cursors.Wait;
                LicenseResult r = await s.Licensing.ActivateModuleAsync(typed, CancellationToken.None);
                Mouse.OverrideCursor = null;
                if (r.OnlineSeats.HasValue)
                {
                    Remember(s, r.OnlineSeats.Value, r.OnlineUntilUtc, r.OnlineEnding ?? r.OnlineSeats.Value);
                    Dialogs.Info(Have(r.OnlineSeats.Value, r.OnlineUntilUtc, r.OnlineEnding ?? r.OnlineSeats.Value));
                    return true;
                }
                if (r.IsSuccess || r.Kind == LicenseResultKind.ModuleAlreadyActive) return true; // a key of another kind: the server says again what is on
                if (r.Kind == LicenseResultKind.Offline) throw new HttpRequestException();
                s.Logger.Warn("Online subscription: " + r.Kind + " " + r.Message);
                Dialogs.Info(L(Refusal(r.Kind)));
            }
        }

        private static string Refusal(LicenseResultKind kind)
        {
            switch (kind)
            {
                case LicenseResultKind.KeyUsed: return "Online_KeyUsed";
                case LicenseResultKind.KeyRevoked: return "Online_KeyCancelled";
                case LicenseResultKind.KeyInvalid:
                case LicenseResultKind.KeyExpired:
                case LicenseResultKind.KeyWrongLicense: return "Online_KeyRefused";
                case LicenseResultKind.NotActivated: return "Online_Err_license_inactive";
                default: return "Online_Err_other";
            }
        }

        /// <summary>« Vous avez 2 utilisateurs en ligne, jusqu'au 19/12/2027. » / « 4 utilisateurs en ligne — les 2 premiers jusqu'au 19/06/2027. »</summary>
        public static string Have(int seats, DateTime? untilUtc, int ending)
        {
            if (untilUtc != null && ending > 0 && ending < seats)
                return string.Format(L(ending == 1 ? "Online_HaveFirstOne" : "Online_HaveFirst"), seats, ending, Day(untilUtc.Value));
            string key = seats == 1 ? "Online_HaveOne" : "Online_Have";
            return untilUtc == null ? string.Format(L(key + "NoEnd"), seats) : string.Format(L(key), seats, Day(untilUtc.Value));
        }

        /// <summary>The subscription's last day, in Algiers (its end is stored as 23:59:59 there), whatever the PC's clock zone.</summary>
        private static string Day(DateTime utc) => utc.AddHours(1).ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

        // ---- What the last accepted key gave. Shown until the first online user is switched on (the server is only asked
        // from then on), and for the moment it takes the server to answer again. « Activation. » = this PC only, never copied.
        private const string PaidKey = "Activation.OnlinePaid";
        private static DateTime _paidAt = DateTime.MinValue;

        private static void Remember(AppServices s, int seats, DateTime? untilUtc, int ending)
        {
            _paidAt = DateTime.UtcNow;
            s.Settings.Set(PaidKey, seats.ToString(CultureInfo.InvariantCulture) + "|" + untilUtc?.ToString("o", CultureInfo.InvariantCulture)
                                  + "|" + ending.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>The one line of the users screen, also between a typed key and the first online user.</summary>
        public static string SeatsLine(AppServices s)
        {
            OnlineHost h = s.OnlineHost;
            if (h == null) return string.Empty;
            string known = Seats(h);
            if (known.Length > 0 && DateTime.UtcNow > _paidAt.AddMinutes(1)) return known;
            string[] p = (s.Settings.Get(PaidKey, string.Empty) ?? string.Empty).Split('|');
            if (p.Length != 3 || !int.TryParse(p[0], out int seats) || !int.TryParse(p[2], out int ending)) return known;
            if (p[1].Length == 0) return string.Format(L("Online_SeatsNoEnd"), h.Users.Count, seats);
            if (!DateTime.TryParse(p[1], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime until)) return known;
            if (until >= DateTime.UtcNow) return SeatsText(h.Users.Count, seats, until, ending);
            return ending >= seats ? string.Format(L("Online_SeatsEnded"), h.Users.Count, seats) : string.Format(L("Online_SeatsNoEnd"), h.Users.Count, seats - ending);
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
        // 1.68.0: a real « no trial » (was null: Paramètres crashed on the online user's PC, « Ce module n'a pas pu charger toutes ses données »).
        public AccessEvaluation Evaluate() => new AccessEvaluation(AccessState.Licensed, LicenseSnapshot.NotActivated(), TrialInfo.NotStarted());
    }
}
