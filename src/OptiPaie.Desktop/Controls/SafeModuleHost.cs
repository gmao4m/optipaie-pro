using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OptiPaie.Desktop.Common;

namespace OptiPaie.Desktop.Controls
{
    /// <summary>
    /// Hosts the active module view. It instantiates the module's implicit DataTemplate EAGERLY and
    /// SYNCHRONOUSLY (inside a try/catch) so a view that fails to construct — e.g. an unresolved
    /// <c>{StaticResource}</c> key — is caught HERE and replaced by a visible placeholder, instead of
    /// throwing on WPF's deferred render pass (which escapes to the dispatcher handler and leaves the
    /// whole window broken — the 1.38.0 startup outage). A single broken screen must never make the
    /// application unusable: the sidebar stays live and the user can open another module.
    ///
    /// 1.73.0 — SPEED. Until 1.72.0 every click on a menu entry built the whole screen TWICE (once here as a guard,
    /// thrown away, then again by WPF's content presenter) and threw it away at the next click, so coming back to a
    /// section cost as much as the first visit. Now the screen built here is the one shown, and it is KEPT: one screen
    /// per kind of section, hidden (Collapsed: no layout, no drawing) while another section is in front, shown again
    /// as it was when the customer comes back. The section's own data still reloads through its view-model
    /// (ShellViewModel.SafeActivate), exactly as before. A different view-model instance of the same kind (a company
    /// switch builds new ones) gets a fresh screen and the old one is released.
    /// </summary>
    public sealed class SafeModuleHost : FrameworkElement
    {
        public static readonly DependencyProperty ContentProperty = DependencyProperty.Register(
            nameof(Content), typeof(object), typeof(SafeModuleHost),
            new FrameworkPropertyMetadata(null, (d, e) => ((SafeModuleHost)d).OnContentChanged(e.OldValue, e.NewValue)));

        /// <summary>1.73.0: the open section's key (ShellViewModel.ActiveKey); given to the shown screen as the inherited
        /// SectionLookProps.Key, so its header draws the section's icon and accent colour.</summary>
        public static readonly DependencyProperty SectionKeyProperty = DependencyProperty.Register(
            nameof(SectionKey), typeof(string), typeof(SafeModuleHost),
            new FrameworkPropertyMetadata(null, (d, e) => ((SafeModuleHost)d).StampSection()));

        public string SectionKey
        {
            get => (string)GetValue(SectionKeyProperty);
            set => SetValue(SectionKeyProperty, value);
        }

        private FrameworkElement _shown;

        private void StampSection()
        {
            if (_shown != null && !ReferenceEquals(_shown, _placeholder)) SectionLookProps.SetKey(_shown, SectionKey);
        }

        private readonly Grid _host = new Grid();
        private readonly Dictionary<Type, (object Vm, FrameworkElement View)> _views = new Dictionary<Type, (object, FrameworkElement)>();
        private FrameworkElement _placeholder;

        public SafeModuleHost()
        {
            // The kept screens live in our own panel (no content presenter: nothing builds the view-model's template twice).
            AddLogicalChild(_host);
            AddVisualChild(_host);
            Loaded += (o, e) => WatchWindow();
        }

        private Window _window;

        /// <summary>1.73.0: when the window closes (leaving the program, or signing out before a new window opens),
        /// its kept screens are let go at once. Otherwise the hidden screens of a closed window would keep answering
        /// WPF's button checks until memory is cleaned, against a session that is no longer there.</summary>
        private void WatchWindow()
        {
            Window w = Window.GetWindow(this);
            if (w == null || ReferenceEquals(w, _window)) return;
            if (_window != null) _window.Closed -= OnWindowClosed;
            _window = w;
            _window.Closed += OnWindowClosed;
        }

        private void OnWindowClosed(object sender, EventArgs e)
        {
            if (_window != null) _window.Closed -= OnWindowClosed;
            _window = null;
            foreach (var kv in _views) kv.Value.View.DataContext = null;
            _views.Clear();
            _host.Children.Clear();
            _shown = null;
            _placeholder = null;
        }

        /// <summary>The active section's view-model (bound to ShellViewModel.Current), or a ready-made element.</summary>
        public object Content
        {
            get => GetValue(ContentProperty);
            set => SetValue(ContentProperty, value);
        }

        protected override System.Collections.IEnumerator LogicalChildren => new[] { _host }.GetEnumerator();

        /// <summary>Number of screens kept alive (tests read it).</summary>
        public int KeptScreens => _views.Count;

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _host;

        protected override Size MeasureOverride(Size constraint)
        {
            _host.Measure(constraint);
            return _host.DesiredSize;
        }

        protected override Size ArrangeOverride(Size arrangeBounds)
        {
            _host.Arrange(new Rect(arrangeBounds));
            return arrangeBounds;
        }

        private void OnContentChanged(object oldContent, object newContent)
        {
            FrameworkElement show = null;

            if (newContent is FrameworkElement element)
            {
                show = element;
            }
            else if (newContent != null)
            {
                Type kind = newContent.GetType();
                if (_views.TryGetValue(kind, out var kept) && ReferenceEquals(kept.Vm, newContent))
                {
                    show = kept.View;
                }
                else
                {
                    if (_views.TryGetValue(kind, out var stale))
                    {
                        _host.Children.Remove(stale.View);
                        _views.Remove(kind);
                    }

                    try
                    {
                        if (TryFindResource(new DataTemplateKey(kind)) is DataTemplate template && template.LoadContent() is FrameworkElement view)
                        {
                            view.DataContext = newContent;
                            _views[kind] = (newContent, view);
                            show = view;
                        }
                        else
                        {
                            // No template: show the object as WPF would (its text).
                            show = new ContentPresenter { Content = newContent };
                        }
                    }
                    catch (Exception ex)
                    {
                        CrashLog.Fatal("Module render (" + kind.Name + ")", ex);
                        show = BuildPlaceholder(ex);
                    }
                }
            }

            if (_placeholder != null && !ReferenceEquals(_placeholder, show))
            {
                _host.Children.Remove(_placeholder);
                _placeholder = null;
            }

            bool wasThere = show != null && _host.Children.Contains(show);
            if (show != null && !_host.Children.Contains(show))
            {
                if (show.Parent is Panel oldParent) oldParent.Children.Remove(show);
                _host.Children.Add(show);
                if (!IsKept(show)) _placeholder = show;
            }

            // Coming BACK to a kept screen: the shell reloads its data right after this (ShellViewModel.SafeActivate, in
            // the same click). Done while the screen is still hidden, a list of 300 rows is refilled in one go; done
            // while it is shown, WPF redraws the table for every row added (measured: 1 s instead of 0.3 s). So the
            // screen is made visible just after the click's own work, before anything is drawn (Normal runs before
            // Render): the customer never sees an empty frame.
            bool comingBack = show != null && wasThere && IsKept(show);
            _shown = show;
            StampSection();
            int token = ++_showToken;
            foreach (UIElement child in _host.Children)
            {
                child.Visibility = ReferenceEquals(child, show) && !comingBack ? Visibility.Visible : Visibility.Collapsed;
            }

            if (comingBack)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, new System.Action(() =>
                {
                    if (token == _showToken && _host.Children.Contains(show)) show.Visibility = Visibility.Visible;
                }));
            }
        }

        private int _showToken;

        private bool IsKept(FrameworkElement view)
        {
            foreach (var kv in _views)
            {
                if (ReferenceEquals(kv.Value.View, view)) return true;
            }
            return false;
        }

        private static FrameworkElement BuildPlaceholder(Exception ex)
        {
            var message = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = 540,
                FontSize = 14,
                Text = "تعذّر عرض هذه الوحدة. اختر وحدة أخرى من القائمة؛ التفاصيل التقنية سُجّلت." +
                       "\n\nCe module n'a pas pu s'afficher. Choisissez un autre module dans le menu ; " +
                       "le détail technique a été enregistré." +
                       "\n\n(" + (ex == null ? "?" : ex.GetType().Name) + ")"
            };

            return new Border { Padding = new Thickness(40), Child = message };
        }
    }
}
