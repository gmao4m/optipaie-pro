using System;
using System.Linq;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Services
{
    /// <summary>
    /// 1.53.0 - « an evaluation result can become a prime »: from ONE completed evaluation the user gives
    /// that employee ONE prime, for ONE month, with the amount HE types. It goes through the existing
    /// standing-pay mechanism (the same rubrique the payslip already reads), so payroll takes it like
    /// any prime. Never automatic and never a formula: no score is converted into money here.
    /// </summary>
    public static class EvaluationPrime
    {
        public static Result Create(IStandingPayService standingPay, IPerformanceService performance, IAuditSink audit,
            long companyId, long evaluationId, long elementId, decimal amount, int year, int month)
        {
            if (standingPay == null || performance == null) return Result.Fail("Service indisponible.", "EvalPrime_NoService");
            if (amount <= 0m)
                return Result.Fail("Tapez un montant supérieur à zéro. / اكتبوا مبلغًا أكبر من الصفر.", "EvalPrime_Amount");
            if (month < 1 || month > 12 || year < 2000)
                return Result.Fail("Choisissez le mois de paie. / اختاروا شهر الأجر.", "EvalPrime_Month");

            EvaluationDetail detail = performance.GetEvaluationDetail(evaluationId);
            if (detail == null || detail.Evaluation == null)
                return Result.Fail("Évaluation introuvable. / التقييم غير موجود.", "EvalPrime_NotFound");
            if (detail.Evaluation.Status != EvaluationStatus.Done)
                return Result.Fail("Seule une évaluation terminée peut donner une prime. / فقط التقييم المكتمل يمكن أن يمنح منحة.", "EvalPrime_NotDone");

            long employeeId = detail.Evaluation.EmployeeId;
            var first = new DateTime(year, month, 1);
            // Never overwrite a prime he still receives with this rubrique (a standing monthly prime
            // would be silently replaced): the user picks another rubrique or changes it in Primes.
            StandingAssignmentRow current = standingPay.GetAssignments(companyId, elementId)
                .FirstOrDefault(x => x.EmployeeId == employeeId);
            if (current == null)
                return Result.Fail("Employé introuvable dans cette entreprise. / الموظف غير موجود في هذه المؤسسة.", "EvalPrime_Employee");
            if (current.AssignmentId.HasValue && (!current.EndMonth.HasValue || current.EndMonth.Value >= first))
                return Result.Fail("Cet employé reçoit déjà cette prime : choisissez une autre rubrique. / هذا الموظف يتقاضى هذه المنحة مسبقًا: اختاروا بندًا آخر.", "EvalPrime_AlreadyHas");

            Result r = standingPay.Assign(elementId, new[] { employeeId },
                new StandingValue { Mode = StandingValueMode.Amount, Value = amount }, first, first);
            if (r.IsFailure) return r;

            (audit ?? NullAuditSink.Instance).Record("Evaluation", evaluationId, AuditAction.Updated,
                "Prime créée depuis l'évaluation (" + (detail.PeriodName ?? "?") + ") : " + detail.EmployeeName + ", "
                + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " DA, "
                + month.ToString("00") + "/" + year + " · منحة من التقييم", null,
                amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            return Result.Ok();
        }
    }
}
