using System;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Payroll;

namespace OptiPaie.Services
{
    /// <summary>1.67.0: the ONE place every service asks « which days belong to this pay month? » (see <see cref="PayWindow"/>).</summary>
    internal static class PayWindows
    {
        public static PayWindow Of(IUnitOfWork uow, long companyId, int year, int month) =>
            PayWindow.Of(uow.PayPeriods.GetRules(companyId), year, month);

        public static PayWindow OfEmployee(IUnitOfWork uow, long employeeId, int year, int month)
        {
            long company = uow.Employees.GetById(employeeId)?.CompanyId ?? 0L;
            return company == 0L ? PayWindow.Calendar(year, month) : Of(uow, company, year, month);
        }

        public static PayWindow OfDay(IUnitOfWork uow, long companyId, DateTime day) =>
            PayWindow.OfDay(uow.PayPeriods.GetRules(companyId), day);
    }
}
