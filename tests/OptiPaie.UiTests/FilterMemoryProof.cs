using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.73.0 part 4.4 — on a COPY of a company (FM_DB): for every list screen, set each filter to a non-default value, leave
    /// and come back (OnActivated / ReloadInPlace, as the menu does), and check the filters are still what the customer chose.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public class FilterMemoryProof
    {
        [Test]
        public void FiltersSurviveLeavingAndComingBack()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            string source = Path.GetFullPath(Environment.GetEnvironmentVariable("FM_DB") ?? throw new InconclusiveException("FM_DB"));
            if (source.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) Assert.Fail("never the live database");
            string work = Path.Combine(Path.GetTempPath(), "optipaie-fm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            File.Copy(source, Path.Combine(work, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(work, "fr"));
            TranslationSource.Instance.Attach(s.Localization);
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.CompanyContext.Active ?? s.Companies.GetAll().First();
            var log = new List<string>();
            int lost = 0, kept = 0;
            Assembly asm = typeof(App).Assembly;
            try
            {
                foreach (var (key, vmName, _) in UxShots.Screens)
                {
                    if (vmName == null || vmName == "PointageSettingsViewModel") continue;
                    object vm = UxShots.BuildVm(asm, vmName, s);
                    if (vm == null) continue;
                    Call(vm, "OnActivated"); Pump();
                    var chosen = new Dictionary<PropertyInfo, object>();
                    foreach (PropertyInfo p in Filters(vm))
                    {
                        object value = Pick(vm, p);
                        if (value == null) continue;
                        try { p.SetValue(vm, value); Pump(); chosen[p] = p.GetValue(vm); } catch (Exception) { }
                    }
                    if (chosen.Count == 0) { log.Add($"{key}: no filter"); continue; }
                    // 4.3: the strip counts the filters that narrow the list, and one click clears them all
                    if (vm.GetType().GetProperty("FilterBar")?.GetValue(vm) is OptiPaie.Desktop.Mvvm.FilterState bar)
                    {
                        int before = bar.Count;
                        var snapshot = chosen.ToDictionary(k => k.Key, k => k.Key.GetValue(vm));
                        bar.ClearCommand.Execute(null); Pump();
                        log.Add($"{key}: strip said « {(before == 0 ? "-" : before + " actif(s)")} », after « Effacer »: {bar.Count} active");
                        if (before == 0 || bar.Count != 0) lost++; else kept++;
                        foreach (var kv in snapshot) try { kv.Key.SetValue(vm, kv.Value); Pump(); } catch (Exception) { }
                    }
                    foreach (string back in new[] { "OnActivated", "ReloadInPlace" })
                    {
                        if (vm.GetType().GetMethod(back) == null) continue;
                        Call(vm, back); Pump();
                        foreach (var kv in chosen)
                        {
                            object now = kv.Key.GetValue(vm);
                            bool same = Same(now, kv.Value);
                            if (same) kept++; else lost++;
                            log.Add($"{key}.{kv.Key.Name} after {back}: {(same ? "kept" : "LOST")} ({Show(kv.Value)} → {Show(now)})");
                        }
                    }
                }
            }
            finally
            {
                string outDir = Environment.GetEnvironmentVariable("FM_OUT");
                if (!string.IsNullOrEmpty(outDir)) File.WriteAllLines(Path.Combine(outDir, "filter-memory.txt"), log.Concat(new[] { $"kept {kept}, lost {lost}" }));
                foreach (string l in log) TestContext.Progress.WriteLine(l);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(work, true); } catch (IOException) { }
            }
            Assert.That(lost, Is.EqualTo(0), "filters forgotten on return");
        }

        private static readonly string[] Skip = { "SelectedCompany", "SelectedTab", "SelectedBrush", "SelectedCatalogElement" };

        private static IEnumerable<PropertyInfo> Filters(object vm) =>
            vm.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
              .Where(p => p.CanRead && p.CanWrite && p.GetSetMethod() != null && !Skip.Contains(p.Name))
              .Where(p => (p.Name == "Search" || p.Name == "SearchText") && p.PropertyType == typeof(string)
                          || p.Name.EndsWith("Filter", StringComparison.Ordinal) || p.Name == "SelectedState" || p.Name == "SelectedDepartment"
                          || p.Name.StartsWith("SelectedStatus", StringComparison.Ordinal) || p.Name == "SelectedYear" || p.Name == "SelectedMonth");

        private static object Pick(object vm, PropertyInfo p)
        {
            if (p.PropertyType == typeof(string) && (p.Name == "Search" || p.Name == "SearchText")) return "a";
            object current = p.GetValue(vm);
            if (p.PropertyType == typeof(int) && p.Name == "SelectedYear") return (int)current - 1;
            if (p.PropertyType == typeof(int) && p.Name == "SelectedMonth") return (int)current == 1 ? 2 : (int)current - 1;
            // the options of the same type on the screen
            foreach (PropertyInfo list in vm.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!typeof(IEnumerable).IsAssignableFrom(list.PropertyType) || list.PropertyType == typeof(string)) continue;
                Type item = list.PropertyType.IsGenericType ? list.PropertyType.GetGenericArguments().FirstOrDefault() : null;
                if (item == null || !p.PropertyType.IsAssignableFrom(item)) continue;
                var options = ((IEnumerable)list.GetValue(vm))?.Cast<object>().ToList();
                if (options == null || options.Count < 2) continue;
                return options.FirstOrDefault(o => !Same(o, current)) ;
            }
            return null;
        }

        private static bool Same(object a, object b) => Equals(a, b) || (a != null && b != null && Show(a) == Show(b));
        private static string Show(object o)
        {
            if (o == null) return "∅";
            foreach (string n in new[] { "Label", "Name", "Title", "Text" })
            {
                var p = o.GetType().GetProperty(n);
                if (p != null && p.PropertyType == typeof(string)) return (string)p.GetValue(o);
            }
            return o.ToString();
        }

        private static void Call(object vm, string m)
        {
            try { vm.GetType().GetMethod(m, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null)?.Invoke(vm, null); }
            catch (TargetInvocationException) { }
        }

        private static void Pump()
        {
            var f = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => f.Continue = false));
            Dispatcher.PushFrame(f);
            Thread.Sleep(30);
        }
    }
}
