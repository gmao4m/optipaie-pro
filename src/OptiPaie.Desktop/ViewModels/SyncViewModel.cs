using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.Online;
using OptiPaie.Services.Online.Sync;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>One line of a list: a title, a line under it, and an optional action.</summary>
    public sealed class SyncRow
    {
        public string Title { get; set; }
        public string Detail { get; set; }
        public string More { get; set; }
        public bool Warn { get; set; }
        public object Item { get; set; }
        public string ActionText { get; set; }
        public string SecondText { get; set; }
        public bool HasAction => !string.IsNullOrEmpty(ActionText);
        public bool HasSecond => !string.IsNullOrEmpty(SecondText);
    }

    /// <summary>
    /// 1.68.0 « Synchronisation ». On the administrator's PC: who is connected, what waits for each online user, why something
    /// failed, the decisions only he can take, the 30-day bin, the month handed over, « Réparer », and the USB route. On an
    /// online user's PC: his strip in full — « Renvoyer », what has not reached the office yet, refusals, the USB route.
    /// Nothing is removed anywhere: this is one more window.
    /// </summary>
    public sealed class SyncViewModel : ObservableObject
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private readonly AppServices _s;
        private string _state, _message;

        public SyncViewModel(AppServices services)
        {
            _s = services;
            ResendCommand = new RelayCommand(Resend);
            RepairCommand = new RelayCommand(Repair);
            ExportCommand = new RelayCommand(Export);
            ImportCommand = new RelayCommand(Import);
            ReceiptCommand = new RelayCommand(p => Receipt(p as SyncRow));
            FirstCommand = new RelayCommand(p => First(p as SyncRow));
            SecondCommand = new RelayCommand(p => Second(p as SyncRow));
            GiveCommand = new RelayCommand(Give);
            TakeBackCommand = new RelayCommand(TakeBack);
            RefreshCommand = new RelayCommand(Load);
            CloseCommand = new RelayCommand(() => RequestClose?.Invoke());
            LeaseMonth = DateTime.Today.Month;
            LeaseYear = DateTime.Today.Year;
            Load();
        }

        public bool IsOffice => _s.OnlineMember == null;
        public bool IsMember => _s.OnlineMember != null;
        public string ImportText => L(IsMember ? "Sync_ImportReceipt" : "Sync_ImportFile");

        public string State { get => _state; private set => Set(ref _state, value); }
        public string Message { get => _message; private set { if (Set(ref _message, value)) Raise(nameof(HasMessage)); } }
        public bool HasMessage => !string.IsNullOrEmpty(_message);

        /// <summary>Office: one line per online user. Member: what has not reached the office yet.</summary>
        public ObservableCollection<SyncRow> People { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Waiting { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Refused { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Decisions { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Bin { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Months { get; } = new ObservableCollection<SyncRow>();
        public ObservableCollection<SyncRow> Holders { get; } = new ObservableCollection<SyncRow>();

        public bool NoDecisions => Decisions.Count == 0;
        public bool NoBin => Bin.Count == 0;
        public bool NoWaiting => Waiting.Count == 0;
        public bool NoRefused => Refused.Count == 0;

        public int LeaseMonth { get; set; }
        public int LeaseYear { get; set; }
        public int LeaseDays { get; set; } = 7;
        public SyncRow LeaseHolder { get; set; }

        public Action RequestClose { get; set; }
        public ICommand ResendCommand { get; }
        public ICommand RepairCommand { get; }
        public ICommand ExportCommand { get; }
        public ICommand ImportCommand { get; }
        public ICommand ReceiptCommand { get; }
        public ICommand FirstCommand { get; }
        public ICommand SecondCommand { get; }
        public ICommand GiveCommand { get; }
        public ICommand TakeBackCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand CloseCommand { get; }

        private static string L(string key) => TranslationSource.Instance[key];
        private static string Time(DateTime? utc) => utc == null ? L("Sync_Never") : utc.Value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", Fr);

        private void Load()
        {
            People.Clear(); Waiting.Clear(); Refused.Clear(); Decisions.Clear(); Bin.Clear(); Months.Clear(); Holders.Clear();
            try
            {
                if (IsMember) LoadMember(); else LoadOffice();
            }
            catch (Exception ex) { Message = L("Common_ActionFailed"); try { Dialogs.Logger?.Error("Sync screen load", ex); } catch { } }
            Raise(nameof(NoDecisions)); Raise(nameof(NoBin)); Raise(nameof(NoWaiting)); Raise(nameof(NoRefused));
        }

        private void LoadMember()
        {
            OnlineMember m = _s.OnlineMember;
            SyncStatus st = m.Sync.Status();
            State = OnlineUi.SyncLine(m, st);
            foreach (string w in st.NotArrived) Waiting.Add(new SyncRow { Title = w });
            if (st.Waiting > st.NotArrived.Count) Waiting.Add(new SyncRow { Title = string.Format(L("Sync_AndMore"), st.Waiting - st.NotArrived.Count) });
            foreach (string r in st.RefusedReasons) Refused.Add(new SyncRow { Title = r, Warn = true });
            if (st.Decisions > 0) Refused.Add(new SyncRow { Title = string.Format(L("Sync_DecisionsWaiting"), st.Decisions) });
            if (st.ClockFar) Refused.Add(new SyncRow { Title = L("Sync_ClockFarLong"), Warn = true });
            if (st.VersionProblem != null) Refused.Add(new SyncRow { Title = st.VersionNeeded != null ? string.Format(L("Sync_VersionUpdateLong"), st.VersionNeeded) : L("Sync_VersionLong"), Warn = true });
            if (m.Ended != null && st.Waiting > 0) Refused.Add(new SyncRow { Title = string.Format(L("Sync_EndedWaiting"), st.Waiting) });
            LeaseLine l = m.Leases.Local(_s.CompanyContext.ActiveId, DateTime.Today.Year, DateTime.Today.Month);
            Months.Add(new SyncRow { Title = MonthName(DateTime.Today.Year, DateTime.Today.Month), Detail = Holder(l) });
        }

        private void LoadOffice()
        {
            OnlineHost h = _s.OnlineHost;
            if (h?.Sync == null) { State = L("Sync_OptionOff"); return; }
            State = h.SyncProblem == null ? string.Format(L("Sync_OfficeState"), Time(h.LastSyncUtc)) : L("Sync_OfficeNoLine");
            Dictionary<string, SyncMemberLine> per = h.Sync.PerMember();
            foreach (OnlineUser u in h.Users)
            {
                string name = Name(u.UserId);
                per.TryGetValue(u.MemberId ?? string.Empty, out SyncMemberLine line);
                string here = h.IsHere(u) ? L("Sync_Connected") : string.Format(L("Sync_LastSeen"), Time(u.LastSeenUtc));
                string detail = here + " · " + (line == null || line.Waiting == 0 ? L("Sync_NothingWaits") : string.Format(L("Sync_WaitingHere"), line.Waiting))
                    + (line?.LastUtc != null ? " · " + string.Format(L("Sync_LastApplied"), Time(line.LastUtc)) : string.Empty);
                People.Add(new SyncRow
                {
                    Title = name, Detail = detail, Item = u, Warn = line != null && line.Failures.Count > 0,
                    More = line == null ? null : string.Join(Environment.NewLine, line.Failures.Select(SyncWords.Reason)),
                    ActionText = L("Sync_ExportReceipt")
                });
                if (u.MemberId != null) Holders.Add(new SyncRow { Title = name, Item = u });
            }
            foreach (SyncDecisionRow d in h.Sync.Decisions())
                Decisions.Add(new SyncRow
                {
                    Title = SyncWords.Kind(d.Kind) + " — " + d.What + (string.IsNullOrEmpty(d.Field) || d.Field == "*" ? string.Empty : " · " + d.Field),
                    Detail = string.Format(L("Sync_Theirs"), d.TheirValue ?? "—", d.TheirAuthor, Stamp(d.TheirUtc)),
                    More = string.Format(L("Sync_Ours"), d.OurValue ?? "—", d.OurAuthor, Stamp(d.OurUtc)),
                    Item = d, Warn = true, ActionText = L("Sync_TakeTheirs"), SecondText = L("Sync_KeepOurs")
                });
            foreach (SyncBinRow b in h.Sync.Bin())
                Bin.Add(new SyncRow
                {
                    Title = b.What + " — " + b.Summary,
                    Detail = string.Format(L("Sync_DeletedBy"), b.DeletedBy, Stamp(b.DeletedUtc)),
                    Item = b, ActionText = L("Bin_Restore")
                });
            long company = _s.CompanyContext.ActiveId;
            foreach (DateTime month in new[] { DateTime.Today.AddMonths(-1), DateTime.Today, DateTime.Today.AddMonths(1) })
            {
                LeaseLine l = h.Leases.Local(company, month.Year, month.Month);
                Months.Add(new SyncRow { Title = MonthName(month.Year, month.Month), Detail = Holder(l) });
            }
        }

        private string Holder(LeaseLine l) =>
            l.Office ? L("Sync_LeaseOffice") : string.Format(L("Sync_LeaseHeld"), l.HolderName ?? l.Holder, Time(l.UntilUtc));

        private static string MonthName(int y, int m) => Fr.TextInfo.ToTitleCase(new DateTime(y, m, 1).ToString("MMMM yyyy", Fr));

        private static string Stamp(string utc) =>
            DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTime t) ? Time(t.ToUniversalTime()) : utc;

        private string Name(long userId)
        {
            User u = _s.Users.Get(userId);
            return u == null ? "?" : string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName;
        }

        // ------------------------------------------------------------------ actions

        private void Resend()
        {
            _s.OnlineMember?.KickSync();
            _s.OnlineHost?.SyncNow();
            Message = L("Sync_ResendAsked");
            Delay(Load);
        }

        private void Repair()
        {
            if (IsMember) { _s.OnlineMember.RequestRepair(); Message = L("Sync_RepairAsked"); }
            else { int n = _s.OnlineHost?.Repair() ?? 0; Message = string.Format(L("Sync_RepairOffice"), n); }
            Delay(Load);
        }

        private void Export()
        {
            if (!IsMember) return;
            var d = new Microsoft.Win32.SaveFileDialog { Filter = L("Sync_FileFilter"), FileName = "saisies-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".optirasync", InitialDirectory = SaveFolder.Default };
            if (d.ShowDialog() != true) return;
            int n = _s.OnlineMember.Sync.Export(d.FileName, _s.OnlineMember.UserId);
            Message = string.Format(L("Sync_Exported"), n);
        }

        private void Import()
        {
            var d = new Microsoft.Win32.OpenFileDialog { Filter = L("Sync_FileFilter") };
            if (d.ShowDialog() != true) return;
            try
            {
                if (IsMember)
                {
                    int n = _s.OnlineMember.Sync.ImportReceipt(d.FileName);
                    Message = string.Format(L("Sync_ReceiptImported"), n);
                }
                else
                {
                    OnlineHost h = _s.OnlineHost;
                    int n = h.Sync.ImportFile(d.FileName, userId => h.Users.FirstOrDefault(u => u.UserId == userId)?.MemberId);
                    h.RingSync();
                    Message = string.Format(L("Sync_Imported"), n);
                }
            }
            catch (Exception ex) { Message = L("Sync_FileRefused") + " " + ex.Message; }
            Delay(Load);
        }

        private void Receipt(SyncRow row)
        {
            if (!(row?.Item is OnlineUser u) || u.MemberId == null) return;
            var d = new Microsoft.Win32.SaveFileDialog { Filter = L("Sync_FileFilter"), FileName = "accuse-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".optirasync", InitialDirectory = SaveFolder.Default };
            if (d.ShowDialog() != true) return;
            int n = _s.OnlineHost.Sync.ExportReceipt(d.FileName, u.MemberId, u.UserId);
            Message = string.Format(L("Sync_ReceiptExported"), n);
        }

        /// <summary>The first button of a line: « Prendre la sienne » (decision), « Restaurer » (bin), « Exporter l'accusé » (user).</summary>
        private void First(SyncRow row)
        {
            if (row?.Item is SyncDecisionRow d) Choose(d, true);
            else if (row?.Item is SyncBinRow b) { Message = _s.OnlineHost.Sync.Restore(b.Id) ? L("Sync_Restored") : L("Sync_CannotRestore"); _s.OnlineHost.RingSync(); Load(); }
            else Receipt(row);
        }

        private void Second(SyncRow row)
        {
            if (row?.Item is SyncDecisionRow d) Choose(d, false);
        }

        private void Choose(SyncDecisionRow d, bool theirs)
        {
            _s.OnlineHost.Sync.Choose(d.Id, theirs, OnlineUi.OwnerName(_s));
            _s.OnlineHost.RingSync();
            Message = L(theirs ? "Sync_TookTheirs" : "Sync_KeptOurs");
            Load();
        }

        private async void Give()
        {
            if (!(LeaseHolder?.Item is OnlineUser u)) { Message = L("Sync_PickUser"); return; }
            try
            {
                await _s.OnlineHost.Leases.Give(_s.CompanyContext.ActiveId, LeaseYear, LeaseMonth, u.MemberId, LeaseHolder.Title, Math.Max(1, LeaseDays) * 24);
                Message = string.Format(L("Sync_LeaseGiven"), MonthName(LeaseYear, LeaseMonth), LeaseHolder.Title);
            }
            catch (Exception) { Message = L("Sync_NeedsLine"); }
            Load();
        }

        private async void TakeBack()
        {
            try
            {
                await _s.OnlineHost.Leases.TakeBack(_s.CompanyContext.ActiveId, LeaseYear, LeaseMonth);
                Message = string.Format(L("Sync_LeaseBack"), MonthName(LeaseYear, LeaseMonth));
            }
            catch (Exception) { Message = string.Format(L("Sync_LeaseBack"), MonthName(LeaseYear, LeaseMonth)); } // taken back here at once; the server follows
            Load();
        }

        private static void Delay(Action a) => Task.Delay(2500).ContinueWith(_ => Application.Current?.Dispatcher.BeginInvoke(a));
    }
}
