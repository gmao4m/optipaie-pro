using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;
using OptiPaie.Core.Security;

namespace OptiPaie.Services
{
    /// <summary>
    /// 1.67.0 « Période de paie ». A rule starts at a month, forward only, and never at a month that already has a saved
    /// payslip. The first new period takes over the day after the old one stops (<see cref="PayWindow"/>), so no day can be
    /// paid twice or forgotten; what the user sees before saving is counted day by day, not assumed.
    /// </summary>
    public sealed class PayPeriodService : IPayPeriodService
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        private static readonly string[] MonthsAr = { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        private readonly IUnitOfWorkFactory _unitOfWorkFactory;
        private readonly IAccessContext _access;

        public PayPeriodService(IUnitOfWorkFactory unitOfWorkFactory, IAccessContext access = null)
        {
            _unitOfWorkFactory = Guard.AgainstNull(unitOfWorkFactory, nameof(unitOfWorkFactory));
            _access = access;
        }

        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;
        public Func<string> ActorProvider { get; set; } = () => null;

        public PayWindow GetWindow(long companyId, int year, int month)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return PayWindows.Of(uow, companyId, year, month);
        }

        public PayWindow GetWindowOfDay(long companyId, DateTime day)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return PayWindows.OfDay(uow, companyId, day);
        }

        public PayPeriodChoice GetChoice(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                PayPeriodRule last = uow.PayPeriods.GetRules(companyId).LastOrDefault();
                return last == null ? new PayPeriodChoice()
                    : new PayPeriodChoice { StartDay = last.StartDay, InStartMonth = last.InStartMonth, FromYear = last.FromYear, FromMonth = last.FromMonth };
            }
        }

        public IReadOnlyList<PayPeriodStart> GetStarts(long companyId)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                DateTime? paid = LastPaidMonth(uow, companyId);
                if (!paid.HasValue) return new[] { new PayPeriodStart { Year = EverYear, Month = 1, FromTheStart = true } };
                return Enumerable.Range(0, 8).Select(i => paid.Value.AddMonths(i))
                    .Select((m, i) => new PayPeriodStart { Year = m.Year, Month = m.Month, AlreadyPaid = i == 0 }).ToList();
            }
        }

        /// <summary>« From the start »: a company that never saved a payslip has no old period to leave.</summary>
        private const int EverYear = 2000;

        public PayPeriodSwitch Preview(long companyId, PayPeriodChoice choice)
        {
            using (IUnitOfWork uow = _unitOfWorkFactory.Create()) return Preview(uow, companyId, choice, out _);
        }

        public Result Save(long companyId, PayPeriodChoice choice)
        {
            AccessPolicy.Require(_access, Permission.ManageSettings);
            using (IUnitOfWork uow = _unitOfWorkFactory.Create())
            {
                uow.BeginTransaction();
                try
                {
                    PayPeriodSwitch change = Preview(uow, companyId, choice, out List<PayPeriodRule> rules);
                    if (change.Refusal != null)
                    {
                        uow.Rollback();
                        return Result.Fail(change.Refusal.Fr + "\n" + change.Refusal.Ar, "PayPeriod_Refused");
                    }

                    uow.PayPeriods.DeleteFrom(companyId, choice.FromYear, choice.FromMonth);
                    PayPeriodRule mine = rules.FirstOrDefault(r => r.Id == 0);
                    if (mine != null)
                    {
                        mine.CreatedBy = ActorProvider?.Invoke();
                        uow.PayPeriods.Insert(mine);
                    }
                    uow.Commit();
                }
                catch
                {
                    uow.Rollback();
                    throw;
                }
            }

            Audit.Record("Settings", companyId, AuditAction.Updated,
                "Période de paie : " + (choice.IsCalendar ? "mois calendaire" : "du " + choice.StartDay + " au " + (choice.StartDay - 1) + " du mois suivant")
                + (choice.FromYear == EverYear ? string.Empty : ", à partir de " + MonthFr(choice.FromYear, choice.FromMonth)));
            return Result.Ok();
        }

        private static PayPeriodSwitch Preview(IUnitOfWork uow, long companyId, PayPeriodChoice choice, out List<PayPeriodRule> rules)
        {
            var change = new PayPeriodSwitch();
            List<PayPeriodRule> old = uow.PayPeriods.GetRules(companyId).ToList();
            rules = old.ToList();
            if (choice == null || choice.StartDay < 1 || choice.StartDay > 28 || choice.FromMonth < 1 || choice.FromMonth > 12)
            {
                change.Refusal = new PayrollNotice("Choisissez un jour de début entre 2 et 28.", "اختر يوم بداية بين 2 و28.");
                return change;
            }

            var start = new DateTime(choice.FromYear, choice.FromMonth, 1);
            DateTime? paid = LastPaidMonth(uow, companyId);
            change.FromTheStart = !paid.HasValue;
            if (paid.HasValue && start <= paid.Value)
            {
                int slips = PaidCount(uow, companyId, paid.Value);
                DateTime first = paid.Value.AddMonths(1);
                change.Refusal = new PayrollNotice(
                    "Le mois de " + MonthFr(paid.Value) + " est déjà payé (" + slips + (slips > 1 ? " bulletins" : " bulletin") +
                        "). Le changement ne peut pas commencer au milieu d'un mois déjà payé : il peut commencer à partir de " + MonthFr(first) + ".",
                    "شهر " + MonthAr(paid.Value) + " مدفوع (" + slips + " كشف). لا يمكن أن يبدأ التغيير في شهر مدفوع: يمكن أن يبدأ من شهر " + MonthAr(first) + ".");
                return change;
            }

            // The rules before the chosen month stay; whatever was planned from it on is replaced.
            rules = old.Where(r => r.FromYear * 12 + r.FromMonth < start.Year * 12 + start.Month).ToList();
            PayPeriodRule before = rules.LastOrDefault();
            int day = choice.IsCalendar ? 1 : choice.StartDay;
            bool inStart = !choice.IsCalendar && choice.InStartMonth;
            bool same = (before?.StartDay ?? 1) == day && ((before?.InStartMonth ?? false) == inStart || day == 1);
            if (!same)
            {
                if (!change.FromTheStart && before != null && before.StartDay > 1 && day > 1 && before.InStartMonth != inStart)
                {
                    change.Refusal = new PayrollNotice(
                        "Le mois de déclaration ne peut pas changer directement : un mois serait déclaré deux fois ou jamais. Revenez d'abord au mois calendaire pour un mois.",
                        "لا يمكن تغيير شهر التصريح مباشرة: سيُصرَّح بشهر مرتين أو لا يُصرَّح به. ارجع أولا إلى الشهر العادي لشهر واحد.");
                    return change;
                }
                rules.Add(new PayPeriodRule { CompanyId = companyId, FromYear = start.Year, FromMonth = start.Month, StartDay = day, InStartMonth = inStart });
            }

            // What will really happen, read from the new rules: the last old month, the first new one, the next one.
            DateTime shown = change.FromTheStart ? new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1) : start;
            DateTime lastMonth = shown.AddMonths(-1), nextMonth = shown.AddMonths(1);
            change.Last = PayWindow.Of(rules, lastMonth.Year, lastMonth.Month);
            change.First = PayWindow.Of(rules, shown.Year, shown.Month);
            change.Next = PayWindow.Of(rules, nextMonth.Year, nextMonth.Month);
            change.LastPaid = paid.HasValue && lastMonth <= paid.Value;
            if (change.First.Days < 1 || change.Next.Days < 1)
            {
                change.Refusal = new PayrollNotice("Ce changement laisserait un mois sans aucun jour. Choisissez un autre mois de début.",
                    "هذا التغيير يترك شهرا بلا أي يوم. اختر شهر بداية آخر.");
                return change;
            }
            if (paid.HasValue)
                for (DateTime m = paid.Value.AddMonths(1); m < start; m = m.AddMonths(1)) change.StillToPay.Add(PayWindow.Of(rules, m.Year, m.Month));

            var three = new[] { change.Last, change.First, change.Next };
            for (DateTime d = change.Last.From; d <= change.Next.To; d = d.AddDays(1))
            {
                int times = three.Count(w => w.Contains(d));
                change.DaysCounted++;
                if (times > 1) change.DaysTwice++;
                else if (times == 0) change.DaysMissing++;
            }
            if (change.DaysTwice + change.DaysMissing > 0)
                change.Refusal = new PayrollNotice("Ce changement paierait un jour deux fois ou en oublierait un : il est refusé.",
                    "هذا التغيير يدفع يوما مرتين أو ينسى يوما: مرفوض.");
            return change;
        }

        /// <summary>The last month with at least one payslip in force (first day of the month), or null.</summary>
        private static DateTime? LastPaidMonth(IUnitOfWork uow, long companyId)
        {
            foreach (PayrollRun r in uow.PayrollRuns.Search(companyId, null, null).OrderByDescending(r => r.PeriodYear * 12 + r.PeriodMonth))
                if (uow.Payslips.GetByRun(r.Id).Any(p => p.Status == PayslipStatus.Active)) return new DateTime(r.PeriodYear, r.PeriodMonth, 1);
            return null;
        }

        private static int PaidCount(IUnitOfWork uow, long companyId, DateTime month)
        {
            PayrollRun run = uow.PayrollRuns.GetByCompanyAndPeriod(companyId, month.Year, month.Month);
            return run == null ? 0 : uow.Payslips.GetByRun(run.Id).Count(p => p.Status == PayslipStatus.Active);
        }

        internal static string MonthFr(DateTime m) => m.ToString("MMMM yyyy", Fr);
        private static string MonthFr(int year, int month) => MonthFr(new DateTime(year, month, 1));
        internal static string MonthAr(DateTime m) => MonthsAr[m.Month - 1] + " " + m.Year;
    }
}
