using System.Collections.Generic;
using System.Linq;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Services.Validation;

namespace OptiPaie.Services
{
    /// <summary>Manages companies: validation, then persistence via the unit of work.</summary>
    public sealed class CompanyService : ICompanyService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IValidator<Company> _validator;
        private readonly IAccessContext _access;

        public CompanyService(IUnitOfWorkFactory unitOfWorkFactory, IValidator<Company> validator, IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _validator = Guard.AgainstNull(validator, nameof(validator));
            _access = access;
        }

        public Result<long> Create(Company company)
        {
            AccessPolicy.Require(_access, Permission.ManageCompanies);
            ValidationResult validation = _validator.Validate(company);
            if (!validation.IsValid)
            {
                return validation.ToFailure<long>();
            }

            return Insert(company);
        }

        public Result<long> CreateFromName(string name)
        {
            AccessPolicy.Require(_access, Permission.ManageCompanies);
            string n = (name ?? string.Empty).Trim();
            if (n.Length == 0)
            {
                return Result.Fail<long>("Le nom de l'entreprise est obligatoire. / اسم المؤسسة إجباري.", ErrorCodes.CompanyNameRequired);
            }

            return Insert(new Company { NameFr = n, NameAr = n });
        }

        private Result<long> Insert(Company company)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                long id = uow.Companies.Insert(company);

                // A company created from 1.48 on starts with the Algerian leave rules: sick and maternity
                // days paid by the CNAS (the employer withholds them), and the first month of recruitment
                // counted only with more than 15 working days (loi 90-11 art. 44). Existing companies are
                // never touched: their missing setting keeps today's behaviour.
                uow.AppSettings.Upsert("Leave.StrictCnasTreatment." + id.ToString(System.Globalization.CultureInfo.InvariantCulture), "1");
                uow.AppSettings.Upsert("Leave.FirstMonthRuleArt44." + id.ToString(System.Globalization.CultureInfo.InvariantCulture), "1");
                return Result.Ok(id);
            }
        }

        public Result Update(Company company)
        {
            AccessPolicy.Require(_access, Permission.ManageCompanies);
            ValidationResult validation = _validator.Validate(company);
            if (!validation.IsValid)
            {
                return validation.ToFailure();
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Companies.ExistsById(company.Id))
                {
                    return Result.Fail("Entreprise introuvable.", ErrorCodes.NotFound);
                }

                try
                {
                    uow.Companies.Update(company);
                }
                catch (ConcurrencyException)
                {
                    return Result.Fail(ConcurrencyException.UserMessage, ErrorCodes.Concurrency);
                }
                return Result.Ok();
            }
        }

        public Result Delete(long id)
        {
            AccessPolicy.Require(_access, Permission.ManageCompanies);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Companies.ExistsById(id))
                {
                    return Result.Fail("Entreprise introuvable.", ErrorCodes.NotFound);
                }

                // Never make a whole client file disappear. Refuse the deletion while the company
                // still holds employees (and therefore their payslips, declarations and history);
                // an employee that has any payslip can't be removed either (see EmployeeService), so
                // the employee count is the single, honest gate. Message is bilingual FR/AR.
                int employees = uow.Employees.GetByCompany(id, true).Count();
                if (employees > 0)
                {
                    return Result.Fail(
                        "Impossible de supprimer cette entreprise : elle contient encore " + employees +
                        " employé(s) et leur historique (bulletins, déclarations). Supprimez ou déplacez d'abord les employés.\n" +
                        "لا يمكن حذف هذه المؤسسة: فهي لا تزال تحتوي على " + employees +
                        " موظّف(ين) وسجلّاتهم (كشوف الأجور، التصريحات). احذف الموظفين أو انقلهم أولاً.",
                        "Company_HasDependencies");
                }

                uow.Companies.SoftDelete(id);
                return Result.Ok();
            }
        }

        public Company Get(long id)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Companies.GetById(id);
            }
        }

        public IReadOnlyList<Company> GetAll()
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Companies.GetAll().ToList();
            }
        }
    }
}
