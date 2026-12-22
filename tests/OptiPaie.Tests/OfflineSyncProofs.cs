using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Online;
using OptiPaie.Core.Dtos;
using OptiPaie.Data.Context;
using OptiPaie.Data.Sync;
using OptiPaie.Services;
using OptiPaie.Services.Online.Sync;

namespace OptiPaie.Tests
{
    /// <summary>1.68.0: the proofs P1, P3, P5, P6, P12–P17 of docs/sync/PROOFS.md. Each writes its numbers to the test output.</summary>
    [TestFixture]
    public sealed class OfflineSyncProofs
    {
        private SyncRig _rig;

        [SetUp] public void SetUp() => _rig = new SyncRig();
        [TearDown] public void TearDown() { OfficeApply.AfterRow = null; _rig.Dispose(); }

        private static void Say(string line) => TestContext.Progress.WriteLine("PROOF " + TestContext.CurrentContext.Test.Name.Split('_')[0] + " | " + line);
        private long Office(string sql) => SyncRig.Count(_rig.Office, sql);
        private static long On(SyncRig.Member m, string sql) => SyncRig.Count(m.Db, sql);

        private static AttendanceRecord Day(long e, DateTime d) =>
            new AttendanceRecord { EmployeeId = e, WorkDate = d, Status = AttendanceStatus.Present, CheckIn = "08:00", CheckOut = "16:00", WorkedHours = 8m };

        private static Loan Advance(long e, decimal amount) => new Loan
        { EmployeeId = e, Type = LoanType.Advance, Status = LoanStatus.Active, Principal = amount, MonthlyInstallment = amount, StartYear = 2027, StartMonth = 1 };

        private static readonly string Money = "SELECT IFNULL(SUM(CAST(Principal AS REAL)),0)*100 FROM Loans";

        private void Same(SyncRig.Member m) =>
            Assert.That(SyncRig.Print(m.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(m.Db, _rig.Office));

        // ---------------------------------------------------------------- P1

        [Test]
        public void P1_the_office_PC_is_closed_while_the_online_user_works_300_operations()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            var leave = new LeaveService(new UnitOfWorkFactory(m.Db), OptiPaie.Core.Security.AccessContext.Unrestricted);
            long before = Office("SELECT COUNT(*) FROM AttendanceRecords") + Office("SELECT COUNT(*) FROM LeaveRequests") + Office("SELECT COUNT(*) FROM Loans");
            int ops = 0;
            // The office's program is closed: nobody runs it. He saves, his PC sends, the server keeps.
            for (int i = 0; i < 150; i++) { Assert.That(m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 7, 1).AddDays(i / 5))).IsSuccess, Is.True); ops++; }
            DateTime sunday = new DateTime(2027, 1, 3);
            for (int i = 0; i < 50; i++)
            {
                var r = leave.Save(new LeaveRequest { EmployeeId = _rig.Staff[i % 5], Type = LeaveType.Annual, StartDate = sunday.AddDays(7 * (i / 5)), EndDate = sunday.AddDays(7 * (i / 5) + 1) });
                Assert.That(r.IsSuccess, Is.True, r.Error); ops++;
            }
            for (int i = 0; i < 50; i++) { Assert.That(m.Loans.Save(Advance(_rig.Staff[i % 5], 1000m + i)).IsSuccess, Is.True); ops++; }
            for (int i = 0; i < 50; i++)
            {
                Employee e = m.Employees.Get(_rig.Staff[i % 5]); e.Poste = "Poste " + i; Assert.That(m.Employees.Update(e).IsSuccess, Is.True); ops++;
            }
            m.Run();
            Say("operations typed = " + ops + ", on the server = " + _rig.Relay.Stored + ", at the office = " + Office("SELECT COUNT(*) FROM SyncApplied"));
            Assert.That(ops, Is.EqualTo(300));
            Assert.That(On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State='sent'"), Is.EqualTo(300), "all 300 safe on the server");

            _rig.NewOfficeSync(); // the office's program opens
            _rig.Settle();
            long after = Office("SELECT COUNT(*) FROM AttendanceRecords") + Office("SELECT COUNT(*) FROM LeaveRequests") + Office("SELECT COUNT(*) FROM Loans");
            Say("records before = " + before + ", after = " + after + ", saves applied = " + Office("SELECT COUNT(*) FROM SyncApplied")
                + ", money office = " + Office(Money) / 100.0 + " / his PC = " + On(m, Money) / 100.0);
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(300));
            Assert.That(after - before, Is.EqualTo(250), "150 days + 50 leaves + 50 advances (the 50 edits change records)");
            Assert.That(Office("SELECT COUNT(*) FROM (SELECT EmployeeId, WorkDate FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)"), Is.EqualTo(0), "0 duplicates");
            Assert.That(Office(Money) - On(m, Money), Is.EqualTo(0), "money balance 0,00");
            Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State<>'acked'"), Is.EqualTo(0));
            Same(m);
        }

        // ---------------------------------------------------------------- P3

        [Test]
        public void P3_both_PCs_offline_for_three_days_on_the_same_employees_then_both_reconnect()
        {
            long loan = _rig.OfficeLoans.Save(Advance(_rig.Staff[0], 10000m)).Value;
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true; // nobody reaches the server
            int officeOps = 0, memberOps = 0;
            for (int day = 0; day < 3; day++)
            {
                DateTime d = new DateTime(2026, 12, 14).AddDays(day);
                // the office
                _rig.OfficeAttendance.Save(Day(_rig.Staff[0], d)); officeOps++;
                _rig.OfficeAttendance.Save(Day(_rig.Staff[1], d)); officeOps++;
                // the online user, on the same employees, other days of the same people
                m.Attendance.Save(Day(_rig.Staff[0], d.AddDays(-7))); memberOps++;
                m.Attendance.Save(Day(_rig.Staff[1], d.AddDays(-7))); memberOps++;
            }
            Employee eo = _rig.OfficeEmployees.Get(_rig.Staff[0]); eo.Poste = "Chef (bureau)"; eo.Address = "Bureau"; _rig.OfficeEmployees.Update(eo); officeOps++;
            Employee em = m.Employees.Get(_rig.Staff[0]); em.Poste = "Chef (en ligne)"; em.Department = "Atelier"; m.Employees.Update(em); memberOps++;
            Loan lo = _rig.OfficeLoans.Get(loan); lo.Principal = 11000m; lo.MonthlyInstallment = 11000m; _rig.OfficeLoans.Save(lo); officeOps++;
            Loan lm = m.Loans.Get(loan); lm.Principal = 13000m; lm.MonthlyInstallment = 13000m; m.Loans.Save(lm); memberOps++;
            Assert.Throws<System.Net.Http.HttpRequestException>(() => m.Run());

            _rig.Relay.Down = false;
            _rig.Settle();
            List<SyncDecisionRow> d1 = _rig.OfficeSync.Decisions();
            Say("office saves = " + officeOps + ", his saves = " + memberOps + ", decisions waiting = " + d1.Count
                + " (" + string.Join("; ", d1.Select(x => x.What + " " + x.Field + ": " + x.OurValue + " / " + x.TheirValue)) + ")");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(12), "both sets of days at the office");
            Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(12), "both sets on his PC");
            Employee e = _rig.OfficeEmployees.Get(_rig.Staff[0]);
            Assert.That(e.Address, Is.EqualTo("Bureau"));
            Assert.That(e.Department, Is.EqualTo("Atelier"), "different fields: both kept");
            Assert.That(e.Poste, Is.EqualTo("Chef (en ligne)"), "the same field, no money: the later one (server order) wins");
            Assert.That(Office("SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste' AND OldValue='Chef (bureau)'"), Is.EqualTo(1), "the earlier one in the history");
            Assert.That(d1.Count(x => x.Field == "Principal" || x.Field == "MonthlyInstallment"), Is.GreaterThan(0), "money waits for the administrator");
            Assert.That(_rig.OfficeLoans.Get(loan).Principal, Is.EqualTo(11000m));
            foreach (SyncDecisionRow r in _rig.OfficeSync.Decisions()) _rig.OfficeSync.Choose(r.Id, false, "admin");
            _rig.Settle();
            Assert.That(m.Loans.Get(loan).Principal, Is.EqualTo(11000m), "his PC shows what the administrator kept");
            Same(m);
        }

        // ---------------------------------------------------------------- P5

        [TestCase(1)]
        [TestCase(10)]
        [TestCase(20)]
        public void P5_the_office_program_dies_in_the_middle_of_applying(int atRow)
        {
            var days = Enumerable.Range(0, 20).Select(i => Day(_rig.Staff[i % 5], new DateTime(2026, 10, 1).AddDays(i / 5))).ToList();
            string crash = Path.Combine(_rig.Dir, "crash-" + atRow);
            Directory.CreateDirectory(crash);
            long before;
            using (var fresh = new SyncRig())
            {
                SyncRig.Member mm = fresh.Join("m1", 2);
                Assert.That(mm.Attendance.SaveMany(days).IsSuccess, Is.True);
                mm.Run();
                // The round stores what arrived, then applies it: the apply is the part that dies. At that moment the
                // database files are copied as they are on the disk (what a power cut or a killed process leaves).
                OfficeApply.AfterRow = (save, n) =>
                {
                    if (n != atRow) return;
                    foreach (string f in new[] { "office.db", "office.db-wal" })
                        if (File.Exists(Path.Combine(fresh.Dir, f))) File.Copy(Path.Combine(fresh.Dir, f), Path.Combine(crash, f), true);
                    throw new ProgramDied();
                };
                before = SyncRig.Count(fresh.Office, "SELECT COUNT(*) FROM AttendanceRecords");
                Assert.Throws<ProgramDied>(() => fresh.OfficeRun());
                OfficeApply.AfterRow = null;
            }
            // What the disk holds at the moment of death, opened by the next start.
            SqliteConnectionFactory after = new SqliteConnectionFactory(Path.Combine(crash, "office.db"));
            string ok = (string)SyncRig.Scalar(after, "PRAGMA integrity_check");
            long rows0 = SyncRig.Count(after, "SELECT COUNT(*) FROM AttendanceRecords");
            long applied0 = SyncRig.Count(after, "SELECT COUNT(*) FROM SyncApplied");
            long waiting = SyncRig.Count(after, "SELECT COUNT(*) FROM SyncInbox WHERE State='waiting'");
            var office = new OfficeSync(after, new MemoryRelay().For("office"), _rig.Schema, Path.Combine(crash, "copies"), new SyncRig.Silent())
            {
                SealFor = x => b => b, OpenFor = x => b => b,
                RulesFor = x => new OfficeRules { Schema = _rig.Schema }
            };
            string cut = office.Interrupted();
            office.Process();
            long rows1 = SyncRig.Count(after, "SELECT COUNT(*) FROM AttendanceRecords");
            office.Process();
            long rows2 = SyncRig.Count(after, "SELECT COUNT(*) FROM AttendanceRecords");
            Say("died at row " + atRow + " of 20: integrity " + ok + ", days before = " + before + ", on disk after the death = " + rows0
                + " (applied marks " + applied0 + ", waiting " + waiting + ", cut apply seen: " + (cut != null) + "), after the restart = " + rows1 + ", once more = " + rows2);
            Assert.That(ok, Is.EqualTo("ok"));
            Assert.That(rows0, Is.EqualTo(before), "nothing half-written");
            Assert.That(applied0, Is.EqualTo(0));
            Assert.That(waiting, Is.EqualTo(1), "the save is still there, waiting");
            Assert.That(cut, Is.Not.Null);
            Assert.That(rows1, Is.EqualTo(before + 20), "finished at the next start");
            Assert.That(rows2, Is.EqualTo(rows1), "no duplicate");
        }

        private sealed class ProgramDied : Exception { }

        // ---------------------------------------------------------------- P6

        [Test]
        public void P6_the_line_is_cut_at_30_60_and_90_percent_of_a_large_transfer()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            for (int i = 0; i < 300; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 6, 1).AddDays(i / 5))).IsSuccess, Is.True);
            foreach (int cut in new[] { 90, 180, 270 })
            {
                _rig.Relay.CutWhenStored = cut;
                Assert.Throws<System.Net.Http.HttpRequestException>(() => m.Run());
                Say("cut at " + cut * 100 / 300 + " %: on the server = " + _rig.Relay.Stored + ", confirmed sent on his PC = "
                    + On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State='sent'"));
                Assert.That(_rig.Relay.Stored, Is.EqualTo(cut));
            }
            m.Run();
            Assert.That(_rig.Relay.Stored, Is.EqualTo(300), "each save once on the server, never twice");
            _rig.Settle();
            Say("at the office: days = " + Office("SELECT COUNT(*) FROM AttendanceRecords") + ", saves applied = " + Office("SELECT COUNT(*) FROM SyncApplied"));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(300));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(300));
            Same(m);
        }

        // ---------------------------------------------------------------- P12

        [Test]
        public void P12_a_clock_three_days_ahead_and_one_three_days_behind_change_nothing_in_the_order()
        {
            SyncRig.Member ahead = _rig.Join("m1", 2), behind = _rig.Join("m2", 3);
            ahead.Clock = () => DateTime.UtcNow.AddDays(3);
            behind.Clock = () => DateTime.UtcNow.AddDays(-3);
            long id = _rig.Staff[0];
            Employee a = ahead.Employees.Get(id); a.Poste = "Premier"; ahead.Employees.Update(a);
            ahead.Run();
            Employee b = behind.Employees.Get(id); b.Poste = "Second"; behind.Employees.Update(b);
            behind.Run();
            _rig.Settle();
            SyncStatus sa = ahead.Sync.Status(), sb = behind.Sync.Status();
            Say("clock difference seen: +" + sa.ClockOffsetMs / 3600000 + " h (warning " + sa.ClockFar + "), " + sb.ClockOffsetMs / 3600000 + " h (warning " + sb.ClockFar
                + "); result « " + _rig.OfficeEmployees.Get(id).Poste + " », history " + Office("SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste'"));
            Assert.That(sa.ClockFar && sb.ClockFar, Is.True, "both are warned");
            Assert.That(_rig.OfficeEmployees.Get(id).Poste, Is.EqualTo("Second"), "the one that reached the server later wins, whatever his clock says");
            Assert.That(Office("SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste' AND OldValue='Premier'"), Is.EqualTo(1), "nothing lost: the first is in the history");
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(2));
        }

        // ---------------------------------------------------------------- P13

        [Test]
        public void P13_the_seat_ends_with_40_saves_waiting_and_all_40_still_arrive()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true;
            for (int i = 0; i < 40; i++) m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 5, 1).AddDays(i / 5)));
            m.NewEntry = () => new SectionBusyException(SectionBusyReason.Ended); // the subscription ended
            long mine = On(m, "SELECT COUNT(*) FROM AttendanceRecords");
            var refused = Assert.Throws<SectionBusyException>(() => m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 4, 1))));
            Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(mine), "new entry stops");
            Assert.That(On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State='pending'"), Is.EqualTo(40), "nothing discarded");
            _rig.Relay.Down = false;
            _rig.Settle();
            long first = Office("SELECT COUNT(*) FROM AttendanceRecords");
            // Again with 40 waiting, then the renewal arrives.
            _rig.Relay.Down = true;
            m.NewEntry = () => null;
            for (int i = 0; i < 40; i++) m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 3, 1).AddDays(i / 5)));
            m.NewEntry = () => new SectionBusyException(SectionBusyReason.Ended);
            m.NewEntry = () => null; // renewed
            _rig.Relay.Down = false;
            _rig.Settle();
            Say("ended with 40 waiting → delivered " + first + "; renewed with 40 waiting → delivered " + (Office("SELECT COUNT(*) FROM AttendanceRecords") - first)
                + "; new entry while ended: refused (« " + refused.Reason + " »)");
            Assert.That(first, Is.EqualTo(40));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(80));
            Same(m);
        }

        // ---------------------------------------------------------------- P14

        // C2 (2026-12-22): the rule was « the same version or nothing ». It is now a range: an older save is always taken,
        // a newer one when every table and column it names exists here, otherwise it waits — kept, never refused, never
        // lost — with a sentence naming the version to install. The old expectation (« nothing written ») still holds
        // for a save that does NOT fit: case (a) below. Cases (b) and (c) are the new law.

        private static void AddColumn(SqliteConnectionFactory db)
        {
            using (SQLiteConnection c = db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "ALTER TABLE AttendanceRecords ADD COLUMN ChampNouveau TEXT NULL"; q.ExecuteNonQuery(); }
            TableShape.Forget();
            SQLiteConnection.ClearAllPools();
        }

        [TestCase(+1)]
        [TestCase(-1)]
        public void P14_a_different_program_version_keeps_flowing_and_what_does_not_fit_waits_kept(int step)
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            for (int i = 0; i < 3; i++) m.Attendance.Save(Day(_rig.Staff[i], new DateTime(2026, 11, 2)));
            _rig.Settle(2); // same version: everything flows
            long officeDays0 = Office("SELECT COUNT(*) FROM AttendanceRecords");

            if (step > 0)
            {
                // (a) His PC is NEWER and its attendance has a column the office does not have.
                m.Schema = _rig.Schema + 1; AddColumn(m.Db); m.Restart(_rig); m.Sync.Program = "1.69.0";
                for (int i = 0; i < 5; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[i], new DateTime(2026, 12, 1))).IsSuccess, "he types normally");
                // (b) …and an advance: the loans table is the same on both, so it fits.
                Assert.That(m.Loans.Save(Advance(_rig.Staff[0], 7000m)).IsSuccess);
                m.Run(); _rig.OfficeRun(); _rig.Publish(); _rig.OfficeRun(); m.Run();
                long officeDays1 = Office("SELECT COUNT(*) FROM AttendanceRecords");
                string why = _rig.OfficeSync.PerMember()["m1"].Failures.FirstOrDefault();
                long kept = Office("SELECT COUNT(*) FROM SyncInbox WHERE State='waiting'");
                long loans = Office("SELECT COUNT(*) FROM Loans");
                Say("his PC newer: office attendance " + officeDays0 + " -> " + officeDays1 + " (does not fit: waits), kept waiting at the office " + kept
                    + ", advance taken " + loans + "; the office's screen says « " + why + " »");
                Assert.That(officeDays1, Is.EqualTo(officeDays0), "(a) nothing that does not fit is written");
                Assert.That(kept, Is.EqualTo(6), "(a) all kept at the office: the 5 days, and the advance typed after them waits behind them, in order");
                Assert.That(why, Does.Contain("installez la version 1.69.0"), "the office's screen names the version to install");
                Assert.That(On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State IN ('pending','sent')"), Is.EqualTo(6), "his work is kept on his PC too");
                // The office updates: everything passes, once, in his order.
                AddColumn(_rig.Office); _rig.Schema++; _rig.NewOfficeSync();
                _rig.Settle(2);
                Say("after the office's update: attendance " + Office("SELECT COUNT(*) FROM AttendanceRecords") + ", waiting " + Office("SELECT COUNT(*) FROM SyncInbox WHERE State<>'done'")
                    + ", his pending " + On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State IN ('pending','sent')"));
                Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(officeDays0 + 5));
                Assert.That(Office("SELECT COUNT(*) FROM Loans WHERE CAST(Principal AS REAL)=7000"), Is.EqualTo(1));
                Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State IN ('pending','sent')"), Is.EqualTo(0));
            }
            else
            {
                // His PC is OLDER: the office's new attendance names a column he does not have.
                AddColumn(_rig.Office); _rig.Schema++; _rig.NewOfficeSync(); _rig.Chain.Program = "1.69.0";
                // (c) His older saves are taken by the newer office: data keeps flowing.
                for (int i = 0; i < 5; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[i], new DateTime(2026, 12, 1))).IsSuccess, "he types normally");
                _rig.OfficeAttendance.Save(Day(_rig.Staff[4], new DateTime(2026, 11, 3)));
                using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "UPDATE AttendanceRecords SET ChampNouveau='valeur 1.69' WHERE WorkDate LIKE '2026-11-03%'"; q.ExecuteNonQuery(); }
                long mine0 = On(m, "SELECT COUNT(*) FROM AttendanceRecords");
                m.Run(); _rig.OfficeRun(); _rig.Publish(); _rig.OfficeRun(); m.Run();
                long mine1 = On(m, "SELECT COUNT(*) FROM AttendanceRecords");
                string problem = m.Sync.Status().VersionProblem;
                Say("his PC older: his 5 saves at the office = " + (Office("SELECT COUNT(*) FROM AttendanceRecords") - officeDays0 - 1) + "; the office's new day on his PC "
                    + mine0 + " -> " + mine1 + " (does not fit: waits on the server); his PC says « " + problem + " »");
                Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(officeDays0 + 6), "(c) his older saves were taken");
                Assert.That(mine1, Is.EqualTo(mine0), "(a) what does not fit is not written on his PC");
                Assert.That(problem, Does.StartWith("newer:"));
                Assert.That(m.Sync.Status().VersionNeeded, Is.EqualTo("1.69.0"), "his strip names the version to install");
                // He updates: the office's entry passes by itself.
                m.Schema = _rig.Schema; AddColumn(m.Db); m.Restart(_rig);
                _rig.Settle(2);
                Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(Office("SELECT COUNT(*) FROM AttendanceRecords")));
                Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords WHERE ChampNouveau='valeur 1.69'"), Is.EqualTo(1), "the office's new value arrived after his update");
                Assert.That(m.Sync.Status().VersionProblem, Is.Null);
            }
        }

        // ---------------------------------------------------------------- P15

        [Test]
        public void P15_a_forced_difference_is_seen_listed_and_mended()
        {
            _rig.Chain.PrintEvery = TimeSpan.Zero; // every link carries the office's fingerprint
            SyncRig.Member m = _rig.Join("m1", 2);
            m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 12, 1)));
            _rig.Settle();
            Assert.That(m.Sync.Status().Diverged, Is.Null);
            // Behind the program's back: a value changed, a record removed, a record added, on his PC only.
            using (SQLiteConnection c = m.Db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "PRAGMA foreign_keys=OFF; UPDATE Employees SET Poste='FAUX' WHERE Id=" + _rig.Staff[1] + "; DELETE FROM AttendanceRecords; "
                    + "INSERT INTO AttendanceRecords (EmployeeId, WorkDate, Status, CheckIn, CheckOut, WorkedHours, CreatedAtUtc) VALUES (" + _rig.Staff[2] + ", '2026-12-03 00:00:00Z', 1, '08:00', '16:00', 8, '2026-12-03')";
                q.ExecuteNonQuery();
            }
            _rig.OfficeAttendance.Save(Day(_rig.Staff[3], new DateTime(2026, 12, 4))); // the office moves on: a new link with its fingerprint
            _rig.Settle();
            string seen = m.Sync.Status().Diverged;
            Assert.That(seen, Is.Not.Null, "the difference is seen");
            RepairReport rep = m.Sync.Repair(_rig.Chain.HeadPath(UserRole.Admin));
            Say("seen in: " + seen + "; mended " + rep.Fixed.Count + " (" + string.Join(", ", rep.Fixed) + "), only on his PC (kept, listed) " + rep.OnlyHere.Count
                + ", after: « " + (m.Sync.Status().Diverged ?? "identique") + " »");
            Assert.That(rep.Fixed.Count, Is.EqualTo(2), "the changed employee and the removed day");
            Assert.That(rep.OnlyHere.Count, Is.EqualTo(1), "the record only he has is not deleted");
            Assert.That((string)SyncRig.Scalar(m.Db, "SELECT Poste FROM Employees WHERE Id=" + _rig.Staff[1]), Is.EqualTo("Agent"));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(2), "the office is not overwritten");
            _rig.Settle(); // the record only he had goes to the office as a new save
            Say("after the next exchange: office days = " + Office("SELECT COUNT(*) FROM AttendanceRecords") + ", his PC « " + (m.Sync.Status().Diverged ?? "identique") + " »");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(3));
            Assert.That(m.Sync.Status().Diverged, Is.Null, "agreement again");
            Same(m);
        }

        // ---------------------------------------------------------------- P16

        [Test]
        public void P16_by_USB_200_saves_imported_twice_and_the_outbox_empties_only_on_the_receipt()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true; // no internet for days
            for (int i = 0; i < 200; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 2, 1).AddDays(i / 5))).IsSuccess, Is.True);
            string file = Path.Combine(_rig.Dir, "pointage.optirarh");
            int exported = m.Sync.Export(file, m.UserId);
            long left = On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State IN ('pending','sent')");
            Func<long, string> who = u => u == m.UserId ? m.Id : null;
            int first = _rig.OfficeSync.ImportFile(file, who);
            long rows1 = Office("SELECT COUNT(*) FROM AttendanceRecords");
            int second = _rig.OfficeSync.ImportFile(file, who);
            int third = _rig.OfficeSync.ImportFile(file, who);
            long rows3 = Office("SELECT COUNT(*) FROM AttendanceRecords");
            string receipt = Path.Combine(_rig.Dir, "accuse.optirarh");
            int answered = _rig.OfficeSync.ExportReceipt(receipt, m.Id, m.UserId);
            int confirmed = m.Sync.ImportReceipt(receipt);
            int again = m.Sync.ImportReceipt(receipt);
            long after = On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State IN ('pending','sent')");
            Say("exported " + exported + "; still waiting on his PC after the export = " + left + "; imported " + first + ", then " + second + ", then " + third
                + "; office days " + rows1 + " → " + rows3 + "; receipt " + answered + ", confirmed " + confirmed + " (again " + again + "), waiting after = " + after);
            Assert.That(exported, Is.EqualTo(200));
            Assert.That(left, Is.EqualTo(200), "the export does not empty his outbox");
            Assert.That(first, Is.EqualTo(200));
            Assert.That(second + third, Is.EqualTo(0), "importing the same file again changes nothing");
            Assert.That(rows1, Is.EqualTo(200));
            Assert.That(rows3, Is.EqualTo(200), "0 duplicates");
            Assert.That(after, Is.EqualTo(0), "emptied only by the office's answer");
            // And when the internet comes back, nothing is sent twice.
            _rig.Relay.Down = false;
            _rig.Settle();
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(200));
            Same(m);
        }

        // ---------------------------------------------------------------- P17

        [Test]
        public void P17_two_PCs_close_the_same_month_offline_only_the_lease_holder_makes_the_payroll()
        {
            SyncRig.Member holder = _rig.Join("m1", 2), other = _rig.Join("m2", 3);
            holder.Gate.Author = "paie";
            int y = 2026, mo = 11;
            _rig.OfficeLeases.Give(_rig.Company, y, mo, "m1", "Samira (paie)", 72).GetAwaiter().GetResult();
            holder.Leases.Refresh(_rig.Company, y, mo).GetAwaiter().GetResult();
            other.Leases.Refresh(_rig.Company, y, mo).GetAwaiter().GetResult();
            _rig.Relay.Down = true; // both offline
            BatchPayrollResult h = holder.Payroll.Run(_rig.Company, y, mo);
            BatchPayrollResult o = null;
            Exception refused = null;
            try { o = other.Payroll.Run(_rig.Company, y, mo); } catch (SectionBusyException ex) { refused = ex; }
            SectionBusyException officeTry = _rig.OfficeLeases.Check(_rig.Company, y, mo);
            _rig.Relay.Down = false;
            _rig.Settle();
            long runs = Office("SELECT COUNT(*) FROM PayrollRuns WHERE PeriodYear=" + y + " AND PeriodMonth=" + mo);
            long slips = Office("SELECT COUNT(*) FROM Payslips p JOIN PayrollRuns r ON r.Id=p.RunId WHERE r.PeriodYear=" + y + " AND r.PeriodMonth=" + mo);
            string why = refused?.Message ?? (o == null ? "?" : o.Results.Select(x => x.Message).FirstOrDefault(x => !string.IsNullOrEmpty(x)));
            Say("holder: " + h.Succeeded + " payslips; the other PC: " + (o?.Succeeded ?? 0) + " (« " + why + " »); the office itself: « " + officeTry?.Reason + " "
                + officeTry?.UserName + " »; at the office: " + runs + " payroll, " + slips + " payslips");
            Assert.That(h.Succeeded, Is.EqualTo(5));
            Assert.That(o, Is.Null, "the other PC is refused before anything is calculated");
            Assert.That(((SectionBusyException)refused).Reason, Is.EqualTo(SectionBusyReason.MonthLease));
            Assert.That(((SectionBusyException)refused).UserName, Is.EqualTo("le PC de l'administrateur").Or.EqualTo("Samira (paie)"));
            Assert.That(officeTry, Is.Not.Null, "even the administrator waits while the month is handed over");
            Assert.That(officeTry.UserName, Is.EqualTo("Samira (paie)"));
            Assert.That(runs, Is.EqualTo(1), "exactly one payroll for that month");
            Assert.That(slips, Is.EqualTo(5));
            Assert.That(On(other, "SELECT COUNT(*) FROM SyncChanges WHERE State='refused'"), Is.EqualTo(0), "nothing of his was even written");
        }

        // ---------------------------------------------------------------- P18

        [Test]
        public void P22_after_180_days_a_save_keeps_only_its_number_and_a_replay_still_does_nothing()
        {
            // C4: the file must not grow with every save forever, and « exactly once » must hold for ever.
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true;
            for (int i = 0; i < 100; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 3, 1).AddDays(i / 5))).IsSuccess);
            string file = Path.Combine(_rig.Dir, "ancien.optirarh");
            Assert.That(m.Sync.Export(file, m.UserId), Is.EqualTo(100));
            _rig.Relay.Down = false;
            _rig.Settle(3);
            long rows = Office("SELECT COUNT(*) FROM AttendanceRecords"), money = Office(Money);
            Assert.That(rows, Is.EqualTo(100));
            Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State='acked'"), Is.GreaterThan(0));

            // 200 days pass on both PCs.
            foreach (SqliteConnectionFactory db in new[] { _rig.Office, m.Db })
                using (SQLiteConnection c = db.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "UPDATE SyncApplied SET AppliedUtc=strftime('%Y-%m-%dT%H:%M:%fZ', AppliedUtc, '-200 days');"
                        + "UPDATE SyncInbox SET DoneUtc=strftime('%Y-%m-%dT%H:%M:%fZ', DoneUtc, '-200 days') WHERE DoneUtc IS NOT NULL;"
                        + "UPDATE SyncChanges SET CreatedUtc=strftime('%Y-%m-%dT%H:%M:%fZ', CreatedUtc, '-200 days');";
                    q.ExecuteNonQuery();
                }
            _rig.OfficeSync.PurgeBin(DateTime.UtcNow);
            using (SQLiteConnection c = m.Db.CreateOpenConnection()) SyncCompact.Run(c, DateTime.UtcNow);
            Say("after 200 days: office SyncApplied " + Office("SELECT COUNT(*) FROM SyncApplied") + ", SyncInbox " + Office("SELECT COUNT(*) FROM SyncInbox")
                + ", SyncSeen " + Office("SELECT COUNT(*) FROM SyncSeen") + "; his change log " + On(m, "SELECT COUNT(*) FROM SyncChanges") + " lines, his SyncSeen " + On(m, "SELECT COUNT(*) FROM SyncSeen"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(0));
            Assert.That(Office("SELECT COUNT(*) FROM SyncInbox"), Is.EqualTo(0));
            Assert.That(Office("SELECT COUNT(*) FROM SyncSeen"), Is.EqualTo(100), "every number kept");
            Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges"), Is.EqualTo(0), "his confirmed saves left his log");

            // The old USB file is imported again, twice: nothing is applied a second time.
            Func<long, string> who = u => u == m.UserId ? m.Id : null;
            _rig.OfficeSync.ImportFile(file, who);
            _rig.OfficeSync.ImportFile(file, who);
            _rig.Settle(2);
            Say("old file imported twice after 200 days: attendance " + rows + " -> " + Office("SELECT COUNT(*) FROM AttendanceRecords")
                + ", duplicates " + Office("SELECT COUNT(*) FROM (SELECT EmployeeId, WorkDate FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)")
                + ", decisions " + _rig.OfficeSync.Decisions().Count);
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(rows));
            Assert.That(Office("SELECT COUNT(*) FROM (SELECT EmployeeId, WorkDate FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)"), Is.EqualTo(0));
            Assert.That(Office(Money), Is.EqualTo(money));
            Assert.That(_rig.OfficeSync.Decisions(), Is.Empty);
            Assert.That(Office("SELECT COUNT(*) FROM SyncInbox WHERE State<>'done'"), Is.EqualTo(0), "the replays were answered, none waits");
            Same(m);
        }

                [TestCase(45)]
        [TestCase(60)]
        public void P21_away_longer_than_the_30_days_the_office_keeps_finished_saves(int days)
        {
            // C3 (owner's question, 2026-12-22): the office empties the body of a finished save after 30 days and forgets
            // its delete marks after 30 days. A PC away 45 or 60 days must still catch up — without a whole copy, without
            // losing his work, and without a deleted record coming back.
            _rig.Dispose();
            _rig = new SyncRig(20);
            var start = new DateTime(2026, 9, 1);
            var mine = new List<long>();
            for (int i = 0; i < 5; i++) mine.Add(_rig.OfficeAttendance.Save(Day(_rig.Staff[i], start)).Value); // he will have these
            SyncRig.Member m = _rig.Join("m1", 2);
            for (int i = 0; i < 10; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[10 + i], start.AddDays(-10))).IsSuccess); // finished before he leaves
            _rig.Settle(2);
            long officeBefore = Office("SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=0");

            // He leaves. For « days » days the office works and exchanges every day (he never does).
            int officeDays = 0, officeEdits = 0, officeDeletes = 0;
            for (int d = 1; d <= days; d++)
            {
                _rig.OfficeAttendance.Save(Day(_rig.Staff[d % 20], start.AddDays(d))); officeDays++;
                if (d % 5 == 0) { Employee e = _rig.OfficeEmployees.Get(_rig.Staff[d % 20]); e.Poste = "Poste jour " + d; _rig.OfficeEmployees.Update(e); officeEdits++; }
                if (d % 10 == 0 && officeDeletes < 4) { Assert.That(_rig.OfficeAttendance.Delete(mine[officeDeletes]).IsSuccess); officeDeletes++; }
                _rig.OfficeRun(); _rig.Publish(); _rig.OfficeRun();
            }
            // He types offline the whole time: 30 days of his own, then a change to a day the office deleted meanwhile.
            for (int i = 0; i < 30; i++) Assert.That(m.Attendance.Save(Day(_rig.Staff[5 + i % 15], start.AddDays(70 + i))).IsSuccess, "his day " + i);
            AttendanceRecord gone = m.Attendance.Get(_rig.Staff[0], start); gone.Notes = "corrigé pendant l'absence"; Assert.That(m.Attendance.Save(gone).IsSuccess);

            // The office's own clock moves « days » days: finished saves lose their body, the bin and the delete marks
            // older than 30 days go — exactly what the program does by itself every day.
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                string back = "'-" + days + " days'";
                q.CommandText = "UPDATE SyncInbox SET DoneUtc=strftime('%Y-%m-%dT%H:%M:%fZ', DoneUtc, " + back + ") WHERE DoneUtc IS NOT NULL;"
                    + "UPDATE SyncBin SET DeletedUtc=strftime('%Y-%m-%dT%H:%M:%fZ', DeletedUtc, " + back + ");"
                    + "UPDATE SyncDeletes SET AtUtc=strftime('%Y-%m-%dT%H:%M:%fZ', AtUtc, " + back + ");";
                q.ExecuteNonQuery();
            }
            _rig.OfficeSync.PurgeBin(DateTime.UtcNow);
            long emptied = Office("SELECT COUNT(*) FROM SyncInbox WHERE Body=''");

            // He comes back.
            int gaps = 0, rounds = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (; rounds < 10; rounds++)
            {
                if (m.Sync.Run(CancellationToken.None).GetAwaiter().GetResult().Gap) gaps++;
                _rig.OfficeRun(); _rig.Publish(); _rig.OfficeRun();
                if (m.Sync.Run(CancellationToken.None).GetAwaiter().GetResult().Gap) gaps++;
                if (On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State NOT IN ('acked','refused')") == 0 && _rig.OfficeSync.Decisions().Count == 1) break;
            }
            watch.Stop();
            List<SyncDecisionRow> decisions = _rig.OfficeSync.Decisions();
            Say(days + " days away: office typed " + officeDays + " days, " + officeEdits + " edits, " + officeDeletes + " deletes; he typed 31 offline; office bodies emptied " + emptied
                + "; caught up in " + watch.ElapsedMilliseconds + " ms, " + (rounds + 1) + " rounds, whole copies asked = " + gaps
                + "; decisions waiting = " + decisions.Count + " (" + string.Join(", ", decisions.Select(x => x.Kind)) + ")"
                + "; his days at the office = " + Office("SELECT COUNT(*) FROM AttendanceRecords WHERE WorkDate >= '2026-11-10' AND IsDeleted=0")
                + "; deleted days still deleted on his PC = " + On(m, "SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=1")
                + "; his saves known at the office (replay = no-op) = " + Office("SELECT COUNT(*) FROM SyncApplied"));
            Assert.That(gaps, Is.EqualTo(0), "he catches up from the waiting saves: no whole copy");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE WorkDate >= '2026-11-10' AND IsDeleted=0"), Is.EqualTo(30), "his 30 days arrived, once");
            Assert.That(decisions.Count, Is.EqualTo(1), "his change to a day the office deleted waits for the administrator");
            Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=0"), Is.EqualTo(officeBefore - officeDeletes + officeDays + 30), "every office day and delete reached him");
            Assert.That(On(m, "SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Poste jour %'"), Is.EqualTo(Office("SELECT COUNT(*) FROM Employees WHERE Poste LIKE 'Poste jour %'")), "the office's last edits reached him");
            // The administrator keeps the delete: the day stays deleted on both PCs, nothing came back by itself.
            _rig.OfficeSync.Choose(decisions[0].Id, false, "admin");
            _rig.Settle(2);
            Assert.That(Office("SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + mine[0]), Is.EqualTo(1));
            Same(m);
        }

        [Test]
        public void P18_200_employees_3_online_users_one_away_30_days_with_2000_saves()
        {
            _rig.Dispose();
            _rig = new SyncRig(200);
            SyncRig.Member m1 = _rig.Join("m1", 2), m2 = _rig.Join("m2", 3), away = _rig.Join("m3", 4);
            SQLiteConnection.ClearAllPools();
            long sizeBefore = new FileInfo(Path.Combine(_rig.Dir, "office.db")).Length;

            // 30 days away: he types 2 000 saves (200 employees x 10 days), never reaching the server.
            var typing = System.Diagnostics.Stopwatch.StartNew();
            for (int day = 0; day < 10; day++)
                foreach (long e in _rig.Staff)
                    Assert.That(away.Attendance.Save(Day(e, new DateTime(2026, 10, 1).AddDays(day))).IsSuccess);
            typing.Stop();
            // Meanwhile the two others and the office work every day (he is not there).
            for (int i = 0; i < 100; i++)
            {
                m1.Loans.Save(Advance(_rig.Staff[i], 1000m + i));
                Employee e = m2.Employees.Get(_rig.Staff[100 + i]); e.Poste = "Poste " + i; m2.Employees.Update(e);
            }
            for (int r = 0; r < 4; r++) { m1.Run(); m2.Run(); _rig.OfficeRun(); _rig.Publish(); _rig.OfficeRun(); m1.Run(); m2.Run(); }
            Assert.That(On(away, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State='pending'"), Is.EqualTo(2000), "all 2 000 kept on his PC");

            // He comes back.
            long peakManaged = 0; bool done = false;
            var watch = new Thread(() => { while (!Volatile.Read(ref done)) { peakManaged = Math.Max(peakManaged, GC.GetTotalMemory(false)); Thread.Sleep(20); } }) { IsBackground = true };
            long workingBefore = System.Diagnostics.Process.GetCurrentProcess().WorkingSet64;
            watch.Start();
            var drain = System.Diagnostics.Stopwatch.StartNew();
            int rounds = 0;
            for (; rounds < 30; rounds++)
            {
                _rig.Settle(1);
                if (On(away, "SELECT COUNT(*) FROM SyncChanges WHERE State<>'acked'") == 0 && Office("SELECT COUNT(*) FROM SyncApplied") == 2200) { _rig.Settle(1); break; }
            }
            drain.Stop();
            Volatile.Write(ref done, true); watch.Join();
            long workingPeak = System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64;
            SQLiteConnection.ClearAllPools();
            long sizeAfter = new FileInfo(Path.Combine(_rig.Dir, "office.db")).Length;
            Say("typing 2 000 saves offline = " + typing.ElapsedMilliseconds + " ms; drain after 30 days away = " + drain.ElapsedMilliseconds + " ms in " + (rounds + 1) + " rounds; "
                + "peak managed memory = " + peakManaged / 1048576 + " MB, process working set " + workingBefore / 1048576 + " MB before / peak " + workingPeak / 1048576 + " MB; "
                + "office database " + sizeBefore / 1024 + " KB before / " + sizeAfter / 1024 + " KB after; applied = " + Office("SELECT COUNT(*) FROM SyncApplied")
                + ", attendance at the office = " + Office("SELECT COUNT(*) FROM AttendanceRecords"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(2200), "2 000 + 100 + 100, each once");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(2000));
            Assert.That(Office("SELECT COUNT(*) FROM (SELECT EmployeeId, WorkDate FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)"), Is.EqualTo(0), "0 duplicates");
            Assert.That(Office(Money) - On(away, Money), Is.EqualTo(0), "money balance 0,00");
            Same(m1); Same(m2); Same(away);

            // 31 days later the office keeps every save's number (a replay stays a no-op) but no longer its body.
            _rig.OfficeSync.PurgeBin(DateTime.UtcNow.AddDays(31));
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection()) using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "VACUUM"; q.ExecuteNonQuery(); }
            SQLiteConnection.ClearAllPools();
            long sizeLater = new FileInfo(Path.Combine(_rig.Dir, "office.db")).Length;
            Say("office database 31 days later (bodies of finished saves emptied) = " + sizeLater / 1024 + " KB; saves still known = " + Office("SELECT COUNT(*) FROM SyncApplied"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(2200));
            Assert.That(sizeLater, Is.LessThan(sizeAfter));
            Say("what the file holds (KB): " + string.Join(", ", new[] { "AttendanceRecords", "AuditLog", "SyncInbox", "SyncApplied", "SyncHistory", "SyncOutbox", "SyncStamps", "SyncDeletes", "SyncIdMap" }
                .Select(t => t + " " + Office("SELECT COUNT(*) FROM " + t) + " rows")));

            // C4: what each table really takes in the file (copy, drop it, compact, compare), and the empty pages.
            string file = Path.Combine(_rig.Dir, "office.db");
            SQLiteConnection.ClearAllPools();
            long whole = new FileInfo(file).Length;
            var tables = new List<string>();
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'";
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
                q.CommandText = "PRAGMA freelist_count"; long free = Convert.ToInt64(q.ExecuteScalar());
                q.CommandText = "PRAGMA page_size"; long page = Convert.ToInt64(q.ExecuteScalar());
                Say("C4 file " + whole + " bytes, page " + page + ", empty pages " + free);
            }
            SQLiteConnection.ClearAllPools();
            var sizes = new List<KeyValuePair<string, long>>();
            string copy = Path.Combine(_rig.Dir, "measure.db");
            foreach (string t in tables)
            {
                File.Copy(file, copy, true);
                using (var c = new SQLiteConnection("Data Source=" + copy + ";Pooling=false"))
                {
                    c.Open();
                    using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "PRAGMA foreign_keys=OFF; DROP TABLE \"" + t + "\"; VACUUM;"; q.ExecuteNonQuery(); }
                }
                sizes.Add(new KeyValuePair<string, long>(t, whole - new FileInfo(copy).Length));
            }
            File.Delete(copy);
            Say("C4 bytes per table (with its indexes): " + string.Join(", ", sizes.Where(x => x.Value > 0).OrderByDescending(x => x.Value).Take(14)
                .Select(x => x.Key + " " + x.Value + " (" + Office("SELECT COUNT(*) FROM \"" + x.Key + "\"") + " rows)")));

            // C4: 200 days later, finished saves keep only their number (SyncSeen).
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "UPDATE SyncApplied SET AppliedUtc=strftime('%Y-%m-%dT%H:%M:%fZ', AppliedUtc, '-200 days');"
                    + "UPDATE SyncInbox SET DoneUtc=strftime('%Y-%m-%dT%H:%M:%fZ', DoneUtc, '-200 days') WHERE DoneUtc IS NOT NULL;";
                q.ExecuteNonQuery();
                SyncCompact.Run(c, DateTime.UtcNow);
                q.CommandText = "VACUUM"; q.ExecuteNonQuery();
            }
            SQLiteConnection.ClearAllPools();
            long compact = new FileInfo(file).Length;
            File.Copy(file, copy, true);
            using (var c = new SQLiteConnection("Data Source=" + copy + ";Pooling=false"))
            {
                c.Open();
                using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "DROP TABLE SyncSeen; VACUUM;"; q.ExecuteNonQuery(); }
            }
            long seen = compact - new FileInfo(copy).Length;
            File.Delete(copy);
            Say("C4 200 days later: file " + compact + " bytes (was " + whole + "); SyncSeen " + seen + " bytes for " + Office("SELECT COUNT(*) FROM SyncSeen") + " saves; SyncInbox "
                + Office("SELECT COUNT(*) FROM SyncInbox") + " rows, SyncApplied " + Office("SELECT COUNT(*) FROM SyncApplied") + " rows");
            Assert.That(Office("SELECT COUNT(*) FROM SyncSeen"), Is.EqualTo(2200));
        }
    }
}
