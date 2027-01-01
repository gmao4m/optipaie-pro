using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using OptiPaie.Core.Search;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.Shell
{
    /// <summary>One group of results (« Employés », « Bulletins »…).</summary>
    public sealed class SearchGroupViewModel
    {
        public string Title { get; set; }
        public string IconKey { get; set; }
        public System.Windows.Media.Geometry Icon => System.Windows.Application.Current?.TryFindResource(IconKey) as System.Windows.Media.Geometry;
        public ObservableCollection<SearchHitViewModel> Items { get; } = new ObservableCollection<SearchHitViewModel>();
    }

    public sealed class SearchHitViewModel
    {
        public SearchHit Hit { get; set; }
        public string Title { get; set; }
        public string Detail { get; set; }
        public ICommand OpenCommand { get; set; }
    }

    /// <summary>
    /// 1.73.0 — the search box at the top of the window (Ctrl+K or Ctrl+F from anywhere). Waits 180 ms after the last key,
    /// searches off the screen thread, and a newer key cancels the older search. Results are grouped by kind;
    /// only kinds the user's role may open are shown.
    /// </summary>
    public sealed class GlobalSearchViewModel : ObservableObject
    {
        private readonly AppServices _services;
        private readonly Action<SearchHit> _open;
        private readonly Func<string, bool> _canShow;
        private readonly DispatcherTimer _debounce;
        private CancellationTokenSource _cts;
        private string _query = string.Empty;
        private bool _isOpen;
        private string _status;

        public GlobalSearchViewModel(AppServices services, Action<SearchHit> open, Func<string, bool> canShow)
        {
            _services = services; _open = open; _canShow = canShow;
            _debounce = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); _ = RunAsync(_query); };
            ClearCommand = new RelayCommand(() => { Query = string.Empty; IsOpen = false; });
            OpenFirstCommand = new RelayCommand(() => { var f = Groups.SelectMany(g => g.Items).FirstOrDefault(); f?.OpenCommand.Execute(null); });

            // read the company's people ahead, quietly, 3 seconds after the window opens and after each company change,
            // so the first search typed is as fast as the next ones
            var warm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
            warm.Tick += (s, e) => { warm.Stop(); WarmNow(); };
            warm.Start();
            if (services.CompanyContext is System.ComponentModel.INotifyPropertyChanged npc)
                npc.PropertyChanged += (s, e) => { if (e.PropertyName == "Active") { Groups.Clear(); IsOpen = false; warm.Stop(); warm.Start(); } };
        }

        private void WarmNow()
        {
            var c = _services.CompanyContext?.Active;
            if (c == null || _services.Search == null) return;
            long id = c.Id;
            Task.Run(() => _services.Search.Warm(id));
        }

        private static bool Rtl => TranslationSource.Instance.IsRightToLeft;
        private static string T(string fr, string ar) => Rtl ? ar : fr;

        public string Placeholder => T("Rechercher un employé, un bulletin, un contrat…  (Ctrl+K)", "ابحث عن موظف، كشف راتب، عقد…  (Ctrl+K)");
        public ObservableCollection<SearchGroupViewModel> Groups { get; } = new ObservableCollection<SearchGroupViewModel>();
        public ICommand ClearCommand { get; }
        public ICommand OpenFirstCommand { get; }

        public string Query
        {
            get => _query;
            set
            {
                if (!Set(ref _query, value ?? string.Empty)) return;
                _debounce.Stop();
                if (_query.Trim().Length == 0) { _cts?.Cancel(); Groups.Clear(); Status = null; IsOpen = false; return; }
                _debounce.Start();
            }
        }

        public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value); }
        public string Status { get => _status; private set => Set(ref _status, value); }
        public bool HasQuery => _query.Trim().Length > 0;

        /// <summary>The last search time, for the measurement.</summary>
        public long LastMilliseconds { get; private set; }

        /// <summary>The words the results on show were found for.</summary>
        public string ShownQuery { get; private set; }

        public async Task RunAsync(string q)
        {
            var company = _services.CompanyContext?.Active;
            if (company == null || _services.Search == null) return;
            _cts?.Cancel();
            var cts = _cts = new CancellationTokenSource();
            SearchResult r;
            try
            {
                long id = company.Id;
                r = await Task.Run(() => _services.Search.Search(id, q, cts.Token), cts.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) { return; }
            if (cts.IsCancellationRequested) return;
            LastMilliseconds = r.Milliseconds;
            Fill(r);
            ShownQuery = q;
        }

        private void Fill(SearchResult r)
        {
            Groups.Clear();
            foreach (var g in r.Hits.Where(h => _canShow(h.Section)).GroupBy(h => h.Kind))
            {
                var group = new SearchGroupViewModel { Title = GroupTitle(g.Key), IconKey = Icon(g.Key) };
                foreach (SearchHit h in g)
                {
                    SearchHit hit = h;
                    group.Items.Add(new SearchHitViewModel
                    {
                        Hit = h, Title = Rtl ? h.TitleAr : h.TitleFr, Detail = Rtl ? h.DetailAr : h.DetailFr,
                        OpenCommand = new RelayCommand(() => { IsOpen = false; _open(hit); })
                    });
                }
                Groups.Add(group);
            }
            int n = Groups.Sum(x => x.Items.Count);
            Status = n == 0
                ? T("Rien trouvé pour « " + r.Query.Trim() + " ». Essayez une partie du nom, le numéro de sécurité sociale ou un mois (novembre 2026).",
                    "لا نتيجة لـ « " + r.Query.Trim() + " ». جرّب جزءا من الاسم، رقم الضمان الاجتماعي أو شهرا (نوفمبر 2026).")
                : null;
            IsOpen = true;
        }

        private static string GroupTitle(SearchKind k)
        {
            switch (k)
            {
                case SearchKind.Employee: return T("Employés", "الموظفون");
                case SearchKind.Payslip: return T("Bulletins de paie", "كشوف الرواتب");
                case SearchKind.Contract: return T("Contrats", "العقود");
                case SearchKind.Leave: return T("Congés", "العطل");
                case SearchKind.Loan: return T("Prêts et avances", "القروض والتسبيقات");
                case SearchKind.Document: return T("Attestations", "الشهادات");
                default: return T("Mois de paie", "أشهر الأجور");
            }
        }

        private static string Icon(SearchKind k)
        {
            switch (k)
            {
                case SearchKind.Employee: return "IconUsers";
                case SearchKind.Payslip: return "IconCash";
                case SearchKind.Contract: return "IconContract";
                case SearchKind.Leave: return "IconPlane";
                case SearchKind.Loan: return "IconCoins";
                case SearchKind.Document: return "IconCertificate";
                default: return "IconCalendar";
            }
        }
    }
}
