using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Admin.Api;
using OptiPaie.Admin.Mvvm;
using OptiPaie.Admin.ViewModels;
using OptiPaie.Admin.Views;
using OptiPaie.Tests;

namespace OptiPaie.AdminTests
{
    /// <summary>
    /// 1.61.0 — draws the admin console's screens with the real views and view-models, against a LOCAL stand-in server
    /// (127.0.0.1) that answers with rows copied from the real server (ADMIN_SHOTS_DATA folder) or with made-up rows.
    /// The real admin program is never started and never signs in: the owner's saved session is never touched.
    ///   1. every existing section still loads (no error, no missing resource)
    ///   2. « Abonnements en ligne »: the list, the warnings, the cost line, one customer, a new sale
    ///   3. the dashboard with its warnings
    /// Output: ADMIN_SHOTS_OUT, else docs/online-users/img/admin.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class AdminScreensHarness
    {
        private static readonly System.Collections.Generic.List<string> Errors = new System.Collections.Generic.List<string>();
        private FaultHttpServer _server;
        private string _out, _data;

        [OneTimeSetUp]
        public void Setup()
        {
            Mark("setup start");
            // A PLAIN Application with only the admin theme: the admin's own App class is never created, so its start-up
            // (which reads and, on failure, deletes the owner's saved session) cannot run here.
            if (Application.Current == null)
            {
                var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OptiPaie PRO Admin;component/Theme.xaml") });
            }
            Assert.That(Application.Current, Is.Not.InstanceOf<OptiPaie.Admin.App>(), "the admin's own App must never run in a test");
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Dispatcher.CurrentDispatcher.UnhandledException += (s, e) => { Errors.Add(e.Exception.ToString()); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => File.WriteAllText(Path.Combine(Path.GetTempPath(), "admin-harness-crash.txt"), e.ExceptionObject.ToString());
            _data = Environment.GetEnvironmentVariable("ADMIN_SHOTS_DATA");
            string root = TestContext.CurrentContext.TestDirectory;
            while (root != null && !File.Exists(Path.Combine(root, "OptiPaie.sln"))) root = Path.GetDirectoryName(root);
            _out = Environment.GetEnvironmentVariable("ADMIN_SHOTS_OUT") ?? Path.Combine(root ?? ".", "docs", "online-users", "img", "admin");
            Directory.CreateDirectory(_out);

            Mark("app ready");
            _server = new FaultHttpServer { Handler = Answer };
            // Without a session the client sends the publishable key: no token, nothing saved.
            var client = new SupabaseAdminClient(_server.BaseUrl, "stand-in");
            typeof(OptiPaie.Admin.App).GetProperty("Api").GetSetMethod(true).Invoke(null, new object[] { client });
        }

        private static void Mark(string s) => File.AppendAllText(Path.Combine(Path.GetTempPath(), "admin-harness-steps.txt"), DateTime.Now.ToString("HH:mm:ss.fff ") + s + Environment.NewLine);

        [OneTimeTearDown]
        public void Cleanup() => _server?.Dispose();

        private string File_(string name, string fallback)
        {
            string p = _data == null ? null : Path.Combine(_data, name);
            return p != null && File.Exists(p) ? File.ReadAllText(p) : fallback;
        }

        private static string Iso(int days) => DateTime.UtcNow.Date.AddDays(days).AddHours(22).AddMinutes(59).ToString("yyyy-MM-ddTHH:mm:ss+00:00");

        private FaultHttpServer.Reply Answer(string path, string body)
        {
            string json = "[]";
            if (path.Contains("/rpc/admin_online_subscriptions"))
                json = File_("subscriptions.json",
                    "[{\"license_id\":\"1\",\"license_key\":\"PAY-AAAA-BBBB-0001\",\"company_name\":\"SARL Exemple Nord\",\"seats\":2,\"expires_at\":\"" + Iso(9) + "\",\"enabled\":true,\"status\":\"soon\",\"members\":2,\"members_joined\":2,\"last_seen\":\"" + DateTime.UtcNow.AddMinutes(-4).ToString("o") + "\",\"storage_bytes\":812000,\"sold_keys\":1},"
                    + "{\"license_id\":\"2\",\"license_key\":\"PAY-AAAA-BBBB-0002\",\"company_name\":\"EURL Exemple Sud\",\"seats\":1,\"expires_at\":\"" + Iso(-4) + "\",\"enabled\":true,\"status\":\"expired\",\"members\":1,\"members_joined\":1,\"storage_bytes\":300000,\"sold_keys\":1},"
                    + "{\"license_id\":\"3\",\"license_key\":\"PAY-AAAA-BBBB-0003\",\"company_name\":\"SPA Exemple Est\",\"seats\":3,\"expires_at\":\"" + Iso(240) + "\",\"enabled\":true,\"status\":\"active\",\"members\":1,\"members_joined\":1,\"storage_bytes\":420000,\"sold_keys\":2}]");
            else if (path.Contains("/rpc/admin_online_usage"))
                json = File_("usage.json", "[{\"month\":\"2026-12-01\",\"calls\":4210,\"bytes_in\":9100000,\"online_bytes\":1900000,\"database_bytes\":9200000,\"workspaces\":3,\"members\":4,\"counted_since\":\"2026-12-01\"}]");
            else if (path.Contains("/rpc/admin_online_members"))
                json = File_("members.json", "[{\"place\":1,\"status\":\"active\",\"switched_on\":\"" + Iso(-30) + "\",\"last_seen\":\"" + DateTime.UtcNow.AddMinutes(-4).ToString("o") + "\",\"copy_bytes\":402000}]");
            else if (path.Contains("/rest/v1/audit_log") && path.Contains("in.("))
                json = File_("history.json", "[{\"action\":\"module.activate\",\"admin_email\":null,\"created_at\":\"" + Iso(-30) + "\",\"details\":{\"module\":\"online\",\"seats\":2,\"expires_at\":\"" + Iso(9) + "\"}},"
                    + "{\"action\":\"module_key.generate\",\"admin_email\":\"owner@example.test\",\"created_at\":\"" + Iso(-31) + "\",\"details\":{\"module\":\"online\",\"seats\":2,\"months\":12}}]");
            else if (path.Contains("/rest/v1/v_admin_overview"))
                json = File_("overview.json", "[{\"total_licenses\":823,\"active_licenses\":108,\"expired_licenses\":0,\"disabled_licenses\":0,\"active_devices\":107,\"new_this_month\":4}]");
            else if (path.Contains("/rest/v1/licenses"))
                json = File_("licenses.json", "[]");
            return new FaultHttpServer.Reply { Body = json };
        }

        private static void Pump(int ms = 0)
        {
            DateTime until = DateTime.UtcNow.AddMilliseconds(ms);
            do
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                if (ms > 0) Thread.Sleep(30);
            } while (DateTime.UtcNow < until);
        }

        private static void WaitLoaded(SectionViewModel vm)
        {
            Pump(100);
            for (int i = 0; i < 300 && vm.Busy; i++) Pump(20);
            Pump(200);
        }

        private Window Host(FrameworkElement view, object vm, int w = 1366, int h = 820)
        {
            view.DataContext = vm;
            var win = new Window
            {
                Content = view, Width = w, Height = h, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false, Background = (Brush)Application.Current.TryFindResource("Canvas") ?? Brushes.White
            };
            win.Show();
            return win;
        }

        private void Save(Window w, string name)
        {
            Pump(); w.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_out, name + ".png"), FileMode.Create)) enc.Save(fs);
        }

        [Test]
        public void Every_existing_section_still_loads()
        {
            var sections = new (string Name, FrameworkElement View, SectionViewModel Vm)[]
            {
                ("dashboard", new DashboardView(), new DashboardViewModel()),
                ("licenses", new LicensesView(), new LicensesViewModel()),
                ("devices", new DevicesView(), new DevicesViewModel()),
                ("updates", new UpdatesView(), new UpdatesViewModel()),
                ("reports", new ReportsView(), new ReportsViewModel()),
                ("audit", new AuditView(), new AuditViewModel()),
                ("devicereports", new DeviceReportsView(), new DeviceReportsViewModel()),
                ("subscriptions", new SubscriptionsView(), new SubscriptionsViewModel()),
            };
            foreach (var s in sections)
            {
                Mark("section " + s.Name);
                Window w = Host(s.View, s.Vm);
                Mark("shown " + s.Name);
                s.Vm.Load();
                Mark("loading " + s.Name);
                WaitLoaded(s.Vm);
                Mark("loaded " + s.Name);
                Assert.That(s.Vm.Busy, Is.False, s.Name + " finished loading");
                Save(w, "section-" + s.Name);
                w.Close();
            }
            Assert.That(_server.Count("/rpc/admin_online_subscriptions"), Is.GreaterThanOrEqualTo(2), "dashboard + subscriptions ask the server");
        }

        [Test]
        public void Online_subscriptions_screen_list_warnings_cost_customer_and_new_sale()
        {
            var vm = new SubscriptionsViewModel();
            Window w = Host(new SubscriptionsView(), vm);
            vm.Load();
            WaitLoaded(vm);
            Assert.That(vm.Items.Count, Is.GreaterThan(0), vm.Notice);
            Save(w, "subscriptions-list");

            OnlineSubscriptionRow first = vm.Items.First();
            vm.Focus(first.LicenseKey);
            Pump(800);
            Assert.That(vm.Selected, Is.SameAs(first));
            Save(w, "subscriptions-customer");

            vm.Search = first.Customer.Substring(0, Math.Min(4, first.Customer.Length));
            Pump(200);
            Assert.That(vm.Items, Does.Contain(first), "searchable by customer name");
            Save(w, "subscriptions-search");
            vm.Search = string.Empty;

            vm.NewCommand.Execute(null);
            Pump(200);
            Assert.That(vm.Selling, Is.True);
            Save(w, "subscriptions-new");
            w.Close();
        }

        [Test]
        public void Dashboard_shows_the_online_warnings()
        {
            var vm = new DashboardViewModel();
            Window w = Host(new DashboardView(), vm);
            vm.Load();
            WaitLoaded(vm);
            if (_data == null) Assert.That(vm.OnlineAlerts.Count, Is.EqualTo(2), "one line for the ending one, one for the ended one");
            Assert.That(Errors, Is.Empty, string.Join(Environment.NewLine, Errors));
            Save(w, "dashboard-warnings");
            TestContext.WriteLine(string.Join(" | ", vm.OnlineAlerts.Select(a => a.Text + " " + string.Join(", ", a.Customers.Select(c => c.Customer)))));
            w.Close();
        }
    }
}
