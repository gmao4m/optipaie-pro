using System;
using System.Globalization;
using System.Windows.Data;
using OptiPaie.Core.Security;

namespace OptiPaie.Desktop.Converters
{
    /// <summary>
    /// Masks a salary figure bound directly in XAML (e.g. an employee grid cell) when the signed-in
    /// role may not see pay — the SAME <see cref="Permission.ViewSalary"/> gate every other surface
    /// uses. Reads the app-wide authorization context, so any <c>{Binding Amount, Converter=SalaryMask}</c>
    /// is gated without a per-row view model. The optional parameter is a .NET numeric format
    /// (default "N2"); " DA" is appended to a visible amount to match the existing cells.
    /// </summary>
    public sealed class SalaryMaskConverter : IValueConverter
    {
        // 1.64.0 - THE FREEZE. The gate reads the database (login switch + active users). Asked here, it was
        // read once PER SALARY CELL and WHILE WPF LAYS OUT THE SCREEN: in that phase a wait for a lock does not
        // let Windows reach the screen's thread, and SQLite's connection pool waits for the .NET finalizer,
        // which itself waited for the screen's thread (a COM object to release, e.g. typing or accessibility):
        // the program stopped answering for good - 4 times out of 4 typing in the employee search (study 3).
        // So the answer is worked out OUTSIDE the layout - by the shell on every section opened (Refresh),
        // which is also where a sign-in / sign-out lands - and the converter only reads it.
        private static IAccessContext _known;
        private static bool _knownCanSee;

        /// <summary>Works the gate out now (never call it from a binding or a converter).</summary>
        public static void Refresh(IAccessContext access)
        {
            bool canSee = SalaryVisibility.CanSee(access);
            _knownCanSee = canSee;
            _known = access;
        }

        private static bool CanSee(IAccessContext access)
        {
            if (access != null && ReferenceEquals(access, _known)) return _knownCanSee;
            Refresh(access); // first use only (before the shell opened a section)
            return _knownCanSee;
        }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(value is decimal amount))
            {
                try { amount = System.Convert.ToDecimal(value, culture); }
                catch { return value; }
            }

            string format = parameter as string ?? "N2";
            IAccessContext access = App.Services != null ? App.Services.Authorization : null;
            if (!CanSee(access))
            {
                return SalaryVisibility.Masked;
            }

            // 1.72.0: one number format everywhere — « 60 000,00 DA » (French grouping, never « 60,000.00 »), with
            // unbreakable spaces so an Arabic screen never splits or reverses the number.
            return amount.ToString(format, System.Globalization.CultureInfo.GetCultureInfo("fr-FR")).Replace('\u202F', '\u00A0').Replace(' ', '\u00A0')
                   + "\u00A0" + OptiPaie.Desktop.Localization.UiMoney.Da;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            Binding.DoNothing;
    }
}
