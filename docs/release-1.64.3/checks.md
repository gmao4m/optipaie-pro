# 1.64.3 — release checks

The left menu fits the screen again without being able to loop. The shadows turn off when the PC
has no graphics acceleration. Settings has a « Diagnostic de lenteur » button. A permanent
height-and-scaling check is now a blocking release step.

## The loop on 1.64.0 (MenuLoopSweep, a company with 19 menu entries, every screen pixel 560-1250 units)

The heights below are where this sweep found loops, not every case: whether the menu loops also
depends on the height the window came from.

| scaling | window heights that loop (screen px) | click while looping (median) | click 40 px lower (median) FR / AR |
|---|---|---|---|
| 100 % | 995-996 | 10.1 s FR / 10.2 s AR | 0.25 s / 0.18 s |
| 125 % | 1225-1226 | 10.2 s / 10.3 s | 0.27 s / 0.17 s |
| 150 % | 22 heights between 1495 and 1546 | 10.3 s / 10.3 s | 0.21 s / 0.16 s |
| 175 % | 1762-1763 | 10.3 s / 10.2 s | 0.22 s / 0.17 s |

Click times are capped at 10 s by the harness, so the real wait was longer.

## The permanent check (MenuSettleCheck, category LayoutCheck, its own release step)

It covers every window height from 560 to 1250, one screen pixel at a time when the window opens
and one unit at a time when it is resized, at 100/125/150/175 %, in French and Arabic.

| code | result |
|---|---|
| 1.64.0 (9d9206b) | FAILS in all 8 cases: 34 to 48 heights per case where the menu did not settle |
| 1.64.3 | PASSES in all 8 cases: 0 unsettled, brake never tripped, entries 24-42 px, no section out of reach |

## Release checks

- GitHub run 49981623103: suite, render smoke, speed check, 40-click check, 40-click check without
  graphics acceleration, menu settle check, installer, public download — all green.
- Clean build: 0 errors, 5 warnings (the same as 1.64.2).
- Downloaded anonymously: the checksums of Setup.exe, Update.exe and the MSI equal GitHub's digests.
- The downloaded MSI contains 1.64.3+bd1fd1e.
- 22 reference payslips: fingerprint a350e988… (unchanged).
- 9 upgrade paths: ok.
- Same month on two copies: identical, and equal to 1.54/1.55.
- Money balance: unchanged.
- Sign-in check on the downloaded build: 76 pass, 0 fail, the same as 1.63.0 on every row.
- 200 employees on the downloaded build:
  - 12 months with an unpaid absence: all closed and printed (48 PDFs);
  - totals equal the saved payslips to the dinar.
  - The same step on the 1.64.1 and 1.64.2 downloads had run on a leftover 1.64.0 sandbox
    (a hard-coded box name in the script). Fixed and rerun on 1.64.3.
- Local test-only traps fixed:
  - the demo leave test was date-bound: pending leave falls in next year from mid-December;
  - the 40-click check deleted a database copy that WPF was still re-querying.
- version.json → 1.64.3; the update download hash equals Update.exe.
