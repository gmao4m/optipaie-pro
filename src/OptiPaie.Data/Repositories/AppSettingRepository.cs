using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper-based persistence for <see cref="AppSetting"/> preferences.</summary>
    internal sealed class AppSettingRepository : RepositoryBase, IAppSettingRepository
    {
        public AppSettingRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public AppSetting Get(string key)
        {
            // 1.64.0 (speed): inside a payroll run / plan (SettingsReadScope), a setting is read once.
            string kept = Connection.ConnectionString + "|" + key;
            if (OptiPaie.Core.Primitives.SettingsReadScope.TryGet(kept, out object hit)) return Copy(hit as AppSetting);
            AppSetting setting = Connection.QuerySingleOrDefault<AppSetting>(
                "SELECT * FROM AppSettings WHERE SettingKey = @key;",
                new { key }, Transaction);
            OptiPaie.Core.Primitives.SettingsReadScope.Keep(kept, Copy(setting));
            return setting;
        }

        private static AppSetting Copy(AppSetting s) => s == null ? null : new AppSetting
        {
            SettingKey = s.SettingKey, SettingValue = s.SettingValue, CreatedAtUtc = s.CreatedAtUtc, UpdatedAtUtc = s.UpdatedAtUtc
        };

        public IEnumerable<AppSetting> GetAll()
        {
            return Connection.Query<AppSetting>("SELECT * FROM AppSettings ORDER BY SettingKey;", null, Transaction);
        }

        public void Upsert(string key, string value)
        {
            OptiPaie.Core.Primitives.SettingsReadScope.Forget();
            DateTime now = DateTime.UtcNow;

            int updated = Connection.Execute(
                "UPDATE AppSettings SET SettingValue = @value, UpdatedAtUtc = @now WHERE SettingKey = @key;",
                new { key, value, now }, Transaction);

            if (updated == 0)
            {
                Connection.Execute(
                    "INSERT INTO AppSettings (SettingKey, SettingValue, CreatedAtUtc) VALUES (@key, @value, @now);",
                    new { key, value, now }, Transaction);
            }
        }
    }
}
