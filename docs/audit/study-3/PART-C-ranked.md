# Study 3, Part C: twenty things, ranked by what they cost in sales

**How the ranking works**
- Rank 1 costs the most sales.
- "Size" is the work needed:
  - S = a day or less;
  - M = 2 to 5 days;
  - L = one to three weeks.
- "Type" is one of: feature, report, calculation, speed, confusing screen.

| # | What is wrong | What it should be | Size | Type |
|---|---|---|---|---|
| 1 | Month close refuses to print as soon as one employee has an unpaid absence (since 1.52). 239 of 600 payslips on the test company. | The check counts the absence line as already inside the gross, as the payslip does; the month prints. A test with an absence guards it. | S | calculation |
| 2 | Up to 1.63.0, typing in the employee search can freeze the program for good (4 of 4 tries). This is the "it becomes heavy" customers describe. | Fixed in this study. Ship it, and the speed check now refuses any release that freezes. | done (ship) | speed |
| 3 | The left menu is cut at 1366 × 768: six sections are hidden under a scroll bar; « Évaluation » is sliced. | Every section visible on a laptop screen: grouped headings, smaller spacing, or a "more" group. | S | confusing screen |
| 4 | No accounting entries for the ledger (debit/credit with account numbers). | A « Journal comptable » sheet from the month close: 421/431/4421/6311… with the user's own account numbers in settings, in Excel. | M | report |
| 5 | Arabic screens still show French: ATS/DRT almost entirely, the reports, the month-close warnings, the payroll strip, French month names. | Every word through the translation table; months in Arabic; one check that fails on French text in an Arabic screen. | M | confusing screen |
| 6 | No payroll cost by department / cost centre. | Department column in the livre de paie and a « Masse salariale par service » report (month and year), Excel. | S | report |
| 7 | No G50 form; the IRG/CNAS amounts are copied by hand. | A filled G50 page from the month close, on the official layout. | M | report |
| 8 | New-employee form starts with hiring date 01/01/0001. | Today's date. | S | confusing screen |
| 9 | Dashboard says « Rien à traiter — tout est à jour » while CNAS is blocked, 50 evaluations are late, the month close refuses and the bell shows 9+. | « À traiter » lists what really blocks: missing CNAS number, refused month close, late evaluations, each with its button. | S | confusing screen |
| 10 | No bank-portal transfer file and no CCP file; one generic CSV. | The formats of the banks customers use (BNA, CPA, BADR, BEA…) and Algérie Poste, chosen per company. Ask 5 customers which bank first. | M | feature |
| 11 | The whole month for 200 employees still takes about 4 s (was 7.8 s); about 70 database reads per employee remain (loan ledger, contracts, calendar). | Under 2 s at 200: read the month's loans, contracts and calendar once per run. Not needed for 50 employees (under 1 s). | M | speed |
| 12 | « Prêts 50 » in the whole-month window means *ready*, right above a list of *loans*. | « Prêts à calculer » or « OK ». The footer « 1 net sous le SNMG » names who. | S | confusing screen |
| 13 | Archive: no name search, no month total, no export, no « print the month ». | Search, the month total, the « net » label, Excel export of the month's payslips, « Imprimer le mois ». | S | feature |
| 14 | Counts that are wrong on screen: « 6 employés » for 5 people; « Accordé ce mois » is the all-time total; leave « Disponible 54 » vs the parts adding to 51,5. | Count people, not lines; this month only; show every part of the balance. | S | calculation |
| 15 | No comparison with last year. | Month vs the same month of N-1 and year vs year in the month close and the dashboard. | S | report |
| 16 | No Excel import of pay variables (bonuses, overtime, absences) or opening loan balances. | A « Variables du mois » sheet: download, fill, import with a preview, like the employee import. | M | feature |
| 17 | CNAS employer number missing: the CNAS screen says so but offers no way to fix it. | A « Compléter » button to the company form, on the right field. | S | confusing screen |
| 18 | Reports are CSV, not Excel; no report the user can build. | Real xlsx for every report; later, choose the columns. | S then L | report |
| 19 | The advances and loans screen opens in 1.0 s at 200 employees (three reads per loan). | One read for all loans of the company. | S | speed |
| 20 | Two sections with nearly the same name (« Prêts et avances » / « Avances et prêts »); four names for attendance; two « Attestations… » menu entries. | One name per thing, the same in the menu, the title and the dashboard. | S | confusing screen |

---

## Is it fast enough for 100 employees on a 4 GB machine?

**Yes, with the fixes in this study, and only with them.**

- **1.63.0 is not fast enough at any size.** Typing in the employee search freezes it for good, and that alone explains "it becomes heavy".
- **With the fixes:**
  - at 100 employees every action measured is under 2.1 s, and the whole-month run is about 2 s;
  - no screen freezes in 640 typed letters;
  - the real program, after every section has been opened once, holds 113–128 MB of its own memory (working set 149–175 MB, highest moment 188–218 MB) at 10 to 200 employees — it hardly grows with the company. On a 4 GB machine that is about 5 % of the memory: enough room (measured on the real program, report A4).
- **What is missing:**
  - nothing has been measured on a real HDD and a real 4 GB, 2-core machine. The GitHub runner is the closest test machine; a real customer PC should confirm it before the next release says "fast";
  - the first start after switching the PC on, on an HDD, will be slower than any figure here (see A5).

## The top three fixes

1. **Make the month close print** for months with an absence (item 1). It is small, and today it pushes every real customer back to Excel at the end of the month, the moment the accountant judges the program.
2. **Ship the freeze fix** (item 2), with the speed check that now guards every release.
3. **Show every section on a laptop screen and finish the Arabic** (items 3 and 5). A customer who cannot find a section, or meets French in the Arabic program, concludes the product is unfinished.

## The one thing that makes a new user give up in the first hour

**Typing a name in the employee search and having the program stop answering** (up to 1.63.0). It is the first thing a new user does after importing the employees, it never recovers, and the only way out is to kill the program from the task manager. After this study's fix it answers in about 0.2 s. On the fixed build, the next thing that will make a new user give up is **the month close refusing to print the first month they pay**, with a red message that blames payslips the program itself made.
