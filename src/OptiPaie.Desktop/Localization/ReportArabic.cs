using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using OptiPaie.Core.Dtos;

namespace OptiPaie.Desktop.Localization
{
    /// <summary>
    /// 1.64.0: the « Rapports » screen in Arabic. The reports are built in French by the report engine (also used
    /// for the printed sheet); on an Arabic screen their title, subtitle, columns and the program's own cell words
    /// (contract kinds, statuses, months, totals) are shown in Arabic. What the customer typed (names, posts,
    /// equipment, trainings) is shown as typed. Figures are never touched.
    /// </summary>
    public static class ReportArabic
    {
        /// <summary>Whole texts: report names, titles, columns, cell words.</summary>
        private static readonly Dictionary<string, string> Exact = new Dictionary<string, string>
        {
            // catalog + titles
            ["Effectif (roster)"] = "التعداد (قائمة الموظفين)",
            ["Effectif — roster"] = "التعداد — قائمة الموظفين",
            ["Mouvements du personnel (turnover)"] = "حركة المستخدمين (الدوران)",
            ["Registre du personnel"] = "سجل المستخدمين",
            ["Synthèse de présence"] = "ملخص الحضور",
            ["Passif de congés"] = "رصيد العطل المستحقة",
            ["Encours des prêts"] = "القروض الجارية",
            ["Conformité formation"] = "مطابقة التكوين",
            ["Formations et habilitations qui expirent"] = "تكوينات وتأهيلات تنتهي صلاحيتها",
            ["Formations et habilitations : expirations"] = "تكوينات وتأهيلات: انتهاء الصلاحية",
            ["Coût de la formation de l'année"] = "تكلفة التكوين للسنة",
            ["Inventaire du matériel"] = "جرد العتاد",
            ["Matériel détenu : qui, depuis quand, valeur, en retard"] = "العتاد المحوز: من، منذ متى، القيمة، المتأخر",
            ["Matériel détenu"] = "العتاد المحوز",
            ["Évaluations faites et non faites de l'année"] = "التقييمات المنجزة وغير المنجزة للسنة",
            ["Entonnoir de recrutement"] = "مسار التوظيف",
            ["Employés sans contrat : paie du mois"] = "موظفون بدون عقد: أجور الشهر",
            ["DAS-CACOBATPH — déclaration des salaires"] = "DAS-CACOBATPH — التصريح بالأجور",
            ["DAC-CACOBATPH — déclaration des cotisations"] = "DAC-CACOBATPH — التصريح بالاشتراكات",
            // columns
            ["N°"] = "الرقم", ["Employé"] = "الموظف", ["Département"] = "القسم", ["Poste"] = "المنصب", ["Contrat"] = "العقد",
            ["Embauche"] = "التوظيف", ["Salaire de base"] = "الأجر القاعدي", ["Mois"] = "الشهر", ["Entrées"] = "الدخول",
            ["Sorties"] = "الخروج", ["Solde"] = "الرصيد", ["N° d'ordre"] = "الرقم الترتيبي", ["Nom et prénom"] = "اللقب والاسم",
            ["Naissance (date et lieu)"] = "الميلاد (التاريخ والمكان)", ["Qualification"] = "التأهيل", ["Entrée"] = "الدخول",
            ["Sortie"] = "الخروج", ["Motif de sortie"] = "سبب الخروج", ["Présents"] = "الحاضرون", ["Absents"] = "الغائبون",
            ["Retards"] = "التأخرات", ["Congés"] = "العطل", ["Heures"] = "الساعات", ["H. supp."] = "ساعات إضافية",
            ["Droit"] = "الحق", ["Pris"] = "المأخوذ", ["En attente"] = "قيد الانتظار", ["Restant"] = "المتبقي",
            ["Montant"] = "المبلغ", ["Remboursé"] = "المسدَّد", ["Reste dû"] = "الباقي", ["Statut"] = "الحالة",
            ["Formation"] = "التكوين", ["Domaine"] = "المجال", ["Participants"] = "المشاركون", ["Réussis"] = "الناجحون",
            ["Coût"] = "التكلفة", ["Formation / habilitation"] = "التكوين / التأهيل", ["Organisme"] = "الهيئة",
            ["Expire le"] = "تنتهي في", ["Situation"] = "الوضعية", ["Date"] = "التاريخ", ["Coût de la session"] = "تكلفة الدورة",
            ["Part de l'employé (DA)"] = "حصة الموظف (دج)", ["Matériel"] = "العتاد", ["Catégorie"] = "الفئة",
            ["N° série"] = "الرقم التسلسلي", ["Valeur"] = "القيمة", ["Détenteur"] = "الحائز", ["Depuis"] = "منذ",
            ["Valeur (DA)"] = "القيمة (دج)", ["Période"] = "الفترة", ["Note"] = "العلامة", ["Évaluateur"] = "المقيِّم",
            ["Postes"] = "المناصب", ["Candidats"] = "المترشحون", ["Recrutés"] = "الموظَّفون", ["Brut"] = "الإجمالي",
            ["Retenues"] = "الاقتطاعات", ["Net à payer"] = "الصافي للدفع", ["En retard (DA)"] = "متأخر (دج)",
            // cell words of the program
            ["CDI"] = "عقد غير محدد المدة", ["CDD"] = "عقد محدد المدة", ["Stage"] = "تربص", ["Autre"] = "أخرى",
            ["Soldé"] = "مسدَّد", ["En cours"] = "جارٍ", ["Attribué"] = "مُسلَّم", ["Réformé"] = "مُستبعَد", ["Véhicule"] = "مركبة",
            ["Outillage"] = "أدوات", ["Ordinateur"] = "حاسوب", ["Ouverte"] = "مفتوحة", ["Fermée"] = "مغلقة", ["Pourvue"] = "مشغولة",
            ["Faite"] = "منجزة", ["NON FAITE"] = "غير منجزة", ["Planifiée"] = "مبرمجة", ["En poste"] = "في المنصب",
            ["TOTAL"] = "المجموع", ["Total"] = "المجموع", ["EXPIRE AUJOURD'HUI"] = "تنتهي اليوم",
        };

        private static readonly string[] MonthsFr =
            { "Janvier", "Février", "Mars", "Avril", "Mai", "Juin", "Juillet", "Août", "Septembre", "Octobre", "Novembre", "Décembre" };
        private static readonly string[] MonthsAr =
            { "جانفي", "فيفري", "مارس", "أفريل", "ماي", "جوان", "جويلية", "أوت", "سبتمبر", "أكتوبر", "نوفمبر", "ديسمبر" };

        /// <summary>Pieces of the subtitles and totals (longest first so a short piece never cuts a longer one).</summary>
        private static readonly (string Fr, string Ar)[] Pieces = new[]
        {
            ("coût d'une session partagé à parts égales entre ses participants", "تكلفة الدورة مقسّمة بالتساوي على المشاركين"),
            ("dates saisies par l'utilisateur", "تواريخ أدخلها المستخدم"),
            ("inscrit(s), par ordre d'embauche", "مسجَّل، حسب ترتيب التوظيف"),
            ("jour(s) restants au total", "يوم متبقٍّ إجمالًا"),
            ("expire(nt) dans les 30 jours", "تنتهي خلال 30 يومًا"),
            ("article(s) détenu(s), valeur", "قطعة محوزة، القيمة"),
            ("employé(s) actif(s)", "موظف نشط"),
            ("net sans contrat", "الصافي بدون عقد"),
            ("déjà expirée(s)", "منتهية بالفعل"),
            ("candidat(s)", "مترشح"),
            ("recruté(s)", "موظَّف"),
            ("non faite(s)", "غير منجزة"),
            ("faite(s)", "منجزة"),
            ("encours actif", "الجاري النشط"),
            ("budget total", "الميزانية الإجمالية"),
            ("valeur totale", "القيمة الإجمالية"),
            ("en retard :", "متأخر:"),
            ("en retard", "متأخر"),
            ("article(s)", "قطعة"),
            ("entrée(s)", "دخول"),
            ("sortie(s)", "خروج"),
            ("TOTAL ENTREPRISE", "مجموع المؤسسة"),
            ("TOTAL entreprise", "مجموع المؤسسة"),
            ("TOTAL sans contrat", "المجموع بدون عقد"),
            ("TOTAL avec contrat", "المجموع بعقد"),
            ("Mouvements du personnel", "حركة المستخدمين"),
            ("Passif de congés", "رصيد العطل المستحقة"),
            ("Coût de la formation", "تكلفة التكوين"),
            ("Évaluations", "التقييمات"),
            (": faites et non faites", ": المنجزة وغير المنجزة"),
            ("EXPIRÉE depuis", "منتهية منذ"),
            ("valeur", "القيمة"),
            ("total", "المجموع"),
            (" sur ", " من "),
            (" DA", " دج"),
        };

        public static string Name(string french) => Translate(french, true);

        /// <summary>The same table with its words in Arabic (a new object; the French one is kept for the export).</summary>
        public static ReportTable Table(ReportTable t)
        {
            if (t == null) return null;
            return new ReportTable
            {
                Title = Translate(t.Title, true),
                Subtitle = Translate(t.Subtitle, true),
                Columns = t.Columns.Select(c => Translate(c, true)).ToList(),
                Rows = t.Rows.Select(r => (IReadOnlyList<string>)r.Select(Cell).ToList()).ToList(),
                NumericColumns = t.NumericColumns
            };
        }

        private static readonly Regex TotalOf = new Regex(@"^Total (.+)$");
        private static readonly Regex BornIn = new Regex(@"^(\d{2}/\d{2}/\d{4}) à (.+)$");

        private static string Cell(string cell)
        {
            if (string.IsNullOrEmpty(cell)) return cell;
            string trimmed = cell.Trim();
            if (Exact.TryGetValue(trimmed, out string ar)) return ar;
            for (int m = 0; m < 12; m++) if (trimmed == MonthsFr[m]) return MonthsAr[m];
            Match born = BornIn.Match(trimmed);
            if (born.Success) return born.Groups[1].Value + " بـ " + born.Groups[2].Value;
            if (trimmed.StartsWith("TOTAL", System.StringComparison.Ordinal) || trimmed.Contains(" en retard") || trimmed.EndsWith("article(s)", System.StringComparison.Ordinal))
                return Pieces.Aggregate(trimmed, (s, p) => s.Replace(p.Fr, p.Ar));
            Match total = TotalOf.Match(trimmed);
            if (total.Success) return "المجموع: " + total.Groups[1].Value;
            return cell;
        }

        private static string Translate(string text, bool pieces)
        {
            if (string.IsNullOrEmpty(text)) return text;
            if (Exact.TryGetValue(text.Trim(), out string ar)) return ar;
            string s = text;
            if (pieces)
            {
                foreach ((string fr, string a) in Pieces) s = s.Replace(fr, a);
                for (int m = 0; m < 12; m++) s = Regex.Replace(s, @"\b" + MonthsFr[m] + @"\b", MonthsAr[m]);
                foreach (KeyValuePair<string, string> e in Exact.Where(e => e.Key.Length > 6)) s = s.Replace(e.Key, e.Value);
            }
            return s;
        }
    }
}
