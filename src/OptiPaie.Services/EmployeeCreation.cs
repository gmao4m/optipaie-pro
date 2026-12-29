using System;
using System.Linq;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Primitives;
using OptiPaie.Services.Validation;

namespace OptiPaie.Services
{
    /// <summary>
    /// The single validated + audited employee-creation path, operating on a GIVEN unit of
    /// work so it can run standalone (<see cref="EmployeeService.Create"/>) OR as one step of a
    /// larger atomic transaction (recruitment's <c>Hire</c>). This is how a hire goes through
    /// the exact same validation and audit as any other employee creation, while staying inside
    /// one transaction that rolls back as a whole on any failure.
    /// </summary>
    internal static class EmployeeCreation
    {
        public const string FrenchNameNeeded =
            "Écrivez le nom et le prénom en lettres françaises : le bulletin de paie est toujours en français. / اكتب اللقب والاسم بالحروف الفرنسية: كشف الراتب يُطبع دائمًا بالفرنسية.";

        public static Result<long> InsertValidated(
            IUnitOfWork uow, Employee employee, IValidator<Employee> validator, IAuditSink audit, bool arabicNameStandsIn = false)
        {
            ValidationResult validation = validator.Validate(employee);
            if (!validation.IsValid)
            {
                return validation.ToFailure<long>();
            }

            // 1.65.0 (owner's rule): the payslip is always French, so a NEW employee needs the name in French letters.
            // Employees already saved keep working as they are; their card asks for it the next time it is opened.
            // 1.66.1: the employee import is the one exception - a file written only in Arabic creates the employee,
            // and his card carries « write the name in French » until it is done (EmployeeToCheck).
            if (employee.FrenchNameIsArabic() && !arabicNameStandsIn)
            {
                return Result.Fail<long>(FrenchNameNeeded, ErrorCodes.EmployeeFrenchNameInArabic);
            }

            if (!uow.Companies.ExistsById(employee.CompanyId))
            {
                return Result.Fail<long>("Entreprise introuvable.", ErrorCodes.EmployeeCompanyNotFound);
            }

            long id = uow.Employees.Insert(employee);
            (audit ?? NullAuditSink.Instance).Record(
                "Employee", id, AuditAction.Created,
                "Employé créé : " + (employee.LastNameFr + " " + employee.FirstNameFr).Trim());
            return Result.Ok(id);
        }

        /// <summary>
        /// Idempotently creates the draft contract for a fresh hire on the SAME unit of work
        /// (recruitment's hire). No end date is invented: a fixed-term end is typed by the user.
        /// </summary>
        public static Result<long> InsertDraftContract(IUnitOfWork uow, long employeeId, Employee employee)
        {
            return InsertContract(uow, employeeId, employee, null, active: false, audit: null);
        }

        /// <summary>
        /// Creates the contract of a fresh hire on the SAME unit of work: ACTIVE (paid from the first month,
        /// nothing to finish on a second screen) or a draft when asked. A CDD needs its end date to be
        /// active; it is never defaulted. Returns the existing contract id if one is already present.
        /// </summary>
        public static Result<long> InsertContract(IUnitOfWork uow, long employeeId, Employee employee,
            DateTime? endDate, bool active, IAuditSink audit)
        {
            EmploymentContract existing = uow.Contracts.GetByEmployee(employeeId).FirstOrDefault();
            if (existing != null)
            {
                return Result.Ok(existing.Id);
            }

            if (active && employee.ContractType == ContractType.Cdd && !endDate.HasValue)
            {
                return Result.Fail<long>(ContractRules.CddEndRequiredMessage, ContractRules.CddEndRequiredCode);
            }

            DateTime start = employee.HireDate == default(DateTime) ? DateTime.Today : employee.HireDate;
            var contract = new EmploymentContract
            {
                EmployeeId = employeeId,
                Type = employee.ContractType,
                Status = active ? ContractStatus.Active : ContractStatus.Draft,
                Position = employee.Poste,
                BaseSalary = employee.BaseSalary,
                StartDate = start,
                EndDate = employee.ContractType == ContractType.Cdi ? (DateTime?)null : endDate,
                TrialPeriodDays = 0
            };

            long id = uow.Contracts.Insert(contract);
            if (active)
            {
                (audit ?? NullAuditSink.Instance).Record("Contract", id, AuditAction.Created,
                    "Contrat en vigueur créé avec l'employé : " + (employee.LastNameFr + " " + employee.FirstNameFr).Trim());
            }
            return Result.Ok(id);
        }
    }

    /// <summary>The one CDD rule shared by the form, the import and activation.</summary>
    public static class ContractRules
    {
        public const string CddEndRequiredCode = "Contract_CddEndRequired";
        public const string CddEndRequiredMessage =
            "La date de fin est obligatoire pour un CDD. / تاريخ نهاية العقد إجباري لعقد محدد المدة.";
    }
}
