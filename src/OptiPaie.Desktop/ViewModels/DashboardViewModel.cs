using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Media;
using OptiPaie.Core.Dtos;
using OptiPaie.Desktop.Common;
using OptiPaie.Desktop.Composition;
using OptiPaie.Desktop.Mvvm;

namespace OptiPaie.Desktop.ViewModels
{
    /// <summary>
    /// The executive dashboard: a role-agnostic, company-scoped overview built in ONE off-thread
    /// call (<see cref="Core.Interfaces.Services.IDashboardService.BuildOverview"/>) so the UI never
    /// freezes. It leads with a few headline figures and the two things a manager can act on
    /// (approvals + deadlines), then the workforce analytics and payroll trend, then a calm strip of
    /// secondary indicators. Read-only; it never touches payroll. Every displayed string is localized,
    /// so the whole screen switches fully between French and Arabic.
    /// </summary>
    public sealed class DashboardViewModel : ObservableObject, IActivable
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        private readonly AppServices _services;
        private readonly Action<string> _navigate;
        private readonly Dictionary<string, CacheEntry> _cache = new Dictionary<string, CacheEntry>();

        private bool _isLoading, _hasData, _noCompany;
        private PeriodOption _period;
        private string _dateLabel = string.Empty;
        private string _masse = "—", _employees = "—", _presentToday = "—", _pendingCount = "0", _deadlineCount = "0", _presentSubtext = string.Empty;
        private string _salaireMoyen = "—", _activeContracts = "0", _onLeave = "0", _onMission = "0", _loanOutstanding = "0";
        private string _openPostings = "0", _candidates = "0", _assetsAssigned = "0", _trainingUpcoming = "0";
        private string _approvalsHeader = string.Empty, _deadlinesHeader = string.Empty;
        private string _masseTrendCaption = string.Empty, _masseRangeText = string.Empty;
        private PointCollection _masseTrendPoints = new PointCollection();

        public DashboardViewModel(AppServices services, Action<string> navigate)
        {
            _services = services;
            _navigate = navigate;
            Workforce = new WorkforceViewModel(services);

            // 1.52.0: ONE selector - the month. Filled with the months that have saved payslips.

            RefreshCommand = new RelayCommand(() => Reload(useCache: false));
            OpenCommand = new RelayCommand(p => Open(p as string));
            NewPayrollCommand = new RelayCommand(() => _navigate("payroll"));
            NewEmployeeCommand = new RelayCommand(() => _navigate("employees"));
            AttendanceCommand = new RelayCommand(() => _navigate("attendance"));
            LeaveCommand = new RelayCommand(() => _navigate("leave"));
            OpenCompaniesCommand = new RelayCommand(() => _navigate("companies"));
        }

        // ── header ──
        public string Greeting => _services.Localization.GetString("Shell_Nav_Dashboard");
        public string DateLabel { get => _dateLabel; private set => Set(ref _dateLabel, value); }

        // ── loading / empty state ──
        public bool IsLoading { get => _isLoading; private set { if (Set(ref _isLoading, value)) Raise(nameof(IsContentVisible)); } }
        public bool NoCompany { get => _noCompany; private set { if (Set(ref _noCompany, value)) Raise(nameof(IsContentVisible)); } }
        public bool IsContentVisible => !_isLoading && !_noCompany;

        // ── 1.52.0: the month (every payroll figure comes from that month's saved payslips) ──
        private bool _fillingMonths;
        public ObservableCollection<PeriodOption> Months { get; } = new ObservableCollection<PeriodOption>();
        public PeriodOption SelectedMonth
        {
            get => _period;
            set { if (Set(ref _period, value) && value != null && _hasData && !_fillingMonths) Reload(useCache: true); }
        }
        public bool HasMonths => Months.Count > 0;

        private string _masseCaption = string.Empty, _masseSubtext = string.Empty, _avgCaption = string.Empty, _trendScope = string.Empty;
        /// <summary>« Masse salariale · octobre 2026 » - every money figure names its month.</summary>
        public string MasseCaption { get => _masseCaption; private set => Set(ref _masseCaption, value); }
        /// <summary>« 29 bulletins » or « Paie pas encore calculée ».</summary>
        public string MasseSubtext { get => _masseSubtext; private set => Set(ref _masseSubtext, value); }
        public string AvgCaption { get => _avgCaption; private set => Set(ref _avgCaption, value); }
        public string TrendScope { get => _trendScope; private set => Set(ref _trendScope, value); }

        // ── 1.52.0: « what is going on » - clickable lines, most urgent first, none when nothing to say ──
        public ObservableCollection<PulseLine> Pulse { get; } = new ObservableCollection<PulseLine>();
        public bool HasPulse => Pulse.Count > 0;

        // ── hero KPIs ──
        public string MasseSalariale { get => _masse; private set => Set(ref _masse, value); }
        public string Employees { get => _employees; private set => Set(ref _employees, value); }
        public string PresentToday { get => _presentToday; private set => Set(ref _presentToday, value); }
        /// <summary>Short explanation shown when "présents = 0" so a bare 0 next to a full roster
        /// never looks like a bug (e.g. no attendance entered today). Empty when the count speaks for itself.</summary>
        public string PresentSubtext { get => _presentSubtext; private set { if (Set(ref _presentSubtext, value)) Raise(nameof(HasPresentSubtext)); } }
        public bool HasPresentSubtext => !string.IsNullOrEmpty(_presentSubtext);
        public string PendingCount { get => _pendingCount; private set => Set(ref _pendingCount, value); }
        public string DeadlineCount { get => _deadlineCount; private set => Set(ref _deadlineCount, value); }

        /// <summary>Drills the headcount hero card to the nominative employee list.</summary>
        public ICommand OpenHeadcountCommand => Workforce.OpenHeadcountCommand;

        // ── secondary indicators ──
        public string SalaireMoyen { get => _salaireMoyen; private set => Set(ref _salaireMoyen, value); }
        public string ActiveContracts { get => _activeContracts; private set => Set(ref _activeContracts, value); }
        public string OnLeave { get => _onLeave; private set => Set(ref _onLeave, value); }
        public string OnMission { get => _onMission; private set => Set(ref _onMission, value); }
        public string LoanOutstanding { get => _loanOutstanding; private set => Set(ref _loanOutstanding, value); }
        public string OpenPostings { get => _openPostings; private set => Set(ref _openPostings, value); }
        public string Candidates { get => _candidates; private set => Set(ref _candidates, value); }
        public string AssetsAssigned { get => _assetsAssigned; private set => Set(ref _assetsAssigned, value); }
        public string TrainingUpcoming { get => _trainingUpcoming; private set => Set(ref _trainingUpcoming, value); }

        private bool _canSeeMoney = true;
        /// <summary>False for a role without ViewSalary: the money cards (payroll mass, average
        /// salary, evolution, loan outstanding) are HIDDEN — never shown as zero.</summary>
        public bool CanSeeMoney { get => _canSeeMoney; private set => Set(ref _canSeeMoney, value); }

        // ── payroll trend ──
        public PointCollection MasseTrendPoints { get => _masseTrendPoints; private set => Set(ref _masseTrendPoints, value); }
        public string MasseTrendCaption { get => _masseTrendCaption; private set => Set(ref _masseTrendCaption, value); }
        public string MasseRangeText { get => _masseRangeText; private set => Set(ref _masseRangeText, value); }

        // ── workforce analytics panel ──
        public WorkforceViewModel Workforce { get; }

        // ── action queues ──
        public string ApprovalsHeader { get => _approvalsHeader; private set => Set(ref _approvalsHeader, value); }
        public string DeadlinesHeader { get => _deadlinesHeader; private set => Set(ref _deadlinesHeader, value); }
        public ObservableCollection<QueueRow> Approvals { get; } = new ObservableCollection<QueueRow>();
        public ObservableCollection<QueueRow> Deadlines { get; } = new ObservableCollection<QueueRow>();
        public bool HasApprovals => Approvals.Count > 0;
        public bool HasDeadlines => Deadlines.Count > 0;

        // ── 1.72.0: the six figures, the two charts and the one « à faire » list ──
        private string _masseValue = "—", _masseContext = "", _employeesContext = "", _presentContext = "", _leaveContext = "",
            _loansValue = "0", _loansContext = "", _contractsContext = "", _todoHeader = "", _attendanceCaption = "", _masseChartCaption = "";
        public string MasseValue { get => _masseValue; private set => Set(ref _masseValue, value); }
        public string MasseUnit => MasseValue == "—" ? string.Empty : L("Common_CurrencyDa");
        public string MasseContext { get => _masseContext; private set => Set(ref _masseContext, value); }
        public string EmployeesContext { get => _employeesContext; private set => Set(ref _employeesContext, value); }
        public string PresentContext { get => _presentContext; private set => Set(ref _presentContext, value); }
        public string LeaveContext { get => _leaveContext; private set => Set(ref _leaveContext, value); }
        public string LoansValue { get => _loansValue; private set => Set(ref _loansValue, value); }
        public string LoansContext { get => _loansContext; private set => Set(ref _loansContext, value); }
        public string ContractsContext { get => _contractsContext; private set => Set(ref _contractsContext, value); }
        public string TodoHeader { get => _todoHeader; private set => Set(ref _todoHeader, value); }
        public string AttendanceCaption { get => _attendanceCaption; private set => Set(ref _attendanceCaption, value); }
        public string MasseChartCaption { get => _masseChartCaption; private set => Set(ref _masseChartCaption, value); }
        public ObservableCollection<QueueRow> Todo { get; } = new ObservableCollection<QueueRow>();
        public bool HasTodo => Todo.Count > 0;
        public ObservableCollection<ChartBar> MasseBars { get; } = new ObservableCollection<ChartBar>();
        public ObservableCollection<ChartBar> AttendanceBars { get; } = new ObservableCollection<ChartBar>();
        public bool HasMasseBars => MasseBars.Any(b => b.Amount > 0m);
        public bool HasAttendanceBars => AttendanceBars.Any(b => b.Expected > 0);

        // ── activity journal ──
        public ObservableCollection<ActivityLine> RecentActivity { get; } = new ObservableCollection<ActivityLine>();
        public bool HasActivity => RecentActivity.Count > 0;

        public ICommand RefreshCommand { get; }
        public ICommand OpenCommand { get; }
        public ICommand NewPayrollCommand { get; }
        public ICommand NewEmployeeCommand { get; }
        public ICommand AttendanceCommand { get; }
        public ICommand LeaveCommand { get; }
        public ICommand OpenCompaniesCommand { get; }

        public void OnActivated() => Reload(useCache: true);

        /// <summary>
        /// Builds and applies the overview SYNCHRONOUSLY on the calling thread. Production always uses
        /// the off-thread <see cref="OnActivated"/> path; this exists only for headless rendering and
        /// tests, where there is no dispatcher loop to marshal an async continuation back onto.
        /// </summary>
        public void LoadSynchronouslyForRender()
        {
            Raise(nameof(Greeting));
            DateLabel = Capitalize(DateTime.Now.ToString("dddd d MMMM yyyy", _services.Localization.CurrentCulture));

            long companyId = _services.CompanyContext.ActiveId;
            if (companyId <= 0) { NoCompany = true; IsLoading = false; return; }
            NoCompany = false;

            ParseMonth(_period?.Key, out int? y, out int? m);
            DashboardOverview ov = _services.Dashboard.BuildMonth(companyId, y, m, 30, RetirementPolicyFromSettings());
            var activity = _services.Audit.GetRecentForCompany(companyId, 12).ToList();
            ApplyOverview(ov, activity, BlockersOff ? null : ReadBlockers(companyId, ov));
            IsLoading = false;
            _hasData = true;
        }

        private async void Reload(bool useCache)
        {
            Raise(nameof(Greeting));
            CultureInfo culture = _services.Localization.CurrentCulture;
            DateLabel = Capitalize(DateTime.Now.ToString("dddd d MMMM yyyy", culture));

            long companyId = _services.CompanyContext.ActiveId;
            if (companyId <= 0)
            {
                NoCompany = true;
                IsLoading = false;
                return;
            }
            NoCompany = false;

            ParseMonth(_period?.Key, out int? year, out int? month);
            string key = companyId + "|" + (_period?.Key ?? "latest");

            // Show a cached snapshot instantly (no freeze, no skeleton) then refresh in the background;
            // otherwise show the skeleton while the first build runs.
            if (useCache && _cache.TryGetValue(key, out CacheEntry cached))
            {
                ApplyOverview(cached.Overview, cached.Activity, cached.Blockers);
                IsLoading = false;
            }
            else if (!_hasData)
            {
                IsLoading = true;
            }

            try
            {
                RetirementPolicy policy = RetirementPolicyFromSettings();
                CacheEntry fresh = await Task.Run(() =>
                {
                    DashboardOverview ov = _services.Dashboard.BuildMonth(companyId, year, month, 30, policy);
                    var activity = _services.Audit.GetRecentForCompany(companyId, 12).ToList();
                    return new CacheEntry { Overview = ov, Activity = activity, Blockers = BlockersOff ? null : ReadBlockers(companyId, ov) };
                }).ConfigureAwait(true);

                _cache[key] = fresh;
                ApplyOverview(fresh.Overview, fresh.Activity, fresh.Blockers);
                _hasData = true;
            }
            catch (Exception ex)
            {
                // Never let the dashboard take the app down: log and leave the last good content.
                CrashLog.Fatal("DashboardViewModel.Reload", ex);
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void ApplyOverview(DashboardOverview o, IReadOnlyList<Core.Entities.AuditEntry> activity, IReadOnlyList<Blocker> blockers = null)
        {
            blockers = blockers ?? new List<Blocker>();
            // Money cards follow ViewSalary: hidden (not zeroed) for a role that may not see pay.
            CanSeeMoney = o.ShowSalaryFigures;

            // 1.52.0: the month selector (months with saved payslips) + every money figure labelled with its month.
            FillMonths(o);
            string monthName = MonthName(o.PayrollYear, o.PayrollMonth);
            MasseCaption = L("Dashboard_Kpi_MasseMonth") + " · " + monthName;
            AvgCaption = L("Dashboard_Kpi_AvgSalary") + " · " + monthName;
            TrendScope = string.Format(L("Dashboard_SixMonthsTo"), monthName);
            MasseSubtext = o.PayslipCount > 0 ? string.Format(Fr, L("Dashboard_PayslipsCount"), o.PayslipCount) : L("Dashboard_PayrollNotComputed");

            // Hero.
            MasseSalariale = o.PayslipCount > 0 ? FormatDa(o.MasseSalariale) : "—";
            Employees = o.Workforce.Headcount.ToString(Fr);
            PresentToday = o.PresentToday.ToString(Fr);
            // 1.52.0: an untouched working day is a day present, so 0 only means nobody is expected today.
            PresentSubtext = o.PresentToday == 0 && o.NobodyExpectedToday && o.Workforce.Headcount > 0
                ? L("Dashboard_RestDayToday") : string.Empty;

            Pulse.Clear();
            foreach (PulseItem p in o.Pulse) Pulse.Add(new PulseLine { Text = PulseText(p), ModuleKey = p.ModuleKey, IsUrgent = p.Rank <= 3 });
            Raise(nameof(HasPulse));
            PendingCount = (blockers.Count + o.Approvals.Count).ToString(Fr);
            DeadlineCount = o.Deadlines.Count.ToString(Fr);

            // Secondary indicators.
            SalaireMoyen = o.PayslipCount > 0 ? FormatDa(o.SalaireMoyen) : "—";
            ActiveContracts = o.ActiveContracts.ToString(Fr);
            OnLeave = o.OnLeaveToday.ToString(Fr);
            OnMission = o.OnMissionToday.ToString(Fr);
            LoanOutstanding = FormatDa(o.LoanOutstanding);
            OpenPostings = o.OpenPostings.ToString(Fr);
            Candidates = o.Candidates.ToString(Fr);
            AssetsAssigned = o.AssetsAssigned.ToString(Fr);
            TrainingUpcoming = o.TrainingUpcoming.ToString(Fr);

            // Payroll trend (revealing scale + honest "stable" when flat).
            BuildTrend(o.MasseTrend);

            // Workforce analytics panel.
            Workforce.Apply(o.Workforce);

            // Approvals + deadlines (localized here — the DTOs are language-neutral).
            Approvals.Clear();
            // 1.64.0: what really blocks comes first (it used to say « Rien à traiter » while CNAS was blocked).
            foreach (Blocker b in blockers) Approvals.Add(BuildBlocker(b));
            foreach (ApprovalItem a in o.Approvals) Approvals.Add(BuildApproval(a));
            Deadlines.Clear();
            foreach (DeadlineItem d in o.Deadlines) Deadlines.Add(BuildDeadline(d));
            ApprovalsHeader = L("Dashboard_Approvals") + (Approvals.Count > 0 ? " (" + Approvals.Count + ")" : string.Empty);
            DeadlinesHeader = L("Dashboard_Deadlines") + (Deadlines.Count > 0 ? " (" + Deadlines.Count + ")" : string.Empty);
            Raise(nameof(HasApprovals));
            Raise(nameof(HasDeadlines));
            ApplyFigures(o, blockers);

            // Activity journal — collapse consecutive identical events (same summary, same minute,
            // same actor) into one row with a count, so a burst of identical edits reads as "×3"
            // instead of three noisy identical lines.
            RecentActivity.Clear();
            ActivityLine last = null;
            string lastKey = null;
            foreach (Core.Entities.AuditEntry e in activity ?? new List<Core.Entities.AuditEntry>())
            {
                DateTime local = e.CreatedAtUtc.ToLocalTime();
                string text = e.Summary ?? e.Action.ToString();
                string key = text + "|" + local.ToString("yyyyMMddHHmm", Fr) + "|" + (e.Actor ?? string.Empty);
                if (last != null && key == lastKey)
                {
                    last.Count++;
                    last.CountText = "×" + last.Count.ToString(Fr);
                    continue;
                }
                last = new ActivityLine
                {
                    Text = text,
                    Detail = (string.IsNullOrEmpty(e.NewValue) ? string.Empty : e.OldValue + OptiPaie.Desktop.Localization.UiArrow.Between + e.NewValue + " · ") +
                             local.ToString("dd/MM HH:mm", Fr) +
                             (string.IsNullOrWhiteSpace(e.Actor) ? string.Empty : " · " + e.Actor),
                    Count = 1
                };
                lastKey = key;
                RecentActivity.Add(last);
            }
            Raise(nameof(HasActivity));
        }

        /// <summary>1.72.0 — the six figure cards, the two charts and the one « à faire » list, from the same overview.</summary>
        private void ApplyFigures(DashboardOverview o, IReadOnlyList<Blocker> blockers)
        {
            MasseValue = o.PayslipCount > 0 ? Num(o.MasseSalariale) : "—";
            Raise(nameof(MasseUnit));
            MasseContext = MasseSubtext + " · " + MonthName(o.PayrollYear, o.PayrollMonth);
            EmployeesContext = L("Dash2_EmployeesCtx");
            DailyPresence todayRow = o.AttendanceMonth.LastOrDefault();
            PresentContext = !string.IsNullOrEmpty(PresentSubtext) ? PresentSubtext
                : todayRow != null && todayRow.Expected > 0 ? string.Format(L("Dash2_PresentCtx"), todayRow.Expected) : L("Dash2_PresentNone");
            LeaveContext = o.PendingLeave > 0 ? string.Format(L("Dash2_LeaveCtxPending"), o.PendingLeave) : L("Dash2_LeaveCtxNone");
            LoansValue = o.ActiveLoans.ToString(Fr);
            LoansContext = o.ActiveLoans == 0 ? L("Dash2_LoansNone")
                : o.ShowSalaryFigures ? string.Format(L("Dash2_LoansCtx"), Num(o.LoanOutstanding)) : L("Dash2_LoansCtxNoMoney");
            ContractsContext = o.Deadlines.Count == 0 ? L("Dash2_ContractsNone") : L("Dash2_ContractsCtx");

            Todo.Clear();
            // 1.73.0: a company with nobody in it yet gets its first step here instead of « tout est à jour »
            if (o.Workforce != null && o.Workforce.Headcount == 0)
                Todo.Add(new QueueRow { Title = L("Dash2_TodoFirstEmployee"), Detail = L("Dash2_TodoFirstEmployeeDetail"), ModuleKey = "employees" });
            foreach (QueueRow r in Approvals) Todo.Add(r);
            foreach (QueueRow r in Deadlines) Todo.Add(r);
            TodoHeader = L("Dash2_Todo") + (Todo.Count > 0 ? " (" + Todo.Count.ToString(Fr) + ")" : string.Empty);
            Raise(nameof(HasTodo));

            // Wage bill, six months: one bar each, the amount above it, the month under it.
            MasseBars.Clear();
            decimal max = o.MasseTrend.Count > 0 ? o.MasseTrend.Max(m => m.Amount) : 0m;
            foreach (MonthlyMass m in o.MasseTrend)
            {
                MasseBars.Add(new ChartBar
                {
                    Label = Capitalize(new DateTime(m.Year, m.Month, 1).ToString("MMM", _services.Localization.CurrentCulture)).TrimEnd('.'),
                    Value = m.Amount > 0m ? Short(m.Amount) : "—",
                    Height = max > 0m ? Math.Max(3.0, (double)(m.Amount / max) * 120.0) : 3.0,
                    Amount = m.Amount,
                    IsCurrent = m.Year == o.PayrollYear && m.Month == o.PayrollMonth,
                    Tip = MonthName(m.Year, m.Month) + " : " + (m.Amount > 0m ? FormatDa(m.Amount) : L("Dashboard_PayrollNotComputed"))
                });
            }
            MasseChartCaption = string.IsNullOrEmpty(MasseTrendCaption) ? L("Dash2_MasseChartHint") : MasseTrendCaption;
            Raise(nameof(HasMasseBars));

            // Attendance, this month: one bar per day, its height = the share of the expected people present.
            AttendanceBars.Clear();
            int expected = 0, present = 0;
            foreach (DailyPresence d in o.AttendanceMonth)
            {
                expected += d.Expected; present += d.Present;
                double share = d.Expected > 0 ? d.Present / (double)d.Expected : 0.0;
                AttendanceBars.Add(new ChartBar
                {
                    Label = d.Day.Day == 1 || d.Day.Day % 5 == 0 ? d.Day.Day.ToString(Fr) : string.Empty,
                    Height = d.Expected > 0 ? Math.Max(3.0, share * 120.0) : 3.0,
                    Expected = d.Expected,
                    Kind = d.Expected == 0 ? "rest" : share >= 0.95 ? "good" : share >= 0.8 ? "mid" : "low",
                    Tip = d.Day.ToString("dddd d MMMM", _services.Localization.CurrentCulture) + " : "
                          + (d.Expected == 0 ? L("Dash2_DayOff") : string.Format(L("Dash2_DayTip"), d.Present, d.Expected))
                });
            }
            AttendanceCaption = expected == 0 ? L("Dash2_AttendanceNone")
                : string.Format(L("Dash2_AttendanceCtx"), Math.Round(present * 100.0 / expected, 1).ToString("0.#", Fr), present, expected);
            Raise(nameof(HasAttendanceBars));
        }

        /// <summary>A number with thin, unbreakable thousands spaces (never split or reversed in Arabic).</summary>
        private static string Num(decimal amount) => amount.ToString("N0", Fr).Replace('\u202F', '\u00A0').Replace(' ', '\u00A0');

        /// <summary>A short amount over a bar: 661 k, 1,2 M.</summary>
        private static string Short(decimal amount)
            => amount >= 1000000m ? (amount / 1000000m).ToString("0.#", Fr) + "\u00A0M"
             : amount >= 1000m ? Math.Round(amount / 1000m).ToString("0", Fr) + "\u00A0k"
             : amount.ToString("0", Fr);

        private QueueRow BuildApproval(ApprovalItem a)
        {
            string name = string.IsNullOrWhiteSpace(a.EmployeeName) ? "—" : a.EmployeeName;
            if (a.Kind == "recruitment")
            {
                return new QueueRow
                {
                    Title = string.Format(L("Dashboard_Approval_Interview"), name),
                    Detail = L("Dashboard_Approval_Candidate"),
                    ModuleKey = a.ModuleKey
                };
            }
            // The view forces this detail's TextBlock to LeftToRight so the "start → end" range never
            // flips to "end → start" under Arabic RTL (the date range is pure numbers + an arrow).
            string detail = a.StartDate.HasValue && a.EndDate.HasValue
                ? a.StartDate.Value.ToString("dd/MM/yyyy", Fr) + " → " + a.EndDate.Value.ToString("dd/MM/yyyy", Fr)
                : string.Empty;
            return new QueueRow
            {
                Title = string.Format(L("Dashboard_Approval_Leave"), name),
                Detail = detail,
                ModuleKey = a.ModuleKey
            };
        }

        private QueueRow BuildDeadline(DeadlineItem d)
        {
            string name = string.IsNullOrWhiteSpace(d.EmployeeName) ? "—" : d.EmployeeName;
            string countdown = d.DaysLeft == 0
                ? L("Dashboard_Countdown_Today")
                : string.Format(L("Dashboard_Countdown_InDays"), d.DaysLeft);
            return new QueueRow
            {
                Title = string.Format(L("Dashboard_Deadline_ContractEnd"), name),
                Detail = string.Format(L("Dashboard_Deadline_OnDate"), d.Date.ToString("dd/MM/yyyy", Fr)) + "  ·  " + countdown,
                ModuleKey = d.ModuleKey
            };
        }

        private void BuildTrend(IReadOnlyList<MonthlyMass> trend)
        {
            var pts = new PointCollection();
            if (trend == null || trend.Count == 0) { MasseTrendPoints = pts; MasseTrendCaption = string.Empty; MasseRangeText = string.Empty; return; }

            List<decimal> vals = trend.Select(m => m.Amount).ToList();
            decimal min = vals.Min(), max = vals.Max(), first = vals.First(), last = vals.Last();
            double relRange = max > 0 ? (double)((max - min) / max) : 0.0;

            // "Effectively flat": draw a FLAT line and state it plainly — never amplify sub-1% noise
            // into a slope. Otherwise the line reflects the real series, and the caption describes the
            // WHOLE window (first→last) so the slope and the words always agree.
            bool flat = relRange < 0.01;
            const double w = 100.0, h = 30.0, pad = 3.0;
            double span = (double)(max - min);
            for (int i = 0; i < vals.Count; i++)
            {
                double x = vals.Count > 1 ? i / (double)(vals.Count - 1) * w : w / 2;
                double y = flat ? h / 2 : (h - pad) - (double)(vals[i] - min) / span * (h - 2 * pad);
                pts.Add(new System.Windows.Point(x, y));
            }
            MasseTrendPoints = pts;

            // 1.52.0: months without payslips are zeros - the change is measured from the first PAID month,
            // and with a single paid month there is no change to state at all (never « 0 % »).
            List<decimal> paid = vals.Where(v => v > 0m).ToList();
            if (paid.Count > 0) { first = paid.First(); min = paid.Min(); }
            if (paid.Count < 2)
            {
                MasseTrendCaption = string.Empty;
            }
            else if (flat)
            {
                MasseTrendCaption = L("Dashboard_MasseStable");
            }
            else
            {
                decimal change = first > 0 ? Math.Round((last - first) / first * 100m, 1) : 0m;
                string arrow = change > 0 ? "▲" : change < 0 ? "▼" : "";
                MasseTrendCaption = (arrow + " " + Math.Abs(change).ToString("0.#", Fr) + " % " + L("Dashboard_MasseOver6Months")).Trim();
            }
            MasseRangeText = paid.Count < 2 ? string.Empty : string.Format(L("Dashboard_MasseRange"), FormatDa(min), FormatDa(max));
        }

        private void Open(string moduleKey)
        {
            if (string.IsNullOrWhiteSpace(moduleKey)) return;
            long? companyId = _services.CompanyContext.Active?.Id;
            if (moduleKey == BlockerCnasKey)
            {
                if (companyId.HasValue && OptiPaie.Desktop.Common.CompanyFix.OpenOnCnasEmployerNumber(_services, companyId.Value)) Reload(false);
                return;
            }
            if (moduleKey == BlockerCloseKey)
            {
                if (companyId.HasValue) Dialogs.ShowMonthClose(new MonthCloseViewModel(_services, companyId.Value));
                return;
            }
            _navigate(moduleKey);
        }

        private const string BlockerCnasKey = "blocker:company-cnas";
        private const string BlockerCloseKey = "blocker:month-close";

        /// <summary>1.64.0: one thing that blocks the work (read off the screen thread, with the rest of the dashboard).</summary>
        public sealed class Blocker
        {
            public string Kind { get; set; }
            public int Count { get; set; }
            public int Year { get; set; }
            public int Month { get; set; }
        }

        /// <summary>
        /// 1.64.1: « À traiter » is back to exactly what 1.63.1 showed (the approvals only): the blocker read below
        /// (company, month-close journal, notifications) is OFF while the customers' « every click lags » reports
        /// are investigated. Kept, not deleted, to be rebuilt off the click path.
        /// </summary>
        private static readonly bool BlockersOff = true;

        /// <summary>
        /// What really blocks: the company has no CNAS employer number (no CNAS declaration can be made), the latest
        /// month cannot be closed as it stands (the month close names why), evaluations past their due date.
        /// Each read is on its own: a role that may not see one simply gets no line for it.
        /// </summary>
        private List<Blocker> ReadBlockers(long companyId, DashboardOverview ov)
        {
            var list = new List<Blocker>();
            try
            {
                Core.Entities.Company c = _services.Companies.Get(companyId);
                if (c != null && string.IsNullOrWhiteSpace(c.CnasEmployerNumber)) list.Add(new Blocker { Kind = "cnas" });
            }
            catch (Exception) { }
            try
            {
                if (ov.PayslipCount > 0 && _services.MonthClose != null && ov.ShowSalaryFigures)
                {
                    var j = _services.MonthClose.BuildJournal(companyId, ov.PayrollYear, ov.PayrollMonth);
                    if (j.Problems.Count > 0) list.Add(new Blocker { Kind = "close", Count = j.Problems.Count, Year = ov.PayrollYear, Month = ov.PayrollMonth });
                }
            }
            catch (Exception) { }
            try
            {
                int late = _services.Notifications.GetNotifications(companyId)
                    .Count(n => n.Kind == "performance" && n.Severity == Core.Dtos.NotificationSeverity.Urgent);
                if (late > 0) list.Add(new Blocker { Kind = "eval", Count = late });
            }
            catch (Exception) { }
            return list;
        }

        private QueueRow BuildBlocker(Blocker b)
        {
            switch (b.Kind)
            {
                case "cnas":
                    return new QueueRow { Title = L("Dashboard_Block_Cnas"), Detail = L("Dashboard_Block_CnasDetail"), ModuleKey = BlockerCnasKey };
                case "close":
                    return new QueueRow { Title = string.Format(Fr, L("Dashboard_Block_Close"), MonthName(b.Year, b.Month)),
                        Detail = string.Format(Fr, L("Dashboard_Block_CloseDetail"), b.Count), ModuleKey = BlockerCloseKey };
                default:
                    return new QueueRow { Title = string.Format(Fr, L("Dashboard_Block_Eval"), b.Count), Detail = L("Dashboard_Block_EvalDetail"),
                        ModuleKey = OptiPaie.Core.Licensing.ModuleKeys.Performance };
            }
        }

        private string FormatDa(decimal amount) => amount.ToString("N0", Fr) + " " + L("Common_CurrencyDa");
        private string L(string key) => _services.Localization.GetString(key);

        /// <summary>Legal retirement ages read from configuration (Settings), so they can change
        /// without a code change; falls back to the Algerian legal defaults (60 / 55).</summary>
        private RetirementPolicy RetirementPolicyFromSettings()
        {
            int male = ParseAge(_services.Settings.Get("Retirement.AgeMale", "60"), 60);
            int female = ParseAge(_services.Settings.Get("Retirement.AgeFemale", "55"), 55);
            return new RetirementPolicy(male, female);
        }

        private static int ParseAge(string s, int fallback)
            => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) && v > 0 && v < 120 ? v : fallback;

        /// <summary>"yyyy-MM" → year and month; anything else = « the latest month with payslips ».</summary>
        private static void ParseMonth(string key, out int? year, out int? month)
        {
            year = null; month = null;
            if (string.IsNullOrEmpty(key) || key.Length != 7) return;
            if (int.TryParse(key.Substring(0, 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out int y)
                && int.TryParse(key.Substring(5, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int m))
            {
                year = y; month = m;
            }
        }

        private static string MonthKey(int year, int month) => year.ToString("0000", CultureInfo.InvariantCulture) + "-" + month.ToString("00", CultureInfo.InvariantCulture);

        private string MonthName(int year, int month)
        {
            if (year < 1900 || month < 1 || month > 12) return string.Empty;
            return Capitalize(new DateTime(year, month, 1).ToString("MMMM yyyy", _services.Localization.CurrentCulture));
        }

        /// <summary>« novembre 2026 » - the month as it reads inside a sentence (no capital in French).</summary>
        private string MonthInSentence(int year, int month)
        {
            if (year < 1900 || month < 1 || month > 12) return string.Empty;
            return new DateTime(year, month, 1).ToString("MMMM yyyy", _services.Localization.CurrentCulture);
        }

        /// <summary>French « de novembre 2026 » / « d'octobre 2026 »; other languages: the month alone
        /// (their sentences carry their own preposition).</summary>
        private string MonthOf(string month)
        {
            if (_services.Localization.IsRightToLeft || string.IsNullOrEmpty(month)) return month;
            return "aeiouyhâéèêîôû".IndexOf(char.ToLowerInvariant(month[0])) >= 0 ? "d'" + month : "de " + month;
        }

        /// <summary>The months with saved payslips (most recent first), the shown month selected - without reloading.</summary>
        private void FillMonths(DashboardOverview o)
        {
            string selected = MonthKey(o.PayrollYear, o.PayrollMonth);
            var wanted = o.PayrollMonths.Select(m => MonthKey(m.Year, m.Month)).ToList();
            if (!wanted.Contains(selected)) wanted.Insert(0, selected);
            _fillingMonths = true;
            try
            {
                if (!Months.Select(x => x.Key).SequenceEqual(wanted))
                {
                    Months.Clear();
                    foreach (string k in wanted)
                    {
                        ParseMonth(k, out int? y, out int? m);
                        Months.Add(new PeriodOption(k, MonthName(y.Value, m.Value)));
                    }
                }
                SelectedMonth = Months.FirstOrDefault(x => x.Key == selected);
            }
            finally { _fillingMonths = false; }
            Raise(nameof(HasMonths));
        }

        /// <summary>One « what is going on » line, in the interface language, without a single technical word.</summary>
        private string PulseText(PulseItem p)
        {
            string month = MonthInSentence(p.Year, p.Month);
            string monthOf = MonthOf(month);
            bool one = p.Count == 1;
            switch (p.Kind)
            {
                case PulseItem.LeaverNoPaper:
                    return string.Format(Fr, L(one ? "Pulse_LeaverNoPaper_1" : "Pulse_LeaverNoPaper_N"), p.Count);
                case PulseItem.PayrollMissing:
                    return string.Format(Fr, L("Pulse_PayrollMissing"), monthOf);
                case PulseItem.ContractsEnding:
                    return string.Format(Fr, L(one ? "Pulse_ContractsEnding_1" : "Pulse_ContractsEnding_N"), p.Count);
                case PulseItem.PendingLeave:
                    return string.Format(Fr, L(one ? "Pulse_PendingLeave_1" : "Pulse_PendingLeave_N"), p.Count);
                case PulseItem.Advances:
                    return p.Amount > 0m
                        ? string.Format(Fr, L(one ? "Pulse_Advances_1" : "Pulse_Advances_N"), p.Count, FormatDa(p.Amount), month)
                        : string.Format(Fr, L(one ? "Pulse_AdvancesNoAmount_1" : "Pulse_AdvancesNoAmount_N"), p.Count, month);
                case PulseItem.EquipmentNotReturned:
                    // Month carries the item count; Amount the value (not a salary figure).
                    return string.Format(Fr, L(one ? "Pulse_EquipmentLeft_1" : "Pulse_EquipmentLeft_N"), p.Count, p.Month, FormatDa(p.Amount));
                case PulseItem.TrainingExpiring:
                    return string.Format(Fr, L(one ? "Pulse_TrainingExpiring_1" : "Pulse_TrainingExpiring_N"), p.Count);
                case PulseItem.PayrollDone:
                    return string.Format(Fr, L(one ? "Pulse_PayrollDone_1" : "Pulse_PayrollDone_N"), monthOf, p.Count);
                default:
                    return string.Empty;
            }
        }

        private static string Capitalize(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], Fr) + s.Substring(1);

        private sealed class CacheEntry
        {
            public IReadOnlyList<Blocker> Blockers { get; set; }
            public DashboardOverview Overview { get; set; }
            public IReadOnlyList<Core.Entities.AuditEntry> Activity { get; set; }
        }
    }

    /// <summary>1.52.0: one clickable « what is going on » line on the main screen.</summary>
    public sealed class PulseLine
    {
        public string Text { get; set; }
        public string ModuleKey { get; set; }
        /// <summary>The first three kinds (a leaver without paper, a month not paid, contracts ending).</summary>
        public bool IsUrgent { get; set; }
    }

    /// <summary>One localized, clickable row in the approvals or deadlines queue.</summary>
    /// <summary>1.72.0 — one bar of a dashboard chart (drawn with plain borders, no chart library).</summary>
    public sealed class ChartBar
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public string Tip { get; set; }
        public double Height { get; set; }
        public decimal Amount { get; set; }
        public int Expected { get; set; }
        public bool IsCurrent { get; set; }
        public string Kind { get; set; }
    }

    public sealed class QueueRow
    {
        public string Title { get; set; }
        public string Detail { get; set; }
        public string ModuleKey { get; set; }
    }

    /// <summary>One line of the dashboard activity journal (from the audit trail). Consecutive
    /// identical events are folded into a single line carrying a <see cref="Count"/>.</summary>
    public sealed class ActivityLine
    {
        public string Text { get; set; }
        public string Detail { get; set; }
        public int Count { get; set; } = 1;
        /// <summary>"×N" when the same event repeated, else empty.</summary>
        public string CountText { get; set; } = string.Empty;
    }

    /// <summary>A period choice for the flow figures (entries/exits/turnover).</summary>
    public sealed class PeriodOption
    {
        public PeriodOption(string key, string label) { Key = key; Label = label; }
        public string Key { get; }
        public string Label { get; }
    }
}
