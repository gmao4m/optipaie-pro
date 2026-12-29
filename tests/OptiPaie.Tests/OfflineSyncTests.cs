using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Data.Sync;
using OptiPaie.Services.Online.Sync;

namespace OptiPaie.Tests
{
    /// <summary>1.68.0: the change log between the office and its online users (the proofs P1–P17 of docs/sync/PROOFS.md).</summary>
    [TestFixture]
    public sealed class OfflineSyncTests
    {
        private SyncRig _rig;

        [SetUp] public void SetUp() => _rig = new SyncRig();
        [TearDown] public void TearDown() => _rig.Dispose();

        private static AttendanceRecord Day(long employee, DateTime d, AttendanceStatus s = AttendanceStatus.Present) =>
            new AttendanceRecord { EmployeeId = employee, WorkDate = d, Status = s, CheckIn = "08:00", CheckOut = "16:00", WorkedHours = 8m };

        private static Loan Advance(long employee, decimal amount) => new Loan
        {
            EmployeeId = employee, Type = LoanType.Advance, Status = LoanStatus.Active, Principal = amount, MonthlyInstallment = amount,
            StartYear = 2026, StartMonth = 12
        };

        private long Office(string sql) => SyncRig.Count(_rig.Office, sql);

        private static string Mine(SyncRig.Member m)
        {
            using (SQLiteConnection c = m.Db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT DeviceSeq || ' ' || State FROM SyncChanges ORDER BY DeviceSeq";
                var l = new List<string>();
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) l.Add(r.GetString(0));
                return string.Join(", ", l);
            }
        }

        private string Inbox()
        {
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT DeviceId || ' ' || ServerSeq || ' ' || State || ' ' || IFNULL(Reason,'') || ' ' || substr(Body, instr(Body,'\"Ops\"'), 90) FROM SyncInbox ORDER BY ServerSeq";
                var l = new List<string>();
                using (SQLiteDataReader r = q.ExecuteReader()) while (r.Read()) l.Add(r.GetString(0));
                return string.Join(" || ", l);
            }
        }
        private static long On(SyncRig.Member m, string sql) => SyncRig.Count(m.Db, sql);

        [Test]
        public void P4_the_same_save_sent_again_is_applied_once()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            Assert.That(m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 12, 1))).IsSuccess, Is.True);
            m.Run();
            // The same save, sent five more times (its line is put back to « not sent » each time).
            for (int i = 0; i < 5; i++)
            {
                using (SQLiteConnection c = m.Db.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "UPDATE SyncChanges SET State='pending'"; q.ExecuteNonQuery(); }
                m.Run();
            }
            _rig.Settle();
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(1));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(1));
            Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(1));
            Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges WHERE State<>'acked'"), Is.EqualTo(0));
        }

        [Test]
        public void P7_two_people_change_different_fields_of_one_employee_and_both_are_kept()
        {
            SyncRig.Member a = _rig.Join("m1", 2), b = _rig.Join("m2", 3);
            long id = _rig.Staff[1];
            Employee ea = a.Employees.Get(id); ea.Poste = "Chef d'équipe"; Assert.That(a.Employees.Update(ea).IsSuccess, Is.True);
            Employee eb = b.Employees.Get(id); eb.Address = "12 rue Didouche, Alger"; Assert.That(b.Employees.Update(eb).IsSuccess, Is.True);
            _rig.Settle();
            Employee office = _rig.OfficeEmployees.Get(id);
            Assert.That(office.Poste, Is.EqualTo("Chef d'équipe"));
            Assert.That(office.Address, Is.EqualTo("12 rue Didouche, Alger"));
            Assert.That(a.Employees.Get(id).Address, Is.EqualTo("12 rue Didouche, Alger"));
            Assert.That(b.Employees.Get(id).Poste, Is.EqualTo("Chef d'équipe"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncDecisions"), Is.EqualTo(0));
        }

        [Test]
        public void P8_the_same_field_without_money_the_later_one_wins_and_the_earlier_stays_in_history()
        {
            SyncRig.Member a = _rig.Join("m1", 2), b = _rig.Join("m2", 3);
            long id = _rig.Staff[2];
            Employee ea = a.Employees.Get(id); ea.Poste = "Magasinier"; a.Employees.Update(ea);
            Employee eb = b.Employees.Get(id); eb.Poste = "Chauffeur"; b.Employees.Update(eb);
            a.Run();  // reaches the server first
            b.Run();  // later
            _rig.Settle();
            Assert.That(_rig.OfficeEmployees.Get(id).Poste, Is.EqualTo("Chauffeur"));
            Assert.That(a.Employees.Get(id).Poste, Is.EqualTo("Chauffeur"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncHistory WHERE Field='Poste' AND OldValue='Magasinier' AND NewValue='Chauffeur'"), Is.EqualTo(1));
        }

        [Test]
        public void P9_two_different_amounts_for_one_advance_wait_for_the_administrator()
        {
            long loan = _rig.OfficeLoans.Save(Advance(_rig.Staff[0], 10000m)).Value;
            SyncRig.Member a = _rig.Join("m1", 2), b = _rig.Join("m2", 3);
            Loan la = a.Loans.Get(loan); la.Principal = 12000m; la.MonthlyInstallment = 12000m; Assert.That(a.Loans.Save(la).IsSuccess, Is.True);
            Loan lb = b.Loans.Get(loan); lb.Principal = 15000m; lb.MonthlyInstallment = 15000m; Assert.That(b.Loans.Save(lb).IsSuccess, Is.True);
            a.Run(); b.Run();
            _rig.Settle();
            List<SyncDecisionRow> d = _rig.OfficeSync.Decisions();
            Assert.That(d.Count, Is.GreaterThan(0), "a decision waits");
            Assert.That(d.Any(x => x.TheirValue == "15000" && x.OurValue == "12000" && x.TheirAuthor == "clerk"), Is.True);
            Assert.That(_rig.OfficeLoans.Get(loan).Principal, Is.EqualTo(12000m), "nothing overwritten while it waits");
            Assert.That(b.Loans.Get(loan).Principal, Is.EqualTo(15000m), "his own value stays on his screen, marked « waiting »");
            Assert.That(On(b, "SELECT COUNT(*) FROM SyncChanges WHERE State='decision'"), Is.GreaterThan(0));

            foreach (SyncDecisionRow row in _rig.OfficeSync.Decisions()) _rig.OfficeSync.Choose(row.Id, true, "admin");
            _rig.Settle();
            Assert.That(_rig.OfficeLoans.Get(loan).Principal, Is.EqualTo(15000m));
            Assert.That(a.Loans.Get(loan).Principal, Is.EqualTo(15000m));
            Assert.That(On(b, "SELECT COUNT(*) FROM SyncChanges WHERE State NOT IN ('acked')"), Is.EqualTo(0));
        }

        /// <summary>
        /// 1.69.0, found by the two-process run of T3: one disputed advance held EVERY later save of that online user
        /// (attendance, new employees…) until the administrator decided. Now only what touches the same record waits.
        /// </summary>
        [Test]
        public void A_decision_holds_only_its_own_record_and_his_other_work_goes_on()
        {
            long loan = _rig.OfficeLoans.Save(Advance(_rig.Staff[0], 10000m)).Value;
            SyncRig.Member a = _rig.Join("m1", 2), b = _rig.Join("m2", 3);
            Loan la = a.Loans.Get(loan); la.Principal = 12000m; la.MonthlyInstallment = 12000m; Assert.That(a.Loans.Save(la).IsSuccess, Is.True);
            a.Run(); // on the server first; b has not seen it when he types
            Loan lb = b.Loans.Get(loan); lb.Principal = 15000m; lb.MonthlyInstallment = 15000m; Assert.That(b.Loans.Save(lb).IsSuccess, Is.True); // money: waits
            Assert.That(b.Attendance.Save(Day(_rig.Staff[1], new DateTime(2026, 12, 7))).IsSuccess, Is.True);                                  // unrelated
            lb = b.Loans.Get(loan); lb.Notes = "revu"; Assert.That(b.Loans.Save(lb).IsSuccess, Is.True);                                       // the same advance: waits behind
            long hire = b.Employees.Create(_rig.Emp("NOUVEAU-B", 40000m)).Value;                                                               // unrelated
            b.Run();
            _rig.Settle();

            Assert.That(_rig.OfficeSync.Decisions().Select(x => x.Field).Distinct().OrderBy(x => x), Is.EqualTo(new[] { "MonthlyInstallment", "Principal" }), "only the disputed advance's amounts wait for a decision");
            Assert.That(_rig.OfficeLoans.Get(loan).Principal, Is.EqualTo(12000m), "nothing overwritten while it waits");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[1] + " AND WorkDate LIKE '2026-12-07%'"), Is.EqualTo(1), "his attendance day is in. Inbox: " + Inbox());
            Assert.That(Office("SELECT COUNT(*) FROM Employees WHERE LastNameFr='NOUVEAU-B'"), Is.EqualTo(1), "his new employee is in");
            Assert.That(Office("SELECT COUNT(*) FROM Loans WHERE Id=" + loan + " AND Notes='revu'"), Is.Zero, "his later change of the same advance waits behind the decision");
            Assert.That(Office("SELECT COUNT(*) FROM SyncInbox WHERE State='waiting' AND Reason='behind-decision'"), Is.EqualTo(1));
            Assert.That(SyncWords.Reason("behind-decision"), Does.Contain("décision de l'administrateur"));
            Assert.That(On(b, "SELECT COUNT(DISTINCT DeviceSeq) FROM SyncChanges WHERE State NOT IN ('acked')"), Is.EqualTo(2), "on his PC: the disputed save and the one behind it (one row per record). Inbox: " + Inbox() + " | his: " + Mine(b));

            foreach (SyncDecisionRow row in _rig.OfficeSync.Decisions()) _rig.OfficeSync.Choose(row.Id, true, "admin");
            _rig.Settle();
            Assert.That(_rig.OfficeLoans.Get(loan).Principal, Is.EqualTo(15000m), "his amount, chosen");
            Assert.That(Office("SELECT COUNT(*) FROM Loans WHERE Id=" + loan + " AND Notes='revu'"), Is.EqualTo(1), "then what waited behind it, in his order");
            Assert.That(On(b, "SELECT COUNT(*) FROM SyncChanges WHERE State NOT IN ('acked')"), Is.EqualTo(0));
            Assert.That(SyncRig.Print(b.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(b.Db, _rig.Office));
            Assert.That(SyncRig.Print(a.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(a.Db, _rig.Office));
            Assert.That(hire, Is.Not.Zero);
        }

        [Test]
        public void P10_a_delete_against_an_edit_is_a_decision_both_ways()
        {
            long d1 = _rig.OfficeAttendance.Save(Day(_rig.Staff[0], new DateTime(2026, 12, 2))).Value;
            long d2 = _rig.OfficeAttendance.Save(Day(_rig.Staff[1], new DateTime(2026, 12, 2))).Value;
            SyncRig.Member a = _rig.Join("m1", 2), b = _rig.Join("m2", 3);

            // 1) a deletes d1, b edits it — b's edit arrives second: edit against a delete.
            Assert.That(a.Attendance.Delete(d1).IsSuccess, Is.True);
            AttendanceRecord r = b.Attendance.Get(_rig.Staff[0], new DateTime(2026, 12, 2)); r.Notes = "arrivé à 9 h"; b.Attendance.Save(r);
            a.Run(); b.Run();
            // 2) a edits d2, b deletes it — the delete arrives second: delete against an edit.
            AttendanceRecord r2 = a.Attendance.Get(_rig.Staff[1], new DateTime(2026, 12, 2)); r2.Notes = "mission"; a.Attendance.Save(r2);
            Assert.That(b.Attendance.Delete(d2).IsSuccess, Is.True);
            a.Run(); b.Run();
            _rig.Settle();
            // 1.69.0: his two disputed saves are on two different records, so both reach the administrator at once.
            // (Until 1.68.0 the second waited behind the first one's decision: old expectation « list.Count == 1 », then the
            // second listed only after the first was decided. That queue also held his unrelated work: see
            // A_decision_holds_only_its_own_record_and_his_other_work_goes_on.)
            List<SyncDecisionRow> list = _rig.OfficeSync.Decisions();
            Assert.That(list.Count, Is.EqualTo(2), string.Join(" | ", list.Select(x => x.Kind + " " + x.What)));
            SyncDecisionRow first = list.Single(x => x.Kind.StartsWith("Modifié d'un côté, supprimé", StringComparison.Ordinal));
            SyncDecisionRow second = list.Single(x => x.Kind.StartsWith("Supprimé d'un côté, modifié", StringComparison.Ordinal));
            Assert.That(Office("SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + d1), Is.EqualTo(1), "the delete stays while it waits");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE Id=" + d1 + " AND Notes IS NULL"), Is.EqualTo(1), "and the edit is not applied");
            Assert.That(Office("SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + d2), Is.EqualTo(0), "not deleted while it waits");
            _rig.OfficeSync.Choose(first.Id, false, "admin"); // the administrator keeps the delete
            _rig.Settle();
            list = _rig.OfficeSync.Decisions();
            Assert.That(list.Count, Is.EqualTo(1));
            Assert.That(list[0].Kind, Does.StartWith("Supprimé d'un côté, modifié"));
            Assert.That(Office("SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + d2), Is.EqualTo(0), "not deleted while it waits");
            _rig.OfficeSync.Choose(second.Id, true, "admin"); // this time he takes the delete
            _rig.Settle();
            Assert.That(Office("SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + d2), Is.EqualTo(1));
            Assert.That(SyncRig.Count(b.Db, "SELECT IsDeleted FROM AttendanceRecords WHERE Id=" + d1), Is.EqualTo(1), "his edit was refused: his PC shows the delete");
            Assert.That(SyncRig.Print(a.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(a.Db, _rig.Office));
            Assert.That(SyncRig.Print(b.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(b.Db, _rig.Office));
        }

        [Test]
        public void P11_the_sync_never_deletes_a_row_because_it_is_missing_on_the_other_side()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            long before = Office("SELECT COUNT(*) FROM Employees");
            // The online user's PC simply lacks rows (removed behind the program's back, no save, no log line).
            using (SQLiteConnection c = m.Db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "PRAGMA foreign_keys=OFF; DELETE FROM Employees WHERE Id=" + _rig.Staff[3]; q.ExecuteNonQuery(); }
            Assert.That(m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 12, 3))).IsSuccess, Is.True);
            _rig.Settle();
            Assert.That(Office("SELECT COUNT(*) FROM Employees"), Is.EqualTo(before), "the office keeps every employee");
            Assert.That(Office("SELECT COUNT(*) FROM Employees WHERE Id=" + _rig.Staff[3]), Is.EqualTo(1));
            // And the other way: the office lacks a row the member has: the member keeps it.
            long mine = On(m, "SELECT COUNT(*) FROM Employees");
            using (SQLiteConnection c = _rig.Office.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "PRAGMA foreign_keys=OFF; DELETE FROM Employees WHERE Id=" + _rig.Staff[4]; q.ExecuteNonQuery(); }
            _rig.Settle();
            Assert.That(On(m, "SELECT COUNT(*) FROM Employees WHERE Id=" + _rig.Staff[4]), Is.EqualTo(1));
            Assert.That(On(m, "SELECT COUNT(*) FROM Employees"), Is.EqualTo(mine));
        }

        [Test]
        public void P2_offline_creates_modifies_and_deletes_across_restarts_then_all_arrive_once_in_order()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true; // no internet on his side for the whole session
            long newEmp = 0, loan = 0, day = 0;
            int ops = 0;
            var days = new List<long>();
            for (int restart = 0; restart < 3; restart++)
            {
                if (restart == 0)
                {
                    newEmp = m.Employees.Create(_rig.Emp("NOUVEAU", 30000m)).Value; ops++;
                    loan = m.Loans.Save(Advance(newEmp, 5000m)).Value; ops++;
                    day = m.Attendance.Save(Day(newEmp, new DateTime(2026, 12, 7))).Value; ops++;
                    for (int i = 0; i < 117; i++) { days.Add(m.Attendance.Save(Day(_rig.Staff[i % 5], new DateTime(2026, 8, 1).AddDays(i / 5))).Value); ops++; }
                }
                if (restart == 1)
                {
                    Employee e = m.Employees.Get(newEmp); e.Poste = "Comptable"; Assert.That(m.Employees.Update(e).IsSuccess); ops++;
                    AttendanceRecord r = m.Attendance.Get(newEmp, new DateTime(2026, 12, 7)); r.Notes = "modifié hors ligne"; Assert.That(m.Attendance.Save(r).IsSuccess); ops++;
                    for (int i = 0; i < 98; i++)
                    {
                        AttendanceRecord x = m.Attendance.Get(_rig.Staff[i % 5], new DateTime(2026, 8, 1).AddDays(i / 5));
                        x.Notes = "corrigé " + i; Assert.That(m.Attendance.Save(x).IsSuccess); ops++;
                    }
                }
                if (restart == 2)
                {
                    Assert.That(m.Attendance.Delete(day).IsSuccess, Is.True); ops++; // deleting what he created offline
                    for (int i = 0; i < 49; i++) { Assert.That(m.Attendance.Delete(days[i * 2]).IsSuccess, Is.True); ops++; } // and what he corrected
                    for (int i = 0; i < 30; i++) { Assert.That(m.Loans.Save(Advance(_rig.Staff[i % 5], 2000m + i)).IsSuccess); ops++; }
                }
                Assert.Throws<System.Net.Http.HttpRequestException>(() => m.Run());
                m.Restart(_rig);
            }
            long waiting = On(m, "SELECT COUNT(DISTINCT SaveId) FROM SyncChanges WHERE State='pending'");
            TestContext.Progress.WriteLine("PROOF P2 | operations typed offline = " + ops + " over 3 restarts, saves waiting on his PC = " + waiting
                + ", at the office before = " + Office("SELECT COUNT(*) FROM SyncApplied"));
            Assert.That(ops, Is.EqualTo(300));
            Assert.That(waiting, Is.EqualTo(300), "every operation kept, across the restarts");
            Assert.That(Office("SELECT COUNT(*) FROM Employees WHERE LastNameFr='NOUVEAU'"), Is.EqualTo(0), "nothing reached the office yet");
            _rig.Relay.Down = false;
            _rig.Settle();
            TestContext.Progress.WriteLine("PROOF P2 | applied at the office = " + Office("SELECT COUNT(*) FROM SyncApplied")
                + ", attendance kept = " + Office("SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=0") + ", deleted (recoverable) = " + Office("SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=1")
                + ", money office = " + Office("SELECT SUM(CAST(Principal AS REAL)) FROM Loans") + " / his PC = " + On(m, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"));
            Assert.That(Office("SELECT COUNT(*) FROM SyncApplied"), Is.EqualTo(300), "each once");
            Assert.That(Office("SELECT COUNT(*) FROM Employees WHERE LastNameFr='NOUVEAU' AND Poste='Comptable'"), Is.EqualTo(1));
            Assert.That(Office("SELECT COUNT(*) FROM Loans"), Is.EqualTo(31));
            Assert.That(Office("SELECT SUM(CAST(Principal AS REAL)) FROM Loans") - On(m, "SELECT SUM(CAST(Principal AS REAL)) FROM Loans"), Is.EqualTo(0), "money balance 0,00");
            // The program deletes a day of attendance by its flag (it can be put back): the flag arrived as he set it.
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE WorkDate LIKE '2026-12-07%' AND IsDeleted=0"), Is.EqualTo(0), "the delete arrived as a delete");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE WorkDate LIKE '2026-12-07%' AND IsDeleted=1 AND Notes='modifié hors ligne'"), Is.EqualTo(1));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=0"), Is.EqualTo(117 - 49));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE IsDeleted=1"), Is.EqualTo(50));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE Notes LIKE 'corrigé %'"), Is.EqualTo(98), "the modifications, in order, before the deletes");
            Assert.That(Office("SELECT COUNT(*) FROM (SELECT EmployeeId, WorkDate FROM AttendanceRecords GROUP BY 1,2 HAVING COUNT(*)>1)"), Is.EqualTo(0), "0 duplicates");
            Assert.That(On(m, "SELECT COUNT(*) FROM Employees WHERE Id >= 1000000000"), Is.EqualTo(0), "his temporary numbers became the office's");
            Assert.That(SyncRig.Print(m.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(m.Db, _rig.Office));
        }

        [Test]
        public void Power_cut_while_the_log_is_written_leaves_nothing_half_written()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            long days = On(m, "SELECT COUNT(*) FROM AttendanceRecords"), log = On(m, "SELECT COUNT(*) FROM SyncChanges");
            m.Gate.PowerCut = true;
            Assert.That(() => m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 9, 1))), Throws.Exception);
            Assert.That(() => m.Loans.Save(Advance(_rig.Staff[1], 7000m)), Throws.Exception);
            m.Gate.PowerCut = false;
            SQLiteConnection.ClearAllPools();
            m.Restart(_rig); // the PC starts again
            TestContext.Progress.WriteLine("PROOF power | before: days " + days + ", log " + log + " / after the cut: days " + On(m, "SELECT COUNT(*) FROM AttendanceRecords")
                + ", log " + On(m, "SELECT COUNT(*) FROM SyncChanges") + ", loans " + On(m, "SELECT COUNT(*) FROM Loans"));
            Assert.That(On(m, "SELECT COUNT(*) FROM AttendanceRecords"), Is.EqualTo(days), "no record without its log line");
            Assert.That(On(m, "SELECT COUNT(*) FROM SyncChanges"), Is.EqualTo(log), "no log line without its record");
            Assert.That(On(m, "SELECT COUNT(*) FROM Loans"), Is.Zero);
            Assert.That(m.Attendance.Save(Day(_rig.Staff[0], new DateTime(2026, 9, 1))).IsSuccess, "the same save works after the restart");
            _rig.Settle();
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE WorkDate LIKE '2026-09-01%'"), Is.EqualTo(1));
        }

        [Test]
        public void The_same_day_of_the_same_employee_typed_on_two_PCs_offline_is_one_record()
        {
            SyncRig.Member m = _rig.Join("m1", 2);
            _rig.Relay.Down = true;
            DateTime d = new DateTime(2026, 11, 16);
            var office = _rig.OfficeAttendance.Get(_rig.Staff[0], d) ?? Day(_rig.Staff[0], d);
            office.CheckIn = "08:00"; office.Notes = "bureau";
            Assert.That(_rig.OfficeAttendance.Save(office).IsSuccess);
            AttendanceRecord his = Day(_rig.Staff[0], d, AttendanceStatus.Absent);
            his.CheckIn = "08:00";
            Assert.That(m.Attendance.Save(his).IsSuccess);
            _rig.Relay.Down = false;
            _rig.Settle();
            TestContext.Progress.WriteLine("PROOF natural key | rows for that employee and day: office " + Office("SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[0] + " AND WorkDate LIKE '2026-11-16%'")
                + ", his PC " + On(m, "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[0] + " AND WorkDate LIKE '2026-11-16%'")
                + "; status kept = " + SyncRig.Scalar(_rig.Office, "SELECT Status FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[0] + " AND WorkDate LIKE '2026-11-16%'")
                + "; history lines = " + Office("SELECT COUNT(*) FROM SyncHistory WHERE EntityType='AttendanceRecords'"));
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[0] + " AND WorkDate LIKE '2026-11-16%'"), Is.EqualTo(1), "never two rows");
            Assert.That(Office("SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId=" + _rig.Staff[0] + " AND WorkDate LIKE '2026-11-16%' AND Notes='bureau'"), Is.EqualTo(1), "the office's other field is kept");
            Assert.That(Office("SELECT COUNT(*) FROM SyncHistory WHERE EntityType='AttendanceRecords' AND Field='Status'"), Is.EqualTo(1), "the other status is in the history, not lost");
            Assert.That(SyncRig.Print(m.Db), Is.EqualTo(SyncRig.Print(_rig.Office)), SyncRig.Diff(m.Db, _rig.Office));
        }
    }
}
