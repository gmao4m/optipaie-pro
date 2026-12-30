using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using OptiPaie.Core.Entities;
using OptiPaie.Core.TimeClock;
using OptiPaie.Desktop.Mvvm;
using OptiPaie.Services.TimeClock;

namespace OptiPaie.Desktop.ViewModels.Attendance
{
    /// <summary>
    /// The working week in one screen (two minutes): Full / Half / Rest per day with its times, an optional
    /// break (N minutes, or a split day), the tolerances, a date-range override (Ramadan, summer), a few
    /// employees with their own hours (night shifts after midnight belong to the day they start).
    /// </summary>
    public sealed class WeekEditor : ObservableObject
    {
        private readonly Func<bool> _arabic;
        private string _late, _early, _minOt, _nightStart, _nightEnd;
        private bool _noPunchAbsent;
        private DateTime _appliesFrom;
        private EmployeeChoice _personToAdd;

        public WeekEditor(TimeClockViewModel vm) : this(() => vm.Arabic) { }

        /// <summary>1.71.0 — the same editor in « Réglages du pointage ».</summary>
        public WeekEditor(Func<bool> arabic) { _arabic = arabic ?? (() => false); }

        public ObservableCollection<DayRow> Days { get; } = new ObservableCollection<DayRow>();
        public ObservableCollection<OverrideRow> Overrides { get; } = new ObservableCollection<OverrideRow>();
        public ObservableCollection<PersonRow> People { get; } = new ObservableCollection<PersonRow>();
        public List<EmployeeChoice> Employees { get; private set; } = new List<EmployeeChoice>();

        public List<KeyValuePair<DayKind, string>> Kinds { get; } = new List<KeyValuePair<DayKind, string>>
        {
            new KeyValuePair<DayKind, string>(DayKind.Full, TimeClockViewModel.L("Tc_Kind_Full")),
            new KeyValuePair<DayKind, string>(DayKind.Half, TimeClockViewModel.L("Tc_Kind_Half")),
            new KeyValuePair<DayKind, string>(DayKind.Rest, TimeClockViewModel.L("Tc_Kind_Rest"))
        };

        public string LateTolerance { get => _late; set => Set(ref _late, value); }
        public string EarlyTolerance { get => _early; set => Set(ref _early, value); }
        public string MinOvertime { get => _minOt; set => Set(ref _minOt, value); }
        public bool NoPunchMeansAbsent { get => _noPunchAbsent; set => Set(ref _noPunchAbsent, value); }
        public string NightStart { get => _nightStart; set => Set(ref _nightStart, value); }
        public string NightEnd { get => _nightEnd; set => Set(ref _nightEnd, value); }
        public EmployeeChoice PersonToAdd { get => _personToAdd; set => Set(ref _personToAdd, value); }

        public string AppliesFromText => _appliesFrom.Year <= 2000
            ? TimeClockViewModel.L("Tc_WeekAppliesAll")
            : string.Format(TimeClockViewModel.L("Tc_WeekAppliesFrom"), _appliesFrom.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture));

        private PunchRules _rules = new PunchRules();

        public void Load(WeekSetup s, DateTime appliesFrom, List<Employee> employees)
        {
            _appliesFrom = appliesFrom;
            Raise(nameof(AppliesFromText));
            Employees = employees.Where(e => e.IsActive).OrderBy(TimeClockViewModel.NameOf, StringComparer.OrdinalIgnoreCase)
                                 .Select(e => new EmployeeChoice(e.Id, TimeClockViewModel.NameOf(e))).ToList();
            Raise(nameof(Employees));
            var culture = new CultureInfo(_arabic() ? "ar-DZ" : "fr-FR");
            Days.Clear();
            for (int i = 0; i < 7; i++)
            {
                DayPlan d = s.Days.Count == 7 ? s.Days[i] : new DayPlan { Kind = DayKind.Rest };
                Days.Add(new DayRow(culture.DateTimeFormat.GetDayName((DayOfWeek)i), d));
            }
            _rules = s.Rules ?? new PunchRules();
            LateTolerance = _rules.LateToleranceMinutes.ToString(CultureInfo.InvariantCulture);
            EarlyTolerance = _rules.EarlyToleranceMinutes.ToString(CultureInfo.InvariantCulture);
            MinOvertime = _rules.MinOvertimeMinutes.ToString(CultureInfo.InvariantCulture);
            NoPunchMeansAbsent = _rules.NoPunchMeansAbsent;
            NightStart = _rules.NightStart;
            NightEnd = _rules.NightEnd;

            Overrides.Clear();
            foreach (PlanOverride o in s.Overrides ?? new List<PlanOverride>())
            {
                DayPlan w = (o.Days ?? new List<DayPlan>()).FirstOrDefault(x => x != null && x.Kind != DayKind.Rest) ?? new DayPlan();
                Overrides.Add(new OverrideRow { Label = o.Label, From = o.From, To = o.To, Start = w.Start, End = w.End, BreakMinutes = w.BreakMinutes.ToString(CultureInfo.InvariantCulture) });
            }
            People.Clear();
            foreach (EmployeePlan p in s.Employees ?? new List<EmployeePlan>())
            {
                DayPlan w = (p.Days ?? new List<DayPlan>()).FirstOrDefault(x => x != null && x.Kind != DayKind.Rest);
                if (w == null) continue;
                People.Add(new PersonRow
                {
                    EmployeeId = p.EmployeeId,
                    Name = Employees.FirstOrDefault(e => e.Id == p.EmployeeId)?.Name ?? ("#" + p.EmployeeId),
                    Start = w.Start, End = w.End, BreakMinutes = w.BreakMinutes.ToString(CultureInfo.InvariantCulture)
                });
            }
        }

        public void AddOverride()
        {
            DateTime d = DateTime.Today;
            DayRow work = Days.FirstOrDefault(x => x.Kind != DayKind.Rest);
            Overrides.Add(new OverrideRow { Label = TimeClockViewModel.L("Tc_OverrideDefault"), From = d, To = d.AddDays(29), Start = work?.Start ?? "08:00", End = "14:00", BreakMinutes = "0" });
        }

        public void RemoveOverride(OverrideRow o) { if (o != null) Overrides.Remove(o); }

        public void AddPerson()
        {
            if (PersonToAdd == null || People.Any(p => p.EmployeeId == PersonToAdd.Id)) return;
            People.Add(new PersonRow { EmployeeId = PersonToAdd.Id, Name = PersonToAdd.Name, Start = "22:00", End = "06:00", BreakMinutes = "0" });
            PersonToAdd = null;
        }

        public void RemovePerson(PersonRow p) { if (p != null) People.Remove(p); }

        private static bool Time(string s) => PunchDays.Parse(s).HasValue;

        /// <summary>The setup to save, or a plain error.</summary>
        public string Build(out WeekSetup setup)
        {
            setup = new WeekSetup();
            foreach (DayRow d in Days)
            {
                if (d.Kind != DayKind.Rest && (!Time(d.Start) || !Time(d.End) || (d.Split && (!Time(d.SplitEnd) || !Time(d.SplitStart)))))
                    return string.Format(TimeClockViewModel.L("Tc_BadTime"), d.DayName);
                setup.Days.Add(d.ToPlan());
            }
            if (!int.TryParse(LateTolerance, out int late) || late < 0 || late > 240
                || !int.TryParse(EarlyTolerance, out int early) || early < 0 || early > 240
                || !int.TryParse(MinOvertime, out int ot) || ot < 0 || ot > 600
                || !Time(NightStart) || !Time(NightEnd))
                return TimeClockViewModel.L("Tc_BadRule");
            _rules.LateToleranceMinutes = late;
            _rules.EarlyToleranceMinutes = early;
            _rules.MinOvertimeMinutes = ot;
            _rules.NoPunchMeansAbsent = NoPunchMeansAbsent;
            _rules.NightStart = NightStart;
            _rules.NightEnd = NightEnd;
            setup.Rules = _rules;

            foreach (OverrideRow o in Overrides)
            {
                if (!Time(o.Start) || !Time(o.End) || o.To < o.From) return string.Format(TimeClockViewModel.L("Tc_BadOverride"), o.Label);
                int.TryParse(o.BreakMinutes, out int brk);
                var po = new PlanOverride { Label = o.Label, From = o.From.Date, To = o.To.Date };
                foreach (DayRow d in Days)
                    po.Days.Add(d.Kind == DayKind.Rest ? new DayPlan { Kind = DayKind.Rest } : new DayPlan { Kind = d.Kind, Start = o.Start, End = o.End, BreakMinutes = Math.Max(0, brk) });
                setup.Overrides.Add(po);
            }
            foreach (PersonRow p in People)
            {
                if (!Time(p.Start) || !Time(p.End)) return string.Format(TimeClockViewModel.L("Tc_BadPerson"), p.Name);
                int.TryParse(p.BreakMinutes, out int brk);
                var ep = new EmployeePlan { EmployeeId = p.EmployeeId };
                foreach (DayRow d in Days)
                    ep.Days.Add(d.Kind == DayKind.Rest ? null : new DayPlan { Kind = d.Kind, Start = p.Start, End = p.End, BreakMinutes = Math.Max(0, brk) });
                setup.Employees.Add(ep);
            }
            return null;
        }
    }

    public sealed class DayRow : ObservableObject
    {
        private DayKind _kind;
        private string _start, _end, _break, _splitEnd, _splitStart;
        private bool _split;

        public DayRow(string name, DayPlan d)
        {
            DayName = name;
            _kind = d.Kind;
            _start = d.Start;
            _end = d.End;
            _break = d.BreakMinutes.ToString(CultureInfo.InvariantCulture);
            _split = d.Split;
            _splitEnd = d.SplitEnd;
            _splitStart = d.SplitStart;
        }

        public string DayName { get; }
        public DayKind Kind { get => _kind; set { Set(ref _kind, value); Raise(nameof(Works)); } }
        public bool Works => _kind != DayKind.Rest;
        public string Start { get => _start; set => Set(ref _start, value); }
        public string End { get => _end; set => Set(ref _end, value); }
        public string BreakMinutes { get => _break; set => Set(ref _break, value); }
        public bool Split { get => _split; set => Set(ref _split, value); }
        public string SplitEnd { get => _splitEnd; set => Set(ref _splitEnd, value); }
        public string SplitStart { get => _splitStart; set => Set(ref _splitStart, value); }

        public DayPlan ToPlan()
        {
            int.TryParse(BreakMinutes, out int b);
            return new DayPlan { Kind = Kind, Start = Start, End = End, BreakMinutes = Split ? 0 : Math.Max(0, b), Split = Split, SplitEnd = SplitEnd, SplitStart = SplitStart };
        }
    }

    public sealed class OverrideRow : ObservableObject
    {
        public string Label { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
        public string BreakMinutes { get; set; }
    }

    public sealed class PersonRow : ObservableObject
    {
        public long EmployeeId { get; set; }
        public string Name { get; set; }
        public string Start { get; set; }
        public string End { get; set; }
        public string BreakMinutes { get; set; }
    }
}
