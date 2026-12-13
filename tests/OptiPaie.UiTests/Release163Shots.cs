using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Documents;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using QuestPDF.Drawing;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.63.0 render harness (NOT a pass/fail test - [Explicit]). On a TEMPORARY database it creates itself
    /// (never the live folder): the « Avec contrat · Sans contrat » switch in the employee form (new and existing),
    /// his card with both periods, the list pill, the « sans contrat » report, and the pay sheet next to a normal
    /// payslip - French and Arabic - to docs/release-1.63.0/img/.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release163Shots
    {
        private string _out;
        private bool _rtl;

        [Test]
        public void Render_FrAndAr()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            typeof(App).Assembly.GetType("OptiPaie.Desktop.Documents.PdfFonts")
                .GetMethod("Register", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-163-shots-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            _out = Path.Combine(FindRepoRoot(), "docs", "release-1.63.0", "img");
            Directory.CreateDirectory(_out);

            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
            try { s.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(s.Localization);
            long cid = s.Companies.Create(new Company { NameFr = "SARL Deux Sortes", NameAr = "شركة النوعين", Nif = "000000000000163", AddressFr = "Rue des Frères Bouadou, Bir Mourad Raïs, Alger" }).Value;
            s.CompanyContext.Reload();

            DateTime m1 = DateTime.Today.AddMonths(-2), m2 = DateTime.Today.AddMonths(-1);
            long avec = Hire(s, cid, "HADDAD", "Bilal", "حداد", "بلال", 50000m);
            long sans = Hire(s, cid, "BENALI", "Karim", "بن علي", "كريم", 50000m);
            long switched = Hire(s, cid, "MEZIANE", "Sofiane", "مزيان", "سفيان", 45000m);
            Assert.That(s.Employees.SetContractKind(sans, true, 2024, 1).IsSuccess);
            Assert.That(s.Employees.SetContractKind(switched, true, 2024, 1).IsSuccess);

            // Month 1 for everyone; then MEZIANE goes « avec contrat » from month 2.
            Assert.That(s.Batch.Run(cid, m1.Year, m1.Month).Succeeded, Is.EqualTo(3));
            Assert.That(s.Employees.SetContractKind(switched, false, m2.Year, m2.Month).IsSuccess);

            // Month 2: an advance and two absences for BENALI (and the same two absences for HADDAD).
            Assert.That(s.Loans.Save(new Loan { EmployeeId = sans, Type = LoanType.Advance, Principal = 10000m, MonthlyInstallment = 10000m, StartYear = m2.Year, StartMonth = m2.Month }).IsSuccess);
            var days = new List<AttendanceDayStatus>();
            foreach (long id in new[] { sans, avec })
            {
                DateTime d = new DateTime(m2.Year, m2.Month, 10); // clear of the 1st/5th public holidays
                int added = 0;
                while (added < 2) { if (d.DayOfWeek != DayOfWeek.Friday && d.DayOfWeek != DayOfWeek.Saturday) { days.Add(new AttendanceDayStatus(id, d, AttendanceStatus.Absent)); added++; } d = d.AddDays(1); }
            }
            s.Attendance.SetDayStatusBulk(days);
            Assert.That(s.Batch.Run(cid, m2.Year, m2.Month).Succeeded, Is.EqualTo(3));

            Company company = s.Companies.Get(cid);
            var fiche = new FicheService();
            foreach (string lang in new[] { "fr", "ar" })
            {
                s.Localization.SetLanguage(lang);
                ThemeManager.Apply(false);
                _rtl = s.Localization.IsRightToLeft;
                bool ar = lang == "ar";

                var fresh = new EmployeeEditViewModel(s, new Employee { CompanyId = cid, ContractType = ContractType.Cdi, HireDate = DateTime.Today, IsActive = true }, true);
                Shot("form-new-avec-" + lang, new EmployeeEditWindow { DataContext = fresh }, true);
                var freshSans = new EmployeeEditViewModel(s, new Employee { CompanyId = cid, ContractType = ContractType.Cdi, HireDate = DateTime.Today, IsActive = true }, true) { IsWithoutContract = true };
                Shot("form-new-sans-" + lang, new EmployeeEditWindow { DataContext = freshSans }, true);
                var change = new EmployeeEditViewModel(s, s.Employees.Get(avec), false) { IsWithoutContract = true };
                Shot("form-switch-" + lang, new EmployeeEditWindow { DataContext = change }, true);

                Shot("card-" + lang, new EmployeeProfileWindow { DataContext = new EmployeeProfileViewModel(s, switched, _ => { }) }, true);

                var list = new EmployeesViewModel(s);
                list.OnActivated();
                Host("list-" + lang, new EmployeesView { DataContext = list });

                var rep = new ReportsViewModel(s);
                rep.OnActivated();
                rep.SelectedYear = m2.Year;
                rep.SelectedMonth = m2.Month;
                rep.SelectedReport = rep.Reports.First(r => r.Key == "without_contract");
                Host("report-" + lang, new ReportsView { DataContext = rep });

                Page("paysheet-" + lang, fiche.FromPayslip(company, s.Employees.Get(sans), Slip(s, sans, m2), ar, m2.Year, m2.Month));

                // The owner's decisions on the documents: one card of settings, one sentence each.
                var settings = new SettingsViewModel(s);
                settings.OnActivated();
                Host("settings-" + lang, new SettingsView { DataContext = settings }, 2600);

                // The owner account offered (not forced) to an old installation with data and no account.
                Shot("owner-optional-" + lang, new OwnerSetupWindow { DataContext = new OwnerSetupViewModel(s) { Optional = true } });

                // His solde de tout compte, on the simple pay sheet.
                var settlement = new FinalSettlement { EmployeeName = "BENALI Karim", ExitDate = new DateTime(m2.Year, m2.Month, 20), RemainingDays = 6m, Amount = 11538.46m };
                var loansOut = new ExitLoanSettlement { Withheld = 3000m };
                loansOut.Lines.Add(new ExitLoanLine { LoanId = 1, Type = LoanType.Advance, Outstanding = 3000m, Withheld = 3000m });
                OptiPaie.Services.Documents.PaySheetModel exitSheet = OptiPaie.Services.Documents.PaySheetModel.ExitSettlement(settlement, s.Employees.Get(sans),
                    ar ? company.NameAr : company.NameFr, company.AddressFr, loansOut, new List<ExitEquipmentLine>(), ar);
                Document.Create(new OptiPaie.Services.Documents.PaySheetDocument(exitSheet).Compose)
                    .WithMetadata(new DocumentMetadata { RasterDpi = 110 })
                    .GenerateImages(i => Path.Combine(_out, "solde-sans-" + lang + (i == 0 ? "" : "-" + i) + ".png"));
                Page("payslip-avec-" + lang, fiche.FromPayslip(company, s.Employees.Get(avec), Slip(s, avec, m2), ar, m2.Year, m2.Month));
            }

            // The figures behind the pictures.
            var lines = new List<string>();
            foreach (long id in new[] { avec, sans, switched })
                foreach (DateTime m in new[] { m1, m2 })
                {
                    Payslip p = Slip(s, id, m);
                    lines.Add(s.Employees.Get(id).LastNameFr + " " + m.ToString("MM/yyyy") + " : sans contrat=" + p.WithoutContract + " brut=" + p.SalaireBrut.ToString("N2")
                        + " CNAS sal.=" + p.CnasEmployee.ToString("N2") + " CNAS empl.=" + p.CnasEmployer.ToString("N2") + " IRG=" + p.Irg.ToString("N2") + " net=" + p.NetSalaire.ToString("N2"));
                }
            File.WriteAllLines(Path.Combine(_out, "figures.txt"), lines);
            foreach (string l in lines) TestContext.Progress.WriteLine(l);
        }

        private static long Hire(AppServices s, long cid, string last, string first, string lastAr, string firstAr, decimal salary)
        {
            long id = s.Employees.Create(new Employee
            {
                CompanyId = cid, LastNameFr = last, FirstNameFr = first, LastNameAr = lastAr, FirstNameAr = firstAr, Poste = "Agent de chantier",
                Gender = Gender.Male, MaritalStatus = MaritalStatus.Single, PaymentMode = PaymentMode.Cash, ContractType = ContractType.Cdi,
                HireDate = new DateTime(2024, 1, 1), BaseSalary = salary, IsActive = true
            }).Value;
            s.Contracts.Activate(s.Contracts.CreateDraftFromEmployee(id).Value);
            return id;
        }

        private static Payslip Slip(AppServices s, long employeeId, DateTime month)
        {
            foreach (Payslip p in s.Archive.GetPayslipsByEmployee(employeeId).Where(x => x.Status == PayslipStatus.Active))
            {
                PayrollRun run = s.Archive.GetRun(p.RunId);
                if (run.PeriodYear == month.Year && run.PeriodMonth == month.Month) return s.Archive.GetPayslip(p.Id);
            }
            throw new InvalidOperationException("no payslip");
        }

        private void Page(string name, FichePaieModel m)
        {
            Document.Create(c => PayslipRender.ComposeOne(m, c))
                .WithMetadata(new DocumentMetadata { RasterDpi = 110 })
                .GenerateImages(i => Path.Combine(_out, name + (i == 0 ? "" : "-" + i) + ".png"));
        }

        private void Host(string name, FrameworkElement view, double height = 880)
        {
            const double width = 1360;
            var host = new Border
            {
                Background = (Brush)Application.Current.Resources["Canvas"],
                FlowDirection = _rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                Child = view
            };
            var win = new Window { Width = width + 2, Height = height + 20, Left = -10000, Top = -10000, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Content = host };
            win.Show();
            Pump(); win.UpdateLayout();
            host.Arrange(new Rect(0, 0, width, height)); host.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            Save(name, rtb);
            win.Close();
        }

        /// <summary>Shown off-screen and never activated.</summary>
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
            Save(name, rtb);
            w.Close();
        }

        private void Save(string name, BitmapSource bmp)
        {
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(bmp));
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
