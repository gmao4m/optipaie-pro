using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using OptiPaie.Admin.Api;
using OptiPaie.Admin.Mvvm;

namespace OptiPaie.Admin.ViewModels
{
    /// <summary>
    /// 1.58.0 — « Rapports pointeuses »: every fingerprint-device attempt a customer chose to send, newest first.
    /// Failures are red; opening one shows the full technical detail (it never holds employee data).
    /// </summary>
    public sealed class DeviceReportsViewModel : SectionViewModel
    {
        private DeviceReportRow _selected;
        private string _summary = string.Empty;
        private string _notice = string.Empty;

        public DeviceReportsViewModel()
        {
            RefreshCommand = new RelayCommand(Reload);
            CopyCommand = new RelayCommand(() => { if (_selected != null) try { Clipboard.SetText(_selected.Detail); } catch (Exception) { } }, () => _selected != null);
        }

        public ObservableCollection<DeviceReportRow> Items { get; } = new ObservableCollection<DeviceReportRow>();
        public DeviceReportRow Selected { get => _selected; set { if (Set(ref _selected, value)) { Raise(nameof(HasSelection)); CommandManager.InvalidateRequerySuggested(); } } }
        public bool HasSelection => _selected != null;
        public string Summary { get => _summary; private set => Set(ref _summary, value); }
        public string Notice { get => _notice; private set { if (Set(ref _notice, value)) Raise(nameof(HasNotice)); } }
        public bool HasNotice => !string.IsNullOrEmpty(_notice);

        public ICommand RefreshCommand { get; }
        public ICommand CopyCommand { get; }

        public override void Load() { Reload(); }

        private async void Reload()
        {
            Busy = true;
            Notice = string.Empty;
            try
            {
                DeviceReportRow[] rows = await App.Api.RpcAsync<DeviceReportRow[]>("admin_device_reports", new { p_limit = 200 }) ?? new DeviceReportRow[0];
                Items.Clear();
                foreach (DeviceReportRow r in rows.OrderByDescending(r => r.ReceivedAt)) Items.Add(r);
                int failed = rows.Count(r => !r.Worked);
                Summary = rows.Length + " rapport(s) · " + failed + " échec(s) · " + (rows.Length - failed) + " réussi(s)";
                if (rows.Length == 0) Notice = "Aucun rapport reçu pour l'instant. Un rapport arrive ici quand un client appuie sur « Envoyer » après un essai de pointeuse.";
            }
            catch (Exception ex)
            {
                Items.Clear();
                Summary = string.Empty;
                string m = ex.Message ?? string.Empty;
                if (m.Contains("not_allowed"))
                    Notice = "Ce compte n'est pas encore autorisé à lire les rapports. Ajoutez votre compte dans la table admin_users (voir backend/scripts/deploy-device-reports.md).";
                else if (m.IndexOf("admin_device_reports", StringComparison.OrdinalIgnoreCase) >= 0 || m.Contains("404") || m.IndexOf("function", StringComparison.OrdinalIgnoreCase) >= 0)
                    Notice = "La partie serveur des rapports n'est pas encore installée. Suivez backend/scripts/deploy-device-reports.md, puis appuyez sur « Actualiser ».";
                else
                    Notice = "Lecture impossible pour l'instant : " + m;
            }
            finally { Busy = false; }
        }
    }
}
