using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.TimeClock;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// 1.71.0 — « Ajouter une pointeuse » in three steps: 1. search the network or type the address · 2. confirm the
    /// device found · 3. done. The program fills in everything else (name, port, protocol variant). Read only: the
    /// device is never written to.
    /// </summary>
    public sealed class AddDeviceViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly ITimeClockService _clock;
        private readonly long _companyId;
        private readonly CancellationTokenSource _life = new CancellationTokenSource();
        private int _step = 1;
        private bool _busy;
        private string _address, _status, _doneText;

        public AddDeviceViewModel(AppServices services, ITimeClockService clock, long companyId)
        {
            _services = services;
            _clock = clock;
            _companyId = companyId;
            SearchCommand = new RelayCommand(() => _ = SearchAsync(), () => !Busy);
            TryCommand = new RelayCommand(() => _ = TryAsync(), () => !Busy && !string.IsNullOrWhiteSpace(Address));
            ChooseCommand = new RelayCommand(p => Choose(p as Candidate), p => p is Candidate c && c.CanLink && !Busy);
            BackCommand = new RelayCommand(() => Step = 1, () => !Busy && Step == 2);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
        }

        public Action RequestClose { get; set; }
        private bool Arabic => string.Equals(_services.Localization?.CurrentLanguage, "ar", StringComparison.OrdinalIgnoreCase);
        private string One(string fr, string ar) => Arabic ? ar : fr;
        private string One(string bilingual)
        {
            if (string.IsNullOrEmpty(bilingual)) return bilingual;
            int i = bilingual.IndexOf(" / ", StringComparison.Ordinal);
            return i < 0 ? bilingual : (Arabic ? bilingual.Substring(i + 3) : bilingual.Substring(0, i));
        }

        public ObservableCollection<Candidate> Found { get; } = new ObservableCollection<Candidate>();

        public int Step
        {
            get => _step;
            private set { if (Set(ref _step, value)) { Raise(nameof(IsStep1)); Raise(nameof(IsStep2)); Raise(nameof(IsStep3)); Raise(nameof(StepLine)); } }
        }

        public bool IsStep1 => Step == 1;
        public bool IsStep2 => Step == 2;
        public bool IsStep3 => Step == 3;
        public bool Busy { get => _busy; private set { if (Set(ref _busy, value)) CommandManager.InvalidateRequerySuggested(); } }
        public string Address { get => _address; set => Set(ref _address, value); }
        public string Status { get => _status; private set => Set(ref _status, value); }
        public string DoneText { get => _doneText; private set => Set(ref _doneText, value); }
        public bool NothingFound => Step == 2 && Found.Count == 0;

        public string Title => One("Ajouter une pointeuse", "إضافة جهاز بصمة");
        public string StepLine => One("Étape " + Step + " sur 3 : " + (Step == 1 ? "chercher" : Step == 2 ? "confirmer" : "terminé"),
                                      "الخطوة " + Step + " من 3: " + (Step == 1 ? "البحث" : Step == 2 ? "التأكيد" : "تم"));
        public string Step1Text => One("La pointeuse doit être allumée et branchée au même réseau que ce PC. Le programme la cherche tout seul, ou vous tapez son adresse (menu de la pointeuse : Comm. → Ethernet → Adresse IP).",
                                       "يجب أن يكون الجهاز مشغّلا وموصولا بنفس شبكة هذا الحاسوب. البرنامج يبحث عنه وحده، أو تكتب عنوانه (قائمة الجهاز: Comm. ← Ethernet ← عنوان IP).");
        public string SearchText => One("Chercher sur le réseau", "البحث في الشبكة");
        public string AddressLabel => One("ou son adresse :", "أو عنوانه:");
        public string TryText => One("Essayer cette adresse", "تجربة هذا العنوان");
        public string Step2Text => One("Voici ce qui a répondu. Choisissez votre pointeuse :", "هذا ما ردّ. اختر جهازك:");
        public string ChooseText => One("C'est celle-ci", "هذا هو");
        public string NothingText => One("Aucune pointeuse n'a répondu. Vérifiez qu'elle est allumée et sur le même réseau, puis réessayez ; ou tapez son adresse.",
                                         "لم يرد أي جهاز. تأكد أنه مشغّل وعلى نفس الشبكة، ثم أعد المحاولة؛ أو اكتب عنوانه.");
        public string BackText => One("← Retour", "← رجوع");
        public string CloseText => One("Fermer", "إغلاق");

        public ICommand SearchCommand { get; }
        public ICommand TryCommand { get; }
        public ICommand ChooseCommand { get; }
        public ICommand BackCommand { get; }
        public ICommand CloseCommand { get; }

        public void Cancel() { try { _life.Cancel(); } catch (Exception) { } }

        private async Task SearchAsync()
        {
            Busy = true;
            Status = One("Recherche sur le réseau… (jusqu'à une minute)", "البحث في الشبكة… (حتى دقيقة)");
            SearchOutcome s;
            try { s = await Task.Run(() => _clock.SearchReported(_companyId, _life.Token)).ConfigureAwait(true); }
            catch (Exception) { s = new SearchOutcome(); }
            Busy = false;
            Found.Clear();
            var linked = _clock.GetDevices(_companyId).Where(d => !d.IsDeleted).ToList();
            foreach (ClockInfo i in s.Found ?? new System.Collections.Generic.List<ClockInfo>())
                Found.Add(new Candidate(i, 0, linked.Any(d => (!string.IsNullOrEmpty(i.SerialNumber) && d.SerialNumber == i.SerialNumber) || (d.Address == i.Address && d.Port == i.Port)), Arabic));
            Status = null;
            Step = 2;
            Raise(nameof(NothingFound));
        }

        private async Task TryAsync()
        {
            string raw = (Address ?? string.Empty).Trim();
            int port = 4370;
            int colon = raw.LastIndexOf(':');
            if (colon > 0 && int.TryParse(raw.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p > 0) { port = p; raw = raw.Substring(0, colon); }
            Busy = true;
            Status = One("Essai de l'adresse " + raw + "…", "تجربة العنوان " + raw + "…");
            ClockReading r;
            try { r = await Task.Run(() => _clock.ProbeReported(_companyId, raw, port, 0, _life.Token)).ConfigureAwait(true); }
            catch (Exception) { r = new ClockReading { Info = { Address = raw, Port = port, Reach = ClockReach.Unreachable }, Problem = ZkClock.Plain.Unreachable }; }
            Busy = false;
            Found.Clear();
            ClockInfo info = r.Info;
            if (info.Reach == ClockReach.Ok || info.Reach == ClockReach.NeedsCode || info.Reach == ClockReach.Busy)
            {
                var linked = _clock.GetDevices(_companyId).Where(d => !d.IsDeleted).ToList();
                Found.Add(new Candidate(info, 0, linked.Any(d => (!string.IsNullOrEmpty(info.SerialNumber) && d.SerialNumber == info.SerialNumber) || (d.Address == info.Address && d.Port == info.Port)), Arabic));
                Status = null;
                Step = 2;
            }
            else Status = One(r.Problem ?? ZkClock.Plain.Unreachable);
            Raise(nameof(NothingFound));
        }

        private void Choose(Candidate c)
        {
            Result<long> r = _clock.LinkDevice(_companyId, c.Info, c.CommKey, c.Info.Model);
            if (r.IsFailure) { Status = One(r.Error); return; }
            DoneText = One("C'est fait : « " + c.Model + " » (n° " + (c.Info.SerialNumber ?? "—") + ", " + c.Info.Address + ") est reliée. Ses pointages seront lus tout seuls dans un instant, puis toutes les 15 minutes.",
                           "تم: « " + c.Model + " » (الرقم " + (c.Info.SerialNumber ?? "—") + "، " + c.Info.Address + ") مربوط. ستُقرأ بصماته وحدها بعد قليل، ثم كل 15 دقيقة.");
            Step = 3;
            _ = PointageSync.RunAsync();
        }

        /// <summary>A device that answered, with its identity.</summary>
        public sealed class Candidate
        {
            public Candidate(ClockInfo info, int commKey, bool linked, bool arabic)
            {
                Info = info; CommKey = commKey; Linked = linked;
                Model = string.IsNullOrWhiteSpace(info.Model) ? (arabic ? "جهاز بصمة" : "Pointeuse") : info.Model;
                string fr = "n° " + (info.SerialNumber ?? "—") + " · " + info.Address + (info.Port != 4370 ? ":" + info.Port : string.Empty)
                            + (info.UserCount.HasValue ? " · " + info.UserCount + " personnes" : string.Empty)
                            + (info.PunchCount.HasValue ? " · " + info.PunchCount.Value.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + " pointages" : string.Empty);
                string ar = "الرقم " + (info.SerialNumber ?? "—") + " · " + info.Address + (info.Port != 4370 ? ":" + info.Port : string.Empty)
                            + (info.UserCount.HasValue ? " · " + info.UserCount + " شخص" : string.Empty)
                            + (info.PunchCount.HasValue ? " · " + info.PunchCount.Value.ToString("N0", CultureInfo.GetCultureInfo("fr-FR")) + " بصمة" : string.Empty);
                Identity = arabic ? ar : fr;
                if (linked) Identity += arabic ? " · مربوط مسبقا" : " · déjà reliée";
                else if (info.Reach == ClockReach.NeedsCode) Identity += arabic ? " · يطلب رمز اتصال" : " · demande un code de communication";
                else if (info.Reach == ClockReach.Busy) Identity += arabic ? " · يستعمله برنامج آخر الآن" : " · occupée par un autre programme en ce moment";
            }

            public ClockInfo Info { get; }
            public int CommKey { get; }
            public bool Linked { get; }
            public bool CanLink => !Linked;
            public string Model { get; }
            public string Identity { get; }
        }
    }
}
