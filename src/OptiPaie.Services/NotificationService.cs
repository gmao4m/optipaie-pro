using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Validation;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;
using OptiPaie.Core.Interfaces.Services;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Services
{
    /// <summary>
    /// The central notification engine. Aggregates time-sensitive alerts from the modules
    /// through their services — contract expiries (escalating urgency), leave awaiting
    /// approval, trainings starting soon — into one ranked list. Read-only; never touches
    /// the payroll engine. New sources are added by extending <see cref="Collect"/>.
    /// </summary>
    public sealed class NotificationService : INotificationService
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>1.65.0: true when the program is shown in Arabic (set once by the composition root). French otherwise.</summary>
        public Func<bool> IsArabic { get; set; }
        /// <summary>Today's date (tests pin it: the year-end leave case must hold on 28 December, whatever the real date).</summary>
        public Func<DateTime> Today { get; set; } = () => DateTime.Today;

        private bool Ar => IsArabic != null && IsArabic();

        private readonly ICompanyService _companies;
        private readonly IEmployeeService _employees;
        private readonly IContractService _contracts;
        private readonly ILeaveService _leave;
        private readonly ITrainingService _training;
        private readonly IPerformanceService _performance;

        public NotificationService(
            ICompanyService companies,
            IEmployeeService employees,
            IContractService contracts,
            ILeaveService leave,
            ITrainingService training,
            IPerformanceService performance)
        {
            _companies = Guard.AgainstNull(companies, nameof(companies));
            _employees = Guard.AgainstNull(employees, nameof(employees));
            _contracts = Guard.AgainstNull(contracts, nameof(contracts));
            _leave = Guard.AgainstNull(leave, nameof(leave));
            _training = Guard.AgainstNull(training, nameof(training));
            _performance = Guard.AgainstNull(performance, nameof(performance));
        }

        public IReadOnlyList<Notification> GetNotifications(long companyId, int expiryWindowDays = 30)
        {
            // A valid active company is MANDATORY — the bell is strictly single-company. An
            // all-companies view would show another client's employees in the header.
            if (companyId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(companyId),
                    "Une société active est obligatoire pour les notifications (jamais « toutes »).");
            }

            var items = new List<Notification>();
            Collect(companyId, expiryWindowDays, items);

            // Most urgent first, then soonest date, then title.
            return items
                .OrderByDescending(n => (int)n.Severity)
                .ThenBy(n => n.Date ?? DateTime.MaxValue)
                .ThenBy(n => n.Title, StringComparer.OrdinalIgnoreCase)
                .Take(50)
                .ToList();
        }

        private void Collect(long companyId, int window, List<Notification> items)
        {
            int year = Today().Year;
            var names = _employees.GetByCompany(companyId)
                .ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());

            // Contract expiries — urgency escalates as the end date nears.
            foreach (ContractSummary c in _contracts.GetExpiring(companyId, window))
            {
                int days = c.DaysUntilExpiry ?? 0;
                items.Add(new Notification
                {
                    Kind = "contract",
                    Severity = days <= 7 ? NotificationSeverity.Urgent
                             : days <= 15 ? NotificationSeverity.Warning
                             : NotificationSeverity.Info,
                    Title = (Ar ? "عقد — " : "Contrat — ") + (c.EmployeeName ?? "—"),
                    Detail = (Ar ? "ينتهي في " : "Fin le ") + (c.EndDate.HasValue ? c.EndDate.Value.ToString("dd/MM/yyyy", Fr) : "—") +
                             " · " + Countdown(days),
                    ModuleKey = ModuleKeys.Contracts,
                    Date = c.EndDate
                });
            }

            // Leave awaiting approval.
            // 1.68.0: a request is pending whatever its year: one starting in January is asked for in December (and one of late
            // December may still wait in January). Only the current year was read before, so they never showed at year end.
            foreach (LeaveRequest l in new[] { year - 1, year, year + 1 }.SelectMany(y => _leave.GetByCompanyYear(companyId, y)).GroupBy(x => x.Id).Select(g => g.First()))
            {
                if (l.Status != LeaveStatus.Pending) continue;
                names.TryGetValue(l.EmployeeId, out string name);
                items.Add(new Notification
                {
                    Kind = "leave",
                    Severity = NotificationSeverity.Warning,
                    Title = (Ar ? "عطلة تنتظر الموافقة — " : "Congé à approuver — ") + (name ?? "—"),
                    Detail = Ar
                        ? "من " + l.StartDate.ToString("dd/MM/yyyy", Fr) + " إلى " + l.EndDate.ToString("dd/MM/yyyy", Fr)
                        : l.StartDate.ToString("dd/MM/yyyy", Fr) + " → " + l.EndDate.ToString("dd/MM/yyyy", Fr),
                    ModuleKey = ModuleKeys.Leave,
                    Date = l.StartDate
                });
            }

            // Trainings starting within a week.
            DateTime today = Today();
            foreach (TrainingSummary t in _training.GetByCompany(companyId))
            {
                if (t.Status != TrainingStatus.Planned && t.Status != TrainingStatus.Ongoing) continue;
                int days = (int)(t.StartDate.Date - today).TotalDays;
                if (days < 0 || days > 7) continue;
                items.Add(new Notification
                {
                    Kind = "training",
                    Severity = NotificationSeverity.Info,
                    Title = (Ar ? "تكوين — " : "Formation — ") + (t.Title ?? "—"),
                    Detail = (Ar ? "يبدأ في " : "Débute le ") + t.StartDate.ToString("dd/MM/yyyy", Fr) + " · " + Countdown(days),
                    ModuleKey = ModuleKeys.Training,
                    Date = t.StartDate
                });
            }

            // Performance — pending evaluations whose period is closing or overdue.
            foreach (EvaluationReminder r in _performance.GetReminders(companyId, today))
            {
                items.Add(new Notification
                {
                    Kind = "performance",
                    Severity = r.IsOverdue ? NotificationSeverity.Urgent
                             : r.DaysLeft <= 3 ? NotificationSeverity.Warning
                             : NotificationSeverity.Info,
                    Title = (Ar ? "تقييم يجب إنهاؤه — " : "Évaluation à finaliser — ") + (r.EmployeeName ?? "—"),
                    Detail = (string.IsNullOrEmpty(r.PeriodName) ? string.Empty : r.PeriodName + " · ") +
                             (Ar ? "آخر أجل " : "Échéance le ") + r.DueDate.ToString("dd/MM/yyyy", Fr) + " · " + Countdown(r.DaysLeft),
                    ModuleKey = ModuleKeys.Performance,
                    Date = r.DueDate
                });
            }
        }

        private string Countdown(int days)
        {
            if (Ar)
            {
                if (days < 0) return "متأخر بـ " + ArDays(-days);
                if (days == 0) return "اليوم";
                if (days == 1) return "غدًا";
                return "بعد " + ArDays(days);
            }
            if (days < 0) return "en retard de " + (-days) + " j";
            if (days == 0) return "aujourd'hui";
            if (days == 1) return "demain";
            return "dans " + days + " j";
        }

        private static string ArDays(int n) =>
            n == 1 ? "يوم" : n == 2 ? "يومين" : n % 100 >= 3 && n % 100 <= 10 ? n + " أيام" : n + " يومًا";
    }
}
