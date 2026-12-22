using System;
using System.Data.SQLite;
using System.Globalization;

namespace OptiPaie.Data.Sync
{
    /// <summary>
    /// 1.68.0: keeps the file small over the years without weakening « exactly once ». A save finished more than
    /// <see cref="KeepDays"/> days ago leaves SyncApplied (and, at the office, SyncInbox) and keeps only its number
    /// and outcome in SyncSeen (migration 0056), which every replay check reads. On an online user's PC a save the
    /// office confirmed that long ago also leaves the change log: nothing reads a confirmed save again.
    /// Nothing else is touched: no data row, no waiting, refused or undecided save, no unreadable line.
    /// </summary>
    public static class SyncCompact
    {
        public const int KeepDays = 180;

        public static int Run(SQLiteConnection c, DateTime nowUtc)
        {
            string cut = nowUtc.AddDays(-KeepDays).ToString("o", CultureInfo.InvariantCulture);
            int n;
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                Exec(c, tx, "INSERT OR IGNORE INTO SyncSeen (SaveId, Result) SELECT SaveId, Result FROM SyncApplied WHERE AppliedUtc < @cut", cut);
                n = Exec(c, tx, "DELETE FROM SyncApplied WHERE AppliedUtc < @cut AND SaveId IN (SELECT SaveId FROM SyncSeen)", cut);
                // Office: a finished save's line (its body was already emptied after 30 days). Its number is in SyncSeen.
                Exec(c, tx, "DELETE FROM SyncInbox WHERE State='done' AND DoneUtc < @cut AND SaveId IN (SELECT SaveId FROM SyncSeen)", cut);
                // Online user: his own saves the office confirmed long ago.
                n += Exec(c, tx, "DELETE FROM SyncChanges WHERE State='acked' AND CreatedUtc < @cut", cut);
                tx.Commit();
            }
            return n;
        }

        private static int Exec(SQLiteConnection c, SQLiteTransaction tx, string sql, string cut)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = sql;
                q.Parameters.AddWithValue("@cut", cut);
                return q.ExecuteNonQuery();
            }
        }
    }
}
