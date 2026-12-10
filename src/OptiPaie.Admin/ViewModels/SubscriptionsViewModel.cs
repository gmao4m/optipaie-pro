using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Admin.Api;
using OptiPaie.Admin.Common;
using OptiPaie.Admin.Mvvm;
using OptiPaie.Admin.Views;

namespace OptiPaie.Admin.ViewModels
{
    /// <summary>
    /// 1.61.0 — « Abonnements en ligne »: what is sold (1 500 DA per online user per year), what is used, what it costs.
    /// Sell / renew = a key the customer types in « Utilisateurs » (months ADDED to a running end date; nobody joins again).
    /// Add places = applied on the server at once, same end date. Suspend = only the online layer stops: the customer's
    /// program and its licence are never touched (its signed licence never contains the « online » option).
    /// </summary>
    public sealed class SubscriptionsViewModel : SectionViewModel
    {
        private readonly List<OnlineSubscriptionRow> _all = new List<OnlineSubscriptionRow>();
        private OnlineSubscriptionRow _selected;
        private string _search = string.Empty, _notice = string.Empty, _cost = string.Empty, _key = string.Empty, _keyFor = string.Empty;
        private string _sellQuery = string.Empty;
        private License _sellLicense;
        private bool _selling;
        private int _renewSeats = 1, _renewMonths = 12, _newSeats = 2, _sellSeats = 1, _sellMonths = 12;
        private string _pendingFocus;

        public SubscriptionsViewModel()
        {
            RefreshCommand = new RelayCommand(() => _ = ReloadAsync());
            NewCommand = new RelayCommand(() => { Selling = !Selling; });
            FindLicenseCommand = new RelayCommand(() => _ = FindLicensesAsync());
            SellCommand = new RelayCommand(() => _ = SellAsync(), () => _sellLicense != null);
            RenewCommand = new RelayCommand(() => _ = RenewAsync(), () => _selected != null);
            AddSeatsCommand = new RelayCommand(() => _ = AddSeatsAsync(), () => _selected != null && _selected.IsRunning);
            SuspendCommand = new RelayCommand(() => _ = SuspendAsync(), () => _selected != null);
            OpenLicenseCommand = new RelayCommand(OpenLicense, () => _selected != null);
            CopyKeyCommand = new RelayCommand(() => { try { Clipboard.SetText(_key); KeyCopied = "Copié ✓"; } catch (Exception ex) { Dialogs.Error("Copie impossible : " + ex.Message); } }, () => HasKey);
            FocusCommand = new RelayCommand(p => Focus((p as OnlineSubscriptionRow)?.LicenseKey));
        }

        public ObservableCollection<OnlineSubscriptionRow> Items { get; } = new ObservableCollection<OnlineSubscriptionRow>();
        public ObservableCollection<OnlineAlert> Alerts { get; } = new ObservableCollection<OnlineAlert>();
        public ObservableCollection<OnlineMemberRow> Members { get; } = new ObservableCollection<OnlineMemberRow>();
        public ObservableCollection<OnlineHistoryRow> History { get; } = new ObservableCollection<OnlineHistoryRow>();
        public ObservableCollection<License> SellResults { get; } = new ObservableCollection<License>();

        public string Search { get => _search; set { if (Set(ref _search, value)) Filter(); } }
        public string Notice { get => _notice; private set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
        public bool HasNotice => !string.IsNullOrEmpty(_notice);
        public bool HasAlerts => Alerts.Count > 0;
        public string CostLine { get => _cost; private set => Set(ref _cost, value); }
        public string Summary => _all.Count + " client(s) · " + _all.Count(r => r.IsRunning) + " en cours · "
                                 + _all.Where(r => r.IsRunning).Sum(r => r.Seats ?? 0) + " place(s) vendue(s) · " + _all.Sum(r => r.Members) + " utilisée(s)";

        public OnlineSubscriptionRow Selected
        {
            get => _selected;
            set
            {
                if (!Set(ref _selected, value)) return;
                Raise(nameof(HasSelection)); Raise(nameof(SuspendLabel)); Raise(nameof(SelectedTitle));
                Key = string.Empty;
                if (value != null)
                {
                    Selling = false;
                    RenewSeats = Math.Max(1, value.Seats ?? 1);
                    RenewMonths = 12;
                    NewSeats = (value.Seats ?? 0) + 1;
                    _ = LoadDetailAsync(value);
                }
                else { Members.Clear(); History.Clear(); }
                CommandManager.InvalidateRequerySuggested();
            }
        }
        public bool HasSelection => _selected != null;
        public string SelectedTitle => _selected == null ? string.Empty : _selected.Customer + " — " + _selected.LicenseKey;
        public string SuspendLabel => _selected != null && _selected.IsSuspended ? "Reprendre" : "Suspendre (non-paiement)";

        public int RenewSeats { get => _renewSeats; set => Set(ref _renewSeats, value); }
        public int RenewMonths { get => _renewMonths; set => Set(ref _renewMonths, value); }
        public int NewSeats { get => _newSeats; set => Set(ref _newSeats, value); }

        public bool Selling { get => _selling; set { if (Set(ref _selling, value) && value) { Selected = null; Key = string.Empty; } } }
        public string SellQuery { get => _sellQuery; set => Set(ref _sellQuery, value); }
        public License SellLicense { get => _sellLicense; set { if (Set(ref _sellLicense, value)) CommandManager.InvalidateRequerySuggested(); } }
        public int SellSeats { get => _sellSeats; set => Set(ref _sellSeats, value); }
        public int SellMonths { get => _sellMonths; set => Set(ref _sellMonths, value); }

        public string Key { get => _key; private set { if (Set(ref _key, value)) { Raise(nameof(HasKey)); KeyCopied = string.Empty; CommandManager.InvalidateRequerySuggested(); } } }
        public bool HasKey => !string.IsNullOrEmpty(_key);
        public string KeyFor { get => _keyFor; private set => Set(ref _keyFor, value); }
        private string _keyCopied = string.Empty;
        public string KeyCopied { get => _keyCopied; private set => Set(ref _keyCopied, value); }

        public ICommand RefreshCommand { get; }
        public ICommand NewCommand { get; }
        public ICommand FindLicenseCommand { get; }
        public ICommand SellCommand { get; }
        public ICommand RenewCommand { get; }
        public ICommand AddSeatsCommand { get; }
        public ICommand SuspendCommand { get; }
        public ICommand OpenLicenseCommand { get; }
        public ICommand CopyKeyCommand { get; }
        public ICommand FocusCommand { get; }

        public override void Load() { _ = ReloadAsync(); }

        /// <summary>Opens one customer's line (from a warning here or on the dashboard).</summary>
        public void Focus(string licenseKey)
        {
            if (string.IsNullOrEmpty(licenseKey)) return;
            OnlineSubscriptionRow row = _all.FirstOrDefault(r => r.LicenseKey == licenseKey);
            if (row == null) { _pendingFocus = licenseKey; return; }
            if (!string.IsNullOrEmpty(_search) && !Items.Contains(row)) Search = string.Empty;
            Selected = row;
        }

        private async Task ReloadAsync()
        {
            Busy = true;
            Notice = string.Empty;
            string keep = _pendingFocus ?? _selected?.LicenseKey;
            _pendingFocus = null;
            try
            {
                OnlineSubscriptionRow[] rows = await App.Api.RpcAsync<OnlineSubscriptionRow[]>("admin_online_subscriptions", new { }) ?? new OnlineSubscriptionRow[0];
                _all.Clear();
                _all.AddRange(rows);
                Alerts.Clear();
                foreach (OnlineAlert a in OnlineText.Alerts(rows)) Alerts.Add(a);
                Raise(nameof(HasAlerts)); Raise(nameof(Summary));
                Filter();
                if (rows.Length == 0) Notice = "Aucun abonnement en ligne vendu pour l'instant. « Nouvel abonnement » crée la première clé.";
                OnlineUsageRow[] u = null;
                try { u = await App.Api.RpcAsync<OnlineUsageRow[]>("admin_online_usage", new { }); } catch (Exception) { }
                CostLine = OnlineText.CostLine(u?.FirstOrDefault(), rows);
                if (keep != null) { _selected = null; Focus(keep); }
            }
            catch (Exception ex)
            {
                string m = ex.Message ?? string.Empty;
                Notice = m.Contains("not_allowed")
                    ? "Ce compte n'est pas autorisé (table admin_users)."
                    : m.IndexOf("admin_online_subscriptions", StringComparison.OrdinalIgnoreCase) >= 0 || m.Contains("404")
                        ? "La partie serveur n'est pas installée (backend/supabase/migrations/0015_online_subscriptions.sql)."
                        : "Lecture impossible pour l'instant : " + m;
            }
            finally { Busy = false; }
        }

        private void Filter()
        {
            string q = (_search ?? string.Empty).Trim();
            Items.Clear();
            foreach (OnlineSubscriptionRow r in _all.Where(r => q.Length == 0
                         || (r.CompanyName ?? string.Empty).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                         || (r.LicenseKey ?? string.Empty).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0
                         || (r.Email ?? string.Empty).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))
                Items.Add(r);
        }

        private async Task LoadDetailAsync(OnlineSubscriptionRow row)
        {
            Members.Clear(); History.Clear();
            try
            {
                OnlineMemberRow[] m = await App.Api.RpcAsync<OnlineMemberRow[]>("admin_online_members", new { p_license_key = row.LicenseKey }) ?? new OnlineMemberRow[0];
                if (_selected != row) return;
                foreach (OnlineMemberRow x in m) Members.Add(x);
                OnlineHistoryRow[] h = await App.Api.SelectAsync<OnlineHistoryRow>("audit_log",
                    "select=action,admin_email,created_at,details&license_id=eq." + row.LicenseId
                    + "&action=in.(%22module_key.generate%22,%22module.activate%22,%22online.seats%22,%22online.suspend%22,%22online.resume%22)"
                    + "&order=created_at.desc&limit=100") ?? new OnlineHistoryRow[0];
                if (_selected != row) return;
                foreach (OnlineHistoryRow x in h.Where(x => x.IsOnline)) History.Add(x);
            }
            catch (Exception ex) { Notice = "Détail illisible : " + ex.Message; }
        }

        private async Task FindLicensesAsync()
        {
            SellResults.Clear();
            SellLicense = null;
            string q = (_sellQuery ?? string.Empty).Trim();
            if (q.Length < 2) { Dialogs.Error("Tapez au moins 2 lettres du nom du client ou de la clé de licence."); return; }
            try
            {
                string p = "*" + Uri.EscapeDataString(q) + "*";
                License[] found = await App.Api.SelectAsync<License>("licenses",
                    "select=*&or=(license_key.ilike." + p + ",company_name.ilike." + p + ",email.ilike." + p + ")&order=company_name&limit=30") ?? new License[0];
                foreach (License l in found) SellResults.Add(l);
                if (found.Length == 1) SellLicense = found[0];
                if (found.Length == 0) Dialogs.Info("Aucune licence ne correspond à « " + q + " ».");
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        private static string Name(License l) => string.IsNullOrWhiteSpace(l.CompanyName) ? l.LicenseKey : l.CompanyName + " (" + l.LicenseKey + ")";
        private static string Name(OnlineSubscriptionRow r) => r.Customer + " (" + r.LicenseKey + ")";

        private async Task<string> MakeKeyAsync(string licenseKey, int seats, int months)
        {
            if (seats < 1 || seats > 1000 || months < 1 || months > 60) { Dialogs.Error("Utilisateurs : de 1 à 1000. Mois : de 1 à 60."); return null; }
            KeyRow[] rows = await App.Api.RpcAsync<KeyRow[]>("generate_online_key", new { p_license_key = licenseKey, p_seats = seats, p_months = months });
            string k = rows != null && rows.Length > 0 ? rows[0].key_code : null;
            if (string.IsNullOrEmpty(k)) Dialogs.Error("Aucune clé reçue.");
            return k;
        }

        /// <summary>NEW: licence + users + months → a key, copied in one click.</summary>
        private async Task SellAsync()
        {
            License l = _sellLicense;
            if (l == null) return;
            if (!Dialogs.Confirm("Créer une clé d'abonnement en ligne pour « " + Name(l) + " » :\n" + _sellSeats + " utilisateur(s) en ligne pendant " + _sellMonths + " mois"
                                 + " (" + (_sellSeats * OnlineText.PricePerSeatYear * _sellMonths / 12) + " DA) ?\n\nLe client tape la clé dans « Utilisateurs ». Son programme hors ligne n'est pas concerné.")) return;
            try
            {
                string k = await MakeKeyAsync(l.LicenseKey, _sellSeats, _sellMonths);
                if (k == null) return;
                await ReloadAsync();
                Selling = true;
                Key = k;
                KeyFor = "Clé pour " + Name(l) + " : " + _sellSeats + " utilisateur(s), " + _sellMonths + " mois";
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        /// <summary>RENEW: a key whose months are ADDED to the running end date; nothing to download, nobody joins again.</summary>
        private async Task RenewAsync()
        {
            OnlineSubscriptionRow r = _selected;
            if (r == null) return;
            string from = r.IsRunning ? "ajoutés à la fin actuelle (" + r.ExpiryDisplay + ")" : "comptés à partir du jour où le client tape la clé";
            if (!Dialogs.Confirm("Renouveler l'abonnement en ligne de « " + Name(r) + " » :\n" + _renewSeats + " utilisateur(s), " + _renewMonths + " mois " + from
                                 + " (" + (_renewSeats * OnlineText.PricePerSeatYear * _renewMonths / 12) + " DA) ?\n\nIl tape la clé dans « Utilisateurs » ; ses utilisateurs ne refont rien.")) return;
            try
            {
                string k = await MakeKeyAsync(r.LicenseKey, _renewSeats, _renewMonths);
                if (k == null) return;
                await ReloadAsync();
                Key = k;
                KeyFor = "Clé de renouvellement pour " + Name(r) + " : " + _renewSeats + " utilisateur(s), +" + _renewMonths + " mois";
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        /// <summary>ADD SEATS mid-term: on the server at once, same end date; the users he has stay.</summary>
        private async Task AddSeatsAsync()
        {
            OnlineSubscriptionRow r = _selected;
            if (r == null) return;
            int now = r.Seats ?? 0;
            if (_newSeats <= now) { Dialogs.Error("Le nouveau nombre de places doit être plus grand que " + now + "."); return; }
            int extra = _newSeats - now;
            if (!Dialogs.Confirm("Passer « " + Name(r) + " » de " + now + " à " + _newSeats + " place(s) en ligne ?\nLa fin reste le " + r.ExpiryDisplay
                                 + ". Ses " + r.Members + " utilisateur(s) actuel(s) restent. (" + extra + " place(s) × " + r.DaysLeft + " jours ≈ "
                                 + (extra * OnlineText.PricePerSeatYear * r.DaysLeft / 365) + " DA au prorata)\n\nAppliqué tout de suite : le client n'a rien à taper.")) return;
            try
            {
                await App.Api.RpcAsync<object>("admin_online_set_seats", new { p_license_key = r.LicenseKey, p_seats = _newSeats });
                await ReloadAsync();
                Dialogs.Info("« " + r.Customer + " » a maintenant " + _newSeats + " place(s), jusqu'au " + r.ExpiryDisplay + ".\nSon programme le voit à sa prochaine vérification (quelques minutes).");
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        /// <summary>SUSPEND (non-payment) / RESUME: only the online layer; the customer's program keeps working offline.</summary>
        private async Task SuspendAsync()
        {
            OnlineSubscriptionRow r = _selected;
            if (r == null) return;
            bool suspend = !r.IsSuspended;
            string q = suspend
                ? "Suspendre l'abonnement en ligne de « " + Name(r) + " » ?\n\nSes " + r.Members + " utilisateur(s) en ligne s'arrêtent de synchroniser. Son programme, sa licence et toutes ses données continuent de fonctionner hors ligne, sans limite. Vous pourrez reprendre à tout moment."
                : "Reprendre l'abonnement en ligne de « " + Name(r) + " » (jusqu'au " + r.ExpiryDisplay + ") ?\n\nSes utilisateurs reprennent d'eux-mêmes, sans nouveau code.";
            if (!Dialogs.Confirm(q)) return;
            try
            {
                await App.Api.RpcAsync<object>("admin_online_suspend", new { p_license_key = r.LicenseKey, p_suspend = suspend });
                await ReloadAsync();
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        private async void OpenLicense()
        {
            OnlineSubscriptionRow r = _selected;
            if (r == null) return;
            try
            {
                License l = await App.Api.SelectSingleAsync<License>("licenses", "select=*&id=eq." + r.LicenseId);
                if (l == null) { Dialogs.Error("Licence introuvable."); return; }
                var vm = new LicenseEditViewModel(l);
                var window = new LicenseEditWindow { DataContext = vm, Owner = Application.Current.MainWindow };
                vm.RequestClose = () => window.Close();
                window.ShowDialog();
                await ReloadAsync();
            }
            catch (Exception ex) { Dialogs.Error(ex.Message); }
        }

        private sealed class KeyRow { public string key_code { get; set; } }
    }
}
