# What the guide-book work found wrong in the program — and what 1.64.4 did about it

Found while driving every book step on a sandbox copy of 1.64.3 (demo company only), screen 1366 × 768.
Ranked by **what a customer meets first** (first start → first employees → first month → later screens).
Size of the fix: **≤ 1 day**, **a few days**, **more**.

| Rank | # | Where | What was wrong | Size | 1.64.4 |
|---|---|---|---|---|---|
| 1 | 12 | Welcome window (first screen) | Could not be resized. | ≤ 1 day | **Fixed**: it can be resized (minimum size kept). |
| 2 | 8 | Owner creation, recovery code, recovery window | Bilingual FR/AR whatever the chosen language. | ≤ 1 day | **Left — owner's decision.** These are the rescue screens of a locked-out owner; bilingual on purpose so a wrong language setting can never lock him out, and they sit on the sign-in path. (The two other windows of this row, Calendrier de travail and Revue avant émission, are fixed: see 26 and 27.) |
| 3 | 8b | Owner recovery code | Check box text cut: « J'ai enregistré ce code en » (« lieu sûr » missing). | ≤ 1 day | **Fixed**: the sentence wraps (3 windows). |
| 4 | 11 | Utilisateurs, Pointeuse à empreinte | Windows taller than a 1366 × 768 screen: the bottom « Fermer » was cut. | ≤ 1 day | **Fixed**: the screen cap was never applied (an implicit WPF style does not reach derived windows); every dialog is now capped to the screen and kept on it. |
| 5 | 6 | Arabic mode, every list | Lists show the French employee and company names even when the Arabic name is filled. | a few days | **Left.** It is the program, not the data: every list and box is bound to the French name fields (e.g. the Paie employee box joins `LastNameFr` + `FirstNameFr`). Fix: one display-name property (Arabic when filled and the screen is Arabic) and every list, box and search switched to it — about 60 places, then a full re-check of searches and sorting. |
| 6 | 7 | Importer des employés | The preview area stayed empty although the window says « regardez l'aperçu ». | ≤ 1 day | **Fixed**: the employees that will be created are listed row by row. |
| 7 | 24 | Arabic mode › Importer des employés | File name shown reversed (« employes.xlsx-3-import »). | ≤ 1 day | **Fixed**: shown left to right. |
| 8 | 13 | Every « Enregistrer » window | Opened in the last folder any program used. | ≤ 1 day | **Fixed**: always opens in Documents (25 windows); any other folder can still be chosen. |
| 9 | 3 | Pointage | Page title cut: « Pointag… ». | ≤ 1 day | **Fixed**. |
| 10 | 26 | Arabic mode › Pointage › Calendrier de travail | Window half French (title, day boxes, explanations, buttons). | ≤ 1 day | **Fixed**: fully Arabic in Arabic mode, fully French in French mode. |
| 11 | 22 | Arabic mode | French month inside Arabic messages (« أجور décembre 2026 … », « employé(s) affiché(s) · décembre 2026 »). | ≤ 1 day | **Fixed** (and the 5 other French messages of the attendance month view). |
| 12 | 19 | Pointage (screen readers) | Letter chips and « … » buttons had no names. | ≤ 1 day | **Fixed**: they read the status name / « plus ». |
| 13 | 1 | Paie | Page title cut: « Établir une pa… ». | ≤ 1 day | **Fixed**. |
| 14 | 2 | Paie | « Employé » label cut. | ≤ 1 day | **Fixed**. |
| 15 | 23 | Arabic mode › Paie | The loan line kept its French name « Remboursement prêt ». | ≤ 1 day | **Fixed** on screen (« استرجاع قرض »); the payslip itself stays French. |
| 16 | 27 | Arabic mode › Revue avant émission | Title, columns and buttons stayed French. | ≤ 1 day | **Fixed**. |
| 17 | 25 | Revue avant émission | Column title cut: « ours dus ». | ≤ 1 day | **Fixed**: columns size to their title. |
| 18 | 20 | Payslip PDF | Absence unit printed as three empty boxes. | ≤ 1 day | **Fixed**: « 1 jour », « 0,5 jour », « 2 jours ». |
| 19 | 21 | Payslip PDF in Arabic mode | Frame French, some lines Arabic. | ≤ 1 day | **Fixed by the owner's rule**: the payslip is always entirely French; the same PDF in both modes (tested byte for byte). |
| 20 | 28 | Arabic mode › Attestations de travail › new | Window title « Nouvelle attestation ». | ≤ 1 day | **Fixed** (the certificate itself stays French). |
| 21 | 14 | Déclarations CNAS › DAS | The screen warns its file format was copied from 2021 files. | more | **Left.** Needs a current CNAS file specification or a real accepted 2025/2026 file to compare; not a screen fix. |
| 22 | 5 | Rapports | « Exporter » was a blank green square. | ≤ 1 day | **Fixed**: the button style draws text only; it now gets text (« Exporter ▾ »). |
| 23 | 4 | Évaluation & promotions | After a period was created, it still said « Aucune évaluation … créez une période ». | ≤ 1 day | **Fixed**: « La période est ouverte : aucune note enregistrée … ». |
| 24 | 9 | Évaluation grid | 👍/👎 buttons empty; « Aucun comportement … » cut. | ≤ 1 day | **Fixed**: « Positif » / « Négatif », sentence wraps. |
| 25 | 10 | Nouveau bien | « Détenteur » hidden under the buttons. | ≤ 1 day | **Fixed**: the window sizes to its content (capped to the screen). |
| 26 | 15 | Recrutement › + Poste | « Département » was free text only. | ≤ 1 day | **Fixed**: the company's departments to pick from; typing another still works. |
| 27 | 16 | Suivi prêts & avances | The card « Enregistré dans le mois » counts by entry date. | ≤ 1 day | **Left — owner's decision** (entry date or first-deduction month: both are defensible). |
| 28 | 17 | Screen readers | Lists exposed class names (« OptiPaie.Core.Entities.Employee »…). | ≤ 1 day | **Fixed**. |
| 29 | 18 | Screen readers | Internal identifiers used as names (DashboardMass…). | ≤ 1 day | **Fixed**: they are now identifiers, the name is the value shown. |

**Fixed: 25 of 29. Left: 4** — #6 Arabic names in lists (a few days), #8 the owner's rescue screens (owner's decision),
#14 DAS format (needs CNAS material), #16 loans card month (owner's decision).

**Found while retaking the pictures (not in the 29), fixed:**
- Arabic mode › Nouvelle demande de congé: the balance line read backwards (« الرصيد 56 ← 60 » = from 56 to 60, while
  the balance goes from 60 to 56). The line is drawn left to right, so it now uses « → » (« 60 → 56 »).
- Arabic mode › same window: « 4 يوم محتسب » (wrong plural) is now « الأيام المحتسبة: 4 ».

**Found in the books themselves while checking every page (not program faults), fixed:**
- « ⋯ » and « ▾ » are not in the book's font and printed as empty boxes (FR contracts, certificates, reports; AR
  reports). The text now says « … » and « Exporter » (le bouton à petite flèche) / «تصدير» (ذو السهم الصغير).
- The Arabic word « العربية » inside a French sentence printed backwards with split letters (the PDF engine has no
  bidi). The French book now says « l'arabe ».
- A picture's caption could fall alone at the top of the next page (« Le livre de paie de novembre. »). The builder
  now keeps every picture and its caption on the same page.
- AR « already issued » dialog: the step numbers 6 and 7 covered a line of text; they now sit under the buttons.
- FR loans picture had lost its step number 2 (the field had been given an identifier); retaken.
- FR « Pointage » caption said « 30 présents » while the demo now shows 34; the caption no longer gives a number.
