# OptiPaie PRO 1.66.2 — an online user creates employees while the office is closed

Sign-in check: 76 of 76, same screens as 1.63.0 and 1.66.0. Speed: nothing slower than the published 1.66.0 (6,92 s → 7,08 s all together, every row « ok »).

## The incident
An online user (HR manager) importing 11 employees with the administrator's PC off got
« لا يوجد اتصال بجهاز المسؤول… لم يُحفظ شيء ». Since 1.61, attendance, leave and advances already
waited for the office on the « waits for the office » path; new employees were not allowed on it.

## The change (built from the published v1.66.1, no sync work)
- New employees (form or Excel import), with what is created with them (contract, « sans contrat »,
  leave opening, standing primes, « À vérifier » note), now take that same path.
- The online PC shows them at once, can add attendance / leave / advances on them, and reads
  « Nouveaux employés en attente : N. »
- The office enters them once. The same person already there (social security number, then
  name + first name + birth date) is not created a second time and the user is told; the others get
  their final number and every line typed for them follows it.
- Unchanged: changing an EXISTING employee, the month run and anything else still needs the office.
  The online PC needs its own internet: what it adds waits on the server, not on the PC alone.

## Clean build
- Changed files since v1.66.1: 11 (Directory.Build.props, the Arabic notes, SectionGuard, OnlineUi,
  2 string files, EmployeeImportExportService (2 helpers made internal), OnlineLeft, OnlineMember,
  2 test files).
- Highest migration: 0053_EmployeeWithoutContract (same as 1.66.0 and 1.66.1). No server change.
- No sync code, no sync migration and no sync screen is in 1.66.2.
- Tests: 2 329 passed, 0 failed (1.66.1's 2 327 + 2 new). Three older online tests were updated,
  each with its old expectation written beside it: an employee created offline was refused, now waits.

## Proofs (one PC, online server stand-in)
| | Result |
|---|---|
| P1 11 employees imported with the office closed | 11 shown at once, « en attente : 11 »; office opens: 10 created once, 1 already there not created, identifiers byte for byte (12 digits starting with 000 kept) |
| P2 online user with no internet at all | refused, nothing written (the path goes through the server) |
| P3 one by hand + 3 attendance days + 6 000 DA advance | all on the right employee even though the office gave his temporary number to someone else meanwhile; money 0,00 |
| P4 same file twice | second import 0 created, 11 « already present » |
| P5 three restarts of the online PC, two of the office | nothing lost, nothing entered twice |
| P7 release checks on the final build | suite 2 329/0; screens 81; menu ok; clicks ok; speed ok; sign-in 76/76 |
| 22 payslips | a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04 (unchanged) |
| Money balance | 0,00; same month on two copies identical; nine upgrade paths ok |
| P8 a 1.66.0 database → 1.66.2 | schema 53, 21 employees, 22 payslips, hashes identical |

Not proven: two real PCs on two networks (no second machine). 1.67.0 and 1.68.0 stay unpublished;
the 1.68.0 server part stays undeployed. I removed no field, no button and no screen.
