# Batch three — the leave section calculates and pays

Local commits only, not published. Engine formulas untouched. One additive migration (0047: two new tables, no existing table altered). No saved payslip recalculated, no row deleted or rewritten.

## What changed

**A1 — the balance is calculated.** 2,5 days per completed month from the hire date (rate and cap in Congés → Paramètres, 2,5 / 30 by default). Art. 44: a first month with 15 working days or fewer earns nothing. Southern wilayas: extra days per year (company setting, 0 by default; per-employee value on the opening-balance screen), accrued pro rata of the months. Every screen also shows « Acquis à ce jour » (the completed months), not only the year's right.

**A2 — opening balances.** Congés → Soldes → « Soldes d'ouverture »: one date (last day of the previous month by default), one value per employee, Tab to the next line, « Enregistrer ». Saved in one transaction; the program accrues on top from the next day. A refused row names the employee and the reason in French and Arabic, and nothing is written.

**A3 — reliquat.** Unused days are carried into the next year. The cap is a company setting: 30 days by default (one year's right). Nothing is carried from years before the company recorded annual leave or an opening balance in the program, so no reliquat is invented.

**A4 — one number everywhere.** The card, the « Soldes » tab, the reports and the attestation all read one calculation (`LeaveService.GetBalanceAsOf`). The card now follows the employee chosen in the filter, so someone with no request shows the real figure instead of « Disponible 0 ».

**A5 — leave reaches the payslip.** Each new payslip freezes the month's leave: type, days, who pays and the amount withheld. A « Congés et absences du mois » block prints it. These are display rows only and never enter a figure.
- **Paid leave:** the salary is kept, and the block says « Payé par l'employeur ».
- **Unpaid leave:** the days are withheld, the block says why, and the amount is shown.
- **Sick and maternity leave:** paid by the CNAS. They are counted in calendar days, like the medical certificate.
  - Who pays is set per leave type, in Types de congés.
  - Companies created from this version apply the CNAS rule: the employer withholds the days and the block shows « À la charge de la CNAS » with the amount withheld.
  - Existing companies keep paying the salary until they tick the option; the block then shows « Salaire maintenu par l'employeur ».
  - Every label shows who ACTUALLY paid: an approved request reads it from what its approval wrote into attendance (salary withheld = CNAS, salary kept = employer); a request not yet approved follows the company's rule in force. An existing record is never relabelled « CNAS » when the employer kept paying, even if the company later switches the rule on.
- **Récupération:** one company choice. Rest-day and holiday work is either « payé sur la fiche » (the default, batch one) or « compensé par des jours de récupération ».
  - In récupération mode, those hours are not paid. The payslip records the days earned, and récupération requests are allowed only up to that credit.
  - In paid mode, a récupération request is refused with the employee's name and the reason. The same hours can never be both paid and given back as rest.

**A6 — reports, in French and Arabic, as PDF and Excel.**
- Balances of every employee at any date (« Soldes » tab).
- Leave taken over a period, by employee and by department (« Congés pris » tab).
- Attestation de solde de congé for one employee, rebuilt so the Arabic page reads right to left.

**Printing defects.**
- **B1:** the payslip has a Code column, stable per rubrique: 1000 base, 1000+n gains, 2000+n deductions, 2900 loan, 2901 advance, 3001 CNAS, 3002 IRG. Base and Taux typed on the worksheet are kept on the saved payslip and reprint as typed (24 000 × 15 %, 200 × 13). Gains print in the accountant's order: base, contributory gains, then the others.
- **B2:** an advance prints « Retenue sur avance » (AR « استرجاع تسبيق على الأجر »).
  - *Found while proving it:* with an advance and a loan in the same month, 1.47.0 credited the whole deduction to the first loan in the table and left the advance unpaid.
  - Each line is now credited to its own kind.
- **B3:** the salary attestation adds the reference month, the gross and the net of the latest saved payslip. Its signature no longer falls alone on page 2.
- **B4:** the readiness check counted the 10 digits of « 091-024-5789 » and said « Tout est prêt ». The DAS file then wrote it with the dashes (12 characters in a 10-character field) and was refused. The DAS now writes the digits only.
- **DAC:** the second employer figure (25,5 % « à confirmer ») and the internal-control sentence are removed from the printed DAC and hidden on screen. The page prints the contributions at the rates the payslips applied.

**Also fixed on the way (all display):**
- The Arabic payslip printed the address « رقم 24 » as « رقم 42 ».
- The leave grid's « Employé » column was crushed to two letters at 1366×768.
- Returning to Congés kept the last tab, which cost an extra click to reach a pending request.
- The row check mark approved the *selected* row when used from the keyboard or through accessibility. It now acts on its own row.

## The ten proofs (real numbers, `proofs.md`)

| # | Proof | Result |
|---|---|---|
| 1 | Hired 15 March 2026, balance on 31 December | **22,5 days**. 15–31 March holds 13 working days (≤ 15), so March earns 0 (art. 44); April → December = 9 × 2,5. On 30 April: 2,5 earned so far. A company created before this version keeps its own setting (25 days unless it ticks art. 44). |
| 2 | 12 unused days at year end | 31/12/2025: right 30, taken 18, available **12** → 31/01/2026: reliquat **12** + 30 = **42** |
| 3 | 4 days of paid leave, October, base 50 000 | Net **40 915,00** before and after; the payslip now shows « Congé annuel · 4 j · Payé par l'employeur » |
| 4 | The same 4 days unpaid | 27 / 31 days; base line **43 548,39**; withheld **6 451,61** (50 000 × 4 / 31), printed with the reason; net **36 616,43** |
| 5 | Sick leave, Thursday–Saturday certificate | 3 calendar days (1.47.0 counted 1). The employer paid **0** for them: **4 838,71** withheld, net **37 702,47**. The CNAS daily allowance is about **2 500 DA** (50 % × 50 000 / 30 × 3, paid by the CNAS, never printed). |
| 6 | Opening balances for 30 employees in one pass | 30 saved in one transaction; the table shows opening + accrual = available for all 30 |
| 7 | Screen = report for someone who never asked | Card **60** = Soldes tab **60** = attestation **60**: reliquat 30 + right 30. The demo company has recorded annual leave since 2025, so her unused 2025 days carry over. In a company that starts recording leave this year: **30**. |
| 8 | The 22 reference payslips | Recomputed from a copy of your database: stored-vs-recomputed is identical to batch two. The dump differs in one line only: the advance on payslip #12 now reads « Retenue sur avance » instead of « Remboursement prêt » (B2). With that label put back, the dump hashes **d3ebe744…ea6b**, byte for byte (raw dump: a350e988…). |
| 9 | Same month, two copies of your real database, 1.47.0 vs new build | **11/2026: 18/18 identical in every figure** (net 820 215,71 both). The only change is the line label on KADDOUR's advance (B2). **06/2026: 19/19 identical, 0 differences**, plus 2 leave rows frozen beside the payslips (display only). See `same-month-*.md` and `same-month-differences.txt`. |
| 10 | Printing defects | B1 accountant's reprint: codes, 24 000 · 15 % · 3 600; totals 41 800 / 33 600 / 3 024 / 30 576 / 353,70 / 38 422,30. B2 two lines 10 000 + 15 000. B3 gross 50 000 / net 40 915 on one page. B4 DAS writes 0910245789, 0 blockers. Renders in `png/` (FR + AR). |

## Click counts

Measured in the sandbox copy through UI Automation, French and Arabic: `clicks-fr.txt`, `clicks-ar.txt`.

| Task | Clicks | Budget |
|---|---:|---:|
| See one employee's leave balance: Congés → « Soldes » (everyone at today's date) | **2** | ≤ 2 |
| Approve a leave request: Congés → ✓ on the row (was 4) | **2** | ≤ 2 |
| Opening balances for 30 employees: Congés → Soldes → Soldes d'ouverture → click in the first box → type the values (Tab) → Enregistrer | **5** | ≤ 6 |
| Produce the leave balance report: Congés → Soldes (on screen) · + Exporter PDF (+ Save in the Windows dialog) | **2** · 3 (+1) | ≤ 3 |

## Renders (checked up close, French and Arabic)

- **Documents** (`png/`, `pdf/`): payslips for proofs 3–5, the recovery credit, B1 and B2; leave balances; leave taken; attestation de solde; salary attestation; DAC; Excel files in `pdf/`.
- **Screens at 1366×768** (`screens/`):
  - the three leave tabs;
  - the opening-balance window;
  - leave settings;
  - the approval;
  - the 30 typed balances.

**Arabic defects found and fixed:**
- the address digits on the payslip;
- the date lines read backwards (« من … إلى … »);
- the attestation laid out left to right (now mirrored: labels on the right, « 30 يوم »);
- a CNAS number split from its label;
- the payment badge clipped.

**Long Arabic names and departments** wrap inside their cells.

## Legally unconfirmed — for you, never printed

1. **Reliquat cap:** no text found that caps or forbids the carry-over. 30 days (one year's right) is a choice, and it is configurable.
2. **Art. 44 « jours ouvrables »:** counted as the company's working days (Friday + Saturday off). Counting only Friday as rest gives 15 days for 15–31 March 2026, which still earns nothing.
3. **Southern wilayas (art. 42):** « at least 10 days ». The list of wilayas and any carry-over rule for these days are not checked; the default is 0.
4. **CNAS daily allowance:** 50 % on days 1–15 and 100 % from day 16, per the 1983 arrêté. The exact base (« salaire de poste journalier », gross or net, /30) is unconfirmed. That is why the allowance is never printed.
5. **Who pays sick and maternity leave** for an existing company: kept as today (employer maintains) unless the company ticks the option. The legal default (salary suspended, CNAS pays) applies only to companies created from this version.
6. **Leave pay:** the salary is maintained during paid leave. The art. 52 indemnity (1/12 of the year's pay, or the better of the two) is not calculated.
7. **Solde de tout compte:** now includes the reliquat, but still values the days at salary / 30, not 1/12.
8. **Opening tracking:** without an opening balance, reliquat starts from the first year the company recorded annual leave in the program. This is a judgement that avoids inventing days, not a legal rule.
9. **Payslip codes:** the numbering (1000 / 2000 / 3001…) is ours. No national code list exists.
10. **Arabic wording** of the new labels and documents has not been reviewed by an Algerian accountant.

## Suites

OptiPaie.Tests **2017 / 2017** · OptiPaie.UiTests **29 passed, 1 skipped** (as before), 0 failed. After the last display-only change (a free worksheet line keeps its typed « % » on reprint) the 1 420 payroll / payslip / leave / loan / IRG / month-close tests were run again: 1 420 / 1 420. The batch month run never sends a rate on a free line, so the same-month proof is unaffected.
