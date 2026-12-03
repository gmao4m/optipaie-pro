using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Repositories;

namespace OptiPaie.Services
{
    /// <summary>
    /// The leave lines a payslip shows (1.48): the month's approved leave per type, who pays, and the
    /// part of the base salary the engine withheld for suspended days. Display data only — computed
    /// from what the engine already did, never fed back into a figure.
    /// </summary>
    public static class PayslipLeaveLines
    {
        public const string RecoveryFr = "Jours de récupération acquis";
        public const string RecoveryAr = "أيام استرجاع مكتسبة";

        internal static List<PayslipLeaveDay> Build(IUnitOfWork uow, PayrollGenerationRequest request, PayrollResult result, PayrollContext context)
        {
            List<PayslipLeaveDay> lines = LeaveService.MonthLeave(uow, request.EmployeeId, request.Year, request.Month);
            ApplyWithheld(lines, context.BaseSalary, context.WorkedDays, context.WorkableDays, BaseLineAmount(result));
            if (request.RecoveryDaysEarned > 0m)
            {
                lines.Add(new PayslipLeaveDay
                {
                    Kind = PayslipLeaveDay.KindRecoveryEarned,
                    LabelFr = RecoveryFr,
                    LabelAr = RecoveryAr,
                    Days = request.RecoveryDaysEarned
                });
            }
            return lines;
        }

        /// <summary>The engine's base-salary line (the statutory first gain line).</summary>
        public static decimal BaseLineAmount(PayrollResult result)
        {
            PayrollLineResult line = result?.Lines?.FirstOrDefault(l => l.ElementId == null && l.DisplayOrder == 0 && l.ElementType == ElementType.Gain);
            // 1.52.0: the base line keeps the days employed and the unpaid absence has its own line;
            // what was really paid for the base is the one minus the other (= the old prorated line).
            decimal absence = result?.Lines?.Where(l => OptiPaie.Core.Payroll.AbsenceLine.Is(l.ElementId, l.LabelFr, l.ElementType))
                .Sum(l => l.Amount) ?? 0m;
            return (line?.Amount ?? 0m) - absence;
        }

        /// <summary>
        /// Splits what the engine withheld from the base salary (base − base line) over the suspended
        /// leave lines: base × days / divisor each, never more than was actually withheld in total. A
        /// suspended line on a month where nothing was withheld shows 0 (the salary was maintained).
        /// </summary>
        public static void ApplyWithheld(IList<PayslipLeaveDay> lines, decimal baseSalary, decimal workedDays, decimal workableDays, decimal baseLine)
        {
            decimal applied = workableDays > 0m && workedDays < workableDays ? Math.Max(0m, baseSalary - baseLine) : 0m;
            foreach (PayslipLeaveDay line in lines)
            {
                if (line.Kind != PayslipLeaveDay.KindLeave || !line.WithheldAmount.HasValue) continue;
                decimal amount = workableDays > 0m
                    ? Math.Round(baseSalary * line.Days / workableDays, 2, MidpointRounding.AwayFromZero) : 0m;
                amount = Math.Min(amount, applied);
                applied -= amount;
                line.WithheldAmount = amount;
            }
        }
    }
}
