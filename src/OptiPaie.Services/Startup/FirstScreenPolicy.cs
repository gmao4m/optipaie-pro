namespace OptiPaie.Services.Startup
{
    /// <summary>What this PC holds on disk, read once at startup. Every field is a plain fact; none is asked of the user.</summary>
    public sealed class InstallTraces
    {
        /// <summary>The program can be used right now (a valid licence or a running trial).</summary>
        public bool CanUseNow { get; set; }

        /// <summary>The « activated once » mark (in the database, or its copy in the data folder).</summary>
        public bool ActivatedMark { get; set; }

        /// <summary>A licence is stored in the database (even one that no longer verifies on this PC).</summary>
        public bool StoredLicence { get; set; }

        /// <summary>A local owner account (email + password) exists.</summary>
        public bool Account { get; set; }

        /// <summary>The owner was established once (1.42.0 and later).</summary>
        public bool OwnerEstablished { get; set; }

        /// <summary>At least one company that is not the demonstration company.</summary>
        public bool OwnCompany { get; set; }

        /// <summary>A 48-hour trial was started on this PC at some point.</summary>
        public bool TrialEverStarted { get; set; }
    }

    /// <summary>Which first screen (if any) the program shows before opening.</summary>
    public enum FirstScreen
    {
        /// <summary>Nothing: the program opens as it did yesterday.</summary>
        None,

        /// <summary>A brand-new PC: « Commencer », then one short form.</summary>
        Welcome,

        /// <summary>The 48-hour trial is over and no key was ever typed on this PC: the key only.</summary>
        TrialOver
    }

    /// <summary>
    /// 1.62.0 — RULE 1: data on disk means the customer is never asked to activate, register or create anything.
    /// Any trace of a past activation opens the program. The ONLY case still shown a screen with data present is a
    /// PC whose free trial ended and on which nothing was ever activated (that is the purchase itself).
    /// </summary>
    public static class FirstScreenPolicy
    {
        public static FirstScreen Decide(InstallTraces t)
        {
            if (t == null) return FirstScreen.None; // nothing could be read: never block on a reading problem
            if (t.CanUseNow || IsReturning(t)) return FirstScreen.None;
            return t.TrialEverStarted ? FirstScreen.TrialOver : FirstScreen.Welcome;
        }

        /// <summary>
        /// True when anything on this PC shows that it was activated once. An account, an established owner or the
        /// customer's own company count only when no trial was ever started here: on a trial PC those three are made
        /// during the trial and prove nothing about a purchase.
        /// </summary>
        public static bool IsReturning(InstallTraces t)
        {
            if (t == null) return true;
            if (t.ActivatedMark || t.StoredLicence) return true;
            if (t.TrialEverStarted) return false;
            return t.Account || t.OwnerEstablished || t.OwnCompany;
        }
    }
}
