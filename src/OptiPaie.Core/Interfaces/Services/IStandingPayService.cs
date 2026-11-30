using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// The primes that come back every month, and the hours the month pays by itself.
    /// <para>
    /// <see cref="Resolve"/> is the ONE place that turns an employee's standing primes and recorded
    /// hours into payroll entries — the month run and the single worksheet both call it, so they always
    /// send the engine the same thing. It never computes pay: it feeds the unchanged engine its inputs.
    /// </para>
    /// </summary>
    public interface IStandingPayService
    {
        /// <summary>The gain elements of the catalog, with how many employees of the company have each one.</summary>
        IReadOnlyList<StandingElementSummary> GetPrimes(long companyId);

        /// <summary>Every active employee of the company, with the selected prime's value when they have it.</summary>
        IReadOnlyList<StandingAssignmentRow> GetAssignments(long companyId, long elementId);

        /// <summary>Gives (or changes) one prime for many employees in one atomic action.</summary>
        Result Assign(long elementId, IEnumerable<long> employeeIds, StandingValue value, DateTime? startMonth, DateTime? endMonth);

        /// <summary>Removes one prime from many employees in one atomic action (their saved payslips are never touched).</summary>
        Result Unassign(long elementId, IEnumerable<long> employeeIds);

        /// <summary>Sets whether a fixed amount of this element follows the days worked (null = back to the default rule).</summary>
        Result SetProration(long elementId, bool? prorate);

        /// <summary>
        /// What the payroll adds by itself for this employee and month: the standing primes that apply and,
        /// when <paramref name="hoursEnabled"/>, the paid hours from attendance — plus, in French and
        /// Arabic, every configured prime it could not apply and why.
        /// </summary>
        StandingPayResolution Resolve(long companyId, Employee employee, int year, int month, ProrationResult proration, bool hoursEnabled);

        /// <summary>Reads "5000", "5 000,50", "15%". False when it is not a positive amount or a percentage of 0–100.</summary>
        bool TryParseValue(string text, out StandingValue value);
    }
}
