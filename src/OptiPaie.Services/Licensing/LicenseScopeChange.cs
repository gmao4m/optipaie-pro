using System;
using OptiPaie.Core.Licensing;

namespace OptiPaie.Services.Licensing
{
    /// <summary>
    /// What the user is told when the licence's company scope changes (Mono ⇄ Multi) after a successful
    /// check, and what the "Actualiser la licence" button reports. Pure, so it is testable.
    /// The scope is the one the gate enforces: Multi only when the licence is usable AND carries the
    /// explicit Multi sentinel (maxCompanies = 0) — a failed/offline check never changes it.
    /// </summary>
    public static class LicenseScopeChange
    {
        public const string BecameMultiAr = "تم تحديث ترخيصك: أصبح متعدد الشركات.";
        public const string BecameMultiFr = "Votre licence a été mise à jour : elle est désormais multi-sociétés.";

        public const string BecameMonoFr =
            "Votre licence a été mise à jour : elle est désormais mono-société. Toutes vos entreprises existantes restent " +
            "accessibles et rien n'a été supprimé ; seule la création d'une nouvelle entreprise est bloquée.";
        public const string BecameMonoAr =
            "تم تحديث ترخيصك: أصبح لشركة واحدة. تبقى جميع شركاتك الحالية متاحة ولم يُحذَف أيّ شيء؛ يُمنَع فقط إنشاء شركة جديدة.";

        /// <summary>True when the snapshot entitles to several companies.</summary>
        /// <summary>1.56.0: what the customer reads when the check brought nothing new, whatever the reason.</summary>
        public static readonly string CalmNoNews =
            "تعذّر التحقق في الوقت الحالي. يبقى ترخيصك صالحًا ولم يتغيّر شيء." + Environment.NewLine +
            "La vérification n'a pas pu se faire pour le moment. Votre licence reste valable, rien n'a changé.";

        public static bool IsMulti(LicenseSnapshot s) => s != null && s.IsUsable && s.IsMultiCompany;

        /// <summary>
        /// The message to show when the scope changed between two USABLE snapshots, or null when it did not
        /// (or when either side is not usable — a suspension is a status change, not a scope change).
        /// </summary>
        public static string Describe(LicenseSnapshot before, LicenseSnapshot after)
        {
            if (before == null || after == null || !before.IsUsable || !after.IsUsable) return null;
            bool was = IsMulti(before), now = IsMulti(after);
            if (was == now) return null;
            return now
                ? BecameMultiAr + Environment.NewLine + BecameMultiFr
                : BecameMonoAr + Environment.NewLine + BecameMonoFr;
        }

        /// <summary>The report of a manual "refresh licence" check.</summary>
        public static string RefreshReport(LicenseResult result, LicenseSnapshot before, LicenseSnapshot after)
        {
            string change = Describe(before, after);
            if (change != null) return change;

            switch (result?.Kind ?? LicenseResultKind.Error)
            {
                case LicenseResultKind.Ok:
                    string scope = IsMulti(after) ? "multi-sociétés / متعدد الشركات" : "mono-société / شركة واحدة";
                    return "تم التحقق من ترخيصك: لم يتغيّر شيء (" + scope + ")." + Environment.NewLine +
                           "Licence vérifiée : elle est à jour, rien n'a changé (" + scope + ").";
                case LicenseResultKind.Offline:
                    // 1.56.0: no answer, an error, a restriction page, garbage — all the same calm sentence.
                    return CalmNoNews;
                case LicenseResultKind.NotActivated:
                case LicenseResultKind.NotConfigured:
                    return "لا يوجد ترخيص مفعَّل على هذا الحاسوب." + Environment.NewLine +
                           "Aucune licence n'est activée sur cet ordinateur.";
                case LicenseResultKind.Suspended:
                case LicenseResultKind.Revoked:
                    // Only ever reached through a correctly signed stop for this key and this PC (1.56.0).
                    return "أوقف المزوّد هذا الترخيص. اتصل به." + Environment.NewLine +
                           "Le fournisseur a arrêté cette licence. Contactez-le.";
                default:
                    // 1.56.0: never the server's own words — they can only frighten, never change the licence.
                    return CalmNoNews;
            }
        }
    }
}
