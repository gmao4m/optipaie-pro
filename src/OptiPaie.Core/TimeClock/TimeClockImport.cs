using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Enums;

namespace OptiPaie.Core.TimeClock
{
    /// <summary>One device user with its verdict, ready for the « Correspondances » screen.</summary>
    public sealed class MatchRow
    {
        public string SourceKey { get; set; }
        public string DoorName { get; set; }
        public MatchVerdict Verdict { get; set; }
        public string EmployeeName { get; set; }
        /// <summary>The user already confirmed this one (or chose it), for ever.</summary>
        public bool Confirmed { get; set; }
        public int PunchCount { get; set; }
    }

    /// <summary>The three groups of the matching screen, plus the reverse list.</summary>
    public sealed class MatchReport
    {
        public List<MatchRow> Rows { get; } = new List<MatchRow>();
        public IEnumerable<MatchRow> Automatic => Rows.Where(r => !r.Verdict.Ignored && r.Verdict.IsAutomatic);
        public IEnumerable<MatchRow> Proposed => Rows.Where(r => !r.Verdict.Ignored && r.Verdict.Level == MatchLevel.Likely && r.Verdict.EmployeeId.HasValue);
        public IEnumerable<MatchRow> ToChoose => Rows.Where(r => !r.Verdict.Ignored && !r.Verdict.IsAutomatic && !(r.Verdict.Level == MatchLevel.Likely && r.Verdict.EmployeeId.HasValue));
        public IEnumerable<MatchRow> Ignored => Rows.Where(r => r.Verdict.Ignored);
        /// <summary>Active employees no device user points to.</summary>
        public List<(long Id, string Name)> EmployeesWithoutDeviceUser { get; } = new List<(long, string)>();
    }

    /// <summary>What happens to one day.</summary>
    public enum DayPlanAction
    {
        /// <summary>Nothing to write (no change, not scheduled, today, out of employment).</summary>
        Nothing = 0,
        /// <summary>No record yet: the device's day is written.</summary>
        New = 1,
        /// <summary>A day the import wrote earlier and nobody changed since: refreshed.</summary>
        Refresh = 2,
        /// <summary>A day present without times: the device ADDS the times (nothing typed is changed).</summary>
        Complete = 3,
        /// <summary>A day typed by a person that differs: both shown, the person's day kept unless chosen.</summary>
        Conflict = 4,
        /// <summary>Approved leave, sickness, mission: never contradicted.</summary>
        Protected = 5,
        /// <summary>The month is closed: never changed.</summary>
        ClosedMonth = 6,
        /// <summary>A missing punch: nothing invented, the user settles it (or it stays as it is).</summary>
        ToSettle = 7
    }

    /// <summary>How the user settles a day with one punch.</summary>
    public enum SettleChoice
    {
        LeaveAsIs = 0,
        PresentNormalDay = 1,
        Absent = 2,
        HalfDay = 3,
        /// <summary>The user types the missing time.</summary>
        TypedTime = 4
    }

    /// <summary>The values an attendance day gets (same fields as the manual screen).</summary>
    public sealed class DayValues
    {
        public AttendanceStatus Status { get; set; }
        public string CheckIn { get; set; }
        public string CheckOut { get; set; }
        public decimal WorkedHours { get; set; }
        public int LateMinutes { get; set; }
        public decimal OvertimeHours { get; set; }
        public decimal? NightHours { get; set; }
        public string Notes { get; set; }

        public string Fingerprint() =>
            ((int)Status) + "|" + (CheckIn ?? "") + "|" + (CheckOut ?? "") + "|" + WorkedHours.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + LateMinutes + "|" + OvertimeHours.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
            + "|" + (NightHours ?? 0m).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>One day of one employee in the preview.</summary>
    public sealed class PreviewDay
    {
        public long EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        public DateTime Date { get; set; }
        public DayResult Result { get; set; }
        public DayPlanAction Action { get; set; }
        /// <summary>What the device says (null when nothing would be written).</summary>
        public DayValues Device { get; set; }
        /// <summary>What is there today (null = no record).</summary>
        public DayValues Existing { get; set; }
        /// <summary>The fingerprint of the existing record when the preview was made (a change since = skipped).</summary>
        public string ExistingFingerprint { get; set; }
        /// <summary>Conflict only: the user chose the device's day for this date.</summary>
        public bool UseDevice { get; set; }
        /// <summary>Missing punch only.</summary>
        public SettleChoice Settle { get; set; }
        /// <summary>Missing punch, <see cref="SettleChoice.TypedTime"/>: the missing time « HH:mm ».</summary>
        public string TypedTime { get; set; }
        public bool Flagged => Result != null && Result.Flagged;
    }

    /// <summary>The preview shown before anything is saved.</summary>
    public sealed class ClockImportPreview
    {
        public long CompanyId { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        public List<PreviewDay> Days { get; } = new List<PreviewDay>();
        /// <summary>Plain sentences shown above the preview (clock off, cleared log, closed month, unmatched users).</summary>
        public List<string> Messages { get; } = new List<string>();
        public int NewPunches { get; set; }
        public int UnmatchedUsers { get; set; }
        /// <summary>1.70.0 — punches of the period that belong to a known employee, and how many employees they cover.</summary>
        public int PeriodPunches { get; set; }
        public int PeriodEmployees { get; set; }
        /// <summary>1.70.0 — punches of the period whose device number is tied to nobody yet (kept, waiting), and how many numbers.</summary>
        public int UnknownPunches { get; set; }
        public int UnknownNumbers { get; set; }

        public int Employees => Days.Where(d => d.Action != DayPlanAction.Nothing).Select(d => d.EmployeeId).Distinct().Count();
        public int ToWrite => Days.Count(d => d.Action == DayPlanAction.New || d.Action == DayPlanAction.Refresh || d.Action == DayPlanAction.Complete
                                              || (d.Action == DayPlanAction.Conflict && d.UseDevice) || (d.Action == DayPlanAction.ToSettle && d.Settle != SettleChoice.LeaveAsIs));
        public int Conflicts => Days.Count(d => d.Action == DayPlanAction.Conflict);
        public int Flagged => Days.Count(d => d.Flagged && d.Action != DayPlanAction.Nothing);
        public int Protected => Days.Count(d => d.Action == DayPlanAction.Protected);
        public int ClosedDays => Days.Count(d => d.Action == DayPlanAction.ClosedMonth);
    }

    /// <summary>What a saved import did.</summary>
    public sealed class ImportOutcome
    {
        public int DaysWritten { get; set; }
        public int PunchesRecorded { get; set; }
        public int SkippedChangedMeanwhile { get; set; }
        public int LinksSaved { get; set; }
    }

    /// <summary>1.70.0 — one person (or one unknown device number) on one day, straight from the punches kept.</summary>
    public sealed class HistoryRow
    {
        public string SourceKey { get; set; }
        public string Number { get; set; }
        public string DeviceName { get; set; }
        public long? EmployeeId { get; set; }
        public string EmployeeName { get; set; }
        /// <summary>The user chose « Ignorer » for this device number (a visitor, a test card).</summary>
        public bool Ignored { get; set; }
        public DateTime Date { get; set; }
        public DateTime First { get; set; }
        public DateTime Last { get; set; }
        public int Count { get; set; }
        /// <summary>Last minus first, in hours, when the day has two punches or more.</summary>
        public decimal Hours => Count > 1 ? Math.Round((decimal)(Last - First).TotalHours, 2) : 0m;
        public bool Known => EmployeeId.HasValue;
        /// <summary>An attendance record already exists for this employee on this day.</summary>
        public bool InAttendance { get; set; }
    }

    /// <summary>
    /// 1.70.0 — everything the devices ever gave us (our own record of punches), for a period that defaults to ALL of it.
    /// Nothing is filtered out: a punch of a number tied to nobody is a row, marked, and counted.
    /// </summary>
    public sealed class ClockHistory
    {
        public List<HistoryRow> Rows { get; } = new List<HistoryRow>();
        /// <summary>Every punch kept, all periods.</summary>
        public int HeldPunches { get; set; }
        /// <summary>1.71.0 — « Compter à partir du » when it cuts the history (null = it does not).</summary>
        public DateTime? CountFrom { get; set; }
        /// <summary>1.71.0 — punches kept from before <see cref="CountFrom"/>: stored, out of the figures.</summary>
        public int OlderPunches { get; set; }
        public DateTime? Oldest { get; set; }
        public DateTime? Newest { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        /// <summary>Punches inside From..To.</summary>
        public int PeriodPunches { get; set; }
        public int MatchedPunches { get; set; }
        public int MatchedNumbers { get; set; }
        public int UnknownPunches { get; set; }
        public int UnknownNumbers { get; set; }
        public List<string> UnknownNumberList { get; } = new List<string>();
        public int IgnoredPunches { get; set; }
        /// <summary>Days of known employees in the period, and how many of them are already in the attendance.</summary>
        public int Days { get; set; }
        public int DaysInAttendance { get; set; }
        public int Employees { get; set; }
        /// <summary>Punches read with an impossible date (before 2000): set aside, counted.</summary>
        public int ImpossibleDates { get; set; }
        /// <summary>The correction applied to each device's times, in minutes (device key → minutes).</summary>
        public Dictionary<string, int> Shifts { get; } = new Dictionary<string, int>();
    }
}
