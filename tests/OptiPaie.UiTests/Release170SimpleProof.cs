using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NUnit.Framework;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.70.0 phase 3 — pictures of every screen of a TEMPORARY 10-employee company (never the live folder), taken
    /// while the screen walker shows them, to look at the « Options avancées » and plain-word changes. Images go to PROOF_IMG.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Release170SimpleProof
    {
        [Test]
        public void Pictures_of_every_screen()
        {
            string img = Environment.GetEnvironmentVariable("PROOF_IMG") ?? Path.Combine(Path.GetTempPath(), "optipaie-170-simple");
            Directory.CreateDirectory(img);
            string root = Path.Combine(Path.GetTempPath(), "optipaie-170s-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                Study3Companies.BuildCompany(root, 10);
                string db = Path.Combine(root, "db-10", "optipaie.db");
                foreach (string lang in new[] { "fr", "ar" })
                    ScreenAudit.Walk(db, lang, (name, w) =>
                    {
                        try
                        {
                            w.UpdateLayout();
                            var el = (FrameworkElement)(w.Content ?? w);
                            int wd = (int)Math.Max(200, el.ActualWidth), ht = (int)Math.Max(200, el.ActualHeight);
                            var rtb = new RenderTargetBitmap(wd, ht, 96, 96, PixelFormats.Pbgra32);
                            rtb.Render(el);
                            var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                            string safe = string.Concat(name.Split(Path.GetInvalidFileNameChars()));
                            using (var fs = File.Create(Path.Combine(img, lang + "-" + safe + ".png"))) enc.Save(fs);
                        }
                        catch (Exception ex) { TestContext.Progress.WriteLine(name + ": " + ex.Message); }
                    });
            }
            finally
            {
                try { System.Data.SQLite.SQLiteConnection.ClearAllPools(); Directory.Delete(root, true); } catch { }
            }
        }
    }
}
