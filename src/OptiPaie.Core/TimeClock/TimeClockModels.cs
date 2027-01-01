using System;
using System.Collections.Generic;

namespace OptiPaie.Core.TimeClock
{
    // ============================================================================
    // 1.57.0 — fingerprint clocks. The plain data the device reader, the file readers, the matcher,
    // the week setup and the import share. No behaviour here.
    //
    // THE FOUR LAWS (every class that touches a device obeys them):
    //   1. We only READ from the device. Never delete a log, never change a user, never change a
    //      setting. The one exception: the device clock, only when the customer presses the button.
    //   2. We connect for a second and let go. No permanent connection.
    //   3. The device can only ADD information. No device / busy / dead network / strange answer =
    //      « nothing new ». It never overwrites what a person typed.
    //   4. It may ask, but it may never guess wrong.
    // ============================================================================

    /// <summary>How a device answered (or did not).</summary>
    public enum ClockReach
    {
        /// <summary>Connected, read, released.</summary>
        Ok = 0,
        /// <summary>Nothing answers at that address (switched off, unplugged, wrong address).</summary>
        Unreachable = 1,
        /// <summary>The device accepted the connection but stayed silent: another program holds its line.</summary>
        Busy = 2,
        /// <summary>The device is protected by a communication code we do not have (or the code is wrong).</summary>
        NeedsCode = 3,
        /// <summary>The device answered something we do not understand.</summary>
        Strange = 4,
        /// <summary>1.58.0 — the device took too long; the attempt was abandoned cleanly.</summary>
        TimedOut = 5,
        /// <summary>1.58.0 — a different device answers at the linked device's address (another serial number).</summary>
        OtherDevice = 6
    }

    /// <summary>One device found by the network search, or one linked device read just now.</summary>
    public sealed class ClockInfo
    {
        public string Address { get; set; }
        public int Port { get; set; } = 4370;
        public bool Udp { get; set; }
        public ClockReach Reach { get; set; }
        public string Model { get; set; }
        public string SerialNumber { get; set; }
        public string Firmware { get; set; }
        public int? UserCount { get; set; }
        public int? PunchCount { get; set; }
        /// <summary>1.70.0 — how many punches the device can hold (from its size answer), when it says so.</summary>
        public int? PunchCapacity { get; set; }
        /// <summary>The device's own clock at the moment it was read (its local time), when known.</summary>
        public DateTime? DeviceTime { get; set; }
        /// <summary>The PC's local time at the same moment.</summary>
        public DateTime? PcTime { get; set; }

        /// <summary>Device clock minus PC clock, in whole minutes (positive = the device is ahead).</summary>
        public int? ClockOffsetMinutes =>
            DeviceTime.HasValue && PcTime.HasValue ? (int?)Math.Round((DeviceTime.Value - PcTime.Value).TotalMinutes) : null;
    }

    /// <summary>A person enrolled on the device (Latin only, often truncated).</summary>
    public sealed class ClockUser
    {
        /// <summary>The device's user number (« ID » / « No. » on the device). The permanent link.</summary>
        public string Number { get; set; }
        /// <summary>The device's internal slot (only old 8-byte punch records use it).</summary>
        public int Uid { get; set; }
        public string Name { get; set; }
        public string Card { get; set; }
        public override string ToString() => Number + " " + Name;
    }

    /// <summary>One punch: who (device user number) and exactly when (the device's local time).</summary>
    public sealed class ClockPunch
    {
        public string UserNumber { get; set; }
        public DateTime Time { get; set; }
        /// <summary>The device's own in/out hint (0 in, 1 out, ...). Kept for information; the day rules decide.</summary>
        public int State { get; set; }
        public override string ToString() => UserNumber + " " + Time.ToString("yyyy-MM-dd HH:mm:ss");
    }

    /// <summary>Everything one short read of a device (or one file) returned.</summary>
    public sealed class ClockReading
    {
        public ClockInfo Info { get; set; } = new ClockInfo();
        public List<ClockUser> Users { get; } = new List<ClockUser>();
        public List<ClockPunch> Punches { get; } = new List<ClockPunch>();
        /// <summary>The key that identifies where these punches came from (serial number, or the file's own key).</summary>
        public string SourceKey { get; set; }
        /// <summary>A plain sentence when something went wrong (never an error code).</summary>
        public string Problem { get; set; }
        /// <summary>1.64.4 — a plain sentence to show with the preview (the dates of a file that could be read two ways).</summary>
        public string Notice { get; set; }
        /// <summary>1.70.0 — punches read with an impossible date (before 2000): set aside, counted and said on screen, never silently dropped.</summary>
        public int ImpossibleDates { get; set; }
        public bool Ok => Info.Reach == ClockReach.Ok && Problem == null;
        /// <summary>1.58.0 — the technical report of the attempt that produced this reading (never shown to the customer).</summary>
        public DeviceReport Report { get; set; }
    }

    // ------------------------------------------------------------------ matching

    /// <summary>The four levels of confidence, in order.</summary>
    public enum MatchLevel
    {
        /// <summary>Certain: linked automatically (the number or the card matches, and the name agrees). Never on a cut name (1.64.4).</summary>
        Certain = 1,
        /// <summary>Very strong: linked automatically (the names match exactly, in either order).</summary>
        VeryStrong = 2,
        /// <summary>Likely: proposed, waits for the user to confirm.</summary>
        Likely = 3,
        /// <summary>Ambiguous or nothing close: the user chooses. Never guessed.</summary>
        Ambiguous = 4
    }

    /// <summary>Why the matcher reached its level — always shown to the user.</summary>
    public enum MatchReason
    {
        None = 0,
        SameNumberAndName,
        SameCard,
        AlreadyLinked,
        AlreadyLinkedOtherDevice,
        SameNamePairConfirmed,
        ExactName,
        ExactNameReversed,
        Truncated,
        TruncatedLearned,
        ArabicReadsTheSame,
        SpellingVariant,
        SpellingLearned,
        NearTie,
        NumberButOtherName,
        NameChangedOnDevice,
        NothingClose,
        Ignored,
        /// <summary>The user said « ce n'est pas lui »: never automatic again for this device user, the user chooses.</summary>
        RejectedByUser
    }

    /// <summary>One employee the matcher considered for a device user, with its score.</summary>
    public sealed class MatchCandidate
    {
        public long EmployeeId { get; set; }
        public string Display { get; set; }
        public double Score { get; set; }
        public MatchReason Reason { get; set; }
    }

    /// <summary>The matcher's verdict for one device user.</summary>
    public sealed class MatchVerdict
    {
        public ClockUser User { get; set; }
        public MatchLevel Level { get; set; }
        public MatchReason Reason { get; set; }
        /// <summary>The employee linked (levels 1-2) or proposed (level 3). Null at level 4.</summary>
        public long? EmployeeId { get; set; }
        public List<MatchCandidate> Candidates { get; } = new List<MatchCandidate>();
        /// <summary>True when the user chose « ignore for ever » for this device user.</summary>
        public bool Ignored { get; set; }
        public bool IsAutomatic => !Ignored && EmployeeId.HasValue && (Level == MatchLevel.Certain || Level == MatchLevel.VeryStrong);
    }

    /// <summary>A link the user (or the matcher at levels 1-2) made, stored for ever.</summary>
    public sealed class ClockLink
    {
        public long Id { get; set; }
        public long CompanyId { get; set; }
        public string SourceKey { get; set; }
        public string UserNumber { get; set; }
        public string DeviceName { get; set; }
        public string Card { get; set; }
        /// <summary>Null when the device user is ignored.</summary>
        public long? EmployeeId { get; set; }
        public bool Ignored { get; set; }
        /// <summary>True when a person confirmed it (not the matcher on its own).</summary>
        public bool ByUser { get; set; }
        public int Level { get; set; }
        public string Reason { get; set; }
        public DateTime? CreatedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
    }

    // ------------------------------------------------------------------ the week

    /// <summary>The three states of a day. Nothing more complicated than that.</summary>
    public enum DayKind
    {
        Full = 0,
        Half = 1,
        Rest = 2
    }

    /// <summary>One day of the week: its kind, its hours, its optional break.</summary>
    public sealed class DayPlan
    {
        public DayKind Kind { get; set; }
        /// <summary>"08:00". For a shift that ends after midnight, End is earlier than Start.</summary>
        public string Start { get; set; } = "08:00";
        public string End { get; set; } = "17:00";
        /// <summary>One break of N minutes (0 = none). Ignored when the day is split.</summary>
        public int BreakMinutes { get; set; }
        /// <summary>Split day: the morning ends at SplitEnd and the afternoon starts at SplitStart (e.g. 12:00 / 13:00).</summary>
        public bool Split { get; set; }
        public string SplitEnd { get; set; } = "12:00";
        public string SplitStart { get; set; } = "13:00";

        public DayPlan Clone() => (DayPlan)MemberwiseClone();
    }

    /// <summary>A date range with different hours (Ramadan, summer hours): one row the customer adds.</summary>
    public sealed class PlanOverride
    {
        public string Label { get; set; }
        public DateTime From { get; set; }
        public DateTime To { get; set; }
        /// <summary>Seven days, index 0 = Sunday … 6 = Saturday.</summary>
        public List<DayPlan> Days { get; set; } = new List<DayPlan>();
    }

    /// <summary>The few employees who differ (a guard, a part-timer): only the days that differ are stored.</summary>
    public sealed class EmployeePlan
    {
        public long EmployeeId { get; set; }
        /// <summary>Index 0 = Sunday … 6 = Saturday; null = follows the company week that day.</summary>
        public List<DayPlan> Days { get; set; } = new List<DayPlan>();
    }

    /// <summary>The settings under the week (every rule we cannot confirm is a setting with a default).</summary>
    public sealed class PunchRules
    {
        /// <summary>Minutes late before it counts as late.</summary>
        public int LateToleranceMinutes { get; set; } = 10;
        /// <summary>Minutes before the end before it counts as leaving early.</summary>
        public int EarlyToleranceMinutes { get; set; } = 10;
        /// <summary>Shortest overtime block, in minutes (anything shorter is not counted).</summary>
        public int MinOvertimeMinutes { get; set; } = 30;
        /// <summary>Two punches closer than this are one event.</summary>
        public int DoublePunchSeconds { get; set; } = 60;
        /// <summary>A working day with no punch at all: true = absent (flagged), false = nothing is written.</summary>
        public bool NoPunchMeansAbsent { get; set; } = true;
        /// <summary>The device clock may differ from the PC by this many minutes before we warn.</summary>
        public int ClockWarnMinutes { get; set; } = 3;
        /// <summary>How long after the end of a shift a punch still belongs to it (night shifts), in hours.</summary>
        public int ShiftGraceHours { get; set; } = 4;
        /// <summary>Overtime worked between these hours is night overtime (paid at the night rate already in the program).</summary>
        public string NightStart { get; set; } = "21:00";
        public string NightEnd { get; set; } = "05:00";
        /// <summary>
        /// 1.71.0 — one device at the entrance only: a punch means present, the first punch of the day is the arrival,
        /// no exit is asked for, worked hours come from the planned day, overtime is never invented. Set at each import
        /// from <see cref="PointagePrefs"/> (whatever a stored week says, the import overwrites it).
        /// </summary>
        public bool EntryOnly { get; set; }
    }

    /// <summary>1.71.0 — how many devices the company punches on.</summary>
    public enum DeviceMode
    {
        /// <summary>Decided from the punches: mostly one punch a day per person = entry only.</summary>
        Auto = 0,
        /// <summary>One device at the entrance: a punch means present.</summary>
        EntryOnly = 1,
        /// <summary>Arrival and departure are both punched (one device used twice, or two devices).</summary>
        EntryAndExit = 2
    }

    /// <summary>1.73.0 — « Comment enregistrez-vous la présence ? », asked once on the attendance screen, changeable in
    /// « Réglages du pointage ». Only decides what the screen SHOWS (and whether the devices are read by themselves):
    /// changing it never deletes or changes a single attendance day or punch.</summary>
    public enum RecordMode
    {
        /// <summary>Not answered yet: the screen asks.</summary>
        NotAsked = 0,
        /// <summary>The manager enters attendance himself: no device button, status or reading anywhere.</summary>
        Manual = 1,
        /// <summary>Read from the fingerprint device.</summary>
        Device = 2,
        /// <summary>Device, with correction by hand.</summary>
        Both = 3
    }

    /// <summary>1.71.0 — the « Réglages du pointage » that are not the working week (one JSON setting per company).</summary>
    public sealed class PointagePrefs
    {
        /// <summary>Read the devices by themselves: when the program opens, then every 15 minutes.</summary>
        public bool AutoSync { get; set; } = true;
        /// <summary>« Mettre automatiquement dans la présence » — OFF by default. Never touches a day changed by hand.</summary>
        public bool AutoInsert { get; set; }
        public DeviceMode Mode { get; set; } = DeviceMode.Auto;
        /// <summary>Punches before this day stay stored but are left out of the figures and the attendance. Null = the month the first device was linked.</summary>
        public DateTime? CountFrom { get; set; }
        /// <summary>The customer saved the start time and the tolerance at least once (until then, the screen says they are the defaults).</summary>
        public bool StartConfirmed { get; set; }
        /// <summary>1.73.0 — how the company records attendance (see <see cref="RecordMode"/>).</summary>
        public RecordMode RecordMode { get; set; }
    }

    /// <summary>1.71.0 — the last automatic (or manual) read, for the status line of the attendance screen.</summary>
    public sealed class ClockSyncState
    {
        public DateTime? LastTryUtc { get; set; }
        public DateTime? LastOkUtc { get; set; }
        /// <summary>Null when the last try worked; else the plain sentence (FR / AR) of what to do.</summary>
        public string Problem { get; set; }
        public int NewPunches { get; set; }
        public int DaysWritten { get; set; }
        public string Model { get; set; }
        public string Serial { get; set; }
        public string Address { get; set; }
        public int People { get; set; }
        public int Punches { get; set; }
        public DateTime? Oldest { get; set; }
        public DateTime? Newest { get; set; }
        public int Devices { get; set; }
    }

    /// <summary>1.71.0 — a day the device wrote and a person changed afterwards: hers, kept, marked « modifié à la main ».</summary>
    public sealed class HandDay
    {
        public long EmployeeId { get; set; }
        public DateTime Date { get; set; }
        /// <summary>What the device had written (« Présent 07:52 »), to go back to it in one click.</summary>
        public string DeviceText { get; set; }
        /// <summary>1.73.0: who changed it (the journal's user), when known.</summary>
        public string ChangedBy { get; set; }
        /// <summary>1.73.0: when it was last changed (the day's own time stamp).</summary>
        public DateTime? ChangedAtUtc { get; set; }
    }

    /// <summary>One saved version of the whole setup. A new version applies from <see cref="EffectiveFrom"/>
    /// onward only — a month already closed is never re-read with a newer setup.</summary>
    public sealed class WeekSetup
    {
        /// <summary>1.71.0 — saved from « Réglages du pointage » (the customer confirmed the start time and the days).</summary>
        public bool Confirmed { get; set; }
        public DateTime EffectiveFrom { get; set; } = new DateTime(2000, 1, 1);
        /// <summary>Seven days, index 0 = Sunday … 6 = Saturday.</summary>
        public List<DayPlan> Days { get; set; } = new List<DayPlan>();
        public PunchRules Rules { get; set; } = new PunchRules();
        public List<PlanOverride> Overrides { get; set; } = new List<PlanOverride>();
        public List<EmployeePlan> Employees { get; set; } = new List<EmployeePlan>();
    }

    // ------------------------------------------------------------------ days

    /// <summary>What the punches say about one employee's day, before anything is written.</summary>
    public enum DayFinding
    {
        Worked = 0,
        Late = 1,
        LeftEarly = 2,
        LateAndLeftEarly = 3,
        MissingPunch = 4,
        Absent = 5,
        RestDayWorked = 6,
        HolidayWorked = 7,
        OnLeave = 8,
        NotScheduled = 9
    }

    /// <summary>One employee-day as the device sees it.</summary>
    public sealed class DayResult
    {
        public long EmployeeId { get; set; }
        public DateTime Date { get; set; }
        public DayFinding Finding { get; set; }
        public string FirstPunch { get; set; }
        public string LastPunch { get; set; }
        public int PunchCount { get; set; }
        public decimal WorkedHours { get; set; }
        public int LateMinutes { get; set; }
        public int EarlyMinutes { get; set; }
        public decimal OvertimeHours { get; set; }
        public decimal NightHours { get; set; }
        /// <summary>True when a person must look at it (missing punch, absent, leave contradicted…).</summary>
        public bool Flagged { get; set; }
        /// <summary>The plain reason shown with a flag.</summary>
        public string Note { get; set; }
    }

    // ------------------------------------------------------------------ what is stored (migration 0052)

    /// <summary>A clock linked once, for ever.</summary>
    public sealed class ClockDevice
    {
        public long Id { get; set; }
        public long CompanyId { get; set; }
        public string Name { get; set; }
        public string Address { get; set; }
        public int Port { get; set; } = 4370;
        public bool Udp { get; set; }
        public int CommKey { get; set; }
        public string SerialNumber { get; set; }
        public string Model { get; set; }
        public string SourceKey { get; set; }
        public DateTime? LastReadUtc { get; set; }
        public bool IsDeleted { get; set; }
        public DateTime? CreatedAtUtc { get; set; }
        public DateTime? UpdatedAtUtc { get; set; }
        public string Display => (string.IsNullOrWhiteSpace(Name) ? (Model ?? "Pointeuse") : Name) + (string.IsNullOrWhiteSpace(Address) ? string.Empty : " — " + Address);
    }

    /// <summary>One punch in our own record (door + user number + exact second).</summary>
    public sealed class StoredPunch
    {
        public string SourceKey { get; set; }
        public string UserNumber { get; set; }
        public DateTime Time { get; set; }
        public int State { get; set; }
    }

    /// <summary>What the import last wrote into one attendance day.</summary>
    public sealed class WrittenDay
    {
        public long EmployeeId { get; set; }
        public DateTime WorkDate { get; set; }
        public string Fingerprint { get; set; }
    }
}
