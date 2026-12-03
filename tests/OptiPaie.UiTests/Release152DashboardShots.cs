using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.52.0 render harness (NOT a pass/fail test - [Explicit]). Renders the real DashboardView over a
    /// SANDBOX data folder given in DASH152_DATA (refuses the live folder) to docs/release-1.52.0/img/:
    /// the month selector, the month-labelled payroll figures and the « what needs a look » lines.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release152DashboardShots
    {
        private const double Width = 1360;
        private const double Scale = 1.25;

        [Test]
        public void Render_MainScreen_FrAndAr()
        {
            string data = Environment.GetEnvironmentVariable("DASH152_DATA");
            Assert.That(string.IsNullOrWhiteSpace(data), Is.False, "set DASH152_DATA to a sandbox copy");
            Assert.That(data.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase), Is.LessThan(0), "never the live folder");

            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            AppServices services = CompositionRoot.Build(new AppConfiguration(data, "fr"));
            try { services.Trial.StartTrial(); } catch { }
            TranslationSource.Instance.Attach(services.Localization);
            services.CompanyContext.Reload();

            string outDir = Path.Combine(FindRepoRoot(), "docs", "release-1.52.0", "img");
            Directory.CreateDirectory(outDir);
            foreach (string lang in new[] { "fr", "ar" })
            {
                services.Localization.SetLanguage(lang);
                ThemeManager.Apply(false);
                var vm = new DashboardViewModel(services, _ => { });
                vm.LoadSynchronouslyForRender();
                var view = new DashboardView { DataContext = vm };
                var host = new Border
                {
                    Background = (Brush)Application.Current.Resources["Canvas"],
                    FlowDirection = services.Localization.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                    Child = view
                };
                double h = 600;
                for (int pass = 0; pass < 2; pass++)
                {
                    host.Measure(new Size(Width, double.PositiveInfinity));
                    h = Math.Max(600, host.DesiredSize.Height);
                    host.Arrange(new Rect(0, 0, Width, h));
                    host.UpdateLayout();
                }
                var rtb = new RenderTargetBitmap((int)(Width * Scale), (int)(h * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
                rtb.Render(host);
                string file = Path.Combine(outDir, "main-screen-" + lang + ".png");
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = new FileStream(file, FileMode.Create)) enc.Save(fs);
                TestContext.WriteLine("Wrote " + file + " - pulse lines: " + vm.Pulse.Count + ", month: " + vm.MasseCaption);
                foreach (PulseLine p in vm.Pulse) TestContext.WriteLine("  PULSE " + p.Text + " -> " + p.ModuleKey);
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
