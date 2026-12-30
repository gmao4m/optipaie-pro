using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Security;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels.Attendance;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.TimeClock;
using OptiPaie.Tests;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.71.0 P1 — the buttons a customer with a linked device sees when the device window opens (real window, temporary
    /// database, the ZKTeco simulator). Counted the same way on the 1.70.0 window (before) and the 1.71.0 one (after).
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release171Buttons
    {
        [Test]
        public void DeviceWindow_ButtonsVisibleOnFirstOpen()
        {
            EnsureApp();
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-171btn-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");
            AppServices s = CompositionRoot.Build(config);
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage("fr");
            long cid = s.Companies.Create(new Company { NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس", Nif = "000000000000172" }).Value;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
            var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
            using (IUnitOfWork uow = uowf.Create())
            {
                uow.BeginTransaction();
                for (int i = 0; i < 12; i++)
                    uow.Employees.Insert(new Employee
                    {
                        CompanyId = cid, LastNameFr = "NOM" + (char)('A' + i), FirstNameFr = "Prenom" + (char)('A' + i), Gender = Gender.Male, MaritalStatus = MaritalStatus.Single,
                        PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi, HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true
                    });
                uow.Commit();
            }
            var svc = new TimeClockService(uowf, null, null, AccessContext.Unrestricted)
            {
                SearchOnlyKnown = true, AnswerTimeoutMs = 9000, VariantBudgetMs = 20000, HardLimitReadMs = 60000, HardLimitProbeMs = 15000,
                ReportStore = new DeviceReportStore(Path.Combine(dir, "device-reports"))
            };
            s.TimeClock = svc;
            using (var sim = new ZkSimulator { Model = "K40/ID", Serial = "A8N5201660229" })
            {
                for (int u = 0; u < 16; u++) sim.AddUser((11 + u).ToString(CultureInfo.InvariantCulture), "U" + u);
                for (DateTime d = new DateTime(2026, 12, 1); d <= new DateTime(2026, 12, 29); d = d.AddDays(1))
                    for (int u = 0; u < 16; u++) sim.AddPunch((11 + u).ToString(CultureInfo.InvariantCulture), d.AddHours(7).AddMinutes(30 + u));
                var link = new TimeClockViewModel(s, svc, cid) { TypedAddress = "127.0.0.1", TypedPort = sim.Port.ToString(CultureInfo.InvariantCulture) };
                link.ShowAddressCommand.Execute(null);
                link.ProbeCommand.Execute(null);
                WaitFor(() => !link.Busy && link.Found.Count == 1, 30000);
                link.LinkCommand.Execute(link.Found[0]);
                WaitFor(() => !link.Busy && link.HasResult, 90000);
                link.Cancel();

                // First open of the window on a linked device, exactly as the attendance screen opens it.
                var vm = new TimeClockViewModel(s, svc, cid);
                var w = new TimeClockWindow { DataContext = vm, Height = 900 };
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
                w.Show();
                vm.Start();
                WaitFor(() => !vm.Pulling && vm.HasResult, 90000);
                Pump(); w.UpdateLayout(); Pump();
                List<Button> visible = Descendants(w).OfType<Button>().Where(b => b.IsVisible).ToList();
                string list = string.Join(" | ", visible.Select(b => (b.Content as string ?? b.Content?.ToString() ?? "").Replace("\n", " ")));
                TestContext.WriteLine("BUTTONS VISIBLE ON FIRST OPEN: " + visible.Count);
                TestContext.WriteLine(list);
                File.WriteAllText(Path.Combine(Environment.GetEnvironmentVariable("PROOF_IMG") ?? dir, "buttons-" + (Environment.GetEnvironmentVariable("PROOF_TAG") ?? "now") + ".txt"),
                    visible.Count + Environment.NewLine + list.Replace(" | ", Environment.NewLine));
                w.Close();
                vm.Cancel();
            }
        }

        internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                DependencyObject c = VisualTreeHelper.GetChild(root, i);
                yield return c;
                foreach (DependencyObject d in Descendants(c)) yield return d;
            }
        }

        private static void WaitFor(Func<bool> done, int ms)
        {
            var sw = Stopwatch.StartNew();
            while (!done())
            {
                if (sw.ElapsedMilliseconds > ms) Assert.Fail("timed out");
                Pump();
                Thread.Sleep(20);
            }
        }

        private static void EnsureApp()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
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
    }
}
