# OptiPaie PRO 1.66.1 — the employee import fix, on top of the published 1.66.0

Built from the published 1.66.0 code (main `aaf961a`), not from the 1.67.0 or 1.68.0 work.
The people in the customer's file are called « Employé 1 … 12 » here; no name, number or
address from it is in this repository. The file itself stays in the git-ignored
`docs/import-check/private/` folder.

## What is in it

| Commit | What |
|---|---|
| `234264c` | the import fix alone (importer, reading rules, import screen, template, tests) |
| `1d9a6d1` | the January leave fix: requests that start in January show in the bell and the dashboard from 22 to 31 December |
| `1f8cb78` | a name only in Arabic creates the employee; what the import could not read stays on the employee's card (« À vérifier ») until it is saved |

**No sync code, no sync migration and no sync screen is in 1.66.1.**

- Highest migration: `0053_EmployeeWithoutContract.sql`, the same as v1.66.0. No new migration.
  The « à vérifier » note uses the existing settings table (key `Employee.ToCheck.<id>`).
- Not included: the « Synchronisation » window, the change log, the outbox, the month lease,
  the USB export/import, the 1.67.0 delete/pay-period work, and the « Paramètres » fix for online PCs.

## Files changed since v1.66.0 (29)

Code (22): `.gitignore`, `Directory.Build.props`, `EmployeeImport.cs`, `IEmployeeService.cs`,
`EmployeeEditViewModel.cs`, `EmployeeImportViewModel.cs`, `EmployeesViewModel.cs`,
`EmployeeEditWindow.xaml`, `EmployeeImportWindow.xaml`, `Strings.resx`, `Strings.ar.resx`,
`DashboardService.cs`, `EmployeeCreation.cs`, `EmployeeService.cs`, `EmployeeToCheck.cs` (new),
`EmployeeImportColumns.cs`, `EmployeeImportExportService.cs`, `NotificationService.cs`.

Tests (8): `DashboardOverviewTests`, `EmployeeImportExportTests`, `EmployeeImportGenerousTests` (new),
`EmployeeImportMappingTests`, `ImportCheckClientHarness` (new, explicit only), `NotificationServiceTests`,
`Release153IslandsTests`, `WithoutContractSettingsTests`.

Other (3, already on main after the 1.66.0 tag): `version.json`, `docs/release-1.66.0/checks.md`,
`docs/release-1.66.0/speed-1.65-vs-1.66.md`.

## Older tests whose expectation changed (the rule changed: only the name stops a row)

| Test | Before | Now |
|---|---|---|
| `A_name_in_Arabic_letters_in_the_French_column_…` | the row is refused | the employee is created, the Arabic name stands in, and the card asks for the French form |
| `Release153IslandsTests` (file without a salary column) | the whole file is blocked, nothing written | the employees are created, the missing salary is noted, the contract waits as a draft (0 active contracts); a file without the name columns is still blocked with nothing written |
| `EmployeeImportMappingTests` (the 50-row reference file) | 6 rows refused, 44 created, 44 active contracts | only row 8 (no last name) refused, 49 created, 45 active contracts; the 4 completed rows are drafts, each with its note |
| `WithoutContractSettingsTests` (export, then import) | the « kind » column was ignored | it is read, so « Sans contrat » comes back; nothing ignored |

Each old expectation is kept in a comment next to the new one. (Those comments say « 1.68.0 »
because the fix was first written on that branch; the code is the same.)

## Which file was tested (Part 4)

There is one version of the customer's file on this PC (`Downloads\modele_employes.xlsx`).
It is byte-identical to the private copy used for P1. It has 25 titled columns and 5 empty,
untitled ones. It has no columns named Indemnité panier, Indemnité transport, Salaire brut total,
Retenue sécurité sociale or Net à payer. On 1.66.0 it fails for 4 reasons on every row, not 2:
« Masculin / Féminin », « غير محدد » in dependants, « VIR » as the payment mode and
« غير محدد » as the end of a CDD.

So the failure described in the brief, with exactly 2 errors and those 5 named columns, most likely
came from **another file**. No screenshot of that dialog reached this work. That shape is covered by
tests (Masculin/Féminin, empty dependants, the 5 extra columns), but P1 should be re-run on the
customer's actual file as soon as it is supplied.

## Proofs on this build

| # | Proof | Result |
|---|---|---|
| P1 | the customer's file, as it is | 12 of 12 created, 0 refused, 12 active contracts; 20 of 20 identifiers byte-identical to the file |
| P2 | template round trip | 0 errors, 0 values filled in |
| P3 | every sex spelling + nonsense + blanks | every row created; each unsupplied sex is « Homme », listed by row and written on the card |
| P4 | Arabic-only names / mixed | 4 of 4 created and listed / 4 created, only the row with no name in any script refused |
| P5 | headers only, empty, damaged file | one French sentence each, no crash, button enabled |
| P6 | no header row, headers in another order | the mapping panel lets the customer go on |
| P7 | 12 digits beginning with three zeros | kept byte for byte (exact string asserted) |
| P8 | every date format + Excel serial | read, ambiguous ones noted |
| P9 | 300 rows | 2,57 s in all (read + preview 2,23 s, first run including loading the Excel reader), managed memory +12,3 MB, process peak 103 MB. The import runs on the window's thread, as in 1.66.0: the window waits about 2 s on the first 300-row file. On 50 rows it is 0,19 s against 0,25 s in 1.66.0. |
| P10 | release checks | see below |
| P11 | a 1.66.0 database opened by the published 1.66.0, then by 1.66.1 | schema 53 → 53, 21 employees, 22 payslips; employees and payslips identical before and after 1.66.1 opened it; fingerprint `a350e988…` |

A person whose sex was never supplied can be found later: the import report lists the row, and the
employee's card shows « À vérifier » with « Sexe » until the card is saved.

## Release checks (P10), on this build

| Check | Result |
|---|---|
| Build | 0 errors; MSI version 1.66.1+1f8cb78 |
| Full suite | 2 327 passed, 0 failed (1.66.0: 2 308; +19 import and January tests) |
| Screens | 81 passed, 1 skipped |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged |
| Money balance | 0,00 |
| Same month on two copies | identical |
| Nine upgrade paths | all open, schema 53, 36 payslips each |
| Sign-in | 76 of 76, same screens as 1.63.0 and as the published 1.66.0 on every row |
| Menu height and scaling | passed |
| Clicks | passed |
| Speed, same PC, 3 rounds each against the published 1.66.0 | 7,05 s against 7,01 s in all; no action slower |

### Speed row by row (seconds)

| Action | 1.66.0 | 1.66.1 |
|---|---:|---:|
| main window shown | 0.41 | 0.50 |
| open: dashboard | 0.04 | 0.05 |
| open: employee list | 0.16 | 0.14 |
| search employee letter by letter | 0.20 | 0.21 |
| open: attendance | 0.17 | 0.19 |
| open: leave | 0.32 | 0.32 |
| open: advances & loans | 0.30 | 0.27 |
| open: archive | 0.15 | 0.16 |
| open: reports | 0.26 | 0.27 |
| open: CNAS declarations | 0.32 | 0.28 |
| open one employee's card | 0.33 | 0.27 |
| attendance: save one day | 0.02 | 0.03 |
| payroll: open the month window | 0.55 | 0.44 |
| payroll: run the whole month | 1.59 | 1.76 |
| open one payslip | 0.17 | 0.16 |
| batch printing, one month | 1.10 | 1.13 |
| close the month | 0.35 | 0.42 |
| livre de paie, whole year | 0.12 | 0.09 |
| add one employee | 0.21 | 0.18 |
| import 50 employees from Excel | 0.25 | 0.19 |
| **all together** | **7.01** | **7.05** |

The speed tool judges every row « ok »: the differences are within the run-to-run spread.

## Nothing removed

Added: the list of values filled in automatically, the « calculated columns » line, the offer to save
the import report, 3 template columns, and the « À vérifier » box on the employee's card.
**No field, no button and no screen was removed.**
