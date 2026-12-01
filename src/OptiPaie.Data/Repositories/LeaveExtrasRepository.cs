using System;
using System.Collections.Generic;
using System.Globalization;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper persistence for opening leave balances and per-payslip leave lines (0047).</summary>
    internal sealed class LeaveExtrasRepository : RepositoryBase, ILeaveExtrasRepository
    {
        public LeaveExtrasRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public LeaveOpeningBalance GetOpening(long employeeId)
        {
            return Connection.QueryFirstOrDefault<LeaveOpeningBalance>(
                "SELECT * FROM LeaveOpeningBalances WHERE EmployeeId = @employeeId AND IsDeleted = 0 ORDER BY Id DESC LIMIT 1;",
                new { employeeId }, Transaction);
        }

        public IEnumerable<LeaveOpeningBalance> GetOpeningsByCompany(long companyId)
        {
            return Connection.Query<LeaveOpeningBalance>(
                "SELECT o.* FROM LeaveOpeningBalances o JOIN Employees e ON e.Id = o.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND o.IsDeleted = 0 ORDER BY o.Id;",
                new { companyId }, Transaction);
        }

        public void UpsertOpening(LeaveOpeningBalance row)
        {
            DateTime now = DateTime.UtcNow;
            // The previous row is kept (soft-deleted): nothing is ever erased.
            Connection.Execute(
                "UPDATE LeaveOpeningBalances SET IsDeleted = 1, UpdatedAtUtc = @now WHERE EmployeeId = @EmployeeId AND IsDeleted = 0;",
                new { now = now.ToString("o", CultureInfo.InvariantCulture), row.EmployeeId }, Transaction);

            row.CreatedAtUtc = now;
            row.AsOfDate = row.AsOfDate.HasValue ? SqliteDate.Day(row.AsOfDate.Value) : (DateTime?)null;
            row.Id = Connection.ExecuteScalar<long>(
                "INSERT INTO LeaveOpeningBalances (EmployeeId, AsOfDate, Days, SouthExtraDays, CreatedAtUtc, IsDeleted) " +
                "VALUES (@EmployeeId, @AsOfDate, @Days, @SouthExtraDays, @CreatedAtUtc, 0); SELECT last_insert_rowid();",
                new
                {
                    row.EmployeeId,
                    row.AsOfDate,
                    Days = Dec(row.Days),
                    SouthExtraDays = Dec(row.SouthExtraDays),
                    row.CreatedAtUtc
                }, Transaction);
        }

        public void InsertPayslipLeave(PayslipLeaveDay row)
        {
            row.CreatedAtUtc = DateTime.UtcNow;
            row.Id = Connection.ExecuteScalar<long>(
                "INSERT INTO PayslipLeaveDays (PayslipId, Kind, LeaveTypeId, LabelFr, LabelAr, Category, Days, WithheldAmount, CreatedAtUtc) " +
                "VALUES (@PayslipId, @Kind, @LeaveTypeId, @LabelFr, @LabelAr, @Category, @Days, @WithheldAmount, @CreatedAtUtc); SELECT last_insert_rowid();",
                new
                {
                    row.PayslipId,
                    row.Kind,
                    row.LeaveTypeId,
                    LabelFr = row.LabelFr ?? string.Empty,
                    row.LabelAr,
                    row.Category,
                    Days = Dec(row.Days),
                    WithheldAmount = Dec(row.WithheldAmount),
                    row.CreatedAtUtc
                }, Transaction);
        }

        public IEnumerable<PayslipLeaveDay> GetPayslipLeave(long payslipId)
        {
            return Connection.Query<PayslipLeaveDay>(
                "SELECT * FROM PayslipLeaveDays WHERE PayslipId = @payslipId ORDER BY Kind, Id;", new { payslipId }, Transaction);
        }

        public decimal GetRecoveryEarned(long employeeId)
        {
            IEnumerable<string> values = Connection.Query<string>(
                "SELECT d.Days FROM PayslipLeaveDays d JOIN Payslips p ON p.Id = d.PayslipId " +
                "WHERE p.EmployeeId = @employeeId AND p.Status = 1 AND d.Kind = 2;",
                new { employeeId }, Transaction);
            decimal sum = 0m;
            foreach (string v in values)
            {
                if (decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal d)) sum += d;
            }
            return sum;
        }

        private static string Dec(decimal? value) =>
            value.HasValue ? value.Value.ToString(CultureInfo.InvariantCulture) : null;
    }
}
