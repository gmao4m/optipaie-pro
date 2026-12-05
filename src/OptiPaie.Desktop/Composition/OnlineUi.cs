using System;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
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

        /// <summary>Connects the option to the program: the saves ask it first. Called at start and after each switch.</summary>
        public static void Attach(AppServices s)
        {
            SectionBusyException.Describe = (reason, name) => string.Format(L("Online_Busy_" + reason), name);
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
            h.AdminName = () => s.Session.DisplayName;
            h.MaxCompanies = () => s.LicenseGate.MaxCompanies;
            h.Approve = async (name, pc) =>
            {
                while (!s.Session.IsAdmin) await Task.Delay(2000).ConfigureAwait(false); // only an administrator answers
                return await Application.Current.Dispatcher.InvokeAsync(() =>
                    MessageBox.Show(string.Format(L("Online_JoinAsk"), name, pc), "OptiPaie PRO",
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes).Task.ConfigureAwait(false);
            };
            h.Changed += Raise;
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
            Attach(s);
            s.OnlineMember.Start();
        }

        /// <summary>The one line of the header (empty = nothing shown).</summary>
        public static string Line(AppServices s, string section)
        {
            bool month = SectionGuard.MonthRunSections.Contains(section)
                && (s.OnlineMember != null ? s.OnlineMember.MonthRunning : s.OnlineHost != null && s.OnlineHost.MonthRunning);
            if (month) return L("Online_Busy_PayrollRunning");
            return s.OnlineMember == null ? string.Empty
                : string.Format(L("Online_AsOf"), s.OnlineMember.AsOf.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture));
        }

        /// <summary>He cannot save here now (somebody else holds the section, or no connection): the screen may follow the data.</summary>
        public static bool IsLocked(AppServices s, string section)
        {
            if (section == null || SectionGuard.BeforeWrite == null) return false;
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
        public static async Task<bool> TurnOn(AppServices s, long userId)
        {
            if (string.IsNullOrWhiteSpace(s.Licensing.Current.LicenseKey)) { Dialogs.Info(L("Online_Err_license_inactive")); return false; }
            return await Try(s, async () =>
            {
                try { await s.OnlineHost.TurnOn(userId); }
                catch (OnlineRefusedException ex) when (ex.Code == "module_inactive" || ex.Code == "subscription_ended")
                {
                    if (await Subscribe(s)) await s.OnlineHost.TurnOn(userId);
                }
            }) && s.OnlineHost.Users.Any(u => u.UserId == userId);
        }

        /// <summary>The same module activation as always: one key.</summary>
        public static async Task<bool> Subscribe(AppServices s)
        {
            Mouse.OverrideCursor = null;
            string key = Dialogs.Prompt(L("Online_Title"), L("Online_AskKey"));
            if (key == null) return false;
            Mouse.OverrideCursor = Cursors.Wait;
            LicenseResult r = await s.Licensing.ActivateModuleAsync(key, CancellationToken.None);
            if (r.Kind == LicenseResultKind.Offline) throw new HttpRequestException();
            if (!r.IsSuccess) s.Logger.Warn("Online subscription: " + r.Kind + " " + r.Message);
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
