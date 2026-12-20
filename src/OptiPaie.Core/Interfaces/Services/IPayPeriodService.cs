using System;
using System.Collections.Generic;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Payroll;
using OptiPaie.Core.Primitives;

namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>1.67.0 « Période de paie »: which days each pay month covers, and the change from one way to another.</summary>
    public interface IPayPeriodService
    {
        /// <summary>The days of a pay month (the calendar month unless the company chose otherwise).</summary>
        PayWindow GetWindow(long companyId, int year, int month);

        /// <summary>The pay month a day belongs to.</summary>
        PayWindow GetWindowOfDay(long companyId, DateTime day);

        /// <summary>What the company chose last (it may start in a month to come).</summary>
        PayPeriodChoice GetChoice(long companyId);

        /// <summary>The months a change can start from; a month already paid is listed too, so the refusal can be read.</summary>
        IReadOnlyList<PayPeriodStart> GetStarts(long companyId);

        /// <summary>The change, day by day, before anything is saved.</summary>
        PayPeriodSwitch Preview(long companyId, PayPeriodChoice choice);

        /// <summary>Saves the change (settings permission). Refused exactly when the preview says so.</summary>
        Result Save(long companyId, PayPeriodChoice choice);
    }
}
