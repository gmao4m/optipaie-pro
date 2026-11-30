using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper-based persistence for <see cref="EmployeeElement"/> assignments.</summary>
    internal sealed class EmployeeElementRepository : RepositoryBase, IEmployeeElementRepository
    {
        public EmployeeElementRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public EmployeeElement GetById(long id)
        {
            return Connection.QuerySingleOrDefault<EmployeeElement>(
                "SELECT * FROM EmployeeElements WHERE Id = @id;",
                new { id }, Transaction);
        }

        public IEnumerable<EmployeeElement> GetByEmployee(long employeeId, bool activeOnly = false)
        {
            return Connection.Query<EmployeeElement>(
                "SELECT * FROM EmployeeElements " +
                "WHERE EmployeeId = @employeeId AND (@activeOnly = 0 OR IsActive = 1) " +
                "ORDER BY Id;",
                new { employeeId, activeOnly = activeOnly ? 1 : 0 }, Transaction);
        }

        public EmployeeElement GetByEmployeeAndElement(long employeeId, long elementId)
        {
            return Connection.QuerySingleOrDefault<EmployeeElement>(
                "SELECT * FROM EmployeeElements WHERE EmployeeId = @employeeId AND ElementId = @elementId;",
                new { employeeId, elementId }, Transaction);
        }

        public long Insert(EmployeeElement assignment)
        {
            assignment.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO EmployeeElements " +
                "(EmployeeId, ElementId, Amount, Rate, Quantity, UnitPrice, IsActive, CreatedAtUtc, " +
                " Mode, StartMonth, EndMonth, UpdatedAtUtc) " +
                "VALUES " +
                "(@EmployeeId, @ElementId, @Amount, @Rate, @Quantity, @UnitPrice, @IsActive, @CreatedAtUtc, " +
                " @Mode, @StartMonth, @EndMonth, @UpdatedAtUtc); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, Row(assignment), Transaction);
            assignment.Id = id;
            return id;
        }

        public void Update(EmployeeElement assignment)
        {
            const string sql =
                "UPDATE EmployeeElements SET " +
                "Amount = @Amount, Rate = @Rate, Quantity = @Quantity, UnitPrice = @UnitPrice, IsActive = @IsActive, " +
                "Mode = @Mode, StartMonth = @StartMonth, EndMonth = @EndMonth, UpdatedAtUtc = @UpdatedAtUtc " +
                "WHERE Id = @Id;";

            assignment.UpdatedAtUtc = DateTime.UtcNow;
            Connection.Execute(sql, Row(assignment), Transaction);
        }

        public IEnumerable<EmployeeElement> GetByElement(long elementId)
        {
            return Connection.Query<EmployeeElement>(
                "SELECT * FROM EmployeeElements WHERE ElementId = @elementId ORDER BY Id;",
                new { elementId }, Transaction);
        }

        /// <summary>The parameter row: the mode as its number, months as plain "yyyy-MM-01" text.</summary>
        private static object Row(EmployeeElement a)
        {
            return new
            {
                a.Id, a.EmployeeId, a.ElementId, a.Amount, a.Rate, a.Quantity, a.UnitPrice,
                IsActive = a.IsActive ? 1 : 0,
                a.CreatedAtUtc,
                Mode = a.Mode.HasValue ? (int?)a.Mode.Value : null,
                StartMonth = MonthText(a.StartMonth),
                EndMonth = MonthText(a.EndMonth),
                a.UpdatedAtUtc
            };
        }

        private static string MonthText(DateTime? m) =>
            m.HasValue ? m.Value.ToString("yyyy-MM-01", System.Globalization.CultureInfo.InvariantCulture) : null;

        public void Delete(long id)
        {
            Connection.Execute("DELETE FROM EmployeeElements WHERE Id = @id;", new { id }, Transaction);
        }
    }
}
