using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Licensing;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Updates;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Desktop.Views;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>Settings: language (live RTL switch), legal rate (read-only), backup/restore, license.</summary>
    public sealed class SettingsViewModel : ObservableObject, IActivable
    {
        private readonly AppServices _services;
        private string _language;
        private string _cnasRateText = string.Empty;
        private string _versionText = string.Empty;

        private string _accessStateText = string.Empty;
        private string _customerText = string.Empty;
        private string _licenseTypeText = string.Empty;
        private string _productText = "OptiPaie PRO";
        private string _licenseKeyText = string.Empty;
        private string _expirationText = string.Empty;
        private string _activatedText = string.Empty;
        private string _deviceIdText = string.Empty;
        private string _modulesText = string.Empty;
        private string _lastUpdateCheckText = OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? "آخر تحقق: لم يتم بعد" : "Dernière vérification : jamais";

        public SettingsViewModel(AppServices services)
        {
            _services = services;

            Languages = new List<EnumOption>
            {
                new EnumOption("fr", "Français"),
                new EnumOption("ar", "العربية")
            };

            BackupCommand = new RelayCommand(Backup);
            ToggleDiagnosticCommand = new RelayCommand(ToggleDiagnostic);
            SaveDiagnosticCommand = new RelayCommand(SaveDiagnostic);
            RestoreCommand = new RelayCommand(Restore);
            RenewCommand = new RelayCommand(RenewLicense);
            DeactivateCommand = new RelayCommand(DeactivateDevice);
            CheckUpdatesCommand = new RelayCommand(CheckUpdates);
            PayPeriod = new PayPeriodCardViewModel(services);
            ToggleLegalDeductionsCommand = new RelayCommand(ToggleLegalDeductions, () => CanEditLegalDeductions);
            SyncLicenseCommand = new RelayCommand(SyncLicense, () => !IsSyncingLicense);
            RemoveDemoCommand = new RelayCommand(RemoveDemo, () => CanRemoveDemo);
        }

        // -- Trial demo company removal --------------------------------------
        private bool _canRemoveDemo;
        private string _demoCompanyText = string.Empty;

        /// <summary>
        /// True only for an administrator AND when the trial demo company is positively identified
        /// (flag, or full fingerprint + exact roster). Otherwise the block is not shown at all.
        /// </summary>
        public bool CanRemoveDemo { get => _canRemoveDemo; private set => Set(ref _canRemoveDemo, value); }

        public string DemoCompanyText { get => _demoCompanyText; private set => Set(ref _demoCompanyText, value); }

        public ICommand RemoveDemoCommand { get; }

        /// <summary>The preview + confirmation. Replaceable so the flow can be exercised headless.</summary>
        public Func<DemoRemovalPreviewViewModel, bool> ConfirmDemoRemoval { get; set; } = preview =>
        {
            var window = new DemoRemovalWindow { DataContext = preview, Owner = Application.Current?.MainWindow };
            return window.ShowDialog() == true;
        };

        /// <summary>Shows the outcome. Replaceable so the flow can be exercised headless.</summary>
        public Action<string> ShowDemoMessage { get; set; } = message => Dialogs.Info(message, "Démonstration · العرض التجريبي");

        private void RefreshDemo()
        {
            OptiPaie.Services.DemoCompanyInfo demo = null;
            if (_services.DemoData != null && ScreenAccess.CanEdit(_services, "settings"))
            {
                try { demo = _services.DemoData.FindDemoCompany(); }
                catch (Exception ex) { _services.Logger?.Warn("Demo detection failed: " + ex.Message); }
            }

            DemoCompanyText = demo != null ? demo.Name : string.Empty;
            CanRemoveDemo = demo != null;
            CommandManager.InvalidateRequerySuggested();
        }

        private void RemoveDemo()
        {
            var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            OptiPaie.Services.DemoDeletionPreview preview = _services.DemoData.Preview();
            if (preview == null)
            {
                ShowDemoMessage(t["Demo_NotFound"]);
                RefreshDemo();
                return;
            }

            // The preview window shows the counts and, when the demo is the only company, the refusal
            // (its Delete button is then disabled). The service re-checks everything anyway.
            if (!ConfirmDemoRemoval(new DemoRemovalPreviewViewModel(preview, _services.Localization.IsRightToLeft)) ||
                preview.IsOnlyCompany)
            {
                return;
            }

            Result<OptiPaie.Services.DemoDeletionOutcome> result;
            try
            {
                result = _services.DemoData.Delete();
            }
            catch (OptiPaie.Core.Security.AccessDeniedException)
            {
                Dialogs.Error(t["Legal_ReadOnly"]);
                return;
            }

            if (result.IsFailure)
            {
                Dialogs.Error(result.Error);
                RefreshDemo();
                return;
            }

            long deleted = result.Value.Deleted.Where(r => r.Table != "Candidates.HiredEmployeeId").Sum(r => r.Rows);
            ShowDemoMessage(string.Format(CultureInfo.InvariantCulture, t["Demo_Done"],
                deleted.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")), result.Value.BackupPath));

            // If the demo was the open company, switch to the remaining one (the shell rebuilds itself
            // on an active-company change, so no screen keeps a byte of the removed company).
            CompanyContext companies = _services.CompanyContext;
            bool wasActive = companies.ActiveId == preview.Company.Id;
            companies.Reload();
            if (wasActive && result.Value.RemainingCompanyId.HasValue)
            {
                Company target = companies.Companies.FirstOrDefault(c => c.Id == result.Value.RemainingCompanyId.Value);
                if (target != null) companies.Active = target;
            }

            RefreshDemo();
        }

        // -- IRG / CNAS switch ------------------------------------------------
        private bool _legalDeductionsOn = true;
        private bool _canEditLegalDeductions;

        /// <summary>Current value of the IRG/CNAS setting (fail-safe read: anything but OFF is ON).</summary>
        public bool LegalDeductionsOn { get => _legalDeductionsOn; private set => Set(ref _legalDeductionsOn, value); }

        /// <summary>Administrators only (Permission.ManageSettings). Everyone else sees it read-only.</summary>
        public bool CanEditLegalDeductions { get => _canEditLegalDeductions; private set => Set(ref _canEditLegalDeductions, value); }

        public ICommand ToggleLegalDeductionsCommand { get; }

        /// <summary>
        /// Asks before switching OFF (new payslips only; saved ones never change). Replaceable so the
        /// flow can be exercised headless; defaults to the themed confirmation window.
        /// </summary>
        public Func<bool> ConfirmTurnOff { get; set; } = () =>
        {
            var window = new LegalDeductionsConfirmWindow { Owner = Application.Current?.MainWindow };
            return window.ShowDialog() == true;
        };

        private void RefreshLegalDeductions()
        {
            LegalDeductionsOn = _services.ConfigurationService.GetLegalDeductionsEnabled();
            CanEditLegalDeductions = ScreenAccess.CanEdit(_services, "settings");
        }

        private void ToggleLegalDeductions()
        {
            bool target = !LegalDeductionsOn;
            if (!target && !ConfirmTurnOff()) return; // turning OFF needs a confirmation; ON does not

            try
            {
                Result result = _services.ConfigurationService.SetLegalDeductionsEnabled(target);
                if (result.IsFailure) Dialogs.Error(result.Error);
            }
            catch (OptiPaie.Core.Security.AccessDeniedException)
            {
                Dialogs.Error(OptiPaie.Desktop.Localization.TranslationSource.Instance["Legal_ReadOnly"]);
            }

            RefreshLegalDeductions(); // always re-read what is actually stored
        }

        /// <summary>1.67.0: the card « Période de paie » of the company on screen.</summary>
        public PayPeriodCardViewModel PayPeriod { get; }

        // -- 1.63.0: employees « sans contrat » - one card, one line per setting, each with its sentence --------

        /// <summary>The settings of the card « Employés sans contrat », in the order of <see cref="OptiPaie.Services.WithoutContractRules.All"/>.</summary>
        public System.Collections.ObjectModel.ObservableCollection<WithoutContractSettingRow> WithoutContractSettings { get; }
            = new System.Collections.ObjectModel.ObservableCollection<WithoutContractSettingRow>();

        /// <summary>What is never a setting: the official declarations he is always out of.</summary>
        public string WithoutContractAlwaysOut => _services.Localization != null && _services.Localization.IsRightToLeft
            ? "دائمًا خارج التصريحات الرسمية: DAC وDAS وحركات CNAS وATS/DRT وCACOBATPH ومجاميع IRG/CNAS للشهر."
            : "Toujours hors des déclarations officielles : DAC, DAS, mouvements CNAS, ATS/DRT, CACOBATPH et totaux IRG/CNAS du mois.";

        private void RefreshWithoutContract()
        {
            WithoutContractSettings.Clear();
            OptiPaie.Services.WithoutContractRules rules = _services.WithoutContractRules;
            if (rules == null) return;
            bool arabic = _services.Localization != null && _services.Localization.IsRightToLeft;
            bool canEdit = ScreenAccess.CanEdit(_services, "settings");
            foreach (OptiPaie.Services.WithoutContractRule r in OptiPaie.Services.WithoutContractRules.All)
                WithoutContractSettings.Add(new WithoutContractSettingRow(rules, r, arabic, canEdit));
            Raise(nameof(WithoutContractAlwaysOut));
        }

        public List<EnumOption> Languages { get; }

        public string Language
        {
            get => _language;
            set { if (Set(ref _language, value)) ApplyLanguage(value); }
        }

        /// <summary>1.64.0: what the employee CNAS rate is, in one sentence (with the rate in force).</summary>
        public string CnasRateHint
        {
            get => _cnasRateHint;
            private set => Set(ref _cnasRateHint, value);
        }
        private string _cnasRateHint;

        public string CnasRateText
        {
            get => _cnasRateText;
            private set => Set(ref _cnasRateText, value);
        }

        public string VersionText
        {
            get => _versionText;
            private set => Set(ref _versionText, value);
        }

        public ICommand BackupCommand { get; }

        // 1.64.3 « Diagnostic de lenteur »: on with one click, writes section-change times and how the PC draws (no
        // names, no salaries) to a small file the customer saves and sends.
        public bool DiagnosticOn => OptiPaie.Desktop.Diagnostics.ClickDiagnostic.Enabled;
        public ICommand ToggleDiagnosticCommand { get; }
        public ICommand SaveDiagnosticCommand { get; }

        private void ToggleDiagnostic()
        {
            OptiPaie.Desktop.Diagnostics.ClickDiagnostic.Enabled = !OptiPaie.Desktop.Diagnostics.ClickDiagnostic.Enabled;
            Raise(nameof(DiagnosticOn));
        }

        private void SaveDiagnostic()
        {
            var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            string source = OptiPaie.Desktop.Diagnostics.ClickDiagnostic.LogFile;
            if (!System.IO.File.Exists(source)) { Dialogs.Info(t["Diag_NoFile"]); return; }
            var dialog = new SaveFileDialog
            {
                FileName = "diagnostic-lenteur-" + System.DateTime.Now.ToString("yyyy-MM-dd-HHmm", System.Globalization.CultureInfo.InvariantCulture) + ".txt",
                Filter = t["Diag_FileFilter"] + " (*.txt)|*.txt",
                InitialDirectory = System.Environment.GetFolderPath(System.Environment.SpecialFolder.Desktop)
            };
            if (dialog.ShowDialog() != true) return;
            try
            {
                System.IO.File.Copy(source, dialog.FileName, true);
                Dialogs.Info(t["Diag_Saved"] + "\r\n" + dialog.FileName);
            }
            catch (System.Exception ex) { Dialogs.ErrorQuiet(OptiPaie.Desktop.Localization.TranslationSource.Instance["Common_ActionFailed"], ex); }
        }
        public ICommand RestoreCommand { get; }
        public ICommand RenewCommand { get; }
        public ICommand DeactivateCommand { get; }
        public ICommand CheckUpdatesCommand { get; }

        // -- License page bindings --------------------------------------------
        public string AccessStateText { get => _accessStateText; private set => Set(ref _accessStateText, value); }
        public string CustomerText { get => _customerText; private set => Set(ref _customerText, value); }
        public string LicenseTypeText { get => _licenseTypeText; private set => Set(ref _licenseTypeText, value); }
        public string ProductText { get => _productText; private set => Set(ref _productText, value); }
        public string LicenseKeyText { get => _licenseKeyText; private set => Set(ref _licenseKeyText, value); }
        public string ExpirationText { get => _expirationText; private set => Set(ref _expirationText, value); }
        public string ActivatedText { get => _activatedText; private set => Set(ref _activatedText, value); }
        public string DeviceIdText { get => _deviceIdText; private set => Set(ref _deviceIdText, value); }
        public string ModulesText { get => _modulesText; private set => Set(ref _modulesText, value); }
        public string LastUpdateCheckText { get => _lastUpdateCheckText; private set => Set(ref _lastUpdateCheckText, value); }

        public void OnActivated()
        {
            _language = _services.Localization.CurrentLanguage;
            Raise(nameof(Language));

            decimal rate = _services.ConfigurationService.GetCnasEmployeeRate();
            CnasRateText = (rate * 100m).ToString("0.##", CultureInfo.InvariantCulture) + " %";
            CnasRateHint = string.Format(_services.Localization.GetString("Settings_CnasRateHint"), CnasRateText);

            // The PRODUCT version (AssemblyInformationalVersion, e.g. "1.33.0"), NOT the AssemblyVersion
            // which is frozen at 1.8.0.0 for binding stability. Same source as the update system, so the
            // footer and the update dialog always agree — support gets the real installed version.
            VersionText = string.Format(T("Settings_VersionLine"), OptiPaie.Core.Updates.AppVersion.CurrentProduct());

            RefreshLegalDeductions();
            PayPeriod.Load();
            RefreshWithoutContract();
            RefreshLicense();
            RefreshDemo();
            RefreshPreUpdateBackups();
        }

        // -- 1.51.0: the backups taken before each update, restorable in one click ------------------
        public sealed class PreUpdateBackup
        {
            public string Path { get; set; }
            public string Label { get; set; }
            public DateTime TakenAt { get; set; }
        }

        public System.Collections.ObjectModel.ObservableCollection<PreUpdateBackup> PreUpdateBackups { get; } =
            new System.Collections.ObjectModel.ObservableCollection<PreUpdateBackup>();

        public bool HasPreUpdateBackups => PreUpdateBackups.Count > 0;

        private ICommand _restorePreUpdateCommand;
        public ICommand RestorePreUpdateCommand => _restorePreUpdateCommand ??
            (_restorePreUpdateCommand = new RelayCommand(p => RestorePreUpdate(p as PreUpdateBackup)));

        private void RefreshPreUpdateBackups()
        {
            PreUpdateBackups.Clear();
            try
            {
                string dir = _services.Configuration?.BackupDirectory;
                if (!string.IsNullOrEmpty(dir) && System.IO.Directory.Exists(dir))
                {
                    var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
                    foreach (string f in System.IO.Directory.GetFiles(dir, "pre-migration-v*.db"))
                    {
                        // pre-migration-v47-20261202-191714.db
                        string name = System.IO.Path.GetFileNameWithoutExtension(f);
                        string[] parts = name.Split('-');
                        DateTime at = System.IO.File.GetLastWriteTime(f);
                        if (parts.Length >= 4 && DateTime.TryParseExact(parts[3] + parts[4 < parts.Length ? 4 : 3], "yyyyMMddHHmmss",
                                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed))
                            at = parsed;
                        PreUpdateBackups.Add(new PreUpdateBackup
                        {
                            Path = f,
                            TakenAt = at,
                            Label = string.Format(CultureInfo.GetCultureInfo("fr-FR"), t["Settings_PreUpdateItem"], at.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))
                        });
                    }

                    var sorted = PreUpdateBackups.OrderByDescending(b => b.TakenAt).ToList();
                    PreUpdateBackups.Clear();
                    foreach (PreUpdateBackup b in sorted) PreUpdateBackups.Add(b);
                }
            }
            catch (Exception ex)
            {
                _services.Logger?.Warn("Pre-update backups list: " + ex.Message);
            }

            Raise(nameof(HasPreUpdateBackups));
        }

        private void RestorePreUpdate(PreUpdateBackup b)
        {
            if (b == null) return;
            var t = OptiPaie.Desktop.Localization.TranslationSource.Instance;
            if (!Dialogs.Confirm(string.Format(CultureInfo.GetCultureInfo("fr-FR"), t["Settings_PreUpdateConfirm"], b.TakenAt.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture))))
                return;

            Result result = _services.Backup.Restore(b.Path);
            if (result.IsSuccess) Dialogs.Info("Restauration effectuée. Veuillez redémarrer l'application. · تمّ الاسترجاع. أعد تشغيل البرنامج.");
            else Dialogs.Error(result.Error);
        }

        // -- "تحديث الترخيص": force a licence check now ---------------------------
        private bool _isSyncingLicense;

        /// <summary>
        /// Checks the licence with the server immediately (no waiting for the startup / 24 h check), for a
        /// customer who calls while his licence is being upgraded. A Mono ⇄ Multi change is announced by the
        /// shell (one place for every check); this reports the check itself. Offline/failure never changes
        /// the entitlement.
        /// </summary>
        public ICommand SyncLicenseCommand { get; }

        public bool IsSyncingLicense
        {
            get => _isSyncingLicense;
            private set { if (Set(ref _isSyncingLicense, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        /// <summary>Shows the check report. Replaceable so the flow can be exercised headless.</summary>
        public Action<string> ShowLicenseReport { get; set; } = message => Dialogs.Info(message, (OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft ? "الترخيص" : "Licence"));

        /// <summary>Completes when the last licence check finished (lets a test await the button).</summary>
        public System.Threading.Tasks.Task LastLicenseSync { get; private set; } = System.Threading.Tasks.Task.CompletedTask;

        private void SyncLicense() => LastLicenseSync = SyncLicenseAsync();

        private async System.Threading.Tasks.Task SyncLicenseAsync()
        {
            if (IsSyncingLicense) return;
            IsSyncingLicense = true;
            LicenseSnapshot before = _services.Licensing.Current;
            LicenseResult result;
            try
            {
                result = await _services.Licensing.SynchronizeAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _services.Logger?.Warn("Licence refresh failed: " + ex.Message);
                result = LicenseResult.Create(LicenseResultKind.Error, string.Empty, _services.Licensing.Current);
            }
            finally
            {
                IsSyncingLicense = false;
            }

            LicenseSnapshot after = _services.Licensing.Current;
            RefreshLicense();
            if (OptiPaie.Services.Licensing.LicenseScopeChange.Describe(before, after) == null)
                ShowLicenseReport(OptiPaie.Services.Licensing.LicenseScopeChange.RefreshReport(result, before, after));
        }

        private void RefreshLicense()
        {
            AccessEvaluation access = _services.Access.Evaluate();
            LicenseSnapshot lic = access.License ?? LicenseSnapshot.NotActivated();
            TrialInfo trial = access.Trial ?? TrialInfo.NotStarted(); // 1.68.0: never trust a missing part (online user's PC)
            bool licensed = lic.IsActivated;

            switch (access.State)
            {
                case AccessState.Licensed:
                    AccessStateText = OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_StateLicensed"];
                    break;
                case AccessState.Trial:
                    AccessStateText = string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_StateTrial"], trial.RemainingText);
                    break;
                case AccessState.TrialExpired:
                    AccessStateText = OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_StateTrialEnded"];
                    break;
                case AccessState.Locked:
                    AccessStateText = OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_StateLocked"];
                    break;
                default:
                    AccessStateText = OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_StateNone"];
                    break;
            }

            CustomerText = licensed && !string.IsNullOrWhiteSpace(lic.CustomerName) ? lic.CustomerName : "—";
            LicenseTypeText = licensed
                ? OptiPaie.Desktop.Localization.ServiceText.Show(LicenseTypes.DisplayName(lic.Type))
                : (trial.IsActive ? OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_Trial"] : "—");
            LicenseKeyText = licensed ? Mask(lic.LicenseKey) : "—";
            ProductText = "OptiPaie PRO";

            if (licensed)
            {
                ExpirationText = lic.ExpiresAtUtc.HasValue
                    ? lic.ExpiresAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy")
                    : OptiPaie.Desktop.Localization.TranslationSource.Instance["Lic_Permanent"];
                ActivatedText = lic.ActivatedAtUtc.HasValue
                    ? lic.ActivatedAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy")
                    : "—";
                ModulesText = lic.Modules.Count > 0 ? string.Join(", ", lic.Modules.OrderBy(m => m)) : "—";
            }
            else if (trial.IsActive)
            {
                ExpirationText = trial.ExpiresUtc.HasValue
                    ? trial.ExpiresUtc.Value.ToLocalTime().ToString("dd/MM/yyyy")
                    : "—";
                ActivatedText = trial.StartedUtc.HasValue
                    ? trial.StartedUtc.Value.ToLocalTime().ToString("dd/MM/yyyy")
                    : "—";
                ModulesText = T("Settings_TrialProduct");
            }
            else
            {
                ExpirationText = "—";
                ActivatedText = "—";
                ModulesText = "—";
            }

            DeviceIdText = _services.Licensing.DeviceId;

            DateTime? lastCheck = _services.Update != null ? _services.Update.LastCheckUtc : null;
            LastUpdateCheckText = string.Format(T("Settings_LastCheck"),
                lastCheck.HasValue ? lastCheck.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm") : T("Settings_LastCheckNever"));
        }

        /// <summary>1.64.0: the screen's own words in the screen's language.</summary>
        private static string T(string key) => OptiPaie.Desktop.Localization.TranslationSource.Instance[key];

        private static string Mask(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
            {
                return "—";
            }

            int dash = key.IndexOf('-');
            string head = dash > 0 ? key.Substring(0, dash) : key;
            return head + "-•••••-•••••-•••••";
        }

        /// <summary>
        /// Opens the account / activation page (Task 2). The activation window creates the
        /// account and activates a key on first use, or renews with a new key when the annual
        /// license has expired; an already-active, signed-in customer can still enter a
        /// renewal key here. The email is pre-filled from the local account for convenience.
        /// </summary>
        private void RenewLicense()
        {
            var viewModel = new ActivationViewModel(_services, ActivationMode.Activate, _services.CustomerAccount.Email);
            var window = new ActivationWindow
            {
                DataContext = viewModel,
                Owner = Application.Current.MainWindow
            };
            App.ApplyFlowDirection(window);
            viewModel.CloseRequested = ok => window.DialogResult = ok;
            window.ShowDialog();
            RefreshLicense();
        }

        private void DeactivateDevice()
        {
            if (!Dialogs.Confirm(
                "Désactiver la licence sur cet appareil ? Vos données ne seront pas supprimées, " +
                "mais une réactivation sera nécessaire au prochain démarrage."))
            {
                return;
            }

            _services.Licensing.Deactivate();
            RefreshLicense();
            Dialogs.Info("Licence désactivée sur cet appareil. Veuillez redémarrer l'application.");
        }

        private async void CheckUpdates()
        {
            // The PRODUCT version (InformationalVersion) — the SAME field the updater uses — NOT
            // GetName().Version, which was frozen at the 1.8.0.0 placeholder.
            string current = OptiPaie.Core.Updates.AppVersion.CurrentProduct();

            if (_services.Update == null || !_services.Update.IsSupported)
            {
                Dialogs.Info(OptiPaie.Desktop.Localization.TranslationSource.Instance["UpdCheck_NotSupported"] + "\r\n\r\n"
                    + string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["UpdCheck_Current"], current));
                return;
            }

            AppUpdateCheck check = await _services.Update.CheckForUpdatesAsync(CancellationToken.None);
            RefreshLicense();

            if (check.UpdateAvailable)
            {
                ((App)Application.Current).ShowUpdateDialog(check);
            }
            else
            {
                Dialogs.Info(string.Format(OptiPaie.Desktop.Localization.TranslationSource.Instance["UpdCheck_UpToDate"], check.CurrentVersion));
            }
        }

        private void ApplyLanguage(string code)
        {
            if (string.IsNullOrWhiteSpace(code) || code == _services.Localization.CurrentLanguage)
            {
                return;
            }

            _services.Settings.SetLanguage(code);
            _services.Localization.SetLanguage(code);
            App.ApplyFlowDirection(Application.Current.MainWindow);
        }

        private void Backup()
        {
            Result<BackupRecord> result = _services.Backup.Backup(BackupType.Manual);
            if (result.IsSuccess)
            {
                Dialogs.Info("Sauvegarde créée :\r\n" + result.Value.FilePath);
            }
            else
            {
                Dialogs.Error(result.Error);
            }
        }

        private void Restore()
        {
            var dialog = new OpenFileDialog { Filter = "Base OptiPaie (*.db)|*.db", Title = OptiPaie.Desktop.Localization.ServiceText.Show("Restaurer une sauvegarde / استعادة نسخة احتياطية") };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            if (!Dialogs.Confirm("La restauration remplacera les données actuelles. Continuer ?"))
            {
                return;
            }

            Result result = _services.Backup.Restore(dialog.FileName);
            if (result.IsSuccess)
            {
                Dialogs.Info("Restauration effectuée. Veuillez redémarrer l'application.");
            }
            else
            {
                Dialogs.Error(result.Error);
            }
        }
    }

    /// <summary>1.63.0: one setting of the card « Employés sans contrat »: its title, its one sentence, its box.</summary>
    public sealed class WithoutContractSettingRow : ObservableObject
    {
        private readonly OptiPaie.Services.WithoutContractRules _rules;
        private readonly OptiPaie.Services.WithoutContractRule _rule;
        private bool _isOn;

        public WithoutContractSettingRow(OptiPaie.Services.WithoutContractRules rules, OptiPaie.Services.WithoutContractRule rule, bool arabic, bool canEdit)
        {
            _rules = rules; _rule = rule;
            Title = arabic ? rule.TitleAr : rule.TitleFr;
            Sentence = arabic ? rule.SentenceAr : rule.SentenceFr;
            CanEdit = canEdit;
            _isOn = rules.IsOn(rule.Key);
        }

        public string Key => _rule.Key;
        public string Title { get; }
        public string Sentence { get; }
        public bool CanEdit { get; }

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value) return;
                try { _rules.Set(_rule.Key, value); }
                catch (OptiPaie.Core.Security.AccessDeniedException)
                {
                    Dialogs.Error(OptiPaie.Desktop.Localization.TranslationSource.Instance["Legal_ReadOnly"]);
                }
                catch (Exception ex) { Dialogs.ErrorQuiet(OptiPaie.Desktop.Localization.TranslationSource.Instance["Common_ActionFailed"], ex); }
                _isOn = _rules.IsOn(_rule.Key); // always what is actually stored
                Raise();
            }
        }
    }
}
