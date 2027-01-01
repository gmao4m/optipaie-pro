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
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// 1.71.0 — « Réglages du pointage »: EVERY pointage setting in one screen. The start time and the lateness tolerance
    /// (one rule for the device and the screens typed by hand), the working week (moved here from the device window),
    /// one device or two, the linked devices and « Ajouter une pointeuse », the automatic sync, the automatic insert
    /// (OFF by default), « Compter à partir du ». The older buttons (calendar, weeks per employee, attendance settings)
    /// open from here too; nothing was deleted.
    /// </summary>
    public sealed class PointageSettingsViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly ITimeClockService _clock;
        private readonly long _companyId;
        private string _start, _tolerance, _status, _loadedStart, _loadedTolerance;
        private bool _autoSync, _autoInsert, _confirmed;
        private DeviceMode _mode;
        private DateTime? _countFrom;
        private TimeSpan? _usualArrival;
        private bool[] _usualDays;

        public PointageSettingsViewModel(AppServices services, ITimeClockService clock, long companyId)
        {
            _services = services;
            _clock = clock;
            _companyId = companyId;
            Week = new WeekEditor(() => Arabic);
            SaveCommand = new RelayCommand(Save);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
            UseSuggestionCommand = new RelayCommand(UseSuggestion, () => HasSuggestion);
            AddDeviceCommand = new RelayCommand(AddDevice);
            AddOverrideCommand = new RelayCommand(() => Week.AddOverride());
            RemoveOverrideCommand = new RelayCommand(p => Week.RemoveOverride(p as OverrideRow));
            AddPersonCommand = new RelayCommand(() => Week.AddPerson(), () => Week.PersonToAdd != null);
            RemovePersonCommand = new RelayCommand(p => Week.RemovePerson(p as PersonRow));
            SaveWeekCommand = SaveCommand; // the week editor's own button saves the whole screen
            WorkCalendarCommand = new RelayCommand(OpenWorkCalendar);
            WorkWeeksCommand = new RelayCommand(OpenWorkWeeks);
            AttendanceSettingsCommand = new RelayCommand(OpenAttendanceSettings);
            Load();
        }

        public Action RequestClose { get; set; }
        internal bool Arabic => string.Equals(_services.Localization?.CurrentLanguage, "ar", StringComparison.OrdinalIgnoreCase);
        private string One(string fr, string ar) => Arabic ? ar : fr;
        private static string L(string key) => TranslationSource.Instance[key];

        public WeekEditor Week { get; }
        public ObservableCollection<string> DeviceLines { get; } = new ObservableCollection<string>();

        // ------------------------------------------------------------------ texts (FR / AR)

        public string Title => One("Réglages du pointage", "إعدادات الحضور");
        public string Intro => One("Tous les réglages du pointage sont ici, à un seul endroit. Rien n'est modifié sur la pointeuse.", "كل إعدادات الحضور هنا، في مكان واحد. لا يتغير أي شيء في جهاز البصمة.");
        public string StartTitle => One("Heure d'arrivée et retard", "ساعة الوصول والتأخر");
        public string StartLabel => One("Heure d'arrivée (HH:mm)", "ساعة الوصول (HH:mm)");
        public string ToleranceLabel => One("Tolérance de retard (minutes)", "التسامح في التأخر (دقائق)");
        public string LateRuleText => One("Au-delà de la tolérance, le retard compte depuis l'heure d'arrivée : avec 08:00 et 15 minutes, 08:14 est à l'heure et 08:40 est « En retard, 40 min ». La même règle vaut pour la pointeuse et pour la saisie à la main.",
                                          "بعد التسامح يُحسب التأخر من ساعة الوصول: مع 08:00 و15 دقيقة، 08:14 في الوقت و08:40 « متأخر، 40 دقيقة ». نفس القاعدة لجهاز البصمة وللإدخال اليدوي.");
        public string WeekTitle => One("Semaine de travail", "أسبوع العمل");
        public string DevicesTitle => One("Pointeuses", "أجهزة البصمة");
        public string ModeLabel => One("Comment vos salariés pointent", "كيف يبصم عمالك");
        public string ModeAutoText => One("Automatique (le programme regarde les pointages)", "تلقائي (البرنامج ينظر إلى البصمات)");
        public string ModeEntryText => One("Une seule pointeuse, à l'entrée", "جهاز واحد عند الدخول");
        public string ModeBothText => One("Arrivée et départ pointés (une pointeuse utilisée deux fois, ou deux pointeuses)", "الدخول والخروج يُبصمان (جهاز يُستعمل مرتين، أو جهازان)");
        public string EntryOnlyNote => One("Avec une seule pointeuse à l'entrée : un pointage = présent, le premier pointage du jour = l'arrivée, aucune sortie n'est demandée, les heures travaillées viennent de la semaine de travail. Les heures supplémentaires se saisissent à la main : le programme ne les invente jamais.",
                                           "مع جهاز واحد عند الدخول: بصمة = حاضر، أول بصمة في اليوم = الوصول، لا يُطلب الخروج، ساعات العمل تأتي من أسبوع العمل. الساعات الإضافية تُدخل يدويا: البرنامج لا يخترعها أبدا.");
        public string AddDeviceText => One("Ajouter une pointeuse", "إضافة جهاز بصمة");
        public string SyncTitle => One("Synchronisation", "المزامنة");
        public string AutoSyncText => One("Lire les pointeuses toute seule : à l'ouverture du programme, puis toutes les 15 minutes (sans rien bloquer)", "قراءة الأجهزة تلقائيا: عند فتح البرنامج، ثم كل 15 دقيقة (بدون تعطيل أي شيء)");
        public string AutoInsertText => One("Mettre automatiquement dans la présence (désactivé par défaut). Un jour modifié à la main n'est jamais touché.", "الإدخال التلقائي في الحضور (متوقف افتراضيا). اليوم المعدّل يدويا لا يُلمس أبدا.");
        public string SyncIsNotImportText => One("Lire n'est pas écrire : la lecture garde les pointages dans le programme ; la présence ne change que si vous le demandez.", "القراءة ليست كتابة: القراءة تحفظ البصمات في البرنامج؛ الحضور لا يتغير إلا إذا طلبت ذلك.");
        public string CountFromTitle => One("Compter à partir du", "الحساب ابتداء من");
        public string OtherTitle => One("Autres réglages (au même endroit)", "إعدادات أخرى (في نفس المكان)");
        public string WorkCalendarText => L("Att_WorkCalendarButton");
        public string WorkWeeksText => L("Week_Button");
        public string AttendanceSettingsText => One("Paramètres de la saisie à la main", "إعدادات الإدخال اليدوي");
        public string SaveText => One("Enregistrer", "حفظ");
        public string CloseText => L("Tc_Close");
        public string UseSuggestionText => One("Utiliser ces réglages", "استعمال هذه الإعدادات");

        // ------------------------------------------------------------------ values

        public string Start { get => _start; set => Set(ref _start, value); }
        public string Tolerance { get => _tolerance; set => Set(ref _tolerance, value); }
        public bool AutoSync { get => _autoSync; set => Set(ref _autoSync, value); }
        public bool AutoInsert { get => _autoInsert; set => Set(ref _autoInsert, value); }
        public DateTime? CountFrom { get => _countFrom; set { if (Set(ref _countFrom, value)) Raise(nameof(CountFromText)); } }
        // 1.73.0 — « Comment enregistrez-vous la présence ? » (the same question the attendance screen asks once)
        private RecordMode _record = RecordMode.Manual;
        public string RecordTitle => RecordModeTexts.Question(_rtl);
        public string RecordIntro => RecordModeTexts.Intro(_rtl);
        public string RecordManualText => RecordModeTexts.Title(RecordMode.Manual, _rtl) + " — " + RecordModeTexts.Text(RecordMode.Manual, _rtl);
        public string RecordDeviceText => RecordModeTexts.Title(RecordMode.Device, _rtl) + " — " + RecordModeTexts.Text(RecordMode.Device, _rtl);
        public string RecordBothText => RecordModeTexts.Title(RecordMode.Both, _rtl) + " — " + RecordModeTexts.Text(RecordMode.Both, _rtl);
        public bool RecordManual { get => _record == RecordMode.Manual; set { if (value) SetRecord(RecordMode.Manual); } }
        public bool RecordDevice { get => _record == RecordMode.Device; set { if (value) SetRecord(RecordMode.Device); } }
        public bool RecordBoth { get => _record == RecordMode.Both; set { if (value) SetRecord(RecordMode.Both); } }
        private void SetRecord(RecordMode m) { _record = m; Raise(nameof(RecordManual)); Raise(nameof(RecordDevice)); Raise(nameof(RecordBoth)); }
        private static bool _rtl => OptiPaie.Desktop.Localization.TranslationSource.Instance.IsRightToLeft;

        public bool ModeAuto { get => _mode == DeviceMode.Auto; set { if (value) SetMode(DeviceMode.Auto); } }
        public bool ModeEntryOnly { get => _mode == DeviceMode.EntryOnly; set { if (value) SetMode(DeviceMode.EntryOnly); } }
        public bool ModeBoth { get => _mode == DeviceMode.EntryAndExit; set { if (value) SetMode(DeviceMode.EntryAndExit); } }
        public string Status { get => _status; private set => Set(ref _status, value); }

        private void SetMode(DeviceMode m)
        {
            _mode = m;
            Raise(nameof(ModeAuto)); Raise(nameof(ModeEntryOnly)); Raise(nameof(ModeBoth)); Raise(nameof(ResolvedModeText));
        }

        public string ResolvedModeText
        {
            get
            {
                if (_mode != DeviceMode.Auto) return string.Empty;
                DeviceMode r;
                try { r = _clock.ResolvedMode(_companyId); } catch (Exception) { return string.Empty; }
                return r == DeviceMode.EntryOnly
                    ? One("En ce moment : une seule pointeuse à l'entrée (la plupart des jours n'ont qu'un pointage).", "حاليا: جهاز واحد عند الدخول (أغلب الأيام فيها بصمة واحدة).")
                    : One("En ce moment : arrivée et départ pointés.", "حاليا: الدخول والخروج يُبصمان.");
            }
        }

        /// <summary>The start time was never confirmed: the screen says the values are the defaults, and what the device shows.</summary>
        public bool NotConfirmed => !_confirmed;
        public string NotConfirmedText
        {
            get
            {
                string def = One("Heure d'arrivée " + (_loadedStart ?? "08:00") + " et tolérance " + (_loadedTolerance ?? "10") + " min : ce sont les réglages par défaut, pas encore confirmés.",
                                 "ساعة الوصول " + (_loadedStart ?? "08:00") + " والتسامح " + (_loadedTolerance ?? "10") + " دقيقة: هذه الإعدادات الافتراضية، لم تُؤكَّد بعد.");
                if (!HasSuggestion) return def + " " + One("Vérifiez-les puis appuyez sur « Enregistrer ».", "تحقق منها ثم اضغط « حفظ ».");
                return def + Environment.NewLine + SuggestionText;
            }
        }

        public bool HasSuggestion => _usualArrival.HasValue || _usualDays != null;
        public string SuggestionText
        {
            get
            {
                var fr = new List<string>(); var ar = new List<string>();
                if (_usualArrival.HasValue)
                {
                    fr.Add("vos salariés arrivent en général vers " + _usualArrival.Value.ToString(@"hh\:mm", CultureInfo.InvariantCulture));
                    ar.Add("عمالك يصلون عادة حوالي " + _usualArrival.Value.ToString(@"hh\:mm", CultureInfo.InvariantCulture));
                }
                if (_usualDays != null)
                {
                    fr.Add("ils pointent le " + Days(_usualDays, false));
                    ar.Add("يبصمون أيام " + Days(_usualDays, true));
                }
                return One("D'après la pointeuse, " + string.Join(", ", fr) + ".", "حسب جهاز البصمة، " + string.Join("، ", ar) + ".");
            }
        }

        private static string Days(bool[] d, bool ar)
        {
            var c = CultureInfo.GetCultureInfo(ar ? "ar-DZ" : "fr-FR");
            // Saturday first (the Algerian week), then Sunday … Friday.
            int[] order = { 6, 0, 1, 2, 3, 4, 5 };
            return string.Join(ar ? "، " : ", ", order.Where(i => d[i]).Select(i => c.DateTimeFormat.GetDayName((DayOfWeek)i)));
        }

        public string CountFromText
        {
            get
            {
                int older = 0;
                try
                {
                    if (_countFrom.HasValue) older = _clock.CountPunchesBefore(_companyId, _countFrom.Value);
                }
                catch (Exception) { }
                string n = older.ToString("N0", CultureInfo.GetCultureInfo("fr-FR"));
                return older == 0
                    ? One("Les pointages avant cette date ne comptent ni dans les chiffres ni dans la présence. Ils restent gardés, rien n'est jamais supprimé.", "البصمات قبل هذا التاريخ لا تُحسب في الأرقام ولا في الحضور. تبقى محفوظة، لا يُحذف أي شيء أبدا.")
                    : One(n + " pointages plus anciens sont gardés dans le programme mais ne comptent ni dans les chiffres ni dans la présence. Rien n'est supprimé, ni ici ni sur la pointeuse.",
                          n + " بصمة أقدم محفوظة في البرنامج لكنها لا تُحسب في الأرقام ولا في الحضور. لا يُحذف أي شيء، لا هنا ولا في الجهاز.");
            }
        }

        // ------------------------------------------------------------------ commands

        public ICommand SaveCommand { get; }
        public ICommand CloseCommand { get; }
        public ICommand UseSuggestionCommand { get; }
        public ICommand AddDeviceCommand { get; }
        public ICommand SaveWeekCommand { get; }
        public ICommand AddOverrideCommand { get; }
        public ICommand RemoveOverrideCommand { get; }
        public ICommand AddPersonCommand { get; }
        public ICommand RemovePersonCommand { get; }
        public ICommand WorkCalendarCommand { get; }
        public ICommand WorkWeeksCommand { get; }
        public ICommand AttendanceSettingsCommand { get; }

        private void Load()
        {
            WeekSetup w = _clock.GetSetup(_companyId, DateTime.Today);
            Week.Load(w, _clock.FirstOpenDay(_companyId), _services.Employees.GetByCompany(_companyId, true).Where(e => !e.IsDeleted).ToList());
            DayPlan first = w.Days.FirstOrDefault(d => d != null && d.Kind != DayKind.Rest);
            _loadedStart = first?.Start ?? "08:00";
            _loadedTolerance = (w.Rules ?? new PunchRules()).LateToleranceMinutes.ToString(CultureInfo.InvariantCulture);
            Start = _loadedStart;
            Tolerance = _loadedTolerance;
            PointagePrefs p = _clock.GetPrefs(_companyId);
            AutoSync = p.AutoSync;
            AutoInsert = p.AutoInsert;
            _mode = p.Mode;
            SetRecord(p.RecordMode != RecordMode.NotAsked ? p.RecordMode : (_clock.GetDevices(_companyId).Count > 0 ? RecordMode.Both : RecordMode.Manual));
            _countFrom = _clock.CountFrom(_companyId);
            _confirmed = _clock.StartConfirmed(_companyId);
            try { _usualArrival = _clock.UsualArrival(_companyId); _usualDays = _clock.UsualWorkDays(_companyId); } catch (Exception) { }
            LoadDevices();
            foreach (string n in new[] { nameof(ModeAuto), nameof(ModeEntryOnly), nameof(ModeBoth), nameof(ResolvedModeText), nameof(CountFrom), nameof(CountFromText),
                                         nameof(NotConfirmed), nameof(NotConfirmedText), nameof(HasSuggestion), nameof(SuggestionText) }) Raise(n);
        }

        private void LoadDevices()
        {
            DeviceLines.Clear();
            ClockSyncState st = null;
            try { st = _clock.GetSyncState(_companyId); } catch (Exception) { }
            List<ClockDevice> devices = _clock.GetDevices(_companyId).Where(d => !d.IsDeleted).ToList();
            foreach (ClockDevice d in devices)
            {
                string last = d.LastReadUtc.HasValue ? PointageSync.Ago(d.LastReadUtc.Value, DateTime.UtcNow, Arabic) : One("pas encore lue", "لم يُقرأ بعد");
                string line = (d.Model ?? d.Name) + " · " + One("n° ", "الرقم ") + (d.SerialNumber ?? "—") + " · " + d.Address + ":" + d.Port
                              + " · " + One("dernière lecture ", "آخر قراءة ") + last;
                if (st != null && devices.Count == 1 && (st.People > 0 || st.Punches > 0))
                    line += Environment.NewLine + st.People + One(" personnes · ", " شخص · ") + st.Punches.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + One(" pointages", " بصمة")
                            + (st.Oldest.HasValue && st.Newest.HasValue ? " · " + st.Oldest.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " → " + st.Newest.Value.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : string.Empty);
                DeviceLines.Add(line);
            }
            if (devices.Count == 0) DeviceLines.Add(One("Aucune pointeuse reliée.", "لا يوجد جهاز مربوط."));
        }

        private void UseSuggestion()
        {
            if (_usualArrival.HasValue)
            {
                // Rounded down to the quarter hour: 08:07 → 08:00 (the arrival time of a company is a round time).
                int m = (int)_usualArrival.Value.TotalMinutes / 15 * 15;
                Start = TimeSpan.FromMinutes(m).ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            }
            if (_usualDays != null)
                for (int i = 0; i < 7 && i < Week.Days.Count; i++)
                {
                    DayRow d = Week.Days[i];
                    if (!_usualDays[i]) d.Kind = DayKind.Rest;
                    else if (d.Kind == DayKind.Rest) { d.Kind = DayKind.Full; d.Start = Start; }
                }
            Status = One("Réglages proposés remplis : vérifiez-les, puis « Enregistrer ».", "تم ملء الإعدادات المقترحة: تحقق منها، ثم « حفظ ».");
        }

        private void Save()
        {
            if (PunchDays.Parse(Start) == null) { Status = One("L'heure d'arrivée n'est pas valable (exemple : 08:00).", "ساعة الوصول غير صالحة (مثال: 08:00)."); return; }
            if (!int.TryParse(Tolerance, NumberStyles.Integer, CultureInfo.InvariantCulture, out int tol) || tol < 0 || tol > 240)
            { Status = One("La tolérance doit être un nombre de minutes entre 0 et 240.", "التسامح يجب أن يكون عدد دقائق بين 0 و 240."); return; }
            // One tolerance: the field at the top wins; if only the one in the week's rules was changed, that one.
            if (Tolerance == _loadedTolerance && int.TryParse(Week.LateTolerance, NumberStyles.Integer, CultureInfo.InvariantCulture, out int wt) && wt >= 0 && wt <= 240) tol = wt;
            Week.LateTolerance = tol.ToString(CultureInfo.InvariantCulture);
            string error = Week.Build(out WeekSetup setup);
            if (error != null) { Status = error; return; }
            Result<DateTime> w = _clock.SaveSetup(_companyId, setup);
            if (w.IsFailure) { Status = One(Fr(w.Error), Ar(w.Error)); return; }
            bool[] days = Week.Days.Select(d => d.Kind != DayKind.Rest).ToArray();
            Result r = _clock.SaveStart(_companyId, Start, tol, days);
            if (r.IsFailure) { Status = One(Fr(r.Error), Ar(r.Error)); return; }
            PointagePrefs p = _clock.GetPrefs(_companyId);
            p.AutoSync = AutoSync;
            p.AutoInsert = AutoInsert;
            p.Mode = _mode;
            p.RecordMode = _record;
            p.CountFrom = _countFrom?.Date;
            Result pr = _clock.SavePrefs(_companyId, p);
            if (pr.IsFailure) { Status = One(Fr(pr.Error), Ar(pr.Error)); return; }
            Load();
            PointageSync.Raise();
            Status = One("Enregistré. Les jours à venir et le prochain import utilisent ces réglages (le calendrier de travail de la société suit les mêmes jours) ; un mois clôturé ne change pas.",
                         "تم الحفظ. الأيام القادمة والإدخال القادم يستعملان هذه الإعدادات (رزنامة عمل الشركة تتبع نفس الأيام)؛ الشهر المغلق لا يتغير.");
        }

        private static string Fr(string b) { int i = (b ?? "").IndexOf(" / ", StringComparison.Ordinal); return i < 0 ? b : b.Substring(0, i); }
        private static string Ar(string b) { int i = (b ?? "").IndexOf(" / ", StringComparison.Ordinal); return i < 0 ? b : b.Substring(i + 3); }

        private Window Owner() => Application.Current?.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive) ?? Application.Current?.MainWindow;

        private void AddDevice()
        {
            var vm = new AddDeviceViewModel(_services, _clock, _companyId);
            var win = new OptiPaie.Desktop.Views.AddDeviceWindow { DataContext = vm, Owner = Owner() };
            App.ApplyFlowDirection(win);
            vm.RequestClose = () => win.Close();
            win.Closed += (s, e) => vm.Cancel();
            win.ShowDialog();
            LoadDevices();
            Raise(nameof(ResolvedModeText));
            PointageSync.Raise();
        }

        private void OpenWorkCalendar()
        {
            var vm = new OptiPaie.Desktop.ViewModels.WorkCalendarViewModel(_services);
            var window = new OptiPaie.Desktop.Views.WorkCalendarWindow { DataContext = vm, Owner = Owner() };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => { try { window.DialogResult = ok; } catch { window.Close(); } };
            window.ShowDialog();
        }

        private void OpenWorkWeeks()
        {
            var vm = new WorkWeeksViewModel(_services, _companyId);
            var window = new OptiPaie.Desktop.Views.WorkWeeksWindow { DataContext = vm, Owner = Owner() };
            App.ApplyFlowDirection(window);
            vm.RequestClose = () => window.Close();
            window.ShowDialog();
        }

        private void OpenAttendanceSettings()
        {
            var vm = new OptiPaie.Desktop.ViewModels.AttendanceSettingsViewModel(_services.Attendance);
            var window = new OptiPaie.Desktop.Views.AttendanceSettingsWindow { DataContext = vm, Owner = Owner() };
            App.ApplyFlowDirection(window);
            vm.RequestClose = ok => window.DialogResult = ok;
            window.ShowDialog();
            Load();
        }
    }
}
