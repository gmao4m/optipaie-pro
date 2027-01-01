using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using GuideBook;
using Microsoft.Win32;
using OptiPaie.Core.Search;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Guide;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels.Guide
{
    /// <summary>
    /// 1.73.0 — « Guide d'utilisation »: the printed guide, inside the program, in the program's language. A list of
    /// chapters and pages on one side, the page on the other; a search box with the same tolerant matching as the
    /// program's search; F1 opens the page of the screen the customer is on; the whole guide saves as one PDF.
    /// </summary>
    public sealed class GuideViewModel : ObservableObject, IActivable
    {
        /// <summary>Which guide page explains which screen (F1).</summary>
        public static readonly IReadOnlyDictionary<string, string> PageOfSection = new Dictionary<string, string>
        {
            { "dashboard", "dashboard" }, { "companies", "company-create" }, { "employees", "employee-new" },
            { "payroll", "payslip-one" }, { "cnas", "decl-cnas" }, { "attestations", "ats-drt" }, { "attendance", "record-mode" },
            { "leave", "leave" }, { "loans", "loan-new" }, { "loansreport", "loan-follow" }, { "contracts", "contracts" },
            { "work_certificate", "certificates" }, { "performance", "evaluation" }, { "training", "training" },
            { "assets", "assets" }, { "ats", "recruitment" }, { "archive", "archive" }, { "reports", "reports" },
            { "settings", "settings" }, { "guide", "guide-f1" },
        };

        private readonly AppServices _services;
        private readonly DispatcherTimer _debounce;
        private Book _book;
        private string _lang;
        private string _search = string.Empty;
        private GuideTocItem _selected;
        private GuidePage _page;
        private string _status;

        public GuideViewModel(AppServices services)
        {
            _services = services;
            _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            _debounce.Tick += (s, e) => { _debounce.Stop(); Filter(); };
            ExportPdfCommand = new RelayCommand(ExportPdf);
            ClearSearchCommand = new RelayCommand(() => Search = string.Empty);
            Load();
        }

        public ObservableCollection<GuideTocItem> Items { get; } = new ObservableCollection<GuideTocItem>();
        public ICommand ExportPdfCommand { get; }
        public ICommand ClearSearchCommand { get; }

        public string Title => L("Shell_Nav_Guide");
        public string Subtitle => L("Guide_F1");
        public string SearchHint => L("Guide_Search");
        public string SearchTip => L("Guide_SearchTip");
        public string ExportText => L("Guide_ExportPdf");
        public string ExportTip => L("Guide_ExportPdfTip");
        public string Status { get => _status; private set => Set(ref _status, value); }

        public string Search
        {
            get => _search;
            set { if (Set(ref _search, value ?? string.Empty)) { _debounce.Stop(); _debounce.Start(); } }
        }

        public GuideTocItem Selected
        {
            get => _selected;
            set
            {
                if (value != null && value.IsHeader) return;   // a chapter title is not a page
                if (Set(ref _selected, value) && value != null) Page = new GuidePage(value.Feature, _book, _lang);
            }
        }

        public GuidePage Page { get => _page; private set => Set(ref _page, value); }

        /// <summary>Opens the page that explains a screen (F1), or the first page.</summary>
        public void OpenFor(string sectionKey)
        {
            EnsureLanguage();
            if (!string.IsNullOrEmpty(_search)) { _search = string.Empty; Raise(nameof(Search)); Filter(); }
            string id = sectionKey != null && PageOfSection.TryGetValue(sectionKey, out string p) ? p : null;
            Selected = Items.FirstOrDefault(i => !i.IsHeader && (id == null || i.Feature.Id == id)) ?? Items.FirstOrDefault(i => !i.IsHeader);
        }

        /// <summary>The section's usual entry point (the menu): keeps the page the customer was reading.</summary>
        public void OnActivated()
        {
            EnsureLanguage();
            if (_selected == null) OpenFor(null);
        }

        private void EnsureLanguage()
        {
            string lang = _services.Localization.IsRightToLeft ? "ar" : "fr";
            if (lang == _lang) return;
            string keep = _selected?.Feature?.Id;
            Load();
            if (keep != null) Selected = Items.FirstOrDefault(i => !i.IsHeader && i.Feature.Id == keep);
            foreach (string n in new[] { nameof(Title), nameof(Subtitle), nameof(SearchHint), nameof(SearchTip), nameof(ExportText), nameof(ExportTip) }) Raise(n);
        }

        private void Load()
        {
            _lang = _services.Localization.IsRightToLeft ? "ar" : "fr";
            try { _book = GuideStore.Load(_lang); }
            catch (Exception ex) { _services.Logger.Error("Guide", ex); _book = new Book { Lang = _lang }; }
            _selected = null; Raise(nameof(Selected));
            Filter();
        }

        /// <summary>The search whose results are on show (tests wait for it).</summary>
        public string ShownSearch { get; private set; }

        private void Filter()
        {
            ShownSearch = _search;
            Items.Clear();
            string folded = SearchText.Fold(_search);
            string[] words = SearchText.Words(folded);
            if (words.Length == 0)
            {
                Status = null;
                foreach (Part part in _book.Parts)
                    foreach (Chapter ch in part.Chapters)
                    {
                        Items.Add(GuideTocItem.Header(ch.Title));
                        foreach (Feature f in ch.Features) Items.Add(GuideTocItem.Of(f));
                    }
                return;
            }
            // the same page exists in both languages under the same name: a French word typed in the Arabic guide
            // (or the reverse) still finds the page, shown in the program's language
            Dictionary<string, Feature> other = OtherBook().AllFeatures().GroupBy(f => f.Id).ToDictionary(g => g.Key, g => g.First());
            var hits = _book.AllFeatures()
                .Select(f => new { f, score = Score(words, f) + (other.TryGetValue(f.Id, out Feature o) ? Score(words, o) : 0) })
                .Where(x => x.score > 0).OrderByDescending(x => x.score).ToList();
            foreach (var h in hits) Items.Add(GuideTocItem.Of(h.f));
            Status = hits.Count == 0 ? string.Format(L("Guide_NoResult"), _search.Trim()) : string.Format(L("Guide_Results"), hits.Count);
            if (hits.Count > 0 && (_selected == null || !Items.Contains(_selected))) Selected = Items[0];
        }

        private static int Score(string[] words, Feature f) =>
            3 * SearchText.Score(words, SearchText.Fold(f.Title)) + 2 * SearchText.Score(words, SearchText.Fold(string.Join(" ", f.Terms)))
            + SearchText.Score(words, SearchText.Fold(Body(f)));

        private Book OtherBook()
        {
            try { return GuideStore.Load(_lang == "ar" ? "fr" : "ar"); }
            catch (Exception) { return new Book(); }
        }

        private static string Body(Feature f) =>
            string.Join(" ", new[] { f.What, f.Why }.Concat(f.Blocks.SelectMany(b => new[] { b.Text, b.Caption }.Concat(b.Rows.SelectMany(r => r)))).Where(t => !string.IsNullOrEmpty(t)));

        private bool _exporting;

        private async void ExportPdf()
        {
            if (_exporting) return;
            var dialog = new SaveFileDialog
            {
                Filter = "PDF (*.pdf)|*.pdf",
                FileName = "OptiPaie-PRO-Guide-" + _lang.ToUpperInvariant() + ".pdf",
                DefaultExt = ".pdf"
            };
            if (dialog.ShowDialog() != true) return;
            _exporting = true;
            string path = dialog.FileName, lang = _lang;
            Status = L("Guide_Saving");
            try
            {
                string version = typeof(GuideViewModel).Assembly.GetName().Version.ToString(3);
                // about 80 pages with their pictures: made away from the window so it never freezes
                await System.Threading.Tasks.Task.Run(() => GuideStore.SavePdf(lang, path, version));
                Status = string.Format(L("Guide_Saved"), path);
                OptiPaie.Desktop.Common.ShellOpen.Start(path);
            }
            catch (Exception ex)
            {
                Status = null;
                _services.Logger.Error("Guide PDF", ex);
                OptiPaie.Desktop.Common.Dialogs.ErrorWithLog(L("Guide_SaveFailed"), ex);
            }
            finally { _exporting = false; }
        }

        private string L(string key) => _services.Localization.GetString(key);
    }

    /// <summary>One line of the list: a chapter title, or a page.</summary>
    public sealed class GuideTocItem
    {
        public bool IsHeader { get; private set; }
        public string Text { get; private set; }
        public Feature Feature { get; private set; }
        public static GuideTocItem Header(string title) => new GuideTocItem { IsHeader = true, Text = title };
        public static GuideTocItem Of(Feature f) => new GuideTocItem { Text = f.Title, Feature = f };
    }

    /// <summary>One guide page, ready to show.</summary>
    public sealed class GuidePage
    {
        public GuidePage(Feature f, Book b, string lang)
        {
            Title = f.Title;
            What = f.What; Why = f.Why;
            WhatLabel = b.W("what-label"); WhyLabel = b.W("why-label");
            foreach (Block blk in f.Blocks) Blocks.Add(new GuideBlock(blk, b, lang));
        }

        public string Title { get; }
        public string What { get; }
        public string Why { get; }
        public string WhatLabel { get; }
        public string WhyLabel { get; }
        public bool HasWhat => !string.IsNullOrWhiteSpace(What);
        public bool HasWhy => !string.IsNullOrWhiteSpace(Why);
        public List<GuideBlock> Blocks { get; } = new List<GuideBlock>();
    }

    public sealed class GuideBlock
    {
        private readonly string _lang;
        private readonly string _imageName;
        private BitmapSource _image;

        public GuideBlock(Block b, Book book, string lang)
        {
            _lang = lang;
            Kind = b.Kind;
            Text = b.Text;
            Caption = b.Caption;
            switch (b.Kind)
            {
                case "steps":
                    Label = book.W("how-label");
                    Steps = b.Rows.Select(r => new GuideStep(r[0], r.Count > 1 ? r[1] : "")).ToList();
                    break;
                case "watch": Label = book.W("watch-label"); break;
                case "fix": Label = book.W("fix-label"); break;
                case "img": _imageName = b.Text; Text = null; break;
                case "qa": Answer = string.Join(" ", b.Rows.Select(r => r[0])); break;
                case "table": Rows = b.Rows.Select((r, i) => new GuideRow(string.Join("   ·   ", r), i == 0)).ToList(); break;
            }
        }

        public string Kind { get; }
        public string Label { get; }
        public string Text { get; }
        public string Caption { get; }
        public string Answer { get; }
        public List<GuideStep> Steps { get; }
        public List<GuideRow> Rows { get; }
        public bool IsText => Kind == "text";
        public bool IsWatch => Kind == "watch";
        public bool IsFix => Kind == "fix";
        public bool IsSteps => Kind == "steps";
        public bool IsImage => Kind == "img";
        public bool IsQa => Kind == "qa";
        public bool IsTable => Kind == "table";

        /// <summary>The picture, decoded once at the size it is shown (not at its full size).</summary>
        public BitmapSource Image
        {
            get
            {
                if (_image != null || _imageName == null) return _image;
                byte[] png = GuideStore.Image(_lang, _imageName);
                if (png == null) return null;
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = new MemoryStream(png);
                bmp.DecodePixelWidth = 960;
                bmp.EndInit();
                bmp.Freeze();
                return _image = bmp;
            }
        }
    }

    public sealed class GuideStep
    {
        public GuideStep(string no, string text) { No = no; Text = text; }
        public string No { get; }
        public string Text { get; }
    }

    public sealed class GuideRow
    {
        public GuideRow(string text, bool isHead) { Text = text; IsHead = isHead; }
        public string Text { get; }
        public bool IsHead { get; }
    }
}
