using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Online;
using OptiPaie.Data.Online;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>
    /// 1.68.0: on the office's PC, only while the online option is ON. Each save of the office notes who changed which
    /// field (so that a later change from an online user is compared with it in the server's order), and keeps what a
    /// person deletes for 30 days. It sends nothing and never refuses, except a month handed to an online user.
    /// </summary>
    public sealed class OfficeGate : IChangeLogGate
    {
        /// <summary>Lines written in bulk by a calculation, never by a person's hand: not noted one by one.</summary>
        private static readonly HashSet<string> Bulk = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "PayrollDetails", "PayslipLeaveDays", "AuditLog", "LoanMovements", "TimeClockPunches", "TimeClockDays" };

        public Func<string> Author { get; set; } = () => null;
        /// <summary>The month (company, year, month) → null when the office may write its payroll, else why not.</summary>
        public Func<long, int, int, SectionBusyException> Month { get; set; } = (c, y, m) => null;

        public void Submit(byte[] changes) { }

        public void Record(SQLiteConnection c, SQLiteTransaction tx, byte[] changes)
        {
            List<RowOp> ops = ChangeLog.Ops(c, changes);
            if (ops.Count == 0) return;
            foreach (long[] p in MemberSync.Periods(c, tx, ops))
            {
                SectionBusyException no = Month(p[0], (int)p[1], (int)p[2]);
                if (no != null) throw no;
            }
            long mark = ChangeLog.State.GetLong(c, tx, "PullMark");
            string saveId = "office:" + Guid.NewGuid().ToString("N"), author = Author();
            string now = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            foreach (RowOp op in ops.Where(o => o.Op == "delete")) SyncDeletes.Note(c, tx, op.Table, op.EntityId); // a person's delete: it travels
            foreach (RowOp op in ops.Where(o => !Bulk.Contains(o.Table)))
            {
                if (op.Op == "update")
                    foreach (JPropertyName f in op.Fields.Properties().Select(x => new JPropertyName(x.Name)))
                        OfficeApply.Stamp(c, tx, op.Table, op.EntityId, f.Name, mark, saveId, author);
                else if (op.Op == "delete")
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "INSERT INTO SyncBin (EntityType, EntityId, Content, DeletedBy, DeletedUtc, SaveId) VALUES (@t,@e,@c,@by,@at,@s)";
                        q.Parameters.AddWithValue("@t", op.Table);
                        q.Parameters.AddWithValue("@e", op.EntityId);
                        q.Parameters.AddWithValue("@c", op.Fields.ToString(Newtonsoft.Json.Formatting.None));
                        q.Parameters.AddWithValue("@by", (object)author ?? DBNull.Value);
                        q.Parameters.AddWithValue("@at", now);
                        q.Parameters.AddWithValue("@s", saveId);
                        q.ExecuteNonQuery();
                    }
            }
        }

        private struct JPropertyName
        {
            public JPropertyName(string name) { Name = name; }
            public string Name { get; }
        }
    }
}
