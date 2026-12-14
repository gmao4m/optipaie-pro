using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Shell;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using static OptiPaie.UiTests.Study3Timing;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// STUDY 3, part B ([Explicit]): the REAL main window on a COPY of the 50-employee study company, every
    /// sidebar section opened the way a click opens it, and the main dialogs - rendered to PNG in French and in
    /// Arabic at 1366x768 (the window as the customer sees it, sidebar included).
    ///   STUDY3_OUT = folder holding db-50\optipaie.db ; the PNGs go to STUDY3_OUT\screens\{fr,ar}\.
    /// Never the live data folder: the database is copied to a new temp folder first.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Study3Screens
    {
        [Test]
        public void Render_every_section_fr_and_ar()
        {
            string outDir = Environment.GetEnvironmentVariable("STUDY3_OUT");
            Assert.That(outDir, Is.Not.Null.And.Not.Contains("OptiPaie DZ"));
            if (Application.Current == null) { var app = new App(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown; typeof(App).GetMethod("InitializeComponent")?.Invoke(app, null); }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // the real program always has this on its screen thread (await ... ConfigureAwait(true) comes back to it)
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(System.Windows.Threading.Dispatcher.CurrentDispatcher));

            foreach (string lang in new[] { "fr", "ar" })
            {
                string shots = Path.Combine(outDir, "screens", lang);
                Directory.CreateDirectory(shots);
                string dir = Path.Combine(Path.GetTempPath(), "optipaie-s3screens-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(dir);
                File.Copy(Path.Combine(outDir, "db-50", "optipaie.db"), Path.Combine(dir, "optipaie.db"));
                AppServices s = CompositionRoot.Build(new AppConfiguration(dir, lang));
                try { s.Trial.StartTrial(); } catch { }
                OptiPaie.Desktop.Localization.TranslationSource.Instance.Attach(s.Localization); // what App startup does: labels in words, not keys
                s.Localization.SetLanguage(lang);
                long cid = s.Companies.GetAll().First().Id;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);

                var shell = new MainWindow();
                Place(shell);
                App.ApplyFlowDirection(shell);
                shell.Show();
                Pump();
                var vm = (ShellViewModel)shell.DataContext;
                var lines = new List<string>();
                int i = 0;
                foreach (NavItemViewModel item in vm.CoreNav.Concat(vm.ModuleNav).Concat(vm.BottomNav).Concat(vm.SettingsNav).ToList())
                {
                    i++;
                    try
                    {
                        item.Command.Execute(null);
                        Pump(() => !(Prop(vm.Current, "IsLoading") is bool b) || !b);
                        string file = $"{i:00}-{item.Key}.png";
                        Save(shell, Path.Combine(shots, file));
                        lines.Add($"{file}\t{item.Key}\t{item.Title}\t{vm.Current?.GetType().Name}");
                    }
                    catch (Exception ex) { lines.Add($"ERROR\t{item.Key}\t{item.Title}\t{ex.GetType().Name}: {ex.Message}"); }
                }

                List<Employee> roster = s.Employees.GetByCompany(cid, true).ToList();
                Employee someone = roster[roster.Count / 2];
                Dialog(lines, shots, "d01-employee-card", () => new EmployeeProfileWindow { DataContext = new EmployeeProfileViewModel(s, someone.Id, _ => { }) });
                Dialog(lines, shots, "d02-new-employee", () => new EmployeeEditWindow { DataContext = new EmployeeEditViewModel(s, new Employee { CompanyId = cid, IsActive = true }, true) });
                Dialog(lines, shots, "d03-whole-month-payroll", () => new BatchPayrollWindow { DataContext = new BatchPayrollViewModel(s) });
                Dialog(lines, shots, "d04-month-close", () => new MonthCloseWindow { DataContext = new MonthCloseViewModel(s, cid) });
                Dialog(lines, shots, "d05-users", () => new UsersWindow { DataContext = new UsersViewModel(s) });
                Dialog(lines, shots, "d06-new-leave", () => new LeaveEditWindow { DataContext = new LeaveEditViewModel(s, roster, null) });
                Dialog(lines, shots, "d07-new-advance-or-loan", () => new LoanEditWindow { DataContext = new LoanEditViewModel(s, roster, null) });
                Dialog(lines, shots, "d08-new-contract", () => new ContractEditWindow { DataContext = new ContractEditViewModel(s, roster, null) });
                Dialog(lines, shots, "d09-fingerprint-device", () => new TimeClockWindow { DataContext = new OptiPaie.Desktop.ViewModels.Attendance.TimeClockViewModel(s, s.TimeClock, cid) });
                File.WriteAllLines(Path.Combine(shots, "index.tsv"), lines);
                shell.Close();
                Pump();
            }
        }

        private static void Dialog(List<string> lines, string shots, string name, Func<Window> make)
        {
            try
            {
                Window w = make();
                Place(w);
                App.ApplyFlowDirection(w);
                w.Show();
                Pump();
                Save(w, Path.Combine(shots, name + ".png"));
                lines.Add($"{name}.png\t{name}\t\t{w.GetType().Name}");
                w.Close();
                Pump();
            }
            catch (Exception ex) { lines.Add($"ERROR\t{name}\t\t{ex.GetType().Name}: {ex.Message}"); }
        }

        private static void Save(Window w, string path)
        {
            var root = (FrameworkElement)w.Content;
            double width = root.ActualWidth > 0 ? root.ActualWidth : 1366, height = root.ActualHeight > 0 ? root.ActualHeight : 768;
            var rtb = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
            var dv = new DrawingVisual();
            using (DrawingContext dc = dv.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, width, height));
            }
            rtb.Render(dv);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream f = File.Create(path)) enc.Save(f);
        }
    }
}
