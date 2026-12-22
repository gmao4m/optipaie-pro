using System;
using System.Data.SQLite;
using System.Linq;
using NUnit.Framework;
using OptiPaie.Core.Entities;

namespace OptiPaie.Tests
{
    [TestFixture, Explicit]
    public sealed class SyncDebugTests
    {
        private static void Row(string who, OptiPaie.Data.Context.SqliteConnectionFactory db, long id)
        {
            using (SQLiteConnection c = db.CreateOpenConnection())
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT Notes, IsDeleted, RowVersion FROM AttendanceRecords WHERE Id=" + id;
                using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine(who + " d" + id + ": notes=" + x[0] + " del=" + x[1] + " rv=" + x[2]);
            }
        }

        [Test]
        public void Speed()
        {
            using (var rig = new SyncRig())
            {
                SyncRig.Member m = rig.Join("m1", 2);
                var w = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 300; i++) m.Attendance.Save(new AttendanceRecord { EmployeeId = rig.Staff[i % 5], WorkDate = new DateTime(2026, 6, 1).AddDays(i / 5), Status = OptiPaie.Core.Enums.AttendanceStatus.Present, CheckIn = "08:00", CheckOut = "16:00", WorkedHours = 8m });
                TestContext.Progress.WriteLine("300 saves on his PC: " + w.ElapsedMilliseconds + " ms"); w.Restart();
                m.Run(); TestContext.Progress.WriteLine("his push: " + w.ElapsedMilliseconds + " ms"); w.Restart();
                var r = rig.OfficeRun(); TestContext.Progress.WriteLine("office round (" + r.Applied + "): " + w.ElapsedMilliseconds + " ms"); w.Restart();
                rig.Publish(); TestContext.Progress.WriteLine("publish: " + w.ElapsedMilliseconds + " ms"); w.Restart();
                rig.OfficeRun(); TestContext.Progress.WriteLine("office round 2: " + w.ElapsedMilliseconds + " ms"); w.Restart();
                string wal = System.IO.Path.Combine(rig.Dir, "m1.db-wal");
                TestContext.Progress.WriteLine("wal before pull " + (System.IO.File.Exists(wal) ? new System.IO.FileInfo(wal).Length : -1));
                int g0 = GC.CollectionCount(0), g2 = GC.CollectionCount(2);
                m.Run(); TestContext.Progress.WriteLine("gc0 " + (GC.CollectionCount(0) - g0) + " gc2 " + (GC.CollectionCount(2) - g2)); TestContext.Progress.WriteLine("his pull: " + w.ElapsedMilliseconds + " ms "); w.Restart();
                TestContext.Progress.WriteLine("wal after pull " + (System.IO.File.Exists(wal) ? new System.IO.FileInfo(wal).Length : -1));
                rig.Settle(1); TestContext.Progress.WriteLine("quiet settle: " + w.ElapsedMilliseconds + " ms");
                using (SQLiteConnection c = m.Db.CreateOpenConnection())
                {
                    void Time(string label, string sql)
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        for (int i = 0; i < 50; i++)
                            using (SQLiteTransaction tx = c.BeginTransaction())
                            using (SQLiteCommand q = c.CreateCommand()) { q.Transaction = tx; q.CommandText = sql; using (var rd = q.ExecuteReader()) while (rd.Read()) { } tx.Commit(); }
                        TestContext.Progress.WriteLine(label + ": " + sw.ElapsedMilliseconds / 50.0 + " ms each");
                    }
                    Time("master", "SELECT name FROM sqlite_master WHERE type='table'");
                    Time("log", "SELECT ChangeId FROM SyncChanges WHERE State IN ('pending','sent','decision') AND instr(ChangedFields,'1020000005')>0");
                    Time("pk", "UPDATE AttendanceRecords SET Id=Id WHERE Id=5");
                    Time("emp", "UPDATE Employees SET Poste=Poste WHERE Id=1");
                    Time("count", "SELECT COUNT(*) FROM sqlite_master");
                    using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "SELECT COUNT(*) FROM sqlite_master"; TestContext.Progress.WriteLine("schema objects " + q.ExecuteScalar()); }
                    using (SQLiteCommand q = c.CreateCommand()) { q.CommandText = "PRAGMA page_count"; TestContext.Progress.WriteLine("pages " + q.ExecuteScalar()); }
                }
                using (SQLiteConnection c = rig.Office.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT substr(Result,1,900), substr(Body, 1, 900) FROM SyncInbox WHERE Result LIKE '%\"correction\":[%' LIMIT 1";
                    using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine("CORR " + x[0] + "\nBODY " + x[1]);
                }
            }
        }

        [Test]
        public void Race()
        {
            using (var rig = new SyncRig())
            {
                var day = new DateTime(2026, 12, 2);
                long d1 = rig.OfficeAttendance.Save(new AttendanceRecord { EmployeeId = rig.Staff[0], WorkDate = day, Status = OptiPaie.Core.Enums.AttendanceStatus.Present, CheckIn = "08:00", CheckOut = "16:00", WorkedHours = 8m }).Value;
                SyncRig.Member a = rig.Join("m1", 2), b = rig.Join("m2", 3);
                a.Attendance.Delete(d1);
                AttendanceRecord r = b.Attendance.Get(rig.Staff[0], day); r.Notes = "N"; b.Attendance.Save(r);
                Row("a0", a.Db, d1); Row("b0", b.Db, d1);
                a.Run(); Row("a1", a.Db, d1); Row("o1", rig.Office, d1);
                b.Run(); Row("b1", b.Db, d1); Row("o2", rig.Office, d1);
                for (int i = 0; i < 4; i++)
                {
                    rig.OfficeRun(); rig.Publish(); rig.OfficeRun(); Row("o" + (3 + i), rig.Office, d1);
                    a.Run(); Row("a" + (2 + i), a.Db, d1);
                    b.Run(); Row("b" + (2 + i), b.Db, d1);
                }
                var dl = rig.OfficeSync.Decisions();
                TestContext.Progress.WriteLine("decisions " + dl.Count);
                TestContext.Progress.WriteLine("choose -> " + rig.OfficeSync.Choose(dl[0].Id, false, "admin"));
                Row("oC", rig.Office, d1);
                for (int i = 0; i < 4; i++)
                {
                    rig.OfficeRun(); rig.Publish(); rig.OfficeRun(); Row("O" + i, rig.Office, d1);
                    a.Run(); Row("A" + i, a.Db, d1);
                    b.Run(); Row("B" + i, b.Db, d1);
                }
                using (SQLiteConnection c = rig.Office.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT EntryId, ToKey, substr(Body,1,400) FROM SyncOutbox";
                    using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine("outbox: " + x[0] + " " + x[1] + " " + x[2]);
                }
                using (SQLiteConnection c = a.Db.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT ChangeId, State, ChangedFields FROM SyncChanges";
                    using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine("a log: " + x[0] + " " + x[1] + " " + x[2]);
                }
            }
        }

        [Test]
        public void Dump()
        {
            using (var rig = new SyncRig())
            {
                SyncRig.Member a = rig.Join("m1", 2), b = rig.Join("m2", 3);
                long id = rig.Staff[1];
                Employee ea = a.Employees.Get(id); ea.Poste = "Chef"; Assert.That(a.Employees.Update(ea).IsSuccess, Is.True);
                Employee eb = b.Employees.Get(id); eb.Address = "rue"; var r = b.Employees.Update(eb); TestContext.Progress.WriteLine("b update: " + r.IsSuccess + " " + r.Error);
                rig.Settle();
                foreach (string db in new[] { "office" })
                    using (SQLiteConnection c = rig.Office.CreateOpenConnection())
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.CommandText = "SELECT SaveId, DeviceId, State, Reason, substr(Result,1,300), substr(Body,1,600) FROM SyncInbox";
                        using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine(string.Join(" | ", x[0], x[1], x[2], x[3], x[4], x[5]));
                    }
                using (SQLiteConnection c = b.Db.CreateOpenConnection())
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.CommandText = "SELECT EntityType, Operation, State, LastError, ChangedFields FROM SyncChanges";
                    using (var x = q.ExecuteReader()) while (x.Read()) TestContext.Progress.WriteLine("m2: " + string.Join(" | ", x[0], x[1], x[2], x[3], x[4]));
                }
                TestContext.Progress.WriteLine("office address: " + rig.OfficeEmployees.Get(id).Address + " poste " + rig.OfficeEmployees.Get(id).Poste);
            }
        }
    }
}
