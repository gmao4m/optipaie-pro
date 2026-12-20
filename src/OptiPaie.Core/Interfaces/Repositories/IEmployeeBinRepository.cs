using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>
    /// Erases an employee completely - every row of every table that is his - into the 30-day bin, and puts him
    /// back from it (1.67.0). Always inside the caller's transaction.
    /// </summary>
    public interface IEmployeeBinRepository
    {
        EmployeeOwned GetOwned(long employeeId);

        /// <summary>Rows per table that are his (nothing is changed). The same plan drives the erase.</summary>
        IReadOnlyList<TableRows> CountRows(long employeeId);

        /// <summary>Erases him; returns rows per table. <paramref name="keepInBin"/> false = no way back (an online user's own copy).</summary>
        IReadOnlyList<TableRows> Erase(long employeeId, string by, DateTime nowUtc, bool keepInBin);

        IReadOnlyList<EmployeeBinEntry> GetBin(long companyId);

        EmployeeBinEntry GetEntry(long binId);

        /// <summary>The (year, month, covers-from, covers-to) of the active payslips kept in a bin line.</summary>
        IReadOnlyList<(int Year, int Month, DateTime? From, DateTime? To)> GetBinPayslips(long binId);

        /// <summary>Puts every row back and removes the bin line.</summary>
        BinRestoreProblem Restore(long binId);

        /// <summary>Removes one bin line for good.</summary>
        void Purge(long binId);

        /// <summary>Removes the bin lines older than <paramref name="beforeUtc"/>; returns how many.</summary>
        int PurgeOlderThan(DateTime beforeUtc);
    }
}
