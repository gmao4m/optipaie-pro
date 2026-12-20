using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    internal sealed class PayPeriodRepository : RepositoryBase, IPayPeriodRepository
    {
        public PayPeriodRepository(UnitOfWork unitOfWork) : base(unitOfWork) { }

        public IReadOnlyList<PayPeriodRule> GetRules(long companyId)
        {
            // Read for every employee of a month run: kept for the run like the settings.
            string key = "PayPeriodRules." + companyId;
            if (SettingsReadScope.TryGet(key, out object kept) && kept is IReadOnlyList<PayPeriodRule> list) return list;
            list = Connection.Query<PayPeriodRule>("SELECT * FROM PayPeriodRules WHERE CompanyId = @companyId ORDER BY FromYear, FromMonth;",
                new { companyId }, Transaction).AsList();
            SettingsReadScope.Keep(key, list);
            return list;
        }

        public void DeleteFrom(long companyId, int year, int month)
        {
            SettingsReadScope.Forget();
            Connection.Execute("DELETE FROM PayPeriodRules WHERE CompanyId = @companyId AND FromYear * 12 + FromMonth >= @m;",
                new { companyId, m = year * 12 + month }, Transaction);
        }

        public void Insert(PayPeriodRule r)
        {
            SettingsReadScope.Forget();
            r.CreatedAtUtc = DateTime.UtcNow;
            r.Id = Connection.ExecuteScalar<long>(
                "INSERT INTO PayPeriodRules (CompanyId, FromYear, FromMonth, StartDay, InStartMonth, CreatedAtUtc, CreatedBy) " +
                "VALUES (@CompanyId, @FromYear, @FromMonth, @StartDay, @InStartMonth, @CreatedAtUtc, @CreatedBy); SELECT last_insert_rowid();",
                new { r.CompanyId, r.FromYear, r.FromMonth, r.StartDay, InStartMonth = r.InStartMonth ? 1 : 0, r.CreatedAtUtc, r.CreatedBy }, Transaction);
        }
    }
}
