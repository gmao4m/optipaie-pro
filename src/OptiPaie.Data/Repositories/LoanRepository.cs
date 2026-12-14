using System;
using System.Collections.Generic;
using System.Linq;
using Dapper;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>
    /// Dapper persistence for <see cref="Loan"/> and <see cref="LoanRepayment"/>.
    /// Company-scoped queries join the shared Employees table rather than storing a
    /// company id here, so there is a single source of truth for who belongs where.
    /// </summary>
    internal sealed class LoanRepository : RepositoryBase, ILoanRepository
    {
        public LoanRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public Loan GetById(long id)
        {
            return Connection.QuerySingleOrDefault<Loan>(
                "SELECT * FROM Loans WHERE Id = @id AND IsDeleted = 0;",
                new { id }, Transaction);
        }

        public IEnumerable<Loan> GetByEmployee(long employeeId)
        {
            return Connection.Query<Loan>(
                "SELECT * FROM Loans WHERE EmployeeId = @employeeId AND IsDeleted = 0 " +
                "ORDER BY StartYear DESC, StartMonth DESC, Id DESC;",
                new { employeeId }, Transaction);
        }

        public IEnumerable<Loan> GetByCompany(long companyId)
        {
            return Connection.Query<Loan>(
                "SELECT l.* FROM Loans l " +
                "INNER JOIN Employees e ON e.Id = l.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND e.IsDeleted = 0 AND l.IsDeleted = 0 " +
                "ORDER BY l.Status, e.LastNameFr, e.FirstNameFr, l.Id DESC;",
                new { companyId }, Transaction);
        }

        public LoanPortfolio GetActivePortfolio(long companyId)
        {
            // ONE flat query: every active loan of the company joined to its LEDGER movements (0048).
            // Money is stored as invariant TEXT, so a SQL SUM would be REAL-lossy — we fold the exact
            // decimals in memory with the ledger's own effect rule (LoanLedgerMath.Effect), clamped
            // at 0, exactly like LoanService. Still a single round-trip, no per-loan query.
            const string sql =
                "SELECT l.Id AS LoanId, m.Kind AS Kind, m.Amount AS Amount " +
                "FROM Loans l " +
                "INNER JOIN Employees e ON e.Id = l.EmployeeId " +
                "LEFT JOIN LoanMovements m ON m.LoanId = l.Id " +
                "WHERE e.CompanyId = @companyId AND e.IsDeleted = 0 AND l.IsDeleted = 0 AND l.Status = @active;";

            var byLoan = new Dictionary<long, decimal>();
            foreach (LoanRow row in Connection.Query<LoanRow>(sql, new { companyId, active = (int)LoanStatus.Active }, Transaction))
            {
                if (!byLoan.ContainsKey(row.LoanId)) byLoan[row.LoanId] = 0m;
                if (row.Kind.HasValue)
                {
                    byLoan[row.LoanId] += OptiPaie.Core.Payroll.LoanLedgerMath.Effect(
                        new LoanMovement { Kind = (LoanMovementKind)row.Kind.Value, Amount = row.Amount ?? 0m });
                }
            }

            decimal outstanding = 0m;
            foreach (decimal remaining in byLoan.Values) outstanding += Math.Max(0m, remaining);
            return new LoanPortfolio { ActiveCount = byLoan.Count, TotalOutstanding = outstanding };
        }

        private sealed class LoanRow
        {
            public long LoanId { get; set; }
            public long? Kind { get; set; }
            public decimal? Amount { get; set; }
        }

        public long Insert(Loan loan)
        {
            loan.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO Loans " +
                "(EmployeeId, Type, Status, Principal, MonthlyInstallment, StartYear, StartMonth, " +
                " Reason, Notes, CreatedAtUtc, UpdatedAtUtc, IsDeleted) " +
                "VALUES " +
                "(@EmployeeId, @Type, @Status, @Principal, @MonthlyInstallment, @StartYear, @StartMonth, " +
                " @Reason, @Notes, @CreatedAtUtc, @UpdatedAtUtc, @IsDeleted); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, loan, Transaction);
            loan.Id = id;
            return id;
        }

        public void Update(Loan loan)
        {
            loan.UpdatedAtUtc = DateTime.UtcNow;

            const string sql =
                "UPDATE Loans SET " +
                "EmployeeId = @EmployeeId, Type = @Type, Status = @Status, Principal = @Principal, " +
                "MonthlyInstallment = @MonthlyInstallment, StartYear = @StartYear, StartMonth = @StartMonth, " +
                "Reason = @Reason, Notes = @Notes, UpdatedAtUtc = @UpdatedAtUtc, IsDeleted = @IsDeleted, " +
                "RowVersion = RowVersion + 1 " +
                "WHERE Id = @Id AND RowVersion = @RowVersion;";

            int rows = Connection.Execute(sql, loan, Transaction);
            if (rows == 0)
            {
                throw new ConcurrencyException("Loan");
            }

            loan.RowVersion += 1;
        }

        public void SoftDelete(long id)
        {
            Connection.Execute(
                "UPDATE Loans SET IsDeleted = 1, UpdatedAtUtc = @now WHERE Id = @id;",
                new { id, now = DateTime.UtcNow }, Transaction);
        }

        // -- repayments --------------------------------------------------------

        public IEnumerable<LoanRepayment> GetRepayments(long loanId)
        {
            return Connection.Query<LoanRepayment>(
                "SELECT * FROM LoanRepayments WHERE LoanId = @loanId AND IsDeleted = 0 " +
                "ORDER BY Year, Month, Id;",
                new { loanId }, Transaction);
        }

        public LoanRepayment GetRepayment(long loanId, int year, int month)
        {
            return Connection.QuerySingleOrDefault<LoanRepayment>(
                "SELECT * FROM LoanRepayments " +
                "WHERE LoanId = @loanId AND Year = @year AND Month = @month AND IsDeleted = 0;",
                new { loanId, year, month }, Transaction);
        }

        public LoanRepayment GetRepaymentById(long id)
        {
            return Connection.QuerySingleOrDefault<LoanRepayment>(
                "SELECT * FROM LoanRepayments WHERE Id = @id AND IsDeleted = 0;",
                new { id }, Transaction);
        }

        public long InsertRepayment(LoanRepayment repayment)
        {
            repayment.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO LoanRepayments (LoanId, Year, Month, Amount, IsManual, PayslipId, CreatedAtUtc, IsDeleted) " +
                "VALUES (@LoanId, @Year, @Month, @Amount, @IsManual, @PayslipId, @CreatedAtUtc, @IsDeleted); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, repayment, Transaction);
            repayment.Id = id;
            return id;
        }

        public void SoftDeleteRepayment(long id)
        {
            Connection.Execute(
                "UPDATE LoanRepayments SET IsDeleted = 1 WHERE Id = @id;",
                new { id }, Transaction);
        }

        public IReadOnlyCollection<int> GetIssuedPeriods(long employeeId)
        {
            // Periods (packed year*12 + month-1) for which this employee has a LIVE bulletin.
            // These are the only months where a missed instalment counts as "late" — the payroll
            // for that month was actually issued, so the deduction had its chance and didn't happen.
            var set = new HashSet<int>();
            foreach (PeriodRow row in Connection.Query<PeriodRow>(
                "SELECT r.PeriodYear AS Year, r.PeriodMonth AS Month " +
                "FROM Payslips p " +
                "INNER JOIN PayrollRuns r ON r.Id = p.RunId " +
                "WHERE p.EmployeeId = @employeeId AND p.Status = 1;",
                new { employeeId }, Transaction))
            {
                set.Add((row.Year * 12) + (row.Month - 1));
            }

            return set;
        }

        private sealed class PeriodRow
        {
            public int Year { get; set; }
            public int Month { get; set; }
        }

        // -- ledger (0048) — append-only ----------------------------------------

        public IEnumerable<LoanMovement> GetMovements(long loanId)
        {
            return Connection.Query<LoanMovement>(
                "SELECT * FROM LoanMovements WHERE LoanId = @loanId ORDER BY Id;",
                new { loanId }, Transaction);
        }

        public System.DateTime? GetLedgerStartUtc()
        {
            string applied = Connection.ExecuteScalar<string>(
                "SELECT AppliedAtUtc FROM SchemaMigrations WHERE Version = 48;", null, Transaction);
            if (string.IsNullOrEmpty(applied)) return null;
            return System.DateTime.TryParseExact(applied, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out System.DateTime t)
                ? t : (System.DateTime?)null;
        }

        public IEnumerable<LoanMovement> GetMovementsByPayslip(long payslipId)
        {
            return Connection.Query<LoanMovement>(
                "SELECT * FROM LoanMovements WHERE PayslipId = @payslipId ORDER BY Id;",
                new { payslipId }, Transaction);
        }

        public IEnumerable<LoanMovement> GetMovementsByCompany(long companyId)
        {
            return Connection.Query<LoanMovement>(
                "SELECT m.* FROM LoanMovements m " +
                "INNER JOIN Loans l ON l.Id = m.LoanId " +
                "INNER JOIN Employees e ON e.Id = l.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND e.IsDeleted = 0 AND l.IsDeleted = 0 " +
                "ORDER BY m.Id;",
                new { companyId }, Transaction);
        }

        public IEnumerable<LoanRepayment> GetRepaymentsByCompany(long companyId)
        {
            return Connection.Query<LoanRepayment>(
                "SELECT p.* FROM LoanRepayments p " +
                "INNER JOIN Loans l ON l.Id = p.LoanId " +
                "INNER JOIN Employees e ON e.Id = l.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND e.IsDeleted = 0 AND l.IsDeleted = 0 AND p.IsDeleted = 0 " +
                "ORDER BY p.LoanId, p.Year, p.Month, p.Id;",
                new { companyId }, Transaction);
        }

        public IReadOnlyDictionary<long, IReadOnlyCollection<int>> GetIssuedPeriodsByCompany(long companyId)
        {
            // Same rule as GetIssuedPeriods (a LIVE bulletin of the employee for the month), for the whole company.
            var sets = new Dictionary<long, HashSet<int>>();
            foreach (EmployeePeriodRow row in Connection.Query<EmployeePeriodRow>(
                "SELECT p.EmployeeId AS EmployeeId, r.PeriodYear AS Year, r.PeriodMonth AS Month " +
                "FROM Payslips p " +
                "INNER JOIN PayrollRuns r ON r.Id = p.RunId " +
                "INNER JOIN Employees e ON e.Id = p.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND p.Status = 1;",
                new { companyId }, Transaction))
            {
                if (!sets.TryGetValue(row.EmployeeId, out HashSet<int> set)) { set = new HashSet<int>(); sets[row.EmployeeId] = set; }
                set.Add((row.Year * 12) + (row.Month - 1));
            }
            return sets.ToDictionary(kv => kv.Key, kv => (IReadOnlyCollection<int>)kv.Value);
        }

        private sealed class EmployeePeriodRow
        {
            public long EmployeeId { get; set; }
            public int Year { get; set; }
            public int Month { get; set; }
        }

        public long InsertMovement(LoanMovement movement)
        {
            if (movement.CreatedAtUtc == default(DateTime)) movement.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO LoanMovements " +
                "(LoanId, EmployeeId, Kind, Year, Month, Amount, PayslipId, InstallmentNo, InstallmentCount, BalanceAfter, Note, CreatedAtUtc) " +
                "VALUES " +
                "(@LoanId, @EmployeeId, @Kind, @Year, @Month, @Amount, @PayslipId, @InstallmentNo, @InstallmentCount, @BalanceAfter, @Note, @CreatedAtUtc); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, new
            {
                movement.LoanId,
                movement.EmployeeId,
                Kind = (int)movement.Kind,
                movement.Year,
                movement.Month,
                movement.Amount,
                movement.PayslipId,
                movement.InstallmentNo,
                movement.InstallmentCount,
                movement.BalanceAfter,
                movement.Note,
                movement.CreatedAtUtc
            }, Transaction);
            movement.Id = id;
            return id;
        }
    }
}
