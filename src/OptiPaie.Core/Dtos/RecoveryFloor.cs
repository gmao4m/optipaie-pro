namespace OptiPaie.Core.Dtos
{
    /// <summary>The company's « minimum que l'employé garde toujours » setting (1.49.0).</summary>
    public sealed class RecoveryFloor
    {
        /// <summary>The default: one third of the net (an exact third, 33,333…%).</summary>
        public static readonly decimal DefaultPercent = 100m / 3m;

        /// <summary>Percentage of the net (before loan/advance deductions) the worker always keeps.</summary>
        public decimal Percent { get; set; } = DefaultPercent;

        /// <summary>Optional floor in dinars: the worker keeps at least this (never more than his net).</summary>
        public decimal? MinimumAmount { get; set; }

        /// <summary>True when nothing was saved for the company: the default applies.</summary>
        public bool IsDefault { get; set; }
    }
}
