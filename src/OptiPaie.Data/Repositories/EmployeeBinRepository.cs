using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dapper;
using Newtonsoft.Json.Linq;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Data.Context;

namespace OptiPaie.Data.Repositories
{
    internal sealed class EmployeeBinRepository : RepositoryBase, IEmployeeBinRepository
    {
        private const string Lines = "SELECT Id, CompanyId, EmployeeId, Name, Counts, DeletedBy, DeletedAtUtc FROM EmployeeBin ";

        public EmployeeBinRepository(UnitOfWork unitOfWork) : base(unitOfWork) { }

        public EmployeeOwned GetOwned(long employeeId) => EmployeeEraser.Owned(Connection, Transaction, employeeId);

        public IReadOnlyList<TableRows> CountRows(long employeeId) => EmployeeEraser.Count(Connection, Transaction, employeeId);

        public IReadOnlyList<TableRows> Erase(long employeeId, string by, DateTime nowUtc, bool keepInBin) =>
            EmployeeEraser.Erase(Connection, Transaction, employeeId, by, nowUtc, keepInBin);

        public IReadOnlyList<EmployeeBinEntry> GetBin(long companyId) =>
            Connection.Query<EmployeeBinEntry>(Lines + "WHERE CompanyId = @companyId ORDER BY DeletedAtUtc DESC, Id DESC;", new { companyId }, Transaction).Select(Read).ToList();

        public EmployeeBinEntry GetEntry(long binId) =>
            Read(Connection.QuerySingleOrDefault<EmployeeBinEntry>(Lines + "WHERE Id = @binId;", new { binId }, Transaction));

        private static EmployeeBinEntry Read(EmployeeBinEntry e)
        {
            if (e != null) e.Owned = Newtonsoft.Json.JsonConvert.DeserializeObject<EmployeeOwned>(e.Counts);
            return e;
        }

        public IReadOnlyList<(int Year, int Month, DateTime? From, DateTime? To)> GetBinPayslips(long binId)
        {
            var list = new List<(int, int, DateTime?, DateTime?)>();
            JToken rows = EmployeeEraser.Content(Connection, Transaction, binId)?["rows"];
            if (rows?["Payslips"] == null || rows["PayrollRuns"] == null) return list;

            IEnumerable<Dictionary<string, string>> Read(string table)
            {
                List<string> cols = rows[table]["cols"].Select(x => (string)x).ToList();
                foreach (JToken r in rows[table]["rows"]) yield return cols.Select((c, i) => (c, (string)r[i])).ToDictionary(x => x.c, x => x.Item2);
            }
            DateTime? Day(Dictionary<string, string> r, string col) =>
                r.TryGetValue(col, out string s) && s.Length >= 12 && DateTime.TryParseExact(s.Substring(1, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d)
                    ? d : (DateTime?)null;

            Dictionary<string, Dictionary<string, string>> runs = Read("PayrollRuns").ToDictionary(r => r["Id"]);
            foreach (Dictionary<string, string> p in Read("Payslips").Where(x => x["Status"] == "1" && runs.ContainsKey(x["RunId"])))
                list.Add((int.Parse(runs[p["RunId"]]["PeriodYear"]), int.Parse(runs[p["RunId"]]["PeriodMonth"]), Day(p, "CoversFrom"), Day(p, "CoversTo")));
            return list;
        }

        public BinRestoreProblem Restore(long binId) => EmployeeEraser.Restore(Connection, Transaction, binId);

        public void Purge(long binId) => Connection.Execute("DELETE FROM EmployeeBin WHERE Id = @binId;", new { binId }, Transaction);

        public int PurgeOlderThan(DateTime beforeUtc) =>
            Connection.Execute("DELETE FROM EmployeeBin WHERE DeletedAtUtc < @before;",
                new { before = beforeUtc.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture) }, Transaction);
    }
}
