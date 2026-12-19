# 1.64.4 — the fingerprint device: release checks

## What was wrong, what it costs, what it does now

Proof company: 30 employees, November 2026, the published 1.64.3 beside 1.64.4, same file, same data.

| case | 1.64.3 | 1.64.4 |
|---|---|---|
| Reference month, nothing wrong | 1 408 punches, 715 days, 2 days of absence, net 1 308 027.92 | identical |
| The device memory was cleared (1-10 Nov read, starts again on the 16th) | 1 208 punches; 251 + 450 days, **100 invented absences**; net 1 193 019.88; one payslip 37 226.50 | 251 + 350 days, 0 invented; net 1 308 027.92; the same payslip 40 548.00; the user is told which days are lost |
| Month-first file, 1-12 Nov | read day-first, spread over **11 months**; 250 days of absence; net 1 003 496.31; one payslip 31 904.66 | read month-first; 313 days, 7 absences; net 1 307 295.62; the same payslip 39 808.73 |
| A name cut by the device (a guard who is not an employee) | linked alone to a near name, 7 days written | proposed, waits for an answer, 0 days written |

## Release checks

- GitHub run 50435182936: suite, render smoke, speed check, 40-click check, 40-click check without graphics
  acceleration, menu settle check, installer, public download: all green.
- Two earlier runs failed and were not bypassed: 50429736358 and 50432181814 ran on a Saturday, a rest day, when the
  attendance rows have no status buttons. A leave-window test and the speed check expected a button. The speed check now
  measures the last working day. The program was not slower.
- Clean build: 0 errors, 5 warnings (the same five as 1.64.3).
- Suite: 2 288 passed, 0 failed; screens: 51 passed, 1 skipped (a proof run by hand).
- Downloaded anonymously: the checksums of Setup.exe, Update.exe and the MSI equal GitHub's digests.
- The downloaded MSI contains 1.64.4+51d0ce9.
- 22 reference payslips: fingerprint a350e988… (unchanged).
- 9 upgrade paths: ok (schema 53, 36 payslips each, money 120 000 = 120 000).
- Same month on two copies: identical, and equal to 1.54/1.55. Money balance: 0.00.
- Sign-in check on the local build of the same sources: 76 pass, 0 fail, the same as 1.63.0 on every row.


## On the published file (downloaded without an account, as a customer)

- Checksums of the installer and of the MSI: equal to the ones GitHub announces.
- 9 upgrade paths on that exact file: ok (schema 53, 36 payslips each, 120 000 = 120 000).
- Same month on two copies: identical. Money balance: 0.00. 22 payslips: a350e988…, unchanged.
- 200 employees, search in the list: 160 keystrokes, median 84 ms, longest 859 ms, the window always answers.
- 12 months with an unpaid absence: all closed and printed (48 PDFs), totals equal to the dinar.
- **Sign-in check, first full run: 75 pass, 1 FAIL.** From 1.44.0, « remembered user with an old password reset »: no window
  seen after 3.4 s (the program was running, its log was normal, Windows recorded no crash). What a customer would have
  seen if it was real: the program starts and no window appears.
  - The same case alone, 10 times on 1.64.4 and 10 times on 1.64.3: the window opened 20 times out of 20.
  - Second full run on the same downloaded file: **76 pass, 0 fail**, the same as 1.63.0 on every row.
  - Cause not proven. The PC was running other checks during the first run. The check now writes what it saw when a window is
    missing, so the next one, if any, can be explained.
- Announced 2026-12-19 and served: version.json says 1.64.4, both download links answer without an account, checksums equal.
