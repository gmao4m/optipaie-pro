# OptiPaie PRO 1.52.0: is the program connected? (not published)

**A. Was Pointage fully wired into payroll? No** in 1.51.0. Absences and hours reached the payslip, but four things broke:
- every day nobody had to type counted as « no attendance »;
- the run warned about 17 of 20 people on your real file;
- the report and the dashboard said 0 present;
- the absence was hidden inside the base line.

**In 1.52.0: yes.**

**B. Are advances and loans fully wired? Yes:** payslip line, loan report, plan and dashboard, in both versions.

**C. When you run a new month, are you told who has advances, new or ongoing? Yes.**
- The « Traiter tout le mois » plan lists every advance and loan with its instalment and amount (« Avance 1/1 10 000 », « Prêt 1/6 10 000 »).
- 1.52.0 adds a line on the main screen: « 1 employé a une avance ou un prêt en cours — 10 000 DA à retenir en novembre 2026 ».

## How it was measured

- A fresh sandbox copy (never the live folder), October 2026 (31 days), one employee per section, base 40 000 (CDD: 32 000).
- One thing was entered through the service its screen calls, then October was previewed before and after, the month run done, and the reports and dashboard read.
- The same script ran on the 1.51.0 program and on the 1.52.0 program.
- **The screens were not clicked:** your rule forbids raw mouse and keyboard. The figures come from the exact services those screens call, so nothing below is estimated.
- Files: `audit-1.51.0.txt`, `audit-1.52.0.txt`.

## The table (measured on 1.51.0; the last column is 1.52.0)

| # | Section | Did it reach the payslip? | Figure before | Figure after | Verdict (1.51.0) | What is missing | 1.52.0 |
|---|---|---|---|---|---|---|---|
| 1 | Pointage: 1 day absent (06/10) | Yes | net 34 128,00 | net 33 125,45; the base line itself cut to 38 709,68 | **HALF** | No line of its own; the attendance report said 0 present; the dashboard said Présents 0 | **FULLY.** Base line 40 000 + « Absence non rémunérée · 1 j · 1 290,32 »; net 33 125,45, the same to the dinar; report 20 present |
| 2 | Pointage: presence on an untouched day | Nothing to pay, correct | 34 128,00 | 34 128,00 | **HALF** | An untouched day counted as « no attendance »: the run warned « Aucune présence saisie » (17 of 20 on your file); report 0 present; dashboard Présents 0 | **FULLY.** Untouched working day = present, only between hire and exit; 0 warnings; report 21 present |
| 3 | Congés: 5 days approved | Yes (paid leave, net unchanged; payslip carries « Congé annuel 5 j ») | 34 128,00 | 34 128,00 | **FULLY** | — | same |
| 4 | Maladie: 3 days | Yes (« Congé maladie 3 j »; this company keeps paying the salary) | 34 128,00 | 34 128,00 | **FULLY** | — | same |
| 5 | Avance 10 000 | Yes, « Retenue sur avance 10 000 » | 34 128,00 | 24 128,00 | **FULLY** | — (plan: « Avance 1/1 10 000 »; loan report: repaid 10 000) | same + main-screen line |
| 6 | Prêt 60 000 / 10 000 | Yes, « Remboursement prêt 10 000 » | 34 128,00 | 24 128,00 | **FULLY** | — (loan report: owed 50 000, next 10 000 in November; dashboard: 1 active loan, 50 000) | same |
| 7 | HS 4 h | Yes, « Heures supplémentaires +50 % 1 384,64 » | 34 128,00 | 35 098,22 | **FULLY** | — (report: 4 h) | same |
| 8 | Rest day worked (Fri 09/10, 8 h) | Yes, « Jour de repos travaillé +100 % 3 692,32 » | 34 128,00 | 36 715,21 | **FULLY** | — | same |
| 9 | Standing prime 5 000 | Yes | 34 128,00 | 37 593,50 | **FULLY** | — | same |
| 10 | CDD ending on the 24th (32 000) | **No** | net 29 120,00 (31/31) | net 29 120,00 (31/31, paid in full) | **ISLAND** | The end date changed nothing: paid 31/31, no exit date, leave kept accruing (30 days at 31/12) | **FULLY.** Paid 24/31: base 24 774,19, net 22 544,51; plan asks to confirm; exit date 24/10 written; leave stops (25 = 25); month close warns |
| 11 | Exit on the 28th | Yes, 28/31 | 34 128,00 | 31 597,06 | **FULLY** for pay | Month close never reminded you of the end-of-service paper | + month-close warning and main-screen line until the paper is printed |
| 12 | Hire on the 8th | Yes, 24/31 | 34 128,00 | 28 180,64 | **FULLY** | (attendance report said 0 present) | report 16 present, none before the 8th |
| 13 | Matériel not returned | Nothing to pay, correct | 34 128,00 | 34 128,00 | **HALF** | The termination dialog on the contract screen lists held items **once**; after that nothing (not the end-of-service paper, month close or dashboard) says a leaver still holds an item | **not changed** |
| 14a | Évaluation | No | 34 128,00 | 34 128,00 | **ISLAND** | Stored, read by nothing: no report, no dashboard figure, no link to pay | **not changed** |
| 14b | Formation | No (no cost involved) | 34 128,00 | 34 128,00 | **HALF** | Only the dashboard « formations à venir 1 » | not changed |
| 14c | Recrutement | Through the hire | — | — | **FULLY** | The posting needs a department. A hire creates the employee and a draft contract; the plan then says « aucun contrat actif » until the contract is activated | same |

**Dashboard, same October.**
- 1.51.0: « Masse salariale (base) » 472 000, which is the sum of today's base salaries; Présents aujourd'hui 0.
- 1.52.0: « Masse salariale · Octobre 2026 » **540 657,60**, the gross of the 14 October payslips (« 14 bulletins »); Présents aujourd'hui 12.

## What was fixed

**1. Attendance (PART 2).**
- An untouched working day counts as present, only between the hire date and the exit date (or the contract end), on the employee's own working days, never on a holiday.
- The four symptoms, on your real file (November 2026, the same copy run by 1.51.0 and by 1.52.0):

  | Symptom | 1.51.0 | 1.52.0 |
  |---|---|---|
  | Warnings in the month run | 17 « Aucune présence saisie » | **0** |
  | Attendance report | 0 present for everyone | 20 to 21 present each |
  | Dashboard « Présents aujourd'hui » | 0 | the people expected today (12 in the audit) |
  | Monthly totals | present = 0 for every day nobody typed | present = expected days − absences − leave |

- **Unpaid absence is its own line:** « Absence non rémunérée », with the days and the amount, right under the base line, which keeps the full base. The net does not move by one dinar:
  - audit: 33 125,45 in both versions;
  - your file, AMRANI: 36 229,40 in both versions.
- **The attendance screen knows the date:**
  - nobody is listed before their hire date or after their exit date (daily and monthly screens);
  - a real date picker (150 px, short date) to reach any day directly;
  - the arrows step one calendar day.
- **The dashboard shows a real month.** A « Mois » selector lists the months that have saved payslips. Every money figure comes from that month's payslips and carries the month:
  - « Masse salariale · Octobre 2026 »;
  - « Salaire moyen · Octobre 2026 »;
  - « 6 mois jusqu'à Octobre 2026 »;
  - « 14 bulletins » (or « Paie pas encore calculée »).

**2. A contract that ends, ends (PART 3).**
- A CDD ending on the 24th is paid **24/31**, by the very proration that pays an exit on the 28th 28/31:
  - 1.51.0: base 32 000, net 29 120,00;
  - 1.52.0: base **24 774,19**, net **22 544,51**.
- The month plan lists every contract ending that month (« Fin de contrat le 24/10/2026 : payé 24 / 31 jours »). The run asks for one confirmation.
- Confirming writes the exit date (24/10, the employee becomes inactive), so leave stops accruing: earned 25 days at 31/10 and still 25 at 31/12; 1.51.0 reached 30.
- Month close lists, as a warning (not a refusal), every leaver whose end-of-service paper was never printed. The warning goes away once the paper is printed.

**3. One area on the main screen (PART 4).**
- Short lines, each opening its screen, FR + AR, at most six, most urgent first, shown only when there is something to say:
  1. leavers without their end-of-service paper (→ Congés);
  2. last month's payroll not calculated (→ Paie);
  3. contracts ending this month (→ Contrats);
  4. leave requests waiting (→ Congés);
  5. advances and loans with this month's amount (→ Prêts);
  6. last payroll calculated with its payslip count (→ Archive).
- Screens: `img/main-screen-fr.png`, `img/main-screen-ar.png`.
- **The screen got simpler:**
  - the period filter (mois / trimestre / année) became one month box;
  - the « Activité récente » journal was removed;
  - nothing new in the menu.
- **Your example « 5 employés sans pointage saisi » is not there, on purpose:** an untouched day now *is* a present day, so this line would always say zero.

## Not changed (said plainly)

- **Matériel not returned: HALF.** It is shown once at the exit, then nothing.
- **Évaluation: ISLAND.** Nothing reads it.

Both need a decision on what they should feed: the end-of-service paper? a prime? This brief did not ask for it.

## Checks on the final files

| Check | Result |
|---|---|
| Test suite | **2 056 passed, 0 failed** (2 049 + 7 new). UI: 29 passed, 0 failed, 1 skipped (the same machine-dependent test) |
| Clean build | **0 errors; 5 warnings, the same 5** (2 × DX1000, 2 × CS0108, 1 × Fody). **0 new** |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, byte-identical to the reference (`docs/legal-deductions/recompute-152.txt`) |
| Upgrade paths 1.44.0 → 1.48.0 (nine) | all reach step 50 with a backup; loans, payslips, leave **0 differences**; owed 120 000 = 120 000 (`migration-paths-1.52.0.json`). 1.52.0 adds no database step, so a 1.50/1.51 file opens as is |
| Money balance while money is owed (end of November) | 225 000 = 183 004 + 41 996, difference 0,00; payslip lines 153 004 = loan records 153 004. End of December: 225 000 = 225 000, 0 problems (`invariant-1.52.0-final-binaries.txt`) |
| Same month on two copies (your file, November 2026, 1.51.0 vs 1.52.0) | 18 payslips each, totals identical (gross 1 066 000,00, net 820 215,71). **1 difference:** AMRANI (1 day absent): 1.51.0 shows base 58 000; 1.52.0 shows base 60 000 + « Absence non rémunérée 1 j 2 000 ». Same gross, CNAS, IRG and net. Plus the 17 run warnings gone and the attendance figures filled (`same-month-1.51.0.txt`, `same-month-1.52.0.txt`) |

**Installer:** `installer\output\OptiPaie PRO Setup.exe`, version 1.52.0, built from this commit. **Nothing was pushed, nothing published**; `version.json` is untouched.
