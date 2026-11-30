# OptiPaie PRO: sections and the Algerian reality check (customer's point of view)

**Date:** 2026-11-30. **Build:** 1.45.3 (commit e74f062).

## How this was checked

The real services and view-models were run on a **temporary** database, never the live one. The live database is refused from a test host, and that refusal was checked at the start of the run.

- **Demo data:** the database was loaded with the program's own demo company, "SARL Atlas Industrie": 20 employees, 20 contracts, 3 loans, 6 assets, 3 training sessions and 4 evaluation periods.
- **Payroll:** run with the real batch for October 2026.
- **Actions run:** contracts terminated and renewed, a candidate hired, a payslip corrected, every report built, and every printable document generated.
- **Reading the PDFs:** each PDF's text was extracted with PdfPig, and three were also looked at as images.

**Harness:** `tests/OptiPaie.UiTests/CustomerSectionsAuditHarness.cs`, marked [Explicit]. It lives in the audit worktree only, and nothing under `src/` was changed.

**Raw output:** `_work/sections-audit-log.txt`.

**Trial switch.** On an empty database the trial is not started, so the program treats itself as "not usable". In that state the batch payroll silently ignores attendance and loans. In run 1 it paid all 20 people a full month, with no absence deduction and no loan line. The figures below come from run 2, where the local trial was started in the temp database (environment variable `AUDIT_TRIAL=1`). A real customer with a licence or trial gets the run-2 behaviour.

Run 2, October 2026, 20 payslips:

| Total | Amount (DA) |
|---|---|
| Gross pay (brut) | 1,124,903.22 |
| Employee CNAS | 101,241.28 |
| Employer CNAS | 292,474.84 |
| IRG | 123,733.95 |
| Net | 869,927.99 |

Payslip lines used across all 20 payslips: "Salaire de base" ×20 and "Remboursement prêt" ×2. The demo has no bonus (prime) on anyone.

---

## PART 1: sections

### 1. La paie (payroll)

**a. What it does.** It computes one employee's payslip, or the whole company in one batch.

- **Calculation:** base salary, prorated by attendance, plus the elements you add by hand, minus CNAS 9 %, IRG on the scale with the abatement, loan instalments and other deductions.
- **Before the run:** a review table (days due, worked, absent, deduction amount).
- **Sanity checks:** a payslip below the SNMG is blocked unless you confirm.
- **Saving and printing:** the payslip is saved and frozen, and can be printed as a PDF in French or Arabic, or as one PDF for the whole batch.
- **Verified:** 20 out of 20 generated, and the batch PDF holds all 20 (577 KB).

**b. What it does not do.**
- **No payroll journal:** no livre de paie / journal de paie, and no monthly recap of all employees with every column.
- **No payment lists:** no bank-transfer list or file (ordre de virement), and no list of employees paid in cash.
- **No monthly IRG statement** to pay the tax office (G50).
- **No annual salary statement** for the tax office (the annual relevé des salaires that lists each employee's yearly pay).
- **No automatic seniority bonus (IEP):** the years and rate must be typed in.
- **Overtime and night work are not priced** (see Part 2). The "majoration heures sup 50 %" setting exists but nothing reads it: it is dead.
- **No ceilings on exempt allowances**, and no zone allowance in the catalog.
- **A leaver is paid a full month.** An employee who leaves on the 15th was paid in full: 30 of 30 days, 90,000 DA gross.
- **Hidden absence deduction.** The payslip folds it into the "Salaire de base" line: it shows 56,129.03 instead of 60,000, with no line saying 2 days of absence. Days worked are not printed either.

**c. Calculates?** Yes: this is the one section that really calculates.

**d. Connections, verified.**
- **Attendance:** 2 absent days cost one employee 3,870.97 DA (a 31-day basis).
- **Loans:** 2 instalment lines appeared and were recorded as repaid.
- **Employee base salary:** a contract renewal raised it from 39,000 to 41,000.
- **CNAS DAC and DAS:** both are built from the saved payslips.
- **ATS form:** the payslip figures go onto it (October: 29 days, 56,129.03, 5,051.61).

Leave affects payroll only through attendance. Not connected: evaluation, training, and the dashboard's "masse salariale", which does not read payroll at all.

**e. Reports.** The payslip PDF (one employee, or the whole batch in one file). Nothing that totals the month.

**f. Printing.**
- **Header:** the payslip shows the company name, address and "N° Adhérent CNAS". It does **not** show NIF, NIS or RC.
- **Employee block:** period, employee number, NSS, function, category, hire date, family status and account number.
- **Signature:** there is a "Cachet et signature de l'employeur" box.
- **Arabic:** an Arabic version exists, but it is mostly the French layout with the Arabic names and labels added.
- **Missing:** the leave balance, the payment method, employer charges and the year-to-date totals.

It is usable as a basic payslip. Lacking the payroll journal is the bigger legal and practical gap.

**h. Score: 5/10.** The core calculation works and is tied to attendance, loans and CNAS. But each month the customer must still build the payroll journal, the IRG/G50 figures and the bank list outside the program. Overtime has to be priced by hand, and the leaver's last month is wrong.

### 2. Les acomptes et prêts (advances and loans)

**a. What it does.** It records loans and advances: principal, monthly instalment and start month. The instalment is deducted automatically in payroll, and you can add or remove manual repayments. It tracks how much is still owed and flags late loans; in the demo, 1 loan was late by 1 instalment (10,000 DA). Loans can be suspended, resumed or cancelled.

**b. What it does not do.**
- No signed loan agreement or acknowledgment of debt (reconnaissance de dette).
- No check that deductions stay under the legal share of pay that can be withheld. I could not verify any cap.
- No settlement of the remaining balance when someone leaves: it is not linked to an exit.
- Salary advances in the catalog ("Acompte", "Avance") are manual lines, not linked to this register.

**c. Calculates?** Yes: remaining balance, instalments left, late detection.

**d. Connections.** Payroll (verified: 2 lines on payslips, recorded as repaid) and the dashboard: 3 active loans, 130,000 DA outstanding after payroll.

**e. Reports.**
- "État des prêts et avances" PDF: 1 page, 3 loans, totals of 350,000 lent and 210,000 recovered.
- The "Encours des prêts" report: 3 rows, PDF and CSV.

**f. Printing.** Internal registers only: no NIF and no signature.

**h. Score: 6/10.** It works and is connected to payroll. It is missing the agreement document and the link to an employee's exit.

### 3. Les contrats (contracts)

**a. What it does.**
- **Records** each contract: CDI, CDD, apprenticeship, internship or other; status; dates; salary; trial period in days.
- **Lists** contracts that expire soon: 1 within 30 days, 3 within 90.
- **Renews:** creates a new contract and updates the employee's salary.
- **Terminates:** deactivates the employee and sets the exit date (verified). It also shows a message box listing equipment still held.
- **Prints** a contract PDF.

**b. What it does not do.**
- No reason for using a CDD: Algerian law only allows a CDD for listed cases, and the contract does not state which one applies.
- No contract amendment (avenant) document.
- No alert when a trial period ends, and no letter confirming or ending it.
- No notice letter, dismissal decision, or termination letter.
- No final settlement (solde de tout compte): the dialog titled "Solde de tout compte" is only an equipment-return message.
- No collective-agreement reference, no working hours, no place of work.
- No Arabic version.

**c. Calculates?** Only dates (days until expiry). Otherwise it stores.

**d. Connections, verified.**
- **Employee:** status, exit date and salary are written back to the employee record.
- **Equipment:** the equipment-return check runs at termination.
- **Recruitment:** a hire creates a draft contract.
- **Dashboard:** counts active contracts and those expiring.

**e. Reports.** The contract PDF only. There is no contract register report; the reports screen has no "contracts" entry.

**f. Printing.**
- **Text:** 5 articles: nature, function, dates, trial period (printed only if more than 0), salary.
- **Signatures:** employer and employee signature lines, plus "Fait le <date>". There is no "Fait à" (place).
- **Missing identifiers:** no NIF or RC, and no name of the employer's representative. The company record has a "ManagerName" field, but the contract does not use it.
- **Language:** French only.

It is too thin to stand as the signed contract for a labour inspection, and it would need rewriting by hand.

**h. Score: 4/10.** Contracts are stored, but the papers that matter (CDD reason, amendment, end-of-contract documents, final settlement) are absent.

### 4. Le recrutement (recruitment)

**a. What it does.** Job openings and candidates, which move through the stages Applied, Screening, Interview, Offer. A candidate can be rejected or withdraw. Interviews and CV attachments can be logged. "Hire" creates the employee and a draft contract.

**b. What it does not do.**
- No declaration of the job offer to ANEM (the national employment agency): Algerian employers must notify ANEM of their openings.
- No offer letter or promise of employment, and no interview summary.
- No cost-per-hire or time-to-hire figures.

**c. Calculates?** Counts only.

**d. Connections, verified.** Hiring one candidate took employees from 20 to 21 and contracts from 21 to 22. The opening was marked filled, and the dashboard shows 0 open openings and 1 candidate.

The hired person has no NSS, so the CNAS readiness check then reports "1 employee with issues".

**e. Reports.** "Entonnoir de recrutement" (1 row: post, status, positions, candidates, hired), as PDF or CSV. Nothing else.

**f. Printing.** Nothing legally relevant.

**h. Score: 5/10.** The hire-to-employee link works. It produces no papers and has no ANEM step.

### 5. Les documents et attestations (documents and certificates)

**a. What it does.**
- **Certificate screen:** work attestation (attestation de travail), certificate of employment (certificat de travail), salary attestation (attestation de salaire), or a free-text document, each with an automatic reference (ATT-2026-0003, CERT-…, SAL-…).
- **Attestations screen:** the official CNAS ATS (AS.08) and DRT (AS.9) forms, printed as values placed onto the pre-printed paper form. It includes a calibration sheet for the printer.
- **ATS from payroll:** the ATS pay table is filled from the saved payslips (verified: October 29 days, 56,129.03 DA, 5,051.61 DA).
- **Leave screen:** a leave decision, a leave-balance attestation and the leave payout (reliquat) PDF.

**b. What it does not do.**
- **Salary attestation shows base pay only.** It shows "Salaire mensuel de base : 60 000,00 DA" (base salary and seniority), not gross or net pay, and not the last 3 or 12 months from payroll, which banks and administrations usually ask for.
- **Certificate of employment shows one job.** It lists only the current function, not each post held with its dates.
- **Missing documents:** no final-settlement receipt (reçu pour solde de tout compte) and no exit document pack.
- **No work-accident declaration form.**

**c. Calculates?** Seniority (9 years 8 months in the test), and the ATS figures from payslips. The salary attestation does not use payroll.

**d. Connections.** It reads the employee and company records, and the payslips for the ATS. It is not triggered when a contract ends.

**e. Reports.** Every certificate prints as a PDF; the ATS and DRT print as PDFs (997 KB and 1.65 MB). There is no register of issued certificates as a report.

**f. Printing.**
- **Strong points:** the certificates are bilingual French/Arabic, with RC, NIF and the CNAS number in the letterhead.
- **NIS and article number:** missing from the letterhead.
- **Signature on a blank page (defect).** On the certificat de travail and the attestation de salaire, the "La Direction / الإدارة" signature line falls alone onto a blank **page 2** (checked visually). The signer must sign a separate sheet, which weakens the document.
- **Place line.** "Fait à" printed "Fait à Zone industrielle" (the first part of the address) because the company's City field was empty in the demo.
- **ATS/DRT:** the official forms, so usable once the printer is calibrated.

**h. Score: 6/10.** The CNAS forms and the bilingual layout are real strengths. The page-2 signature defect and the base-pay-only salary attestation are what a customer will notice first.

### 6. Les déclarations (CNAS DAC/DAS, IRG/G50)

**a. What it does.**
- **Readiness check:** the employer number and each employee's NSS.
- **Monthly DAC (declaration of contribution base):** built from the payslips. It gives the headcount, the contribution base and the employee/employer split, to be **copied by hand** onto the CNAS portal. It also lists the month's hires and leavers.
- **Annual DAS (declaration of salaries):** builds the two CNAS files (header + detail, 20 lines, structure check passed).
- **Optional CACOBATPH reports** for construction companies (DAS and DAC CACOBATPH).

**b. What it does not do.**
- **No IRG or G50 anything:** no monthly IRG-on-salaries total to pay, no G50 form, no annual tax-office salary statement. No such type exists in the program (searched all assemblies: NONE).
- **No CNAS payment slip** and no record of payment.
- **DAS export fails with dashes in the employer number.** With the demo's number written as "091-024-5789", the readiness check and export validation both say OK, but the file writer then refuses: "« 091-024-5789 » dépasse 10 caractères". The customer gets an encoding error at the last step. With "0910245789" the files were produced. The demo data itself uses dashes.
- **Two employer rates on one page.** The DAC prints "Cotisation patronale (26 %)" = 293,732.90 DA, and lower down an "official breakdown – à confirmer" adding up to 25.5 % = 288,084.19 DA. A customer cannot tell which figure to pay.

**c. Calculates?** Yes for CNAS: base and contributions, from the frozen payslips.

**d. Connections.** Payroll (verified: after a payslip correction the DAC base moved from 1,124,903.22 to 1,129,741.93) and the employee records (NSS).

**e. Reports.** The DAC PDF (1 page); the two DAS text files; the CACOBATPH DAS/DAC when that option is on.

**f. Printing.** The DAC PDF shows the company name, the CNAS employer number and the period. It has no NIF, NIS or RC and no signature, and is French only. It is a worksheet to copy onto the portal, not a document you file.

**h. Score: 4/10.** CNAS is half-handled. IRG, which the company pays every month, is not handled at all. The DAS file fails on a common way of writing the employer number, and the two employer rates confuse.

### 7. L'évaluation (performance reviews)

**a. What it does.** Evaluation templates with weighted criteria (5 templates), periods (4 in the demo; 3 closed with 20 evaluations each, 1 open). It also has a log of good and bad behaviour (17 entries), and reminders (14 pending). Scores sort people into bands; the screen picks a best employee (KADDOUR, 80.6) and shows trends and recommendations, such as "Perf_Reco_Promotion".

**b. What it does not do.**
- No link to pay: a productivity bonus (prime de rendement) is not fed from the score.
- No signed evaluation interview form.
- No link to the training plan.

**c. Calculates?** Yes: weighted scores, bands, averages (company 72.9), trend, best employee.

**d. Connections.** Employee profile and dossier only. It is an island as far as pay and training are concerned.

**e. Reports.** Evaluation PDF and CSV exports from the reports tab of the evaluation screen. The employee dossier PDF also includes the review history.

**f. Printing.** Internal documents. There is no form to sign.

**h. Score: 5/10.** The most detailed screen in the program, and the least important to an Algerian SME. It does not touch pay.

### 8. La formation (training)

**a. What it does.** Training sessions with a title, field, provider, dates, cost and status. Participants can be enrolled, each with a result and a certificate reference. Demo: 3 sessions, budget 360,000 DA, 1 upcoming.

**b. What it does not do.**
- **No training tax check:** Algerian employers owe a training tax and an apprenticeship tax, each a percentage of payroll, unless they spend that amount on training. The program does not compare spending with the obligation.
- No annual training plan or training review.
- No apprentice follow-up.
- No attendance sheet or certificate for a session.

**c. Calculates?** Sums only: participants, completed, total cost.

**d. Connections.** Employee profile and dossier, and the dashboard (1 upcoming). There is no link to payroll costs or to evaluation.

**e. Reports.** The "Conformité formation" report (3 rows: session, field, status, participants, passed, cost), as PDF or CSV.

**f. Printing.** Only that list.

**h. Score: 3/10.** It is a list of sessions and does not cover the training-tax obligation that matters.

### 9. Le matériel (equipment)

**a. What it does.** An inventory of equipment (6 items, 6,482,000 DA), assigned to an employee or shared. You can return items, send them for repair, retire them, and see the history. When a contract ends it warns about items still held.

**b. What it does not do.**
- No handover receipt (décharge) for the employee to sign.
- No depreciation.
- No return receipt at exit.

**c. Calculates?** Totals only.

**d. Connections.** Contract termination (the warning; verified that it ran and found 0 items for that person), the employee profile, and the dashboard (5 assigned).

**e. Reports.** The "Inventaire du matériel" report (6 rows), as PDF or CSV.

**f. Printing.** No signable document.

**h. Score: 5/10.** Fine for tracking. The missing handover receipt is the one paper a company wants.

### 10. L'archive (archive)

**a. What it does.**
- **Find and reprint:** searches past payroll runs by month and reprints any payslip, rebuilt from the frozen figures.
- **Fix:** corrects a payslip (verified: the old one is marked "Superseded", the new one is "Active", net goes from 65,560.56 to 68,663.29, and one history row is kept), or cancels and restores one.

**b. What it does not do.**
- **No stored PDFs.** The archive record for a payslip was empty (null), so every reprint is regenerated.
- **No yearly totals:** no employee's annual pay summary and no company's annual payroll book.
- **No corrective declaration.** Corrections replace the payslip in its own month; nothing notes that a DAC already filed must be redone.
- **Most payslips leave no trace in the journal.** Of a normal batch run of 20, only the forced, below-SNMG payslips are journaled.

**c. Calculates?** It recalculates when you correct a payslip.

**d. Connections.** Payroll and the CNAS declarations. Loan repayments are reversed when a payslip is cancelled (according to the code; I did not run that path).

**e. Reports.** Reprinted payslips only.

**f. Printing.** As in La paie.

**h. Score: 5/10.** Correcting payslips works. An archive without a yearly payroll book or yearly totals per employee is not what an accountant means by "archive".

### 11. Le tableau de bord et les rapports (dashboard and reports)

**a. What it does.**
- **Dashboard:** headcount, average age, turnover, breakdowns by contract, category, gender, age, seniority and department (each can be opened to the list of names), loans, openings, equipment, training, leave waiting for approval, and a "masse salariale" with a 6-month trend.
- **Reports screen:** 8 reports (Effectif, Mouvements, Présence, Passif de congés, Prêts, Formation, Matériel, Recrutement), plus 2 for CACOBATPH, each exportable as PDF or CSV.

**b. What it does not do.**
- **No money reports at all.** None of the 8 reports covers payroll money: no payroll journal, no CNAS by employee, no IRG statement, no net-to-pay list, no employer cost, no annual totals, no comparison with last month.
- **"Masse salariale" does not come from payroll.** It is the sum of the base salaries of the people active today. For October it showed 1,125,000 DA, while the October payroll actually issued 1,124,903.22 gross; in the run without attendance it issued 1,183,000. It ignores bonuses, absences and employer charges.

**c. Calculates?** Counts and ratios, yes. Money, no.

**d. Connections.** It reads every module, but not the payslips.

**e. Reports.** 8 reports, PDF and CSV (one page each in the demo), plus 2 CACOBATPH reports.

**f. Printing.** The report PDFs carry the title, company name and page number. They have no identifiers and no signature, and are French only.

**h. Score: 3/10.** This is exactly where "sections have no reports" comes from: the reports cover HR lists, not the money the customer pays every month.

### 12. Les employés (employees)

**a. What it does.** The employee file: names in French and Arabic, NSS, ID number, birth date, hire and exit dates, category, department, function, contract type, family status, dependants, base salary, payment method, bank account (RIB), and the work days of the week. Import and export as Excel or CSV (export: 11 KB for 20 employees; the import template has 22 columns, bilingual headers). There is a 360° profile and a "dossier employé" PDF (2 pages).

**b. What it does not do.**
- **No editable employee number:** the "Matricule" printed is the database number ("0014").
- **No nationality and no qualification grade:** a staff register needs nationality.
- **No document scans** (ID card, diplomas).
- **The payment method is stored but never used:** not on the payslip, not in any list.
- **No legally formatted staff register** (see Part 2).

**c. Calculates?** Age and seniority.

**d. Connections.** Every module reads it. Contracts write back to it (status, exit date, salary), and a hire creates it.

**e. Reports.** The employee export (Excel/CSV), the dossier PDF, and the Effectif and Mouvements reports.

**f. Printing.** The dossier is an internal document.

**h. Score: 6/10.** A solid record with import and export. It is missing the staff register and the employee number.

### 13. Les sociétés (companies)

**a. What it does.** The company record: names in French and Arabic, legal form, address in French and Arabic, NIF, NIS, RC, article number, CNAS employer number, bank, logo, departments and the CACOBATPH option. Several companies can be kept in one install with strict separation (verified: a 2nd company sees 0 employees and a payroll total of 0), depending on the licence.

**b. What it does not do.**
- **No establishments or sites under one company.** No such field exists, so a company with several sites cannot split its declarations or reports by site.
- **The employer number accepts formats the DAS file refuses:** "091-024-5789" was stored without complaint.

**c. Calculates?** No.

**d. Connections.** Everything is scoped by company. The identifiers are printed on the certificates; the CNAS number on the payslip and the DAC.

**e. Reports.** NONE.

**f. Printing.** Not applicable.

**h. Score: 6/10.** The right identifiers are captured. There are no establishments.

### 14. Les utilisateurs et rôles (users and roles)

**a. What it does.** Local user accounts with 5 roles: Admin, HR (RH), Payroll (Paie), Accountant (Comptable), Read-only (Lecture). Passwords are hashed and attempts are throttled. Each role sees a fixed set of screens (verified table below). Salary figures are hidden from Read-only. An activity journal records who did what.

Verified screen access:

| Role | Screens it can open |
|---|---|
| Admin | All 18 |
| HR | All except companies, CNAS and settings |
| Payroll | No companies, recruitment, evaluation, training, equipment or settings |
| Accountant | No companies, recruitment, evaluation or settings |
| Read-only | No companies, payroll, CNAS or settings; salaries hidden |

**b. What it does not do.**
- **Login is OFF by default** (verified: "login enabled False" on a new database). Until someone turns it on, anyone at the PC sees every salary.
- **Fixed rights:** the 18 permissions cannot be adjusted per role or per user.
- **No limit by company or department.**
- **Gaps in the journal:** a normal batch of 20 payslips leaves no journal entry. Only 2 company entries were recorded during the whole test: one contract terminated, one payslip corrected.

**c. Calculates?** No.

**d. Connections.** It gates every screen and service.

**e. Reports.** NONE. The journal can be viewed on screen; I found no export.

**f. Printing.** Not applicable.

**h. Score: 5/10.** The basics are there. Login being off by default, and payroll runs not being journaled, are the gaps.

### 15. Les paramètres (settings)

**a. What it does.**
- **Settings screen:** language, a switch for legal deductions (IRG/CNAS on or off), display of the CNAS rate, backup and restore, demo removal, licence and updates.
- **Other windows** reached from Paie, Congés and Présence: the pay-element catalog (14 elements, editable), leave types (12), the work calendar and its proration basis, public holidays, attendance settings.

**b. What it does not do.**
- **The SNMG (24,000), the IRG scale and the CNAS rates cannot be changed** in the program; customers depend on an update when the law changes.
- **Overtime rates are not used:** there is one "majoration 50 %" setting, and payroll never reads it.
- **Exemption ceilings are not used:** the catalog accepts them but payroll ignores them (verified, Part 2).
- **No templates** for the wording of contracts or certificates.

**c. Calculates?** No.

**d. Connections.** It feeds payroll (rates, catalog, legal deductions switch), leave and attendance.

**e. Reports.** NONE.

**f. Printing.** Not applicable.

**h. Score: 4/10.** Two of the settings a payroll user cares about most (ceilings, overtime rate) can be changed or saved but have no effect, and the legal rates cannot be updated by the customer.

---

## PART 2: Algerian reality check

| Item | Verdict | Evidence (what was run and what it produced) |
|---|---|---|
| Final settlement (solde de tout compte) at exit | **NOT HANDLED** | Employee terminated effective 15/11/2026 → her November payslip previews as **30/30 days, gross 90,000, net 67,430**: the exit date is ignored. The leave payout is computed separately (27.5 days = 82,500 DA, own PDF titled "Reliquat de congé (solde de tout compte)") but is **not** put on the payslip. There is no notice-period pay, no final-settlement receipt, and no grouping of last salary + leave payout + loan balance. The contract screen's "Solde de tout compte" window only lists equipment to return. The 27.5 days = 11 months × 2.5 suggests a calendar-year count; the legal leave year runs 1 July to 30 June (to confirm by the leave auditor). |
| Staff register (registre du personnel) | **NOT HANDLED** | The closest thing is the "Effectif" report: active employees only (20 rows), columns N°, Employé, Département, Poste, Contrat, Embauche, Salaire. It has no birth date or place, no nationality, no exit date, leavers drop off, and nothing for numbered, initialled pages. "Mouvements" gives monthly counts only. |
| Certificat de travail; attestation de salaire | **PARTIAL** | Both print bilingual, with RC, NIF and CNAS (refs CERT-2026-0004 and SAL-2026-0005). But the signature block lands alone on a blank page 2 for both (seen visually). The salary attestation shows base salary only (60,000), nothing from payroll. The certificate lists only the current function. |
| CDD and CDI with trial period | **PARTIAL** | Both types are stored (demo: 16 CDI, 4 CDD). The trial period is stored in days (1 contract has 90) and printed as Article 4 when above 0. There is no trial-end alert, no confirmation or termination letter, no CDD reason, and renewals are forced to 0 trial days. CDD expiry alerts work (1 within 30 days). |
| Overtime at legal rates, nights, holidays | **NOT HANDLED** (calculation) | The "Heures Supplémentaires" element with quantity 10 and no unit price added **0 DA**; with Rate=150 it was still **0**. Same for "Prime de Nuit". The user must work out hourly rate × 1.5 or 1.75 and type the unit price. The "majoration 50 %" setting is not read anywhere. Attendance overtime hours (0 in the demo) are not carried into payroll. The leave/attendance/overtime auditor goes deeper. |
| Meal (panier), transport and zone allowances and their ceilings | **NOT HANDLED** | Panier and transport are set as **neither CNAS nor IRG**. Adding panier 22×1500 = 33,000 and transport 40,000 raised gross from 38,000 to 71,000 and 78,000, but **taxable income stayed 34,580 and IRG stayed 1,914.27**. Setting ExemptionCeiling = 5,000 on panier and re-running: **no change ("ceiling enforced: False")**. The engine has no reference to ExemptionCeiling (searched): the known defect is still present. The program's own exposure check flags these 2 elements as exempt. Common Algerian practice treats them as non-contributory **but IRG-taxable**; accountant to confirm. There is no zone allowance in the 14-element catalog. |
| Annual bonus / 13th month | **PARTIAL** | No 13th-month or annual-bonus element. The user can create one with "Annual" frequency, and IRG spreading over 12 months exists in the engine ("Prime exceptionnelle" and "Rappel" are one-off). Nothing calculates it from the year's salaries or by presence. |
| Sick leave, effect on CNAS and payslip | **PARTIAL** | Leave type "Congé de maladie" is marked as paid by CNAS. By default the salary is **kept** (no deduction); with the "strict CNAS" option the days become absences and are deducted. There is no daily-allowance line, no recovery of CNAS payments, and no adjustment to the contribution base. The ATS form (needed for the CNAS claim) is produced with the pay figures from payroll. |
| Work accident (accident de travail) | **PARTIAL** | No work-accident leave type and no work-accident declaration form for the CNAS. The ATS has a work-stoppage section (covers work accident in principle) and the DRT exists, so the two follow-up forms can be printed. |
| SNMG as a floor | **PARTIAL** (warning, not floor) | Base 12,000 for a full month → warning "inférieure au SNMG (24 000 DA)", and saving **without confirming was refused**. The single-payslip screen lets you confirm and save anyway (the forced save is journaled). Nothing raises the pay to the SNMG. The SNMG value cannot be edited by the customer. |
| Employer charges and true cost of an employee | **NOT HANDLED** (for the customer) | Employer CNAS is calculated and stored on every payslip (292,474.84 DA in total for October). It is shown **nowhere per employee**: not on the payslip, profile, dashboard or any report. It appears only as a company total in the DAC PDF, and there with two conflicting rates (26 % vs 25.5 %). The dashboard's "masse salariale" is base salaries only. |
| Corrections to a payslip already issued (back pay, rappel) | **PARTIAL** | Correcting a payslip works (new #21 replaces #20, history kept, DAC base updated from 1,124,903.22 to 1,129,741.93). There is **no back-pay calculation**: no "rappel" line generated in a later month, no difference computed over several months, and no warning that a DAC already filed must be corrected. A manual "Rappel" element exists in the catalog. |
| Employee paid partly in cash | **NOT HANDLED** | One payment method per employee (transfer, cash or cheque); no split. The method is not printed on the payslip and is used by no list. There is no cash list and no bank-transfer list. |
| Several sites (establishments) under one company | **NOT HANDLED** | The company record has no establishment or site field (checked). The only options are departments (no separate employer number or reporting) or separate companies (separate everything). |

### What an Algerian company does every month that this program cannot do

1. **Pay overtime and night work without a calculator.** Quantity alone gives 0 DA; the user must compute the hourly rate × 150 % or 175 % and type it in.
2. **Print the payroll journal (livre de paie / journal de paie)** for the month: every employee, every column, with totals. It does not exist.
3. **Work out and pay IRG on salaries (G50).** There is no total of IRG withheld per month and no G50 form. The 123,733.95 DA of October IRG has to be added up outside the program.
4. **Produce the bank-transfer order and the cash pay list.** Neither the bank list nor the cash list exists, and the payment method stored on each employee is never used.
5. **File the DAC without retyping.** It must be copied by hand onto the CNAS portal, and the PDF shows two different employer amounts (293,732.90 vs 288,084.19).
6. **Pay a leaver correctly.** The exit date is ignored (full month paid), and the leave payout and loan balance are not put on the last payslip. There is no settlement receipt.
7. **Know what each employee really costs** (gross + employer charges): not shown anywhere.
8. **Apply the allowance ceilings (panier, transport).** They are fully exempt from CNAS and IRG at any amount; a ceiling typed into the catalog changes nothing.
9. **Pay a back-pay difference (rappel)** in the current month for an error made months ago, with the right CNAS and IRG: only a manual line, or replacing the old payslip.
10. **Keep the staff register (registre du personnel) up to date** with hires and leavers in the legal form.
11. **Give an employee a salary attestation** with the actual recent pay instead of the base salary, signed on the same page.
12. **Keep the payroll in the activity journal.** A normal monthly batch run leaves no trace in the journal.

### What I could not verify

- Whether the Algerian rules I state (IRG on panier/transport, the leave reference year, ANEM notification, training-tax rates, the CDD reasons, the "official" employer split of 25.5 % vs 26 %) apply exactly to each customer: an accountant should confirm them. I did not check them against legal texts in this run.
- The cap on loan deductions, and the loan reversal when a payslip is cancelled: read in the code, not run.
- Whether the Arabic parts of the loan and report PDFs render correctly: the text extraction showed unreadable glyphs there, and I did not look at those pages as images.
- Screen usability (question g): covered by another auditor.
