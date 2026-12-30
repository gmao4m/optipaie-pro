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
    /// Executive dashboard aggregation. Reads every HR module — never the payroll engine, never a
    /// write — and rolls a company-wide overview: payroll mass, module KPIs, workforce analytics and
    /// the approval/deadline queues. The load path (<see cref="BuildOverview"/>) reads the employee
    /// roster ONCE and uses single SQL aggregates for the module counts (no N+1), so it stays cheap
    /// as the company grows and can run off the UI thread. Everything it returns is language-neutral;
    /// the view-model formats and localizes.
    /// </summary>
    public sealed class DashboardService : IDashboardService
    {
        /// <summary>Today's date (tests pin it: the year-end leave case must hold on 28 December, whatever the real date).</summary>
        public Func<DateTime> Today { get; set; } = () => DateTime.Today;

        private readonly ICompanyService _companies;
        private readonly IEmployeeService _employees;
        private readonly IContractService _contracts;
        private readonly ILeaveService _leave;
        private readonly ILoanService _loans;
        private readonly IAttendanceService _attendance;
        private readonly IAtsService _ats;
        private readonly IAssetService _assets;
        private readonly ITrainingService _training;
        private readonly OptiPaie.Core.Security.IAccessContext _access;

        public DashboardService(
            ICompanyService companies,
            IEmployeeService employees,
            IContractService contracts,
            ILeaveService leave,
            ILoanService loans,
            IAttendanceService attendance,
            IAtsService ats,
            IAssetService assets,
            ITrainingService training,
            OptiPaie.Core.Security.IAccessContext access = null)
        {
            _access = access;
            _companies = Guard.AgainstNull(companies, nameof(companies));
            _employees = Guard.AgainstNull(employees, nameof(employees));
            _contracts = Guard.AgainstNull(contracts, nameof(contracts));
            _leave = Guard.AgainstNull(leave, nameof(leave));
            _loans = Guard.AgainstNull(loans, nameof(loans));
            _attendance = Guard.AgainstNull(attendance, nameof(attendance));
            _ats = Guard.AgainstNull(ats, nameof(ats));
            _assets = Guard.AgainstNull(assets, nameof(assets));
            _training = Guard.AgainstNull(training, nameof(training));
        }

        // ------------------------------------------------------------------ snapshot (compat)

        /// <summary>
        /// Legacy company snapshot. Delegates to <see cref="BuildOverview"/> (single computation
        /// path, so the counts never drift) and projects the overlapping fields.
        /// </summary>
        public DashboardSnapshot Build(long companyId, int expiryWindowDays = 30)
        {
            DateTime today = Today();
            DashboardOverview o = BuildOverview(companyId, new DateTime(today.Year, today.Month, 1), today, expiryWindowDays);

            return new DashboardSnapshot
            {
                Employees = o.Workforce.Headcount,
                ActiveContracts = o.ActiveContracts,
                ContractsExpiringSoon = o.ContractsExpiringSoon,
                PendingLeave = o.PendingLeave,
                ActiveLoans = o.ActiveLoans,
                LoanOutstanding = o.LoanOutstanding,
                PresentToday = o.PresentToday,
                OnLeaveToday = o.OnLeaveToday,
                OnMissionToday = o.OnMissionToday,
                OpenPostings = o.OpenPostings,
                Candidates = o.Candidates,
                AssetsAssigned = o.AssetsAssigned,
                TrainingUpcoming = o.TrainingUpcoming,
                Deadlines = o.Deadlines.ToList(),
                Approvals = o.Approvals.ToList()
            };
        }

        // ------------------------------------------------------------------ consolidated overview

        /// <summary>1.52.0: the saved payslips (month totals) and the leavers without their paper. Optional:
        /// without it the payroll figures stay empty - they are never rebuilt from base salaries.</summary>
        public IMonthCloseService MonthClose { get; set; }

        /// <summary>1.52.0: the work calendar, so « présents aujourd'hui » counts the people expected today
        /// (employed, on their schedule, not a holiday) whom nobody marked absent or on leave.</summary>
        public IWorkCalendarService WorkCalendar { get; set; }

        public DashboardOverview BuildMonth(long companyId, int? year, int? month, int expiryWindowDays = 30, RetirementPolicy retirement = null)
        {
            RequireCompany(companyId);
            MonthKey sel = PickMonth(companyId, year, month, out IReadOnlyList<MonthKey> months);
            DateTime start = new DateTime(sel.Year, sel.Month, 1);
            DateTime end = start.AddMonths(1).AddDays(-1);
            if (end > Today() && start <= Today()) end = Today();
            DashboardOverview o = Build(companyId, start, end, expiryWindowDays, retirement, sel, months);
            o.Pulse = BuildPulse(companyId, o, months);
            return o;
        }

        public DashboardOverview BuildOverview(long companyId, DateTime periodStart, DateTime periodEnd, int expiryWindowDays = 30, RetirementPolicy retirement = null)
        {
            RequireCompany(companyId);
            MonthKey sel = PickMonth(companyId, null, null, out IReadOnlyList<MonthKey> months);
            return Build(companyId, periodStart, periodEnd, expiryWindowDays, retirement, sel, months);
        }

        /// <summary>The month asked for when valid, else the latest month with saved payslips, else this month.</summary>
        private MonthKey PickMonth(long companyId, int? year, int? month, out IReadOnlyList<MonthKey> months)
        {
            months = MonthClose == null ? new List<MonthKey>()
                : MonthClose.GetClosedMonths(companyId).Select(m => new MonthKey(m.Year, m.Month)).ToList();
            if (year.HasValue && month.HasValue && month.Value >= 1 && month.Value <= 12 && year.Value > 1900)
                return new MonthKey(year.Value, month.Value);
            return months.FirstOrDefault() ?? new MonthKey(Today().Year, Today().Month);
        }

        private DashboardOverview Build(long companyId, DateTime periodStart, DateTime periodEnd, int expiryWindowDays,
            RetirementPolicy retirement, MonthKey payrollMonth, IReadOnlyList<MonthKey> payrollMonths)
        {

            DateTime today = Today();
            DateTime start = periodStart.Date;
            DateTime end = periodEnd.Date;

            // ── ONE employee read: the full roster (incl. leavers). "Active" is derived in memory,
            //    so the whole board — headcount, masse, distributions, trend — costs a single query.
            IReadOnlyList<Employee> roster = _employees.GetByCompany(companyId, true);
            List<Employee> active = roster.Where(e => e.IsActive).ToList();

            var o = new DashboardOverview { AsOf = today, PeriodStart = start, PeriodEnd = end };

            // ── money-valued cards: ONLY for a role that may see pay (ViewSalary). A role without it
            //    gets no figure at all (left at 0 / empty) and the card is HIDDEN by the UI, never
            //    shown as a misleading zero. In a 5-person company the average IS an individual salary.
            bool showMoney = OptiPaie.Core.Security.SalaryVisibility.CanSee(_access);
            o.ShowSalaryFigures = showMoney;

            // ── payroll: 1.52.0 - from the SAVED PAYSLIPS of one month, never from today's base salaries ──
            o.PayrollYear = payrollMonth.Year;
            o.PayrollMonth = payrollMonth.Month;
            o.PayrollMonths = payrollMonths;
            if (MonthClose != null)
            {
                JournalMonthTotal t = MonthClose.BuildJournal(companyId, payrollMonth.Year, payrollMonth.Month).Totals;
                o.PayslipCount = t.Payslips;
                if (showMoney)
                {
                    o.MasseSalariale = t.Brut;
                    o.PayrollNet = t.Net;
                    o.SalaireMoyen = t.Payslips > 0 ? Math.Round(t.Brut / t.Payslips) : 0m;
                    o.MasseTrend = BuildPayslipTrend(companyId, payrollMonth);
                }
            }
            else if (showMoney)
            {
                // No payslip source wired: six honest zero months, never base salaries.
                DateTime first = new DateTime(payrollMonth.Year, payrollMonth.Month, 1);
                o.MasseTrend = Enumerable.Range(0, 6).Select(i => first.AddMonths(i - 5))
                    .Select(d => new MonthlyMass { Year = d.Year, Month = d.Month, Amount = 0m }).ToList();
            }

            // ── workforce analytics (from the already-loaded lists) ──
            o.Workforce = BuildWorkforceCore(active, roster, start, end, today, retirement ?? RetirementPolicy.Default);

            // ── module KPIs via single SQL aggregates (no N+1) ──
            LoanPortfolio loans = _loans.GetActivePortfolio(companyId);
            o.ActiveLoans = loans.ActiveCount;               // a count — always shown
            o.LoanOutstanding = showMoney ? loans.TotalOutstanding : 0m; // a money amount — gated

            RecruitmentCounts rec = _ats.GetRecruitmentCounts(companyId);
            o.OpenPostings = rec.OpenPostings;
            o.Candidates = rec.Candidates;

            o.AssetsAssigned = _assets.CountAssigned(companyId);
            o.TrainingUpcoming = _training.CountUpcoming(companyId);

            // ── attendance today (one query, counted in memory — bounded by headcount) ──
            // 1.52.0: a working day nobody touched is a day present. Everyone EXPECTED today (employed today,
            // on his schedule, not a holiday) counts present unless marked absent, on leave, half day…
            CompanyWorkCalendar calendar = WorkCalendar?.GetSettings(companyId);
            ISet<DateTime> holidays = WorkCalendar != null ? WorkCalendar.GetHolidayDates(companyId, today, today) : new HashSet<DateTime>();
            var todays = new Dictionary<long, AttendanceRecord>();
            foreach (AttendanceRecord a in _attendance.GetCompanyDay(companyId, today))
            {
                o.AttendanceRecordedToday = true;
                todays[a.EmployeeId] = a;
                switch (a.Status)
                {
                    case AttendanceStatus.Mission:
                        o.OnMissionToday++;
                        break;
                    case AttendanceStatus.Leave:
                        o.OnLeaveToday++;
                        break;
                }
            }
            int expectedToday = 0;
            foreach (Employee e in roster)
            {
                if (!OptiPaie.Core.Payroll.EmploymentWindow.IsEmployedOn(e, today)) continue;
                bool expected = !holidays.Contains(today) && (calendar == null || e.WorksOn(today.DayOfWeek, calendar));
                if (!todays.TryGetValue(e.Id, out AttendanceRecord day))
                {
                    if (expected) { expectedToday++; o.PresentToday++; }
                    continue;
                }
                if (expected) expectedToday++;
                if (day.Status == AttendanceStatus.Present || day.Status == AttendanceStatus.Late
                    || day.Status == AttendanceStatus.Mission || day.Status == AttendanceStatus.RestWorked)
                {
                    o.PresentToday++;
                }
            }
            o.NobodyExpectedToday = expectedToday == 0;

            // ── 1.72.0: the month so far, for the attendance chart (one query; the same rule as today) ──
            try
            {
                DateTime monthStart = new DateTime(today.Year, today.Month, 1);
                ISet<DateTime> monthHolidays = WorkCalendar != null ? WorkCalendar.GetHolidayDates(companyId, monthStart, today) : new HashSet<DateTime>();
                var marks = new Dictionary<DateTime, Dictionary<long, AttendanceRecord>>();
                foreach (AttendanceRecord a in _attendance.GetCompanyMonth(companyId, today.Year, today.Month))
                {
                    if (a.WorkDate.Date > today) continue;
                    if (!marks.TryGetValue(a.WorkDate.Date, out var day)) marks[a.WorkDate.Date] = day = new Dictionary<long, AttendanceRecord>();
                    day[a.EmployeeId] = a;
                }
                var month = new List<DailyPresence>();
                for (DateTime d = monthStart; d <= today; d = d.AddDays(1))
                {
                    var p = new DailyPresence { Day = d };
                    marks.TryGetValue(d, out var dayMarks);
                    foreach (Employee e in roster)
                    {
                        if (!OptiPaie.Core.Payroll.EmploymentWindow.IsEmployedOn(e, d)) continue;
                        if (monthHolidays.Contains(d) || (calendar != null && !e.WorksOn(d.DayOfWeek, calendar))) continue;
                        p.Expected++;
                        if (dayMarks == null || !dayMarks.TryGetValue(e.Id, out AttendanceRecord r)
                            || r.Status == AttendanceStatus.Present || r.Status == AttendanceStatus.Late
                            || r.Status == AttendanceStatus.Mission || r.Status == AttendanceStatus.RestWorked)
                        {
                            p.Present++;
                        }
                    }
                    month.Add(p);
                }
                o.AttendanceMonth = month;
            }
            catch
            {
                o.AttendanceMonth = new List<DailyPresence>(); // a chart never takes the dashboard down
            }

            // ── contracts: active count + upcoming expiries (fixed window, never overdue) ──
            var deadlines = new List<DeadlineItem>();
            int activeContracts = 0;
            foreach (ContractSummary c in _contracts.GetByCompany(companyId))
            {
                if (c.Status == ContractStatus.Active) activeContracts++;

                if (c.Status == ContractStatus.Active && c.EndDate.HasValue && c.DaysUntilExpiry.HasValue
                    && c.DaysUntilExpiry.Value >= 0 && c.DaysUntilExpiry.Value <= expiryWindowDays)
                {
                    deadlines.Add(new DeadlineItem
                    {
                        Kind = "contract",
                        EmployeeName = c.EmployeeName,
                        Date = c.EndDate.Value,
                        DaysLeft = c.DaysUntilExpiry.Value,
                        ModuleKey = ModuleKeys.Contracts
                    });
                }
            }
            o.ActiveContracts = activeContracts;
            o.ContractsExpiringSoon = deadlines.Count;
            o.Deadlines = deadlines.OrderBy(d => d.Date).Take(20).ToList();

            // ── approvals: pending leave + interviews to schedule ──
            var names = roster.ToDictionary(e => e.Id, e => (e.LastNameFr + " " + e.FirstNameFr).Trim());
            var approvals = new List<ApprovalItem>();
            int pendingLeave = 0;
            // 1.68.0: pending whatever its year (see NotificationService): a January request is asked for in December.
            foreach (LeaveRequest l in new[] { today.Year - 1, today.Year, today.Year + 1 }.SelectMany(y => _leave.GetByCompanyYear(companyId, y)).GroupBy(x => x.Id).Select(g => g.First()))
            {
                if (l.Status != LeaveStatus.Pending) continue;
                pendingLeave++;
                names.TryGetValue(l.EmployeeId, out string name);
                approvals.Add(new ApprovalItem
                {
                    Kind = "leave",
                    EmployeeName = name,
                    StartDate = l.StartDate,
                    EndDate = l.EndDate,
                    ModuleKey = ModuleKeys.Leave
                });
            }
            o.PendingLeave = pendingLeave;

            foreach (Candidate cand in _ats.GetCandidatesByCompany(companyId))
            {
                if (cand.Stage != CandidateStage.Interview) continue;
                approvals.Add(new ApprovalItem
                {
                    Kind = "recruitment",
                    EmployeeName = (cand.LastName + " " + cand.FirstName).Trim(),
                    ModuleKey = ModuleKeys.Ats
                });
            }
            o.Approvals = approvals.Take(20).ToList();

            return o;
        }

        /// <summary>1.52.0: the gross of the saved payslips for the six months up to <paramref name="last"/>
        /// (oldest first), one year's journal per year touched - never rebuilt from base salaries.</summary>
        private IReadOnlyList<MonthlyMass> BuildPayslipTrend(long companyId, MonthKey last)
        {
            DateTime lastFirst = new DateTime(last.Year, last.Month, 1);
            var byYear = new Dictionary<int, List<JournalMonthTotal>>();
            var trend = new List<MonthlyMass>();
            for (int i = 5; i >= 0; i--)
            {
                DateTime m = lastFirst.AddMonths(-i);
                if (!byYear.TryGetValue(m.Year, out List<JournalMonthTotal> totals))
                {
                    totals = MonthClose.BuildJournal(companyId, m.Year, null).MonthTotals;
                    byYear[m.Year] = totals;
                }
                decimal amount = totals.Where(t => t.Month == m.Month).Sum(t => t.Brut);
                trend.Add(new MonthlyMass { Year = m.Year, Month = m.Month, Amount = amount });
            }
            return trend;
        }

        /// <summary>
        /// 1.52.0: « what is going on », most urgent first, six at most, never a zero. Each line names the
        /// screen that deals with it.
        /// </summary>
        private IReadOnlyList<PulseItem> BuildPulse(long companyId, DashboardOverview o, IReadOnlyList<MonthKey> months)
        {
            var items = new List<PulseItem>();
            DateTime today = Today();
            DateTime thisMonth = new DateTime(today.Year, today.Month, 1);
            MonthKey latest = months.FirstOrDefault();

            // 1. a person who left without his end-of-service paper (the last twelve months)
            if (MonthClose != null)
            {
                int leavers = MonthClose.GetLeaversWithoutPaper(companyId, today.AddYears(-1), today).Count;
                if (leavers > 0) items.Add(new PulseItem { Kind = PulseItem.LeaverNoPaper, Count = leavers, ModuleKey = ModuleKeys.Leave, Rank = 1 });
            }

            // 1b. (1.53.0) someone who left still holding equipment: how many people, how many items, what value
            try
            {
                List<AssetAssignmentSummary> overdue = _assets.GetHeldByCompany(companyId).Where(a => a.HolderLeft).ToList();
                if (overdue.Count > 0)
                {
                    items.Add(new PulseItem { Kind = PulseItem.EquipmentNotReturned, Count = overdue.Select(a => a.EmployeeId).Distinct().Count(),
                        Month = overdue.Count, Amount = overdue.Sum(a => a.PurchaseValue), ModuleKey = ModuleKeys.Assets, Rank = 1 });
                }
            }
            catch (OptiPaie.Core.Security.AccessDeniedException) { /* a role that may not see Matériel gets no line */ }

            // 2. last month's payroll not calculated yet (only once the company has started using payroll)
            DateTime previous = thisMonth.AddMonths(-1);
            if (latest != null && new DateTime(latest.Year, latest.Month, 1) < previous)
            {
                items.Add(new PulseItem { Kind = PulseItem.PayrollMissing, Year = previous.Year, Month = previous.Month, ModuleKey = ModuleKeys.Payroll, Rank = 2 });
            }

            // 3. contracts that end this month
            int ending = _contracts.GetByCompany(companyId).Count(c => c.Status == ContractStatus.Active && c.EndDate.HasValue
                && c.EndDate.Value.Year == today.Year && c.EndDate.Value.Month == today.Month);
            if (ending > 0) items.Add(new PulseItem { Kind = PulseItem.ContractsEnding, Count = ending, ModuleKey = ModuleKeys.Contracts, Rank = 3 });

            // 3b. (1.53.0) a training or authorisation that expires within 30 days (or already expired):
            //     only dates the user typed - no legal deadline is ever assumed
            try
            {
                int expiring = _training.GetExpiries(companyId).Count(t => t.DaysLeft <= 30);
                if (expiring > 0) items.Add(new PulseItem { Kind = PulseItem.TrainingExpiring, Count = expiring, ModuleKey = ModuleKeys.Training, Rank = 3 });
            }
            catch (OptiPaie.Core.Security.AccessDeniedException) { }

            // 4. leave requests waiting for a decision
            if (o.PendingLeave > 0) items.Add(new PulseItem { Kind = PulseItem.PendingLeave, Count = o.PendingLeave, ModuleKey = ModuleKeys.Leave, Rank = 4 });

            // 5. advances and loans to withhold in the next month to pay (the same dues the payslip takes)
            DateTime payMonth = latest == null ? thisMonth : new DateTime(latest.Year, latest.Month, 1).AddMonths(1);
            if (payMonth > thisMonth) payMonth = thisMonth;
            var owing = _loans.GetByCompany(companyId).Where(l => l.Status == LoanStatus.Active && l.Outstanding > 0m)
                .Select(l => l.EmployeeId).Distinct().ToList();
            int people = 0;
            decimal amount = 0m;
            foreach (long employeeId in owing)
            {
                decimal due = _loans.GetMonthlyDue(employeeId, payMonth.Year, payMonth.Month).Where(d => !d.Deferred).Sum(d => d.Due);
                if (due > 0m) { people++; amount += due; }
            }
            if (people > 0)
            {
                items.Add(new PulseItem { Kind = PulseItem.Advances, Count = people, Amount = o.ShowSalaryFigures ? amount : 0m,
                    Year = payMonth.Year, Month = payMonth.Month, ModuleKey = ModuleKeys.Loans, Rank = 5 });
            }

            // 6. the latest month calculated
            if (latest != null)
            {
                int slips = latest.Year == o.PayrollYear && latest.Month == o.PayrollMonth ? o.PayslipCount
                    : MonthClose.BuildJournal(companyId, latest.Year, latest.Month).Totals.Payslips;
                if (slips > 0) items.Add(new PulseItem { Kind = PulseItem.PayrollDone, Count = slips, Year = latest.Year, Month = latest.Month, ModuleKey = "archive", Rank = 6 });
            }

            return items.OrderBy(i => i.Rank).Take(6).ToList();
        }

        // ---------------------------------------------------------------- workforce analytics

        private static readonly string[] AgeBandOrder = { "Workforce_Age_U25", "Workforce_Age_2534", "Workforce_Age_3544", "Workforce_Age_4554", "Workforce_Age_55P" };
        private static readonly string[] SeniorityBandOrder = { "Workforce_Sen_U1", "Workforce_Sen_1_3", "Workforce_Sen_3_5", "Workforce_Sen_5_10", "Workforce_Sen_10P" };

        public WorkforceAnalytics BuildWorkforce(long companyId, DateTime periodStart, DateTime periodEnd)
        {
            RequireCompany(companyId);

            DateTime today = Today();
            IReadOnlyList<Employee> roster = _employees.GetByCompany(companyId, true);
            List<Employee> active = roster.Where(e => e.IsActive).ToList();
            return BuildWorkforceCore(active, roster, periodStart.Date, periodEnd.Date, today, RetirementPolicy.Default);
        }

        /// <summary>The workforce computation, over pre-loaded lists so the overview never re-queries
        /// employees. State distributions read <paramref name="active"/>; flow figures read the full
        /// <paramref name="roster"/> so a departure in the period is counted.</summary>
        private static WorkforceAnalytics BuildWorkforceCore(
            IReadOnlyList<Employee> active, IReadOnlyList<Employee> roster, DateTime start, DateTime end, DateTime today, RetirementPolicy retirement)
        {
            var wa = new WorkforceAnalytics { AsOf = today, PeriodStart = start, PeriodEnd = end };

            wa.Headcount = active.Count;
            wa.HeadcountIds = active.Select(e => e.Id).ToList();

            var withAge = active.Where(e => e.BirthDate.HasValue).ToList();
            wa.AgeTotalCount = active.Count;
            wa.AgeKnownCount = withAge.Count;
            wa.AverageAge = withAge.Count > 0
                ? (decimal?)Math.Round((decimal)withAge.Average(e => AgeAt(e.BirthDate.Value, today)), 1)
                : null;

            var entries = roster.Where(e => e.HireDate.Date >= start && e.HireDate.Date <= end).ToList();
            var exits = roster.Where(e => e.ExitDate.HasValue && e.ExitDate.Value.Date >= start && e.ExitDate.Value.Date <= end).ToList();
            wa.Entries = entries.Count; wa.EntryIds = entries.Select(e => e.Id).ToList();
            wa.Exits = exits.Count; wa.ExitIds = exits.Select(e => e.Id).ToList();
            wa.HeadcountStart = roster.Count(e => EmployedOn(e, start));
            wa.HeadcountEnd = roster.Count(e => EmployedOn(e, end));
            wa.AverageHeadcount = (wa.HeadcountStart + wa.HeadcountEnd) / 2m;
            wa.TurnoverRate = wa.AverageHeadcount > 0m ? Math.Round(wa.Exits / wa.AverageHeadcount * 100m, 1) : 0m;

            wa.ByContract = KeyedDistribution(active, e => "Enum_ContractType_" + e.ContractType);
            wa.ByMaritalStatus = KeyedDistribution(active, e => "Enum_MaritalStatus_" + e.MaritalStatus);
            wa.ByGender = KeyedDistribution(active, e => "Enum_Gender_" + e.Gender);
            wa.ByCategory = FreeTextDistribution(active, e => e.Category);
            wa.ByDepartment = FreeTextDistribution(active, e => e.Department);
            wa.ByPoste = FreeTextDistribution(active, e => e.Poste);
            wa.ByAgeBand = BandDistribution(active, AgeBandOrder, e => e.BirthDate.HasValue ? AgeBandKey(AgeAt(e.BirthDate.Value, today)) : null);
            wa.BySeniority = BandDistribution(active, SeniorityBandOrder, e => SeniorityBandKey(SeniorityYears(e.HireDate, today)));

            // ── retirement (from the same active list; needs the birth date, so it is computed in
            //    memory over the roster already loaded — it adds no query) ──
            var candidates = new List<RetirementCandidate>();
            int soon = 0, passed = 0, unknown = 0;
            DateTime horizon = today.AddYears(1);
            foreach (Employee e in active)
            {
                if (!e.BirthDate.HasValue) { unknown++; continue; }
                DateTime retDate = e.BirthDate.Value.Date.AddYears(retirement.AgeFor(e.Gender));
                if (retDate <= today)
                {
                    passed++;
                    candidates.Add(new RetirementCandidate { EmployeeId = e.Id, RetirementDate = retDate, AlreadyReached = true });
                }
                else if (retDate <= horizon)
                {
                    soon++;
                    candidates.Add(new RetirementCandidate { EmployeeId = e.Id, RetirementDate = retDate, AlreadyReached = false });
                }
            }
            wa.RetirementSoonCount = soon;
            wa.RetirementPassedCount = passed;
            wa.RetirementUnknownCount = unknown;
            wa.RetirementCandidates = candidates.OrderBy(c => c.RetirementDate).ToList();

            return wa;
        }

        private void RequireCompany(long companyId)
        {
            if (companyId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(companyId),
                    "Une société active est obligatoire pour le tableau de bord (jamais « toutes »).");
            }
        }

        private static int AgeAt(DateTime birth, DateTime on)
        {
            int age = on.Year - birth.Year;
            if (birth.Date > on.AddYears(-age)) age--;
            return age < 0 ? 0 : age;
        }

        private static bool EmployedOn(Employee e, DateTime d)
            => e.HireDate.Date <= d && (!e.ExitDate.HasValue || e.ExitDate.Value.Date >= d);

        private static double SeniorityYears(DateTime hire, DateTime on)
            => on.Date <= hire.Date ? 0 : (on.Date - hire.Date).TotalDays / 365.25;

        private static string AgeBandKey(int age)
        {
            if (age < 25) return "Workforce_Age_U25";
            if (age < 35) return "Workforce_Age_2534";
            if (age < 45) return "Workforce_Age_3544";
            if (age < 55) return "Workforce_Age_4554";
            return "Workforce_Age_55P";
        }

        private static string SeniorityBandKey(double years)
        {
            if (years < 1) return "Workforce_Sen_U1";
            if (years < 3) return "Workforce_Sen_1_3";
            if (years < 5) return "Workforce_Sen_3_5";
            if (years < 10) return "Workforce_Sen_5_10";
            return "Workforce_Sen_10P";
        }

        /// <summary>Distribution over a controlled key (enum) — every employee maps to a key, no unknown.</summary>
        private static WorkforceDistribution KeyedDistribution(IReadOnlyList<Employee> emps, Func<Employee, string> key)
        {
            var buckets = emps.GroupBy(key)
                .Select(g => new WorkforceBucket { LabelKey = g.Key, Count = g.Count(), EmployeeIds = g.Select(e => e.Id).ToList() })
                .OrderByDescending(b => b.Count).ToList();
            return new WorkforceDistribution { Buckets = buckets, Total = emps.Count, UnknownCount = 0, Unreliable = false };
        }

        /// <summary>Distribution over a free-text field — grouped case-insensitively and trimmed so
        /// « Cadre » and « cadre » count together; a blank value goes to the « non renseigné » bucket.</summary>
        private static WorkforceDistribution FreeTextDistribution(IReadOnlyList<Employee> emps, Func<Employee, string> field)
        {
            var buckets = emps.Where(e => !string.IsNullOrWhiteSpace(field(e)))
                .GroupBy(e => field(e).Trim().ToLowerInvariant())
                .Select(g => new WorkforceBucket
                {
                    Label = g.Select(e => field(e).Trim()).First(),
                    Count = g.Count(),
                    EmployeeIds = g.Select(e => e.Id).ToList()
                })
                .OrderByDescending(b => b.Count).ToList();

            var unknown = emps.Where(e => string.IsNullOrWhiteSpace(field(e))).ToList();
            if (unknown.Count > 0)
            {
                buckets.Add(new WorkforceBucket
                {
                    LabelKey = "Workforce_Unknown", Count = unknown.Count,
                    EmployeeIds = unknown.Select(e => e.Id).ToList(), IsUnknown = true
                });
            }

            return new WorkforceDistribution
            {
                Buckets = buckets, Total = emps.Count, UnknownCount = unknown.Count,
                Unreliable = unknown.Count > emps.Count / 2
            };
        }

        /// <summary>Distribution over ordered bands (age, seniority); a null band goes to « non renseigné ».
        /// Bands keep their natural order (young→old), not count order.</summary>
        private static WorkforceDistribution BandDistribution(IReadOnlyList<Employee> emps, string[] orderedKeys, Func<Employee, string> bandKey)
        {
            var byKey = emps.Where(e => bandKey(e) != null)
                .GroupBy(bandKey)
                .ToDictionary(g => g.Key, g => g.ToList());

            var buckets = new List<WorkforceBucket>();
            foreach (string k in orderedKeys)
            {
                if (byKey.TryGetValue(k, out var list) && list.Count > 0)
                    buckets.Add(new WorkforceBucket { LabelKey = k, Count = list.Count, EmployeeIds = list.Select(e => e.Id).ToList() });
            }

            var unknown = emps.Where(e => bandKey(e) == null).ToList();
            if (unknown.Count > 0)
            {
                buckets.Add(new WorkforceBucket
                {
                    LabelKey = "Workforce_Unknown", Count = unknown.Count,
                    EmployeeIds = unknown.Select(e => e.Id).ToList(), IsUnknown = true
                });
            }

            return new WorkforceDistribution
            {
                Buckets = buckets, Total = emps.Count, UnknownCount = unknown.Count,
                Unreliable = unknown.Count > emps.Count / 2
            };
        }
    }
}
