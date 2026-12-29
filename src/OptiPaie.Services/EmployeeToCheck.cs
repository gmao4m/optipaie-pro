using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace OptiPaie.Services
{
    /// <summary>
    /// 1.66.1: what an import could not take from the file (a sex not given, a name only in Arabic, a date dropped…)
    /// kept ON the employee's card, so it is seen when he is opened - not only in the report the user may close.
    /// Stored as one AppSettings line per employee (no new table, no migration); emptied when his card is saved.
    /// </summary>
    public static class EmployeeToCheck
    {
        public static string Key(long employeeId) => "Employee.ToCheck." + employeeId.ToString(CultureInfo.InvariantCulture);

        public static string Text(DateTime importedOn, IEnumerable<string> lines) =>
            "Import du " + importedOn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " / استيراد "
            + importedOn.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + Environment.NewLine
            + string.Join(Environment.NewLine, lines.Select(l => "• " + l));
    }
}
