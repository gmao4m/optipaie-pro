using System.Windows;
using OptiPaie.Desktop.Composition;

namespace OptiPaie.Desktop.Shell
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            // 1.64.3: no graphics acceleration -> the soft shadows are switched off (drawn by the processor, they cost most)
            OptiPaie.Desktop.Diagnostics.RenderSettings.Apply(Application.Current);
            // 1.73.0: shared colours/styles read once, before any screen refers to them (see ResourceInflater)
            OptiPaie.Desktop.Diagnostics.ResourceInflater.Inflate(Application.Current);
            InitializeComponent();
            OptiPaie.Desktop.Diagnostics.ClickDiagnostic.Attach(this);

            AppServices services = App.Services;
            DataContext = new ShellViewModel(services);

            // 1.64.0: every section of the left menu visible with no scrolling, down to a 1366 × 768 laptop.
            // 1.64.2: switched off - at some window heights it never settled (tight -> "fits" -> wide -> overflows ->
            // tight...), the processor never rested and every click lagged.
            // 1.64.3: rebuilt so it CANNOT oscillate (see FitNavigation). Its own change never reaches its inputs, so the
            // calls its own change triggers find the same inputs and return at once.
            Loaded += (s, e) => FitNavigation();
            NavRail.SizeChanged += (s, e) => { if (e.HeightChanged) FitNavigation(); };
            NavStack.SizeChanged += (s, e) => FitNavigation();     // entries shown/hidden (role, language, sign-in buttons)
            NavBottom.SizeChanged += (s, e) => FitNavigation();

            // 1.73.0: Ctrl+K or Ctrl+F from anywhere puts the cursor in the search box
            PreviewKeyDown += (s, e) =>
            {
                if ((System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Control) != 0
                    && (e.Key == System.Windows.Input.Key.K || e.Key == System.Windows.Input.Key.F))
                {
                    GlobalSearchBox.Focus();
                    GlobalSearchBox.SelectAll();
                    e.Handled = true;
                }
                // 1.73.0: F1 anywhere opens the guide at the page of the screen on show
                else if (e.Key == System.Windows.Input.Key.F1 && DataContext is ShellViewModel shell)
                {
                    shell.OpenGuideForCurrent();
                    e.Handled = true;
                }
            };
        }

        private void GlobalSearchBox_GotFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
        {
            if (DataContext is ShellViewModel vm && vm.GlobalSearch.HasQuery && vm.GlobalSearch.Groups.Count > 0) vm.GlobalSearch.IsOpen = true;
        }

        /// <summary>Enter opens the first result, Down goes into the results, Escape closes them.</summary>
        private void GlobalSearchBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!(DataContext is ShellViewModel vm)) return;
            if (e.Key == System.Windows.Input.Key.Escape) { vm.GlobalSearch.IsOpen = false; e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Enter) { vm.GlobalSearch.OpenFirstCommand.Execute(null); e.Handled = true; }
            else if (e.Key == System.Windows.Input.Key.Down && vm.GlobalSearch.IsOpen)
            {
                GlobalSearchBox.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.Next));
                e.Handled = true;
            }
        }

        private const double NavFull = 42d, NavSmallest = 24d;

        // the last inputs decided for, and the hard limit
        private double _fitRoom = -1d;
        private int _fitEntries = -1, _fitChanges;
        private double _fitWindowHeight = -1d;
        private bool _fitStopped;

        /// <summary>Times the menu changed its own size (the diagnostic and the release checks read it).</summary>
        internal int NavFitChanges { get; private set; }

        /// <summary>
        /// 1.64.3. Decides the menu's spacing and entry height ONCE for a given window height and number of visible
        /// entries, from those two inputs and from fixed sizes only - never from the menu's own measured height, which
        /// its decision changes (that feedback was the 1.64.0 loop). Full size (42 px, wide spacing) when it fits; tight
        /// spacing next; then shorter entries down to 24 px; below that the entries stay at 24 px and the list scrolls
        /// (its scroll bar shows). Same inputs -> no change, so the calls its own change triggers stop at once. Hard
        /// limit: more than 4 changes while the window keeps the same height (a loop, never a resize: dragging the
        /// window changes its height each time) stops it for the life of the window, keeping the last layout.
        /// </summary>
        private void FitNavigation()
        {
            if (_fitStopped || !IsLoaded) return;
            double room = System.Math.Floor(NavRail.ActualHeight);         // set by the window alone (fixed column, no size-to-content)
            if (room <= 0) return;
            int entries = CountEntries(NavStack) + CountEntries(NavBottom);
            if (entries == 0) return;
            if (room == _fitRoom && entries == _fitEntries) return;          // same question, same answer: nothing to do
            _fitRoom = room; _fitEntries = entries;

            // everything that is not an entry, from fixed sizes: the brand (its content, not its margin), the two
            // separators of the list, the « modules » header, the separator above the settings
            double brand = System.Math.Max(30d, NavBrand.ActualHeight);
            double header = (NavPremiumHeader.ActualHeight > 0 ? NavPremiumHeader.ActualHeight : 14d) + 8d;
            double fixedWide = brand + 16d + 2d * (1d + 24d) + header + 13d;
            double fixedTight = brand + 8d + 2d * (1d + 10d) + header + 13d;

            bool wide = fixedWide + entries * (NavFull + 2d) <= room;
            double height = wide || fixedTight + entries * (NavFull + 2d) <= room
                ? NavFull
                : System.Math.Max(NavSmallest, System.Math.Floor((room - fixedTight) / entries) - 2d);
            var sep = wide ? new Thickness(6, 12, 6, 12) : new Thickness(6, 5, 6, 5);
            var brandMargin = wide ? new Thickness(6, 0, 0, 16) : new Thickness(6, 0, 0, 8);

            bool changed = !(Resources["NavItemHeight"] is double h && System.Math.Abs(h - height) < 0.5d)
                           || !(Resources["NavSepMargin"] is Thickness s && s == sep)
                           || !(Resources["NavBrandMargin"] is Thickness b && b == brandMargin);
            if (!changed) return;

            double windowHeight = System.Math.Round(ActualHeight);
            if (windowHeight != _fitWindowHeight) { _fitWindowHeight = windowHeight; _fitChanges = 0; }
            if (++_fitChanges > 4)
            {
                _fitStopped = true;                                          // never burn the processor: keep what is shown
                try { OptiPaie.Desktop.Diagnostics.ClickDiagnostic.Note("menu fitting stopped: more than 4 changes at one window height"); } catch { }
                return;
            }
            NavFitChanges++;
            Resources["NavSepMargin"] = sep;
            Resources["NavBrandMargin"] = brandMargin;
            Resources["NavItemHeight"] = height;
        }

        /// <summary>The visible menu entries (buttons) inside a part of the menu.</summary>
        private static int CountEntries(DependencyObject root)
        {
            int n = 0;
            int children = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < children; i++)
            {
                DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
                if (child is System.Windows.Controls.Button b)
                {
                    if (b.Visibility == Visibility.Visible) n++;
                    continue;
                }
                n += CountEntries(child);
            }
            return n;
        }

        /// <summary>
        /// Release the shell view-model's subscriptions to the process-lifetime services when the
        /// shell closes, so a retired shell (every company switch / sign-out closes the old one and
        /// builds a new one) does not stay rooted by App.Services' event lists.
        /// </summary>
        protected override void OnClosed(System.EventArgs e)
        {
            (DataContext as ShellViewModel)?.Detach();
            base.OnClosed(e);
        }
    }
}
