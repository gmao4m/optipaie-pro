using System.Windows;
using OptiPaie.Admin.Api;
using OptiPaie.Admin.Views;

namespace OptiPaie.Admin
{
    public partial class App : Application
    {
        /// <summary>The shared Supabase client (authenticated after login).</summary>
        public static SupabaseAdminClient Api { get; private set; }

        protected override async void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            // 1.61.0: never start inside a test runner. A test that builds this Application and pumps the dispatcher
            // would otherwise run the real start-up, which reads (and on failure deletes) the owner's saved session.
            string process = System.Diagnostics.Process.GetCurrentProcess().ProcessName;
            if (process.StartsWith("testhost", System.StringComparison.OrdinalIgnoreCase)
                || process.StartsWith("nunit", System.StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            // 1.56.0: the offline code tool can run with NO server and no sign-in, straight from the command line.
            if (e.Args.Length > 0 && e.Args[0].StartsWith("--offline-", System.StringComparison.Ordinal))
            {
                Shutdown(Common.OfflineCommandLine.Run(e.Args));
                return;
            }

            // Force modern TLS so the owner login + REST calls to Supabase always negotiate
            // TLS 1.2+ (the .NET Framework default can fall back to 1.0/1.1, which Supabase
            // rejects, surfacing as a bogus connection failure).
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12; }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine("TLS 1.2 non activable: " + ex.Message); }
            try { System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls13; }
            catch (System.Exception ex) { System.Diagnostics.Trace.WriteLine("TLS 1.3 non activable: " + ex.Message); }

            Api = SupabaseAdminClient.FromConfig();

            // Sign-in-once: keep the process alive while we try to resume a saved session,
            // then open straight to the console (or the login screen if there is none / it expired).
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            bool restored = false;
            try { restored = await Api.TryRestoreSessionAsync(); } catch { restored = false; }

            if (restored)
            {
                var main = new Shell.MainWindow();
                MainWindow = main;
                main.Show();
            }
            else
            {
                new LoginWindow().Show();
            }

            ShutdownMode = ShutdownMode.OnLastWindowClose;
        }
    }
}
