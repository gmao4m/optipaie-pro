# OptiraRH PRO 1.69.0 — report (2026-12-29)

**Not proven on real hardware:** T9 (a member away 45 days at 200 employees) was measured on one PC only (« C3 » and P18 in
`docs/sync/PROOFS.md`: incremental catch-up, no repair). T1 to T8 ran on two real machines through the live server.

## Two machines, live server (this PC = office; a Windows machine in a Microsoft data centre = online user)

| | Result |
|---|---|
| T1 + T8 office closed: 50 created, 30 modified, 10 deleted, attendance, leave, advances, contract, equipment, training | 138 saves, 0 refused, applied once, 0 duplicates, the same 48 employees and 30 045 DA on both |
| T2 no internet, 3 restarts | 27 saves delivered once in 13 s, deletions applied as deletions |
| T3 both offline on the same employees | both sets present; different fields both kept; same field: later kept, earlier in history |
| T4 two advance amounts | decision waiting, both values, both authors and times; nothing overwritten; owner's choice reached the member |
| T5 same attendance day on both | 1 row; the member's blank departure did not erase the office's 16:00 |
| T6 real line cut at 30/60/90 % of 601 saves | +600 days, 0 duplicates |
| T7 renewal with 40 waiting | 40 delivered; the member still announces his section afterwards |
| End | 69 employees, 686 days (0 duplicates), 44 545 DA, identical on both PCs |

The two-process run on this PC first found a real defect: one disputed advance held all the member's later work until the
owner decided. Fixed (`OfficeSync.Process`, only saves on the same records wait) before the real run.

## Server
Deployed (migration 0018 + function `online`); 1.66.2 traces old vs new: 499 request pairs, 0 different; rollback tested
first, about 2 minutes; row security check with negative control passed; a 1.66.2 program against the live server: 8/8.
Detail: `SERVER-DEPLOY.md`. Licences 875 and keys 7 before and after.

## Release checks (final build 1.69.0+6247465)
| Check | Result |
|---|---|
| Full suite | 2 376 passed, 0 failed |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04` (unchanged) |
| Money balance | 0,00, same as before |
| Same month on two copies | identical, and identical to 1.54/1.55 |
| Nine upgrade paths (1.44 → 1.48 databases) | all to schema 56, integrity ok, loans/payslips/leave unchanged, backup made |
| A 1.66.0 and a 1.66.2 customer's database | schema 53 → 56, 8 loans, 36 payslips (1 401 313,92 DA), 12 leave balances, identical line for line |
| Sign-in check | 76/76, identical row for row to the published 1.66.2 run the same day (1.39.0 and 1.40.1 now start on activation for both: the old test copies, not 1.69.0) |
| Speed against 1.66.2, same PC, 3 runs each | every action ok; total 7,86 s against 7,30 s (`speed-1.66.2-vs-1.69.0.md`) |
| Screens / menu at every window height and scaling / clicks | 83 passed / passed / passed |

## Other
- Refusals an online user can meet: `REFUSALS.md`. ZKTeco K40: read directly, no connector; steps FR/AR: `POINTEUSE-K40.md`.
- The owner's PC AND every online user's PC need 1.69.0; a PC still on 1.66 keeps working the old way until updated.
- I removed no field, no button and no screen.
