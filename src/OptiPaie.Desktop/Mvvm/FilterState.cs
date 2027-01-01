using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows.Input;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.Desktop.Mvvm
{
    /// <summary>
    /// 1.73.0 — the same filter behaviour on every list: how many filters are on (shown as a word, not a colour), and
    /// one click that clears them all. A screen creates one, naming the properties that are its filters; the strip
    /// « 2 filtres actifs — Effacer » (style FilterClearButton) binds to it. Filters combine as before: nothing here
    /// changes how a screen filters.
    /// </summary>
    public sealed class FilterState : ObservableObject
    {
        private readonly Func<int> _count;
        private readonly Action _clear;
        private readonly HashSet<string> _names;

        public FilterState(INotifyPropertyChanged screen, Func<int> count, Action clear, params string[] filterProperties)
        {
            _count = count; _clear = clear;
            _names = new HashSet<string>(filterProperties ?? new string[0], StringComparer.Ordinal);
            ClearCommand = new RelayCommand(() => { try { _clear(); } finally { Refresh(); } });
            if (screen != null) screen.PropertyChanged += (s, e) => { if (e.PropertyName == null || _names.Contains(e.PropertyName)) Refresh(); };
            TranslationSource.Instance.PropertyChanged += (s, e) => Raise(nameof(Text));
        }

        public int Count { get { try { return Math.Max(0, _count()); } catch (Exception) { return 0; } } }
        public bool IsActive => Count > 0;

        public string Text
        {
            get
            {
                int n = Count;
                bool ar = TranslationSource.Instance.IsRightToLeft;
                if (ar) return (n == 1 ? "مرشّح واحد مفعّل" : n + " مرشّحات مفعّلة") + " — مسح";
                return (n == 1 ? "1 filtre actif" : n + " filtres actifs") + " — Effacer";
            }
        }

        public ICommand ClearCommand { get; }

        public void Refresh() { Raise(nameof(Count)); Raise(nameof(IsActive)); Raise(nameof(Text)); }
    }
}
