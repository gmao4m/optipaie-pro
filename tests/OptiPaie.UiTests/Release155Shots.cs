using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.Online;
using OptiPaie.Services.Licensing;
using QuestPDF.Fluent;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.55.0 render harness (NOT a pass/fail test - [Explicit]). The administrator's screens around the end of the online
    /// subscription, drawn by the real program on a TEMPORARY database it creates itself (never the live folder), against
    /// the local server logic (node, backend/scripts/online-dev-server.ts). Output: docs/release-1.55.0/img/.
    ///   1. the users screen: « Utilisateurs en ligne : 2 sur 3 · jusqu'au … »
    ///   2. the main screen 25 days before the end (the line), then 1 day before (the line stands out)
    ///   3. after the end, the server switched OFF as well: every section of the administrator, the users screen, a payslip
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release155Shots
    {
        private static readonly HttpClient Http = new HttpClient();
        private string _out, _url;
        private Process _node;

        [Test]
        public void Render_TheSubscriptionEnd_TheAdministratorLosesNothing()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

            string root = FindRepoRoot();
            _out = Path.Combine(root, "docs", "release-1.55.0", "img");
            Directory.CreateDirectory(_out);
            int port = 21000 + Process.GetCurrentProcess().Id % 8000;
            _node = Process.Start(new ProcessStartInfo("node", "\"" + Path.Combine(root, "backend", "scripts", "online-dev-server.ts") + "\" " + port) { UseShellExecute = false, CreateNoWindow = true });
            _url = "http://127.0.0.1:" + port + "/functions/v1";
            for (int i = 0; i < 50; i++) try { Control("{}"); break; } catch (Exception) { Thread.Sleep(100); }

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-155-shots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            try
            {
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL El Bahdja", NameAr = "شركة البهجة", Nif = "000000000000155" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

                // Some real work of the administrator, done BEFORE the end: employees and their payslips.
                long pid = 0, first = 0;
                foreach (var e in new[] { new { N = "BENALI", P = "Karim", S = 52000m }, new { N = "HADDAD", P = "Nassima", S = 61000m }, new { N = "MEZIANE", P = "Rachid", S = 45000m } })
                {
                    long id = s.Employees.Create(new Employee
                    {
                        CompanyId = cid, LastNameFr = e.N, FirstNameFr = e.P, Poste = "Agent", Category = "Exécution", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2022, 1, 1), BaseSalary = e.S, IsActive = true
                    }).Value;
                    long p = s.Payroll.Generate(new OptiPaie.Core.Dtos.PayrollGenerationRequest { CompanyId = cid, EmployeeId = id, Year = 2026, Month = 11 }).Value;
                    if (first == 0) { first = id; pid = p; }
                }
                long nadia = s.Users.Create("nadia", "Nadia Belaid", "Test-Only-Pass-155", UserRole.Payroll, null).Value;
                long karim = s.Users.Create("karim", "Karim Ait", "Test-Only-Pass-155", UserRole.Hr, null).Value;

                // The administrator's PC with the option on, against the local server logic.
                var factory = new SqliteConnectionFactory(config.DatabaseFilePath);
                OnlineHost host = s.OnlineHost = new OnlineHost(new OnlineServer(_url + "/activate", "k"), factory, new UnitOfWorkFactory(factory), dir,
                    new DpapiLocalCipher(s.Logger), s.Logger, () => new { productKey = "payroll", licenseKey = "PAY-TEST-TEST-TEST", deviceId = "PC-ADMIN" })
                { Backup = () => true, AdminName = () => "Direction" };
                Post("/activate-module", "{\"activationKey\":\"TEST-ONLINE-3-12\"}");
                Wait(() => host.TurnOn(nadia).Wait(10000));
                Wait(() => host.TurnOn(karim).Wait(10000));

                foreach (string lang in new[] { "fr", "ar" })
                {
                    s.Localization.SetLanguage(lang);
                    ThemeManager.Apply(false);
                    Shot("users-seats-" + lang, new UsersWindow { DataContext = new UsersViewModel(s) }, s.Localization.IsRightToLeft);
                }
                s.Localization.SetLanguage("fr");

                // 25 days before the end: one line with the date. 1 day before: the same line stands out.
                Control("{\"until\":\"" + DateTime.Today.AddDays(25).AddHours(23).ToUniversalTime().ToString("o") + "\"}");
                Refresh(host, () => OnlineUi.DaysLeft(host) == 25);
                Shell("main-25-days-before", s);
                Control("{\"until\":\"" + DateTime.Today.AddDays(1).AddHours(23).ToUniversalTime().ToString("o") + "\"}");
                Refresh(host, () => OnlineUi.DaysLeft(host) == 1);
                foreach (string lang in new[] { "fr", "ar" })
                {
                    s.Localization.SetLanguage(lang);
                    Shell("main-1-day-before-" + lang, s);
                }
                s.Localization.SetLanguage("fr");

                // The end. Then the server is switched off as well: the administrator works without any connection.
                Control("{\"until\":\"" + DateTime.UtcNow.AddMinutes(-1).ToString("o") + "\"}");
                Refresh(host, () => host.Problem == "subscription_ended");
                try { _node.Kill(); } catch (InvalidOperationException) { }
                Shell("main-after-end", s);
                Shot("users-after-end", new UsersWindow { DataContext = new UsersViewModel(s) }, false);

                // After the end, offline: he still saves (a new employee and his payslip) and every section opens with its data.
                long late = s.Employees.Create(new Employee
                {
                    CompanyId = cid, LastNameFr = "APRES-FIN", FirstNameFr = "Salim", Poste = "Agent", Category = "Exécution", Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                    PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2026, 12, 1), BaseSalary = 40000m, IsActive = true
                }).Value;
                Assert.That(s.Payroll.Generate(new OptiPaie.Core.Dtos.PayrollGenerationRequest { CompanyId = cid, EmployeeId = late, Year = 2026, Month = 12 }).IsSuccess, "a payslip after the end");
                var sections = new StringBuilder();
                var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false, Width = 1440, Height = 900, WindowState = WindowState.Normal };
                w.Show();
                var vm = (ShellViewModel)w.DataContext;
                foreach (NavItemViewModel n in vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav))
                {
                    n.Command.Execute(null);
                    Pump(); w.UpdateLayout(); Pump();
                    Save(w, "after-end-" + n.Key);
                    sections.AppendLine(n.Key + "\t" + n.Title + "\t" + (n.IsLocked ? "LOCKED" : "open"));
                }
                w.Close();
                File.WriteAllText(Path.Combine(_out, "after-end-sections.txt"), sections.ToString(), Encoding.UTF8);

                // Printing, offline, after the end: the payslip made before and the one made after.
                foreach (var x in new[] { new { Id = pid, Emp = first, M = 11, Name = "payslip-before-end" }, new { Id = s.Archive.GetPayslipsByEmployee(late).First().Id, Emp = late, M = 12, Name = "payslip-after-end" } })
                {
                    Payslip slip = s.Archive.GetPayslip(x.Id);
                    FichePaieModel m = new FicheService().FromPayslip(s.Companies.Get(cid), s.Employees.Get(x.Emp), slip, false, 2026, x.M);
                    Document.Create(c => new FichePaieDocument(m).Compose(c)).GenerateImages(i => Path.Combine(_out, x.Name + ".png"));
                }
                TestContext.WriteLine(sections.ToString());
                host.Dispose();
            }
            finally
            {
                try { if (!_node.HasExited) _node.Kill(); } catch (InvalidOperationException) { }
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
            }
        }

        private void Refresh(OnlineHost host, Func<bool> done)
        {
            host.Retry();
            for (int i = 0; i < 200 && !done(); i++) { Pump(); Thread.Sleep(100); }
            Assert.That(done(), Is.True, "the administrator's PC learnt it");
        }

        private static void Wait(Func<bool> t) => Assert.That(t(), Is.True);

        private string Control(string json) => Post("/control", json);

        private string Post(string path, string json)
        {
            HttpResponseMessage r = Http.PostAsync(_url + path, new StringContent(json, Encoding.UTF8, "application/json")).Result;
            return r.Content.ReadAsStringAsync().Result;
        }

        private void Shell(string name, AppServices s)
        {
            var w = new MainWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false, Width = 1440, Height = 900, WindowState = WindowState.Normal };
            w.FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            Save(w, name);
            w.Close();
        }

        private void Shot(string name, Window w, bool rtl)
        {
            w.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false; w.WindowState = WindowState.Normal;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            Save(w, name);
            w.Close();
        }

        private void Save(Window w, string name)
        {
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_out, name + ".png"), FileMode.Create)) enc.Save(fs);
        }

        private static void Pump()
        {
            for (int i = 0; i < 3; i++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }
        }

        private static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OptiPaie.sln"))) dir = dir.Parent;
            return dir?.FullName ?? TestContext.CurrentContext.TestDirectory;
        }
    }
}
