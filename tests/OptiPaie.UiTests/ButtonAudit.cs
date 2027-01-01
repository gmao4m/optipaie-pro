using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.72.0 — the button audit. On a COPY of a 12-employee database (UX_DB, never the live one) every section is
    /// opened, every tab is visited, and every visible button is pressed ONCE through its accessibility action
    /// (no mouse, no keyboard). What happened is recorded: a window opened, a Windows dialog (closed at once), a file
    /// to open (stopped by ShellOpen.Hook — nothing is opened or printed), the screen changed, an error, or NOTHING.
    /// Output: UX_OUT/button-audit-{UX_TAG}.tsv and a count line per section.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class ButtonAudit
    {
        private sealed class Press { public string Section, Tab, Label, Id, Result, Detail; }

        [DllImport("user32.dll")] private static extern bool EnumThreadWindows(int threadId, EnumProc fn, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] private static extern int GetCurrentThreadId();
        private delegate bool EnumProc(IntPtr h, IntPtr l);

        private readonly List<string> _events = new List<string>();
        private HashSet<Window> _baseline = new HashSet<Window>();

        [Test]
        public void PressEveryButton()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // the document fonts, loaded at start-up by the real program (App.xaml.cs): without them every PDF fails here
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            string source = Environment.GetEnvironmentVariable("UX_DB");
            Assert.That(source, Is.Not.Null.And.Not.Contains("OptiPaie DZ"), "a database copy, never the live one");
            string work = Path.Combine(Path.GetTempPath(), "optipaie-audit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            File.Copy(source, Path.Combine(work, "optipaie.db"));
            var config = new AppConfiguration(work, "fr");
            Assert.That(config.DatabaseFilePath, Does.StartWith(work));
            AppServices services = CompositionRoot.Build(config);
            try { services.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(services.Localization);
            services.CompanyContext.Reload();
            services.Localization.SetLanguage(Environment.GetEnvironmentVariable("UX_LANG") ?? "fr");
            ThemeManager.Apply(false);
            ShellOpen.Hook = (p, v) => _events.Add("file:" + (v ?? "open") + " " + Path.GetExtension(p));
            // 1.72.0: a press that opens another section (dashboard cards, the shared tab bars) is an effect too.
            UxShots.NavHook = k => _events.Add("opens section " + k);
            OptiPaie.Desktop.Common.ShellNav.Navigate = k => _events.Add("opens section " + k);

            string outDir = Environment.GetEnvironmentVariable("UX_OUT") ?? Path.GetTempPath();
            string tag = Environment.GetEnvironmentVariable("UX_TAG") ?? "now";
            string keys = Environment.GetEnvironmentVariable("UX_KEYS");
            var wanted = string.IsNullOrWhiteSpace(keys) ? null : new HashSet<string>(keys.Split(','));
            var all = new List<Press>();
            var counts = new List<string>();
            var closer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Send, (s, e) => CloseNewWindows(), Dispatcher.CurrentDispatcher);
            closer.Start();
            Assembly asm = typeof(App).Assembly;

            foreach (var (key, vmName, viewName) in UxShots.Screens)
            {
                if (vmName == null || (wanted != null && !wanted.Contains(key))) continue;
                Window win = null;
                try
                {
                    object vm = UxShots.BuildVm(asm, vmName, services);
                    UxShots.Activate(vm);
                    var view = (FrameworkElement)Activator.CreateInstance(asm.GetTypes().First(t => t.Name == viewName));
                    view.DataContext = vm;
                    // a screen that is itself a window (« Réglages du pointage ») is shown as it is, off screen
                    win = view as Window ?? new Window { Width = 1362, Height = 900, Content = view };
                    win.Left = -10000; win.Top = -10000; win.ShowInTaskbar = false; win.ShowActivated = false; win.Title = "audit-" + key;
                    win.Show();
                    UxShots.Settle(1200);
                    _baseline = new HashSet<Window>(Application.Current.Windows.OfType<Window>());

                    var seen = new HashSet<string>();
                    int buttons = 0, toggles = 0, tabs = 0, fields = 0, dead = 0, errors = 0;
                    var tabItems = Find<TabItem>(view).Where(t => t.IsVisible).ToList();
                    tabs = tabItems.Count;
                    var tabOrder = new List<TabItem> { null };
                    tabOrder.AddRange(tabItems);
                    foreach (TabItem tab in tabOrder)
                    {
                        string tabName = tab == null ? "" : Text(tab.Header);
                        if (tab != null) { try { tab.IsSelected = true; } catch { } UxShots.Settle(500); }
                        toggles = Math.Max(toggles, Find<ToggleButton>(view).Count(b => b.IsVisible && !(b is RadioButton && b.Style != null && b.Style.ToString().Contains("Nav"))));
                        fields = Math.Max(fields, Find<TextBox>(view).Count(t => t.IsVisible) + Find<ComboBox>(view).Count(c => c.IsVisible) + Find<DatePicker>(view).Count(d => d.IsVisible));
                        foreach (Button b in Find<Button>(view).Where(b => b.IsVisible && b.ActualWidth > 0).ToList())
                        {
                            string label = Label(b);
                            string sig = label + "|" + (b.Command?.GetType().Name ?? "") + "|" + AutomationIdOf(b);
                            if (!seen.Add(sig)) continue;
                            buttons++;
                            Press p = PressOne(key, tabName, b, label, vm, view);
                            if (p.Result == "NOTHING" || p.Result == "NO ACTION") dead++;
                            if (p.Result == "ERROR") errors++;
                            all.Add(p);
                            if (!win.IsVisible) break;
                        }
                    }
                    counts.Add($"{key}\tbuttons {buttons}\ttoggles {toggles}\ttabs {tabs}\tfields {fields}\tdead {dead}\terrors {errors}");
                }
                catch (Exception ex)
                {
                    while (ex.InnerException != null) ex = ex.InnerException;
                    counts.Add($"{key}\tSECTION ERROR {ex.GetType().Name}: {ex.Message}");
                }
                finally { try { win?.Close(); } catch { } CloseNewWindows(); }
            }
            closer.Stop();
            ShellOpen.Hook = null;
            File.WriteAllLines(Path.Combine(outDir, $"button-audit-{tag}.tsv"),
                new[] { "section\ttab\tcontrol\tid\twhat happened\tdetail" }.Concat(all.Select(p => $"{p.Section}\t{p.Tab}\t{p.Label}\t{p.Id}\t{p.Result}\t{p.Detail}")));
            File.WriteAllLines(Path.Combine(outDir, $"button-audit-{tag}-counts.txt"), counts);
            foreach (string c in counts) TestContext.WriteLine(c);
            try { Directory.Delete(work, true); } catch { }
        }

        private Press PressOne(string section, string tab, Button b, string label, object vm, FrameworkElement view)
        {
            var p = new Press { Section = section, Tab = tab, Label = label, Id = AutomationIdOf(b) };
            _events.Clear();
            if (!b.IsEnabled) { p.Result = "DISABLED"; p.Detail = "greyed out now"; return p; }
            bool hasClick = HasClickHandler(b);
            if (b.Command == null && !hasClick) { p.Result = "NO ACTION"; p.Detail = "no command and no click handler"; return p; }
            if (b.Command != null && !b.Command.CanExecute(b.CommandParameter)) { p.Result = "DISABLED"; p.Detail = "cannot act now"; return p; }
            int changes = 0;
            PropertyChangedEventHandler h = (s, e) => changes++;
            var npc = vm as INotifyPropertyChanged;
            if (npc != null) npc.PropertyChanged += h;
            string before = Snapshot(view);
            try
            {
                var peer = UIElementAutomationPeer.CreatePeerForElement(b) as IInvokeProvider ?? new ButtonAutomationPeer(b);
                peer.Invoke();
                UxShots.Settle(600);
            }
            catch (Exception ex)
            {
                while (ex.InnerException != null) ex = ex.InnerException;
                p.Result = "ERROR"; p.Detail = ex.GetType().Name + ": " + ex.Message.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
            }
            finally { if (npc != null) npc.PropertyChanged -= h; }
            CloseNewWindows();
            if (p.Result == "ERROR") return p;
            string after = Snapshot(view);
            if (_events.Count > 0) { p.Result = "WORKS"; p.Detail = string.Join(" ; ", _events.Distinct()); }
            else if (changes > 0 || before != after) { p.Result = "WORKS"; p.Detail = "screen changed (" + changes + " updates)"; }
            else { p.Result = "NOTHING"; p.Detail = "pressed: no window, no file, no change on screen"; }
            return p;
        }

        private void CloseNewWindows()
        {
            foreach (Window w in Application.Current.Windows.OfType<Window>().ToList())
            {
                if (_baseline.Contains(w) || w.Title.StartsWith("audit-")) continue;
                string what = w.GetType().Name;
                if (w is OptiPaie.Desktop.Views.ConfirmWindow cw)
                    what = "message: " + ((cw.FindName("MessageText") as TextBlock)?.Text ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
                _events.Add("window:" + (what.Length > 140 ? what.Substring(0, 140) : what));
                try { w.Close(); } catch { }
            }
            EnumThreadWindows(GetCurrentThreadId(), (h, l) =>
            {
                var cls = new StringBuilder(64); GetClassName(h, cls, 64);
                if (cls.ToString() == "#32770" && IsWindowVisible(h))
                {
                    var t = new StringBuilder(200); GetWindowText(h, t, 200);
                    _events.Add("windows-dialog:" + t);
                    PostMessage(h, 0x0010 /* WM_CLOSE */, IntPtr.Zero, IntPtr.Zero);
                }
                return true;
            }, IntPtr.Zero);
        }

        private static bool HasClickHandler(Button b)
        {
            object store = typeof(UIElement).GetProperty("EventHandlersStore", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(b);
            if (store == null) return false;
            var handlers = store.GetType().GetMethod("GetRoutedEventHandlers", BindingFlags.Public | BindingFlags.Instance)?.Invoke(store, new object[] { ButtonBase.ClickEvent }) as RoutedEventHandlerInfo[];
            return handlers != null && handlers.Length > 0;
        }

        private static string Snapshot(DependencyObject root)
        {
            var sb = new StringBuilder();
            foreach (var t in Find<TextBlock>(root)) if (t.IsVisible) sb.Append(t.Text).Append('|');
            foreach (var e in Find<FrameworkElement>(root)) if (e.IsVisible) sb.Append('.');
            return sb.ToString();
        }

        private static string Label(Button b)
        {
            string s = Text(b.Content);
            if (string.IsNullOrWhiteSpace(s)) s = System.Windows.Automation.AutomationProperties.GetName(b);
            if (string.IsNullOrWhiteSpace(s)) s = Text(b.ToolTip);
            if (string.IsNullOrWhiteSpace(s)) s = "(icon) " + AutomationIdOf(b);
            return s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ').Trim();
        }

        private static string AutomationIdOf(DependencyObject d) => System.Windows.Automation.AutomationProperties.GetAutomationId(d) ?? "";

        private static string Text(object o)
        {
            if (o == null) return "";
            if (o is string s) return s;
            if (o is TextBlock tb) return tb.Text;
            if (o is DependencyObject d) return string.Join(" ", Find<TextBlock>(d).Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
            return o.ToString();
        }

        internal static List<T> Find<T>(DependencyObject root) where T : DependencyObject
        {
            var list = new List<T>();
            if (root == null) return list;
            int n;
            try { n = VisualTreeHelper.GetChildrenCount(root); } catch { return list; }
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                if (c is T t) list.Add(t);
                list.AddRange(Find<T>(c));
            }
            return list;
        }
    }
}
