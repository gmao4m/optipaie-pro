namespace OptiPaie.Core.Enums
{
    /// <summary>How a standing (recurring) prime's value is expressed on the employee.</summary>
    public enum StandingValueMode
    {
        /// <summary>A fixed amount in DA (Amount).</summary>
        Amount = 1,

        /// <summary>A percentage of the base salary (Rate, e.g. 15 for 15 %). Follows the days worked.</summary>
        PercentOfBase = 2
    }
}
