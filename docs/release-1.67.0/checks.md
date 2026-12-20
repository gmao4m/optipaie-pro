# 1.67.0 — proofs and release checks

Everything below was done on copies, in a sandbox. All names and figures are invented data.

## Deleting

**What blocked a delete before: 11 refusals, all because of data** (1 for a payslip, 10 for other history). Left: 0.
The role (Administrator, Human resources) only decides who sees the button, as before.

| Real program, 5 test employees | before | with them | deleted in one action | restored |
|---|---:|---:|---:|---:|
| AttendanceRecords | 8100 | 8101 | 8100 | 8101 |
| Employees | 30 | 35 | 30 | 35 |
| EmploymentContracts | 30 | 35 | 30 | 35 |
| LoanMovements | 200 | 201 | 200 | 201 |
| Loans | 64 | 65 | 64 | 65 |
| Payslips | 360 | 361 | 360 | 361 |
| EmployeeBin | 0 | 0 | 5 | 0 |
| AuditLog | 213 | 214 | 214 | 219 |
| the other 42 tables | same | same | same | same |

The journal keeps one line that is not about them, and gains one line per employee brought back. Every other table after the delete is
identical, line by line, to what it was before; after the restore, identical to what it was before the delete.

One employee with everything (contract, 5 days, an advance, a payslip, a certificate, leave, equipment, evaluation, training, device): every
table back to its count from before he existed (`EmployeeEraseTests`). One thing differs: the computer he held is free again, with today's
« changed on » date.

**A closed month** (November 2026, real program). Deleted: one test employee with a payslip, and one employee paid for 12 months.

| | payslips | gross | CNAS | IRG | net |
|---|---:|---:|---:|---:|---:|
| before | 31 | 3 358 900,00 | 302 301,00 | 614 132,00 | 2 385 267,00 |
| the two deleted | 2 | 193 000,00 | 17 370,00 | 33 605,90 | 142 024,10 |
| after | 29 | 3 165 900,00 | 284 931,00 | 580 526,10 | 2 243 242,90 |

« Les totaux correspondent exactement aux bulletins enregistrés ». No loan line left without an owner.

**« Fin de contrat »** is unchanged: date, notice, reason, then the question about money still owed. End-of-service paper for an employee who
owed 28 800: leave 171 166,67, loan kept 28 800, net 142 366,67, owes 0,00. All loans: granted 867 000 = deducted 838 200 + 28 800, left 0,00.

## The pay period

Declared in the month the period ENDS (default); the other answer, the month it STARTS, is beside the setting. A question for the accountant.

**The switch, a company of 31 people paid**

| declared in | days paid | days | payslips | gross | CNAS | IRG | net |
|---|---|---:|---:|---:|---:|---:|---:|
| 11/2026 | 01/11 – 30/11 | 30 | 31 | 3 358 900,00 | 302 301,00 | 614 132,00 | 2 385 267,00 |
| 12/2026 (passage) | 01/12 – 14/12 | 14 | 31 | 1 562 466,67 | 140 622,00 | 164 230,01 | 1 208 414,66 |
| 01/2027 | 15/12 – 14/01 | 31 | 31 | 3 391 411,98 | 305 227,08 | 623 249,60 | 2 450 735,30 |

75 days from 01/11/2026 to 14/01/2027: 0 paid twice, 0 forgotten. 3 158 changes drawn at random (913 546 days): 0 twice, 0 forgotten.

**One full period, 15/12 – 14/01, salary 120 000**: 29 days of 31, absence 2 days − 7 741,94, overtime + 4 153,92, gross 116 411,98,
CNAS 10 477,08, IRG 21 679,00, advance 5 000,00, **net 79 255,90**.

## What follows the period, and what does not

- Follows it: attendance and its sheets, absences, late arrivals, overtime, rest days, leave taken, advances, instalments, the daily rate,
  the proration, standing primes, the payslip, the month run, the employee's record, the dashboard's pulse lines.
- Stays by calendar month: CNAS (DAC, DAS, movements, ATS), IRG, the livre de paie, the month close, payment lists, leave earned.

## Screens

French and Arabic, 1366 × 768 and 125 %: no cut or overlapping text on the 13 screens touched (pictures in this folder). At 125 % the left
menu, untouched and as before, scrolls and shortens one long name.

## Release checks on the final installer

Built from commit 31344e8, 20/12/2026. `OptiPaie PRO Setup.exe`: 159 486 904 bytes. MSI: 23 801 856 bytes, sha256 `ddc40bca6875f4f71a0a8e3ca287648e1206dbff7df194c5f6d44b4707f0c36e`.

| check | result |
|---|---|
| clean build | 0 errors, 5 warnings (the same five as 1.66.0) |
| test suite | 2 328 passed, 0 failed (1.66.0: 2 308) |
| screens | 81 passed, 0 failed, 1 not run (it is for use by hand) |
| 22 reference payslips | fingerprint `a350e988…`, unchanged |
| nine upgrade paths (1.44.0 to 1.48.0) | all nine pass |
| same month on two copies | identical: 18 payslips, gross 1 066 000,00, net 820 215,71 |
| money balance | granted − deducted − remaining − written off = 0,00 |
| sign-in | 76 passed, 0 failed |
| menu at every height and scaling | passed |
| clicks | passed |
| speed, 1.66.0 and 1.67.0 in turn, 3 runs each, 20 actions | nothing slower: 6,86 s and 6,90 s all together |

The sign-in check ran with the licence server unreachable on purpose, so that no real licence is touched.
