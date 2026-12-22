using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Globalization;

namespace OptiPaie.Data.Sync
{
    /// <summary>1.68.0: the office's list of rows a person deleted (see migration 0055, SyncDeletes).</summary>
    public static class SyncDeletes
    {
        public static void Note(SQLiteConnection c, SQLiteTransaction tx, string table, string rowKey)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.Transaction = tx;
                q.CommandText = "INSERT INTO SyncDeletes (TableName, RowKey, AtUtc) VALUES (@t,@k,@at)";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@k", rowKey);
                q.Parameters.AddWithValue("@at", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
                q.ExecuteNonQuery();
            }
        }

        /// <summary>The list's line for this row, or 0 when nobody deleted it.</summary>
        public static long Find(SQLiteConnection c, string table, string rowKey)
        {
            using (SQLiteCommand q = c.CreateCommand())
            {
                q.CommandText = "SELECT IFNULL(MAX(Id),0) FROM SyncDeletes WHERE TableName=@t AND RowKey=@k";
                q.Parameters.AddWithValue("@t", table);
                q.Parameters.AddWithValue("@k", rowKey);
                return Convert.ToInt64(q.ExecuteScalar());
            }
        }

        /// <summary>Lines passed on to the online users are not needed any more; the others go after 30 days.</summary>
        public static void Forget(SQLiteConnection c, IEnumerable<long> ids)
        {
            using (SQLiteTransaction tx = c.BeginTransaction())
            {
                foreach (long id in ids)
                    using (SQLiteCommand q = c.CreateCommand())
                    {
                        q.Transaction = tx;
                        q.CommandText = "DELETE FROM SyncDeletes WHERE Id<=@id AND TableName=(SELECT TableName FROM SyncDeletes WHERE Id=@id) AND RowKey=(SELECT RowKey FROM SyncDeletes WHERE Id=@id)";
                        q.Parameters.AddWithValue("@id", id);
                        q.ExecuteNonQuery();
                    }
                using (SQLiteCommand q = c.CreateCommand())
                {
                    q.Transaction = tx;
                    q.CommandText = "DELETE FROM SyncDeletes WHERE AtUtc < @old";
                    q.Parameters.AddWithValue("@old", DateTime.UtcNow.AddDays(-30).ToString("o", CultureInfo.InvariantCulture));
                    q.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }
    }
}
