using System;
using System.Configuration;
using System.Linq;
using System.Threading;
using System.Windows.Input;
using OptiPaie.Core.Updates;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.Auth;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// The ONE unified sign-in screen. The user types a single identifier — their owner
    /// email OR a local username — and <see cref="LoginCoordinator"/> auto-detects which it
    /// is. The owner email is always accepted as a rescue path, so the client can never be
    /// trapped behind the local-user login. Success establishes the matching session and
    /// asks the host to open the app; failure shows a precise Arabic reason and the process
    /// stays alive.
    /// </summary>
    public sealed class LoginViewModel : ObservableObject
    {
        /// <summary>Settings key: the local username to auto-restore next launch ("remember me").</summary>
        public const string RememberedUserKey = "Auth.RememberedUser";

        /// <summary>1.62.0: the last name typed on this screen (owner email or username), written back next time. Never a password.</summary>
        public const string LastIdentifierKey = "Auth.LastIdentifier";

        private readonly AppServices _services;
        private readonly LoginCoordinator _coordinator;

        private string _identifier = string.Empty;
        private string _statusMessage = string.Empty;
        private string _updateMessage = string.Empty;
        private bool _isError;
        private bool _rememberMe = true;

        public LoginViewModel(AppServices services)
        {
            _services = services;
            _coordinator = new LoginCoordinator(services.CustomerAccount, services.Users);
            LoginCommand = new RelayCommand(Login);
            ForgotPasswordCommand = new RelayCommand(OpenRecovery);
            CheckUpdatesCommand = new RelayCommand(CheckUpdates);

            UseLicenseCommand = new RelayCommand(RequestActivation);
            // The name is remembered, only the password is typed: the last name used here, else the remembered
            // user, else the owner's email.
            string last = SafeGet(LastIdentifierKey);
            string remembered = SafeGet(RememberedUserKey);
            if (!string.IsNullOrWhiteSpace(last)) _identifier = last;
            else if (!string.IsNullOrWhiteSpace(remembered)) _identifier = remembered;
            else if (services.CustomerAccount != null && services.CustomerAccount.HasAccount) _identifier = services.CustomerAccount.Email;
        }

        private string SafeGet(string key)
        {
            try { return _services.Settings.Get(key, null); }
            catch { return null; }
        }

        /// <summary>Raised after a refused password: the window empties the password box and puts the cursor back in it.</summary>
        public event Action PasswordRejected;

        /// <summary>True once a LOCAL user got in by typing his password here (not the owner, not a silent reopening).</summary>
        public bool LocalUserTypedPassword { get; private set; }

        /// <summary>1.62.0: the language is chosen on this screen too, and kept.</summary>
        public void RefreshTexts()
        {
            if (IsError && !string.IsNullOrEmpty(_lastErrorKey)) StatusMessage = L(_lastErrorKey);
        }

        private string _lastErrorKey;

        /// <summary>Raised to close the window; true = signed in.</summary>
        public Action<bool> CloseRequested { get; set; }

        /// <summary>Supplied by the window to read the PasswordBox securely (never bound/stored).</summary>
        public Func<string> PasswordAccessor { get; set; }

        public string ProductName => "OptiPaie PRO";

        public string Identifier { get => _identifier; set => Set(ref _identifier, value); }
        public bool RememberMe { get => _rememberMe; set => Set(ref _rememberMe, value); }

        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
        public bool IsError { get => _isError; private set => Set(ref _isError, value); }

        public string UpdateMessage { get => _updateMessage; private set { if (Set(ref _updateMessage, value)) Raise(nameof(HasUpdateMessage)); } }
        public bool HasUpdateMessage => !string.IsNullOrEmpty(_updateMessage);

        /// <summary>
        /// True when the user chose the « الدخول بمفتاح الترخيص » escape: the host should open the
        /// activation screen so an owner who forgot their password can re-activate and regain access.
        /// </summary>
        public bool ActivationRequested { get; private set; }

        /// <summary>Permanent affordances — always visible, never gated on a failed attempt.</summary>
        public bool ShowLicenseEscape => LoginScreenAffordances.LicenseKeyEscapeAlwaysVisible;

        /// <summary>« الدخول بمفتاح الترخيص » — the always-visible escape to the activation screen.</summary>
        public ICommand UseLicenseCommand { get; }
        public bool ShowUpdateCheck => LoginScreenAffordances.UpdateCheckAlwaysVisible;

        public ICommand LoginCommand { get; }
        public ICommand ForgotPasswordCommand { get; }

        /// <summary>« التحقق من التحديثات » — informational update check, offline-safe.</summary>
        public ICommand CheckUpdatesCommand { get; }

        private void Login()
        {
            string password = PasswordAccessor != null ? PasswordAccessor() : string.Empty;

            LoginOutcome outcome = _coordinator.Login(_identifier, password);
            if (!outcome.Success)
            {
                IsError = true;
                _lastErrorKey = LoginMessageMap.KeyFor(outcome.Failure, IdentifierExists(_identifier));
                StatusMessage = L(_lastErrorKey);
                PasswordRejected?.Invoke(); // one sentence, the field emptied, the cursor back in it
                if (outcome.Failure == LoginFailure.Technical)
                {
                    _services.Logger.Warn("Login failed with a technical error for identifier '" + (_identifier ?? string.Empty).Trim() + "'.");
                }
                return;
            }

            // Seat the session for a local user (the owner session is opened inside the coordinator).
            if (outcome.Principal == LoginPrincipal.LocalUser)
            {
                _services.Session.Current = outcome.User;
            }

            // "Remember me": persist the local username for a silent auto-restore next launch.
            // The owner account persists on its own; clear the remembered local user for it.
            string toRemember = (RememberMe && outcome.Principal == LoginPrincipal.LocalUser && outcome.User != null)
                ? outcome.User.Username
                : string.Empty;
            try { _services.Settings.Set(RememberedUserKey, toRemember); } catch { /* non-fatal */ }
            try { _services.Settings.Set(LastIdentifierKey, (_identifier ?? string.Empty).Trim()); } catch { /* non-fatal */ }
            LocalUserTypedPassword = outcome.Principal == LoginPrincipal.LocalUser;

            _services.Logger.Info("Sign-in succeeded (" + outcome.Principal + ").");
            CloseRequested?.Invoke(true);
        }

        /// <summary>
        /// Opens the owner password-recovery screen: reset with the one-time code, or the lost-both
        /// fingerprint fallback. On a successful recovery the owner is already signed in, so the
        /// login screen closes as success. This is the human-reachable end of the recovery service.
        /// </summary>
        private void OpenRecovery()
        {

            var vm = new RecoveryViewModel(_services);
            var window = new OptiPaie.Desktop.Views.RecoveryWindow { DataContext = vm };
            OptiPaie.Desktop.App.ApplyFlowDirection(window);
            vm.CloseRequested = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
            window.ShowDialog();

            if (_services.CustomerAccount != null && _services.CustomerAccount.IsSignedIn)
            {
                CloseRequested?.Invoke(true);
            }
        }

        /// <summary>
        /// Checks for a newer version via the existing update service (version.json). Fully
        /// offline-safe: any failure shows a clear message and never crashes. Informational —
        /// the login screen is where a blocked client needs this to unblock themselves.
        /// </summary>
        private async void CheckUpdates()
        {
            UpdateMessage = U("UpdCheck_Checking");
            try
            {
                if (_services.Update == null || !_services.Update.IsSupported)
                {
                    UpdateMessage = U("UpdCheck_NotSupported");
                    return;
                }

                AppUpdateCheck check = await _services.Update.CheckForUpdatesAsync(CancellationToken.None).ConfigureAwait(true);
                if (check.UpdateAvailable)
                {
                    string url = ReleasesUrl();
                    UpdateMessage = string.Format(U("UpdCheck_Available"), check.LatestVersion) +
                        (string.IsNullOrEmpty(url) ? string.Empty : "  —  " + url);
                }
                else
                {
                    UpdateMessage = string.Format(U("UpdCheck_UpToDate"), check.CurrentVersion);
                }
            }
            catch (Exception ex)
            {
                _services.Logger.Warn("Update check (login screen) failed: " + ex.Message);
                UpdateMessage = U("UpdCheck_Failed");
            }
        }

        private static string U(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private static string ReleasesUrl()
        {
            string repo = ConfigurationManager.AppSettings["Update.GitHubRepo"];
            return string.IsNullOrWhiteSpace(repo) ? string.Empty : "https://github.com/" + repo + "/releases/latest";
        }

        /// <summary>
        /// Read-only, presentation-only check: does the typed identifier correspond to a known
        /// owner email or local username? Used ONLY to pick a clearer message ("wrong password"
        /// vs "unknown identifier"). It does not authenticate and changes no auth decision.
        /// </summary>
        private bool IdentifierExists(string identifier)
        {
            string id = (identifier ?? string.Empty).Trim();
            if (id.Length == 0) return false;
            try
            {
                var account = _services.CustomerAccount;
                if (account != null && account.HasAccount &&
                    string.Equals(id, account.Email, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                return _services.Users.GetAll()
                    .Any(u => string.Equals(u.Username, id, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                return false;
            }
        }

        private string L(string key) => _services.Localization.GetString(key);

        /// <summary>
        /// The always-visible escape: close the login screen and ask the host to open the
        /// activation screen. Lets an owner who forgot their password re-activate with the
        /// license key and take back control — they are never locked out.
        /// </summary>
        private void RequestActivation()
        {
            ActivationRequested = true;
            CloseRequested?.Invoke(false);
        }
    }
}
