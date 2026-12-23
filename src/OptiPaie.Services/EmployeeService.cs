using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Constants;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;
using OptiPaie.Services.Validation;

namespace OptiPaie.Services
{
    /// <summary>Manages employees and their payroll element assignments.</summary>
    public sealed class EmployeeService : IEmployeeService
    {
        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IValidator<Employee> _validator;
        private readonly IAccessContext _access;

        public EmployeeService(IUnitOfWorkFactory unitOfWorkFactory, IValidator<Employee> validator, IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _validator = Guard.AgainstNull(validator, nameof(validator));
            _access = access;
        }

        /// <summary>Audit trail (who created/changed/deleted an employee or their salary). Best-effort.</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        private static string NameOf(Employee e) => e == null ? string.Empty : (e.LastNameFr + " " + e.FirstNameFr).Trim();

        private static string SalaryValue(EmployeeElement e) =>
            e == null ? null : (e.Amount.HasValue ? e.Amount.Value.ToString("0.##", CultureInfo.InvariantCulture) : "-");

        public Result<long> Create(Employee employee)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            // The single validated + audited creation path (shared with recruitment's Hire).
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return EmployeeCreation.InsertValidated(uow, employee, _validator, Audit);
            }
        }

        public Result Update(Employee employee)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            ValidationResult validation = _validator.Validate(employee);
            if (!validation.IsValid)
            {
                return validation.ToFailure();
            }

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Employees.ExistsById(employee.Id))
                {
                    return Result.Fail("Employé introuvable.", ErrorCodes.NotFound);
                }

                if (!uow.Companies.ExistsById(employee.CompanyId))
                {
                    return Result.Fail("Entreprise introuvable.", ErrorCodes.EmployeeCompanyNotFound);
                }

                try
                {
                    uow.Employees.Update(employee);
                }
                catch (ConcurrencyException)
                {
                    return Result.Fail(ConcurrencyException.UserMessage, ErrorCodes.Concurrency);
                }

                Audit.Record("Employee", employee.Id, AuditAction.Updated, "Employé modifié : " + NameOf(employee));
                return Result.Ok();
            }
        }

        /// <summary>1.63.0: who changes an employee's « avec / sans contrat » (session user or owner); best-effort.</summary>
        public Func<string> ActorProvider { get; set; }

        private string ResolveActor()
        {
            try { return ActorProvider?.Invoke(); }
            catch { return null; }
        }

        public IReadOnlyList<EmployeeContractKind> GetContractKinds(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Employees.GetContractKinds(employeeId);
            }
        }

        public IReadOnlyDictionary<long, bool> WithoutContractIn(long companyId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Employees.GetContractKindsForCompany(companyId)
                    .GroupBy(k => k.EmployeeId)
                    .ToDictionary(g => g.Key, g => EmployeeContractKind.IsWithoutContract(g, year, month));
            }
        }

        public DateTime? LastPaidMonth(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return LastPaidMonth(uow, employeeId);
            }
        }

        public string ToCheck(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.AppSettings.Get(EmployeeToCheck.Key(employeeId))?.SettingValue ?? string.Empty;
            }
        }

        public void ClearToCheck(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (string.IsNullOrEmpty(uow.AppSettings.Get(EmployeeToCheck.Key(employeeId))?.SettingValue)) return;
                uow.AppSettings.Upsert(EmployeeToCheck.Key(employeeId), string.Empty);
            }
        }

        private static DateTime? LastPaidMonth(IUnitOfWork uow, long employeeId)
        {
            DateTime? lastPaid = null;
            foreach (Payslip p in uow.Payslips.GetByEmployee(employeeId))
            {
                if (p.Status != PayslipStatus.Active) continue;
                PayrollRun run = uow.PayrollRuns.GetById(p.RunId);
                if (run == null) continue;
                var month = new DateTime(run.PeriodYear, run.PeriodMonth, 1);
                if (!lastPaid.HasValue || month > lastPaid.Value) lastPaid = month;
            }
            return lastPaid;
        }

        public Result SetContractKind(long employeeId, bool withoutContract, int fromYear, int fromMonth)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            if (fromYear < 2000 || fromYear > 2100 || fromMonth < 1 || fromMonth > 12)
                return Result.Fail("Choisissez le mois. / اختر الشهر.", "Employee_KindMonthInvalid");
            var from = new DateTime(fromYear, fromMonth, 1);

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee e = uow.Employees.GetById(employeeId);
                if (e == null || e.IsDeleted)
                    return Result.Fail("Employé introuvable. / الموظف غير موجود.", ErrorCodes.NotFound);

                List<EmployeeContractKind> kinds = uow.Employees.GetContractKinds(employeeId).ToList();
                // Nothing to write when that month already has this kind and no later row says otherwise.
                bool laterRows = kinds.Any(k => k.FromDate.Date > from);
                if (!laterRows && EmployeeContractKind.IsWithoutContract(kinds, fromYear, fromMonth) == withoutContract)
                    return Result.Ok();

                // Forward only: a month that already has a saved payslip for him never changes - neither
                // the payslip, nor its reprint, nor a declaration built from it.
                DateTime? lastPaid = LastPaidMonth(uow, employeeId);
                if (lastPaid.HasValue && from <= lastPaid.Value)
                {
                    string paid = lastPaid.Value.ToString("MM/yyyy", CultureInfo.InvariantCulture);
                    return Result.Fail(
                        "Le mois " + paid + " est déjà payé pour cet employé : choisissez un mois après " + paid + ". "
                        + "/ شهر " + paid + " مدفوع لهذا الموظف: اختر شهرًا بعد " + paid + ".",
                        "Employee_KindMonthPaid");
                }

                uow.BeginTransaction();
                try
                {
                    uow.Employees.InsertContractKind(new EmployeeContractKind
                    {
                        EmployeeId = employeeId,
                        FromDate = from,
                        WithoutContract = withoutContract,
                        CreatedBy = ResolveActor()
                    });
                    uow.Commit();
                }
                catch (Exception)
                {
                    uow.Rollback();
                    return Result.Fail("Erreur lors de l'enregistrement. / خطأ أثناء الحفظ.", "Employee_KindSaveFailed");
                }

                Audit.Record("Employee", employeeId, AuditAction.Updated,
                    (withoutContract ? "Sans contrat" : "Avec contrat") + " à partir de " + from.ToString("MM/yyyy", CultureInfo.InvariantCulture)
                    + " : " + NameOf(e),
                    EmployeeContractKind.IsWithoutContract(kinds, fromYear, fromMonth) ? "Sans contrat" : "Avec contrat",
                    withoutContract ? "Sans contrat" : "Avec contrat");
                return Result.Ok();
            }
        }

        public Result SetWorkWeek(long companyId, IReadOnlyCollection<long> employeeIds, bool[] week)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            if (employeeIds == null || employeeIds.Count == 0)
                return Result.Fail("Choisissez au moins un employé. / اختر موظفًا واحدًا على الأقل.", "Employee_WeekNoneSelected");
            if (week != null && (week.Length != 7 || !week.Any(d => d)))
                return Result.Fail("Choisissez au moins un jour travaillé. / اختر يوم عمل واحدًا على الأقل.", "Employee_WeekNoDay");

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                CompanyWorkCalendar company = uow.WorkCalendar.GetByCompany(companyId) ?? new CompanyWorkCalendar { CompanyId = companyId };
                bool sameAsCompany = week == null || Enumerable.Range(0, 7).All(i => week[i] == company.IsWorkDay((DayOfWeek)i));

                var changed = new List<Employee>();
                foreach (long id in employeeIds.Distinct())
                {
                    Employee e = uow.Employees.GetById(id);
                    if (e == null || e.IsDeleted || e.CompanyId != companyId)
                        return Result.Fail("Employé introuvable. / الموظف غير موجود.", ErrorCodes.NotFound);

                    if (sameAsCompany)
                    {
                        if (!e.UsesOwnSchedule) continue;
                        e.UsesOwnSchedule = false;
                    }
                    else
                    {
                        if (e.UsesOwnSchedule && e.SchedSun == week[0] && e.SchedMon == week[1] && e.SchedTue == week[2] && e.SchedWed == week[3]
                            && e.SchedThu == week[4] && e.SchedFri == week[5] && e.SchedSat == week[6]) continue;
                        e.UsesOwnSchedule = true;
                        e.SchedSun = week[0]; e.SchedMon = week[1]; e.SchedTue = week[2]; e.SchedWed = week[3];
                        e.SchedThu = week[4]; e.SchedFri = week[5]; e.SchedSat = week[6];
                    }
                    changed.Add(e);
                }

                if (changed.Count == 0) return Result.Ok();

                uow.BeginTransaction();
                try
                {
                    foreach (Employee e in changed) uow.Employees.Update(e);
                    uow.Commit();
                }
                catch (ConcurrencyException)
                {
                    uow.Rollback();
                    return Result.Fail(ConcurrencyException.UserMessage, ErrorCodes.Concurrency);
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                foreach (Employee e in changed)
                {
                    Audit.Record("Employee", e.Id, AuditAction.Updated, "Semaine de travail : " + NameOf(e)
                        + (e.UsesOwnSchedule ? " — " + WeekText(e) : " — comme l'entreprise"));
                }
                return Result.Ok();
            }
        }

        private static string WeekText(Employee e)
        {
            var days = new List<string>();
            if (e.SchedSun) days.Add("dim"); if (e.SchedMon) days.Add("lun"); if (e.SchedTue) days.Add("mar"); if (e.SchedWed) days.Add("mer");
            if (e.SchedThu) days.Add("jeu"); if (e.SchedFri) days.Add("ven"); if (e.SchedSat) days.Add("sam");
            return string.Join(" ", days);
        }

        public Result Delete(long id)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                Employee existing = uow.Employees.GetById(id);
                if (existing == null)
                {
                    return Result.Fail("Employé introuvable.", ErrorCodes.NotFound);
                }

                // An employee that has any payslip carries CNAS declaration history: deleting them
                // (soft-delete hides them from GetByCompany) makes the DAS skip their payslips while
                // the DAC still counts them, corrupting the annual cross-check. Refuse; the user marks
                // a departure with an exit date instead (which keeps the payslips declarable).
                if (uow.Payslips.HasAnyByEmployee(id))
                {
                    return Result.Fail(
                        "Impossible de supprimer cet employé : il possède des bulletins de paie (historique CNAS/DAS). " +
                        "Renseignez plutôt sa date de sortie.\n" +
                        "لا يمكن حذف هذا الموظف لأنّ له كشوف أجور (سجلّ CNAS/DAS). ضع تاريخ مغادرته بدلاً من حذفه.",
                        "Employee_HasPayslips");
                }

                // 1.50.0: never leave records behind. An employee with any history (loans, leave,
                // attendance, equipment, documents…) is kept - his exit date is set instead.
                IReadOnlyList<string> history = uow.Employees.HistoryKinds(id);
                if (history.Count > 0)
                {
                    return Result.Fail(
                        "Impossible de supprimer cet employé : il a déjà un historique (" + string.Join(", ", history.Select(h => h.Split('·')[0].Trim())) + "). " +
                        "Renseignez plutôt sa date de sortie.\n" +
                        "لا يمكن حذف هذا الموظف لأنّ له سجلًّا (" + string.Join("، ", history.Select(h => h.Split('·')[1].Trim())) + "). ضع تاريخ مغادرته بدلاً من حذفه.",
                        "Employee_HasHistory");
                }

                // Nothing else to keep: the draft contract made with the employee goes with him.
                uow.BeginTransaction();
                try
                {
                    foreach (EmploymentContract draft in uow.Contracts.GetByEmployee(id).Where(c => c.Status == ContractStatus.Draft).ToList())
                        uow.Contracts.SoftDelete(draft.Id);
                    uow.Employees.SoftDelete(id);
                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }

                Audit.Record("Employee", id, AuditAction.Deleted, "Employé supprimé : " + NameOf(existing));
                return Result.Ok();
            }
        }

        public Employee Get(long id)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Employees.GetById(id);
            }
        }

        public IReadOnlyList<Employee> GetByCompany(long companyId, bool includeInactive = true)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.Employees.GetByCompany(companyId, includeInactive).ToList();
            }
        }

        public IReadOnlyList<EmployeeElement> GetElements(long employeeId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                return uow.EmployeeElements.GetByEmployee(employeeId).ToList();
            }
        }

        public Result<long> AssignElement(EmployeeElement assignment)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            Guard.AgainstNull(assignment, nameof(assignment));

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                if (!uow.Employees.ExistsById(assignment.EmployeeId))
                {
                    return Result.Fail<long>("Employé introuvable.", ErrorCodes.EmployeeElementEmployeeNotFound);
                }

                if (!uow.PayrollElements.ExistsById(assignment.ElementId))
                {
                    return Result.Fail<long>("Rubrique introuvable.", ErrorCodes.EmployeeElementElementNotFound);
                }

                if (uow.EmployeeElements.GetByEmployeeAndElement(assignment.EmployeeId, assignment.ElementId) != null)
                {
                    return Result.Fail<long>("Cette rubrique est déjà affectée à l'employé.", ErrorCodes.EmployeeElementDuplicate);
                }

                long id = uow.EmployeeElements.Insert(assignment);
                Audit.Record("Salary", assignment.EmployeeId, AuditAction.Created,
                    "Rubrique de salaire affectée", null, SalaryValue(assignment));
                return Result.Ok(id);
            }
        }

        public Result UpdateElement(EmployeeElement assignment)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            Guard.AgainstNull(assignment, nameof(assignment));

            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                EmployeeElement existing = uow.EmployeeElements.GetById(assignment.Id);
                if (existing == null)
                {
                    return Result.Fail("Affectation introuvable.", ErrorCodes.NotFound);
                }

                uow.EmployeeElements.Update(assignment);
                Audit.Record("Salary", existing.EmployeeId, AuditAction.Updated,
                    "Rubrique de salaire modifiée", SalaryValue(existing), SalaryValue(assignment));
                return Result.Ok();
            }
        }

        public Result RemoveElement(long employeeElementId)
        {
            AccessPolicy.Require(_access, Permission.EditEmployees);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                EmployeeElement existing = uow.EmployeeElements.GetById(employeeElementId);
                if (existing == null)
                {
                    return Result.Fail("Affectation introuvable.", ErrorCodes.NotFound);
                }

                uow.EmployeeElements.Delete(employeeElementId);
                Audit.Record("Salary", existing.EmployeeId, AuditAction.Deleted,
                    "Rubrique de salaire retirée", SalaryValue(existing), null);
                return Result.Ok();
            }
        }
    }
}
