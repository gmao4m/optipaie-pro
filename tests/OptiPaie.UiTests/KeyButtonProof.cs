using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Data.Context;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Desktop.Views;
using OptiPaie.Services.Online;
using OptiPaie.Services.Licensing;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.55.0, the desktop admin's « Générer la clé » end to end ([Explicit], REAL server). The key the button made is
    /// entered for a TEST licence (KEYBTN_LICENCE = its json file, KEYBTN_KEY = the file holding the key), then the
    /// program's own office PC (OnlineHost, on a temporary database it creates itself) opens against the real server:
    /// it must read 2 places, take 2 online users, refuse a third, and its users screen must say « … sur 2 ».
    /// Output: docs/release-1.55.0/img/key-button-users-*.png.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class KeyButtonProof
    {
        private const string Functions = "https://bajiomgtkpdqyvgpigsc.supabase.co/functions/v1";
        private static readonly HttpClient Http = new HttpClient();

        [Test]
        public void The_key_from_the_desktop_admin_gives_two_places()
        {
            string licFile = Environment.GetEnvironmentVariable("KEYBTN_LICENCE"), keyFile = Environment.GetEnvironmentVariable("KEYBTN_KEY");
            if (string.IsNullOrEmpty(licFile) || string.IsNullOrEmpty(keyFile)) Assert.Ignore("KEYBTN_LICENCE and KEYBTN_KEY are needed.");
            JObject lic = JObject.Parse(File.ReadAllText(licFile));
            string licence = (string)lic["key"], device = (string)lic["host"], code = File.ReadAllText(keyFile).Trim();

            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

            string root = FindRepoRoot(), outDir = Path.Combine(root, "docs", "release-1.55.0", "img");
            string publishable = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(root, "src", "OptiPaie.Desktop", "App.config")), @"sb_publishable_[\w-]+").Value;

            // 1. The key is entered: the same request the program sends from « Utilisateurs » (activate-module).
            var req = new HttpRequestMessage(HttpMethod.Post, Functions + "/activate-module")
            {
                Content = new StringContent(JsonConvert.SerializeObject(new { productKey = "payroll", licenseKey = licence, deviceId = device, activationKey = code, appVersion = "1.55.0" }), Encoding.UTF8, "application/json")
            };
            req.Headers.TryAddWithoutValidation("apikey", publishable);
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + publishable);
            HttpResponseMessage resp = Http.SendAsync(req).Result;
            JObject o = JObject.Parse(resp.Content.ReadAsStringAsync().Result);
            o.Remove("token");
            TestContext.WriteLine("activate-module: " + (int)resp.StatusCode + " " + o.ToString(Formatting.None));
            Assert.That((int)resp.StatusCode, Is.EqualTo(200), "the key is accepted");

            string dir = Path.Combine(Path.GetTempPath(), "optipaie-keybtn-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            var config = new AppConfiguration(dir, "fr");
            try
            {
                AppServices s = CompositionRoot.Build(config);
                try { s.Trial.StartTrial(); } catch { }
                TranslationSource.Instance.Attach(s.Localization);
                long cid = s.Companies.Create(new Company { NameFr = "SARL Test Clé", NameAr = "شركة اختبار", Nif = "000000000000777" }).Value;
                s.CompanyContext.Reload();
                s.CompanyContext.Active = s.Companies.Get(cid);
                typeof(App).GetProperty("Services", BindingFlags.Public | BindingFlags.Static).SetValue(null, s);
                long nadia = s.Users.Create("nadia", "Nadia Belaid", "Test-Only-Pass-155", UserRole.Payroll, null).Value;
                long karim = s.Users.Create("karim", "Karim Ait", "Test-Only-Pass-155", UserRole.Hr, null).Value;
                long sofiane = s.Users.Create("sofiane", "Sofiane Ziani", "Test-Only-Pass-155", UserRole.ReadOnly, null).Value;

                // 2. The office PC of the program, against the REAL server, for the test licence.
                var factory = new SqliteConnectionFactory(config.DatabaseFilePath);
                OnlineHost host = s.OnlineHost = new OnlineHost(new OnlineServer(Functions + "/activate", publishable), factory, new UnitOfWorkFactory(factory), dir,
                    new DpapiLocalCipher(s.Logger), s.Logger, () => new { productKey = "payroll", licenseKey = licence, deviceId = device })
                { Backup = () => true, AdminName = () => "Direction" };
                try
                {
                    Assert.That(host.TurnOn(nadia).Wait(60000), "1st online user");
                    Assert.That(host.TurnOn(karim).Wait(60000), "2nd online user");
                    Assert.That(host.Seats, Is.EqualTo(2), "the number comes from the key");
                    DateTime algiersEnd = host.Until.Value.AddHours(1);
                    TestContext.WriteLine("seats " + host.Seats + ", until " + algiersEnd.ToString("dd/MM/yyyy HH:mm:ss") + " Algiers, users " + host.Users.Count);
                    Assert.That(algiersEnd.Date, Is.EqualTo(DateTime.UtcNow.AddHours(1).Date.AddMonths(12)), "for 12 months, to the day in Algiers");

                    string third = null;
                    try { host.TurnOn(sofiane).Wait(60000); }
                    catch (AggregateException ex) when (ex.InnerException is OnlineRefusedException r) { third = r.Code; }
                    TestContext.WriteLine("3rd online user: refused with " + third);
                    Assert.That(third, Is.EqualTo("too_many_users"), "a third is refused");
                    Assert.That(host.Users.Count, Is.EqualTo(2));

                    foreach (string lang in new[] { "fr", "ar" })
                    {
                        s.Localization.SetLanguage(lang);
                        ThemeManager.Apply(false);
                        TestContext.WriteLine(lang + ": " + OnlineUi.Seats(host));
                        Shot(Path.Combine(outDir, "key-button-users-" + lang + ".png"), new UsersWindow { DataContext = new UsersViewModel(s) }, s.Localization.IsRightToLeft);
                    }
                    s.Localization.SetLanguage("fr");
                    Assert.That(OnlineUi.Seats(host), Does.Contain("2 sur 2"));
                }
                finally { host.Dispose(); }
            }
            finally { System.Data.SQLite.SQLiteConnection.ClearAllPools(); }
        }

        private static void Shot(string file, Window w, bool rtl)
        {
            w.FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -10000; w.Top = -10000; w.ShowInTaskbar = false; w.ShowActivated = false; w.WindowState = WindowState.Normal;
            w.Show();
            Pump(); w.UpdateLayout(); Pump();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(w.ActualWidth), (int)Math.Ceiling(w.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            var back = new DrawingVisual();
            using (DrawingContext dc = back.RenderOpen()) dc.DrawRectangle(w.Background ?? Brushes.White, null, new Rect(0, 0, rtb.Width, rtb.Height));
            rtb.Render(back);
            rtb.Render(w);
            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = new FileStream(file, FileMode.Create)) enc.Save(fs);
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
