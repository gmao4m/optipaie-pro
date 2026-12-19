using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using Newtonsoft.Json;
using OptiPaie.Admin.Api;
using OptiPaie.Admin.Common;
using OptiPaie.Admin.Mvvm;

namespace OptiPaie.Admin.ViewModels
{
    /// <summary>One length on offer.</summary>
    public sealed class MonthsOption
    {
        public MonthsOption(int months) { Months = months; }
        public int Months { get; }
        public string Label => Months + " mois";
        public override string ToString() => Label;
    }

    /// <summary>
    /// 1.66.0 — « Nouvelle clé en ligne »: places + length → one key, for nobody in particular; under it, the record of every
    /// online key made. The key belongs to the first customer who types it (server: migration 0017).
    /// </summary>
    public sealed class OnlineKeysViewModel : ObservableObject
    {
        private readonly List<OnlineKeyRow> _all = new List<OnlineKeyRow>();
        private string _seats = "2", _key = string.Empty, _keyInfo = string.Empty, _copied = string.Empty, _notice = string.Empty;
        private MonthsOption _months;
        private bool _unusedOnly, _busy;

        public OnlineKeysViewModel()
        {
            _months = MonthsOptions.First(m => m.Months == 12);
            LoadLast();
            GenerateCommand = new RelayCommand(() => _ = GenerateAsync(), () => !_busy);
            CopyCommand = new RelayCommand(() => Copy(_key), () => HasKey);
            CopyRowCommand = new RelayCommand(p => Copy((p as OnlineKeyRow)?.KeyCode));
            CancelCommand = new RelayCommand(p => _ = CancelAsync(p as OnlineKeyRow));
        }

        public List<MonthsOption> MonthsOptions { get; } = new[] { 1, 3, 6, 12, 24, 36 }.Select(m => new MonthsOption(m)).ToList();
        public ObservableCollection<OnlineKeyRow> Items { get; } = new ObservableCollection<OnlineKeyRow>();

        public string Seats { get => _seats; set => Set(ref _seats, value); }
        public MonthsOption Months { get => _months; set => Set(ref _months, value); }
        public bool UnusedOnly { get => _unusedOnly; set { if (Set(ref _unusedOnly, value)) Filter(); } }

        public string Key { get => _key; private set { if (Set(ref _key, value)) { Raise(nameof(HasKey)); CommandManager.InvalidateRequerySuggested(); } } }
        public bool HasKey => !string.IsNullOrEmpty(_key);
        public string KeyInfo { get => _keyInfo; private set => Set(ref _keyInfo, value); }
        public string Copied { get => _copied; private set => Set(ref _copied, value); }
        public string Notice { get => _notice; private set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
        public bool HasNotice => !string.IsNullOrEmpty(_notice);

        public ICommand GenerateCommand { get; }
        public ICommand CopyCommand { get; }
        public ICommand CopyRowCommand { get; }
        public ICommand CancelCommand { get; }

        public async Task GenerateAsync()
        {
            if (_busy) return; // set before the first await: a double click makes one key, not two
            if (!int.TryParse((_seats ?? string.Empty).Trim(), out int seats) || seats < 1 || seats > 1000) { Dialogs.Error("Sièges : un nombre de 1 à 1000."); return; }
            if (_months == null) return;
            _busy = true;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                NewKey[] made = await App.Api.RpcAsync<NewKey[]>("admin_new_online_key", new { p_seats = seats, p_months = _months.Months });
                string code = made?.FirstOrDefault()?.key_code;
                if (string.IsNullOrEmpty(code)) { Dialogs.Error("Aucune clé reçue."); return; }
                Copied = string.Empty;
                KeyInfo = seats + (seats == 1 ? " siège" : " sièges") + " · " + _months.Label;
                Key = code;
                SaveLast(seats, _months.Months);
                await ReloadAsync();
            }
            catch (Exception ex) { Dialogs.Error(Plain(ex)); }
            finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
        }

        public async Task ReloadAsync()
        {
            try
            {
                OnlineKeyRow[] rows = await App.Api.RpcAsync<OnlineKeyRow[]>("admin_online_keys", new { }) ?? new OnlineKeyRow[0];
                _all.Clear();
                _all.AddRange(rows);
                Filter();
                Notice = rows.Length == 0 ? "Aucune clé pour l'instant." : string.Empty;
            }
            catch (Exception ex) { Notice = Plain(ex); }
        }

        private void Filter()
        {
            Items.Clear();
            foreach (OnlineKeyRow r in _all.Where(r => !_unusedOnly || r.IsUnused)) Items.Add(r);
        }

        private async Task CancelAsync(OnlineKeyRow row)
        {
            if (row == null || !row.IsUnused) return;
            if (!Dialogs.Confirm("Annuler la clé " + row.KeyCode + " (" + row.Seats + " siège(s), " + row.Months + " mois) ?\n\nPersonne ne l'a utilisée. Elle ne marchera plus.")) return;
            try
            {
                await App.Api.RpcAsync<object>("admin_cancel_online_key", new { p_id = row.Id });
                if (_key == row.KeyCode) Key = string.Empty;
            }
            catch (Exception ex) { Dialogs.Error(Plain(ex)); }
            await ReloadAsync();
        }

        private void Copy(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            try { Clipboard.SetText(key); Copied = "Copié ✓ " + (key == _key ? string.Empty : key); }
            catch (Exception ex) { Dialogs.Error("Copie impossible : " + ex.Message); }
        }

        private static string Plain(Exception ex)
        {
            string m = ex.Message ?? string.Empty;
            if (m.Contains("not_allowed")) return "Ce compte n'est pas autorisé.";
            return m.IndexOf("admin_new_online_key", StringComparison.OrdinalIgnoreCase) >= 0 || m.IndexOf("admin_online_keys", StringComparison.OrdinalIgnoreCase) >= 0
                ? "La partie serveur des clés en ligne n'est pas encore installée." : m;
        }

        // ---- the last values stay, also after closing the console
        private static string LastFile => Path.Combine(AdminPaths.Local, "online-key.json");

        private void LoadLast()
        {
            try
            {
                if (!File.Exists(LastFile)) return;
                Last l = JsonConvert.DeserializeObject<Last>(File.ReadAllText(LastFile));
                if (l == null) return;
                if (l.Seats >= 1 && l.Seats <= 1000) _seats = l.Seats.ToString();
                _months = MonthsOptions.FirstOrDefault(m => m.Months == l.Months) ?? _months;
            }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("online-key.json: " + ex.Message); }
        }

        private static void SaveLast(int seats, int months)
        {
            try { File.WriteAllText(LastFile, JsonConvert.SerializeObject(new Last { Seats = seats, Months = months })); }
            catch (Exception ex) { System.Diagnostics.Trace.WriteLine("online-key.json: " + ex.Message); }
        }

        private sealed class Last { public int Seats { get; set; } public int Months { get; set; } }
        private sealed class NewKey { public string id { get; set; } public string key_code { get; set; } }
    }
}
