using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Localization;
using OptiPaie.Desktop.ViewModels.Attendance;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// 1.73.0 part 3 — on a COPY of a 300-employee company (ATT_DB = its optipaie.db, never the live one): every filter of
    /// the month table really filters, and the figures at the top are recomputed from the database independently.
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public class Release173AttendanceProof
    {
        private static HashSet<long> AllIds;
        [Test]
        public void FiltersFilter_AndFiguresAddUp()
        {
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            string source = Path.GetFullPath(Environment.GetEnvironmentVariable("ATT_DB") ?? throw new InconclusiveException("ATT_DB not set"));
            if (source.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) Assert.Fail("never the live database");
            string work = Path.Combine(Path.GetTempPath(), "optipaie-att173-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            File.Copy(source, Path.Combine(work, "optipaie.db"));
            AppServices s = CompositionRoot.Build(new AppConfiguration(work, "fr"));
            TranslationSource.Instance.Attach(s.Localization);
            s.CompanyContext.Reload();
            Company c = s.CompanyContext.Active ?? s.Companies.GetAll().First();
            s.CompanyContext.Active = c;
            var log = new List<string>();
            try
            {
                var vm = new AttendanceMatrixViewModel(s);
                vm.OnActivated();
                vm.SelectedYear = 2026; vm.SelectedMonth = 11;
                int all = vm.Rows.Count;
                AllIds = new HashSet<long>(vm.Rows.Select(x => x.EmployeeId));
                log.Add($"November 2026: {all} rows, figures presence {vm.KpiAttendance}, absence {vm.KpiAbsence}, late {vm.KpiLate}");
                Assert.That(all, Is.GreaterThan(100));

                // 1. search
                string probe = vm.Rows[5].Name.Split(' ')[0];
                vm.Search = probe;
                int hits = vm.Rows.Count;
                Assert.That(hits, Is.GreaterThan(0).And.LessThan(all), "search « " + probe + " » narrows");
                Assert.That(vm.Rows.All(r => r.Name.IndexOf(probe, StringComparison.OrdinalIgnoreCase) >= 0 || (r.Number ?? "").Contains(probe)));
                log.Add($"search « {probe} »: {all} → {hits} rows, every row matches; figures follow: presence {vm.KpiAttendance}");
                vm.Search = string.Empty;
                Assert.That(vm.Rows.Count, Is.EqualTo(all), "cleared");

                // 2. each status filter
                foreach (StatusFilterOption o in vm.StatusFilters.ToList())
                {
                    vm.SelectedStatusFilter = o;
                    int n = vm.Rows.Count;
                    if (o.Status.HasValue)
                    {
                        Assert.That(vm.Rows.All(r => r.Cells.Any(x => x.Status == o.Status)), "« " + o.Label + " »: every row has such a day");
                        var shownIds = new HashSet<long>(vm.Rows.Select(x => x.EmployeeId));
                        var allIds = AllIds;
                        int expected = s.Attendance.GetCompanyMonth(c.Id, 2026, 11).Where(a => a.Status == o.Status && allIds.Contains(a.EmployeeId)).Select(a => a.EmployeeId).Distinct().Count();
                        Assert.That(n, Is.EqualTo(expected), "« " + o.Label + " »: as many rows as employees with such a day");
                        log.Add($"filter « {o.Label} »: {n} rows (employees with such a day in the database: {expected})");
                    }
                    else { Assert.That(n, Is.EqualTo(all)); log.Add($"filter « {o.Label} »: {n} rows"); }
                }
                vm.SelectedStatusFilter = vm.StatusFilters.First(o => o.Status == null);

                // 3. department
                string dep = vm.Departments.Skip(1).FirstOrDefault();
                if (dep != null)
                {
                    vm.SelectedDepartment = dep;
                    int d = vm.Rows.Count;
                    int inDb = s.Employees.GetByCompany(c.Id, true).Count(e => string.Equals(e.Department, dep, StringComparison.OrdinalIgnoreCase));
                    log.Add($"department « {dep} »: {d} rows (database: {inDb} employees of that department, some may have left before the month)");
                    Assert.That(d, Is.GreaterThan(0).And.LessThan(all));
                    vm.SelectedDepartment = vm.Departments.First();
                }

                // 4. the figures, recomputed from the database on their own
                IReadOnlyList<AttendanceRecord> recs = s.Attendance.GetCompanyMonth(c.Id, 2026, 11);
                var byKey = recs.Where(r => !r.IsDeleted).GroupBy(r => (r.EmployeeId, r.WorkDate.Date)).ToDictionary(g => g.Key, g => g.First().Status);
                int present = 0, absent = 0, late = 0, possible = 0;
                foreach (var row in vm.Rows)
                    foreach (var cell in row.Cells)
                    {
                        bool employed = cell.Date >= row.HireDate.Date && (!row.ExitDate.HasValue || cell.Date <= row.ExitDate.Value.Date);
                        if (cell.IsWeekend || !employed) continue;
                        possible++;
                        if (!byKey.TryGetValue((row.EmployeeId, cell.Date.Date), out AttendanceStatus st)) continue;
                        if (st == AttendanceStatus.Present || st == AttendanceStatus.Late || st == AttendanceStatus.Mission) present++;
                        if (st == AttendanceStatus.Late) late++;
                        if (st == AttendanceStatus.Absent) absent++;
                    }
                string P(int a, int b) => b <= 0 ? "0 %" : Math.Round(a * 100m / b, 1).ToString("0.#", CultureInfo.GetCultureInfo("fr-FR")) + " %";
                log.Add($"recomputed from the database: presence {present}/{possible} = {P(present, possible)}, absence {absent}/{possible} = {P(absent, possible)}, late {late}/{possible} = {P(late, possible)}");
                Assert.That(vm.KpiAttendance, Is.EqualTo(P(present, possible)));
                Assert.That(vm.KpiAbsence, Is.EqualTo(P(absent, possible)));
                Assert.That(vm.KpiLate, Is.EqualTo(P(late, possible)));
                log.Add("screen figures = recomputed figures: yes");
            }
            finally
            {
                string outDir = Environment.GetEnvironmentVariable("ATT_OUT");
                if (!string.IsNullOrEmpty(outDir)) File.WriteAllLines(Path.Combine(outDir, "attendance-filters-figures.txt"), log);
                foreach (string l in log) TestContext.Progress.WriteLine(l);
                System.Data.SQLite.SQLiteConnection.ClearAllPools();
                try { Directory.Delete(work, true); } catch (IOException) { }
            }
        }
    }
}
