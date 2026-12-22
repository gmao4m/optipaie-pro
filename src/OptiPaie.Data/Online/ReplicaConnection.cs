using System;
using System.Data;
using System.Data.SQLite;
using System.Text.RegularExpressions;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Online
{
    /// <summary>
    /// Decides whether a save made on an ONLINE user's PC may be kept (1.54.0). Called inside the open
    /// transaction, before it commits, with the exact row changes: the implementation sends them to the
    /// administrator's PC and throws when they are not accepted, so the local copy never keeps a save the
    /// source of truth did not take. Null on every other install.
    /// </summary>
    public interface IReplicaGate
    {
        void Submit(byte[] changes);
    }

    /// <summary>
    /// 1.68.0: a gate that keeps the save in this PC's change log, inside the transaction that writes the data, instead of
    /// asking another PC first. Throws only when NEW entry is not allowed now (the subscription ended, a month held by
    /// another PC): then nothing is written.
    /// </summary>
    public interface IChangeLogGate : IReplicaGate
    {
        void Record(SQLiteConnection connection, SQLiteTransaction transaction, byte[] changes);
    }

    /// <summary>
    /// The connection the repositories see on an online user's PC. Reads pass straight through. A write made
    /// outside a transaction is wrapped in its own, so it goes through the gate too.
    /// </summary>
    internal sealed class ReplicaConnection : IDbConnection
    {
        private readonly UnitOfWork _uow;
        public ReplicaConnection(UnitOfWork uow) { _uow = uow; }

        public SQLiteConnection Inner => _uow.Connection;
        public string ConnectionString { get => Inner.ConnectionString; set => Inner.ConnectionString = value; }
        public int ConnectionTimeout => Inner.ConnectionTimeout;
        public string Database => Inner.Database;
        public ConnectionState State => Inner.State;
        public IDbTransaction BeginTransaction() => throw new NotSupportedException("Use the unit of work.");
        public IDbTransaction BeginTransaction(IsolationLevel il) => throw new NotSupportedException("Use the unit of work.");
        public void ChangeDatabase(string databaseName) => Inner.ChangeDatabase(databaseName);
        public void Close() => Inner.Close();
        public void Open() => Inner.Open();
        public void Dispose() { } // owned by the unit of work
        public IDbCommand CreateCommand() => new ReplicaCommand(_uow, Inner.CreateCommand());

        /// <summary>Everything that is not plainly a read is treated as a write.</summary>
        internal static bool IsWrite(string sql)
        {
            string s = (sql ?? string.Empty).TrimStart();
            if (Regex.IsMatch(s, @"^(SELECT|PRAGMA|EXPLAIN)\b", RegexOptions.IgnoreCase)) return false;
            if (Regex.IsMatch(s, @"^WITH\b", RegexOptions.IgnoreCase))
                return Regex.IsMatch(s, @"\b(INSERT|UPDATE|DELETE|REPLACE)\s", RegexOptions.IgnoreCase);
            return true;
        }

        private sealed class ReplicaCommand : IDbCommand
        {
            private readonly UnitOfWork _uow;
            private readonly SQLiteCommand _inner;
            public ReplicaCommand(UnitOfWork uow, SQLiteCommand inner) { _uow = uow; _inner = inner; }

            public string CommandText { get => _inner.CommandText; set => _inner.CommandText = value; }
            public int CommandTimeout { get => _inner.CommandTimeout; set => _inner.CommandTimeout = value; }
            public CommandType CommandType { get => _inner.CommandType; set => _inner.CommandType = value; }
            public IDbConnection Connection { get => _uow.DbConnection; set { } }
            public IDataParameterCollection Parameters => _inner.Parameters;
            public IDbTransaction Transaction { get => _inner.Transaction; set => _inner.Transaction = (SQLiteTransaction)value; }
            public UpdateRowSource UpdatedRowSource { get => _inner.UpdatedRowSource; set => _inner.UpdatedRowSource = value; }
            public void Cancel() => _inner.Cancel();
            public IDbDataParameter CreateParameter() => _inner.CreateParameter();
            public void Dispose() => _inner.Dispose();
            public void Prepare() => _inner.Prepare();
            public int ExecuteNonQuery() => Guarded(() => _inner.ExecuteNonQuery());
            public object ExecuteScalar() => Guarded(() => _inner.ExecuteScalar());
            public IDataReader ExecuteReader() => ExecuteReader(CommandBehavior.Default);

            public IDataReader ExecuteReader(CommandBehavior behavior)
            {
                if (_uow.Transaction != null || !IsWrite(_inner.CommandText)) return _inner.ExecuteReader(behavior);
                return Guarded(() =>
                {
                    var table = new DataTable();
                    using (SQLiteDataReader r = _inner.ExecuteReader()) table.Load(r);
                    return table.CreateDataReader();
                });
            }

            private T Guarded<T>(Func<T> run)
            {
                if (_uow.Transaction != null || !IsWrite(_inner.CommandText)) return run();
                _uow.BeginTransaction();
                try
                {
                    _inner.Transaction = _uow.Transaction;
                    T result = run();
                    _uow.Commit();
                    return result;
                }
                catch
                {
                    _uow.Rollback();
                    throw;
                }
                finally { _inner.Transaction = null; }
            }
        }
    }
}
