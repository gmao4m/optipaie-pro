using System;
using System.Collections.Generic;

namespace OptiPaie.Core.Dtos
{
    /// <summary>What an employee owns, as shown in the sentence before « Supprimer définitivement » (1.67.0).</summary>
    public sealed class EmployeeOwned
    {
        public long EmployeeId { get; set; }
        public string Name { get; set; }
        public int Contracts { get; set; }
        public int Payslips { get; set; }
        public int AttendanceDays { get; set; }
        public int LeaveRequests { get; set; }
        /// <summary>Loans and advances together; <see cref="Advances"/> of them are advances.</summary>
        public int Loans { get; set; }
        public int Advances { get; set; }
        public int Certificates { get; set; }
        public int Assets { get; set; }
        public int Evaluations { get; set; }
        public int Trainings { get; set; }

        /// <summary>The months already paid he appears in (first day of each): their totals will change.</summary>
        public List<DateTime> PaidMonths { get; set; } = new List<DateTime>();
    }

    /// <summary>One line of the 30-day bin.</summary>
    public sealed class EmployeeBinEntry
    {
        public long Id { get; set; }
        public long CompanyId { get; set; }
        public long EmployeeId { get; set; }
        public string Name { get; set; }
        /// <summary>The counts shown before the delete, as JSON (<see cref="EmployeeOwned"/>).</summary>
        public string Counts { get; set; }
        /// <summary><see cref="Counts"/>, read.</summary>
        public EmployeeOwned Owned { get; set; }
        public string DeletedBy { get; set; }
        public DateTime DeletedAtUtc { get; set; }
    }

    /// <summary>Why a bin line could not be put back. <see cref="None"/> = it was.</summary>
    public enum BinRestoreProblem { None, NotFound, CompanyGone, PeriodChanged }
}
