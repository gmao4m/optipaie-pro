using System;
using OptiPaie.Core.Entities;

namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.65.0: day names and pay items in the program's language, for the SCREENS. The payslip and every other
    /// paper that leaves the company keep the French names (owner's rule of 2026-12-19).
    /// </summary>
    public static class UiNames
    {
        private static readonly string[] Days = { "الأحد", "الإثنين", "الثلاثاء", "الأربعاء", "الخميس", "الجمعة", "السبت" };
        private static readonly string[] ShortDays = { "ح", "ن", "ث", "ر", "خ", "ج", "س" };

        private static bool Arabic => TranslationSource.Instance.IsRightToLeft;

        /// <summary>The day's full name; <paramref name="french"/> when the screen is not in Arabic.</summary>
        public static string Day(DayOfWeek day, string french) => Arabic ? Days[(int)day] : french;

        /// <summary>The day's one-letter Arabic mark (a narrow column); <paramref name="french"/> otherwise.</summary>
        public static string ShortDay(DayOfWeek day, string french) => Arabic ? ShortDays[(int)day] : french;

        /// <summary>A full date: « samedi 19 décembre 2026 » / « السبت 19 ديسمبر 2026 ».</summary>
        public static string FullDate(DateTime d) => Arabic
            ? Days[(int)d.DayOfWeek] + " " + d.Day + " " + UiMonths.ArabicName(d.Month) + " " + d.Year
            : d.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));

        /// <summary>A pay item on screen: its Arabic name when the program is in Arabic and one was written.</summary>
        public static string Item(string nameFr, string nameAr) =>
            Arabic && !string.IsNullOrWhiteSpace(nameAr) ? nameAr.Trim() : nameFr;

        public static string Item(PayrollElement element) => element == null ? string.Empty : Item(element.NameFr, element.NameAr);

        // The evaluation criteria and the base model the program itself writes (migration 0028, the demo company).
        // Stored in French; on an Arabic screen they show in Arabic. What the customer typed is never touched.
        private static readonly System.Collections.Generic.Dictionary<string, string> Criteria =
            new System.Collections.Generic.Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Modèle de base"] = "النموذج الأساسي",
            ["Qualité du travail"] = "جودة العمل",
            ["Respect des délais"] = "احترام الآجال",
            ["Travail d'équipe"] = "العمل الجماعي",
            ["Initiative"] = "روح المبادرة",
            ["Assiduité et discipline"] = "المواظبة والانضباط",
            ["Productivité (pièces / objectif)"] = "الإنتاجية (القطع / الهدف)",
            ["Respect des consignes de sécurité"] = "احترام تعليمات السلامة",
            ["Assiduité"] = "المواظبة",
            ["Objectifs de vente (réalisé / cible)"] = "أهداف البيع (المحقق / المستهدف)",
            ["Relation client"] = "العلاقة مع الزبائن",
            ["Esprit d'équipe"] = "روح الفريق",
            ["Exactitude des tâches"] = "دقة إنجاز المهام",
            ["Respect des délais (%)"] = "احترام الآجال (%)",
            ["Réactivité"] = "سرعة الاستجابة",
            ["Qualité du travail / du code"] = "جودة العمل / البرمجة",
            ["Incidents résolus (réalisé / cible)"] = "الأعطال المعالجة (المحقق / المستهدف)",
            ["Respect des délais de projet"] = "احترام آجال المشروع",
            ["Évolution des compétences"] = "تطور الكفاءات",
            // 1.70.0 — the quick grid (« Évaluer »)
            ["Grille de l'entreprise (1 à 5)"] = "شبكة المؤسسة (من 1 إلى 5)",
            ["Ponctualité"] = "الانضباط في المواعيد",
            ["Rythme"] = "وتيرة العمل",
            ["Respect des consignes"] = "احترام التعليمات",
            ["Travail en équipe"] = "العمل ضمن الفريق",
            ["Propreté et sécurité"] = "النظافة والسلامة"
        };

        /// <summary>True for a criterion or a model name written by the program, not by the customer.</summary>
        public static bool IsProgramCriterion(string name) => name != null && Criteria.ContainsKey(name.Trim());

        /// <summary>An evaluation criterion (or the base model) on screen, in the program's language.</summary>
        public static string Criterion(string name) =>
            Arabic && name != null && Criteria.TryGetValue(name.Trim(), out string ar) ? ar : name;
    }
}
