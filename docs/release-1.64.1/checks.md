# 1.64.1 — release checks (2026-12-16)

Why: customers said « every click between the sections lags » on 1.64.0. 1.63.1 was served again at 11:47 UTC the
same day while it was investigated.

## The 40 clicks (dashboard, employees, attendance, payroll, advances, leave, reports, round again)

Company with blocking conditions: no CNAS employer number, a month whose close is refused, 50 late evaluations,
15 contracts ending within the month, 12 leave requests waiting, advances running. Time = click until the screen
is drawn and answers again (in-process, Release).

| Build | Size | Language | Click 1 | Click 10 | Click 20 | Click 40 | Grows? |
|---|---|---|---|---|---|---|---|
| 1.64.0 | 200 | FR | 32 ms | 212 ms | 420 ms | 306 ms | no |
| 1.64.0 | 200 | AR | 44 ms | 204 ms | 304 ms | 303 ms | no |
| 1.64.1 | 200 | FR | 59 ms | 469 ms | 630 ms | 352 ms | no (first 8: 439 ms, last 8: 277 ms) |
| 1.64.1 | 200 | AR | 57 ms | 215 ms | 432 ms | 352 ms | no |
| 1.64.1 | 100 | FR | 53 ms | 175 ms | 322 ms | 316 ms | no |
| 1.64.1 | 100 | AR | 124 ms | 168 ms | 433 ms | 232 ms | no |
| 1.64.1 | 50 | FR | 20 ms | 252 ms | 394 ms | 266 ms | no |
| 1.64.1 | 50 | AR | 113 ms | 175 ms | 398 ms | 314 ms | no |

The published programs (1.63.1 and 1.64.0, real exe, 40 clicks by accessibility on a sandbox copy, 50/200,
FR/AR) gave the same picture: no growth, 1.64.0 = 1.63.1 per section.

What runs on every section change (200 employees, median): bell recount 26–46 ms / 14 requests (code identical
in 1.63.1 and 1.64.0); menu fitting 0 ms; the section's own reload 18–119 ms (2 to 207 requests: reports 207,
leave 104, payroll 62); drawing 11–174 ms. The dashboard's figures and « À traiter » are read off the window's
thread.

Not reproduced, so the owner's fallback: « À traiter » shows the approvals only, as in 1.63.1 (BlockersOff in
DashboardViewModel; kept, not deleted). The bell had nothing to revert.

## Checks

| Check | Result |
|---|---|
| Suite | 2283/2283; UI tests 51 passed, 1 skipped (as 1.64.0) |
| Clean build | 0 errors, 5 warnings (2 CS0108, 2 DevExpress DX1000, 1 Fody) — same as 1.64.0; installer exit 0 |
| 22 reference payslips | a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04 (built and downloaded MSI) |
| 9 upgrade paths 1.44.0 → 1.48.0 | all ok, schema 53, 36 payslips (built and downloaded MSI) |
| Sign-in after an update | 76 pass / 0 fail, same as 1.63.0 on every row (built and downloaded MSI) |
| Money balance | same as before (GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0.00) |
| Same month on two copies | identical, and identical to 1.54/1.55 |
| Speed check (GitHub runner) | passed, SPEED_CHECK_ACCEPT not set |
| 40-click check (GitHub runner, new blocking step) | passed |
| 200 employees, downloaded build | search letter by letter 15–401 ms; 12 months with an unpaid absence closed and printed, same to the dinar |

## Published

- v1.64.1, latest; downloaded anonymously, every asset = the sha256 GitHub records:
  - OptiPaie-PRO-Setup.exe 159414892 a403db390463094db832a1d21a1929e23e38c1b69b5663460f62fe04ac08ea62
  - OptiPaie-PRO-Update.exe 38125069 cd54edde1e562ebf4b1a9b0893ddd41b84e8683767cf1c3d333de632cd6dc86b
  - OptiPaie.PRO.msi 23728128 3af9045e28cf5654a6798e9ce3554949149b2b876fc8cf3647bda3e831a17ad8
- Program inside: 1.64.1+efafcc4.
- version.json on main = 1.64.1 (announce run); releases/latest/download → v1.64.1.
