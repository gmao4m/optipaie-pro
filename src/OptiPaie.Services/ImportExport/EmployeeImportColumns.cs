using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using OptiPaie.Common.Text;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;

namespace OptiPaie.Services.ImportExport
{
    /// <summary>
    /// The single catalogue of importable/exportable employee columns and the exact parse/format
    /// rules for each. Export writes the French label and ISO dates.
    ///
    /// 1.68.0 - THE IMPORT NEVER REFUSES A ROW FOR A VALUE. Only the family name and the first name are required.
    /// Every other value is read generously (any case, with or without accents, Arabic or Latin digits, a leading
    /// apostrophe, extra or non-breaking spaces, the program's own on-screen words). A value that still cannot be
    /// read is left empty or set to its safe default, the employee is created, and a NOTE names the row, the
    /// column and what was done, so it can be finished in his file. Identifiers (NSS, pièce d'identité, RIB) are
    /// text: leading zeros are kept, never turned into a number.
    /// </summary>
    public static class EmployeeImportColumns
    {
        // -- field keys --
        public const string LastNameFr = "LastNameFr";
        public const string FirstNameFr = "FirstNameFr";
        public const string LastNameAr = "LastNameAr";

        /// <summary>1.66.1: the name columns are required in EITHER script - the Arabic twin of a French name column
        /// (« Nom » ↔ « Nom (arabe) », « Prénom » ↔ « Prénom (arabe) »), or null for any other column.</summary>
        public static string NameTwin(string key) =>
            key == LastNameFr ? LastNameAr : key == FirstNameFr ? FirstNameAr : null;
        public const string FirstNameAr = "FirstNameAr";
        public const string Gender = "Gender";
        public const string BirthDate = "BirthDate";
        public const string BirthPlace = "BirthPlace";
        public const string NationalId = "NationalId";
        public const string Nss = "Nss";
        public const string Address = "Address";
        public const string HireDate = "HireDate";
        public const string ExitDate = "ExitDate";
        public const string Category = "Category";
        public const string Department = "Department";
        public const string Poste = "Poste";
        public const string Contract = "ContractType";
        public const string Marital = "MaritalStatus";
        public const string Dependents = "Dependents";
        public const string BaseSalary = "BaseSalary";
        public const string Payment = "PaymentMode";
        public const string Rib = "Rib";
        public const string Active = "IsActive";
        public const string ContractEnd = "ContractEndDate";
        public const string OpeningLeave = "OpeningLeaveDays";
        public const string OpeningLeaveAsOf = "OpeningLeaveAsOf";
        // 1.68.0 - three more columns: the two standing primes a file often carries, and the kind the export already wrote.
        public const string Panier = "PanierAmount";
        public const string Transport = "TransportAmount";
        public const string Kind = "ContractKind";

        public const string KindWith = "Avec contrat";
        public const string KindWithout = "Sans contrat";

        public static readonly IReadOnlyList<ImportColumn> All = new List<ImportColumn>
        {
            new ImportColumn(LastNameFr,  "Nom",                    "اللقب",                     true,  "BENALI"),
            new ImportColumn(FirstNameFr, "Prénom",                 "الاسم",                     true,  "Karim"),
            new ImportColumn(LastNameAr,  "Nom (arabe)",            "اللقب بالعربية",            false, "بن علي"),
            new ImportColumn(FirstNameAr, "Prénom (arabe)",         "الاسم بالعربية",            false, "كريم"),
            new ImportColumn(Gender,      "Sexe",                   "الجنس",                     false, "Homme"),
            new ImportColumn(BirthDate,   "Date de naissance",      "تاريخ الميلاد",             false, "1985-03-12"),
            new ImportColumn(BirthPlace,  "Lieu de naissance",      "مكان الميلاد",              false, "Alger"),
            new ImportColumn(NationalId,  "N° pièce d'identité",    "رقم بطاقة التعريف",         false, "109412345678"),
            new ImportColumn(Nss,         "N° sécurité sociale",    "رقم الضمان الاجتماعي",      false, "8512030012345"),
            new ImportColumn(Address,     "Adresse",                "العنوان",                   false, "12 Rue d'Alger"),
            // 1.68.0: no longer required - a missing hire date or salary never stops the row (see the notes).
            new ImportColumn(HireDate,    "Date de recrutement",    "تاريخ التوظيف",             false, "2020-01-01"),
            new ImportColumn(ExitDate,    "Date de sortie",         "تاريخ المغادرة",            false, ""),
            new ImportColumn(Category,    "Catégorie",              "الفئة",                     false, "Cadre"),
            new ImportColumn(Department,  "Département",             "القسم",                     false, "Finance"),
            new ImportColumn(Poste,       "Poste",                  "المنصب",                    false, "Comptable"),
            new ImportColumn(Contract,    "Type de contrat",        "نوع العقد",                 false, "CDI"),
            new ImportColumn(Marital,     "Situation familiale",    "الحالة العائلية",           false, "Marié(e)"),
            new ImportColumn(Dependents,  "Personnes à charge",     "عدد المكفولين",             false, "2"),
            new ImportColumn(BaseSalary,  "Salaire de base",        "الأجر القاعدي",             false, "50000"),
            new ImportColumn(Payment,     "Mode de paiement",       "طريقة الدفع",               false, "Virement"),
            new ImportColumn(Rib,         "RIB",                    "الحساب البنكي (RIB)",       false, ""),
            new ImportColumn(Active,      "Actif (Oui/Non)",        "نشط (نعم/لا)",              false, "Oui"),
            new ImportColumn(ContractEnd, "Fin de contrat (CDD)",   "تاريخ نهاية العقد (CDD)",   false, ""),
            new ImportColumn(OpeningLeave, "Solde de congé (jours)", "رصيد العطلة (أيام)",       false, "12"),
            new ImportColumn(OpeningLeaveAsOf, "Solde arrêté au",   "تاريخ الرصيد",              false, ""),
            new ImportColumn(Panier,      "Indemnité panier (DA)",   "منحة السلة (دج)",           false, ""),
            new ImportColumn(Transport,   "Indemnité transport (DA)", "منحة النقل (دج)",          false, ""),
            new ImportColumn(Kind,        "Avec ou sans contrat",   "بعقد أو بدون عقد",          false, KindWith),
        };

        public static ImportColumn ByKey(string key) => All.FirstOrDefault(c => c.Key == key);

        /// <summary>
        /// 1.53.0 - the names companies really give these columns in their own Excel files, so a customer's
        /// file matches without choosing columns one by one. Compared without accents, spaces or punctuation
        /// (« N° SS » = « nss »). One name belongs to ONE field only. Always shown and changeable on screen.
        /// </summary>
        private static readonly Dictionary<string, string[]> Synonyms = new Dictionary<string, string[]>
        {
            { LastNameFr, new[] { "nomdefamille", "nomfr", "nomemploye", "noms" } },
            { FirstNameFr, new[] { "leprenom", "prenoms", "prenomfr", "prenomemploye" } },
            { LastNameAr, new[] { "nomar", "nomenarabe" } },
            { FirstNameAr, new[] { "prenomar", "prenomenarabe" } },
            { Gender, new[] { "genre" } },
            { BirthDate, new[] { "datenaissance", "neele", "nele", "naissance", "ddn", "datedenaiss" } },
            { BirthPlace, new[] { "lieunaissance", "neea", "lieudenaiss" } },
            { NationalId, new[] { "cni", "nin", "carteidentite", "ncni", "pieceidentite" } },
            { Nss, new[] { "nss", "ss", "securitesociale", "numerosecuritesociale", "nsecusociale", "noss", "numss", "ncnas", "matriculecnas", "numerocnas", "immatriculationcnas", "رقمالضمان" } },
            { Address, new[] { "domicile", "adressepersonnelle" } },
            { HireDate, new[] { "embauche", "dateembauche", "datedembauche", "recrutement", "daterecrutement", "dateentree", "datedentree", "entree" } },
            { ExitDate, new[] { "sortie", "datesortie", "depart", "datedepart", "datededepart" } },
            { Category, new[] { "qualification", "categorieprofessionnelle" } },
            { Department, new[] { "service", "direction", "structure" } },
            { Poste, new[] { "fonction", "posteoccupe", "postedetravail", "emploi", "الوظيفة" } },
            { Contract, new[] { "contrat", "typecontrat", "naturecontrat", "naturedecontrat", "natureducontrat" } },
            { Marital, new[] { "situationfam", "etatcivil" } },
            { Dependents, new[] { "acharge", "personnesacharge", "nombreenfants", "enfants", "nbenfants" } },
            { BaseSalary, new[] { "salaire", "salairebase", "salairedebase", "remuneration", "salairemensuel", "الأجر", "الراتب" } },
            { Payment, new[] { "paiement", "modepaiement", "modereglement", "modedereglement" } },
            { Rib, new[] { "comptebancaire", "ncompte", "numerodecompte" } },
            { Active, new[] { "actif" } },
            { ContractEnd, new[] { "fincdd", "fincontrat", "findecontrat", "datefincontrat", "datedefindecontrat", "datefincdd", "echeancecontrat" } },
            { OpeningLeave, new[] { "reliquat", "reliquatconge", "reliquatconges", "reliquatdeconge", "soldeconge", "soldeconges", "soldedeconge", "soldedeconges", "congesrestants" } },
            { OpeningLeaveAsOf, new[] { "soldeau", "reliquatau" } },
            { Panier, new[] { "indemnitepanier", "indemnitedepanier", "primepanier", "primedepanier", "panier" } },
            { Transport, new[] { "indemnitetransport", "indemnitedetransport", "primetransport", "primedetransport", "transport" } },
            { Kind, new[] { "avecousanscontrat", "aveccontrat", "sanscontrat" } },
        };

        /// <summary>1.68.0 - columns a file often carries that the program COMPUTES itself (gross, social security, tax,
        /// net). They are read and not stored: a stored total that disagrees with the computation would corrupt a payslip.</summary>
        private static readonly string[] Computed =
        {
            "salairebruttotal", "salairebrut", "brut", "totalbrut", "brutotal", "totalgains",
            "retenuesecuritesociale", "retenuess", "retenuecnas", "cotisationcnas", "cotisationss", "securitesocialeretenue", "cnas9",
            "retenueirg", "irg", "salaireimposable", "imposable", "salairedeposte", "salaireposte", "salairecotisable",
            "netapayer", "net", "salairenet", "netpaye", "totalretenues"
        };

        /// <summary>The position of the file's column that is this field (our own names first, then the usual
        /// ones); -1 when none.</summary>
        public static int FindHeader(ImportColumn column, IReadOnlyList<string> headers)
        {
            var names = new List<string> { column.Header, column.HeaderFr, column.HeaderAr, column.Key };
            if (Synonyms.TryGetValue(column.Key, out string[] usual)) names.AddRange(usual);
            foreach (string name in names.Select(Loose))
            {
                for (int i = 0; i < headers.Count; i++)
                {
                    if (name.Length > 0 && (Loose(headers[i]) == name || LooseNoUnit(headers[i]) == name)) return i;
                }
            }
            return -1;
        }

        /// <summary>1.68.0 - true for a column the program computes itself (« Salaire brut total (DA) », « Net à payer »…).</summary>
        public static bool IsComputedHeader(string header)
        {
            string h = LooseNoUnit(header);
            return h.Length > 0 && Computed.Contains(h);
        }

        private static string Loose(string s)
        {
            var b = new StringBuilder();
            foreach (char ch in (s ?? string.Empty).Normalize(NormalizationForm.FormD))
            {
                if (char.IsLetterOrDigit(ch) && ch != 'º') b.Append(char.ToLowerInvariant(ch));
            }
            return b.ToString();
        }

        /// <summary>The French half of a bilingual header, without its unit: « Net à payer (DA) / … » → « netapayer ».</summary>
        private static string LooseNoUnit(string s)
        {
            string fr = s ?? string.Empty;
            int slash = fr.IndexOf(" / ", StringComparison.Ordinal);
            if (slash > 0) fr = fr.Substring(0, slash);
            fr = Regex.Replace(fr, @"\((?:\s*(?:da|dzd|dinars?|دج|د\.ج)\s*)\)", " ", RegexOptions.IgnoreCase);
            fr = Regex.Replace(fr, @"\b(?:da|dzd)\s*$", " ", RegexOptions.IgnoreCase);
            return Loose(fr);
        }

        // ------------------------------------------------------------------ value cleaning

        /// <summary>Trim, non-breaking and invisible spaces out, double spaces collapsed, a leading apostrophe left by
        /// Excel removed, Arabic and Persian digits turned into Latin digits.</summary>
        public static string Clean(string raw) => Clean(raw, true, out _);

        private static string Clean(string raw, bool collapse, out bool digitsConverted)
        {
            digitsConverted = false;
            if (string.IsNullOrEmpty(raw)) return string.Empty;
            var b = new StringBuilder(raw.Length);
            foreach (char ch in raw)
            {
                if (ch >= '\u0660' && ch <= '\u0669') { b.Append((char)('0' + (ch - '\u0660'))); digitsConverted = true; continue; }
                if (ch >= '\u06F0' && ch <= '\u06F9') { b.Append((char)('0' + (ch - '\u06F0'))); digitsConverted = true; continue; }
                if (ch == '\u00A0' || ch == '\u2007' || ch == '\u202F' || ch == '\t') { b.Append(' '); continue; }
                if (ch == '\u200B' || ch == '\u200C' || ch == '\u200D' || ch == '\u200E' || ch == '\u200F' || ch == '\uFEFF'
                    || (ch >= '\u202A' && ch <= '\u202E') || (ch >= '\u2066' && ch <= '\u2069')) continue;
                b.Append(ch);
            }
            string s = b.ToString().Trim();
            if (s.Length > 0 && (s[0] == '\'' || s[0] == '\u2019')) s = s.Substring(1).Trim();
            if (collapse) s = Regex.Replace(s, " {2,}", " ");
            return s;
        }

        /// <summary>For comparing words: cleaned, lower case, no accents or Arabic vowel marks, Arabic letter forms
        /// unified (أ إ آ → ا, ة → ه, ى → ي), and nothing but letters and digits.</summary>
        private static string Fold(string raw)
        {
            string s = Clean(raw).ToLowerInvariant().Normalize(NormalizationForm.FormD);
            var b = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(c);
                if (cat == UnicodeCategory.NonSpacingMark || c == 'ـ') continue;
                char ch = c;
                if (ch == 'أ' || ch == 'إ' || ch == 'آ' || ch == 'ٱ') ch = 'ا';
                else if (ch == 'ة') ch = 'ه';
                else if (ch == 'ى') ch = 'ي';
                else if (ch == 'ؤ') ch = 'و';
                if (char.IsLetterOrDigit(ch)) b.Append(ch);
            }
            return b.ToString().Normalize(NormalizationForm.FormC);
        }

        // -- the words each choice is known by: our labels, the program's on-screen words (French and Arabic), and
        //    the usual ones. Folded once, so « Féminin », « feminin » and « FEMININ » are the same word. --
        private static Dictionary<string, T> Words<T>(params (T value, string[] words)[] groups)
        {
            var d = new Dictionary<string, T>(StringComparer.Ordinal);
            foreach ((T value, string[] words) g in groups)
                foreach (string w in g.words)
                {
                    string k = Fold(w);
                    if (k.Length > 0 && !d.ContainsKey(k)) d[k] = g.value;
                }
            return d;
        }

        private static readonly Dictionary<string, Gender> GenderWords = Words(
            (Core.Enums.Gender.Male, new[] { "Homme", "Masculin", "Masculine", "H", "M", "Mâle", "Male", "Man", "Mr", "Monsieur", "1",
                "ذكر", "مذكر", "رجل" }),
            (Core.Enums.Gender.Female, new[] { "Femme", "Féminin", "Féminine", "F", "Female", "Woman", "Mme", "Madame", "Mlle", "Mademoiselle", "2",
                "أنثى", "انثى", "مؤنث", "امرأة", "إمرأة", "سيدة" }));

        private static readonly Dictionary<string, ContractType> ContractWords = Words(
            (ContractType.Cdi, new[] { "CDI", "Contrat à durée indéterminée", "Durée indéterminée", "Indéterminée", "Permanent", "Titulaire",
                "عقد غير محدد المدة", "غير محدد المدة", "دائم" }),
            (ContractType.Cdd, new[] { "CDD", "Contrat à durée déterminée", "Durée déterminée", "Déterminée", "Temporaire",
                "عقد محدد المدة", "محدد المدة", "مؤقت" }),
            (ContractType.Apprenticeship, new[] { "Apprentissage", "Apprenti", "Contrat d'apprentissage", "عقد تمهين", "تمهين", "متمهن" }),
            (ContractType.Internship, new[] { "Stage", "Stagiaire", "تربص", "تربّص", "متربص" }),
            (ContractType.Other, new[] { "Autre", "Autres", "Other", "أخرى", "اخرى" }));

        private static readonly Dictionary<string, MaritalStatus> MaritalWords = Words(
            (MaritalStatus.Single, new[] { "Célibataire", "C", "Single", "Seul", "أعزب", "عازب", "عزباء" }),
            (MaritalStatus.Married, new[] { "Marié(e)", "Marié", "Mariée", "M", "Married", "Mariage", "متزوج", "متزوجة", "متزوج(ة)" }),
            (MaritalStatus.Divorced, new[] { "Divorcé(e)", "Divorcé", "Divorcée", "D", "Divorced", "مطلق", "مطلقة", "مطلّق", "مطلّق(ة)" }),
            (MaritalStatus.Widowed, new[] { "Veuf(ve)", "Veuf/Veuve", "Veuf", "Veuve", "V", "W", "Widowed", "أرمل", "أرملة", "أرمل(ة)" }));

        private static readonly Dictionary<string, PaymentMode> PaymentWords = Words(
            (PaymentMode.BankTransfer, new[] { "Virement", "Virement bancaire", "VIR", "VIRT", "Banque", "Bancaire", "Transfert", "Transfer", "Bank",
                "CCP", "Virement CCP", "Compte CCP", "Poste", "Algérie Poste", "تحويل", "تحويل بنكي", "بنكي", "بنك", "بريدي", "حساب بريدي" }),
            (PaymentMode.Cash, new[] { "Espèces", "Espèce", "Cash", "Liquide", "ESP", "Numéraire", "نقدًا", "نقدا", "نقدي", "كاش" }),
            (PaymentMode.Cheque, new[] { "Chèque", "CHQ", "Check", "شيك", "صك" }));

        private static readonly Dictionary<string, bool> YesNoWords = Words(
            (true, new[] { "Oui", "O", "Yes", "Y", "1", "True", "Vrai", "Actif", "Active", "En poste", "نعم", "نشط", "يعمل" }),
            (false, new[] { "Non", "N", "No", "0", "False", "Faux", "Inactif", "Inactive", "Sorti", "Parti", "لا", "غير نشط", "غادر" }));

        private static readonly Dictionary<string, bool> KindWords = Words(
            (false, new[] { KindWith, "Avec", "Sous contrat", "بعقد", "مع عقد" }),
            (true, new[] { KindWithout, "Sans", "بدون عقد", "بلا عقد", "دون عقد" }));

        /// <summary>Words that say « nothing here »: in a date or a count they are an empty cell, said in words.</summary>
        private static readonly HashSet<string> NothingWords = new HashSet<string>(new[]
        {
            "-", "--", "—", "/", "n/a", "na", "nc", "néant", "neant", "aucun", "aucune", "rien", "vide", "nul", "nulle", "sans",
            "indéterminé", "indéterminée", "indetermine", "non défini", "non précisé", "inconnu", "x", "?",
            "غير محدد", "غير محددة", "لا يوجد", "لايوجد", "بدون", "لا شيء", "غير معروف"
        }.Select(Fold).Where(w => w.Length > 0));

        // ------------------------------------------------------------------ export / template

        public static string Cell(Employee e, string key)
        {
            switch (key)
            {
                case LastNameFr: return e.LastNameFr;
                case FirstNameFr: return e.FirstNameFr;
                case LastNameAr: return e.LastNameAr;
                case FirstNameAr: return e.FirstNameAr;
                case Gender: return e.Gender == Core.Enums.Gender.Female ? "Femme" : "Homme";
                case BirthDate: return Date(e.BirthDate);
                case BirthPlace: return e.BirthPlace;
                case NationalId: return e.NationalId;
                case Nss: return e.Nss;
                case Address: return e.Address;
                case HireDate: return Date(e.HireDate);
                case ExitDate: return Date(e.ExitDate);
                case Category: return e.Category;
                case Department: return e.Department;
                case Poste: return e.Poste;
                case Contract: return ContractFr(e.ContractType);
                case Marital: return MaritalFr(e.MaritalStatus);
                case Dependents: return e.Dependents.ToString(CultureInfo.InvariantCulture);
                case BaseSalary: return e.BaseSalary.ToString("0.##", CultureInfo.InvariantCulture);
                case Payment: return PaymentFr(e.PaymentMode);
                case Rib: return e.Rib;
                case Active: return e.IsActive ? "Oui" : "Non";
                default: return string.Empty;
            }
        }

        private static string ContractFr(ContractType t)
        {
            switch (t)
            {
                case ContractType.Cdd: return "CDD";
                case ContractType.Apprenticeship: return "Apprentissage";
                case ContractType.Internship: return "Stage";
                case ContractType.Other: return "Autre";
                default: return "CDI";
            }
        }

        private static string MaritalFr(MaritalStatus m)
        {
            switch (m)
            {
                case MaritalStatus.Married: return "Marié(e)";
                case MaritalStatus.Divorced: return "Divorcé(e)";
                case MaritalStatus.Widowed: return "Veuf(ve)";
                default: return "Célibataire";
            }
        }

        private static string PaymentFr(PaymentMode p)
        {
            switch (p)
            {
                case PaymentMode.Cash: return "Espèces";
                case PaymentMode.Cheque: return "Chèque";
                default: return "Virement";
            }
        }

        private static string GenderFr(Gender g) => g == Core.Enums.Gender.Female ? "Femme" : "Homme";
        private static string GenderAr(Gender g) => g == Core.Enums.Gender.Female ? "أنثى" : "ذكر";

        public static string Amount(decimal? d) => d.HasValue && d.Value > 0m ? d.Value.ToString("0.##", CultureInfo.InvariantCulture) : string.Empty;

        private static string Date(DateTime? d) => d.HasValue && d.Value != default(DateTime)
            ? d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
        private static string Date(DateTime d) => Date((DateTime?)d);

        // ------------------------------------------------------------------ import

        /// <summary>
        /// Applies one field's raw value onto the employee. Never refuses: a value it cannot read is left empty or at
        /// its safe default and a NOTE says so. Only a missing family name or first name is an issue (it stops the row).
        /// <paramref name="wasNumber"/>: Excel stored this cell as a number.
        /// </summary>
        public static void Apply(Employee e, ImportExtras x, string key, string raw, int rowNumber, string columnHeader,
            List<ImportIssue> notes, bool wasNumber = false)
        {
            switch (key)
            {
                case LastNameFr: e.LastNameFr = Clean(raw); return;
                case FirstNameFr: e.FirstNameFr = Clean(raw); return;
                case LastNameAr: e.LastNameAr = Clean(raw); return;
                case FirstNameAr: e.FirstNameAr = Clean(raw); return;
                case BirthPlace: e.BirthPlace = Clean(raw); return;
                case Address: e.Address = Clean(raw); return;
                case Category: e.Category = Clean(raw); return;
                case Department: e.Department = Clean(raw); return;
                case Poste: e.Poste = Clean(raw); return;

                case NationalId: e.NationalId = Identifier(raw, wasNumber, rowNumber, columnHeader, notes); return;
                case Nss: e.Nss = Identifier(raw, wasNumber, rowNumber, columnHeader, notes); return;
                case Rib: e.Rib = Identifier(raw, wasNumber, rowNumber, columnHeader, notes); return;

                case Gender:
                {
                    int before = notes.Count;
                    e.Gender = Choice(raw, GenderWords, Core.Enums.Gender.Male, rowNumber, columnHeader, notes, GenderFr, GenderAr, true);
                    x.Sex = Clean(raw).Length == 0 ? SexInFile.NotGiven : notes.Count == before ? SexInFile.Read : SexInFile.Unreadable;
                    return;
                }
                case Contract:
                    e.ContractType = Choice(raw, ContractWords, ContractType.Cdi, rowNumber, columnHeader, notes, ContractFr, ContractFr, false);
                    return;
                case Marital:
                    e.MaritalStatus = Choice(raw, MaritalWords, MaritalStatus.Single, rowNumber, columnHeader, notes, MaritalFr, MaritalFr, false);
                    return;
                case Payment:
                    e.PaymentMode = Choice(raw, PaymentWords, PaymentMode.BankTransfer, rowNumber, columnHeader, notes, PaymentFr, PaymentFr, false);
                    return;
                case Active:
                    e.IsActive = Choice(raw, YesNoWords, true, rowNumber, columnHeader, notes, b => b ? "Oui" : "Non", b => b ? "نعم" : "لا", false);
                    return;
                case Kind:
                    x.WithoutContract = Choice(raw, KindWords, false, rowNumber, columnHeader, notes, b => b ? KindWithout : KindWith, b => b ? "بدون عقد" : "بعقد", false);
                    return;

                case Dependents:
                    e.Dependents = Count(raw, rowNumber, columnHeader, notes);
                    return;
                case BaseSalary:
                    x.SalaryRead = Money(raw, rowNumber, columnHeader, notes, out decimal salary, true);
                    e.BaseSalary = salary;
                    return;
                case Panier:
                    if (Money(raw, rowNumber, columnHeader, notes, out decimal panier, false) && panier > 0m) x.Panier = panier;
                    return;
                case Transport:
                    if (Money(raw, rowNumber, columnHeader, notes, out decimal transport, false) && transport > 0m) x.Transport = transport;
                    return;

                case BirthDate: e.BirthDate = ReadDate(raw, rowNumber, columnHeader, notes); return;
                case ExitDate: e.ExitDate = ReadDate(raw, rowNumber, columnHeader, notes); return;
                case HireDate:
                    DateTime? h = ReadDate(raw, rowNumber, columnHeader, notes);
                    if (h.HasValue) e.HireDate = h.Value; // a missing one is completed by the row check
                    return;
                case ContractEnd: x.ContractEnd = ReadDate(raw, rowNumber, columnHeader, notes); return;
                case OpeningLeaveAsOf: x.OpeningAsOf = ReadDate(raw, rowNumber, columnHeader, notes); return;
                case OpeningLeave:
                {
                    string s = Clean(raw);
                    if (s.Length == 0 || NothingWords.Contains(Fold(s))) { x.OpeningDays = null; return; }
                    if (TryNumber(s, out decimal d) && d >= 0m && d <= 365m) { x.OpeningDays = d; return; }
                    notes.Add(Note(rowNumber, columnHeader,
                        "« " + s + " » n'est pas un nombre de jours entre 0 et 365 : solde non repris, à saisir dans la fiche",
                        "« " + s + " » ليس عدد أيام بين 0 و 365: لم يُؤخذ الرصيد، أدخله في البطاقة"));
                    x.OpeningDays = null;
                    return;
                }
            }
        }

        /// <summary>An identifier is TEXT: leading zeros kept, internal spaces or dashes kept as typed. Arabic digits become
        /// Latin digits (noted). A cell Excel stored as a number is noted: its leading zeros may already be gone in Excel.</summary>
        private static string Identifier(string raw, bool wasNumber, int rowNumber, string columnHeader, List<ImportIssue> notes)
        {
            string s = Clean(raw, false, out bool converted);
            if (s.Length == 0) return s;
            if (converted)
            {
                notes.Add(Note(rowNumber, columnHeader, "chiffres arabes écrits en chiffres latins", "الأرقام كُتبت بالأرقام اللاتينية"));
            }
            if (wasNumber)
            {
                notes.Add(Note(rowNumber, columnHeader,
                    "Excel l'avait enregistré comme un nombre : vérifiez qu'aucun zéro du début ni aucun chiffre ne manque",
                    "كان Excel قد سجله كعدد: تأكد أنه لا ينقصه صفر في البداية ولا أي رقم"));
            }
            return s;
        }

        private static T Choice<T>(string raw, Dictionary<string, T> words, T fallback, int rowNumber, string columnHeader,
            List<ImportIssue> notes, Func<T, string> fr, Func<T, string> ar, bool enumNumbers)
        {
            string s = Clean(raw);
            if (s.Length == 0) return fallback;
            if (words.TryGetValue(Fold(s), out T v)) return v;
            if (typeof(T).IsEnum
                && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) && Enum.IsDefined(typeof(T), n))
            {
                return (T)(object)n;
            }
            if (typeof(T).IsEnum && Regex.IsMatch(s, "^[A-Za-z]+$") && Enum.IsDefined(typeof(T), s))
            {
                return (T)Enum.Parse(typeof(T), s);
            }
            notes.Add(Note(rowNumber, columnHeader,
                "« " + s + " » non reconnu : mis à « " + fr(fallback) + " », à vérifier dans la fiche",
                "« " + s + " » غير مفهوم: وُضع « " + ar(fallback) + " »، تحقق منه في البطاقة"));
            return fallback;
        }

        /// <summary>A count: empty = 0; a number, or text holding one, = that number; anything else = 0, noted.</summary>
        private static int Count(string raw, int rowNumber, string columnHeader, List<ImportIssue> notes)
        {
            string s = Clean(raw);
            if (s.Length == 0 || NothingWords.Contains(Fold(s))) return 0; // « غير محدد », « néant »…: not given
            if (TryNumber(s, out decimal d))
            {
                if (d < 0m)
                {
                    notes.Add(Note(rowNumber, columnHeader, "« " + s + " » est négatif : mis à 0", "« " + s + " » سالب: وُضع 0"));
                    return 0;
                }
                if (d != Math.Truncate(d))
                {
                    notes.Add(Note(rowNumber, columnHeader, "« " + s + " » n'est pas entier : lu " + ((int)d).ToString(CultureInfo.InvariantCulture),
                        "« " + s + " » ليس عددًا صحيحًا: قُرئ " + ((int)d).ToString(CultureInfo.InvariantCulture)));
                }
                return d > int.MaxValue ? int.MaxValue : (int)d;
            }
            if (Regex.Match(s, @"-?\d+(?:[.,]\d+)?") is Match m && m.Success && TryNumber(m.Value, out decimal inText) && inText >= 0m)
            {
                notes.Add(Note(rowNumber, columnHeader, "« " + s + " » : lu " + ((int)inText).ToString(CultureInfo.InvariantCulture),
                    "« " + s + " »: قُرئ " + ((int)inText).ToString(CultureInfo.InvariantCulture)));
                return (int)inText;
            }
            notes.Add(Note(rowNumber, columnHeader, "« " + s + " » n'est pas un nombre : mis à 0", "« " + s + " » ليس عددًا: وُضع 0"));
            return 0;
        }

        /// <summary>A money amount: « 50 900 », « 50900 », « 50 900,00 », « 50900.00 », with or without DA / DZD / دج.
        /// Returns false (value 0, noted) when it cannot be read. <paramref name="noteEmpty"/>: an empty cell is noted too.</summary>
        private static bool Money(string raw, int rowNumber, string columnHeader, List<ImportIssue> notes, out decimal value, bool noteEmpty)
        {
            value = 0m;
            string s = Clean(raw);
            string bare = Regex.Replace(s, @"(?i)\b(?:da|dzd|dinars?|dinar algérien)\b|د\.?\s?ج|دينار|€|\$", " ").Trim();
            if (bare.Length == 0 || NothingWords.Contains(Fold(s)))
            {
                if (noteEmpty)
                {
                    notes.Add(Note(rowNumber, columnHeader, s.Length == 0 ? "vide : mis à 0, à saisir dans la fiche" : "« " + s + " » : mis à 0, à saisir dans la fiche",
                        s.Length == 0 ? "فارغ: وُضع 0، أدخله في البطاقة" : "« " + s + " »: وُضع 0، أدخله في البطاقة"));
                }
                return false;
            }
            if (TryNumber(bare, out decimal d) && d >= 0m)
            {
                value = d;
                return true;
            }
            notes.Add(Note(rowNumber, columnHeader,
                d < 0m ? "« " + s + " » est négatif : mis à 0, à saisir dans la fiche" : "« " + s + " » illisible : mis à 0, à saisir dans la fiche",
                d < 0m ? "« " + s + " » سالب: وُضع 0، أدخله في البطاقة" : "« " + s + " » غير مقروء: وُضع 0، أدخله في البطاقة"));
            return false;
        }

        private static bool TryNumber(string s, out decimal value) => FlexibleNumber.TryParse(s, out value);

        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>A date: an Excel date or serial number, JJ/MM/AAAA, JJ-MM-AAAA, JJ.MM.AAAA, AAAA-MM-JJ, two-digit years
        /// and a year alone. Day before month, the Algerian practice; when both could be the month, the reading is noted.
        /// Unreadable: left empty and noted.</summary>
        private static DateTime? ReadDate(string raw, int rowNumber, string columnHeader, List<ImportIssue> notes)
        {
            string s = Clean(raw);
            if (s.Length == 0) return null;
            if (NothingWords.Contains(Fold(s))) return null; // « غير محدد », « néant »…: not given, the same as an empty cell

            // ISO (what Excel date cells and our export give) and ISO with a time.
            if (DateTime.TryParseExact(s, new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd", "yyyy.MM.dd", "yyyy-M-d", "yyyy/M/d" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime iso))
            {
                return iso.Date;
            }

            // An Excel serial number that reached us as text (a CSV saved from Excel).
            if (Regex.IsMatch(s, @"^\d{5}(?:[.,]0+)?$") && int.TryParse(s.Substring(0, 5), out int serial) && serial > 10000 && serial < 80000)
            {
                return DateTime.FromOADate(serial).Date;
            }

            // A year alone (« 1985 », often written for a presumed birth date).
            if (Regex.IsMatch(s, @"^(19|20)\d{2}$"))
            {
                int y = int.Parse(s, CultureInfo.InvariantCulture);
                notes.Add(Note(rowNumber, columnHeader, "seule l'année « " + s + " » : mise au 01/01/" + s, "السنة فقط « " + s + " »: وُضع 01/01/" + s));
                return new DateTime(y, 1, 1);
            }

            Match m = Regex.Match(s, @"^(\d{1,4})\s*[/\-.\s]\s*(\d{1,2})\s*[/\-.\s]\s*(\d{1,4})(?:\s+\d{1,2}:\d{2}(?::\d{2})?)?$");
            if (m.Success)
            {
                int a = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int b = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int c = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                int day, month, year;
                bool yearFirst = m.Groups[1].Value.Length >= 3;
                if (yearFirst) { year = a; month = b; day = c; }
                else { day = a; month = b; year = c; }

                bool twoDigitYear = !yearFirst && m.Groups[3].Value.Length <= 2;
                if (twoDigitYear)
                {
                    int now = DateTime.Today.Year % 100;
                    year = year <= now ? 2000 + year : 1900 + year;
                }

                bool swapped = false;
                if (!yearFirst && month > 12 && day <= 12)
                {
                    int t = day; day = month; month = t; swapped = true;
                }

                if (year >= 1900 && year <= 2100 && month >= 1 && month <= 12 && day >= 1 && day <= DateTime.DaysInMonth(year, month))
                {
                    var d = new DateTime(year, month, day);
                    string shown = d.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
                    if (swapped)
                    {
                        notes.Add(Note(rowNumber, columnHeader, "« " + s + " » écrite mois/jour : lue " + shown, "« " + s + " » مكتوب شهر/يوم: قُرئ " + shown));
                    }
                    else if (!yearFirst && day <= 12 && month <= 12 && day != month)
                    {
                        notes.Add(Note(rowNumber, columnHeader, "« " + s + " » pouvait se lire de deux façons : lue jour/mois, " + shown,
                            "« " + s + " » يُقرأ بطريقتين: قُرئ يوم/شهر، " + shown));
                    }
                    if (twoDigitYear)
                    {
                        notes.Add(Note(rowNumber, columnHeader, "année à deux chiffres : lue " + year.ToString(CultureInfo.InvariantCulture),
                            "سنة برقمين: قُرئت " + year.ToString(CultureInfo.InvariantCulture)));
                    }
                    return d;
                }
            }

            // Written in words (« 12 mars 1985 »).
            if (DateTime.TryParse(s, Fr, DateTimeStyles.None, out DateTime words) && words.Year >= 1900 && words.Year <= 2100)
            {
                return words.Date;
            }

            notes.Add(Note(rowNumber, columnHeader, "« " + s + " » n'est pas une date lisible : laissée vide, à compléter dans la fiche",
                "« " + s + " » ليس تاريخًا مقروءًا: تُرك فارغًا، أكمله في البطاقة"));
            return null;
        }

        public static ImportIssue Note(int rowNumber, string columnHeader, string fr, string ar) =>
            new ImportIssue(rowNumber, columnHeader, fr + " / " + ar);
    }

    /// <summary>1.66.1: what the file said about the sex. NotGiven = empty cell or no « Sexe » column at all.</summary>
    public enum SexInFile { NotGiven, Read, Unreadable }

    /// <summary>What an import row carries besides the employee itself.</summary>
    public sealed class ImportExtras
    {
        /// <summary>1.66.1: whether the sex came from the file (« Homme » stands in otherwise, and the card says so).</summary>
        public SexInFile Sex { get; set; }

        /// <summary>1.66.1: only an Arabic name was given; it stands in the French name until the card is completed.</summary>
        public bool FrenchNameStandIn { get; set; }

        public DateTime? ContractEnd { get; set; }
        public decimal? OpeningDays { get; set; }
        public DateTime? OpeningAsOf { get; set; }

        /// <summary>1.68.0: the standing primes « Prime de Panier » / « Prime de Transport », a monthly amount in DA.</summary>
        public decimal? Panier { get; set; }
        public decimal? Transport { get; set; }

        /// <summary>1.68.0: « Sans contrat » from his hire month (the column the export writes).</summary>
        public bool WithoutContract { get; set; }

        /// <summary>1.68.0: the hire date came from the file (false: missing, unreadable or in the future - today stands in).</summary>
        public bool HireFromFile { get; set; }

        /// <summary>1.68.0: the base salary was read from the file (false: missing or unreadable, set to 0).</summary>
        public bool SalaryRead { get; set; }

        /// <summary>1.68.0: something the pay depends on is missing (hire date, salary, CDD end): the contract is created
        /// as a DRAFT, never paid on a guessed value, until it is completed in his file.</summary>
        public bool DraftContract { get; set; }
    }
}
