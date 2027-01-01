using System.Collections.Generic;
using System.Linq;
using Dapper;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Search;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    /// <summary>1.73.0 — global search reads. Every query is scoped to one company and uses the EmployeeId indexes.</summary>
    internal sealed class SearchRepository : RepositoryBase, ISearchRepository
    {
        public SearchRepository(UnitOfWork unitOfWork) : base(unitOfWork) { }

        public IReadOnlyList<SearchPersonRow> People(long companyId) =>
            Connection.Query<SearchPersonRow>(
                "SELECT Id, LastNameFr, FirstNameFr, LastNameAr, FirstNameAr, Nss, NationalId, Department, Poste, IsActive, ExitDate " +
                "FROM Employees WHERE CompanyId = @companyId AND IsDeleted = 0;", new { companyId }, Transaction).ToList();

        public IReadOnlyList<SearchItemRow> ItemsOf(long companyId, IReadOnlyCollection<long> employeeIds)
        {
            if (employeeIds == null || employeeIds.Count == 0) return new List<SearchItemRow>();
            var ids = employeeIds.ToArray();
            string inner =
                // 2 payslips (active only)
                "SELECT 2 AS Kind, p.Id, p.EmployeeId, 0 AS Sub, NULL AS Reference, NULL AS Day1, NULL AS Day2, CAST(p.NetSalaire AS REAL) AS Value, r.PeriodYear AS Year, r.PeriodMonth AS Month " +
                "FROM Payslips p JOIN PayrollRuns r ON r.Id = p.RunId WHERE p.EmployeeId IN @ids AND p.Status = 1 AND r.CompanyId = @companyId " +
                "UNION ALL " +
                // 3 contracts
                "SELECT 3, c.Id, c.EmployeeId, c.Type, c.Reference, CAST(c.StartDate AS TEXT), CAST(c.EndDate AS TEXT), CAST(c.BaseSalary AS REAL), 0, 0 FROM EmploymentContracts c WHERE c.EmployeeId IN @ids AND c.IsDeleted = 0 " +
                "UNION ALL " +
                // 4 leave
                "SELECT 4, l.Id, l.EmployeeId, l.Status, NULL, CAST(l.StartDate AS TEXT), CAST(l.EndDate AS TEXT), CAST(l.Days AS REAL), 0, 0 FROM LeaveRequests l WHERE l.EmployeeId IN @ids AND l.IsDeleted = 0 AND l.IsDraft = 0 " +
                "UNION ALL " +
                // 5 loans and advances
                "SELECT 5, o.Id, o.EmployeeId, o.Type, NULL, NULL, NULL, CAST(o.Principal AS REAL), o.StartYear, o.StartMonth FROM Loans o WHERE o.EmployeeId IN @ids AND o.IsDeleted = 0 " +
                "UNION ALL " +
                // 6 work certificates
                "SELECT 6, w.Id, w.EmployeeId, w.Type, w.Reference, CAST(w.IssueDate AS TEXT), NULL, 0.0, 0, 0 FROM WorkCertificates w WHERE w.EmployeeId IN @ids AND w.IsDeleted = 0";
            return Connection.Query<SearchItemRow>(inner + ";", new { ids, companyId }, Transaction).ToList();
        }

        public IReadOnlyList<SearchItemRow> ByReference(long companyId, string text)
        {
            if (string.IsNullOrWhiteSpace(text) || text.Length < 2) return new List<SearchItemRow>();
            string like = "%" + text.Replace("%", "").Replace("_", "") + "%";
            return Connection.Query<SearchItemRow>(
                "SELECT 3 AS Kind, c.Id, c.EmployeeId, c.Type AS Sub, c.Reference, CAST(c.StartDate AS TEXT) AS Day1, CAST(c.EndDate AS TEXT) AS Day2, CAST(c.BaseSalary AS REAL) AS Value, 0 AS Year, 0 AS Month " +
                "FROM EmploymentContracts c JOIN Employees e ON e.Id = c.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND c.IsDeleted = 0 AND c.Reference LIKE @like " +
                "UNION ALL " +
                "SELECT 6, w.Id, w.EmployeeId, w.Type, w.Reference, CAST(w.IssueDate AS TEXT), NULL, 0.0, 0, 0 " +
                "FROM WorkCertificates w JOIN Employees e ON e.Id = w.EmployeeId " +
                "WHERE e.CompanyId = @companyId AND w.IsDeleted = 0 AND w.Reference LIKE @like LIMIT 20;", new { companyId, like }, Transaction).ToList();
        }

        public IReadOnlyList<SearchItemRow> RunMonths(long companyId) =>
            Connection.Query<SearchItemRow>(
                "SELECT 7 AS Kind, r.Id, 0 AS EmployeeId, 0 AS Sub, NULL AS Reference, NULL AS Day1, NULL AS Day2, " +
                "(SELECT CAST(COUNT(*) AS REAL) FROM Payslips p WHERE p.RunId = r.Id AND p.Status = 1) AS Value, r.PeriodYear AS Year, r.PeriodMonth AS Month " +
                "FROM PayrollRuns r WHERE r.CompanyId = @companyId;", new { companyId }, Transaction).ToList();
    }
}
