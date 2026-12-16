using System.Windows;
using OptiPaie.Desktop.Composition;

namespace OptiPaie.Desktop.Shell
{
    public partial class MainWindow : Window
    {
        public MainWindow()
        {
            InitializeComponent();

            AppServices services = App.Services;
            DataContext = new ShellViewModel(services);

            // 1.64.0: every section of the left menu visible with no scrolling, down to a 1366 × 768 laptop.
            // 1.64.2: OFF. At some window heights it never settled (tight -> "fits" -> wide -> overflows -> tight...),
            // the processor never rested and every click lagged. The menu is back to 1.63.1: fixed 42 px entries,
            // the list scrolls when the window is too short. Kept, not deleted, to be rebuilt so it cannot oscillate.
            if (!NavFitOff)
            {
                Loaded += (s, e) => FitNavigation();
                NavRail.SizeChanged += (s, e) => FitNavigation();
                NavStack.SizeChanged += (s, e) => FitNavigation();
                NavBottom.SizeChanged += (s, e) => FitNavigation();
            }
        }

        private static readonly bool NavFitOff = true;

        private const double NavFull = 42d, NavSmallest = 24d;

        /// <summary>
        /// Gives each menu entry the height that makes the whole menu fit the window: the full 42 px when
        /// there is room, less on a small screen (never under 24 px, still one readable line). Spacing
        /// between the groups tightens first. Recomputed when the window or the menu changes (role,
        /// language, sign-in buttons); it settles in one pass because only the entries' height changes.
        /// </summary>
        private void FitNavigation()
        {
            if (!IsLoaded || NavRail.ActualHeight <= 0) return;
            int entries = CountEntries(NavStack) + CountEntries(NavBottom);
            if (entries == 0) return;

            double current = (double)Resources["NavItemHeight"];
            double used = NavBrand.ActualHeight + NavBrand.Margin.Top + NavBrand.Margin.Bottom + NavStack.ActualHeight + NavBottom.ActualHeight;
            double other = used - entries * (current + 2d);          // everything that is not an entry (+2 = its margin)
            double room = NavRail.ActualHeight;
            bool compact = other + entries * (NavFull + 2d) > room;
            if (compact)
            {
                // spacing first: tighter separators and brand
                other -= SpacingSaved();
                if (!(Resources["NavSepMargin"] is Thickness t) || t.Top > 5d)
                {
                    Resources["NavSepMargin"] = new Thickness(6, 5, 6, 5);
                    Resources["NavBrandMargin"] = new Thickness(6, 0, 0, 8);
                }
            }
            else if (Resources["NavSepMargin"] is Thickness t2 && t2.Top < 12d)
            {
                Resources["NavSepMargin"] = new Thickness(6, 12, 6, 12);
                Resources["NavBrandMargin"] = new Thickness(6, 0, 0, 16);
            }

            double fit = System.Math.Floor((room - other) / entries) - 2d;
            double height = System.Math.Max(NavSmallest, System.Math.Min(NavFull, fit));
            if (System.Math.Abs(height - current) >= 1d) Resources["NavItemHeight"] = height;
        }

        /// <summary>What the tighter spacing saves, if it is not applied yet (2 separators × 14 + brand 8).</summary>
        private double SpacingSaved() =>
            Resources["NavSepMargin"] is Thickness t && t.Top > 5d ? 2 * 2 * (t.Top - 5d) + (NavBrand.Margin.Bottom - 8d) : 0d;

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
