using System.Collections.Generic;

namespace OptiPaie.Desktop.Shell
{
    /// <summary>1.73.0: each section's icon and quiet accent colour, in ONE place. The menu entry and the section's
    /// header draw the same icon; the accent (SectionAccent_&lt;key&gt; in the theme) colours only the header icon and
    /// the thin line under the title. Presentation only: the menu's order and entries do not come from here.</summary>
    public static class SectionLook
    {
        private static readonly Dictionary<string, string> Icons = new Dictionary<string, string>
        {
            { "dashboard", "IconDashboard" },
            { "companies", "IconBuilding" },
            { "employees", "IconUsers" },
            { "payroll", "IconCash" },
            { "cnas", "IconShield" },
            { "attestations", "IconFileCertificate" },
            { "ats", "IconBriefcase" },
            { "attendance", "IconFingerprint" },
            { "leave", "IconPlane" },
            { "loans", "IconCoins" },
            { "loansreport", "IconListDetails" },
            { "performance", "IconAward" },
            { "contracts", "IconContract" },
            { "training", "IconSchool" },
            { "assets", "IconLaptop" },
            { "work_certificate", "IconCertificate" },
            { "archive", "IconArchive" },
            { "reports", "IconReport" },
            { "settings", "IconSettings" },
            { "guide", "IconBook" },
        };

        /// <summary>The icon resource key of a section, or null for a key that is not a section.</summary>
        public static string IconKey(string sectionKey) => sectionKey != null && Icons.TryGetValue(sectionKey, out string k) ? k : null;

        public static bool IsSection(string sectionKey) => sectionKey != null && Icons.ContainsKey(sectionKey);

        public static string AccentKey(string sectionKey) => "SectionAccent_" + sectionKey;

        public static string AccentSoftKey(string sectionKey) => "SectionAccentSoft_" + sectionKey;
    }

    /// <summary>1.73.0: every section key (tests check that F1 knows a guide page for each).</summary>
    public static class SectionLookKeys
    {
        public static System.Collections.Generic.IEnumerable<string> All => new[]
        {
            "dashboard", "companies", "employees", "payroll", "cnas", "attestations", "ats", "attendance", "leave", "loans",
            "loansreport", "performance", "contracts", "training", "assets", "work_certificate", "archive", "reports", "settings", "guide",
        };
    }
}
