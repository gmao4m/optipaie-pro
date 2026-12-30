# OptiPaie PRO 1.69.1: release checks

**Sign-in check: 76/76, identical to 1.69.0 on every row. Speed: nothing is slower than 1.69.0.**

## What changed
- One fix: when the owner hands a month to an online user (« Confier ce mois »), that user's PC is now told. Before, it kept refusing to run the month it owned.
- Proof on two real PCs through the live server: [MONTH-LEASE-PROOF.md](MONTH-LEASE-PROOF.md).
- No payroll calculation changed. The 22-payslip fingerprint below is the same as 1.69.0, 1.66.2 and earlier.
- No database change. The highest migration is still 0056, the same as 1.69.0.

## Fingerprint device (question from the brief)
- The raw punches are stored in `TimeClockPunches`. That table is not new: migration **0052_TimeClock.sql** (first shipped in 1.58.0) creates it together with TimeClockDevices, TimeClockLinks and TimeClockDays. 1.69.x adds no table, so "no database change" was true.
- Checked on a database made by 1.44.0, which has no TimeClock table at all:
  - 1.69.1 opened it and moved it to schema 56, and the four tables appeared.
  - A ZKTeco USB file (`1_attlog.dat`) with 13 punches was read as ZkAttlog with 0 lines not understood.
  - Saving it recorded 13 punches in TimeClockPunches, including the 1 punch whose number matches nobody (kept, not dropped).
  - There was no crash.

## Release checks (all run on this build, 2026-12-30)
| Check | Result |
|---|---|
| Full test suite | 2 377 passed, 0 failed (226 + 247 + 1 604 + 300) |
| Screens | 83 passed, 1 skipped, 0 failed |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged |
| Money balance | GRANTED - DEDUCTED - REMAINING - WRITTEN OFF = 0.00 |
| Same month on two copies | identical (18 succeeded, 0 failed; brut 1 066 000,00, net 820 215,71) |
| Nine upgrade paths | 9/9 to schema 56, 36 payslips kept each |
| Sign-in check | 76 pass, 0 fail; identical to 1.69.0 on all 76 rows* |
| Speed against 1.69.0 | 20 rows, all ok; total 6.90 s → 7.19 s ([table](speed-1.69.0-vs-1.69.1.md)) |
| Menu at every window height and scaling | passed (29 m 34 s) |
| Clicks | passed |
| Installer | `OptiPaie PRO.msi` 23 887 872 B, version 1.69.1+6e798b8 |

\* Four rows from the very old versions 1.39.0 and 1.40.1 open on the activation screen, where 1.63.0 opened the main window. 1.69.0 does exactly the same. The cause is the old test copies, not this build.

## Customer databases upgraded to 1.69.1
Each one started as a database made by 1.48.0, was opened by the customer's version, then opened by 1.69.1:

| Customer of | Before 1.69.1 | After 1.69.1 | Employees, loans, payslips, leave |
|---|---|---|---|
| 1.66.0 | schema 53, 36 payslips, 1 401 313,92 | schema 56, 36 payslips, 1 401 313,92 | identical (12 / 8 / 36 / 12) |
| 1.66.2 | schema 53, 36 payslips, 1 401 313,92 | schema 56, 36 payslips, 1 401 313,92 | identical (12 / 8 / 36 / 12) |
| 1.69.0 | schema 56, 36 payslips, 1 401 313,92 | schema 56, 36 payslips, 1 401 313,92 | identical (12 / 8 / 36 / 12) |

## Server
- Unchanged by this release. The protection check was rerun on 2026-12-30 before publishing and passed, with its negative control failing as it should.
- Licences 875 and keys 7, before and after.

## Removed
I removed no field, no button and no screen.
