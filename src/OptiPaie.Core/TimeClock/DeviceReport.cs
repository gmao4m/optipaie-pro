using System;
using System.Collections.Generic;

namespace OptiPaie.Core.TimeClock
{
    /// <summary>
    /// 1.58.0 — the small technical report written after EVERY attempt to reach a fingerprint device (search,
    /// address typed, read, clock, USB file), whether it worked or not. It is for the support, never for the
    /// customer's screen.
    ///
    /// What it may hold: program and Windows versions, what the DEVICE said about itself (model, firmware,
    /// serial), every protocol variant tried with what came back and how long it took, counts, the first and
    /// last punch dates, the clock offset, the SHAPE of a file's first line, and full technical error detail.
    /// What it never holds: an employee name, a salary, an amount, a company name, a name stored on the
    /// device (masked: first two letters + length), or anything read from the payroll database.
    /// </summary>
    public sealed class DeviceReport
    {
        public const int FormatVersion = 1;

        public int Format { get; set; } = FormatVersion;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
        public long TotalMs { get; set; }

        /// <summary>search | address | read | clock | file.</summary>
        public string Kind { get; set; }

        /// <summary>ok | found | nothing_found | unreachable | busy | needs_code | strange | interrupted | timed_out | other_device | cancelled | file_not_understood | file_needs_columns.</summary>
        public string Outcome { get; set; }

        public bool Worked { get; set; }

        public string ProgramVersion { get; set; }
        public string WindowsVersion { get; set; }

        // ------------------------------------------------------------------ the device, as it described itself
        public string Address { get; set; }
        public int? Port { get; set; }
        public string Model { get; set; }
        public string Firmware { get; set; }
        public string Serial { get; set; }

        // ------------------------------------------------------------------ the variants
        /// <summary>Every variant tried, in order, with what came back.</summary>
        public List<DeviceReportStep> Steps { get; set; } = new List<DeviceReportStep>();

        /// <summary>The variant that answered properly (null: none did).</summary>
        public string Succeeded { get; set; }

        /// <summary>True when the device's remembered variant was used straight away.</summary>
        public bool UsedRemembered { get; set; }

        // ------------------------------------------------------------------ what was read
        public int? DevicesFound { get; set; }
        public int? UsersOnDevice { get; set; }
        public int? PunchesOnDevice { get; set; }
        public int? UsersRead { get; set; }
        public int? PunchesRead { get; set; }
        public string FirstPunch { get; set; }
        public string LastPunch { get; set; }
        public int? ClockOffsetMinutes { get; set; }

        /// <summary>How the names stored on the device look — never the names themselves.</summary>
        public DeviceReportNames Names { get; set; }

        /// <summary>A USB / exported file.</summary>
        public DeviceReportFile File { get; set; }

        /// <summary>Full technical detail of every error (sanitised: no names, no amounts, no paths).</summary>
        public List<string> Errors { get; set; } = new List<string>();

        /// <summary>NOT part of the report: the exact text saved on this PC (what « Copier » and « Envoyer » use).</summary>
        public string SavedText { get; set; }

        /// <summary>NOT part of the report: where it was saved on this PC (null when the disk refused).</summary>
        public string SavedPath { get; set; }
    }

    /// <summary>One variant tried, or one host looked at during a search.</summary>
    public sealed class DeviceReportStep
    {
        /// <summary>e.g. « tcp/checksum-before/buffered ».</summary>
        public string Variant { get; set; }
        public string Address { get; set; }
        /// <summary>ok | silent | refused | closed | garbage | needs_code | strange | timed_out | skipped | unreachable | cancelled.</summary>
        public string Result { get; set; }
        public long Ms { get; set; }
        /// <summary>Every exchange of that variant: « CONNECT → ACK_OK 8 B 3 ms 5007… » (hex only for replies that carry no person data).</summary>
        public List<string> Exchanges { get; set; } = new List<string>();
    }

    public sealed class DeviceReportNames
    {
        public int Latin { get; set; }
        public int Arabic { get; set; }
        public int Unreadable { get; set; }
        public int Empty { get; set; }
        /// <summary>At most five masked samples: « Ab·7 » (first two letters, then the length).</summary>
        public List<string> Samples { get; set; } = new List<string>();
    }

    public sealed class DeviceReportFile
    {
        /// <summary>The file name with every word masked except the known device-file words (attlog, glog…).</summary>
        public string Name { get; set; }
        public string Extension { get; set; }
        public long Size { get; set; }
        /// <summary>The first line's SHAPE: 9 for a digit, A/a for a Latin letter, ع for an Arabic letter, separators kept.</summary>
        public string FirstLineShape { get; set; }
        public bool Recognised { get; set; }
        /// <summary>zk_attlog | zk_glog | table | encrypted | empty | unknown.</summary>
        public string Format { get; set; }
        public int? Lines { get; set; }
    }
}
