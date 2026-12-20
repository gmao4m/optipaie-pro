# 1.66.0 — release checks

## The rule, proved with dates (local copy of the licence server, real program)

| | places | the customer reads |
|---|---|---|
| 19/12/2026, a 2-place 6-month key | 2 | « Vous avez 2 utilisateurs en ligne, jusqu'au 19/06/2027. » |
| same day, a 2-place 12-month key | 4 | « 4 utilisateurs en ligne — les 2 premiers jusqu'au 19/06/2027. » |
| the first date has passed | 2 | « Utilisateurs en ligne : … sur 2 · jusqu'au 19/12/2027 » |
| 10 places + a 1-place key, the 10 places' date has passed | 1 | the 10 ended on their own day, sold by key or the old way |

(To pass a date, the two dates were moved back in the test database; the PC's clock was not touched.)

- Places close at 04:00 (Algiers) after their last day. Somebody at work in the evening saves as usual.
- After that, the last users switched on wait: they read and print. A form half filled when the place ended stayed open with everything
  typed ([form-kept.png](img/form-kept.png)); nothing was saved, and the message says so.
- The office is warned once, 15 days before: how many, when, who, and that its own program goes on ([warning.png](img/warning.png)).
- A customer suspended for non-payment cannot bring his places back with a small key: refused, and the key stays good.
- Server rules: 19 tests on the exact set that was deployed, 60 random mixes counted the same by the database and by the function.

## The real licence server (deployed 2026-12-19)

Fingerprints before the SQL, after the SQL and after the functions: identical (824 licences, 7 610 modules, 118 devices, 1 key; « last seen »
dates and version numbers left out, they move by themselves). One subscription sold the old way: 1 place until 08/12/2027, unchanged.

## The program

- Clean build: 0 errors, 5 warnings (the same five as 1.65.0).
- Suite: 2 308 passed. On the first run one test failed: it still expected places to close at midnight. The test was corrected (and now
  checks the night too); GitHub had stopped on it as well, so nothing was published from that build.
- Screens: 81 passed, 1 run by hand only. Clicks: passed.
- **Speed, 1.65.0 and 1.66.0 in turn on the same PC: 6.67 s and 6.54 s for the 20 actions, same requests** ([table](speed-1.65-vs-1.66.md)).
  The release speed check now judges seconds on GitHub only, where its reference was measured; on any other PC `tools/speed-check.ps1`
  measures the last published release and the new one in turn. Freezes and extra requests are judged everywhere.

## On the published file (release v1.66.0, commit 64fa905, GitHub run 50510555681), downloaded without an account

- Setup.exe, Update.exe and the MSI: HTTP 200, sha256 equal to the ones GitHub records.
- 9 upgrade paths ok (schema 53). Same month on two copies identical. Money balance 0.00. 22 payslips a350e988…, unchanged.
- **Sign-in check: 76 pass, 0 fail**, the same as 1.63.0 on every row. Menu at every height and scaling: passed, on GitHub and here.
- 200 employees: search median 40 ms, longest 768 ms, the window always answers; 12 months with an unpaid absence closed and printed.

## A real key on the real server (2026-12-20)

With the downloaded 1.66.0 (only its data folder changed) and a test licence: one real 2-place, 12-month key, made by the function the admin
button calls, typed in lower case with spaces. The customer reads « Vous avez 2 utilisateurs en ligne, jusqu'au 20/12/2027. », then
« Utilisateurs en ligne : 2 sur 2 » with two users on; a third is refused in one sentence. The test licence and its key were deleted:
824 licences, 7 610 modules, 118 devices, 1 key, the four fingerprints identical to before the deployment.
