# What the guide-book work found wrong in the program (1.64.3) — NOT fixed

Found while driving every book step on the sandbox copy of the published 1.64.3 (demo company only).
Nothing here was changed in the product. Screen size used: 1366 × 768 (the most common office screen).

## Seen on screen by a customer

| # | Where | What is wrong |
|---|---|---|
| 1 | Paie | The page title is cut: « Établir une pa… ». |
| 2 | Paie | The « Employé » label above the employee list is cut. |
| 3 | Pointage | The page title is cut: « Pointag… ». |
| 4 | Évaluation & promotions | After a period is created, the overview still says « Aucune évaluation pour le moment — créez une période », while the same screen says « Évaluation en retard — … : 34 employé(s) à évaluer ». |
| 5 | Rapports | The « Exporter » button shows as a blank green square at 1366 × 768 (no text). |
| 6 | Arabic mode | Lists show the French employee and company names even when the Arabic name is filled. |
| 7 | Importer des employés | The preview area stays empty although the window text says « regardez l'aperçu ». The counts line at the bottom does work. |
| 8 | Several windows | Bilingual FR/AR whatever the chosen language: Calendrier de travail, owner creation, recovery code, Revue avant émission. |
| 8b | Owner recovery code | The check box text is cut: « J'ai enregistré ce code en » (the end, « lieu sûr », is missing). |
| 9 | Évaluation grid | The 👍 Positif / 👎 Négatif buttons print their icon as an empty box; « Aucun comportement enregistré pour cette période » is cut on the right. |
| 10 | Nouveau bien | The « Détenteur » field is hidden under the Annuler / Enregistrer buttons until the window is scrolled. |
| 11 | Utilisateurs, Pointeuse à empreinte | The windows are taller than a 1366 × 768 screen: the bottom buttons (« Fermer ») are cut. |
| 12 | Welcome window | Cannot be resized. |
| 13 | Save windows | Every Windows « Enregistrer » window opens in the last folder used, not in a predictable place. |
| 14 | Déclarations CNAS › DAS | The screen itself warns its file format was copied from 2021 files (the book repeats the warning). |

| 20 | Arabic payslip (PDF) | The absence line prints its unit as three empty boxes (« □□□ 1 » where « يوم » is meant): the Base column font has no Arabic letters. Seen on the December payslip of the demo company. |
| 21 | Arabic payslip (PDF) | The frame of the payslip stays in French in Arabic mode: BULLETIN DE PAIE, Matricule, SALAIRE BRUT, NET À PAYER, Cachet et signature… Only some lines are in Arabic. |
| 22 | Arabic mode | The month name stays French inside Arabic messages: « أجور décembre 2026 صادرة مسبقًا … » (Traiter tout le mois, the « Oui / Non » question) and « 34 / 34 employé(s) affiché(s) · décembre 2026 » under the attendance month view. |
| 23 | Arabic mode › Paie | The loan line of the payslip screen keeps its French name « Remboursement prêt ». |
| 24 | Arabic mode › Importer des employés | The file name is shown reversed: « employes.xlsx-3-import » for « import-3-employes.xlsx ». |
| 25 | Revue avant émission | A column title is cut: « ours dus » (Jours dus). |
| 26 | Arabic mode › Pointage › Calendrier de travail | The window is half French: title « Calendrier de travail », the day boxes (Lun, Mar … Dim), the explanations and « Enregistrer / Annuler » stay French beside the Arabic. |
| 27 | Arabic mode › Paie › Revue avant émission | Title, table columns (Employé, Base, Retenue, Demi, Congé, Absent, Travaillés) and « Confirmer et émettre / Annuler » stay French. |
| 28 | Arabic mode › Attestations de travail › new | The window title stays « Nouvelle attestation ». |

## Observations (may be intended)

| # | Where | Observation |
|---|---|---|
| 15 | Recrutement › + Poste | « Département » is free text, not the company's list of departments. |
| 16 | Suivi prêts & avances | The card « Enregistré dans le mois » counts by entry date, not by the month of the first deduction. |

## Only visible to screen readers / accessibility tools

| # | What |
|---|---|
| 17 | Lists expose class names as item names (OptiPaie.Core.Entities.Employee, CnasCadenceOption, CnasPeriodOption). |
| 18 | Internal identifiers used as names (DashboardMass, ProfileLeaveCarried, ReportsWholeYear, LeaveYearRight, LeaveBalanceFormula, SettingsCnasRateHint…). |
| 19 | Attendance letter chips and the « … » popup buttons have no names. |
