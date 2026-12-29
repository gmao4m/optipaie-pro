using System;
using System.Collections.Generic;
using OptiPaie.Data.Sync;

namespace OptiPaie.Services.Online.Sync
{
    /// <summary>1.68.0: the words a person reads about the online feature (French, as every customer-facing text).</summary>
    public static class SyncWords
    {
        private static readonly Dictionary<string, string> Tables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Employees"] = "employé", ["EmploymentContracts"] = "contrat", ["AttendanceRecords"] = "pointage",
            ["LeaveRequests"] = "congé", ["LeaveOpeningBalances"] = "solde de congé", ["Loans"] = "avance / prêt",
            ["LoanRepayments"] = "remboursement", ["LoanMovements"] = "mouvement d'avance", ["Payslips"] = "fiche de paie",
            ["PayrollDetails"] = "ligne de fiche de paie", ["PayrollRuns"] = "calcul de la paie", ["Assets"] = "matériel",
            ["AssetAssignments"] = "remise de matériel", ["WorkCertificates"] = "attestation", ["TrainingSessions"] = "formation",
            ["TrainingParticipants"] = "participant à une formation", ["EmployeeElements"] = "élément de paie d'un employé",
            ["PayrollElements"] = "élément de paie", ["Departments"] = "service", ["Holidays"] = "jour férié",
            ["LeaveTypes"] = "type de congé", ["AppSettings"] = "réglage", ["Companies"] = "entreprise", ["Users"] = "utilisateur",
            ["AuditLog"] = "journal", ["Candidates"] = "candidat", ["Interviews"] = "entretien", ["JobPostings"] = "offre d'emploi",
            ["TimeClockPunches"] = "pointeuse", ["TimeClockDays"] = "pointeuse", ["PerformanceReviews"] = "évaluation",
        };

        public static string Table(string table) => Tables.TryGetValue(table ?? string.Empty, out string w) ? w : "fiche";

        /// <summary>Why the office did not take a save, in words.</summary>
        public static string Reason(string code)
        {
            if (string.IsNullOrEmpty(code)) return "raison inconnue";
            if (code.StartsWith("denied:", StringComparison.Ordinal)) return "vous n'avez pas la permission de modifier : " + Table(code.Substring(7));
            if (code == "lease:fin") return "le mois confié à ce PC était terminé quand la paie a été faite : la paie de ce mois revient à l'administrateur";
            if (code.StartsWith("lease:", StringComparison.Ordinal)) return "la paie de ce mois a été calculée sur un autre PC (" + code.Substring(6) + ")";
            if (code.StartsWith("version:", StringComparison.Ordinal))
            {
                string[] p = code.Split(new[] { ':' }, 3);
                int.TryParse(p.Length > 1 ? p[1] : null, out int schema);
                string v = SyncVersions.Needed(schema, p.Length > 2 ? p[2] : null);
                return "ce PC a une version plus ancienne que le poste qui a fait cette saisie : installez la version " + (v ?? "la plus récente")
                    + " (Paramètres › Vérifier les mises à jour). La saisie est gardée ; elle passera seule après la mise à jour";
            }
            switch (code)
            {
                case "version": return "les deux PC n'ont pas la même version du programme";
                case "link": return "une fiche liée n'est pas encore arrivée au bureau";
                case "behind-decision": return "touche la même fiche qu'une saisie qui attend la décision de l'administrateur : passera juste après sa décision";
                default: return code;
            }
        }

        public static string Kind(string kind)
        {
            switch (kind)
            {
                case "money": return "Montant modifié des deux côtés";
                case "delete-edit": return "Supprimé d'un côté, modifié de l'autre";
                case "edit-delete": return "Modifié d'un côté, supprimé de l'autre";
                case "same-key": return "La même fiche créée deux fois";
                default: return kind;
            }
        }
    }
}
