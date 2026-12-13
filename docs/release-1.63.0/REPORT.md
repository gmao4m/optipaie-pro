# OptiPaie PRO 1.63.0 — employee « sans contrat »

**Sign-in check: see FINAL-CHECKS.md, first line.** Before this release 4 rows failed (1.39.0 and 1.40.1): a signed-in
owner got a one-time « Votre code de récupération » window (tick + click) before the main screen; an installation with
data but no account was forced through « Créer le compte propriétaire » (closing it closed the program). Fixed in
1.63.0: the recovery code is shown only right after the owner TYPES his password; the no-account installation opens
on the main screen as before, with an optional « Créer le compte propriétaire » entry in the menu
(`img/owner-optional-*.png`).

One switch, one sentence, one pay sheet, one report. Nothing else.

## 1. The switch

- Employee form, card « Dates & contrat »: **Situation — ○ Avec contrat ○ Sans contrat** (AR: الوضعية — بعقد · بدون عقد).
- Default for every new and every existing employee: **avec contrat**. Technically: an employee with no row in the new
  table `EmployeeContractKinds` is « avec contrat ». Migration 0053 only **adds** that empty table and a column
  `Payslips.WithoutContract DEFAULT 0`. No existing row is changed; no existing figure is recalculated.
- When « Sans contrat » is picked, one plain sentence (not a box):
  « Aucune cotisation sociale et aucun impôt ne seront calculés pour lui, et il n'apparaîtra dans aucune déclaration officielle. »
  / « لن تُحسب له أي اشتراكات اجتماعية ولا ضريبة، ولن يظهر في أي تصريح رسمي. »
- Shown: in the employee list (pill « Sans contrat » / « بدون عقد »), on his card (pill + both periods,
  e.g. « Sans contrat : de janvier 2024 à octobre 2026 · Avec contrat : depuis novembre 2026 »), on his paper
  (the pay sheet « RELEVÉ DE PAIE — Employé sans contrat »), and as one line on the payroll screen.

Pictures: `img/form-new-avec-*`, `img/form-new-sans-*`, `img/form-switch-*`, `img/card-*`, `img/list-*`.

## 2. The calculation

The engine is **not touched**. The month's payroll context for a « sans contrat » month sets the existing switch
`ApplyLegalDeductions = false` (the same one the IRG/CNAS setting uses since 1.44.0) for that employee only, and the
payslip freezes `WithoutContract = 1`. So: no employee CNAS, no employer CNAS, no IRG; pay = salary + what he earned −
his own deductions; attendance, absences, overtime, rest days, leave, advances and loans go through the same code as
for everyone.

## 3. Where he appears — the table

| Document / figure | Kind | Before 1.63.0 | 1.63.0 (default) | Setting |
|---|---|---|---|---|
| CNAS DAC (monthly/quarterly) | official | in | **OUT** (effectif, assiette, cotisations without him) | none — always out |
| CNAS DAS (annual) | official | in | **OUT** | none — always out |
| CNAS readiness check | feeds CNAS | in | **OUT** | none — always out |
| CNAS movements: his hire / exit while « sans contrat » | official | in | **OUT** | none — always out |
| CNAS movements: his move to « avec contrat » | official | — | **IN as an entrée**, dated the 1st of that month | « Entrée CNAS au passage avec contrat » (oui) |
| ATS / DRT | official | in | **OUT** for his « sans contrat » months | none — always out |
| IRG & cotisations totals of the month (G50 paper) | feeds official | in | **OUT**, one line names how many are left out | none — always out |
| DAS / DAC CACOBATPH | official | in | **OUT** | none — always out |
| Livre de paie (month, year, Excel) | owner | in | **OUT**, totals of the others, still reconciled, one line names how many | « Livre de paie » (non) |
| Registre du personnel | owner | in | **OUT** | « Registre du personnel » (non) |
| Attestation de salaire | owner | in | **refused** for him (bilingual message) | « Attestation de salaire » (non) |
| Attestation / certificat de travail | owner | in | **never issued** for him | « Attestation et certificat de travail » (non) |
| Contract record + contract PDF at hiring | owner | created | **not created** for a « sans contrat » hire; the monthly run still pays him | « Contrat à l'embauche » (non) |
| Payment lists (bank / CCP / cash / cheque) | owner | in | **IN** | « Listes de paiement » (oui) |
| Solde de tout compte | owner | official form | **IN, printed on the simple pay sheet** (same amounts and split as the official paper) | « Solde de tout compte » (oui) |
| Employee Excel export | owner | in | **IN** with a last column « Avec ou sans contrat » | « Export Excel des employés » (oui) |
| His payslip | — | payslip | **pay sheet** « Relevé de paie », FR/AR, signature lines | — |
| Attendance, advances, loans, dashboard, internal reports, his file | internal | in | in | — |
| New report « Employés sans contrat : paie du mois » | internal | — | his pay + company total split avec / sans | — |

Every « Setting » is a box on **Paramètres → Employés sans contrat** (`img/settings-fr.png`, `img/settings-ar.png`), one
line per document with one sentence saying what it does; administrators change them; every change goes to the audit
journal. Where he is OUT, totals are computed **without** his payslip (not a zero row). Exclusion of month papers reads
the flag frozen on each payslip, so a closed month's declaration never changes. Whole months only (owner's decision).
Not asked, so not built: a move from « avec » to « sans contrat » is **not** declared as a CNAS sortie.

Proofs: `WithoutContractSettingsTests` (7 tests: defaults, each document both ways, CNAS entry in June dated 01/06,
export column + re-import, a hire with no contract record still paid, the solde sheet = official amounts).

## 4. What he gets

- The pay sheet (`img/paysheet-fr.png`, `img/paysheet-ar.png`): name, matricule, function, period, days worked;
  « Ce qu'il a gagné » line by line; « Ses retenues » line by line (absence with its days, advance with its
  instalment); « NET À PAYER »; one note line; « Signature de l'employeur » and « Signature de l'employé (reçu) ».
- The new report (`img/report-fr.png`): one row per « sans contrat » employee of the month (brut, retenues, net), then
  TOTAL sans contrat · TOTAL avec contrat · TOTAL entreprise.

## 5. Changing it later

- The change applies from a month the user picks; the list starts at the month after his last paid month.
- A paid month is refused: « Le mois 05/2025 est déjà payé pour cet employé : choisissez un mois après 05/2025. »
- Proof (UI test `Release163WithoutContractTests`): month paid sans contrat → switch to avec contrat from the next
  month → reprint of the closed month **byte-identical** (323 753 bytes, French and Arabic); the next month has
  CNAS 4 500,00 and IRG 4 585,00 on 50 000,00.

## 6. Proofs with figures (`WithoutContractTests`, temp databases)

1. Same salary 50 000,00, side by side —
   avec contrat: CNAS salarié 4 500,00 · CNAS employeur 13 000,00 · IRG 4 585,00 · net 40 915,00;
   sans contrat: CNAS 0,00 · CNAS employeur 0,00 · IRG 0,00 · net 50 000,00.
2. Sans contrat with an advance of 10 000,00 and two absences — the absences take 3 571,43 off the base salary,
   exactly as for his colleague with a contract (same gross 46 428,57); advance withheld 10 000,00; net 36 428,57 =
   gross − advance; loan ledger: granted 10 000,00 = withheld on payslips 10 000,00 + remaining 0,00.
3. A month with 2 avec (50 000 + 62 000) and 2 sans (50 000 + 41 000) — DAC: effectif 2, assiette 112 000,00,
   CNAS salarié 10 080,00, employeur 29 120,00; DAS lists the 2 only; movements and readiness the 2 only; IRG totals
   12 118,40 on brut 112 000,00 and still reconciled with the DAC; CACOBATPH DAS 2 rows + total.
4. Switch from a month — May (paid sans contrat) refused; switch from June accepted; May's payslip (every field and
   every line) and May's DAC unchanged; June taxed exactly like the colleague (CNAS 4 500,00, IRG 4 585,00, net
   40 915,00); card shows both periods.
5. The 22 reference payslips — see FINAL-CHECKS.md.
