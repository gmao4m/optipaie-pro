using System.Collections.Generic;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>Application operations for managing employees and their element assignments.</summary>
    public interface IEmployeeService
    {
        /// <summary>Validates and creates an employee, returning its new id.</summary>
        Result<long> Create(Employee employee);

        /// <summary>Validates and updates an employee.</summary>
        Result Update(Employee employee);

        /// <summary>
        /// 1.59.0 - gives the SAME working week to several employees in one action (one transaction, all or
        /// nothing). <paramref name="week"/> is indexed by <see cref="System.DayOfWeek"/> (0 = Sunday … 6 =
        /// Saturday); null = « comme l'entreprise » (the employee follows the company's week again). A week
        /// identical to the company's is stored as « comme l'entreprise », so it keeps following it.
        /// </summary>
        Result SetWorkWeek(long companyId, System.Collections.Generic.IReadOnlyCollection<long> employeeIds, bool[] week);

        /// <summary>1.63.0: the employee's « avec / sans contrat » rows, oldest first (empty = « avec contrat »).</summary>
        IReadOnlyList<EmployeeContractKind> GetContractKinds(long employeeId);

        /// <summary>1.63.0: for every employee of a company, true when he is « sans contrat » in that month.</summary>
        IReadOnlyDictionary<long, bool> WithoutContractIn(long companyId, int year, int month);

        /// <summary>1.73.0: every employee's contract-kind history of one company in ONE read (employee id → his
        /// periods, oldest first). An employee with no row is absent from the dictionary.</summary>
        IReadOnlyDictionary<long, IReadOnlyList<EmployeeContractKind>> GetContractKindsByEmployee(long companyId);

        /// <summary>
        /// 1.63.0: makes the employee « avec » or « sans contrat » from the first day of a month, forward only.
        /// Refused when that month or a later one already has a saved payslip for him: a paid month never changes.
        /// </summary>
        Result SetContractKind(long employeeId, bool withoutContract, int fromYear, int fromMonth);

        /// <summary>1.63.0: the last month with a saved payslip for him (first day of that month), or null.</summary>
        System.DateTime? LastPaidMonth(long employeeId);

        /// <summary>1.66.1: what the import left to check on his card (empty when nothing), shown when the card opens.</summary>
        string ToCheck(long employeeId);

        /// <summary>1.66.1: the card was saved - what the import left to check is no longer shown.</summary>
        void ClearToCheck(long employeeId);

        /// <summary>« Supprimer définitivement » (1.67.0): erases the employee and everything he produced. Never refused
        /// because of what he has; kept 30 days in the bin.</summary>
        Result Delete(long id);

        /// <summary>The same for several at once: all of them, or none.</summary>
        Result Delete(System.Collections.Generic.IReadOnlyCollection<long> ids);

        /// <summary>What he has, for the sentence shown before the delete.</summary>
        OptiPaie.Core.Dtos.EmployeeOwned GetOwned(long id);

        /// <summary>The 30-day bin of a company, newest first (older lines are removed first).</summary>
        System.Collections.Generic.IReadOnlyList<OptiPaie.Core.Dtos.EmployeeBinEntry> GetBin(long companyId);

        /// <summary>Puts him back with everything he had.</summary>
        Result RestoreFromBin(long binId);

        /// <summary>Removes one line of the bin for good.</summary>
        Result DeleteFromBin(long binId);

        /// <summary>Removes the lines older than 30 days.</summary>
        void PurgeBin();

        /// <summary>Returns an employee by id, or null.</summary>
        Employee Get(long id);

        /// <summary>Returns the employees of a company.</summary>
        IReadOnlyList<Employee> GetByCompany(long companyId, bool includeInactive = true);

        /// <summary>Returns the element assignments of an employee.</summary>
        IReadOnlyList<EmployeeElement> GetElements(long employeeId);

        /// <summary>Assigns a payroll element to an employee, returning the assignment id.</summary>
        Result<long> AssignElement(EmployeeElement assignment);

        /// <summary>Updates an existing element assignment.</summary>
        Result UpdateElement(EmployeeElement assignment);

        /// <summary>Removes an element assignment.</summary>
        Result RemoveElement(long employeeElementId);
    }
}
