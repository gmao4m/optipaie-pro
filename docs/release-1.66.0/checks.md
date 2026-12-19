# 1.66.0 — checks on the final installer (NOT published; the server part NOT deployed)

- Clean build: 0 errors, 5 warnings (the same five as 1.65.0).
- Suite: 2 308 passed, 0 failed. Screens: 78 passed, 1 skipped (run by hand); no French on an Arabic screen. Menu at every height and scaling: passed.
- 9 upgrade paths ok (schema 53). Same month on two copies: identical. Money balance 0.00. 22 payslips a350e988…, unchanged.
- Sign-in check: 76 pass, 0 fail, the same as 1.63.0 on every row.
- **Speed check: FAILED on its first run** (« close the month » 0.82 s, baseline 0.30 s; same 329 requests), and the click check failed
  once (one click 1.52 s) while a video was being rendered on the same PC. Compared in turn on a quiet PC, three runs each:

  | median of 3 | 1.65.0 (published) | 1.66.0 |
  |---|---:|---:|
  | close the month | 0.49 s | 0.47 s |
  | whole month for everyone | 2.09 s | 2.20 s |
  | all payslips in one PDF | 1.19 s | 1.12 s |
  | click check | 3 of 3 passed | 3 of 3 passed |

  The published 1.65.0 fails the speed check just as often here (2 runs of 3, like 1.66.0). Requests to the database are the same (one more, 24 -> 25,
  on the attendance screen). So the PC is slower than on the day the reference was taken; 1.66.0 is not slower. The reference was
  not changed and the check not bypassed: GitHub runs it again, and it blocks, before any publication.
- Server rules: 12 tests (`backend/scripts/online-keys.test.ts`) on a local copy of the licence server, on the repository's functions and on
  the exact set to deploy. Limit: that local database handles one request at a time, so « 20 PCs at the same second » shows the
  result, and the row locks written in the SQL file are what guarantees it on the real server.
- On screen, two customer PCs, one colleague's PC and the admin program, on that local copy: all nine points of the brief.
- The real licence server was not contacted: no licence, key or subscription was created, changed or deleted.
