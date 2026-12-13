using System;
using System.Collections.Generic;
using System.Linq;
using OptiPaie.Core.Auditing;
using OptiPaie.Core.Interfaces.Services;

namespace OptiPaie.Services
{
    /// <summary>One customer setting about employees « sans contrat »: what it is and what it does, in both languages.</summary>
    public sealed class WithoutContractRule
    {
        public WithoutContractRule(string key, bool defaultOn, string titleFr, string titleAr, string sentenceFr, string sentenceAr)
        {
            Key = key; DefaultOn = defaultOn; TitleFr = titleFr; TitleAr = titleAr; SentenceFr = sentenceFr; SentenceAr = sentenceAr;
        }

        public string Key { get; }
        public bool DefaultOn { get; }
        public string TitleFr { get; }
        public string TitleAr { get; }
        public string SentenceFr { get; }
        public string SentenceAr { get; }
    }

    /// <summary>
    /// 1.63.0 - where an employee « sans contrat » appears, as SETTINGS the customer sees and changes on one card
    /// of the Paramètres screen (nothing hidden in the code). Stored in the key/value settings (no migration):
    /// a key that was never written reads as its default. The official declarations (DAC, DAS, CNAS movements
    /// of his « sans contrat » months, ATS/DRT, CACOBATPH, the IRG/CNAS totals) are NOT settings: he is always
    /// out of them.
    /// </summary>
    public sealed class WithoutContractRules
    {
        public const string Ledger = "SansContrat.LivreDePaie";
        public const string Register = "SansContrat.RegistrePersonnel";
        public const string SalaryCertificate = "SansContrat.AttestationSalaire";
        public const string WorkCertificate = "SansContrat.AttestationTravail";
        public const string ContractAtHire = "SansContrat.ContratEmbauche";
        public const string PaymentLists = "SansContrat.ListesPaiement";
        public const string ExitSettlement = "SansContrat.SoldeToutCompte";
        public const string Export = "SansContrat.ExportExcel";
        public const string CnasEntry = "SansContrat.EntreeCnas";

        /// <summary>Every setting, in the order of the screen, with its default (the owner's decisions of 2026-12-13).</summary>
        public static readonly IReadOnlyList<WithoutContractRule> All = new[]
        {
            new WithoutContractRule(Ledger, false, "Livre de paie", "دفتر الأجور",
                "Coché, les employés sans contrat figurent dans le livre de paie (mois, année, Excel).",
                "إذا أُشّر عليه، يظهر الموظفون بدون عقد في دفتر الأجور (الشهر، السنة، Excel)."),
            new WithoutContractRule(Register, false, "Registre du personnel", "سجلّ المستخدمين",
                "Coché, les employés sans contrat figurent dans le registre du personnel.",
                "إذا أُشّر عليه، يظهر الموظفون بدون عقد في سجلّ المستخدمين."),
            new WithoutContractRule(SalaryCertificate, false, "Attestation de salaire", "شهادة الأجر",
                "Coché, une attestation de salaire peut être établie pour un employé sans contrat.",
                "إذا أُشّر عليه، يمكن إصدار شهادة أجر لموظف بدون عقد."),
            new WithoutContractRule(WorkCertificate, false, "Attestation et certificat de travail", "شهادة العمل",
                "Coché, une attestation ou un certificat de travail peut être établi pour un employé sans contrat.",
                "إذا أُشّر عليه، يمكن إصدار شهادة عمل لموظف بدون عقد."),
            new WithoutContractRule(ContractAtHire, false, "Contrat à l'embauche", "العقد عند التوظيف",
                "Coché, l'embauche d'un employé sans contrat crée aussi sa fiche de contrat et son contrat PDF.",
                "إذا أُشّر عليه، توظيف موظف بدون عقد يُنشئ أيضًا ملفّ عقده ووثيقة العقد."),
            new WithoutContractRule(PaymentLists, true, "Listes de paiement", "قوائم الدفع",
                "Coché, les employés sans contrat figurent dans les listes banque, CCP, espèces et chèque.",
                "إذا أُشّر عليه، يظهر الموظفون بدون عقد في قوائم البنك والبريد والنقد والصكّ."),
            new WithoutContractRule(ExitSettlement, true, "Solde de tout compte", "تصفية الحساب النهائية",
                "Coché, le solde de tout compte d'un employé sans contrat est établi, imprimé sur le relevé de paie simple.",
                "إذا أُشّر عليه، تُعدّ تصفية حساب الموظف بدون عقد، مطبوعة على كشف الأجر البسيط."),
            new WithoutContractRule(Export, true, "Export Excel des employés", "تصدير الموظفين إلى Excel",
                "Coché, les employés sans contrat sont dans l'export Excel, avec une colonne « Contrat ».",
                "إذا أُشّر عليه، يكون الموظفون بدون عقد في تصدير Excel، مع عمود « العقد »."),
            new WithoutContractRule(CnasEntry, true, "Entrée CNAS au passage « avec contrat »", "دخول CNAS عند الانتقال « بعقد »",
                "Coché, un employé qui passe « avec contrat » est déclaré comme entrée CNAS ce mois-là.",
                "إذا أُشّر عليه، الموظف الذي ينتقل « بعقد » يُصرَّح به كدخول في CNAS ذلك الشهر."),
        };

        /// <summary>The defaults, for a service wired without settings (tests, older composition).</summary>
        public static readonly WithoutContractRules Defaults = new WithoutContractRules(null);

        private readonly ISettingsService _settings;

        public WithoutContractRules(ISettingsService settings)
        {
            _settings = settings;
        }

        /// <summary>Who may change them: administrators (ManageSettings), like the IRG/CNAS switch. Null = no check (tests).</summary>
        public OptiPaie.Core.Security.IAccessContext Access { get; set; }

        /// <summary>Every change is written to the journal (who, when, which setting, new value).</summary>
        public IAuditSink Audit { get; set; } = NullAuditSink.Instance;

        public static WithoutContractRule Find(string key) => All.FirstOrDefault(r => string.Equals(r.Key, key, StringComparison.Ordinal));

        public bool IsOn(string key)
        {
            WithoutContractRule rule = Find(key) ?? throw new ArgumentException("unknown setting " + key, nameof(key));
            if (_settings == null) return rule.DefaultOn;
            string v;
            try { v = _settings.Get(key, null); }
            catch { return rule.DefaultOn; }
            if (string.IsNullOrWhiteSpace(v)) return rule.DefaultOn;
            return v.Trim() == "1";
        }

        public void Set(string key, bool on)
        {
            WithoutContractRule rule = Find(key) ?? throw new ArgumentException("unknown setting " + key, nameof(key));
            if (_settings == null) throw new InvalidOperationException("no settings store");
            if (Access != null) OptiPaie.Core.Security.AccessPolicy.Require(Access, OptiPaie.Core.Security.Permission.ManageSettings);
            if (IsOn(key) == on) return;
            _settings.Set(key, on ? "1" : "0");
            Audit.Record("Settings", 0, AuditAction.Updated,
                "Employés sans contrat · " + rule.TitleFr + " : " + (on ? "oui" : "non"));
        }

        /// <summary>
        /// The employee's kind « now » for a document that is not tied to a month (register, certificate, hire):
        /// the month of his exit if he left, otherwise this month (never before his hire month).
        /// </summary>
        public static bool IsWithoutContractNow(IEnumerable<OptiPaie.Core.Entities.EmployeeContractKind> kinds, OptiPaie.Core.Entities.Employee e, DateTime? today = null)
        {
            if (e == null) return false;
            DateTime d = e.ExitDate ?? (today ?? DateTime.Today);
            if (d < e.HireDate) d = e.HireDate;
            return OptiPaie.Core.Entities.EmployeeContractKind.IsWithoutContract(kinds, d.Year, d.Month);
        }

        public bool InLedger => IsOn(Ledger);
        public bool InRegister => IsOn(Register);
        public bool SalaryCertificateAllowed => IsOn(SalaryCertificate);
        public bool WorkCertificateAllowed => IsOn(WorkCertificate);
        public bool ContractCreatedAtHire => IsOn(ContractAtHire);
        public bool InPaymentLists => IsOn(PaymentLists);
        public bool ExitSettlementAllowed => IsOn(ExitSettlement);
        public bool InExport => IsOn(Export);
        public bool SwitchIsCnasEntry => IsOn(CnasEntry);
    }
}
