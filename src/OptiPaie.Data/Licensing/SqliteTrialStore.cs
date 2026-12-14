using System;
using System.Data.SQLite;
using System.Globalization;
using Dapper;
using OptiPaie.Core.Licensing;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Licensing
{
    /// <summary>
    /// Persists the encrypted trial blob in the shared SQLite database (table
    /// <c>TrialState</c>, migration 0007). Opens its own connection per call and is
    /// independent of the business repositories.
    /// </summary>
    public sealed class SqliteTrialStore : ITrialStore
    {
        private readonly SqliteConnectionFactory _connectionFactory;

        public SqliteTrialStore(SqliteConnectionFactory connectionFactory)
        {
            _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));
        }

        public string Load()
        {
            // 1.64.0 (speed): inside a payroll run / plan (SettingsReadScope) the trial record is read once, not
            // ~5 times per employee (the licence gate checks it on every service call while on trial).
            // Save and Clear forget it.
            string kept = "trial|" + _connectionFactory.ConnectionString;
            if (OptiPaie.Core.Primitives.SettingsReadScope.TryGet(kept, out object hit)) return hit as string;
            using (SQLiteConnection connection = _connectionFactory.CreateOpenConnection())
            {
                string blob = connection.QuerySingleOrDefault<string>(
                    "SELECT Blob FROM TrialState WHERE Id = 1;");
                OptiPaie.Core.Primitives.SettingsReadScope.Keep(kept, blob);
                return blob;
            }
        }

        public void Save(string blob)
        {
            OptiPaie.Core.Primitives.SettingsReadScope.Forget();
            string nowIso = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
            using (SQLiteConnection connection = _connectionFactory.CreateOpenConnection())
            {
                connection.Execute(
                    "INSERT OR REPLACE INTO TrialState (Id, Blob, UpdatedAtUtc) VALUES (1, @blob, @nowIso);",
                    new { blob, nowIso });
            }
        }

        public void Clear()
        {
            OptiPaie.Core.Primitives.SettingsReadScope.Forget();
            using (SQLiteConnection connection = _connectionFactory.CreateOpenConnection())
            {
                connection.Execute("DELETE FROM TrialState;");
            }
        }
    }
}
