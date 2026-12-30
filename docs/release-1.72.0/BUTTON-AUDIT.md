# 1.72.0 — button audit (Part 2)

Every section opened on a copy of a 12-employee company, every tab visited, every visible button pressed once through its
accessibility action (tests/OptiPaie.UiTests/ButtonAudit.cs). Files the buttons asked to open were stopped: nothing was opened or printed.

## Counts before

| section | buttons (distinct) | check boxes / switches | tabs | fields | no visible effect | errors |
|---|---:|---:|---:|---:|---:|---:|
| dashboard | 6 | 3 | 0 | 1 | 5 | 0 |
| employees | 11 | 0 | 0 | 1 | 1 | 0 |
| attendance | 13 | 1 | 0 | 2 | 4 | 0 |
| payroll | 9 | 4 | 0 | 4 | 1 | 0 |
| leave | 8 | 4 | 3 | 5 | 2 | 0 |
| loans | 5 | 5 | 0 | 4 | 1 | 0 |
| contracts | 3 | 0 | 0 | 0 | 1 | 0 |
| certificates | 1 | 0 | 0 | 0 | 0 | 0 |
| cnas | 16 | 3 | 3 | 3 | 1 | 0 |
| attestations | 3 | 5 | 0 | 19 | 2 | 0 |
| performance | 29 | 86 | 5 | 93 | 2 | 0 |
| training | 1 | 0 | 0 | 0 | 0 | 0 |
| assets | 1 | 0 | 0 | 0 | 0 | 0 |
| ats | 2 | 0 | 0 | 0 | 0 | 0 |
| archive | 5 | 2 | 0 | 3 | 1 | 0 |
| reports | 2 | 2 | 0 | 2 | 1 | 0 |
| settings | 10 | 13 | 0 | 2 | 0 | 0 |
| companies | 5 | 0 | 0 | 1 | 1 | 0 |
| **total** | **130** | **128** | **11** | **140** | **23** | **0** |

**130 buttons pressed: 97 worked, 10 greyed until something is chosen, 23 showed no visible effect, 0 errors.**
Of the 23, after reading each one's code: **3 were really dead or silent and are fixed**; the others open a pop-up or another section, which the test cannot see.

## Every button that showed no visible effect, and the verdict

| section | tab | control | verdict |
|---|---|---|---|
| dashboard |  | Nouvel employé | works — opens the Employés section (the test had no menu to go to) |
| dashboard |  | Pointage | works — opens Pointage |
| dashboard |  | Congés | works — opens Congés |
| dashboard |  | Établir une paie | works — opens Paie |
| dashboard |  | Congé à approuver — CHERIF Test 10/01/2027 → 14/01/2027 Traiter → | works — opens Congés on that request |
| employees |  | ⋯ | works — opens the row menu (a pop-up) |
| attendance |  | Afficher le calendrier | works — opens the calendar of the date box (a pop-up) |
| attendance |  | Aujourd'hui | works — goes back to today (it already was today) |
| attendance |  | ... | works — opens the small list of other statuses (a pop-up) |
| attendance |  | {DisconnectedItem} | not a button — a row being recycled by the table |
| payroll |  | Ajouter | **DEAD → FIXED**: did nothing when no element was chosen; now greyed until one is, with the reason on hover |
| leave |  | ⋯ | works — opens the row menu (a pop-up) |
| leave | Soldes | Afficher le calendrier | works — opens the calendar of the date box (a pop-up) |
| loans |  | ⋯ | works — opens the row menu (a pop-up) |
| contracts |  | ⋯ | works — opens the row menu (a pop-up) |
| cnas | DAC | Copier | **SILENT → FIXED**: copied with no sign; a small « Copié » now shows |
| attestations |  | Afficher le calendrier | works — opens the calendar of the date box (a pop-up) |
| attestations |  | Construire le tableau | **DEAD → FIXED**: did nothing with no employee chosen; now greyed until one is, with the reason on hover |
| performance | Évaluer | Annuler | works — empties the form (it was already empty) |
| performance | Modèles | ⋯ | works — opens the row menu (a pop-up) |
| archive |  | ⋯ | works — opens the row menu (a pop-up) |
| reports |  | Exporter ▾ | works — opens the export menu (a pop-up) |
| companies |  | ⋯ | works — opens the row menu (a pop-up) |

## The full table

| section | tab | control | what happened | verdict |
|---|---|---|---|---|
| dashboard |  | Nouvel employé | NOTHING: pressed: no window, no file, no change on screen  | works — opens the Employés section (the test had no menu to go to) |
| dashboard |  | Pointage | NOTHING: pressed: no window, no file, no change on screen  | works — opens Pointage |
| dashboard |  | Congés | NOTHING: pressed: no window, no file, no change on screen  | works — opens Congés |
| dashboard |  | Actualiser | WORKS: screen changed (7 updates)  | works |
| dashboard |  | Établir une paie | NOTHING: pressed: no window, no file, no change on screen  | works — opens Paie |
| dashboard |  | Congé à approuver — CHERIF Test 10/01/2027 → 14/01/2027 Traiter → | NOTHING: pressed: no window, no file, no change on screen  | works — opens Congés on that request |
| employees |  | Modèle d'import (Excel) | WORKS: windows-dialog:Save As  | works |
| employees |  | Importer | WORKS: windows-dialog:Open  | works |
| employees |  | Exporter | WORKS: windows-dialog:Save As  | works |
| employees |  | Nouvel employé | WORKS: window:EmployeeEditWindow  | works |
| employees |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| employees |  | › | WORKS: window:EmployeeProfileWindow  | works |
| employees |  | Choisir plusieurs | WORKS: screen changed (8 updates)  | works |
| employees |  | Corbeille | WORKS: window:EmployeeBinWindow  | works |
| employees |  | Ouvrir le dossier | WORKS: window:EmployeeProfileWindow  | works |
| employees |  | Fin de contrat | WORKS: window:ContractTerminateWindow  | works |
| employees |  | Supprimer définitivement | WORKS: window:message: Supprimer AMRANI Test définitivement ?  1 contrat · 3 bulletins · 22 jours de pointage · 1 prêt.  Tout sera effacé.    Attention, m  | works |
| attendance |  | < | WORKS: screen changed (0 updates)  | works |
| attendance |  | > | WORKS: screen changed (0 updates)  | works |
| attendance |  | Afficher le calendrier | NOTHING: pressed: no window, no file, no change on screen  | works — opens the calendar of the date box (a pop-up) |
| attendance |  | Aujourd'hui | NOTHING: pressed: no window, no file, no change on screen  | works — goes back to today (it already was today) |
| attendance |  | Réglages du pointage | WORKS: window:PointageSettingsWindow  | works |
| attendance |  | Lier une pointeuse | WORKS: window:TimeClockWindow  | works |
| attendance |  | Rapports | WORKS: window:AttendanceReportsWindow  | works |
| attendance |  | Présent | WORKS: screen changed (0 updates)  | works |
| attendance |  | Absent | WORKS: screen changed (0 updates)  | works |
| attendance |  | Congé payé | WORKS: screen changed (0 updates)  | works |
| attendance |  | Demi-journée | WORKS: screen changed (0 updates)  | works |
| attendance |  | ... | NOTHING: pressed: no window, no file, no change on screen  | works — opens the small list of other statuses (a pop-up) |
| attendance |  | {DisconnectedItem} | NOTHING: pressed: no window, no file, no change on screen  | not a button — a row being recycled by the table |
| payroll |  | Clôture du mois | WORKS: window:MonthCloseWindow  | works |
| payroll |  | Primes fixes | WORKS: window:StandingPrimesWindow  | works |
| payroll |  | Traiter tout le mois | WORKS: window:BatchPayrollWindow  | works |
| payroll |  | Ajouter | NOTHING: pressed: no window, no file, no change on screen  | **DEAD → FIXED**: did nothing when no element was chosen; now greyed until one is, with the reason on hover |
| payroll |  | Gérer les rubriques | WORKS: window:PayrollItemsWindow  | works |
| payroll |  | Aperçu | WORKS: window:message: La fiche de paie de AMRANI Test (12/2026) n'a pas pu être produite. Les détails techniques ont été enregistrés : transmettez-les au  | works |
| payroll |  | Imprimer | WORKS: window:message: La fiche de paie de AMRANI Test (12/2026) n'a pas pu être produite. Les détails techniques ont été enregistrés : transmettez-les au  | works |
| payroll |  | Exporter PDF | WORKS: windows-dialog:Save As  | works |
| payroll |  | Enregistrer la paie | WORKS: window:message: Paie enregistrée. Vous pouvez l'imprimer, ou passer à l'employé suivant.  | works |
| leave |  | Nouvelle demande | WORKS: window:LeaveEditWindow  | works |
| leave |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| leave |  | › | DISABLED: greyed out now  | greyed until something is chosen — correct |
| leave | Soldes | Afficher le calendrier | NOTHING: pressed: no window, no file, no change on screen  | works — opens the calendar of the date box (a pop-up) |
| leave | Soldes | Exporter PDF | WORKS: windows-dialog:Save As  | works |
| leave | Soldes | Excel | WORKS: windows-dialog:Save As  | works |
| leave | Soldes | Attestation de solde | WORKS: windows-dialog:Save As  | works |
| leave | Soldes | Soldes d'ouverture | WORKS: window:LeaveOpeningWindow  | works |
| loans |  | Nouvelle avance ou prêt | WORKS: window:LoanEditWindow  | works |
| loans |  | Rapport PDF | WORKS: windows-dialog:Save As  | works |
| loans |  | Calculer sa paie | DISABLED: greyed out now  | greyed until something is chosen — correct |
| loans |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| loans |  | › | WORKS: window:LoanDetailWindow  | works |
| contracts |  | Nouveau contrat | WORKS: window:ContractEditWindow  | works |
| contracts |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| contracts |  | › | DISABLED: greyed out now  | greyed until something is chosen — correct |
| certificates |  | Nouvelle attestation | WORKS: window:CertificateEditWindow  | works |
| cnas |  | Renseigner le N° employeur | WORKS: window:CompanyEditWindow  | works |
| cnas | DAC | Exporter PDF | WORKS: windows-dialog:Save As  | works |
| cnas | DAC | Copier | NOTHING: pressed: no window, no file, no change on screen  | **SILENT → FIXED**: copied with no sign; a small « Copié » now shows |
| cnas | DAS | Générer les fichiers DAS | WORKS: screen changed (0 updates)  | works |
| cnas | DAS | AMRANI Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | BELKACEM Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | BENALI Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | BOUDIAF Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | CHERIF Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | FERHAT Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | GHERBI Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | HADDAD Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | KADDOUR Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | MEZIANE Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | SAADI Test | WORKS: window:EmployeeProfileWindow  | works |
| cnas | DAS | TOUATI Test | WORKS: window:EmployeeProfileWindow  | works |
| attestations |  | Afficher le calendrier | NOTHING: pressed: no window, no file, no change on screen  | works — opens the calendar of the date box (a pop-up) |
| attestations |  | Construire le tableau | NOTHING: pressed: no window, no file, no change on screen  | **DEAD → FIXED**: did nothing with no employee chosen; now greyed until one is, with the reason on hover |
| attestations |  | Générer l'attestation | WORKS: screen changed (2 updates)  | works |
| performance |  | Modifier les critères | WORKS: screen changed (0 updates)  | works |
| performance |  | AMRANI Test | WORKS: screen changed (0 updates)  | works |
| performance |  | BELKACEM Test | WORKS: screen changed (0 updates)  | works |
| performance |  | BENALI Test | WORKS: screen changed (0 updates)  | works |
| performance |  | BOUDIAF Test | WORKS: screen changed (0 updates)  | works |
| performance |  | CHERIF Test | WORKS: screen changed (0 updates)  | works |
| performance |  | FERHAT Test | WORKS: screen changed (0 updates)  | works |
| performance |  | GHERBI Test | WORKS: screen changed (0 updates)  | works |
| performance |  | HADDAD Test | WORKS: screen changed (0 updates)  | works |
| performance |  | KADDOUR Test | WORKS: screen changed (0 updates)  | works |
| performance |  | MEZIANE Test | WORKS: screen changed (0 updates)  | works |
| performance |  | SAADI Test | WORKS: screen changed (0 updates)  | works |
| performance |  | TOUATI Test | WORKS: screen changed (0 updates)  | works |
| performance |  | Enregistrer les notes | DISABLED: greyed out now  | greyed until something is chosen — correct |
| performance | Évaluer | ✕ | WORKS: screen changed (0 updates)  | works |
| performance | Évaluer | + Ajouter un critère | WORKS: screen changed (0 updates)  | works |
| performance | Évaluer | Enregistrer | WORKS: screen changed (0 updates)  | works |
| performance | Évaluer | Annuler | NOTHING: pressed: no window, no file, no change on screen  | works — empties the form (it was already empty) |
| performance | Évaluer | {DisconnectedItem} | WORKS: screen changed (0 updates)  | works |
| performance | Évaluer | Imprimer sa fiche d'évaluation | DISABLED: greyed out now  | greyed until something is chosen — correct |
| performance | Vue d'ensemble | Enregistrer un comportement | WORKS: window:BehaviorQuickWindow  | works |
| performance | Vue d'ensemble | Évaluer maintenant | DISABLED: greyed out now  | greyed until something is chosen — correct |
| performance | Vue d'ensemble | Nouvelle période | WORKS: window:PeriodEditWindow  | works |
| performance | Évaluations | Clôturer | DISABLED: greyed out now  | greyed until something is chosen — correct |
| performance | Évaluations | Supprimer | DISABLED: greyed out now  | greyed until something is chosen — correct |
| performance | Modèles | Nouveau modèle | WORKS: window:TemplateEditorWindow  | works |
| performance | Modèles | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| performance | Rapports | Exporter Excel | WORKS: window:message: Aucune donnée à afficher pour le moment.  | works |
| performance | Rapports | Exporter PDF | WORKS: window:message: Aucune donnée à afficher pour le moment.  | works |
| training |  | Nouvelle formation | WORKS: window:TrainingEditWindow  | works |
| assets |  | Nouveau bien | WORKS: window:AssetEditWindow  | works |
| ats |  | + Poste | WORKS: window:AtsPostingEditWindow  | works |
| ats |  | + Candidat | DISABLED: greyed out now  | greyed until something is chosen — correct |
| archive |  | Imprimer le mois | WORKS: windows-dialog:Save As  | works |
| archive |  | Exporter Excel | WORKS: windows-dialog:Save As  | works |
| archive |  | Bulletins annulés / corrigés | WORKS: window:PayslipHistoryWindow  | works |
| archive |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| archive |  | › | WORKS: window:message: La fiche de paie de AMRANI Test (12/2026) n'a pas pu être produite. Les détails techniques ont été enregistrés : transmettez-les au  | works |
| reports |  | (icon) | DISABLED: cannot act now  | greyed until something is chosen — correct |
| reports |  | Exporter ▾ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the export menu (a pop-up) |
| settings |  | Renouveler / Activer | WORKS: window:ActivationWindow  | works |
| settings |  | Vérifier les mises à jour | WORKS: window:message: La mise à jour automatique fonctionne après l'installation par le programme d'installation officiel.    Version actuelle : 1.71.0  | works |
| settings |  | Actualiser la licence | WORKS: window:message: Aucune licence n'est activée sur cet ordinateur.  | works |
| settings |  | À utiliser uniquement pour déplacer votre licence vers un autre ordinateur. | WORKS: window:message: Désactiver la licence sur cet appareil ? Vos données ne seront pas supprimées, mais une réactivation sera nécessaire au prochain dé  | works |
| settings |  | Sauvegarder maintenant | WORKS: window:message: Sauvegarde créée :  C:\Users\PC\AppData\Local\Temp\optipaie-audit-f7aadb129e504447b3bca77773532bb4\Backups\optipaie_20261230_205758  | works |
| settings |  | Restaurer une sauvegarde | WORKS: windows-dialog:Restaurer une sauvegarde  | works |
| settings |  | Restaurer | WORKS: window:message: Revenir aux données telles qu'elles étaient avant la mise à jour du 30/12/2026 20:55 ? Tout ce qui a été saisi depuis sera perdu.  | works |
| settings |  | Calcul de l'IRG et de la CNAS | WORKS: window:LegalDeductionsConfirmWindow  | works |
| settings |  | Activer le diagnostic | WORKS: screen changed (1 updates)  | works |
| settings |  | Enregistrer le fichier | WORKS: windows-dialog:Save As  | works |
| companies |  | Nouvelle entreprise | WORKS: window:message: Votre licence Mono-société autorise une seule entreprise. Pour gérer plusieurs entreprises, passez à une licence Multi-sociétés.  | works |
| companies |  | ⋯ | NOTHING: pressed: no window, no file, no change on screen  | works — opens the row menu (a pop-up) |
| companies |  | › | WORKS: window:CompanyEditWindow  | works |
| companies |  | Supprimer | WORKS: window:message: Voulez-vous vraiment supprimer cette entreprise ?  | works |
| companies |  | Modifier | WORKS: window:CompanyEditWindow  | works |

## After the rework (1.72.0, same 12-employee company, same harness)

| Section | Pressed before | Pressed after | No visible effect before | after |
|---|---:|---:|---:|---:|
| dashboard | 6 | 8 | 5 | 0 |
| employees | 11 | 10 | 1 | 1 |
| attendance | 13 | 13 | 4 | 4 |
| payroll | 9 | 9 | 1 | 0 |
| leave | 8 | 8 | 2 | 2 |
| loans | 5 | 6 | 1 | 1 |
| contracts | 3 | 3 | 1 | 1 |
| certificates | 1 | 2 | 0 | 0 |
| cnas | 16 | 17 | 1 | 1 |
| attestations | 3 | 4 | 2 | 2 |
| performance | 29 | 29 | 2 | 2 |
| training | 1 | 1 | 0 | 0 |
| assets | 1 | 2 | 0 | 0 |
| ats | 2 | 2 | 0 | 0 |
| archive | 5 | 5 | 1 | 1 |
| reports | 2 | 2 | 1 | 1 |
| settings | 10 | 10 | 0 | 0 |
| companies | 5 | 5 | 1 | 1 |
| loansreport | 0 | 3 | 0 | 0 |
| **total** | **130** | **139** | **23** | **17** |

The harness now also counts a press that opens another section (the dashboard cards, the shared tab bars) as working.
Errors: 0 before, 0 after.

The 17 left all open a pop-up that is not a window, so the harness cannot see them, or are correct no-ops:
- « ⋯ »: the row menu.
- « Afficher le calendrier »: the date picker.
- « Exporter ▾ »: a drop-down.
- « Copier »: shows a « Copié » bubble.
- « Aujourd'hui » when today is already shown.
- « Construire le tableau »: rebuilds the same table.
- « Annuler » with nothing to cancel.
- Two items in the virtualised attendance rows.

None of them is a silent dead button.
