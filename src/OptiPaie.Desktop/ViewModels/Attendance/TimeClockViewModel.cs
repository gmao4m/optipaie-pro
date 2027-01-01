using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// 1.57.0 — « Lier une pointeuse » : the one window behind the one button of the attendance screen.
    /// Four steps: devices (search / link / USB file), matching, the working week, the import (dry run,
    /// preview, save). Nothing is read from the network before the user opens this window; nothing is
    /// written to the attendance before the user presses « Enregistrer ».
    /// </summary>
    public sealed class TimeClockViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly ITimeClockService _clock;
        private readonly long _companyId;
        private int _step;
        private bool _busy;
        private string _status;

        internal static string L(string key) => TranslationSource.Instance[key];
        internal bool Arabic => string.Equals(_services.Localization?.CurrentLanguage, "ar", StringComparison.OrdinalIgnoreCase);

        /// <summary>A service sentence « français / عربي » reduced to the screen's language.</summary>
        internal string One(string bilingual)
        {
            if (string.IsNullOrEmpty(bilingual)) return bilingual;
            var parts = bilingual.Split(new[] { Environment.NewLine, "\n" }, StringSplitOptions.RemoveEmptyEntries)
                                 .Select(line =>
                                 {
                                     int i = line.IndexOf(" / ", StringComparison.Ordinal);
                                     return i < 0 ? line : (Arabic ? line.Substring(i + 3) : line.Substring(0, i));
                                 });
            return string.Join(Environment.NewLine, parts);
        }

        public TimeClockViewModel(AppServices services, ITimeClockService clock, long companyId)
        {
            _services = services;
            _clock = clock;
            _companyId = companyId;

            GoCommand = new RelayCommand(p => Step = Convert.ToInt32(p, CultureInfo.InvariantCulture));
            SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => !Busy);
            ProbeCommand = new RelayCommand(() => _ = ProbeAsync(), () => !Busy && !string.IsNullOrWhiteSpace(TypedAddress));
            ShowAddressCommand = new RelayCommand(() => ShowAddress = true);
            LinkCommand = new RelayCommand(p => Link(p as FoundDevice), p => p is FoundDevice f && !f.Linked);
            ReadCommand = new RelayCommand(p => _ = ReadAsync(p as LinkedDevice), p => !Busy);
            ReadAllCommand = new RelayCommand(() => _ = ReadAllAsync(), () => !Busy && Devices.Count > 0);
            SetClockCommand = new RelayCommand(p => _ = SetClockAsync(p as LinkedDevice), p => !Busy);
            RemoveCommand = new RelayCommand(p => Remove(p as LinkedDevice));
            FileCommand = new RelayCommand(OpenFile, () => !Busy);
            SendReportCommand = new RelayCommand(() => _ = SendReportAsync(), () => ConsentPending && !_sending);
            NoThanksCommand = new RelayCommand(NoThanks, () => ConsentPending);
            CopyReportCommand = new RelayCommand(CopyReport, () => _attemptReport?.SavedText != null);
            SaveReportCommand = new RelayCommand(SaveReport, () => _attemptReport?.SavedText != null);
            ContinueCommand = new RelayCommand(() => Step = 1, () => AttemptCanContinue);
            RetryCommand = new RelayCommand(Retry, () => !Busy && _retry != null);
            ApplyMappingCommand = new RelayCommand(ApplyMapping, () => PendingFile != null);
            CancelMappingCommand = new RelayCommand(() => PendingFile = null);

            ConfirmCommand = new RelayCommand(p => Confirm(p as MatchItem), p => p is MatchItem m && m.CanConfirm);
            AssignCommand = new RelayCommand(p => Assign(p as MatchItem), p => p is MatchItem m && m.Chosen != null);
            CreateCommand = new RelayCommand(p => CreateEmployee(p as MatchItem), p => p is MatchItem);
            IgnoreCommand = new RelayCommand(p => Ignore(p as MatchItem), p => p is MatchItem);
            UndoCommand = new RelayCommand(p => Undo(p as MatchItem), p => p is MatchItem);
            NotHimCommand = new RelayCommand(p => NotHim(p as MatchItem), p => p is MatchItem m && m.Row.Verdict.EmployeeId.HasValue);

            Week = new WeekEditor(this);
            SaveWeekCommand = new RelayCommand(SaveWeek);
            AddOverrideCommand = new RelayCommand(() => Week.AddOverride());
            RemoveOverrideCommand = new RelayCommand(p => Week.RemoveOverride(p as OverrideRow));
            AddPersonCommand = new RelayCommand(() => Week.AddPerson(), () => Week.PersonToAdd != null);
            RemovePersonCommand = new RelayCommand(p => Week.RemovePerson(p as PersonRow));

            DateTime today = DateTime.Today;
            _from = today.Day <= 5 ? new DateTime(today.Year, today.Month, 1).AddMonths(-1) : new DateTime(today.Year, today.Month, 1);
            _to = today.AddDays(-1);
            if (_to < _from) _to = _from;
            _dryRunDate = _to;
            DryRunCommand = new RelayCommand(() => RunPreview(true), () => !Busy && HasReadings);
            PreviewCommand = new RelayCommand(() => RunPreview(false), () => !Busy && HasReadings && (DryRunDone || ImportedBefore));
            SaveCommand = new RelayCommand(Save, () => !Busy && Preview != null && !PreviewIsDryRun && Preview.ToWrite > 0);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
            PullCommand = new RelayCommand(() => _ = PullAsync(), () => !Busy && !Pulling);
            InsertCommand = new RelayCommand(Insert, () => !Busy && !Pulling && Preview != null && !PreviewIsDryRun && Preview.ToWrite > 0);
            LinkUnknownCommand = new RelayCommand(p => Assign(p as MatchItem), p => p is MatchItem m && m.Chosen != null);
            ShowAllCommand = new RelayCommand(ShowAll, () => !Pulling);
            InsertLastMonthCommand = new RelayCommand(InsertLastMonth, () => !Busy && !Pulling && _history?.Newest != null);
            ShiftCommand = new RelayCommand(() => _ = ShiftAsync(true), () => !Busy && !Pulling && ShiftDevice != null);
            UnshiftCommand = new RelayCommand(() => _ = ShiftAsync(false), () => !Busy && !Pulling && ShiftedDevice != null);
            DiagnosticCommand = new RelayCommand(() => _ = DiagnosticAsync(), () => !_diagnosing);
            SettingsCommand = new RelayCommand(OpenSettings);
            RevertCommand = new RelayCommand(p => _ = RevertAsync(p as ResultRow), p => p is ResultRow r && r.IsHand && !Busy && !Pulling);
            _tick = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _tick.Tick += (s, e) => { _seconds++; Raise(nameof(PullText)); };

            ImportedBefore = _clock.HasImportedBefore(_companyId);
            LoadDevices();
            Week.Load(_clock.GetSetup(_companyId, DateTime.Today), _clock.FirstOpenDay(_companyId), Employees());
        }

        public Action RequestClose { get; set; }

        /// <summary>Opened by the button: search at once when no device is linked yet (it is what the user came for).</summary>
        public void Start()
        {
            OptiPaie.Desktop.Composition.PointageSync.WindowOpen = true;
            if (Devices.Count == 0) { _ = SearchAsync(); return; }
            // 1.70.0 — a linked device is read at once (read only, the line is let go right after): the window opens on
            // what it holds — people, punches, the oldest and the newest — before anything is pressed.
            _ = ShowKeptAsync();
            _ = PullAsync();
        }

        /// <summary>
        /// 1.58.0 — the window is closing: every device call still running is cancelled at once (its line is
        /// closed). The window never waits for a device.
        /// </summary>
        public void Cancel()
        {
            _closed = true;
            OptiPaie.Desktop.Composition.PointageSync.WindowOpen = false;
            try { _life.Cancel(); } catch (Exception) { }
        }

        private readonly CancellationTokenSource _life = new CancellationTokenSource();
        private volatile bool _closed;

        /// <summary>1.58.0 — runs device work off the main thread. Whatever happens there, nothing reaches the screen as an error.</summary>
        private static async Task<T> OffThread<T>(Func<T> work, Func<T> onError)
        {
            try { return await Task.Run(work).ConfigureAwait(true); }
            catch (Exception) { return onError(); }
        }

        // ------------------------------------------------------------------ steps

        public int Step
        {
            get => _step;
            set
            {
                if (!Set(ref _step, value)) return;
                Raise(nameof(IsDevices)); Raise(nameof(IsMatching)); Raise(nameof(IsWeek)); Raise(nameof(IsImport)); Raise(nameof(IsNotDevices));
                if (value == 1) RefreshMatches();
            }
        }

        public bool IsDevices => Step == 0;
        /// <summary>1.71.0 — in a detailed step: the « Retour » button brings her back to the one screen.</summary>
        public bool IsNotDevices => Step != 0;
        public string BackText => One("← Retour à la pointeuse / ← العودة إلى جهاز البصمة");
        public string DetailedText => One("Étapes détaillées / الخطوات المفصلة");
        public string SettingsText => One("Réglages du pointage (heure d'arrivée, semaine, pointeuses…) / إعدادات الحضور (ساعة الوصول، الأسبوع، الأجهزة…)");
        public string WeekMovedText => One("La semaine de travail, l'heure d'arrivée et la tolérance se règlent maintenant à un seul endroit : « Réglages du pointage ». / أسبوع العمل وساعة الوصول والتسامح تُضبط الآن في مكان واحد: « إعدادات الحضور ».");
        private bool _advancedOpen;
        /// <summary>1.71.0 — « Options avancées », collapsed when the window opens.</summary>
        public bool AdvancedOpen { get => _advancedOpen; set => Set(ref _advancedOpen, value); }
        public ICommand SettingsCommand { get; }
        public ICommand RevertCommand { get; }

        /// <summary>« Réglages du pointage », from inside the device window. The week and the table are read again after.</summary>
        private void OpenSettings()
        {
            try
            {
                var vm = new PointageSettingsViewModel(_services, _clock, _companyId);
                var win = new OptiPaie.Desktop.Views.PointageSettingsWindow { DataContext = vm };
                if (System.Windows.Application.Current?.Windows.OfType<System.Windows.Window>().FirstOrDefault(x => x.IsActive) is System.Windows.Window owner) win.Owner = owner;
                OptiPaie.Desktop.App.ApplyFlowDirection(win);
                vm.RequestClose = () => win.Close();
                win.ShowDialog();
            }
            catch (Exception ex) { _services.Logger?.Error("Pointage settings", ex); }
            Week.Load(_clock.GetSetup(_companyId, DateTime.Today), _clock.FirstOpenDay(_companyId), Employees());
            Preview = null;
            if (HasResult) { _ = ShowHistoryAsync(); RefreshInsert(); }
        }

        /// <summary>« Reprendre la pointeuse » on a day changed by hand: one click, the device's value comes back.</summary>
        private async Task RevertAsync(ResultRow row)
        {
            if (row?.EmployeeId == null) return;
            long emp = row.EmployeeId.Value; DateTime day = row.Day;
            Result r = await OffThread(() => _clock.RevertToDevice(_companyId, emp, day), () => Result.Fail("— / —"));
            if (_closed) return;
            if (r.IsFailure) { Status = One(r.Error); return; }
            Saved = true;
            Status = One("C'est fait : la valeur de la pointeuse est revenue pour ce jour. / تم: رجعت قيمة جهاز البصمة لهذا اليوم.");
            await ShowHistoryAsync();
            RefreshInsert();
        }
        public bool IsMatching => Step == 1;
        public bool IsWeek => Step == 2;
        public bool IsImport => Step == 3;
        public ICommand GoCommand { get; }
        public ICommand CloseCommand { get; }

        public bool Busy
        {
            get => _busy;
            private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); }
        }

        public string Status { get => _status; private set => Set(ref _status, value); }

        // ================================================================== step 1: devices

        public ObservableCollection<LinkedDevice> Devices { get; } = new ObservableCollection<LinkedDevice>();
        public ObservableCollection<FoundDevice> Found { get; } = new ObservableCollection<FoundDevice>();
        public ObservableCollection<ReadingItem> Readings { get; } = new ObservableCollection<ReadingItem>();

        private bool _searched, _showAddress;
        private string _typedAddress, _typedPort = "4370", _typedCode = "0";

        public bool NothingFound => _searched && !Busy && Found.Count == 0;
        public bool ShowAddress { get => _showAddress; set => Set(ref _showAddress, value); }
        public string TypedAddress { get => _typedAddress; set => Set(ref _typedAddress, value); }
        public string TypedPort { get => _typedPort; set => Set(ref _typedPort, value); }
        public string TypedCode { get => _typedCode; set => Set(ref _typedCode, value); }
        public bool HasDevices => Devices.Count > 0;
        public bool HasReadings => Readings.Any(r => r.Reading.Problem == null);

        public ICommand SearchCommand { get; }
        public ICommand ProbeCommand { get; }
        public ICommand ShowAddressCommand { get; }
        public ICommand LinkCommand { get; }
        public ICommand ReadCommand { get; }
        public ICommand ReadAllCommand { get; }
        public ICommand SetClockCommand { get; }
        public ICommand RemoveCommand { get; }
        public ICommand FileCommand { get; }

        private void LoadDevices()
        {
            Devices.Clear();
            foreach (ClockDevice d in _clock.GetDevices(_companyId)) Devices.Add(new LinkedDevice(d, this));
            Raise(nameof(HasDevices)); Raise(nameof(DeviceText));
            foreach (FoundDevice f in Found) f.Linked = Devices.Any(d => d.Matches(f.Info));
        }

        private async Task SearchAsync()
        {
            if (Busy) return;
            Busy = true;
            Status = L("Tc_Searching");
            Found.Clear();
            _searched = false;
            Raise(nameof(NothingFound));
            SearchOutcome s = await OffThread(() => _clock.SearchReported(_companyId, _life.Token), () => new SearchOutcome());
            if (_closed) return;
            foreach (ClockInfo i in s.Found ?? new List<ClockInfo>()) Found.Add(new FoundDevice(i, this) { Linked = Devices.Any(d => d.Matches(i)) });
            _searched = true;
            Busy = false;
            Status = Found.Count == 0 ? L("Tc_NothingFoundTitle") : string.Format(L("Tc_FoundCount"), Found.Count);
            Raise(nameof(NothingFound));
            if (Found.Count > 0)
                ShowAttempt(s.Report, true, string.Format(L("Tc_FoundCount"), Found.Count), L("Tc_Res_FoundNext"), null);
            else
                ShowAttempt(s.Report, false, L("Tc_Res_FailTitle"), L(s.Problem != null ? "Tc_Why_Slow" : "Tc_Why_Nothing"), () => _ = SearchAsync());
        }

        private async Task ProbeAsync()
        {
            if (Busy) return;
            int port = int.TryParse(TypedPort, out int p) && p > 0 ? p : 4370;
            int code = int.TryParse(TypedCode, out int c) ? c : 0;
            string address = (TypedAddress ?? string.Empty).Trim();
            Busy = true;
            Status = L("Tc_Trying");
            ClockReading r = await OffThread(() => _clock.ProbeReported(_companyId, address, port, code, _life.Token),
                                             () => new ClockReading { Info = { Address = address, Port = port, Reach = ClockReach.Strange }, Problem = ZkClock.Plain.Strange });
            if (_closed) return;
            Busy = false;
            ClockInfo info = r.Info;
            var f = new FoundDevice(info, this) { Linked = Devices.Any(d => d.Matches(info)), CommKey = code };
            if (info.Reach == ClockReach.Unreachable || info.Reach == ClockReach.TimedOut || info.Reach == ClockReach.Strange)
            {
                Status = One(r.Problem ?? ZkClock.Plain.Unreachable);
                ShowAttempt(r.Report, false, L("Tc_Res_FailTitle"), Why(r), () => _ = ProbeAsync());
                return;
            }
            Found.Insert(0, f);
            Raise(nameof(NothingFound));
            Status = f.StateText;
            if (info.Reach == ClockReach.Ok)
                ShowAttempt(r.Report, true, string.Format(L("Tc_Res_ProbeTitle"), f.Model), L("Tc_Res_LinkNext"), null);
            else
                ShowAttempt(r.Report, false, L("Tc_Res_FailTitle"), Why(r), () => _ = ProbeAsync());
        }

        private void Link(FoundDevice f)
        {
            if (f == null) return;
            Result<long> r = _clock.LinkDevice(_companyId, f.Info, f.CommKey, f.Info.Model);
            if (r.IsFailure) { Dialogs.Error(One(r.Error)); return; }
            LoadDevices();
            Status = L("Tc_Linked");
            LinkedDevice d = Devices.FirstOrDefault(x => x.Device.Id == r.Value);
            if (d != null && f.Info.Reach == ClockReach.Ok) _ = ReadAsync(d);
        }

        private void Remove(LinkedDevice d)
        {
            if (d == null || !Dialogs.Confirm(L("Tc_RemoveConfirm"))) return;
            _clock.RemoveDevice(d.Device.Id);
            LoadDevices();
        }

        private async Task ReadAllAsync()
        {
            foreach (LinkedDevice d in Devices.ToList())
            {
                if (_closed) return;
                await ReadAsync(d);
            }
        }

        /// <summary>Connect for a second, read, let go — on a background thread, under a hard time limit.</summary>
        private async Task ReadAsync(LinkedDevice d, bool quiet = false)
        {
            if (d == null || Busy) return;
            Busy = true;
            Status = string.Format(L("Tc_Reading"), d.Name);
            ClockReading r = await OffThread(() => _clock.ReadDeviceReported(_companyId, d.Device, _life.Token),
                                             () => new ClockReading { Info = { Reach = ClockReach.Strange }, Problem = ZkClock.Plain.Interrupted, SourceKey = d.Device.SourceKey });
            if (_closed) return;
            Busy = false;
            if (r.Problem == null) AddReading(new ReadingItem(r, d.Name, this));
            d.LastResult = r.Problem == null ? string.Format(L("Tc_ReadOk"), r.Users.Count, r.Punches.Count) : One(r.Problem);
            d.ClockOffsetMinutes = r.Info.ClockOffsetMinutes;
            Status = d.LastResult;
            if (r.Problem == null)
            {
                if (!quiet) ShowAttempt(r.Report, true, string.Format(L("Tc_Res_ReadTitle"), r.Users.Count, r.Punches.Count), L("Tc_Res_ReadNext"), null, canContinue: true);
                else HasAttempt = false;
            }
            else
                ShowAttempt(r.Report, false, L("Tc_Res_FailTitle"), Why(r), () => _ = ReadAsync(d));
        }

        private void AddReading(ReadingItem item)
        {
            ReadingItem same = Readings.FirstOrDefault(x => x.Reading.SourceKey == item.Reading.SourceKey && x.Title == item.Title);
            if (same != null) Readings.Remove(same);
            Readings.Add(item);
            Raise(nameof(HasReadings));
            Preview = null;
            CommandManager.InvalidateRequerySuggested();
            _ = KeepAndShowAsync(item.Reading);
        }

        private async Task SetClockAsync(LinkedDevice d)
        {
            if (d == null || Busy || !Dialogs.Confirm(L("Tc_SetClockConfirm"))) return;
            Busy = true;
            Status = L("Tc_Trying");
            ClockCallOutcome o = await OffThread(() => _clock.SetDeviceClockReported(_companyId, d.Device, _life.Token),
                                                 () => new ClockCallOutcome { Result = Result.Fail(ZkClock.Plain.Strange) });
            if (_closed) return;
            Busy = false;
            if (o.Result.IsFailure)
            {
                Status = One(o.Result.Error);
                ShowAttempt(o.Report, false, L("Tc_Res_FailTitle"), WhyText(o.Result.Error), () => _ = SetClockAsync(d));
                return;
            }
            d.ClockOffsetMinutes = 0;
            Status = L("Tc_ClockSet");
            ShowAttempt(o.Report, true, L("Tc_ClockSet"), L("Tc_Res_ClockNext"), null);
        }

        // ------------------------------------------------------------------ 1.58.0 — after every attempt

        private DeviceReport _attemptReport;
        private Action _retry;
        private bool _sending;
        private bool _hasAttempt, _attemptWorked, _consentPending, _attemptCanContinue, _attemptShowsCauses;
        private string _attemptTitle, _attemptText, _sendNote;
        private readonly HashSet<string> _answered = new HashSet<string>();

        public bool HasAttempt { get => _hasAttempt; private set => Set(ref _hasAttempt, value); }
        public bool AttemptWorked { get => _attemptWorked; private set { Set(ref _attemptWorked, value); Raise(nameof(AttemptFailed)); } }
        public bool AttemptFailed => HasAttempt && !AttemptWorked;
        public string AttemptTitle { get => _attemptTitle; private set => Set(ref _attemptTitle, value); }
        public string AttemptText { get => _attemptText; private set => Set(ref _attemptText, value); }
        public bool AttemptShowsCauses { get => _attemptShowsCauses; private set => Set(ref _attemptShowsCauses, value); }
        public bool AttemptCanContinue { get => _attemptCanContinue; private set => Set(ref _attemptCanContinue, value); }
        public bool ConsentPending { get => _consentPending; private set => Set(ref _consentPending, value); }
        public string SendNote { get => _sendNote; private set { Set(ref _sendNote, value); Raise(nameof(HasSendNote)); } }
        public bool HasSendNote => !string.IsNullOrEmpty(SendNote);
        public bool HasReport => _attemptReport?.SavedText != null;

        /// <summary>The technical report of the last attempt (tests and the screenshot harness read it).</summary>
        public DeviceReport AttemptReport => _attemptReport;

        public ICommand SendReportCommand { get; }
        public ICommand NoThanksCommand { get; }
        public ICommand CopyReportCommand { get; }
        public ICommand SaveReportCommand { get; }
        public ICommand ContinueCommand { get; }
        public ICommand RetryCommand { get; }

        /// <summary>One short screen in the customer's language; the USB route is always on it (in the XAML).</summary>
        private void ShowAttempt(DeviceReport report, bool worked, string title, string text, Action retry, bool canContinue = false)
        {
            if (!worked) { _lastProblem = title + " — " + text; _lastFailReport = report; }
            _attemptReport = report;
            _retry = worked ? null : retry;
            HasAttempt = true;
            AttemptWorked = worked;
            AttemptTitle = title;
            AttemptText = text;
            AttemptShowsCauses = !worked;
            AttemptCanContinue = worked && canContinue;
            ConsentPending = report?.SavedText != null && !_answered.Contains(report.Id);
            SendNote = null;
            Raise(nameof(AttemptFailed));
            Raise(nameof(HasReport));
            CommandManager.InvalidateRequerySuggested();
        }

        /// <summary>« What we think happened », in plain words (never a code).</summary>
        private string Why(ClockReading r)
        {
            if (r == null) return L("Tc_Why_Strange");
            switch (r.Info.Reach)
            {
                case ClockReach.Unreachable: return L("Tc_Why_Unreachable");
                case ClockReach.Busy: return L("Tc_Why_Busy");
                case ClockReach.NeedsCode: return L("Tc_Why_Code");
                case ClockReach.TimedOut: return L("Tc_Why_Slow");
                case ClockReach.OtherDevice: return L("Tc_Why_Other");
                case ClockReach.Ok: return r.Problem == ZkClock.Plain.Interrupted ? L("Tc_Why_Cut") : WhyText(r.Problem);
                default: return L("Tc_Why_Strange");
            }
        }

        private string WhyText(string problem)
        {
            if (problem == ZkClock.Plain.Unreachable) return L("Tc_Why_Unreachable");
            if (problem == ZkClock.Plain.Busy) return L("Tc_Why_Busy");
            if (problem == ZkClock.Plain.NeedsCode) return L("Tc_Why_Code");
            if (problem == ZkClock.Plain.TimedOut) return L("Tc_Why_Slow");
            if (problem == ZkClock.Plain.Interrupted) return L("Tc_Why_Cut");
            if (problem == ZkClock.Plain.OtherDevice) return L("Tc_Why_Other");
            return L("Tc_Why_Strange");
        }

        private void Retry()
        {
            Action again = _retry;
            if (again == null) return;
            again();
        }

        private async Task SendReportAsync()
        {
            DeviceReport report = _attemptReport;
            if (report == null || _answered.Contains(report.Id)) return;
            _answered.Add(report.Id);
            ConsentPending = false;
            _sending = true;
            SendNote = L("Tc_ReportSending");
            bool sent = false;
            OptiPaie.Services.TimeClock.DeviceReportSender sender = _services.DeviceReportSender;
            if (sender != null)
            {
                try { sent = await sender.SendAsync(report, report.SavedText, _life.Token).ConfigureAwait(true); }
                catch (Exception) { sent = false; }
            }
            _sending = false;
            if (_closed) return;
            if (ReferenceEquals(report, _attemptReport)) SendNote = L(sent ? "Tc_ReportSent" : "Tc_ReportNotSent");
            CommandManager.InvalidateRequerySuggested();
        }

        private void NoThanks()
        {
            if (_attemptReport != null) _answered.Add(_attemptReport.Id);
            ConsentPending = false;
            SendNote = L("Tc_ReportKept");
        }

        private void CopyReport()
        {
            if (_attemptReport?.SavedText == null) return;
            try
            {
                Clipboard.SetText(_attemptReport.SavedText);
                SendNote = L("Tc_ReportCopied");
            }
            catch (Exception)
            {
                // The clipboard can be held by another program for a moment: the « save » button still works.
            }
        }

        private void SaveReport()
        {
            if (_attemptReport?.SavedText == null) return;
            var dlg = new Microsoft.Win32.SaveFileDialog
            { InitialDirectory = OptiPaie.Desktop.Common.SaveFolder.Default,
                FileName = "rapport-pointeuse-" + _attemptReport.StartedUtc.ToLocalTime().ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".txt",
                Filter = L("Tc_ReportFileFilter") + "|*.txt"
            };
            if (dlg.ShowDialog() != true) return;
            try
            {
                System.IO.File.WriteAllText(dlg.FileName, _attemptReport.SavedText, new System.Text.UTF8Encoding(false));
                SendNote = L("Tc_ReportSaved");
            }
            catch (Exception)
            {
                SendNote = L("Tc_ReportNotSaved");
            }
        }

        // ------------------------------------------------------------------ files (USB)

        private ClockFiles.Result _pendingFile;
        public ClockFiles.Result PendingFile
        {
            get => _pendingFile;
            private set { Set(ref _pendingFile, value); Raise(nameof(HasPendingFile)); }
        }
        public bool HasPendingFile => PendingFile != null;
        public ObservableCollection<FileMapRow> FileMapping { get; } = new ObservableCollection<FileMapRow>();
        public ICommand ApplyMappingCommand { get; }
        public ICommand CancelMappingCommand { get; }

        private void OpenFile()
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Filter = L("Tc_FileFilter") + "|*.dat;*.txt;*.csv;*.xlsx;*.xls|*.*|*.*",
                Multiselect = false
            };
            if (dlg.ShowDialog() != true) return;
            ReadFile(dlg.FileName);
        }

        /// <summary>Reads a USB / exported file (public: the screenshot harness calls it with a sample).</summary>
        public void ReadFile(string path)
        {
            _ = ReadFileAsync(path);
        }

        /// <summary>1.58.0 — read off the main thread; a file not understood says what, on the result screen.</summary>
        public async Task ReadFileAsync(string path)
        {
            if (Busy) return;
            Busy = true;
            ClockFiles.Result f = await OffThread(() => _clock.ReadFileReported(_companyId, path), () =>
            {
                var none = new ClockFiles.Result();
                none.NotUnderstood.Add("Le fichier ne peut pas être ouvert. / لا يمكن فتح الملف.");
                return none;
            });
            Busy = false;
            if (_closed) return;
            if (f.NotUnderstood.Count > 0 && !f.NeedsMapping)
            {
                ShowAttempt(f.Reading.Report, false, L("Tc_FileNotUnderstood"), One(string.Join(Environment.NewLine, f.NotUnderstood)), null);
                AttemptShowsCauses = false;
                return;
            }
            if (f.NeedsMapping)
            {
                FileMapping.Clear();
                var headers = new List<string> { "—" };
                headers.AddRange(f.Table.Headers);
                foreach (string field in ClockFiles.Field.All)
                    FileMapping.Add(new FileMapRow(field, L("Tc_Field_" + field), headers, f.Mapping.TryGetValue(field, out int i) ? f.Table.Headers[i] : "—"));
                PendingFile = f;
                PendingFileName = System.IO.Path.GetFileName(path);
                return;
            }
            AddReading(new ReadingItem(f.Reading, System.IO.Path.GetFileName(path), this));
            Status = string.Format(L("Tc_ReadOk"), f.Reading.Users.Count, f.Reading.Punches.Count);
            ShowAttempt(f.Reading.Report, true, string.Format(L("Tc_Res_ReadTitle"), f.Reading.Users.Count, f.Reading.Punches.Count), L("Tc_Res_ReadNext"), null, canContinue: true);
        }

        private string _pendingFileName;
        public string PendingFileName { get => _pendingFileName; private set => Set(ref _pendingFileName, value); }

        private void ApplyMapping()
        {
            ClockFiles.Result f = PendingFile;
            var map = new Dictionary<string, int>();
            foreach (FileMapRow row in FileMapping)
            {
                int i = f.Table.Headers.ToList().IndexOf(row.Selected);
                if (i >= 0) map[row.Field] = i;
            }
            _clock.ApplyFileMapping(_companyId, f, map);
            if (f.NotUnderstood.Count > 0)
            {
                Dialogs.Error(L("Tc_FileNotUnderstood") + Environment.NewLine + One(string.Join(Environment.NewLine, f.NotUnderstood)));
                return;
            }
            AddReading(new ReadingItem(f.Reading, PendingFileName, this));
            Status = string.Format(L("Tc_ReadOk"), f.Reading.Users.Count, f.Reading.Punches.Count);
            PendingFile = null;
        }

        // ================================================================== step 2: matching

        public ObservableCollection<MatchItem> AutoMatches { get; } = new ObservableCollection<MatchItem>();
        public ObservableCollection<MatchItem> ProposedMatches { get; } = new ObservableCollection<MatchItem>();
        public ObservableCollection<MatchItem> ChoiceMatches { get; } = new ObservableCollection<MatchItem>();
        public ObservableCollection<MatchItem> IgnoredMatches { get; } = new ObservableCollection<MatchItem>();
        public ObservableCollection<string> WithoutDeviceUser { get; } = new ObservableCollection<string>();
        public List<EmployeeChoice> EmployeeList { get; private set; } = new List<EmployeeChoice>();
        public string RefusalSentence => NameMatcher.RefusalSentence(Arabic ? "ar" : "fr");
        public bool HasChoices => ChoiceMatches.Count > 0;
        public bool HasProposed => ProposedMatches.Count > 0;
        public bool HasIgnored => IgnoredMatches.Count > 0;
        public bool HasWithout => WithoutDeviceUser.Count > 0;

        public ICommand ConfirmCommand { get; }
        public ICommand AssignCommand { get; }
        public ICommand CreateCommand { get; }
        public ICommand IgnoreCommand { get; }
        public ICommand UndoCommand { get; }
        public ICommand NotHimCommand { get; }

        private List<Employee> Employees() =>
            _services.Employees.GetByCompany(_companyId, true).Where(e => !e.IsDeleted).ToList();

        internal static string NameOf(Employee e)
        {
            string fr = ((e.LastNameFr ?? "") + " " + (e.FirstNameFr ?? "")).Trim();
            return fr.Length > 0 ? fr : ((e.LastNameAr ?? "") + " " + (e.FirstNameAr ?? "")).Trim();
        }

        public void RefreshMatches()
        {
            EmployeeList = Employees().Where(e => e.IsActive).OrderBy(NameOf, StringComparer.OrdinalIgnoreCase)
                                      .Select(e => new EmployeeChoice(e.Id, NameOf(e))).ToList();
            Raise(nameof(EmployeeList));
            MatchReport m = _clock.Match(_companyId, Readings.Select(r => r.Reading).Where(r => r.Problem == null));
            Fill(AutoMatches, m.Automatic);
            Fill(ProposedMatches, m.Proposed);
            Fill(ChoiceMatches, m.ToChoose);
            Fill(IgnoredMatches, m.Ignored);
            WithoutDeviceUser.Clear();
            foreach (var e in m.EmployeesWithoutDeviceUser) WithoutDeviceUser.Add(e.Name);
            Raise(nameof(HasChoices)); Raise(nameof(HasProposed)); Raise(nameof(HasIgnored)); Raise(nameof(HasWithout));
            Raise(nameof(MatchSummary));
        }

        public string MatchSummary => string.Format(L("Tc_MatchSummary"), AutoMatches.Count, ProposedMatches.Count, ChoiceMatches.Count, IgnoredMatches.Count);

        private void Fill(ObservableCollection<MatchItem> target, IEnumerable<MatchRow> rows)
        {
            target.Clear();
            foreach (MatchRow r in rows.OrderBy(x => x.Verdict.User.Name, StringComparer.OrdinalIgnoreCase)) target.Add(new MatchItem(r, this));
        }

        private void Confirm(MatchItem m)
        {
            if (m?.Row.Verdict.EmployeeId == null) return;
            Done(_clock.Confirm(_companyId, m.Row.SourceKey, m.Row.Verdict.User, m.Row.Verdict.EmployeeId.Value));
        }

        private void Assign(MatchItem m)
        {
            if (m?.Chosen == null) return;
            Done(_clock.Confirm(_companyId, m.Row.SourceKey, m.Row.Verdict.User, m.Chosen.Id));
        }

        private void Ignore(MatchItem m)
        {
            if (m == null) return;
            Done(_clock.Ignore(_companyId, m.Row.SourceKey, m.Row.Verdict.User));
        }

        private void Undo(MatchItem m)
        {
            if (m == null) return;
            Done(_clock.Forget(_companyId, m.Row.SourceKey, m.Row.Verdict.User.Number));
        }

        /// <summary>« Ce n'est pas lui »: remembered for ever; the line goes back to « À choisir ».</summary>
        private void NotHim(MatchItem m)
        {
            if (m?.Row.Verdict.EmployeeId == null) return;
            Done(_clock.Reject(_companyId, m.Row.SourceKey, m.Row.Verdict.User, m.Row.Verdict.EmployeeId.Value));
        }

        private void Done(Result r)
        {
            if (r.IsFailure) Dialogs.Error(One(r.Error));
            RefreshMatches();
            Preview = null;
            if (HasResult) ShowResult();
        }

        /// <summary>CREATE: the employee form, prefilled from the device name; linked as soon as it is saved.</summary>
        private void CreateEmployee(MatchItem m)
        {
            if (m == null) return;
            string name = (m.Row.Verdict.User.Name ?? "").Trim();
            string[] words = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string last = words.Length > 0 ? words[0] : string.Empty;
            string first = words.Length > 1 ? string.Join(" ", words.Skip(1)) : string.Empty;
            bool arabic = NameMatcher.HasArabic(name);
            var employee = new Employee
            {
                CompanyId = _companyId,
                IsActive = true,
                Gender = Core.Enums.Gender.Male,
                ContractType = Core.Enums.ContractType.Cdi,
                MaritalStatus = Core.Enums.MaritalStatus.Single,
                PaymentMode = Core.Enums.PaymentMode.BankTransfer,
                HireDate = DateTime.Today,
                LastNameFr = arabic ? null : last,
                FirstNameFr = arabic ? null : first,
                LastNameAr = arabic ? last : null,
                FirstNameAr = arabic ? first : null
            };
            var before = new HashSet<long>(Employees().Select(e => e.Id));
            if (!Dialogs.ShowEmployeeEditor(new EmployeeEditViewModel(_services, employee, true))) return;
            long id = employee.Id > 0 ? employee.Id : Employees().Where(e => !before.Contains(e.Id)).Select(e => e.Id).DefaultIfEmpty(0).Max();
            if (id > 0) Done(_clock.Confirm(_companyId, m.Row.SourceKey, m.Row.Verdict.User, id));
        }

        // ================================================================== step 3: the week

        public WeekEditor Week { get; }
        public ICommand SaveWeekCommand { get; }
        public ICommand AddOverrideCommand { get; }
        public ICommand RemoveOverrideCommand { get; }
        public ICommand AddPersonCommand { get; }
        public ICommand RemovePersonCommand { get; }

        private void SaveWeek()
        {
            WeekSetup s;
            string error = Week.Build(out s);
            if (error != null) { Dialogs.Error(error); return; }
            Result<DateTime> r = _clock.SaveSetup(_companyId, s);
            if (r.IsFailure) { Dialogs.Error(One(r.Error)); return; }
            Week.Load(_clock.GetSetup(_companyId, DateTime.Today), _clock.FirstOpenDay(_companyId), Employees());
            Status = r.Value.Year <= 2000 ? L("Tc_WeekSaved") : string.Format(L("Tc_WeekSavedFrom"), r.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));
            Preview = null;
        }

        // ================================================================== step 4: import

        private DateTime _from, _to, _dryRunDate;
        private ClockImportPreview _preview;
        private bool _previewIsDryRun, _dryRunDone;

        public DateTime From { get => _from; set { if (Set(ref _from, value)) { Preview = null; RefreshInsert(); } } }
        public DateTime To { get => _to; set { if (Set(ref _to, value)) { Preview = null; RefreshInsert(); } } }
        public DateTime DryRunDate { get => _dryRunDate; set => Set(ref _dryRunDate, value); }
        public bool ImportedBefore { get; private set; }
        public bool NeedsDryRun => !ImportedBefore && !DryRunDone;
        public bool DryRunDone { get => _dryRunDone; private set { Set(ref _dryRunDone, value); Raise(nameof(NeedsDryRun)); } }

        public ClockImportPreview Preview
        {
            get => _preview;
            private set
            {
                Set(ref _preview, value);
                Raise(nameof(HasPreview)); Raise(nameof(PreviewSummary)); Raise(nameof(PreviewMessages)); Raise(nameof(CanInsert));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool HasPreview => Preview != null;
        /// <summary>1.71.0 — « Mettre N jours dans la présence » is shown only when there is something to put in.</summary>
        /// <summary>1.71.0 — one device at the entrance: a single punch is a present day, not « un seul pointage ».</summary>
        internal bool EntryOnly
        {
            get
            {
                if (_entryOnly.HasValue) return _entryOnly.Value;
                try { _entryOnly = _clock.ResolvedMode(_companyId) == OptiPaie.Core.TimeClock.DeviceMode.EntryOnly; } catch (Exception) { _entryOnly = false; }
                return _entryOnly.Value;
            }
        }
        private bool? _entryOnly;

        public bool CanInsert => Preview != null && !PreviewIsDryRun && Preview.ToWrite > 0;
        public bool PreviewIsDryRun { get => _previewIsDryRun; private set => Set(ref _previewIsDryRun, value); }
        public ObservableCollection<PreviewRow> PreviewRows { get; } = new ObservableCollection<PreviewRow>();
        public string PreviewMessages => Preview == null ? string.Empty : One(string.Join(Environment.NewLine, Preview.Messages));
        public string PreviewSummary => Preview == null ? string.Empty
            : string.Format(L(PreviewIsDryRun ? "Tc_DrySummary" : "Tc_PreviewSummary"), Preview.Employees, Preview.ToWrite, Preview.Conflicts, Preview.Flagged, Preview.Protected, Preview.ClosedDays);

        public ICommand DryRunCommand { get; }
        public ICommand PreviewCommand { get; }
        public ICommand SaveCommand { get; }

        private List<ClockReading> GoodReadings() => Readings.Select(r => r.Reading).Where(r => r.Problem == null).ToList();

        /// <summary>The dry run (one day) or the full preview. Nothing is saved.</summary>
        public void RunPreview(bool dryRun)
        {
            DateTime a = dryRun ? DryRunDate.Date : From.Date, b = dryRun ? DryRunDate.Date : To.Date;
            ClockImportPreview p = _clock.Preview(_companyId, GoodReadings(), a, b);
            PreviewIsDryRun = dryRun;
            PreviewRows.Clear();
            IEnumerable<PreviewDay> rows = dryRun
                ? p.Days.Where(d => d.Result != null && d.Result.Finding != DayFinding.NotScheduled || d.Action != DayPlanAction.Nothing)
                : p.Days.Where(d => d.Action != DayPlanAction.Nothing);
            foreach (PreviewDay d in rows.OrderBy(d => d.Action == DayPlanAction.Conflict ? 0 : d.Action == DayPlanAction.ToSettle ? 1 : d.Flagged ? 2 : 3).ThenBy(d => d.Date).ThenBy(d => d.EmployeeName))
                PreviewRows.Add(new PreviewRow(d, this));
            Preview = p;
            if (dryRun) DryRunDone = true;
        }

        private void Save()
        {
            if (Preview == null) return;
            if (!Dialogs.Confirm(string.Format(L("Tc_SaveConfirm"), Preview.ToWrite))) return;
            Result<ImportOutcome> r = _clock.Commit(Preview, GoodReadings());
            if (r.IsFailure) { Dialogs.Error(One(r.Error)); return; }
            ImportedBefore = true;
            Raise(nameof(NeedsDryRun));
            string text = string.Format(L("Tc_Saved"), r.Value.DaysWritten, r.Value.PunchesRecorded);
            if (r.Value.SkippedChangedMeanwhile > 0) text += Environment.NewLine + string.Format(L("Tc_SkippedMeanwhile"), r.Value.SkippedChangedMeanwhile);
            Status = text;
            Saved = true;
            RunPreview(false);
            Dialogs.Info(text);
        }

        /// <summary>True once an import was saved (the attendance screen reloads).</summary>
        public bool Saved { get; private set; }

        internal void PreviewChanged()
        {
            Raise(nameof(PreviewSummary));
            CommandManager.InvalidateRequerySuggested();
        }

        // ================================================================== 1.70.0 — the one big button

        // The customer connects, presses « Récupérer les pointages », and SEES his company's attendance: who came,
        // when, how long. Every punch read is kept at once in our own record (never only the result). Punches of a
        // device number tied to nobody are kept too and listed with one choice each. Nothing goes into the
        // attendance before « Mettre dans la présence ».

        private readonly System.Windows.Threading.DispatcherTimer _tick;
        private int _seconds, _pulls;
        private bool _pulling, _hasResult;
        private string _resultText, _unknownText, _doneText, _warnText;

        public ICommand PullCommand { get; }
        public ICommand InsertCommand { get; }
        public ICommand LinkUnknownCommand { get; }
        private ObservableCollection<ResultRow> _resultRows = new ObservableCollection<ResultRow>();
        /// <summary>1.70.0 — EVERYTHING the device gave (default: all of it), one row per person or unknown number and day.</summary>
        public ObservableCollection<ResultRow> ResultRows { get => _resultRows; private set => Set(ref _resultRows, value); }
        public ObservableCollection<MatchItem> UnknownItems { get; } = new ObservableCollection<MatchItem>();

        public bool Pulling
        {
            get => _pulling;
            private set { if (Set(ref _pulling, value)) { Raise(nameof(PullText)); CommandManager.InvalidateRequerySuggested(); } }
        }
        public string PullText => Pulling ? One(string.Format(CultureInfo.InvariantCulture,
            "Lecture de la pointeuse… {0} s. Ne fermez pas la fenêtre. / جاري جلب البصمات من الجهاز… {0} ثا. لا تغلق النافذة.", _seconds)) : string.Empty;
        public bool HasResult { get => _hasResult; private set => Set(ref _hasResult, value); }
        public string ResultText { get => _resultText; private set => Set(ref _resultText, value); }
        public string UnknownText { get => _unknownText; private set { Set(ref _unknownText, value); Raise(nameof(HasUnknown)); } }
        public bool HasUnknown => !string.IsNullOrEmpty(_unknownText);
        /// <summary>What the customer should know about the device itself: its clock, its memory.</summary>
        public string WarnText { get => _warnText; private set { Set(ref _warnText, value); Raise(nameof(HasWarn)); } }
        public bool HasWarn => !string.IsNullOrEmpty(_warnText);
        public string DoneText { get => _doneText; private set { Set(ref _doneText, value); Raise(nameof(HasDone)); } }
        public bool HasDone => !string.IsNullOrEmpty(_doneText);
        public string InsertText => One(string.Format(CultureInfo.InvariantCulture, "Mettre dans la présence ({0} jours) / إدراج في الحضور ({0} يوم)", Preview?.ToWrite ?? 0));

        /// <summary>What the linked device holds, in words: its name, serial, people and punches (shown as soon as it answers).</summary>
        public string DeviceText
        {
            get
            {
                if (Devices.Count == 0) return One("Aucune pointeuse reliée. Appuyez sur « Rechercher sur le réseau » ou « Fichier (clé USB) » ci-dessous. / لا يوجد جهاز مربوط. اضغط « البحث في الشبكة » أو « ملف (مفتاح USB) » في الأسفل.");
                var lines = new List<string>();
                foreach (LinkedDevice d in Devices)
                {
                    ClockReading r = Readings.Select(x => x.Reading).LastOrDefault(x => x.Problem == null && x.SourceKey == d.Device.SourceKey);
                    string serial = string.IsNullOrWhiteSpace(d.Device.SerialNumber) ? "—" : d.Device.SerialNumber;
                    if (r == null)
                        lines.Add(One(string.Format(CultureInfo.InvariantCulture, "Pointeuse reliée : {0} (n° {1}). Appuyez sur le bouton vert pour lire ses pointages. / الجهاز مربوط: {0} (الرقم التسلسلي {1}). اضغط الزر الأخضر لجلب البصمات.", d.Name, serial)));
                    else if (r.Punches.Count == 0)
                        lines.Add(One(string.Format(CultureInfo.InvariantCulture, "Connectée : {0} (n° {1}) — {2} personnes enregistrées — aucun pointage dans sa mémoire. / متصل: {0} (الرقم التسلسلي {1}) — {2} موظف مسجل — لا توجد أي بصمة في ذاكرته.",
                            d.Name, serial, r.Users.Count)));
                    else
                        lines.Add(One(string.Format(CultureInfo.InvariantCulture, "Connectée : {0} (n° {1}) — {2} personnes enregistrées — {3} pointages, du {4:dd/MM/yyyy} au {5:dd/MM/yyyy}. / متصل: {0} (الرقم التسلسلي {1}) — {2} موظف مسجل — {3} بصمة، من {4:dd/MM/yyyy} إلى {5:dd/MM/yyyy}.",
                            d.Name, serial, r.Users.Count, N(r.Punches.Count), r.Punches.Min(x => x.Time), r.Punches.Max(x => x.Time))));
                }
                if (_history != null && _history.HeldPunches > 0)
                    lines.Add(One(string.Format(CultureInfo.InvariantCulture, "Gardés dans le programme : {0} pointages, du {1:dd/MM/yyyy} au {2:dd/MM/yyyy}. / محفوظة في البرنامج: {0} بصمة، من {1:dd/MM/yyyy} إلى {2:dd/MM/yyyy}.",
                        N(_history.HeldPunches), _history.Oldest.Value, _history.Newest.Value)));
                return string.Join(Environment.NewLine, lines);
            }
        }

        /// <summary>The big button: read every linked device now (off the screen's thread), keep, show.</summary>
        private async Task PullAsync()
        {
            DoneText = null;
            if (Devices.Count == 0)
            {
                Status = One("Reliez d'abord la pointeuse : la recherche sur le réseau commence, ou prenez le fichier de la clé USB. / اربط الجهاز أولا: البحث في الشبكة بدأ، أو خذ الملف من مفتاح USB.");
                _ = SearchAsync();
                return;
            }
            _seconds = 0; _pulls = 0;
            Pulling = true; _tick.Start();
            try
            {
                foreach (LinkedDevice d in Devices.ToList())
                {
                    if (_closed) return;
                    await ReadAsync(d, quiet: true);
                }
            }
            finally { _tick.Stop(); Pulling = false; }
            if (_pulls == 0) return; // the failure card already says what to do
            ShowResult();
        }

        private async Task KeepAndShowAsync(ClockReading r)
        {
            if (r == null || r.Problem != null) return;
            _pulls++;
            await OffThread(() => _clock.KeepPunches(_companyId, r), () => 0);
            Raise(nameof(DeviceText));
            if (!Pulling) ShowResult();
        }

        private static string N(int n) => n.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"));

        // ------------------------------------------------------------------ 1.70.0 — see everything (urgent brief of 2026-12-30)

        private ClockHistory _history;
        private DateTime? _viewFrom, _viewTo;
        private string _emptyText, _insertEmptyText, _clockText, _diagText, _lastProblem;
        private DeviceReport _lastFailReport;
        private bool _diagnosing, _canShowAll;
        private int _historyRun;

        public ICommand ShowAllCommand { get; }
        public ICommand InsertLastMonthCommand { get; }
        public ICommand ShiftCommand { get; }
        public ICommand UnshiftCommand { get; }
        public ICommand DiagnosticCommand { get; }

        /// <summary>The history currently shown (tests and the screenshot harness read it).</summary>
        public ClockHistory History => _history;

        /// <summary>The period of the table. Empty = everything the device holds (the default).</summary>
        public DateTime? ViewFrom
        {
            get => _viewFrom ?? _history?.From;
            set { if (Nullable.Equals(_viewFrom ?? _history?.From, value)) return; _viewFrom = value; Raise(nameof(ViewFrom)); if (HasResult) _ = ShowHistoryAsync(); }
        }
        public DateTime? ViewTo
        {
            get => _viewTo ?? _history?.To;
            set { if (Nullable.Equals(_viewTo ?? _history?.To, value)) return; _viewTo = value; Raise(nameof(ViewTo)); if (HasResult) _ = ShowHistoryAsync(); }
        }

        /// <summary>An empty table always says why, with real numbers.</summary>
        public string EmptyText { get => _emptyText; private set { Set(ref _emptyText, value); Raise(nameof(HasEmpty)); } }
        public bool HasEmpty => !string.IsNullOrEmpty(_emptyText);
        public bool CanShowAll { get => _canShowAll; private set => Set(ref _canShowAll, value); }
        public string ShowAllText => One("Tout afficher / عرض كل شيء");
        public string InsertEmptyText { get => _insertEmptyText; private set { Set(ref _insertEmptyText, value); Raise(nameof(HasInsertEmpty)); } }
        public bool HasInsertEmpty => !string.IsNullOrEmpty(_insertEmptyText);
        public string InsertLastMonthText => One("Prendre le mois du dernier pointage / أخذ شهر آخر بصمة");
        public string InsertPeriodText => One("Période à mettre dans la présence : du / الفترة التي تُدرج في الحضور: من");
        public string ToWord => One("au / إلى");

        /// <summary>A device clock off by minutes or days: said, with one button to correct the times shown and imported.</summary>
        public string ClockText { get => _clockText; private set { Set(ref _clockText, value); Raise(nameof(HasClock)); } }
        public bool HasClock => !string.IsNullOrEmpty(_clockText);
        public LinkedDevice ShiftDevice => Devices.FirstOrDefault(d => d.ClockOffsetMinutes.HasValue && Math.Abs(d.ClockOffsetMinutes.Value) >= 60
                                                                     && ShiftOf(d) != -d.ClockOffsetMinutes.Value);
        public LinkedDevice ShiftedDevice => Devices.FirstOrDefault(d => ShiftOf(d) != 0);
        public bool CanShift => ShiftDevice != null;
        public bool CanUnshift => ShiftedDevice != null;
        public string ShiftText => ShiftDevice == null ? string.Empty
            : One(string.Format(CultureInfo.InvariantCulture, "Décaler les heures de {0} / تصحيح الساعات بـ {1}", Span(ShiftDevice.ClockOffsetMinutes.Value, false), Span(ShiftDevice.ClockOffsetMinutes.Value, true)));
        public string UnshiftText => One("Annuler la correction des heures / إلغاء تصحيح الساعات");

        public string DiagnosticText => One("Rapport de diagnostic / تقرير التشخيص");
        public string DiagText { get => _diagText; private set { Set(ref _diagText, value); Raise(nameof(HasDiag)); } }
        public bool HasDiag => !string.IsNullOrEmpty(_diagText);

        private int ShiftOf(LinkedDevice d) => _history != null && d.Device.SourceKey != null && _history.Shifts.TryGetValue(d.Device.SourceKey, out int m) ? m : 0;

        private static string Span(int minutes, bool arabic)
        {
            int m = Math.Abs(minutes);
            if (m >= 1440) { int d = (int)Math.Round(m / 1440.0); return arabic ? d + " يوم" : d + " jour" + (d > 1 ? "s" : ""); }
            if (m >= 60) { int h = (int)Math.Round(m / 60.0); return arabic ? h + " ساعة" : h + " heure" + (h > 1 ? "s" : ""); }
            return arabic ? m + " دقيقة" : m + " minute" + (m > 1 ? "s" : "");
        }

        /// <summary>Before any read: what the program already kept (the window never opens on nothing it knows).</summary>
        private async Task ShowKeptAsync()
        {
            ClockHistory h = await OffThread(() => _clock.History(_companyId, null, null, null), () => null);
            if (h == null || _closed || _history != null) return;
            _history = h;
            Raise(nameof(DeviceText));
        }

        /// <summary>The device's whole history in the table (default: everything), then the attendance line for its own period.</summary>
        private void ShowResult()
        {
            if (!HasReadings) return;
            _ = ShowHistoryAsync();
        }

        private async Task ShowHistoryAsync()
        {
            _entryOnly = null; // the mode is read again for each table (a newly read month can change it)
            List<ClockReading> good = GoodReadings();
            DateTime? a = _viewFrom, b = _viewTo;
            int mine = ++_historyRun;   // only the newest request is shown: an older one that ends later is dropped
            ClockHistory h = await OffThread(() => _clock.History(_companyId, good, a, b), () => null);
            if (_closed || h == null || mine != _historyRun) return;
            _history = h;
            // 1.71.0 — the days a person changed after the device wrote them: hers, marked, one click to go back.
            Dictionary<(long, DateTime), HandDay> hand = await OffThread(
                () => _clock.HandDays(_companyId, h.From, h.To).ToDictionary(x => (x.EmployeeId, x.Date)),
                () => new Dictionary<(long, DateTime), HandDay>());
            if (_closed || mine != _historyRun) return;
            var rows = h.Rows.Select(r => new ResultRow(r, this, r.Known && hand.TryGetValue((r.EmployeeId.Value, r.Date), out HandDay hd) ? hd : null)).ToList();
            ResultRows = new ObservableCollection<ResultRow>(rows);
            Raise(nameof(ViewFrom)); Raise(nameof(ViewTo)); Raise(nameof(DeviceText));

            var text = new List<string>();
            if (h.HeldPunches > 0)
                text.Add(One(string.Format(CultureInfo.InvariantCulture, "La pointeuse a donné {0} pointages, du {1:dd/MM/yyyy} au {2:dd/MM/yyyy}. / أعطى الجهاز {0} بصمة، من {1:dd/MM/yyyy} إلى {2:dd/MM/yyyy}.",
                    N(h.HeldPunches), h.Oldest.Value, h.Newest.Value)));
            if (h.PeriodPunches > 0)
            {
                if (h.MatchedPunches == 0)
                    text.Add(One(string.Format(CultureInfo.InvariantCulture, "Affichés : {0} pointages du {1:dd/MM/yyyy} au {2:dd/MM/yyyy}, tous dans le tableau. Ils viennent de {3} numéros de la pointeuse pas encore reliés à vos employés : reliez-les ci-dessous. / المعروض: {0} بصمة من {1:dd/MM/yyyy} إلى {2:dd/MM/yyyy}، كلها في الجدول. هي لـ {3} أرقام في الجهاز غير مربوطة بعد بموظفيك: اربطها في الأسفل.",
                        N(h.PeriodPunches), h.From, h.To, h.UnknownNumbers)));
                else
                    text.Add(One(string.Format(CultureInfo.InvariantCulture, "Affichés : {0} pointages du {1:dd/MM/yyyy} au {2:dd/MM/yyyy} — {3} pour {4} employés reliés{5}. / المعروض: {0} بصمة من {1:dd/MM/yyyy} إلى {2:dd/MM/yyyy} — {3} لـ {4} موظفا مربوطا{6}.",
                        N(h.PeriodPunches), h.From, h.To, N(h.MatchedPunches), h.Employees,
                        h.UnknownPunches > 0 ? ", " + N(h.UnknownPunches) + " de " + h.UnknownNumbers + " numéros pas encore reliés" : "",
                        h.UnknownPunches > 0 ? "، " + N(h.UnknownPunches) + " لـ " + h.UnknownNumbers + " أرقام غير مربوطة بعد" : "")));
                if (h.Days > 0)
                    text.Add(One(string.Format(CultureInfo.InvariantCulture, "Dans la présence : {0} jours déjà enregistrés, {1} jours pas encore. / في الحضور: {0} يوم مسجل مسبقا، {1} يوم غير مسجل بعد.",
                        N(h.DaysInAttendance), N(h.Days - h.DaysInAttendance))));
            }
            if (h.OlderPunches > 0 && h.CountFrom.HasValue && h.From >= h.CountFrom.Value)
                text.Add(One(string.Format(CultureInfo.InvariantCulture, "{0} pointages plus anciens (avant le {1:dd/MM/yyyy}, la date à partir de laquelle on compte) sont gardés, hors des chiffres. « Tout afficher » les montre ; la date se change dans « Réglages du pointage ». / {0} بصمة أقدم (قبل {1:dd/MM/yyyy}، التاريخ الذي نحسب منه) محفوظة، خارج الأرقام. « عرض الكل » يُظهرها؛ التاريخ يُغيَّر في « إعدادات الحضور ».",
                    N(h.OlderPunches), h.CountFrom.Value)));
            if (hand.Count > 0)
                text.Add(One(string.Format(CultureInfo.InvariantCulture, "{0} jours modifiés à la main : ils restent tels que vous les avez saisis. / {0} يوم عُدّل يدويا: يبقى كما أدخلته.", hand.Count)));
            ResultText = string.Join(Environment.NewLine, text);

            // An empty table is never left alone.
            CanShowAll = false;
            if (h.HeldPunches == 0)
                EmptyText = One("La pointeuse n'a donné aucun pointage : sa mémoire est vide (neuve, ou vidée par un autre programme). Faites pointer une personne, puis appuyez de nouveau sur « Récupérer les pointages ». Si elle a été vidée, ses anciens pointages sont peut-être sur une clé USB : « Fichier (clé USB) » ci-dessous. / لم يعط الجهاز أي بصمة: ذاكرته فارغة (جديد، أو أفرغه برنامج آخر). اطلب من شخص أن يبصم، ثم اضغط مرة أخرى « جلب الحضور من الجهاز ». إذا أُفرغ، قد تكون البصمات القديمة في مفتاح USB: « ملف (مفتاح USB) » في الأسفل.");
            else if (h.PeriodPunches == 0)
            {
                EmptyText = One(string.Format(CultureInfo.InvariantCulture, "L'appareil contient {0} pointages, du {1:dd/MM/yyyy} au {2:dd/MM/yyyy}. Votre période affiche {3:dd/MM/yyyy} au {4:dd/MM/yyyy} et ne correspond à aucun. Appuyez ici pour tout afficher. / يحتوي الجهاز على {0} بصمة، من {1:dd/MM/yyyy} إلى {2:dd/MM/yyyy}. الفترة المختارة من {3:dd/MM/yyyy} إلى {4:dd/MM/yyyy} لا تحتوي أي بصمة. اضغط هنا لعرض كل شيء.",
                    N(h.HeldPunches), h.Oldest.Value, h.Newest.Value, h.From, h.To));
                CanShowAll = true;
            }
            else EmptyText = null;

            UnknownText = h.UnknownPunches == 0 ? null : One(string.Format(CultureInfo.InvariantCulture,
                "{0} pointages de {1} numéros que le programme ne connaît pas encore. Ils sont gardés et montrés dans le tableau. Choisissez l'employé de chaque numéro ci-dessous : c'est retenu pour toujours. / {0} بصمة لـ {1} أرقام غير معروفة. هي محفوظة وظاهرة في الجدول. اختر الموظف لكل رقم في الأسفل: يبقى محفوظا دائما.",
                N(h.UnknownPunches), h.UnknownNumbers));
            RefreshMatches();
            UnknownItems.Clear();
            foreach (MatchItem m in ChoiceMatches.Concat(ProposedMatches).Where(m => m.Row.PunchCount > 0)) UnknownItems.Add(m);

            // The clock: said in days, and one click corrects the times (the punches themselves stay as read).
            LinkedDevice off = Devices.FirstOrDefault(d => d.ClockOffsetMinutes.HasValue && Math.Abs(d.ClockOffsetMinutes.Value) >= 3);
            if (off != null)
            {
                int m = off.ClockOffsetMinutes.Value, shift = ShiftOf(off);
                ClockText = shift == -m
                    ? One(string.Format(CultureInfo.InvariantCulture, "L'horloge de la pointeuse {0} {1} : les heures sont corrigées de {1}. Réglez aussi son horloge (« Mettre l'heure à jour ») pour les prochains pointages. / ساعة الجهاز {2} بـ {3}: الساعات مصححة بـ {3}. اضبط أيضا ساعته (« ضبط الساعة ») للبصمات القادمة.",
                        m > 0 ? "avance de" : "retarde de", Span(m, false), m > 0 ? "متقدمة" : "متأخرة", Span(m, true)))
                    : One(string.Format(CultureInfo.InvariantCulture, "L'horloge de la pointeuse {0} {1} par rapport à l'ordinateur. Les pointages sont affichés quand même, à l'heure de la pointeuse. {2} / ساعة الجهاز {3} بـ {4} عن الحاسوب. البصمات معروضة رغم ذلك، بساعة الجهاز. {5}",
                        m > 0 ? "avance de" : "retarde de", Span(m, false), Math.Abs(m) >= 60 ? "Appuyez sur « Décaler les heures » si cet écart était là depuis le début." : "",
                        m > 0 ? "متقدمة" : "متأخرة", Span(m, true), Math.Abs(m) >= 60 ? "اضغط « تصحيح الساعات » إذا كان هذا الفرق موجودا منذ البداية." : ""));
            }
            else ClockText = null;
            Raise(nameof(CanShift)); Raise(nameof(CanUnshift)); Raise(nameof(ShiftText));

            HasResult = true;
            RefreshInsert();
        }

        /// <summary>The attendance line of the card: its own period (the current month by default), its own counts.</summary>
        private void RefreshInsert()
        {
            if (!HasResult || Step != 0 || !HasReadings || Pulling) return;
            RunPreview(false);
            ClockImportPreview p = Preview;
            var warn = p.Messages.Where(x => !x.Contains("ne sont pas encore reliés") && !x.StartsWith("L'horloge de", StringComparison.Ordinal)).Select(One).ToList();
            foreach (ClockReading r in Readings.Select(x => x.Reading).Where(x => x.Problem == null && x.Info?.PunchCapacity > 0))
                if (r.Info.PunchCount >= r.Info.PunchCapacity * 0.9)
                    warn.Add(One(string.Format(CultureInfo.InvariantCulture,
                        "La mémoire de la pointeuse est presque pleine ({0} pointages sur {1}). Quand elle sera pleine, elle n'enregistrera plus. Tout est déjà gardé dans le programme : vous pouvez la vider depuis son menu sans rien perdre. / ذاكرة الجهاز شبه ممتلئة ({0} بصمة من {1}). عندما تمتلئ لن يسجل شيئا. كل شيء محفوظ في البرنامج: يمكنك تفريغها من قائمة الجهاز دون أن تخسر شيئا.",
                        N(r.Info.PunchCount.Value), N(r.Info.PunchCapacity.Value))));
            int impossible = GoodReadings().Sum(r => r.ImpossibleDates);
            if (impossible > 0)
                warn.Add(One(string.Format(CultureInfo.InvariantCulture,
                    "{0} pointages ont une date impossible (avant l'an 2000 : horloge remise à zéro ou mémoire abîmée). Ils ne peuvent être placés sur aucun jour : ils sont comptés ici et dans le rapport de diagnostic. / {0} بصمة بتاريخ مستحيل (قبل سنة 2000: ساعة أعيد ضبطها أو ذاكرة معطوبة). لا يمكن وضعها في أي يوم: هي محسوبة هنا وفي تقرير التشخيص.", N(impossible))));
            WarnText = warn.Count == 0 ? null : string.Join(Environment.NewLine, warn);
            InsertEmptyText = p.PeriodPunches + p.UnknownPunches == 0 && _history?.Newest != null
                ? One(string.Format(CultureInfo.InvariantCulture, "Aucun pointage du {0:dd/MM/yyyy} au {1:dd/MM/yyyy} : rien à mettre dans la présence pour cette période. Le dernier pointage de la pointeuse est du {2:dd/MM/yyyy}. / لا توجد أي بصمة من {0:dd/MM/yyyy} إلى {1:dd/MM/yyyy}: لا شيء يُدرج في الحضور لهذه الفترة. آخر بصمة في الجهاز بتاريخ {2:dd/MM/yyyy}.",
                    p.From, p.To, _history.Newest.Value))
                : null;
            DoneText = p.ToWrite == 0 && p.PeriodPunches > 0 ? One("Tout est déjà dans la présence pour cette période. Rien à ajouter. / كل شيء موجود في الحضور لهذه الفترة. لا شيء لإضافته.") : null;
            Raise(nameof(InsertText));
            CommandManager.InvalidateRequerySuggested();
        }

        private void ShowAll()
        {
            // 1.71.0 — « Tout afficher » = from the oldest punch kept (the default view starts at « Compter à partir du »).
            _viewFrom = _history?.Oldest?.Date; _viewTo = null;
            _ = ShowHistoryAsync();
        }

        private void InsertLastMonth()
        {
            DateTime n = _history.Newest.Value.Date;
            _from = new DateTime(n.Year, n.Month, 1);
            _to = n;
            Raise(nameof(From)); Raise(nameof(To));
            Preview = null;
            RefreshInsert();
        }

        private async Task ShiftAsync(bool on)
        {
            LinkedDevice d = on ? ShiftDevice : ShiftedDevice;
            if (d == null) return;
            int minutes = on ? -d.ClockOffsetMinutes.Value : 0;
            Result r = await OffThread(() => _clock.SetClockShift(_companyId, d.Device.SourceKey, minutes), () => Result.Fail("Erreur / خطأ"));
            if (r.IsFailure) { Status = One(r.Error); return; }
            Preview = null;
            await ShowHistoryAsync();
        }

        /// <summary>« Rapport de diagnostic »: one small file the customer sends on WhatsApp — counts and device numbers only.</summary>
        private async Task DiagnosticAsync()
        {
            _diagnosing = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                List<ClockReading> good = Readings.Select(x => x.Reading).ToList();
                ClockImportPreview p = Preview;
                string problem = _lastProblem, version = OptiPaie.Services.TimeClock.DeviceReports.ProgramVersion();
                DeviceReport fail = _lastFailReport;
                string text = await OffThread(() => _clock.Diagnostic(_companyId, good, p, problem, fail, version), () => null);
                if (text == null) { DiagText = One("Le rapport n'a pas pu être préparé. Réessayez. / تعذر تحضير التقرير. أعد المحاولة."); return; }
                string path = WriteDiagnostic(text);
                try { Clipboard.SetText(text); } catch (Exception) { }
                DiagText = path == null
                    ? One("Le rapport n'a pas pu être enregistré, mais il est copié : collez-le dans WhatsApp. / تعذر حفظ التقرير، لكنه منسوخ: الصقه في WhatsApp.")
                    : One(string.Format(CultureInfo.InvariantCulture, "Rapport enregistré : {0} — envoyez ce fichier sur WhatsApp (il est aussi copié). Il ne contient aucun nom. / تم حفظ التقرير: {0} — أرسل هذا الملف عبر WhatsApp (هو منسوخ أيضا). لا يحتوي أي اسم.", path));
            }
            finally { _diagnosing = false; CommandManager.InvalidateRequerySuggested(); }
        }

        /// <summary>Where the diagnostic is written (the screenshot harness points it at a temporary folder).</summary>
        public string DiagnosticFolder { get; set; }

        private string WriteDiagnostic(string text)
        {
            try
            {
                string dir = DiagnosticFolder ?? OptiPaie.Desktop.Common.SaveFolder.Default;
                System.IO.Directory.CreateDirectory(dir);
                string path = System.IO.Path.Combine(dir, "diagnostic-pointeuse-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".txt");
                System.IO.File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
                LastDiagnosticPath = path;
                return path;
            }
            catch (Exception) { return null; }
        }

        public string LastDiagnosticPath { get; private set; }

        /// <summary>« Mettre dans la présence »: the same save as the last step, then one sentence on what happened.</summary>
        private void Insert()
        {
            int before = Preview?.ToWrite ?? 0;
            bool was = Saved;
            Save();
            if (Preview == null) return;
            ShowResult();
            RefreshInsert();
            if (Saved && (!was || before > (Preview?.ToWrite ?? 0)))
                DoneText = One(string.Format(CultureInfo.InvariantCulture,
                    "C'est fait : {0} jours sont dans la présence. La paie du mois les utilise maintenant. / تم: {0} يوم في الحضور. أجور الشهر تستعملها الآن.", before));
        }

        public string FindingWord(DayFinding f)
        {
            switch (f)
            {
                case DayFinding.Worked: return One("Présent / حاضر");
                case DayFinding.Late: return One("En retard / متأخر");
                case DayFinding.LeftEarly: return One("Parti tôt / خرج مبكرا");
                case DayFinding.LateAndLeftEarly: return One("En retard et parti tôt / متأخر وخرج مبكرا");
                case DayFinding.MissingPunch: return One("Un pointage manque / بصمة ناقصة");
                case DayFinding.Absent: return One("Absent / غائب");
                case DayFinding.RestDayWorked: return One("A travaillé un jour de repos / عمل يوم راحة");
                case DayFinding.HolidayWorked: return One("A travaillé un jour férié / عمل يوم عطلة");
                default: return string.Empty;
            }
        }
    }

    /// <summary>1.70.0 — one line of the result table: who, which day, in, out, hours, a plain word.</summary>
    public sealed class ResultRow
    {
        public ResultRow(PreviewDay d, TimeClockViewModel vm)
        {
            Name = d.EmployeeName;
            Date = d.Date.ToString("ddd dd/MM", vm.Arabic ? CultureInfo.GetCultureInfo("ar-DZ") : CultureInfo.GetCultureInfo("fr-FR"));
            In = d.Result.FirstPunch ?? "—";
            Out = d.Result.PunchCount > 1 ? d.Result.LastPunch ?? "—" : "—";
            string unit = vm.Arabic ? " سا" : " h";
            Hours = d.Result.WorkedHours > 0 ? d.Result.WorkedHours.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + unit : "—";
            Overtime = d.Result.OvertimeHours > 0 ? "+" + d.Result.OvertimeHours.ToString("0.##", CultureInfo.GetCultureInfo("fr-FR")) + unit : string.Empty;
            Word = vm.FindingWord(d.Result.Finding);
            InAttendance = d.Action == DayPlanAction.Nothing
                ? vm.One("Déjà dans la présence / موجود في الحضور")
                : d.Action == DayPlanAction.Conflict ? vm.One("Modifié à la main : gardé tel quel / عُدّل يدويا: يبقى كما هو")
                : d.Action == DayPlanAction.Protected || d.Action == DayPlanAction.ClosedMonth ? vm.One("Gardé tel quel (congé ou mois clôturé) / يبقى كما هو (عطلة أو شهر مغلق)")
                : vm.One("À ajouter / للإضافة");
        }

        /// <summary>1.70.0 — a row of the device's history: a known employee, or a device number tied to nobody (marked, never hidden).</summary>
        public ResultRow(HistoryRow h, TimeClockViewModel vm, HandDay hand = null)
        {
            EmployeeId = h.EmployeeId;
            Day = h.Date;
            IsHand = hand != null;
            var fr = CultureInfo.GetCultureInfo("fr-FR");
            IsUnknown = !h.Known;
            Name = h.Known ? h.EmployeeName
                : vm.One("N° " + h.Number + (string.IsNullOrWhiteSpace(h.DeviceName) ? "" : " (" + h.DeviceName.Trim() + ")") + (h.Ignored ? " — ignoré / رقم " : " — non relié / رقم ")
                         + h.Number + (string.IsNullOrWhiteSpace(h.DeviceName) ? "" : " (" + h.DeviceName.Trim() + ")") + (h.Ignored ? " — متجاهل" : " — غير مربوط"));
            Date = h.Date.ToString("ddd dd/MM/yyyy", vm.Arabic ? CultureInfo.GetCultureInfo("ar-DZ") : fr);
            In = h.First.ToString("HH:mm", CultureInfo.InvariantCulture);
            Out = h.Count > 1 ? h.Last.ToString("HH:mm", CultureInfo.InvariantCulture) : "—";
            Hours = h.Hours > 0 ? h.Hours.ToString("0.##", fr) + (vm.Arabic ? " سا" : " h") : "—";
            Overtime = h.Count > 2 ? vm.One(h.Count + " pointages / " + h.Count + " بصمات") : string.Empty;
            Word = !h.Known ? vm.One(h.Ignored ? "Ignoré / متجاهل" : "Numéro non relié / رقم غير مربوط")
                 : h.Count == 1 ? (vm.EntryOnly ? vm.One("Présent (arrivée) / حاضر (وصول)") : vm.One("Un seul pointage / بصمة واحدة")) : vm.One("Présent / حاضر");
            InAttendance = !h.Known ? (h.Ignored ? string.Empty : vm.One("Choisissez l'employé de ce numéro ci-dessus / اختر الموظف لهذا الرقم في الأعلى"))
                : hand != null ? vm.One("Modifié à la main" + HandWho(hand, false) + " — gardé (pointeuse : " + vm.One(hand.DeviceText) + ") / عُدّل يدويا" + HandWho(hand, true) + " — يبقى (الجهاز: " + Arabic(hand.DeviceText) + ")")
                : h.InAttendance ? vm.One("Déjà dans la présence / موجود في الحضور") : vm.One("Pas encore dans la présence / غير مسجل في الحضور بعد");
            RevertText = vm.One("Reprendre la pointeuse / الرجوع إلى قيمة الجهاز");
        }

        /// <summary>1.73.0: « par Karim, le 02/01/2027 09:14 » when the journal knows it.</summary>
        private static string HandWho(HandDay h, bool ar)
        {
            string who = string.IsNullOrWhiteSpace(h.ChangedBy) ? null : h.ChangedBy.Trim();
            string when = h.ChangedAtUtc.HasValue ? h.ChangedAtUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : null;
            if (who == null && when == null) return string.Empty;
            return ar ? (who != null ? " من طرف " + who : "") + (when != null ? " يوم " + when : "")
                      : (who != null ? " par " + who : "") + (when != null ? ", le " + when : "");
        }

        private static string Arabic(string bilingual)
        {
            int i = (bilingual ?? string.Empty).IndexOf(" / ", StringComparison.Ordinal);
            return i < 0 ? bilingual : bilingual.Substring(i + 3);
        }

        /// <summary>1.71.0 — a day the device wrote and a person changed afterwards (« modifié à la main »).</summary>
        public bool IsHand { get; }
        public long? EmployeeId { get; }
        public DateTime Day { get; }
        public string RevertText { get; }

        public bool IsUnknown { get; }
        public string Name { get; }
        public string Date { get; }
        public string In { get; }
        public string Out { get; }
        public string Hours { get; }
        public string Overtime { get; }
        public string Word { get; }
        public string InAttendance { get; }
    }

    // ====================================================================== rows

    public sealed class LinkedDevice : ObservableObject
    {
        private readonly TimeClockViewModel _vm;
        private string _lastResult;
        private int? _offset;

        public LinkedDevice(ClockDevice d, TimeClockViewModel vm) { Device = d; _vm = vm; }
        public ClockDevice Device { get; }
        public string Name => string.IsNullOrWhiteSpace(Device.Name) ? (Device.Model ?? "Pointeuse") : Device.Name;
        public string Address => Device.Address + (Device.Port != 4370 ? ":" + Device.Port : string.Empty);
        public string Model => Device.Model;
        public string LastRead => Device.LastReadUtc.HasValue ? Device.LastReadUtc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture) : "—";
        public string LastResult { get => _lastResult; set => Set(ref _lastResult, value); }
        public int? ClockOffsetMinutes
        {
            get => _offset;
            set { Set(ref _offset, value); Raise(nameof(ClockWrong)); Raise(nameof(ClockText)); }
        }
        public bool ClockWrong => _offset.HasValue && Math.Abs(_offset.Value) >= 3;
        public string ClockText => ClockWrong ? string.Format(TimeClockViewModel.L("Tc_ClockOff"), Math.Abs(_offset.Value)) : string.Empty;

        public bool Matches(ClockInfo i) =>
            (!string.IsNullOrWhiteSpace(i.SerialNumber) && string.Equals(i.SerialNumber, Device.SerialNumber, StringComparison.OrdinalIgnoreCase))
            || (string.IsNullOrWhiteSpace(i.SerialNumber) && i.Address == Device.Address);
    }

    public sealed class FoundDevice : ObservableObject
    {
        private readonly TimeClockViewModel _vm;
        private bool _linked;
        public FoundDevice(ClockInfo info, TimeClockViewModel vm) { Info = info; _vm = vm; }
        public ClockInfo Info { get; }
        public int CommKey { get; set; }
        public string Model => string.IsNullOrWhiteSpace(Info.Model) ? TimeClockViewModel.L("Tc_UnknownModel") : Info.Model;
        public string Address => Info.Address + (Info.Port != 4370 ? ":" + Info.Port : string.Empty) + (Info.Udp ? " (UDP)" : string.Empty);
        public string Users => Info.UserCount.HasValue ? Info.UserCount.Value.ToString(CultureInfo.InvariantCulture) : "—";
        public string StateText
        {
            get
            {
                switch (Info.Reach)
                {
                    case ClockReach.Ok: return TimeClockViewModel.L("Tc_StateFree");
                    case ClockReach.Busy: return TimeClockViewModel.L("Tc_StateBusy");
                    case ClockReach.NeedsCode: return TimeClockViewModel.L("Tc_StateCode");
                    default: return TimeClockViewModel.L("Tc_StateStrange");
                }
            }
        }
        public bool Linked { get => _linked; set => Set(ref _linked, value); }
    }

    public sealed class ReadingItem
    {
        public ReadingItem(ClockReading r, string title, TimeClockViewModel vm)
        {
            Reading = r;
            Title = title;
            Text = r.Problem == null
                ? string.Format(TimeClockViewModel.L("Tc_ReadOk"), r.Users.Count, r.Punches.Count)
                : vm.One(r.Problem);
        }
        public ClockReading Reading { get; }
        public string Title { get; }
        public string Text { get; }
        public bool Ok => Reading.Problem == null;
    }

    public sealed class FileMapRow : ObservableObject
    {
        private string _selected;
        public FileMapRow(string field, string label, List<string> available, string selected) { Field = field; Label = label; Available = available; _selected = selected; }
        public string Field { get; }
        public string Label { get; }
        public List<string> Available { get; }
        public string Selected { get => _selected; set => Set(ref _selected, value); }
    }

    public sealed class EmployeeChoice
    {
        public EmployeeChoice(long id, string name) { Id = id; Name = name; }
        public long Id { get; }
        public string Name { get; }
        public override string ToString() => Name;
    }

    public sealed class MatchItem : ObservableObject
    {
        private readonly TimeClockViewModel _vm;
        private EmployeeChoice _chosen;

        public MatchItem(MatchRow row, TimeClockViewModel vm)
        {
            Row = row;
            _vm = vm;
            if (row.Verdict.EmployeeId.HasValue) _chosen = vm.EmployeeList.FirstOrDefault(e => e.Id == row.Verdict.EmployeeId.Value);
        }

        public MatchRow Row { get; }
        public string DeviceName => string.IsNullOrWhiteSpace(Row.Verdict.User.Name) ? "(" + TimeClockViewModel.L("Tc_NoName") + ")" : Row.Verdict.User.Name;
        public string Number => Row.Verdict.User.Number;
        public string Door => Row.DoorName;
        public string EmployeeName => Row.EmployeeName ?? "—";
        public string Reason => NameMatcher.Explain(Row.Verdict.Reason, _vm.Arabic ? "ar" : "fr");
        public string Level => "L" + (int)Row.Verdict.Level;
        public string Punches => Row.PunchCount.ToString(CultureInfo.InvariantCulture);
        public bool CanConfirm => Row.Verdict.EmployeeId.HasValue && !Row.Confirmed;
        public string Candidates => string.Join(" · ", Row.Verdict.Candidates.Where(c => c.Score >= 0.3).Take(4).Select(c => c.Display));
        public List<EmployeeChoice> Choices => _vm.EmployeeList;
        public EmployeeChoice Chosen
        {
            get => _chosen;
            set { Set(ref _chosen, value); CommandManager.InvalidateRequerySuggested(); }
        }
    }

    public sealed class PreviewRow : ObservableObject
    {
        private readonly TimeClockViewModel _vm;
        public PreviewRow(PreviewDay d, TimeClockViewModel vm)
        {
            Day = d;
            _vm = vm;
            SettleChoices = new List<KeyValuePair<SettleChoice, string>>
            {
                new KeyValuePair<SettleChoice, string>(SettleChoice.LeaveAsIs, TimeClockViewModel.L("Tc_Settle_LeaveAsIs")),
                new KeyValuePair<SettleChoice, string>(SettleChoice.PresentNormalDay, TimeClockViewModel.L("Tc_Settle_Present")),
                new KeyValuePair<SettleChoice, string>(SettleChoice.Absent, TimeClockViewModel.L("Tc_Settle_Absent")),
                new KeyValuePair<SettleChoice, string>(SettleChoice.HalfDay, TimeClockViewModel.L("Tc_Settle_Half")),
                new KeyValuePair<SettleChoice, string>(SettleChoice.TypedTime, TimeClockViewModel.L("Tc_Settle_Typed"))
            };
        }

        public PreviewDay Day { get; }
        public string Date => Day.Date.ToString("ddd dd/MM", _vm.Arabic ? new CultureInfo("ar-DZ") : new CultureInfo("fr-FR"));
        public string Employee => Day.EmployeeName;
        public string Punches => Day.Result == null ? "" : (Day.Result.FirstPunch ?? "—") + (Day.Result.LastPunch != null ? OptiPaie.Desktop.Localization.UiArrow.Between + Day.Result.LastPunch : "");
        public string DeviceText => Describe(Day.Device) + (Day.Device != null && Day.Result != null && Day.Result.EarlyMinutes > 0
            ? "  −" + Day.Result.EarlyMinutes.ToString(CultureInfo.InvariantCulture) + "′ " + TimeClockViewModel.L("Tc_EarlyShort") : string.Empty);
        public string ExistingText => Day.Existing == null ? TimeClockViewModel.L("Tc_NoRecord") : Describe(Day.Existing);
        public string ActionText => TimeClockViewModel.L("Tc_Action_" + Day.Action);
        public string Note => Day.Result?.Note == null ? string.Empty : _vm.One(Day.Result.Note);
        public bool IsConflict => Day.Action == DayPlanAction.Conflict;
        public bool IsToSettle => Day.Action == DayPlanAction.ToSettle;
        public bool Flagged => Day.Flagged;
        public List<KeyValuePair<SettleChoice, string>> SettleChoices { get; }

        public bool UseDevice
        {
            get => Day.UseDevice;
            set { Day.UseDevice = value; Raise(); _vm.PreviewChanged(); }
        }

        public SettleChoice Settle
        {
            get => Day.Settle;
            set { Day.Settle = value; Raise(); Raise(nameof(NeedsTime)); _vm.PreviewChanged(); }
        }

        public bool NeedsTime => Day.Settle == SettleChoice.TypedTime;
        public string TypedTime
        {
            get => Day.TypedTime;
            set { Day.TypedTime = value; Raise(); _vm.PreviewChanged(); }
        }

        private static string Describe(DayValues v)
        {
            if (v == null) return string.Empty;
            string key = v.Status == Core.Enums.AttendanceStatus.JustifiedAbsence ? "Att_St_Justified"
                       : v.Status == Core.Enums.AttendanceStatus.HalfDay ? "Att_St_Half" : "Att_St_" + v.Status;
            string s = TimeClockViewModel.L(key);
            if (v.CheckIn != null || v.CheckOut != null) s += "  " + (v.CheckIn ?? "—") + OptiPaie.Desktop.Localization.UiArrow.Between + (v.CheckOut ?? "—");
            if (v.WorkedHours > 0) s += "  " + v.WorkedHours.ToString("0.##", CultureInfo.InvariantCulture) + " h";
            if (v.LateMinutes > 0) s += "  +" + v.LateMinutes + "′";
            if (v.OvertimeHours > 0) s += "  HS " + v.OvertimeHours.ToString("0.##", CultureInfo.InvariantCulture);
            return s;
        }
    }
}
