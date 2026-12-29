using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Security;
using OptiPaie.Core.TimeClock;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.ViewModels.Attendance;
using OptiPaie.Desktop.ViewModels.Performance;
using OptiPaie.Desktop.Documents;
using OptiPaie.Core.Dtos;
using QuestPDF.Fluent;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.TimeClock;
using OptiPaie.Tests;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.70.0 — « Évaluer », through the REAL screen, on a TEMPORARY database (never the live folder): the ready-made
    /// criteria, the team marked 1-5 on one screen, the answer, the promotion list, and the printed sheet (rendered
    /// to a picture, never opened). Images go to PROOF_IMG.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release170EvalProof
    {
        private static readonly string[][] Staff =
        {
            new[] { "BENALI", "Karim", "Production" }, new[] { "HAMIDI", "Samira", "Production" }, new[] { "MEZIANE", "Nabil", "Production" },
            new[] { "BOUDIAF", "Yacine", "Production" }, new[] { "CHERIF", "Amina", "Commercial" }, new[] { "KACI", "Mourad", "Commercial" },
            new[] { "SAIDI", "Lynda", "Commercial" }, new[] { "TOUATI", "Riad", "Logistique" }
        };

        private string _img;

        [Test]
        public void Evaluate_TheTeam_AndGetAnAnswer()
        {
            EnsureApp();
            _img = Environment.GetEnvironmentVariable("PROOF_IMG") ?? Path.Combine(Path.GetTempPath(), "optipaie-170-eval");
            Directory.CreateDirectory(_img);
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-170e-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            Assert.That(config.DatabaseFilePath, Does.Not.Contain("OptiPaie DZ"), "never the live folder");

            AppServices s = CompositionRoot.Build(config);
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            s.Localization.SetLanguage("fr");
            long cid = s.Companies.Create(new Company { NameFr = "SARL Atlas Industrie", NameAr = "شركة أطلس", Nif = "000000000000171" }).Value;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

            var uowf = new UnitOfWorkFactory(new SqliteConnectionFactory(config.DatabaseFilePath));
            var ids = new List<long>();
            using (IUnitOfWork uow = uowf.Create())
            {
                uow.BeginTransaction();
                foreach (string[] n in Staff)
                    ids.Add(uow.Employees.Insert(new Employee
                    {
                        CompanyId = cid, LastNameFr = n[0], FirstNameFr = n[1], Department = n[2], Poste = n[2] == "Production" ? "Opérateur" : n[2] == "Commercial" ? "Commercial" : "Magasinier",
                        Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                        HireDate = new DateTime(2020, 1, 1), BaseSalary = 47350m, IsActive = true
                    }));
                uow.Commit();
            }

            // Last quarter was already marked (so « since last time » has something to say).
            long q3 = s.Performance.EnsurePeriod(cid, "T3 2026", PeriodCadence.Monthly, new DateTime(2026, 7, 1), new DateTime(2026, 9, 30)).Value;
            int[][] before = { new[] { 4, 4, 3, 4, 4, 3, 4 }, new[] { 5, 5, 4, 5, 5, 4, 5 }, new[] { 3, 3, 3, 3, 3, 2, 3 }, new[] { 4, 3, 4, 4, 3, 3, 4 },
                               new[] { 4, 5, 4, 4, 5, 5, 4 }, new[] { 3, 4, 3, 3, 4, 3, 3 }, new[] { 5, 4, 5, 5, 4, 4, 5 }, new[] { 2, 3, 3, 2, 3, 2, 3 } };
            for (int i = 0; i < ids.Count; i++) Assert.That(s.Performance.SaveQuickMarks(q3, ids[i], before[i].Select(x => (int?)x).ToList(), null).IsSuccess, Is.True);

            var root = new PerformanceViewModel(s);
            root.OnActivated();
            QuickEvaluationViewModel vm = root.Quick;
            Assert.That(vm.SelectedPeriod.Name, Is.EqualTo("T4 2026"));
            Assert.That(vm.Criteria.Count, Is.EqualTo(7));

            // 1. The criteria, ready-made.
            vm.EditCriteriaCommand.Execute(null);
            Shot(root, "11-criteria-ready-fr", s);
            vm.CancelCriteriaCommand.Execute(null);

            // 2. The team marked on one screen (this quarter).
            int[][] now = { new[] { 5, 4, 4, 5, 4, 4, 5 }, new[] { 4, 3, 3, 4, 3, 3, 3 }, new[] { 3, 3, 4, 3, 3, 3, 3 }, new[] { 4, 4, 4, 4, 4, 3, 4 },
                            new[] { 5, 5, 5, 4, 5, 5, 5 }, new[] { 3, 4, 3, 4, 4, 3, 3 }, new[] { 4, 5, 4, 5, 5, 4, 5 }, new[] { 3, 3, 3, 3, 3, 3 } };
            foreach (QuickRowViewModel r in vm.Rows)
            {
                int[] m = now[ids.IndexOf(r.Row.EmployeeId)];
                for (int c = 0; c < r.Marks.Count && c < m.Length; c++) r.Marks[c].Choice = MarkCell.Choices.First(x => x.Value == m[c]);
            }
            Shot(root, "12-team-marked-fr", s);
            vm.SaveCommand.Execute(null);
            TestContext.WriteLine(vm.Message);
            vm.SelectCommand.Execute(vm.Rows.First(r => r.Name.StartsWith("BENALI", StringComparison.Ordinal)));
            TestContext.WriteLine(vm.ResultTotal + " | " + vm.ResultVerdict + " | " + vm.ResultRank + " | " + vm.ResultChange);
            Assert.That(vm.ResultRank, Does.Contain("sur 7"), "TOUATI is not finished (6 marks of 7)");
            QuickRowViewModel cand = vm.Candidates.First(c => c.Name.StartsWith("CHERIF", StringComparison.Ordinal));
            cand.PostAvailable = true; cand.Aptitude = true;
            Shot(root, "13-result-and-decisions-fr", s);
            vm.SelectedDepartment = "Logistique"; // one line, so the promotion list shows whole in the picture
            vm.SelectCommand.Execute(null);
            Shot(root, "16-promotion-candidates-fr", s);
            vm.SelectedDepartment = vm.Departments[0];

            // 3. The printed sheet, as a picture (the PDF is never opened).
            QuickRow benali = s.Performance.GetQuickBoard(vm.SelectedPeriod.Id.Value).Rows.First(r => r.EmployeeId == ids[0]);
            var sheet = new QuickEvaluationSheetDocument(vm.BuildSheet(benali));
            Document.Create(sheet.Compose).GenerateImages(i => Path.Combine(_img, "15-sheet-fr-" + i + ".png"));

            // 4. Arabic.
            s.Localization.SetLanguage("ar");
            var rootAr = new PerformanceViewModel(s);
            rootAr.OnActivated();
            rootAr.Quick.SelectCommand.Execute(rootAr.Quick.Rows.First(r => r.Name.StartsWith("CHERIF", StringComparison.Ordinal)));
            Shot(rootAr, "14-result-and-decisions-ar", s);
            s.Localization.SetLanguage("fr");
        }

        private void Shot(PerformanceViewModel vm, string name, AppServices s)
        {
            var w = new Window
            {
                Content = new PerformanceView { DataContext = vm }, Width = 1366, Height = 1500, Background = Brushes.White,
                FlowDirection = s.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000, ShowInTaskbar = false, ShowActivated = false
            };
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            Shot(w, name);
            w.Content = null;
            w.Close();
        }

        private void Shot(Window w, string name)
        {
            Pump(); w.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_img, name + ".png"), FileMode.Create)) enc.Save(fs);
            TestContext.WriteLine("image " + name + ".png");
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
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts").GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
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
