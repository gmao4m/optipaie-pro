using System;
using System.Collections.Generic;
using Dapper;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>Dapper-based persistence for <see cref="Employee"/>.</summary>
    internal sealed class EmployeeRepository : RepositoryBase, IEmployeeRepository
    {
        public EmployeeRepository(UnitOfWork unitOfWork) : base(unitOfWork)
        {
        }

        public Employee GetById(long id)
        {
            return Connection.QuerySingleOrDefault<Employee>(
                "SELECT * FROM Employees WHERE Id = @id;",
                new { id }, Transaction);
        }

        public IEnumerable<Employee> GetByCompany(long companyId, bool includeInactive = true)
        {
            return Connection.Query<Employee>(
                "SELECT * FROM Employees " +
                "WHERE CompanyId = @companyId AND IsDeleted = 0 AND (@inc = 1 OR IsActive = 1) " +
                "ORDER BY LastNameFr, FirstNameFr;",
                new { companyId, inc = includeInactive ? 1 : 0 }, Transaction);
        }

        public long Insert(Employee employee)
        {
            employee.CreatedAtUtc = DateTime.UtcNow;

            const string sql =
                "INSERT INTO Employees " +
                "(CompanyId, LastNameFr, LastNameAr, FirstNameFr, FirstNameAr, Gender, Nss, NationalId, " +
                " BirthDate, BirthPlace, HireDate, ExitDate, Category, Department, Poste, ContractType, MaritalStatus, Dependents, " +
                " BaseSalary, PaymentMode, Rib, Address, IsActive, CreatedAtUtc, UpdatedAtUtc, IsDeleted, " +
                " UsesOwnSchedule, SchedMon, SchedTue, SchedWed, SchedThu, SchedFri, SchedSat, SchedSun) " +
                "VALUES " +
                "(@CompanyId, @LastNameFr, @LastNameAr, @FirstNameFr, @FirstNameAr, @Gender, @Nss, @NationalId, " +
                " @BirthDate, @BirthPlace, @HireDate, @ExitDate, @Category, @Department, @Poste, @ContractType, @MaritalStatus, @Dependents, " +
                " @BaseSalary, @PaymentMode, @Rib, @Address, @IsActive, @CreatedAtUtc, @UpdatedAtUtc, @IsDeleted, " +
                " @UsesOwnSchedule, @SchedMon, @SchedTue, @SchedWed, @SchedThu, @SchedFri, @SchedSat, @SchedSun); " +
                "SELECT last_insert_rowid();";

            long id = Connection.ExecuteScalar<long>(sql, employee, Transaction);
            employee.Id = id;
            return id;
        }

        public void Update(Employee employee)
        {
            employee.UpdatedAtUtc = DateTime.UtcNow;

            // Optimistic concurrency: only write when the stored RowVersion still equals the one the
            // editor loaded, and bump it. 0 rows => another user saved first (or the row was removed)
            // => ConcurrencyException, so their save is never silently overwritten.
            const string sql =
                "UPDATE Employees SET " +
                "CompanyId = @CompanyId, LastNameFr = @LastNameFr, LastNameAr = @LastNameAr, " +
                "FirstNameFr = @FirstNameFr, FirstNameAr = @FirstNameAr, Gender = @Gender, Nss = @Nss, " +
                "NationalId = @NationalId, BirthDate = @BirthDate, BirthPlace = @BirthPlace, HireDate = @HireDate, ExitDate = @ExitDate, " +
                "Category = @Category, Department = @Department, Poste = @Poste, ContractType = @ContractType, MaritalStatus = @MaritalStatus, " +
                "Dependents = @Dependents, BaseSalary = @BaseSalary, " +
                "PaymentMode = @PaymentMode, Rib = @Rib, Address = @Address, IsActive = @IsActive, UpdatedAtUtc = @UpdatedAtUtc, " +
                "IsDeleted = @IsDeleted, " +
                "UsesOwnSchedule = @UsesOwnSchedule, SchedMon = @SchedMon, SchedTue = @SchedTue, SchedWed = @SchedWed, " +
                "SchedThu = @SchedThu, SchedFri = @SchedFri, SchedSat = @SchedSat, SchedSun = @SchedSun, " +
                "RowVersion = RowVersion + 1 " +
                "WHERE Id = @Id AND RowVersion = @RowVersion;";

            int rows = Connection.Execute(sql, employee, Transaction);
            if (rows == 0)
            {
                throw new ConcurrencyException("Employee");
            }

            employee.RowVersion += 1;
        }

        public void SoftDelete(long id)
        {
            Connection.Execute(
                "UPDATE Employees SET IsDeleted = 1, UpdatedAtUtc = @now WHERE Id = @id;",
                new { id, now = DateTime.UtcNow }, Transaction);
        }

        public IReadOnlyList<string> HistoryKinds(long id)
        {
            // Every table that holds an employee's own records (payslips are refused earlier, with
            // their CNAS sentence). A DRAFT contract is not history: it is made with the employee.
            var checks = new[]
            {
                new { Kind = "prêts et avances · قروض وتسبيقات", Sql = "SELECT COUNT(*) FROM Loans WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "congés · عطل", Sql = "SELECT COUNT(*) FROM LeaveRequests WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "reliquat de congé · رصيد عطل", Sql = "SELECT COUNT(*) FROM LeaveOpeningBalances WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "présence · حضور", Sql = "SELECT COUNT(*) FROM AttendanceRecords WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "matériel · عتاد", Sql = "SELECT COUNT(*) FROM AssetAssignments WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "attestations · شهادات", Sql = "SELECT COUNT(*) FROM WorkCertificates WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "évaluations · تقييمات", Sql = "SELECT COUNT(*) FROM Evaluations WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "suivi du comportement · متابعة السلوك", Sql = "SELECT COUNT(*) FROM BehaviorLogs WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "formations · تكوين", Sql = "SELECT COUNT(*) FROM TrainingParticipants WHERE EmployeeId = @id AND IsDeleted = 0" },
                new { Kind = "contrat signé · عقد", Sql = "SELECT COUNT(*) FROM EmploymentContracts WHERE EmployeeId = @id AND IsDeleted = 0 AND Status <> 1" }
            };

            var kinds = new List<string>();
            foreach (var c in checks)
            {
                if (Connection.ExecuteScalar<long>(c.Sql, new { id }, Transaction) > 0) kinds.Add(c.Kind);
            }

            return kinds;
        }

        public IReadOnlyList<EmployeeContractKind> GetContractKinds(long employeeId)
        {
            return Connection.Query<EmployeeContractKind>(
                "SELECT * FROM EmployeeContractKinds WHERE EmployeeId = @employeeId ORDER BY FromDate, Id;",
                new { employeeId }, Transaction).AsList();
        }

        public IReadOnlyList<EmployeeContractKind> GetContractKindsForCompany(long companyId)
        {
            return Connection.Query<EmployeeContractKind>(
                "SELECT k.* FROM EmployeeContractKinds k JOIN Employees e ON e.Id = k.EmployeeId " +
                "WHERE e.CompanyId = @companyId ORDER BY k.EmployeeId, k.FromDate, k.Id;",
                new { companyId }, Transaction).AsList();
        }

        public long InsertContractKind(EmployeeContractKind kind)
        {
            kind.CreatedAtUtc = DateTime.UtcNow;
            kind.FromDate = new DateTime(kind.FromDate.Year, kind.FromDate.Month, 1);
            long id = Connection.ExecuteScalar<long>(
                "INSERT INTO EmployeeContractKinds (EmployeeId, FromDate, WithoutContract, CreatedAtUtc, CreatedBy) " +
                "VALUES (@EmployeeId, @FromDate, @WithoutContract, @CreatedAtUtc, @CreatedBy); SELECT last_insert_rowid();",
                new { kind.EmployeeId, kind.FromDate, WithoutContract = kind.WithoutContract ? 1 : 0, kind.CreatedAtUtc, kind.CreatedBy },
                Transaction);
            kind.Id = id;
            return id;
        }

        public bool ExistsById(long id)
        {
            return Connection.ExecuteScalar<long>(
                "SELECT COUNT(1) FROM Employees WHERE Id = @id AND IsDeleted = 0;",
                new { id }, Transaction) > 0;
        }
    }
}
