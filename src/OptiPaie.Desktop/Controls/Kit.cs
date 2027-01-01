using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OptiPaie.Desktop.Controls
{
    // 1.72.0 — the design kit. One header, one empty state, one status chip, one form field and one
    // « Options avancées » strip for every screen. Their look lives in Theme/Kit.xaml (merged in App.xaml),
    // so a screen only says WHAT to show. The demonstration window is Views/DesignKitWindow.xaml.

    /// <summary>The top of every section: its name, one sentence saying what it is for, and its one main action
    /// (the Content, shown on the right — on the left in Arabic).</summary>
    public class PageHeader : ContentControl
    {
        static PageHeader() => DefaultStyleKeyProperty.OverrideMetadata(typeof(PageHeader), new FrameworkPropertyMetadata(typeof(PageHeader)));

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(PageHeader));
        public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(nameof(Subtitle), typeof(string), typeof(PageHeader));

        public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
        public string Subtitle { get => (string)GetValue(SubtitleProperty); set => SetValue(SubtitleProperty, value); }

        // 1.73.0: the section's own icon and quiet accent colour (icon + thin line only), from the inherited section key.
        public static readonly DependencyProperty SectionKeyProperty = SectionLookProps.KeyProperty.AddOwner(typeof(PageHeader),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits, (d, e) => ((PageHeader)d).ApplySection((string)e.NewValue)));
        public static readonly DependencyProperty SectionIconProperty = DependencyProperty.Register(nameof(SectionIcon), typeof(Geometry), typeof(PageHeader));
        public static readonly DependencyProperty AccentProperty = DependencyProperty.Register(nameof(Accent), typeof(Brush), typeof(PageHeader));
        public static readonly DependencyProperty AccentSoftProperty = DependencyProperty.Register(nameof(AccentSoft), typeof(Brush), typeof(PageHeader));

        public string SectionKey { get => (string)GetValue(SectionKeyProperty); set => SetValue(SectionKeyProperty, value); }
        public Geometry SectionIcon { get => (Geometry)GetValue(SectionIconProperty); set => SetValue(SectionIconProperty, value); }
        public Brush Accent { get => (Brush)GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
        public Brush AccentSoft { get => (Brush)GetValue(AccentSoftProperty); set => SetValue(AccentSoftProperty, value); }

        private void ApplySection(string key)
        {
            string icon = OptiPaie.Desktop.Shell.SectionLook.IconKey(key);
            if (icon == null)
            {
                ClearValue(SectionIconProperty); ClearValue(AccentProperty); ClearValue(AccentSoftProperty);
                return;
            }
            SetResourceReference(SectionIconProperty, icon);
            SetResourceReference(AccentProperty, OptiPaie.Desktop.Shell.SectionLook.AccentKey(key));
            SetResourceReference(AccentSoftProperty, OptiPaie.Desktop.Shell.SectionLook.AccentSoftKey(key));
        }
    }

    /// <summary>1.73.0: which section a screen belongs to, inherited down the screen (set by SafeModuleHost).</summary>
    public static class SectionLookProps
    {
        public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
            "Key", typeof(string), typeof(SectionLookProps), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));

        public static void SetKey(DependencyObject d, string value) => d.SetValue(KeyProperty, value);
        public static string GetKey(DependencyObject d) => (string)d.GetValue(KeyProperty);
    }

    /// <summary>What a list shows when it has nothing yet: an icon, what the section is for, and one button to start.</summary>
    public class EmptyState : Control
    {
        static EmptyState() => DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyState), new FrameworkPropertyMetadata(typeof(EmptyState)));

        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(EmptyState));
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(EmptyState));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(EmptyState));
        public static readonly DependencyProperty ActionTextProperty = DependencyProperty.Register(nameof(ActionText), typeof(string), typeof(EmptyState));
        public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(EmptyState));

        public Geometry Icon { get => (Geometry)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
        public string ActionText { get => (string)GetValue(ActionTextProperty); set => SetValue(ActionTextProperty, value); }
        public ICommand Command { get => (ICommand)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    }

    /// <summary>Every state word of the program (Présent, Payé, En retard…) in one shape. Kind picks the colour:
    /// success (green, done/good), pending (gold, waiting/late), danger (red, absent/refused), info (blue), neutral (grey).</summary>
    public class StatusChip : Control
    {
        static StatusChip() => DefaultStyleKeyProperty.OverrideMetadata(typeof(StatusChip), new FrameworkPropertyMetadata(typeof(StatusChip)));

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusChip));
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(StatusChip), new FrameworkPropertyMetadata("neutral"));

        public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
        public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    }

    /// <summary>One field: its label above, the box (the Content), an example or unit below, and the mistake in plain words.</summary>
    public class FormField : ContentControl
    {
        static FormField() => DefaultStyleKeyProperty.OverrideMetadata(typeof(FormField), new FrameworkPropertyMetadata(typeof(FormField)));

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(FormField));
        public static readonly DependencyProperty HintProperty = DependencyProperty.Register(nameof(Hint), typeof(string), typeof(FormField));
        public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(nameof(Error), typeof(string), typeof(FormField));

        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        public string Hint { get => (string)GetValue(HintProperty); set => SetValue(HintProperty, value); }
        public string Error { get => (string)GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    }

    /// <summary>The folded « Options avancées » strip: where a rarely used control goes instead of being deleted.
    /// Its header is « Options avancées » / « خيارات متقدمة » unless a screen gives another one.</summary>
    public class AdvancedOptions : Expander
    {
        static AdvancedOptions() => DefaultStyleKeyProperty.OverrideMetadata(typeof(AdvancedOptions), new FrameworkPropertyMetadata(typeof(AdvancedOptions)));
    }

    /// <summary>A figure on a card: the number large, its unit, one line of context; the whole card opens its section.</summary>
    public class FigureCard : Button
    {
        static FigureCard() => DefaultStyleKeyProperty.OverrideMetadata(typeof(FigureCard), new FrameworkPropertyMetadata(typeof(FigureCard)));

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(FigureCard));
        public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(nameof(Value), typeof(string), typeof(FigureCard));
        public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(nameof(Unit), typeof(string), typeof(FigureCard));
        public static readonly DependencyProperty ContextProperty = DependencyProperty.Register(nameof(Context), typeof(string), typeof(FigureCard));
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(Geometry), typeof(FigureCard));
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(string), typeof(FigureCard), new FrameworkPropertyMetadata("neutral"));

        public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
        public string Value { get => (string)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
        public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
        public string Context { get => (string)GetValue(ContextProperty); set => SetValue(ContextProperty, value); }
        public Geometry Icon { get => (Geometry)GetValue(IconProperty); set => SetValue(IconProperty, value); }
        public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    }
}
