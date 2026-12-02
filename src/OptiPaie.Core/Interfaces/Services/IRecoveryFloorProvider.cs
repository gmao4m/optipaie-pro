namespace OptiPaie.Core.Interfaces.Services
{
    /// <summary>
    /// « Minimum que l'employé garde toujours » (1.49.0): how much of his net a worker always keeps
    /// when loans and advances are withheld. The loan/advance deduction stops at that floor; the rest
    /// is carried to the next month. A company setting: a percentage of the net (default one third)
    /// and an optional floor in dinars.
    /// </summary>
    public interface IRecoveryFloorProvider
    {
        /// <param name="netBeforeRecovery">The payslip's net BEFORE any loan/advance deduction.</param>
        /// <returns>The amount the worker keeps, never more than <paramref name="netBeforeRecovery"/>, never below 0.</returns>
        decimal MinimumKept(long companyId, decimal netBeforeRecovery);
    }
}
