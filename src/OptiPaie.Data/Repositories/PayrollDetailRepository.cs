using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper-based persistence for <see cref="PayrollDetail"/> lines.</summary>
    internal sealed class PayrollDetailRepository : RepositoryBase, IPayrollDetailRepository
    {
        public PayrollDetailRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public IEnumerable<PayrollDetail> GetByPayslip(long payslipId)
        {
            return Connection.Query<PayrollDetail>(
                "SELECT * FROM PayrollDetails WHERE PayslipId = @payslipId ORDER BY DisplayOrder, Id;",
                new { payslipId }, Transaction);
        }

        public IReadOnlyDictionary<long, List<PayrollDetail>> GetByRun(long runId)
        {
            return Grouped(Connection.Query<PayrollDetail>(
                "SELECT d.* FROM PayrollDetails d WHERE d.PayslipId IN (SELECT p.Id FROM Payslips p WHERE p.RunId = @runId) " +
                "ORDER BY d.PayslipId, d.DisplayOrder, d.Id;",
                new { runId }, Transaction));
        }

        public IReadOnlyDictionary<long, List<PayrollDetail>> GetByEmployee(long employeeId)
        {
            return Grouped(Connection.Query<PayrollDetail>(
                "SELECT d.* FROM PayrollDetails d WHERE d.PayslipId IN (SELECT p.Id FROM Payslips p WHERE p.EmployeeId = @employeeId) " +
                "ORDER BY d.PayslipId, d.DisplayOrder, d.Id;",
                new { employeeId }, Transaction));
        }

        private static IReadOnlyDictionary<long, List<PayrollDetail>> Grouped(IEnumerable<PayrollDetail> rows)
        {
            var byPayslip = new Dictionary<long, List<PayrollDetail>>();
            foreach (PayrollDetail d in rows)
            {
                if (!byPayslip.TryGetValue(d.PayslipId, out List<PayrollDetail> list))
                {
                    list = new List<PayrollDetail>();
                    byPayslip[d.PayslipId] = list;
                }

                list.Add(d);
            }

            return byPayslip;
        }

        public long Insert(PayrollDetail detail)
        {
            detail.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO PayrollDetails " +
                "(PayslipId, ElementId, LabelFr, LabelAr, ElementType, Base, Rate, Quantity, UnitPrice, " +
                " Amount, IsCnasApplicable, IsIrgApplicable, DisplayOrder, CreatedAtUtc) " +
                "VALUES " +
                "(@PayslipId, @ElementId, @LabelFr, @LabelAr, @ElementType, @Base, @Rate, @Quantity, @UnitPrice, " +
                " @Amount, @IsCnasApplicable, @IsIrgApplicable, @DisplayOrder, @CreatedAtUtc); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, detail, Transaction);
            detail.Id = id;
            return id;
        }

        public void DeleteByPayslip(long payslipId)
        {
            Connection.Execute("DELETE FROM PayrollDetails WHERE PayslipId = @payslipId;", new { payslipId }, Transaction);
        }
    }
}
