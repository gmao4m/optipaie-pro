using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using NUnit.Framework;
using OptiPaie.Common.Configuration;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Desktop;
using OptiPaie.Desktop.Composition;

namespace OptiPaie.UiTests
{
    /// <summary>
    /// Study 3 (speed) - builds a company that has been USED for a year, through the program's own services, in a
    /// folder given by STUDY3_OUT (never the live folder). [Explicit]: run on demand only.
    ///   STUDY3_OUT=&lt;folder&gt; STUDY3_N=50 dotnet test ... --filter FullyQualifiedName~Study3Companies
    /// What a year of use means here (December 2025 to November 2026 paid, December 2026 under way):
    ///   - N employees hired between 2015 and 2025 (15 % CDD), 6 departments, salaries 24 000 to 180 000,
    ///     paid by bank, CCP (RIB 007...), cash or cheque; ~4 % leave the company during the year;
    ///   - attendance written for EVERY working day of every month (present, plus ~3 % absences, late arrivals,
    ///     half days, a few hours of overtime), the current month up to today;
    ///   - one annual leave per employee (5 to 12 working days), sick leave for ~20 %, all approved;
    ///   - advances every month for ~15 % of the staff, loans over 4 to 10 months for ~10 %;
    ///   - the payroll run of each of the 12 months; contracts created and activated at hire;
    ///   - work and salary certificates, equipment assigned, 6 trainings, one evaluation period.
    /// Deterministic: the same N gives the same company (fixed random seed).
    /// </summary>
    [TestFixture, Apartment(ApartmentState.STA), Explicit]
    public sealed class Study3Companies
    {
        private static readonly string[] LastFr = { "BENALI", "HADDAD", "MEZIANE", "BOUDIAF", "CHERIF", "SAIDI", "LARBI", "TOUMI", "REBAI", "AIT AHMED", "BELKACEM", "KHELIFI", "MANSOURI", "BOUZID", "HAMIDI", "ZERROUKI", "OUALI", "GUERFI", "DJABRI", "MEDJAHED", "BENSALEM", "ZITOUNI", "AMRANI", "BOUKHARI", "SLIMANI", "TALBI", "FERHAT", "BRAHIMI", "NAILI", "KADRI" };
        private static readonly string[] LastAr = { "بن علي", "حداد", "مزيان", "بوضياف", "شريف", "سعيدي", "العربي", "تومي", "ربعي", "آيت أحمد", "بلقاسم", "خليفي", "منصوري", "بوزيد", "حميدي", "زروقي", "والي", "قرفي", "جابري", "مجاهد", "بن سالم", "زيتوني", "عمراني", "بخاري", "سليماني", "طالبي", "فرحات", "براهيمي", "نايلي", "قادري" };
        private static readonly string[] FirstFr = { "Karim", "Bilal", "Sofiane", "Yacine", "Amine", "Nadia", "Samira", "Rachid", "Walid", "Amina", "Fatima", "Mohamed", "Sara", "Lyes", "Nassim", "Imane", "Hocine", "Meriem", "Djamel", "Khadidja", "Farid", "Leila", "Omar", "Souad", "Mourad", "Hania", "Riad", "Asma", "Tarek", "Yasmine" };
        private static readonly string[] FirstAr = { "كريم", "بلال", "سفيان", "ياسين", "أمين", "نادية", "سميرة", "رشيد", "وليد", "أمينة", "فاطمة", "محمد", "سارة", "إلياس", "نسيم", "إيمان", "حسين", "مريم", "جمال", "خديجة", "فريد", "ليلى", "عمر", "سعاد", "مراد", "هانية", "رياض", "أسماء", "طارق", "ياسمين" };
        private static readonly bool[] Female = { false, false, false, false, false, true, true, false, false, true, true, false, true, false, false, true, false, true, false, true, false, true, false, true, false, true, false, true, false, true };
        private static readonly string[] Depts = { "Administration", "Production", "Commercial", "Logistique", "Maintenance", "Finance" };
        private static readonly string[] Postes = { "Agent administratif", "Opérateur de production", "Commercial", "Magasinier", "Technicien de maintenance", "Comptable", "Chauffeur", "Chef d'équipe", "Secrétaire", "Agent de sécurité" };

        [Test]
        public void Build()
        {
            string outDir = Environment.GetEnvironmentVariable("STUDY3_OUT");
            int n = int.Parse(Environment.GetEnvironmentVariable("STUDY3_N") ?? "50");
            Assert.That(outDir, Is.Not.Null.And.Not.Empty, "STUDY3_OUT must name a scratch folder");
            Assert.That(outDir.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase), Is.LessThan(0), "never the live folder");
            TestContext.Progress.WriteLine(BuildCompany(outDir, n));
        }

        /// <summary>Builds db-N (a year of use for N employees) under <paramref name="outDir"/>; returns the SIZE line.
        /// Also used by the release speed check (SpeedCheckTests) - deterministic for a given N.</summary>
        public static string BuildCompany(string outDir, int n)
        {
            if (outDir.IndexOf("OptiPaie DZ", StringComparison.OrdinalIgnoreCase) >= 0) throw new InvalidOperationException("never the live folder");
            if (Application.Current == null)
            {
                var app = new App();
                typeof(App).GetMethod("InitializeComponent", BindingFlags.Public | BindingFlags.Instance)?.Invoke(app, null);
            }
            Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            string dir = Path.Combine(outDir, "db-" + n);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var log = new List<string>();
            var total = Stopwatch.StartNew();

            AppServices s = CompositionRoot.Build(new AppConfiguration(dir, "fr"));
            try { s.Trial.StartTrial(); } catch { }
            var rnd = new Random(1000 + n);
            long cid = s.Companies.Create(new Company
            {
                NameFr = "SARL Étude " + n, NameAr = "شركة الدراسة " + n, Nif = "000000000" + n.ToString("000000"),
                AddressFr = "Zone industrielle, Rouiba, Alger"
            }).Value;
            s.CompanyContext.Reload();
            s.CompanyContext.Active = s.Companies.Get(cid);
            foreach (string d in Depts) s.Departments.Save(new Department { CompanyId = cid, Name = d });

            DateTime first = new DateTime(2025, 12, 1);
            DateTime today = new DateTime(2026, 12, 13);

            // ── employees + contracts ─────────────────────────────────────────────────────────────
            var ids = new List<long>();
            var exitOf = new Dictionary<long, DateTime>();
            int failures = 0;
            for (int i = 0; i < n; i++)
            {
                int a = rnd.Next(LastFr.Length), b = rnd.Next(FirstFr.Length);
                bool cdd = rnd.NextDouble() < 0.15;
                DateTime hire = new DateTime(2015 + rnd.Next(11), 1 + rnd.Next(12), 1 + rnd.Next(27));
                if (hire > first.AddMonths(-1)) hire = first.AddMonths(-1 - rnd.Next(6));
                int mode = rnd.Next(10);
                var e = new Employee
                {
                    CompanyId = cid, LastNameFr = LastFr[a], LastNameAr = LastAr[a], FirstNameFr = FirstFr[b], FirstNameAr = FirstAr[b],
                    Gender = Female[b] ? Gender.Female : Gender.Male,
                    MaritalStatus = rnd.NextDouble() < 0.6 ? MaritalStatus.Married : MaritalStatus.Single,
                    Dependents = rnd.Next(4),
                    Nss = (rnd.Next(10000, 99999).ToString() + rnd.Next(10000, 99999).ToString() + rnd.Next(10, 99)).Substring(0, 12),
                    NationalId = "1" + rnd.Next(10000000, 99999999) + rnd.Next(100000000, 999999999),
                    BirthDate = new DateTime(1965 + rnd.Next(38), 1 + rnd.Next(12), 1 + rnd.Next(27)),
                    BirthPlace = "Alger", Address = (1 + rnd.Next(120)) + " rue Hassiba Ben Bouali, Alger",
                    HireDate = hire, Department = Depts[rnd.Next(Depts.Length)], Poste = Postes[rnd.Next(Postes.Length)],
                    Category = "Cat " + (5 + rnd.Next(12)),
                    ContractType = cdd ? ContractType.Cdd : ContractType.Cdi,
                    BaseSalary = Math.Round((24000m + rnd.Next(0, 157) * 1000m) / 100m) * 100m,
                    PaymentMode = mode < 5 ? PaymentMode.BankTransfer : mode < 8 ? PaymentMode.BankTransfer : mode < 9 ? PaymentMode.Cash : PaymentMode.Cheque,
                    Rib = mode < 5 ? "0010" + rnd.Next(1000000, 9999999) + rnd.Next(100000000, 999999999) : mode < 8 ? "0079999900" + rnd.Next(1000000, 9999999) + rnd.Next(100, 999) : null,
                    IsActive = true
                };
                var r = s.Employees.Create(e);
                if (!r.IsSuccess) { failures++; log.Add("employee refused: " + r.Error); continue; }
                long id = r.Value;
                ids.Add(id);
                var c = s.Contracts.CreateFromEmployee(id, cdd ? (DateTime?)new DateTime(2027, 6, 30) : null, true);
                if (c.IsSuccess) s.Contracts.Activate(c.Value); else failures++;
                if (rnd.NextDouble() < 0.04) exitOf[id] = new DateTime(2026, 3 + rnd.Next(7), 15);
            }
            log.Add($"employees {ids.Count} ({total.Elapsed.TotalSeconds:0}s)");

            // Leave plan: one annual leave per person (5-12 working days) in a random paid month; sick for ~20 %.
            var leaveDays = new Dictionary<long, HashSet<DateTime>>();
            var leavePlan = new List<(long id, LeaveType type, DateTime from, DateTime to)>();
            foreach (long id in ids)
            {
                leaveDays[id] = new HashSet<DateTime>();
                DateTime m = first.AddMonths(rnd.Next(11));
                DateTime start = WorkingDayOnOrAfter(new DateTime(m.Year, m.Month, 2 + rnd.Next(10)));
                DateTime end = AddWorkingDays(start, 5 + rnd.Next(8) - 1);
                leavePlan.Add((id, LeaveType.Annual, start, end));
                if (rnd.NextDouble() < 0.2)
                {
                    DateTime sm = first.AddMonths(rnd.Next(11));
                    DateTime ss = WorkingDayOnOrAfter(new DateTime(sm.Year, sm.Month, 1 + rnd.Next(20)));
                    if (!Overlaps(leavePlan, id, ss, ss.AddDays(2))) leavePlan.Add((id, LeaveType.Sick, ss, ss.AddDays(2)));
                }
            }

            // ~10 % of the staff take a loan, starting in a random paid month.
            var loanStart = new Dictionary<long, DateTime>();
            for (int i = 0; i < ids.Count; i += 10) loanStart[ids[i]] = first.AddMonths(rnd.Next(10));

            // ── the year, month by month ─────────────────────────────────────────────────────────
            int slips = 0, attendanceRows = 0, leaves = 0, advances = 0, loans = 0;
            for (DateTime m = first; m <= today; m = m.AddMonths(1))
            {
                bool current = m.Year == today.Year && m.Month == today.Month;

                // leave of the month, approved (approval writes the leave days into attendance)
                foreach (var lp in leavePlan.Where(x => x.from.Year == m.Year && x.from.Month == m.Month))
                {
                    if (exitOf.TryGetValue(lp.id, out DateTime ex) && lp.from >= ex) continue;
                    var req = new LeaveRequest { EmployeeId = lp.id, Type = lp.type, StartDate = lp.from, EndDate = lp.to, Reason = "Étude 3" };
                    var saved = s.Leave.Save(req);
                    if (!saved.IsSuccess) { failures++; log.Add("leave refused: " + saved.Error); continue; }
                    s.Leave.Submit(saved.Value);
                    var ok = s.Leave.Approve(saved.Value, "ok");
                    if (!ok.IsSuccess) { failures++; log.Add("leave approve refused: " + ok.Error); continue; }
                    for (DateTime d = lp.from; d <= lp.to; d = d.AddDays(1)) leaveDays[lp.id].Add(d);
                    leaves++;
                }

                // attendance for every working day
                var entries = new List<AttendanceDayStatus>();
                var hours = new List<(long, DateTime, decimal)>();
                DateTime last = current ? today : new DateTime(m.Year, m.Month, DateTime.DaysInMonth(m.Year, m.Month));
                foreach (long id in ids)
                {
                    DateTime? exit = exitOf.TryGetValue(id, out DateTime x) ? x : (DateTime?)null;
                    for (DateTime d = m; d <= last; d = d.AddDays(1))
                    {
                        if (d.DayOfWeek == DayOfWeek.Friday || d.DayOfWeek == DayOfWeek.Saturday) continue;
                        if (exit.HasValue && d > exit.Value) break;
                        if (leaveDays[id].Contains(d)) continue;
                        double p = rnd.NextDouble();
                        AttendanceStatus st = p < 0.02 ? AttendanceStatus.Absent : p < 0.03 ? AttendanceStatus.JustifiedAbsence
                            : p < 0.05 ? AttendanceStatus.Late : p < 0.055 ? AttendanceStatus.HalfDay : AttendanceStatus.Present;
                        entries.Add(new AttendanceDayStatus(id, d, st));
                        if (st == AttendanceStatus.Present && rnd.NextDouble() < 0.01) hours.Add((id, d, 2m));
                    }
                }
                var att = s.Attendance.SetDayStatusBulk(entries);
                if (!att.IsSuccess) { failures++; log.Add("attendance refused " + m.ToString("yyyy-MM") + ": " + att.Error); }
                attendanceRows += entries.Count;

                // advances (~15 %) and new loans (~1 % a month, so ~10 % over the year)
                foreach (long id in ids)
                {
                    if (exitOf.TryGetValue(id, out DateTime ex) && ex < m) continue;
                    if (rnd.NextDouble() < 0.15)
                    {
                        decimal amt = 5000m + rnd.Next(0, 11) * 1000m;
                        if (s.Loans.Save(new Loan { EmployeeId = id, Type = LoanType.Advance, Principal = amt, MonthlyInstallment = amt, StartYear = m.Year, StartMonth = m.Month, Reason = "Avance" }).IsSuccess) advances++;
                    }
                    if (!current && loanStart.TryGetValue(id, out DateTime ls) && ls == m)
                    {
                        int months = 4 + rnd.Next(7);
                        decimal principal = (30 + rnd.Next(0, 71)) * 1000m;
                        if (s.Loans.Save(new Loan { EmployeeId = id, Type = LoanType.Loan, Principal = principal, MonthlyInstallment = Math.Round(principal / months, 0), StartYear = m.Year, StartMonth = m.Month, Reason = "Prêt" }).IsSuccess) loans++;
                    }
                }

                // exits of the month
                foreach (var kv in exitOf.Where(k => k.Value.Year == m.Year && k.Value.Month == m.Month))
                {
                    var cs = s.Contracts.GetByEmployee(kv.Key).FirstOrDefault();
                    if (cs != null) s.Contracts.Terminate(cs.ContractId, kv.Value, "Démission");
                }

                if (!current)
                {
                    var run = s.Batch.Run(cid, m.Year, m.Month);
                    slips += run.Succeeded;
                    if (run.Failed > 0) { failures += run.Failed; log.Add($"payroll {m:yyyy-MM}: {run.Succeeded} ok, {run.Failed} failed"); }
                }
                log.Add($"{m:yyyy-MM}: attendance {entries.Count}, total slips {slips} ({total.Elapsed.TotalSeconds:0}s)");
            }

            // ── documents, equipment, trainings, evaluation ─────────────────────────────────────
            int certs = 0;
            foreach (long id in ids)
            {
                if (rnd.NextDouble() < 0.3 && s.Certificates.Save(new WorkCertificate { EmployeeId = id, Type = CertificateType.WorkCertificate, IssueDate = new DateTime(2026, 1 + rnd.Next(11), 10), Purpose = "Dossier administratif" }).IsSuccess) certs++;
                if (rnd.NextDouble() < 0.1 && s.Certificates.Save(new WorkCertificate { EmployeeId = id, Type = CertificateType.SalaryCertificate, IssueDate = new DateTime(2026, 1 + rnd.Next(11), 12), Purpose = "Banque" }).IsSuccess) certs++;
            }
            int assets = 0;
            for (int i = 0; i < Math.Max(5, n / 2); i++)
            {
                var r = s.Assets.Save(new Asset { CompanyId = cid, Name = (i % 3 == 0 ? "PC portable " : i % 3 == 1 ? "Téléphone " : "Tenue de travail ") + (i + 1), Category = (AssetCategory)1, Status = (AssetStatus)1, SerialNumber = "SN" + (10000 + i), PurchaseDate = new DateTime(2024, 1 + i % 12, 5), PurchaseValue = 15000m + i * 500m });
                if (r.IsSuccess && s.Assets.Assign(r.Value, ids[rnd.Next(ids.Count)], new DateTime(2026, 2, 1), "Bon état", null).IsSuccess) assets++;
            }
            int trainings = 0;
            for (int t = 0; t < 6; t++)
            {
                var r = s.Training.Save(new TrainingSession { CompanyId = cid, Title = new[] { "Sécurité au travail", "Excel avancé", "Conduite d'engins", "Premiers secours", "Qualité ISO 9001", "Gestion du stress" }[t], Category = "Interne", Provider = "INPED", Status = (TrainingStatus)1, StartDate = new DateTime(2026, 2 + t, 10), EndDate = new DateTime(2026, 2 + t, 12), Location = "Rouiba", Cost = 120000m });
                if (!r.IsSuccess) { failures++; log.Add("training refused: " + r.Error); continue; }
                trainings++;
                foreach (long id in ids.Where(_ => rnd.NextDouble() < 0.2)) s.Training.Enroll(r.Value, id);
            }
            int evals = 0;
            var period = s.Performance.SavePeriod(new EvalPeriod { CompanyId = cid, Name = "Évaluation 2026", Cadence = PeriodCadence.Monthly, StartDate = new DateTime(2026, 11, 1), EndDate = new DateTime(2026, 11, 30) });
            if (period.IsSuccess)
                foreach (long id in ids.Where(_ => rnd.NextDouble() < 0.5))
                    if (s.Performance.CreateEvaluation(period.Value, id, null).IsSuccess) evals++;
            else { failures++; log.Add("evaluation period refused: " + period.Error); }

            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + Path.Combine(dir, "optipaie.db")))
            {
                c.Open();
                using (var cmd = c.CreateCommand()) { cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);"; cmd.ExecuteNonQuery(); }
            }
            System.Data.SQLite.SQLiteConnection.ClearAllPools();
            long size = new FileInfo(Path.Combine(dir, "optipaie.db")).Length;

            log.Insert(0, $"SIZE n={n} employees={ids.Count} slips={slips} attendance={attendanceRows} leaves={leaves} advances={advances} loans={loans} certificates={certs} assets={assets} trainings={trainings} evaluations={evals} failures={failures} dbBytes={size} seconds={total.Elapsed.TotalSeconds:0}");
            File.WriteAllLines(Path.Combine(outDir, "db-" + n + ".log"), log);
            return log[0];
        }

        private static bool Overlaps(List<(long id, LeaveType type, DateTime from, DateTime to)> plan, long id, DateTime from, DateTime to)
            => plan.Any(p => p.id == id && p.from <= to && from <= p.to);

        private static DateTime WorkingDayOnOrAfter(DateTime d)
        {
            while (d.DayOfWeek == DayOfWeek.Friday || d.DayOfWeek == DayOfWeek.Saturday) d = d.AddDays(1);
            return d;
        }

        private static DateTime AddWorkingDays(DateTime d, int count)
        {
            while (count > 0) { d = d.AddDays(1); if (d.DayOfWeek != DayOfWeek.Friday && d.DayOfWeek != DayOfWeek.Saturday) count--; }
            return d;
        }
    }
}
