using System;
using System.Configuration;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using OptiPaie.Core.Licensing;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.Licensing;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>How the welcome window behaves.</summary>
    public enum ActivationMode
    {
        /// <summary>First use (or a new machine): create the account and activate a license key — or start the trial.</summary>
        Activate,

        /// <summary>Returning after a manual logout: email + password only. No license, no Internet.</summary>
        SignIn
    }

    /// <summary>
    /// The welcome / access window. Two modes:
    /// <list type="bullet">
    /// <item><b>Activate</b> — first use: enter email + password + company + license key.
    /// The <i>license</i> is the only thing that can block the app; the online account step
    /// is best-effort (for the owner's Admin panel) and never prevents a valid license from
    /// activating. On success the account is saved locally so the app auto-opens next time.</item>
    /// <item><b>SignIn</b> — after a manual logout: email + password only, verified against
    /// the local account. Fully offline; the license is never requested again.</item>
    /// </list>
    /// Validation errors are shown inline, under the field they concern; flow/server messages
    /// use the status banner.
    /// </summary>
    public sealed class ActivationViewModel : ObservableObject
    {
        private enum AccountStep { Proceed, Blocked }

        private readonly AppServices _services;
        private readonly SupabaseAuthClient _auth;
        private readonly TrialInfo _trial;

        private ActivationMode _mode;
        private string _email = string.Empty;
        private string _company = string.Empty;
        private string _licenseKey = string.Empty;
        private string _statusMessage = string.Empty;
        private bool _isError;
        private bool _isBusy;

        private string _emailError = string.Empty;
        private string _passwordError = string.Empty;
        private string _companyError = string.Empty;
        private string _keyError = string.Empty;

        public ActivationViewModel(AppServices services, ActivationMode mode = ActivationMode.Activate, string prefillEmail = null)
        {
            _services = services;
            _mode = mode;
            _trial = services.Trial.GetStatus();
            _email = prefillEmail ?? string.Empty;

            string baseUrl = Setting("Licensing.BaseUrl");
            _auth = new SupabaseAuthClient(SupabaseAuthClient.DeriveProjectUrl(baseUrl), Setting("Licensing.AnonKey"), services.Logger);

            TrialCommand = new RelayCommand(StartTrial, () => !_isBusy && CanStartTrial);
            UseLicenseCommand = new RelayCommand(() => Mode = ActivationMode.Activate, () => !_isBusy);
            CheckUpdatesCommand = new RelayCommand(CheckUpdates, () => !_isBusy);
            JoinCommand = new RelayCommand(Join, () => !_isBusy);
            ShowOfflineCommand = new RelayCommand(() => ShowOffline = true, () => !_isBusy);
        }

        /// <summary>1.56.0: opens the « code d'activation hors ligne » part of the screen.</summary>
        public ICommand ShowOfflineCommand { get; }

        // ---- 1.62.0: « Je réinstalle sur un autre ordinateur » (ADDED; every field above is unchanged) -------------
        private bool _isReinstall;
        private string _backupPath;

        /// <summary>Shows, under the key, the choice of the backup brought from the old PC.</summary>
        public ICommand ReinstallCommand => _reinstallCommand ?? (_reinstallCommand = new RelayCommand(() => IsReinstall = true, () => !_isBusy));
        private ICommand _reinstallCommand;

        public bool IsReinstall
        {
            get => _isReinstall;
            set { if (Set(ref _isReinstall, value)) Raise(nameof(ShowReinstallLink)); }
        }

        public bool ShowReinstallLink => IsActivateMode && !_isReinstall;

        /// <summary>Opens the file picker (supplied by the host: a real dialog in the program, a stub in tests).</summary>
        public Func<string> PickBackupFile { get; set; }

        /// <summary>Raised after the old PC's backup was put back: the program opens again on it.</summary>
        public Action RestartRequested { get; set; }

        public string BackupText => string.IsNullOrEmpty(_backupPath)
            ? string.Empty
            : string.Format(U("First_BackupChosen"), System.IO.Path.GetFileName(_backupPath));

        public bool HasBackup => !string.IsNullOrEmpty(_backupPath);

        public void ChooseBackup()
        {
            string path = PickBackupFile?.Invoke();
            if (string.IsNullOrWhiteSpace(path)) return;
            _backupPath = path;
            Raise(nameof(BackupText));
            Raise(nameof(HasBackup));
        }

        /// <summary>Raised to close the window; true = the user may now use the app.</summary>
        public Action<bool> CloseRequested { get; set; }

        /// <summary>1.61.2: after a language switch on this screen, every sentence is read again in the new language.</summary>
        public void RefreshTexts()
        {
            foreach (string p in new[] { nameof(Subtitle), nameof(PrimaryButtonText), nameof(ModeHint), nameof(KeyHint),
                nameof(TrialButtonText), nameof(TrialInfoText), nameof(SupportText) })
                Raise(p);
            ClearErrors();
            SetStatus(string.Empty, false);
            UpdateMessage = string.Empty;
        }

        public string ProductName => "OptiPaie PRO";
        public string Subtitle => U("Welcome_Subtitle");

        // ---- mode -----------------------------------------------------------
        public ActivationMode Mode
        {
            get => _mode;
            set
            {
                if (Set(ref _mode, value))
                {
                    Raise(nameof(IsActivateMode));
                    Raise(nameof(IsSignInMode));
                    Raise(nameof(ShowReinstallLink));
                    Raise(nameof(ShowLicenseSection));
                    Raise(nameof(ShowCompanyField));
                    Raise(nameof(ShowSwitchToLicense));
                    Raise(nameof(ShowOfflineLink));
                    Raise(nameof(PrimaryButtonText));
                    Raise(nameof(ModeHint));
                    ClearErrors();
                    SetStatus(string.Empty, false);
                }
            }
        }

        public bool IsActivateMode => _mode == ActivationMode.Activate;
        public bool IsSignInMode => _mode == ActivationMode.SignIn;

        /// <summary>License key + company + trial are shown only when activating.</summary>
        public bool ShowLicenseSection => IsActivateMode;
        public bool ShowCompanyField => IsActivateMode;

        /// <summary>The "use my license key" escape shown in sign-in mode (e.g. forgotten local password).</summary>
        public bool ShowSwitchToLicense => IsSignInMode;

        public string PrimaryButtonText => IsActivateMode ? U("Welcome_Activate") : U("Welcome_SignIn");

        public string ModeHint => IsActivateMode
            ? U("Welcome_HintActivate")
            : U("Welcome_HintSignIn");

        // ---- fields ---------------------------------------------------------
        public string Email
        {
            get => _email;
            set { if (Set(ref _email, value)) { EmailError = string.Empty; CommandManager.InvalidateRequerySuggested(); } }
        }

        public string Company
        {
            get => _company;
            set { if (Set(ref _company, value)) CompanyError = string.Empty; }
        }

        public string LicenseKey
        {
            get => _licenseKey;
            set
            {
                string formatted = LicenseKeyFormatter.Format(value);
                if (Set(ref _licenseKey, formatted))
                {
                    KeyError = string.Empty;
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public string KeyHint => U("Welcome_KeyHint");

        // ---- 1.56.0: activation with NO server (a code made on the owner's own PC) ----
        private string _offlineCode = string.Empty;
        private bool _showOffline;

        /// <summary>This PC's identifier, in blocks of four, to send to the supplier for an offline code.</summary>
        public string DeviceIdText
        {
            get
            {
                string id = _services.Licensing.DeviceId ?? string.Empty;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < id.Length; i++)
                {
                    if (i > 0 && i % 4 == 0) sb.Append('-');
                    sb.Append(id[i]);
                }
                return sb.ToString();
            }
        }

        public bool ShowOffline
        {
            get => _showOffline;
            set { if (Set(ref _showOffline, value)) Raise(nameof(ShowOfflineLink)); }
        }

        public bool ShowOfflineLink => ShowLicenseSection && !_showOffline;

        public string OfflineCode
        {
            get => _offlineCode;
            set { if (Set(ref _offlineCode, value ?? string.Empty)) KeyError = string.Empty; }
        }

        public bool UsesOfflineCode => !string.IsNullOrWhiteSpace(_offlineCode);

        // ---- inline (per-field) errors --------------------------------------
        public string EmailError { get => _emailError; private set => Set(ref _emailError, value); }
        public string PasswordError { get => _passwordError; private set => Set(ref _passwordError, value); }
        public string CompanyError { get => _companyError; private set => Set(ref _companyError, value); }
        public string KeyError { get => _keyError; private set => Set(ref _keyError, value); }

        /// <summary>Called from the code-behind when the password box changes, to clear its error.</summary>
        public void OnPasswordChanged() => PasswordError = string.Empty;

        // ---- status banner (flow + server messages) -------------------------
        public string StatusMessage { get => _statusMessage; private set => Set(ref _statusMessage, value); }
        public bool IsError { get => _isError; private set => Set(ref _isError, value); }
        public bool HasStatus => !string.IsNullOrEmpty(_statusMessage);

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (Set(ref _isBusy, value))
                {
                    Raise(nameof(IsNotBusy));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsNotBusy => !_isBusy;

        // ---- trial (activate mode only) -------------------------------------
        public bool CanStartTrial => IsActivateMode && !_trial.IsExpired;
        public bool IsTrialExpired => _trial.IsExpired;

        public string TrialButtonText =>
            _trial.IsActive ? U("Welcome_TrialContinue") : U("Welcome_TrialStart");

        public string TrialInfoText
        {
            get
            {
                if (_trial.IsActive) return string.Format(U("Welcome_TrialActive"), _trial.RemainingText, _trial.HoursRemaining);
                if (_trial.IsExpired) return U("Welcome_TrialExpired");
                return U("Welcome_TrialOffer");
            }
        }

        public string SupportPhone => Setting("Support.Phone");
        public string SupportEmail => Setting("Support.Email");

        public string SupportText
        {
            get
            {
                string text = U("Welcome_Support") + Environment.NewLine + U("Welcome_Phone") + SupportPhone;
                if (!string.IsNullOrWhiteSpace(SupportEmail)) text += Environment.NewLine + U("Welcome_EmailLine") + SupportEmail;
                return text;
            }
        }

        public ICommand TrialCommand { get; }

        /// <summary>Switches sign-in mode back to full activation (recovery via the license key).</summary>
        public ICommand UseLicenseCommand { get; }

        /// <summary>« التحقق من التحديثات » — compares the running build to the published version.json.</summary>
        public ICommand CheckUpdatesCommand { get; }

        /// <summary>1.54.0: this PC joins a company already on OptiPaie PRO: one code, and the administrator allows it.</summary>
        public ICommand JoinCommand { get; }

        /// <summary>Closing the window stops the waiting.</summary>
        public CancellationTokenSource Joining { get; } = new CancellationTokenSource();

        private async void Join()
        {
            // The link returns at once; the code window opens just after (an accessibility « click » must not wait on a window).
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
            string code = OptiPaie.Desktop.Common.Dialogs.PromptCode(U("Welcome_Join"), U("Welcome_JoinCode"));
            if (code == null) return;
            IsBusy = true;
            SetStatus(U("Welcome_Connecting"), false);
            try
            {
                LicensingOptions o = LicensingConfig.Build();
                var ui = System.Windows.Application.Current.Dispatcher;
                await OptiPaie.Services.Online.OnlineMember.Join(
                    new OptiPaie.Services.Online.OnlineServer(o.ActivateUrl, o.AnonKey), code, _services.DeviceIdentity.GetDeviceId(),
                    Environment.MachineName, _services.HomeDirectory, new DpapiLocalCipher(_services.Logger),
                    step => ui.BeginInvoke(new Action(() => SetStatus(step == "waiting"
                        ? U("Welcome_Waiting")
                        : U("Welcome_Receiving"), false))),
                    Joining.Token);
                ((OptiPaie.Desktop.App)System.Windows.Application.Current).Restart();
            }
            catch (OperationCanceledException) when (Joining.IsCancellationRequested) { }
            catch (OptiPaie.Services.Online.OnlineRefusedException ex) { SetStatus(OnlineUi.Reason(ex.Code), true); }
            catch (Exception ex)
            {
                _services.Logger.Warn("Join: " + ex.Message);
                SetStatus(U("Welcome_NoInternet"), true);
            }
            finally { IsBusy = false; }
        }

        private string _updateMessage = string.Empty;

        /// <summary>Result of the update check, shown at the bottom of the login screen.</summary>
        public string UpdateMessage
        {
            get => _updateMessage;
            private set { if (Set(ref _updateMessage, value)) Raise(nameof(HasUpdateMessage)); }
        }

        public bool HasUpdateMessage => !string.IsNullOrEmpty(_updateMessage);

        /// <summary>
        /// Checks for a new version via the existing update service (version.json). Fully
        /// offline-safe: any failure shows a clear message and never crashes; the app stays
        /// usable offline.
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

                OptiPaie.Core.Updates.AppUpdateCheck check =
                    await _services.Update.CheckForUpdatesAsync(CancellationToken.None).ConfigureAwait(true);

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
            string repo = Setting("Update.GitHubRepo");
            return string.IsNullOrWhiteSpace(repo) ? string.Empty : "https://github.com/" + repo + "/releases/latest";
        }

        /// <summary>
        /// Runs the mode's action. Called from the window code-behind with the PasswordBox
        /// value (passwords are never bound or stored).
        /// </summary>
        public async Task SubmitAsync(string password)
        {
            if (_isBusy) return;

            ClearErrors();
            SetStatus(string.Empty, false);

            if (IsSignInMode)
            {
                SignInLocally(password);
                return;
            }

            await ActivateAsync(password).ConfigureAwait(true);
        }

        // -- sign-in mode: offline, against the local account -----------------
        private void SignInLocally(string password)
        {
            bool ok = true;
            if (string.IsNullOrWhiteSpace(_email)) { EmailError = U("Welcome_EmailRequired"); ok = false; }
            if (string.IsNullOrEmpty(password)) { PasswordError = U("Welcome_PasswordRequired"); ok = false; }
            if (!ok)
            {
                _services.Logger.Warn("Login blocked: required field empty (email='" + _email + "').");
                return;
            }

            IsBusy = true;
            try
            {
                string stored = _services.CustomerAccount.Email;
                if (!string.IsNullOrEmpty(stored) &&
                    !string.Equals(_email.Trim(), stored, StringComparison.OrdinalIgnoreCase))
                {
                    EmailError = U("Welcome_NoAccount");
                    _services.Logger.Warn("Login failed: unknown email '" + _email.Trim() + "' on this machine.");
                    return;
                }

                if (_services.CustomerAccount.SignIn(_email.Trim(), password))
                {
                    _services.Logger.Info("Login succeeded for '" + _email.Trim() + "'.");
                    CloseRequested?.Invoke(true);
                    return;
                }

                PasswordError = U("Welcome_WrongLogin");
                _services.Logger.Warn("Login failed: wrong password for '" + _email.Trim() + "'.");
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Login failed unexpectedly for '" + _email + "'.", ex);
                SetStatus(U("Welcome_TechError"), true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        // -- activate mode: license is the gate, account is best-effort -------
        private async Task ActivateAsync(string password)
        {
            if (!ValidateActivateInputs(password))
            {
                return;
            }

            if (UsesOfflineCode)
            {
                // 1.56.0: no server anywhere — the code is checked here, on this PC, and that is all.
                IsBusy = true;
                try
                {
                    SetStatus(U("Welcome_OfflineActivating"), false);
                    LicenseResult offline = _services.Licensing.ActivateOffline(_offlineCode);
                    if (offline.IsSuccess)
                    {
                        CompleteActivation(password);
                        return;
                    }
                    KeyError = U("Welcome_OfflineRefused") + offline.Message;
                    SetStatus(string.Empty, false);
                }
                catch (Exception ex)
                {
                    _services.Logger.Error("Offline activation failed unexpectedly.", ex);
                    SetStatus(U("Welcome_TechError"), true);
                }
                finally
                {
                    IsBusy = false;
                }
                return;
            }

            IsBusy = true;
            try
            {
                // 1) Online account (for the owner's Admin panel). Blocks ONLY on issues the
                //    customer must fix here (offline, weak password, bad email, wrong password
                //    for an existing account). A pending email confirmation or a mail
                //    rate-limit NEVER blocks the license — that was the original activation bug.
                if (await EnsureOnlineAccountAsync(password).ConfigureAwait(true) == AccountStep.Blocked)
                {
                    return;
                }

                // 2) Activate the license — the real gate.
                SetStatus(U("Welcome_Activating"), false);
                LicenseResult result = await _services.Licensing
                    .ActivateAsync(LicenseKeyFormatter.Canonical(_licenseKey), _company.Trim(), _email.Trim(), CancellationToken.None)
                    .ConfigureAwait(true);

                if (result.IsSuccess)
                {
                    CompleteActivation(password);
                    return;
                }

                // Re-activating the SAME poste that is already activated: a device_in_use /
                // device_mismatch from the server just means the license is already bound to
                // THIS machine — the legitimate poste must never be blocked by it.
                if ((result.Kind == LicenseResultKind.DeviceInUse || result.Kind == LicenseResultKind.DeviceMismatch)
                    && (_services.ActivationState.IsActivated || _services.Licensing.HasStoredLicense))
                {
                    _services.Logger.Info("Re-activation on the same already-activated device — accepted (" + result.Kind + ").");
                    CompleteActivation(password);
                    return;
                }

                ShowActivationError(result);
            }
            catch (Exception ex)
            {
                _services.Logger.Error("Activation flow failed unexpectedly.", ex);
                SetStatus(U("Welcome_TechError"), true);
            }
            finally
            {
                IsBusy = false;
            }
        }

        /// <summary>
        /// Finalises a successful (or same-device) activation: records the "activated" marker
        /// so the poste is never re-asked for its license, saves the local account, and opens.
        /// </summary>
        private void CompleteActivation(string password)
        {
            _services.ActivationState.MarkActivated();

            try
            {
                _services.CustomerAccount.Register(_email.Trim(), _company.Trim(), password);
            }
            catch (Exception ex)
            {
                _services.Logger.Warn("Local account save failed (license is still active): " + ex.Message);
            }

            SetStatus(U("Welcome_Activated"), false);

            // 1.62.0: a reinstall with the old PC's backup puts it back, then the program opens again on it.
            if (HasBackup)
            {
                OptiPaie.Core.Primitives.Result restored;
                try { restored = _services.Backup.Restore(_backupPath); }
                catch (Exception ex) { restored = OptiPaie.Core.Primitives.Result.Fail(ex.Message); }

                if (restored.IsSuccess)
                {
                    _services.Logger.Info("Reinstall: the old PC's backup was put back: " + System.IO.Path.GetFileName(_backupPath));
                    if (RestartRequested != null) { RestartRequested(); return; }
                }
                else
                {
                    _services.Logger.Warn("Reinstall: backup not put back: " + restored.Error);
                    System.Windows.MessageBox.Show(string.Format(U("First_RestoreFailed"), OptiPaie.Desktop.Localization.ServiceText.Show(restored.Error)), ProductName,
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                }
            }

            CloseRequested?.Invoke(true);
        }

        private bool ValidateActivateInputs(string password)
        {
            bool ok = true;

            if (string.IsNullOrWhiteSpace(_email)) { EmailError = U("Welcome_EmailRequired"); ok = false; }
            else if (!LooksLikeEmail(_email)) { EmailError = U("Welcome_EmailInvalid"); ok = false; }

            if (string.IsNullOrEmpty(password)) { PasswordError = U("Welcome_PasswordRequired"); ok = false; }
            else if (password.Length < 6) { PasswordError = U("Welcome_PasswordShort"); ok = false; }

            if (string.IsNullOrWhiteSpace(_company)) { CompanyError = U("Welcome_CompanyRequired"); ok = false; }

            if (!UsesOfflineCode && !LicenseKeyFormatter.IsComplete(_licenseKey)) { KeyError = U("Welcome_KeyIncomplete"); ok = false; }

            return ok;
        }

        private async Task<AccountStep> EnsureOnlineAccountAsync(string password)
        {
            if (!_auth.IsConfigured)
            {
                return AccountStep.Proceed; // no backend configured — local-only account is enough
            }

            SetStatus(U("Welcome_CreatingAccount"), false);
            AuthResult ar = await _auth.SignUpAsync(_email.Trim(), password, _company.Trim(), CancellationToken.None).ConfigureAwait(true);

            switch (ar.Kind)
            {
                case AuthErrorKind.None:
                    return AccountStep.Proceed;

                case AuthErrorKind.Offline:
                    // Do NOT block on the account step. The license activation below is the
                    // real connectivity test: if there is genuinely no network, ActivateAsync
                    // reports it; if the account call merely hiccuped, activation still works.
                    _services.Logger.Info("Online account step skipped (offline/transport); proceeding to license activation.");
                    return AccountStep.Proceed;

                case AuthErrorKind.WeakPassword:
                    PasswordError = U("Welcome_PasswordShort");
                    return AccountStep.Blocked;

                case AuthErrorKind.InvalidEmail:
                    EmailError = U("Welcome_EmailInvalid");
                    return AccountStep.Blocked;

                case AuthErrorKind.AlreadyExists:
                    // Same customer re-activating (new machine / reinstall) is normal —
                    // verify ownership by signing in with the password they just typed.
                    AuthResult si = await _auth.SignInAsync(_email.Trim(), password, CancellationToken.None).ConfigureAwait(true);
                    if (si.Success || si.Kind == AuthErrorKind.EmailNotConfirmed || si.Kind == AuthErrorKind.RateLimited)
                    {
                        return AccountStep.Proceed;
                    }
                    if (si.Kind == AuthErrorKind.InvalidCredentials)
                    {
                        PasswordError = U("Welcome_EmailTaken");
                        return AccountStep.Blocked;
                    }
                    // Offline (or any other transport issue) here must NOT block: fall through
                    // to license activation, which is the authoritative connectivity check.
                    return AccountStep.Proceed;

                default:
                    // Email-confirmation pending, rate-limited, or any other soft issue must
                    // NOT block the license. Log and carry on to activation.
                    _services.Logger.Info("Online account step non-blocking (" + ar.Kind + "): " + ar.Message);
                    return AccountStep.Proceed;
            }
        }

        private void ShowActivationError(LicenseResult result)
        {
            // Every activation refusal is written to the persistent log (not only shown).
            _services.Logger.Warn("Activation refused: " + result.Kind + " — " + result.Message);

            switch (result.Kind)
            {
                case LicenseResultKind.InvalidKey:
                case LicenseResultKind.KeyInvalid:
                case LicenseResultKind.KeyUsed:
                case LicenseResultKind.KeyExpired:
                case LicenseResultKind.KeyRevoked:
                case LicenseResultKind.KeyWrongLicense:
                case LicenseResultKind.DeviceInUse:
                case LicenseResultKind.DeviceMismatch:
                case LicenseResultKind.WrongProduct:
                case LicenseResultKind.UnknownProduct:
                    // Key/device problems belong under the license-key field.
                    KeyError = U("Welcome_KeyRefused") + (string.IsNullOrWhiteSpace(result.Message) ? string.Empty : " " + OptiPaie.Desktop.Localization.ServiceText.Show(result.Message));
                    break;

                case LicenseResultKind.Offline:
                    SetStatus(U("Welcome_ActivateNoInternet"), true);
                    break;

                default:
                    SetStatus(U("Welcome_ActivateFailed") + (string.IsNullOrWhiteSpace(result.Message) ? string.Empty : " " + OptiPaie.Desktop.Localization.ServiceText.Show(result.Message)), true);
                    break;
            }
        }

        private void StartTrial()
        {
            TrialInfo info = _services.Trial.StartTrial();
            if (info.IsActive) { CloseRequested?.Invoke(true); return; }
            SetStatus(U("Welcome_TrialExpiredStatus"), true);
        }

        private void ClearErrors()
        {
            EmailError = string.Empty;
            PasswordError = string.Empty;
            CompanyError = string.Empty;
            KeyError = string.Empty;
        }

        private void SetStatus(string message, bool isError)
        {
            IsError = isError;
            StatusMessage = message;
            Raise(nameof(HasStatus));
        }

        private static bool LooksLikeEmail(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            int at = value.IndexOf('@');
            int dot = value.LastIndexOf('.');
            return at > 0 && dot > at + 1 && dot < value.Length - 1;
        }

        private static string Setting(string key)
        {
            try { return ConfigurationManager.AppSettings[key] ?? string.Empty; }
            catch { return string.Empty; }
        }
    }
}
