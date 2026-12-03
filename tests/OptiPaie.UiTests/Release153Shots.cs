using System;
using System.Collections.Generic;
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
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.53.0 render harness (NOT a pass/fail test - [Explicit]). Renders the windows this version changed,
    /// on a TEMPORARY database it creates itself (never the live folder), to docs/release-1.53.0/img/.
    /// SHOT153_FILE = the messy personnel file (.xlsx) shown in the import window.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release153Shots
    {
        private string _out;
        private bool _rtl;

        [Test]
        public void Render_ChangedWindows_FrAndAr()
        {
            string xlsx = Environment.GetEnvironmentVariable("SHOT153_FILE");
            Assert.That(File.Exists(xlsx), Is.True, "set SHOT153_FILE");
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-153-shots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _out = Path.Combine(FindRepoRoot(), "docs", "release-1.53.0", "img");
            Directory.CreateDirectory(_out);

            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            long cid = s.Companies.Create(new Company { NameFr = "SARL Premier Jour", NameAr = "شركة اليوم الأول", Nif = "000000000000153" }).Value;
            s.CompanyContext.Reload();

            long emp = s.Employees.Create(new Employee
            {
                CompanyId = cid, LastNameFr = "BENALI", FirstNameFr = "Karim", LastNameAr = "بن علي", FirstNameAr = "كريم", Poste = "Technicien", Category = "Maîtrise",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Married, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                HireDate = new DateTime(2020, 1, 1), BaseSalary = 48000m, IsActive = true
            }).Value;
            Assert.That(s.Contracts.CreateFromEmployee(emp, null, false).IsSuccess);
            long laptop = s.Assets.Save(new Asset { CompanyId = cid, Name = "Ordinateur portable", Category = AssetCategory.Laptop, Status = AssetStatus.Available, PurchaseValue = 85000m, SerialNumber = "SN-1" }).Value;
            long phone = s.Assets.Save(new Asset { CompanyId = cid, Name = "Téléphone", Category = AssetCategory.Phone, Status = AssetStatus.Available, PurchaseValue = 30000m }).Value;
            s.Assets.Assign(laptop, emp, new DateTime(2024, 3, 1), "Bon", null);
            s.Assets.Assign(phone, emp, new DateTime(2025, 1, 15), "Bon", null);
            long session = s.Training.Save(new TrainingSession { CompanyId = cid, Title = "Habilitation électrique", Provider = "INPED", Status = TrainingStatus.Completed, StartDate = new DateTime(2026, 3, 10), EndDate = new DateTime(2026, 3, 12), Cost = 100000m }).Value;
            s.Training.Enroll(session, emp);
            s.Training.SetExpiry(s.Training.GetParticipants(session).Single().ParticipantId, DateTime.Today.AddDays(20));
            long period = s.Performance.SavePeriod(new EvalPeriod { CompanyId = cid, Name = "Année 2026", Cadence = PeriodCadence.Yearly, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31) }).Value;
            long ev = s.Performance.CreateEvaluation(period, emp, null).Value;
            var d = s.Performance.GetEvaluationDetail(ev);
            d.Evaluation.Evaluator = "Mme Haddad";
            foreach (EvaluationScore x in d.Scores) { x.RawValue = x.ScoreType == ScoreType.Stars5 ? 4m : 80m; x.NormalizedScore = s.Performance.ComputeLineScore(x); }
            s.Performance.SaveEvaluation(d.Evaluation, d.Scores.ToList());
            s.Performance.CompleteEvaluation(ev);

            CompleteTraining(s, session);
            foreach (string lang in new[] { "fr", "ar" })
            {
                s.Localization.SetLanguage(lang);
                ThemeManager.Apply(false);
                _rtl = s.Localization.IsRightToLeft;
                Shot("import-" + lang, new EmployeeImportWindow { DataContext = new EmployeeImportViewModel(s, cid, xlsx, s.EmployeeImportExport.Read(xlsx)) });
                Shot("new-employee-cdd-" + lang, new EmployeeEditWindow { DataContext = new EmployeeEditViewModel(s, new Employee { CompanyId = cid, ContractType = ContractType.Cdd, HireDate = DateTime.Today, IsActive = true }, true) }, true);
                Shot("exit-" + lang, new ContractTerminateWindow { DataContext = new ContractTerminateViewModel(30, s.Assets.GetHeldByEmployee(emp)) });
                Shot("profile-" + lang, new EmployeeProfileWindow { DataContext = new EmployeeProfileViewModel(s, emp, _ => { }) }, true);
                Shot("prime-" + lang, new EvaluationPrimeWindow { DataContext = new EvaluationPrimeViewModel(s, cid, s.Performance.GetByEmployee(emp).First()) });
                Shot("training-" + lang, new TrainingParticipantsWindow { DataContext = new TrainingParticipantsViewModel(s, session, "Habilitation électrique", s.Employees.GetByCompany(cid, false)) });
            }
        }

        private static void CompleteTraining(AppServices s, long session)
        {
            var p = s.Training.GetParticipants(session).Single();
            s.Training.SetResult(p.ParticipantId, TrainingResult.Completed, null, null);
        }

        /// <summary>Shown off-screen and never activated; <paramref name="full"/> = scroll areas fully unrolled.</summary>
        private void Shot(string name, Window w, bool full = false)
        {
            w.FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false;
            if (full) w.Height = 1900;
            w.Show();
            Pump(); w.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(Path.Combine(_out, name + ".png"), FileMode.Create)) enc.Save(fs);
            w.Close();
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
