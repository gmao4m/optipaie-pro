# 1.61.2: two real computers, timings

Date: 2026-12-11 (UTC). Test licence only (« TEST CLAUDE 1.61.2 (a supprimer) »); no customer licence was touched.

## The two machines

| | Office | The other person |
|---|---|---|
| Machine | this PC (SURFACE), Windows 11 Pro | a GitHub-hosted Windows computer in Microsoft's data centre (Azure, centralus), Windows Server 2025, a fresh machine for each run |
| Network | the office's own internet line | the data centre's internet, a different country |
| What ran | the 1.61.2 build, real Supabase server | the same 1.61.2 build (tests assembly) driving the real member code against the same server |

The two machines share nothing but the internet and the real server: no shared disk, no LAN.

## What was proved (run 2, 03:42–03:51 UTC, passed)

The full report of the office side is in `10-office-report-run2.txt` (licence id masked). The steps and their times, against the one-machine 1.54.0 baseline:

| Step | Two machines (1.61.2) | One machine (1.54.0) |
|---|---|---|
| The other person joins (types the code, the office allows) | 11.1 s | 9.7 s |
| Connected after « Allow » | 3.1 s | 3.4 s |
| His attendance save goes through the office | 1.07 s | 0.8 s |
| The office sees his day | 9.6 s | 9.1 s |
| His advance arrives at the office | 1.2 s | 1.3 s |
| Office reopened, everything he typed while it was closed is in | 101.6 s | 54.7 s |
| His connection is cut: his section is freed | 19.8 s | 19.9 s |
| He is back | 59.9 s | 60.3 s |
| The office is told the subscription ended | 1.9 s | 0.9 s |
| Subscription renewed: he is back, in his section | 2.96 s | 1.56 s |
| His PC sees the renewal | 54.7 s | 48.4 s |
| A reset closes his copy | 13.6 s | 11.5 s |
| A new PC joins | 9.8 s | — |
| The new PC is connected | 2.2 s | 1.2 s |
| Revoke | 11.1 s | 10.9 s |

While the office was closed, the server held (read by hand): 1 workspace, 1 member, 2 messages, 1 kept row, and 0 readable names or salaries.
None of « SECRETNAME », « BENALI », « SAIDI », « KACI » or « 50000 » was readable in anything either machine sent.

The slower « office reopened » time (101.6 s against 54.7 s) is the wait for the first server check after reopening. Nothing was missing and nothing came twice. The duplicates check found 0 in all three mornings.

Run 1 found a real fault: after a renewal, the other person's PC did not tell the office which section it was in. Run 2 passed after it was fixed: the PC now says where it is as soon as the subscription comes back. A local test now guards it (OnlineLinkTests, « renewed: he goes on »).

## What remains unproven

- **The real program's windows on the second machine.** A second run started the real 1.61.2 program on the cloud machine. It opened the Arabic first screen and pressed « الانضمام إلى شركة » with the code, but the office never received the request (run 48710763236, screenshots kept privately). The cause was not found, so the on-screen journey stays proven on this PC only (`09-arabic-journey-1.61.2.md`). The two-machine proof above drives the same member code, without its windows.
- A real cable pulled out. The cut was simulated by stopping the line.
- A PC going to sleep and waking up.
- Two Windows accounts on one PC.
- Two PCs in the same office on one local network. The second machine was in a data centre, not on the office's network.
