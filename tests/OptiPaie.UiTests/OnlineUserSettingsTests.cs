using System;
using System.IO;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Licensing;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels;
using OptiPaie.Services.Online;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.68.0: on an online user's PC, « Paramètres » showed « Ce module n'a pas pu charger toutes ses données »
    /// (NullReferenceException in SettingsViewModel.RefreshLicense): the online PC's access check had no trial part.
    /// On a TEMPORARY data folder; no App instance is created.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA)]
    public sealed class OnlineUserSettingsTests
    {
        [Test]
        public void TheOnlinePcsAccessCheck_HasEveryPart()
        {
            AccessEvaluation a = new OnlineLicence(new MemberFile()).Evaluate();
            Assert.That(a.State, Is.EqualTo(AccessState.Licensed));
            Assert.That(a.License, Is.Not.Null);
            Assert.That(a.Trial, Is.Not.Null, "a missing trial part crashed Paramètres on the online user's PC");
        }

        [Test]
        public void Parametres_OnTheOnlineUsersPc_ShowsTheLicenceCard_WithoutError()
        {
            string dir = Path.Combine(Path.GetTempPath(), "optipaie-online-settings-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
                TranslationSource.Instance.Attach(s.Localization);
                // The online user's PC: its access check is the OnlineLicence (as CompositionRoot wires it for a joined PC).
                typeof(AppServices).GetField("<Access>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(s, new OnlineLicence(new MemberFile()));

                var vm = new SettingsViewModel(s);
                MethodInfo refresh = typeof(SettingsViewModel).GetMethod("RefreshLicense", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.DoesNotThrow(() => refresh.Invoke(vm, null));
                Assert.That(vm.AccessStateText, Is.Not.Null.And.Not.Empty);
                Assert.That(vm.LicenseTypeText, Is.EqualTo("—"));
            }
            finally
            {
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
