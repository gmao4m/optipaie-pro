using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OptiPaie.Common.Text;
using OptiPaie.Core.Dtos;
using OptiPaie.Core.Entities;
using OptiPaie.Core.Enums;

namespace OptiPaie.Services.ImportExport
{
    /// <summary>
    /// The single catalogue of importable/exportable employee columns and the exact parse/format
    /// rules for each. Enum columns round-trip through a tolerant parser (French label, Arabic label,
    /// English member name, or the integer value), and export writes the French label. Dates are
    /// ISO (yyyy-MM-dd) on export and accept ISO or dd/MM/yyyy on import; numbers accept comma or dot.
    /// No identifier (NSS, NIF…) has a length rule here — import matches manual entry, nothing stricter.
    /// </summary>
    public static class EmployeeImportColumns
    {
        // -- field keys --
        public const string LastNameFr = "LastNameFr";
        public const string FirstNameFr = "FirstNameFr";
        public const string LastNameAr = "LastNameAr";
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
            new ImportColumn(HireDate,    "Date de recrutement",    "تاريخ التوظيف",             true,  "2020-01-01"),
            new ImportColumn(ExitDate,    "Date de sortie",         "تاريخ المغادرة",            false, ""),
            new ImportColumn(Category,    "Catégorie",              "الفئة",                     false, "Cadre"),
            new ImportColumn(Department,  "Département",             "القسم",                     false, "Finance"),
            new ImportColumn(Poste,       "Poste",                  "المنصب",                    false, "Comptable"),
            new ImportColumn(Contract,    "Type de contrat",        "نوع العقد",                 false, "CDI"),
            new ImportColumn(Marital,     "Situation familiale",    "الحالة العائلية",           false, "Marié(e)"),
            new ImportColumn(Dependents,  "Personnes à charge",     "عدد المكفولين",             false, "2"),
            new ImportColumn(BaseSalary,  "Salaire de base",        "الأجر القاعدي",             true,  "50000"),
            new ImportColumn(Payment,     "Mode de paiement",       "طريقة الدفع",               false, "Virement"),
            new ImportColumn(Rib,         "RIB",                    "الحساب البنكي (RIB)",       false, ""),
            new ImportColumn(Active,      "Actif (Oui/Non)",        "نشط (نعم/لا)",              false, "Oui"),
            new ImportColumn(ContractEnd, "Fin de contrat (CDD)",   "تاريخ نهاية العقد (CDD)",   false, ""),
            new ImportColumn(OpeningLeave, "Solde de congé (jours)", "رصيد العطلة (أيام)",       false, "12"),
            new ImportColumn(OpeningLeaveAsOf, "Solde arrêté au",   "تاريخ الرصيد",              false, ""),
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
            { Dependents, new[] { "acharge" } },
            { BaseSalary, new[] { "salaire", "salairebase", "remuneration", "salairemensuel", "الأجر", "الراتب" } },
            { Payment, new[] { "paiement", "modepaiement", "modereglement", "modedereglement" } },
            { Rib, new[] { "comptebancaire", "ncompte", "numerodecompte" } },
            { Active, new[] { "actif" } },
            { ContractEnd, new[] { "fincdd", "fincontrat", "findecontrat", "datefincontrat", "datedefindecontrat", "datefincdd", "echeancecontrat" } },
            { OpeningLeave, new[] { "reliquat", "reliquatconge", "reliquatconges", "reliquatdeconge", "soldeconge", "soldeconges", "soldedeconge", "soldedeconges", "congesrestants" } },
            { OpeningLeaveAsOf, new[] { "soldeau", "reliquatau" } },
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
                    if (name.Length > 0 && Loose(headers[i]) == name) return i;
                }
            }
            return -1;
        }

        /// <summary>Letters and digits only, lower case, no accents (and no Arabic vowel signs).</summary>
        private static string Loose(string s)
        {
            var b = new System.Text.StringBuilder();
            foreach (char ch in (s ?? string.Empty).Normalize(System.Text.NormalizationForm.FormD))
            {
                if (char.IsLetterOrDigit(ch) && ch != 'º') b.Append(char.ToLowerInvariant(ch));
            }
            return b.ToString();
        }

        // -- enum round-trip maps: member -> (fr, ar) --
        private static readonly Dictionary<Gender, (string fr, string ar)> Genders = new Dictionary<Gender, (string, string)>
        {
            { Core.Enums.Gender.Male, ("Homme", "ذكر") },
            { Core.Enums.Gender.Female, ("Femme", "أنثى") },
        };
        private static readonly Dictionary<ContractType, (string fr, string ar)> ContractsMap = new Dictionary<ContractType, (string, string)>
        {
            { ContractType.Cdi, ("CDI", "عقد غير محدد المدة") },
            { ContractType.Cdd, ("CDD", "عقد محدد المدة") },
            { ContractType.Apprenticeship, ("Apprentissage", "عقد تمهين") },
            { ContractType.Internship, ("Stage", "تربّص") },
            { ContractType.Other, ("Autre", "أخرى") },
        };
        private static readonly Dictionary<MaritalStatus, (string fr, string ar)> Maritals = new Dictionary<MaritalStatus, (string, string)>
        {
            { MaritalStatus.Single, ("Célibataire", "أعزب") },
            { MaritalStatus.Married, ("Marié(e)", "متزوج") },
            { MaritalStatus.Divorced, ("Divorcé(e)", "مطلّق") },
            { MaritalStatus.Widowed, ("Veuf(ve)", "أرمل") },
        };
        private static readonly Dictionary<PaymentMode, (string fr, string ar)> Payments = new Dictionary<PaymentMode, (string, string)>
        {
            { PaymentMode.BankTransfer, ("Virement", "تحويل بنكي") },
            { PaymentMode.Cash, ("Espèces", "نقدًا") },
            { PaymentMode.Cheque, ("Chèque", "شيك") },
        };

        private static string EnumFr<T>(Dictionary<T, (string fr, string ar)> map, T value) =>
            map.TryGetValue(value, out var t) ? t.fr : value.ToString();

        /// <summary>Tolerant enum parse: integer, English member name, French or Arabic label (trimmed,
        /// case-insensitive). Returns false on an unrecognised non-empty value.</summary>
        private static bool TryEnum<T>(Dictionary<T, (string fr, string ar)> map, string raw, out T value) where T : struct
        {
            value = default(T);
            string s = (raw ?? string.Empty).Trim();
            if (s.Length == 0) return false;

            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) &&
                Enum.IsDefined(typeof(T), n))
            {
                value = (T)(object)n;
                return true;
            }
            if (Enum.TryParse(s, true, out T byName) && Enum.IsDefined(typeof(T), byName))
            {
                value = byName;
                return true;
            }
            foreach (KeyValuePair<T, (string fr, string ar)> kv in map)
            {
                if (string.Equals(kv.Value.fr, s, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(kv.Value.ar, s, StringComparison.Ordinal))
                {
                    value = kv.Key;
                    return true;
                }
            }
            return false;
        }

        // -- export/template cell for a field --
        public static string Cell(Employee e, string key)
        {
            switch (key)
            {
                case LastNameFr: return e.LastNameFr;
                case FirstNameFr: return e.FirstNameFr;
                case LastNameAr: return e.LastNameAr;
                case FirstNameAr: return e.FirstNameAr;
                case Gender: return EnumFr(Genders, e.Gender);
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
                case Contract: return EnumFr(ContractsMap, e.ContractType);
                case Marital: return EnumFr(Maritals, e.MaritalStatus);
                case Dependents: return e.Dependents.ToString(CultureInfo.InvariantCulture);
                case BaseSalary: return e.BaseSalary.ToString("0.##", CultureInfo.InvariantCulture);
                case Payment: return EnumFr(Payments, e.PaymentMode);
                case Rib: return e.Rib;
                case Active: return e.IsActive ? "Oui" : "Non";
                default: return string.Empty;
            }
        }

        private static string Date(DateTime? d) => d.HasValue && d.Value != default(DateTime)
            ? d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty;
        private static string Date(DateTime d) => Date((DateTime?)d);

        /// <summary>
        /// Applies one field's raw value onto the employee. Appends a located issue (and leaves the
        /// field at its default) when the value cannot be parsed; an empty optional value is fine.
        /// </summary>
        public static void Apply(Employee e, string key, string raw, int rowNumber, string columnHeader, List<ImportIssue> issues)
        {
            string s = (raw ?? string.Empty).Trim();
            switch (key)
            {
                case LastNameFr: e.LastNameFr = s; break;
                case FirstNameFr: e.FirstNameFr = s; break;
                case LastNameAr: e.LastNameAr = s; break;
                case FirstNameAr: e.FirstNameAr = s; break;
                case BirthPlace: e.BirthPlace = s; break;
                case NationalId: e.NationalId = s; break;
                case Nss: e.Nss = s; break;              // no length rule — matches manual entry
                case Address: e.Address = s; break;
                case Category: e.Category = s; break;
                case Department: e.Department = s; break;
                case Poste: e.Poste = s; break;
                case Rib: e.Rib = s; break;

                case Gender:
                    if (s.Length == 0) { e.Gender = Core.Enums.Gender.Male; }
                    else if (TryEnum(Genders, s, out Gender g)) e.Gender = g;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "Homme / Femme"));
                    break;
                case Contract:
                    if (s.Length == 0) { e.ContractType = ContractType.Cdi; }
                    else if (TryEnum(ContractsMap, s, out ContractType c)) e.ContractType = c;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "CDI / CDD / Stage / Apprentissage / Autre"));
                    break;
                case Marital:
                    if (s.Length == 0) { e.MaritalStatus = MaritalStatus.Single; }
                    else if (TryEnum(Maritals, s, out MaritalStatus m)) e.MaritalStatus = m;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "Célibataire / Marié(e) / Divorcé(e) / Veuf(ve)"));
                    break;
                case Payment:
                    if (s.Length == 0) { e.PaymentMode = PaymentMode.BankTransfer; }
                    else if (TryEnum(Payments, s, out PaymentMode p)) e.PaymentMode = p;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "Virement / Espèces / Chèque"));
                    break;

                case Dependents:
                    if (s.Length == 0) { e.Dependents = 0; }
                    else if (FlexibleNumber.TryParse(s, out decimal dep) && dep >= 0m) e.Dependents = (int)dep;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "nombre entier / عدد صحيح"));
                    break;
                case BaseSalary:
                    if (s.Length == 0) issues.Add(Missing(rowNumber, columnHeader, key));
                    else if (FlexibleNumber.TryParse(s, out decimal sal)) e.BaseSalary = sal;
                    else issues.Add(Bad(rowNumber, columnHeader, s, "montant / مبلغ"));
                    break;

                case BirthDate: e.BirthDate = ParseDate(s, rowNumber, columnHeader, key, issues); break;
                case ExitDate: e.ExitDate = ParseDate(s, rowNumber, columnHeader, key, issues); break;
                case HireDate:
                    DateTime? h = ParseDate(s, rowNumber, columnHeader, key, issues);
                    if (h.HasValue) e.HireDate = h.Value; // required-ness is checked by the validator
                    break;

                case Active:
                    e.IsActive = ParseBool(s);
                    break;
            }
        }

        /// <summary>The three columns that do not live on the employee row: the CDD end date (it goes on
        /// the contract) and the opening leave balance with its date (it goes to the leave opening balance).</summary>
        public static void ApplyExtra(ImportExtras x, string key, string raw, int rowNumber, string columnHeader, List<ImportIssue> issues)
        {
            string s = (raw ?? string.Empty).Trim();
            switch (key)
            {
                case ContractEnd: x.ContractEnd = ParseDate(s, rowNumber, columnHeader, key, issues); break;
                case OpeningLeaveAsOf: x.OpeningAsOf = ParseDate(s, rowNumber, columnHeader, key, issues); break;
                case OpeningLeave:
                    if (s.Length == 0) { x.OpeningDays = null; break; }
                    if (FlexibleNumber.TryParse(s, out decimal d) && d >= 0m && d <= 365m) x.OpeningDays = d;
                    else issues.Add(new ImportIssue(rowNumber, columnHeader,
                        "Solde de congé « " + s + " » non reconnu : un nombre de jours entre 0 et 365 / رصيد العطلة غير مفهوم: عدد أيام بين 0 و 365"));
                    break;
            }
        }

        public static bool IsExtra(string key) => key == ContractEnd || key == OpeningLeave || key == OpeningLeaveAsOf;

        private static DateTime? ParseDate(string s, int rowNumber, string columnHeader, string key, List<ImportIssue> issues)
        {
            if (string.IsNullOrWhiteSpace(s)) return null;
            string[] formats = { "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "yyyy/MM/dd", "dd-MM-yyyy", "d-M-yyyy",
                                 "dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd HH:mm:ss", "dd/MM/yyyy HH:mm:ss" };
            if (DateTime.TryParseExact(s, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime d))
            {
                return d.Date;
            }
            // An Excel date that reached us as its serial number (a CSV saved from Excel, a text cell).
            if (s.Length == 5 && s.All(char.IsDigit) && int.TryParse(s, out int serial) && serial > 10000 && serial < 80000)
            {
                return DateTime.FromOADate(serial).Date;
            }
            if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) && d.Year >= 1900)
            {
                return d.Date;
            }
            ImportColumn c = ByKey(key);
            string fr = c != null ? c.HeaderFr : columnHeader;
            string ar = c != null ? c.HeaderAr : string.Empty;
            issues.Add(new ImportIssue(rowNumber, columnHeader,
                fr + " illisible : « " + s + " » (écrire JJ/MM/AAAA, ex. 31/12/1990) / " + ar + " غير مقروء (اكتب يوم/شهر/سنة)"));
            return null;
        }

        private static ImportIssue Missing(int rowNumber, string columnHeader, string key)
        {
            ImportColumn c = ByKey(key);
            return new ImportIssue(rowNumber, columnHeader,
                (c != null ? c.HeaderFr : columnHeader) + " manquant(e) / " + (c != null ? c.HeaderAr : string.Empty) + " ناقص");
        }

        private static bool ParseBool(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return true; // default active, like the manual form
            s = s.Trim();
            return s.Equals("oui", StringComparison.OrdinalIgnoreCase)
                || s.Equals("yes", StringComparison.OrdinalIgnoreCase)
                || s.Equals("نعم", StringComparison.Ordinal)
                || s.Equals("1", StringComparison.Ordinal)
                || s.Equals("true", StringComparison.OrdinalIgnoreCase)
                || s.Equals("vrai", StringComparison.OrdinalIgnoreCase)
                || s.Equals("actif", StringComparison.OrdinalIgnoreCase);
        }

        private static ImportIssue Bad(int rowNumber, string columnHeader, string value, string expected) =>
            new ImportIssue(rowNumber, columnHeader,
                "« " + value + " » n'est pas reconnu — écrire : " + expected + " / قيمة غير مفهومة");
    }

    /// <summary>What an import row carries besides the employee itself.</summary>
    public sealed class ImportExtras
    {
        public DateTime? ContractEnd { get; set; }
        public decimal? OpeningDays { get; set; }
        public DateTime? OpeningAsOf { get; set; }
    }
}
