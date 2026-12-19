using System;
using System.Collections.Generic;
using OptiPaie.Core.TimeClock;

namespace OptiPaie.Core.Interfaces.Repositories
{
    /// <summary>1.57.0 — persistence of linked clocks, device-user links, our record of punches and written days (0052).</summary>
    public interface ITimeClockRepository
    {
        IReadOnlyList<ClockDevice> GetDevices(long companyId);
        ClockDevice GetDevice(long id);
        long SaveDevice(ClockDevice device);
        void DeleteDevice(long id);

        IReadOnlyList<ClockLink> GetLinks(long companyId);
        /// <summary>Insert or replace the link of (company, door, user number).</summary>
        void SaveLink(ClockLink link);
        void DeleteLink(long companyId, string sourceKey, string userNumber);

        /// <summary>Adds the punches not already recorded. Returns how many were new.</summary>
        int AddPunches(long companyId, IEnumerable<StoredPunch> punches);
        IReadOnlyList<StoredPunch> GetPunches(long companyId, DateTime fromInclusive, DateTime toExclusive);
        /// <summary>The earliest punch we hold for a door (null when none).</summary>
        DateTime? FirstPunch(long companyId, string sourceKey);
        /// <summary>The latest punch we hold for a door (null when none).</summary>
        DateTime? LastPunch(long companyId, string sourceKey);
        int CountPunches(long companyId);

        IReadOnlyList<WrittenDay> GetWrittenDays(IEnumerable<long> employeeIds, DateTime from, DateTime to);
        void SaveWrittenDay(WrittenDay day);
    }
}
