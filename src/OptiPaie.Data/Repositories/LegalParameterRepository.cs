using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper-based persistence for <see cref="LegalParameter"/>.</summary>
    internal sealed class LegalParameterRepository : RepositoryBase, ILegalParameterRepository
    {
        public LegalParameterRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public LegalParameter GetActiveByKey(string key)
        {
            // 1.64.0 (speed): inside a payroll run / plan (SettingsReadScope) a legal rate is read once, not
            // ~4 times per employee. Any rate written through the program forgets everything kept.
            string kept = "legal|" + Connection.ConnectionString + "|" + key;
            if (OptiPaie.Core.Primitives.SettingsReadScope.TryGet(kept, out object hit)) return Copy(hit as LegalParameter);
            LegalParameter parameter = Connection.QuerySingleOrDefault<LegalParameter>(
                "SELECT * FROM LegalParameters " +
                "WHERE ParamKey = @key AND IsActive = 1 " +
                "ORDER BY EffectiveFrom DESC, Id DESC LIMIT 1;",
                new { key }, Transaction);
            OptiPaie.Core.Primitives.SettingsReadScope.Keep(kept, Copy(parameter));
            return parameter;
        }

        private static LegalParameter Copy(LegalParameter p) => p == null ? null : new LegalParameter
        {
            Id = p.Id, ParamKey = p.ParamKey, ParamValue = p.ParamValue, EffectiveFrom = p.EffectiveFrom,
            IsActive = p.IsActive, Description = p.Description, CreatedAtUtc = p.CreatedAtUtc
        };

        public IEnumerable<LegalParameter> GetAllActive()
        {
            return Connection.Query<LegalParameter>(
                "SELECT * FROM LegalParameters WHERE IsActive = 1 ORDER BY ParamKey;",
                null, Transaction);
        }

        public long Insert(LegalParameter parameter)
        {
            OptiPaie.Core.Primitives.SettingsReadScope.Forget();
            parameter.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO LegalParameters " +
                "(ParamKey, ParamValue, EffectiveFrom, IsActive, Description, CreatedAtUtc) " +
                "VALUES " +
                "(@ParamKey, @ParamValue, @EffectiveFrom, @IsActive, @Description, @CreatedAtUtc); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, parameter, Transaction);
            parameter.Id = id;
            return id;
        }

        public void Update(LegalParameter parameter)
        {
            OptiPaie.Core.Primitives.SettingsReadScope.Forget();
            const string sql =
                "UPDATE LegalParameters SET " +
                "ParamKey = @ParamKey, ParamValue = @ParamValue, EffectiveFrom = @EffectiveFrom, " +
                "IsActive = @IsActive, Description = @Description " +
                "WHERE Id = @Id;";

            Connection.Execute(sql, parameter, Transaction);
        }
    }
}
