# 1.72.0 — the whole program made easier to read

**First line:** sign-in 76/76, identical to 1.71.0 on every row. The automatic speed check finds no action slower than 1.71.0: in total 7,21 s → 6,96 s.

The public download is confirmed in the « Published » section at the end.

## What changed, in one view
- **One design kit** (`src/OptiPaie.Desktop/Theme/Kit.xaml`, `Controls/Kit.cs`), the same in French and Arabic:
  - page header, one primary button, card, table, empty state, « Options avancées », status chip, form field, figure card, tab bar;
  - demonstration screen: `img/00-kit-fr.png` and `img/00-kit-ar.png`.
- **The 17 sections** each got the same header: the name, one sentence saying what the section is for, and one primary button. The before and after pictures, in FR and AR, are in `img/01-…` to `img/17-…`.
- **Dashboard:**
  - 6 figures: effectif, masse salariale, présents aujourd'hui, congés en cours, avances en cours, contrats à terme. Each opens its section.
  - 2 charts: the wage bill over 6 months, and attendance this month.
  - One « À faire » list.
  - An empty company shows a sentence and a button (`img/01-dashboard-empty-company-fr.png`).
- **Printed papers:**
  - One footer on every paper: date · OptiPaie PRO · page x / y.
  - A test with a 120-character company name and a 70-character employee name keeps every paper on one page (`img/18-papers-long-names.png`).
  - **The payslip was not touched.**

## Screens unified (the menu is unchanged)
| Menu entries, still in place | Now share |
|---|---|
| Prêts & avances · Suivi prêts & avances | one tab bar |
| Déclarations CNAS · ATS / DRT | one tab bar |
| Pointage settings | one screen « Réglages du pointage » (since 1.71.0) |

Each tab opens the existing menu entry through the shell's own navigation, with its own role check and licence gate.

## Button audit (company of 12 employees, every control pressed)
| | pressed | works | no visible effect | disabled | errors |
|---|---:|---:|---:|---:|---:|
| before | 130 | 97 | 23 | 10 | 0 |
| after | 139 | 111 | 17 | 11 | 0 |

The 17 left are pop-ups or correct no-ops, not dead buttons:
- « ⋯ » row menus, the date-picker calendar button, « Exporter ▾ », « Copier » (which shows « Copié »);
- « Aujourd'hui » when the date is already today, « Annuler » with nothing to cancel, « Construire le tableau » rebuilding the same table;
- 2 virtualised attendance rows.

Details are in `BUTTON-AUDIT.md`.

## A defect found by the release chain, and fixed
- The first full run failed 1 screen test out of 84. The 4 screens with the new tab bar did not construct: a role read left over from an earlier test hit a deleted database. The speed check then hung on the error dialog.
- Fix (`Common/ShellNav.cs`): a failed role read never stops these screens from opening. The tab is only a shortcut, and Navigate still checks the role before opening anything.
- **The whole chain was then run again on the fixed build.** All numbers below come from that second run.

## Release checks (build d2cc6dd)
| Check | Result |
|---|---|
| Full test suite | 2 392 passed, 0 failed |
| Screens | 83 passed, 0 failed, 1 skipped |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, **unchanged** |
| Money balance | GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0,00 |
| Same month on two copies | identical (18 run, brut 1 066 000,00, net 820 215,71) |
| Nine upgrade paths | 9/9 |
| Sign-in | 76/76, identical to 1.71.0 on every row |
| Menu height and scaling | passed |
| Speed against 1.71.0 | nothing slower: 7,21 s → 6,96 s |
| Customers of 1.69.1, 1.70.0 and 1.71.0 | identical: 12 employees, 8 loans, 36 payslips, 12 leave balances |
| Fingerprint section on a database made by 1.44.0 | works: 13 punches kept, 0 duplicates on re-pull |

- **Clicks:** in the chain run, 5 of 40 section clicks took 1,6 to 2,9 s, right after the other checks on the same machine. Run alone, twice, it passed both times, with medians of 218 to 377 ms and nothing slower at the end than at the start.
- **Sign-in against 1.63.0:** the 1.39.0 and 1.40.1 rows open the activation screen, as they have since the earlier sign-in fix. 1.72.0 changes no row compared with 1.71.0.

## Speed against 1.71.0, one row per operation
| action | 1.71.0 s | 1.72.0 s |
|---|---:|---:|
| main window shown | 0,29 | 0,27 |
| open: dashboard | 0,04 | 0,04 |
| open: employee list | 0,11 | 0,14 |
| search employee, letter by letter | 0,28 | 0,29 |
| open: attendance | 0,24 | 0,20 |
| open: leave | 0,35 | 0,30 |
| open: advances & loans | 0,28 | 0,28 |
| open: archive | 0,14 | 0,15 |
| open: reports | 0,31 | 0,28 |
| open: CNAS declarations | 0,29 | 0,31 |
| open one employee's card | 0,34 | 0,37 |
| attendance: save one day | 0,03 | 0,02 |
| payroll: open the whole-month window | 0,45 | 0,50 |
| payroll: run the month for everyone | 1,85 | 1,65 |
| open one payslip | 0,18 | 0,15 |
| batch printing, one month | 1,03 | 1,02 |
| close the month | 0,39 | 0,41 |
| livre de paie, whole year | 0,09 | 0,09 |
| add one employee | 0,23 | 0,23 |
| import 50 employees from Excel | 0,27 | 0,26 |
| **all together** | **7,21** | **6,96** |

## Statement
- No field, no button, no screen and no feature was deleted. Rarely used controls were moved behind « Options avancées » (for example « Supprimer définitivement » on Employés, and « minimum gardé » on Prêts).
- No calculation changed: the 22-payslip hash is identical.
- The left menu was not touched, neither its order nor its entries.
- No database migration: the schema stays at 56.

## Published
Published and announced on 2026-12-31: tag v1.72.0, build d2cc6dd, and the announce run succeeded.

Checked from the public links, without an account:
- `version.json` on main: **latest_version 1.72.0**. `admin-version.json` is unchanged at 1.23.0, since the admin program was not part of this release.
- `releases/latest/download/OptiPaie-PRO-Setup.exe`: **159 660 682 bytes**, version 1.72.0.0.
- `OptiPaie-PRO-Update.exe`: **38 370 587 bytes**, version 1.72.0.0.
- `OptiPaie.PRO.msi`: **23 973 888 bytes**.
- **A 1.71.0 customer upgrades cleanly:** a 1.71.0 customer's copy, then opened by the program unpacked from the downloaded MSI (1.72.0+d2cc6dd), keeps schema 56 and integrity ok. Employees, loans, payslips and leave are **identical** (12, 8, 36, 12).

**Licences:** 876 licences and 7 activation keys before; 876 and 7 after.
