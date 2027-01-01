# 1.73.0 — faster, a colour and an icon per section, attendance made clear, search everywhere, the guide inside the program

**First line:** sign-in 76/76, identical to 1.72.0 on every row. Against 1.72.0, the automatic speed check found two slower rows. **Archive opens in 0,15 s instead of 0,07 s.** In January, 1.72.0 opened the archive on the new, empty year. 1.73.0 opens it on last year, with its payslips, so it has real payslips to show. Batch printing of November's payslips also moved from 1,32 s to 1,35 s (+0,03 s, within the normal run-to-run spread; the same PDFs are printed with fewer database reads, 602 → 505). Every other row is as fast or faster; all actions together: 7,72 s → 7,10 s.

The public download is confirmed in the « Published » section at the end.

## 1. Speed — every section of the left menu, 300 employees, French
Measured on a company of 300 employees with four months of payroll, on the final build.

| Section | 1.72.0 first visit | 1.72.0 coming back | **1.73.0 first visit** | **1.73.0 coming back** | database requests 1.72.0 → 1.73.0 |
|---|--:|--:|--:|--:|--:|
| Tableau de bord | 236 ms | 1020 ms | **54 ms** | **90 ms** | 2342 → 1762 |
| Entreprises | 1022 ms | 343 ms | **231 ms** | **73 ms** | 19 → 18 |
| Employés | 659 ms | 643 ms | **183 ms** | **147 ms** | 28 → 20 |
| Paie | 1244 ms | 650 ms | **499 ms** | **154 ms** | 88 → 82 |
| Déclarations CNAS | 2467 ms | 2020 ms | **258 ms** | **121 ms** | 713 → 38 |
| ATS / DRT (CNAS) | 2626 ms | 1148 ms | **707 ms** | **257 ms** | 59 → 43 |
| Recrutement | 959 ms | 352 ms | **55 ms** | **69 ms** | 20 → 19 |
| Pointage | 1503 ms | 920 ms | **521 ms** | **185 ms** | 30 → 30 |
| Gestion des congés | 1879 ms | 1554 ms | **198 ms** | **107 ms** | 87 → 38 |
| Prêts & avances | 1257 ms | 1257 ms | **342 ms** | **271 ms** | 36 → 26 |
| Suivi prêts & avances | 1046 ms | 1117 ms | **229 ms** | **182 ms** | 745 → 22 |
| Évaluation & promotions | 29316 ms | 24651 ms | **486 ms** | **362 ms** | 63 → 59 |
| Contrats | 15535 ms | 19754 ms | **358 ms** | **290 ms** | 327 → 23 |
| Formation & cours | 1043 ms | 2827 ms | **211 ms** | **137 ms** | 28 → 25 |
| Biens & équipements | 1178 ms | 3086 ms | **238 ms** | **266 ms** | 322 → 20 |
| Attestations de travail | 1215 ms | 2574 ms | **258 ms** | **235 ms** | 118 → 20 |
| Archive | 784 ms | 1788 ms | **232 ms** | **246 ms** | 57 → 43 |
| Rapports | 1360 ms | 2490 ms | **349 ms** | **253 ms** | 333 → 19 |
| Paramètres | 759 ms | 2319 ms | **163 ms** | **106 ms** | 39 → 33 |
| Guide d'utilisation | — ms | — ms | **201 ms** | **69 ms** | — → 16 |

What was behind the slowness in 1.72.0:
- **Each screen was built twice on every click.** A guard built it and threw it away, then WPF built it again.
- **It was rebuilt on every visit**, so coming back cost as much as the first visit. A screen is now built once and kept. Its data still reloads each time.
- **One database read per row** in Contrats, Évaluation, Biens and Attestations: a role check per row, 300 reads for 300 employees. Now there is one check per second.
- **Whole-year reads where one month was needed:** CNAS, loan follow-up, reports.

Added at release time: when a window closes (leaving the program, or signing out), its kept screens are released at once.

## 2. Colour and icon per section
- Each section has its own accent colour and its own icon: the menu, the page header and the search results all match.
- Icons: **Tabler Icons, MIT licence**.
- The palette is checked for contrast in light and dark mode.

## 3. Attendance
- One setting, « Mode de saisie ». Switching it back and forth 5 times kept 65 days and 63 punches unchanged: **no row lost**.

## 4. Search
- **Ctrl+K** from anywhere searches employees, sections and actions.
- Every list has its own search box, and filters are kept per section.

## 5. Reports and papers
- One house style on every printed paper: header, table, footer with date and page x / y, signature block.
- Papers stay in French.
- **The payslip was not touched.**

## 6. The user guide
- « Guide d'utilisation » is the single new entry, at the bottom of the menu.
- It has searchable pages in French and Arabic. F1 opens the page of the section you are in, and it exports to PDF.

## 7. Section by section
- Empty states on every screen, with a sentence and a button.
- Units on every amount and day count; « DA » in French, « دج » in Arabic.
- The archive opens on last year in January.
- A new company's « À faire » list starts with « Ajoutez vos employés ».
- Unified pairs, with menu entries unchanged: Prêts & avances ↔ Suivi prêts & avances; Déclarations CNAS ↔ ATS / DRT.

## Release checks (run once, on the final code)
| Check | Result |
|---|---|
| Whole test suite | **2 413 passed, 0 failed** (226 + 268 + 1 606 + 313) |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, **unchanged** |
| Money balance | GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = **0,00** |
| Same month on two copies | identical (brut 1 066 000,00, net 820 215,71) |
| Nine upgrade paths (1.44.0 → 1.48.0 databases) | 9/9 ok, 36 payslips kept in each |
| Sign-in check | 76/76, identical to 1.72.0 |
| Screens (FR + AR, no French left on an Arabic screen) | 89 passed, 1 skipped, 0 failed |
| Menu height and scaling | passed |
| Click check | passed |
| Customer databases 1.69.1 / 1.70.0 / 1.72.0 → 1.73.0 | each: 12 employees, 8 loans, 36 payslips, 12 leave balances, **identical** before and after |
| Fingerprint section on a 1.44.0 database | 4 tables created by migration 0052, 13 punches read, 0 duplicates after two more pulls |
| Database change in 1.73.0 | **none** (schema stays 56) |

Found and fixed during these checks:
- **23 tests** built payroll for "this year, June". Since 1 January 2027, June is in the future, and the program rightly refuses a future month. They now use last year, like the other test files already did.
- **The loan follow-up** showed « DA » on the Arabic screen. It now shows « دج ».
- **Kept screens of a closed window** stayed in memory and went on checking their buttons. They are now released when the window closes.

## Speed against the published 1.72.0 (same PC, 3 runs each, in turn)
| action | v1.72.0 s | 1.73.0 s | requests | verdict |
|---|---:|---:|---|---|
| main window (shell) shown | 0.28 | 0.26 | 783 -> 566 | ok |
| open: dashboard | 0.05 | 0.03 | 755 -> 557 | ok |
| open: employee list | 0.17 | 0.12 | 28 -> 21 | ok |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | 0.33 | 0.25 | 0 -> 0 | ok |
| open: attendance (this month + today) | 0.17 | 0.16 | 30 -> 30 | ok |
| open: leave | 0.16 | 0.12 | 44 -> 37 | ok |
| open: advances & loans | 0.30 | 0.23 | 36 -> 26 | ok |
| open: archive | 0.07 | 0.15 | 23 -> 42 | ok |
| open: reports | 0.28 | 0.25 | 148 -> 20 | ok |
| open: CNAS declarations | 0.23 | 0.16 | 247 -> 37 | ok |
| open one employee's card | 0.43 | 0.24 | 111 -> 97 | ok |
| attendance: save one day (one employee absent today) | 0.02 | 0.01 | 8 -> 8 | ok |
| payroll: open the « whole month » window (plan of December) | 0.60 | 0.59 | 1819 -> 1818 | ok |
| payroll: run the whole month for everyone (December) | 2.12 | 2.09 | 6192 -> 6192 | ok |
| open one payslip (archive, data + PDF) | 0.19 | 0.18 | 6 -> 5 | ok |
| batch printing: all payslips of November in one PDF | 1.32 | 1.35 | 602 -> 505 | ok |
| close the month (November: journal + totals + payment lists) | 0.43 | 0.38 | 329 -> 38 | ok |
| livre de paie, whole year 2026 | 0.09 | 0.08 | 138 -> 39 | ok |
| add one new employee (form → save) | 0.26 | 0.22 | 12 -> 11 | ok |
| import 50 employees from Excel (read + preview + import) | 0.25 | 0.25 | 411 -> 410 | ok |
| **all together** | **7.72** | **7.10** | | |


## Statements
- No field, button, screen or feature was deleted.
- No calculation changed: the 22-payslip fingerprint is identical.
- No row was lost: there is no migration, and every customer database above is identical before and after.
- The left menu is unchanged apart from the single « Guide d'utilisation » entry at the bottom.

## Published
Published 2027-01-01 from main `6a94811`:
- GitHub release **v1.73.0**; `releases/latest` points to it.
- Announced with the announce workflow, which succeeded. `version.json` on main reads `"latest_version": "1.73.0"`, so customers' programs offer the update by themselves.

Checked without an account:
| File | HTTP | Size in bytes |
|---|---|--:|
| OptiPaie-PRO-Setup.exe | 200 | 174 132 476 |
| OptiPaie-PRO-Update.exe | 200 | 52 842 885 |
| OptiPaie.PRO.msi | 200 | 38 453 248 |

The downloaded MSI reads ProductVersion **1.73.0.0**. A 1.72.0 customer's database upgrades cleanly: 12 employees, 8 loans, 36 payslips and 12 leave balances, identical (see the release checks above).
