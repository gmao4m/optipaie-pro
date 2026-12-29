# Proofs — 1.68.0, online users offline in both directions

Every proof below ran on copies, on a test company (« ATLAS », invented employees EMP000…), never on a customer database and
never on the live server. The proofs are automated tests: anyone can run them again.

- `tests/OptiPaie.Tests/OfflineSyncProofs.cs`: P1, P3, P5, P6, P12–P18.
- `tests/OptiPaie.Tests/OfflineSyncTests.cs`: P2, P4, P7–P11, the power cut, the same record typed on two PCs.
- `tests/OptiPaie.Tests/OnlineLinkTests.cs` and `OnlineSeatsTests.cs`: the real program objects (`OnlineHost`, `OnlineMember`)
  through the real server logic (`backend/supabase/functions/online/core.ts`, run by node on memory tables).
- `tests/OptiPaie.Tests/OnlineCostTests.cs`: the cost per save.

The proof rig (`SyncRig`) uses the program's own services (`EmployeeService`, `AttendanceService`, `LoanService`, `LeaveService`,
`BatchPayrollService`) on real SQLite files made by the program's migrations. Only the server is a memory relay
(`MemoryRelay`), which can be cut, cut after N saves, or shifted in time.

## The twenty proofs

| # | What was done | Before | After | Result |
|---|---|---|---|---|
| P1 | Office program closed. His PC: 150 attendance days, 50 leave requests, 50 advances, 50 employee edits. Then the office opens. | office: 0 applied | 300 applied, 250 new records (the 50 edits change records), 0 duplicates, money 51 225 = 51 225 (0,00) | PASS |
| P2 | No internet on his PC. 300 operations over 3 program restarts: 120 created, 100 modified (including records created offline), 80 more of which 50 deletes (of records created and corrected offline) and 30 advances. Then the line comes back. | 300 waiting on his PC, office 0 | 300 applied once each; attendance kept 68, deleted (restorable) 50, the 98 corrections present, 0 duplicates, money 65 435 = 65 435 | PASS |
| P3 | Both offline 3 days, same employees: office 8 saves, his PC 8 saves (days, two different fields of one employee, the same « Poste », the same advance with two amounts). | — | 12 days on both PCs; both fields kept; « Poste »: later one wins, earlier in history; the advance: **2 decisions waiting** (11 000 / 13 000, Principal and instalment), office amount untouched until chosen; after the choice both PCs identical | PASS |
| P4 | The same batch sent twice, one save sent five times. | — | 0 duplicate rows | PASS |
| P5 | The office program killed while applying 20 rows, at row 1, row 10 and row 20. | days 0 | after each death: 0 on disk, integrity ok, the cut apply is seen at start; after the restart 20; once more 20 | PASS |
| P6 | The line cut at 30 %, 60 %, 90 % of 300 saves. | — | server kept 90 / 180 / 270 at the cuts; then 300 days, 300 applied, 0 lost, 0 duplicates | PASS |
| P7 | Two PCs change different fields of one employee offline. | — | both fields kept | PASS |
| P8 | Same field, no money. | — | the later one (server order) wins, the earlier in the history | PASS |
| P9 | Two different advance amounts for one employee. | — | a decision with both values and both authors; nothing overwritten | PASS |
| P10 | Delete against edit, both orders. | — | a decision each time, no silent win | PASS |
| P11 | One side simply lacks a row. | — | the other side's row survives | PASS |
| P12 | His clock 3 days ahead, then 3 days behind. | — | difference seen (+72 h, −71 h), warning shown both times; order from the server; the later save wins, history 1 | PASS |
| P13 | Seat ends with 40 saves waiting; renewal with 40 waiting. | 40 / 40 waiting | 40 delivered, 40 delivered; new entry while ended refused (« Ended ») | PASS |
| P14 | (rewritten 2026-12-22, the range rule) His PC on a newer program (1.69.0, a new column) than the office, then the office newer than him. | office days 3; his 6 saves; then office day count 8 on his PC | newer member: what fits flows, what needs the new column waits kept — **office days 3 → 3 (zero written)**, 6 kept waiting, the sentence names « 1.69.0 »; after the office updates: days 8, waiting 0, his pending 0. Newer office: his 5 older saves taken at once; the office's save needing the new column waits on the server — **his days 8 → 8 (zero written)**, his screen says « installez la version 1.69.0 »; after his update everything arrives | PASS |
| P15 | A forced difference (rows changed behind the sync). | — | seen in AttendanceRecords and Employees, mended 2, 1 only on his PC kept and listed, then « identique » | PASS |
| P16 | 200 saves out by USB file, imported twice (three times counting the replay check). | office days 200 before import | imported 200, then 0, then 0; still 200 waiting on his PC after the export; the receipt confirms 200 (again 0); waiting after the receipt 0 | PASS |
| P17 | Two PCs close the same month offline, one with the lease. | — | holder: 5 payslips; the other: 0, refused « la paie de ce mois est confiée à … »; office: 1 payroll, 5 payslips | PASS |
| P18 | 200 employees, 3 online users, one away 30 days with 2 000 saves while the other two and the office work. | office file 776 KB | typing 2 000 offline 6,6 s; **drain 27,8 s in one round**; peak managed memory 45 MB (154 MB when run inside the whole suite); 2 200 applied once, 2 000 days, 0 duplicates, money 0,00, all four PCs identical; office file 4 576 KB, 2 600 KB 31 days later | PASS |
| P19 | Two real machines on different networks. | — | **NOT DONE** — see below | — |
| P21 | (added 2026-12-22, C3) Away 45 days, then 60 days, while the office works (9 edits, 4 deletes) and its 30-day tidy-up empties the bodies of what it already applied (10 emptied). | his 30 days of work waiting | 45 days: caught up in 3 023 ms, 11 rounds, **0 whole copies**, his 30 days arrived, 4 deletes kept as deletes, 1 decision (his edit against an office delete); 60 days: 3 741 ms, 0 whole copies, same result | PASS |
| P22 | (added 2026-12-22, C4) 180-day tidy-up, then the same old USB file imported twice 200 days later. | office: 100 applied, inbox 100 | after: applied 0, inbox 0, « already seen » 100 (48 bytes each); his log 0; old file imported twice: days 100 → 100, 0 duplicates, 0 decisions | PASS |
| P20 | Old customer databases walked forward through every shipped version to this build. | see « Release checks » | see « Release checks » | see below |

Also proved:

| What | Result |
|---|---|
| Power cut while the log line is written (6.2) | the save's data and its log line are one transaction: after the cut 0 records, 0 log lines; the same save works after restarting | PASS |
| The same employee and day typed on two PCs offline (4.1) | 1 row, never 2; the office's note kept (his empty field is not a change); the other status in the history | PASS |
| A PC that vanishes while holding a section (6.7) | `OnlineLinkTests.Without_a_connection…`: the server is told nothing, his cable is cut: the section is freed by itself, the office saves; `A_screen_left_open_frees_its_section`: 5 minutes without a key frees it | PASS |
| Capacity (6.6) | the outbox has no cap that discards; tested at 2 000 in one PC (P18), 300 across 3 restarts (P2) | PASS |
| The real program objects through the real server logic | 76 online and sync tests: office closed, office vanished without a word, no internet, a tampered program refused in words, subscription end and renewal, five users, idle cost | PASS |

## C3 — away more than 30 days

The server keeps every save **until the PC it is meant for has taken it** (`online_changes`, `online_put`); there is no time
limit on the server. The office's 30-day tidy-up only empties the bodies of saves **it has already applied**; what the office sends
to a member is computed again from the office's own data at each round (`OfficeChain`), not read from an emptied body. So a member
away 45 or 60 days catches up normally, without a whole copy (P21). A whole copy (« Réparer ») happens only if the member's copy is
damaged, and is listed and confirmed by the owner.

## C4 — what each save leaves behind

Measured on the P18 office file (200 employees, 2 200 saves, page 4 096 bytes, 0 free pages): 2 666 496 bytes in all.

| Table | Bytes | Rows | Bytes per save | What it is |
|---|---:|---:|---:|---|
| SyncInbox | 782 336 | 2 200 | 356 | each save received, body emptied after 30 days, kept for the order and the reply |
| SyncStamps | 356 352 | 2 600 | 137 | who last changed each field and when (the history behind P8) |
| AttendanceRecords | 323 584 | 2 000 | 162 | the real data — not sync |
| SyncApplied | 282 624 | 2 200 | 128 | « this save was applied once », with its result |
| SyncIdMap | 159 744 | 2 200 | 73 | his record numbers ↔ the office's |

So about 900 bytes per save, of which about 690 are sync bookkeeping. Since 2026-12-22 (`SyncCompact`, migration 0056), after
**180 days** the inbox line and the applied line of a save are replaced by one « already seen » line (`SyncSeen`, WITHOUT ROWID):
**48 bytes per save**. Measured: 2 666 496 → 1 724 416 bytes, SyncSeen 106 496 bytes for 2 200 saves (P22).

Five-year projection, 200 employees, 100 saves a working day, 22 days, 12 months: 132 000 saves. Without the tidy-up: about 119 MB.
With it: about 67 MB, of which about 45 MB sync bookkeeping (the last 180 days in full, the rest at 48 bytes). Under 100 MB.

## P19 — two real machines: done on 2026-12-29 (1.69.0)

The office ran on this PC (`OnlineTwoMachines169.Office169`), the online user on a separate Windows machine in a Microsoft
data centre (`Person169`, Windows NT 10.0.26100, another network and another public address), both talking only through the
**live** server after its 1.69.0 deployment, on a test licence made for the run and deleted after it.

| Step | What happened | Result |
|---|---|---|
| T1 + T8 | Office program **closed**. On the other machine: 50 employees created, 10 deleted, 30 modified, attendance, leave, advances, a contract, equipment, training — 138 saves, none refused. Office opens. | **138 applied once, 0 refused, 0 duplicates**; 48 employees, 30 days, 10 leave, loans 30 045 DA on both; office took 10,8 s after opening |
| T2 | No internet on the other machine, 27 saves over **3 program restarts** (creates, modifies, deletes). Line returns. | **27 delivered once in 13,2 s**; 59 employees, 33 days, loans 31 545 DA on both |
| T3 | **Both offline at once** on the same employees. Both reconnect. | both sets present; BENALI: office's address + his department; KACI: same field, later one kept, earlier in history (1 line) |
| T4 | Two different advance amounts (11 000 office / 13 000 online). | **2 decision lines waiting** (amount, instalment) with both values, both authors, both times; nothing overwritten; his other saves applied meanwhile; after the owner's choice 13 000 on both PCs |
| T5 | SAIDI's same day typed on both, his departure left blank. | **1 row**, 08:00 / 16:00 — the blank did not erase the office's 16:00 |
| T6 | 601 saves, the real line cut at 30, 60 and 90 %. | **+600 days, 0 duplicates** after the three cuts |
| T7 | Licence renewed on the server while **40 saves** wait on the other machine. | **40 delivered**, and the office still sees him in « loans » after the renewal |
| End | | **69 employees, 686 days (0 duplicates), 10 leave, 15 loans = 44 545 DA, identical on both PCs**; server calls: office 123, other machine 46 |

What the run found first, on this PC with the two processes: one disputed advance held **all** of the online user's later work
until the owner decided (T3 never completed). Fixed in `OfficeSync.Process`: only his saves on the same records wait
(`A_decision_holds_only_its_own_record_and_his_other_work_goes_on`); the real run above is on the fixed build.

T9 (45 and 60 days away, 200 employees) is the single-machine measure in « C3 » and P18; it was not repeated across two machines.

## Cost — server events per save (measured on the server logic, 10 saves 2 s apart, then 20 s idle)

| Online users | 1.67.0 calls / messages per save | 1.68.0 calls / messages per save | 1.67.0 $ per million saves | 1.68.0 $ per million saves | Idle 20 s |
|---|---|---|---|---|---|
| 1 | 0 / 8,4 | 1,4 / 3,0 | 21,0 | 10,3 | 0 / 0 both |
| 3 | 0 / 16,4 | 2,5 / 6,4 | 41,0 | 21,0 | 0 / 0 both |
| 5 | 0 / 24,4 | 2,6 / 9,0 | 61,0 | 27,7 | 0 / 0 both |

Prices from Supabase's pages: function calls $2 per million, live messages $2,50 per million, beyond what the plan includes
(Free: 500 000 calls and 2 million messages a month; Pro: 2 million and 5 million).

The first 1.68.0 build cost more per save (3,9 to 7,5 calls added). The fix: saves typed in a burst now leave together, after 3 s
without a new save and at most 10 s after the first (`SyncPace`); « Renvoyer » still leaves at once.

**In dinars, per online user per month**, with 2 000 saves a month (100 a working day) and 1 $ ≈ 135 DZD (a rate to check, not in
the program), each save costing the calls and messages of the table above:

| Online users in the company | 1.67.0 DZD per user per month | 1.68.0 DZD per user per month |
|---|---|---|
| 1 | 5,7 | 2,8 |
| 3 | 11,1 | 5,7 |
| 5 | 16,5 | 7,5 |

Inside the quota the plan includes, 0 DZD for both.

## C7 — speed, one row per action, 50 and 200 employees

**What the 7,36 s figure measured:** the release speed check: the sum of the medians of 20 actions on ONE company of
**100 employees** with a year of use, 1.66.0 and 1.68.0 in turn on this PC, 3 runs. The month run inside it was 1,83 s → 1,77 s.
It is not the 200-employee month run.

**This table:** each version built its own company of 50 and of 200 employees (a year of use, the same fixed random seed),
then 1.66.0 and 1.68.0 ran in turn, 3 rounds × 3 repetitions = 9 measures per cell, median shown. Before each round the
processor had to read under 25 % three times in a row (measured just before the run: 16–36 %). 2026-12-23.

| Action | 50 emp. 1.66.0 | 50 emp. 1.68.0 | 200 emp. 1.66.0 | 200 emp. 1.68.0 |
|---|---|---|---|---|
| services start (database open + checks) | 0,18 s | 0,18 s | 0,16 s | 0,17 s |
| main window (shell) shown | 0,51 s | 0,46 s | 0,43 s | 0,47 s |
| open: dashboard | 0,04 s | 0,03 s | 0,05 s | 0,06 s |
| open: employee list | 0,11 s | 0,14 s | 0,14 s | 0,17 s |
| open: attendance (this month + today) | 0,17 s | 0,16 s | 0,22 s | 0,27 s |
| open: leave | 0,35 s | 0,35 s | 0,36 s | 0,38 s |
| open: advances & loans | 0,27 s | 0,27 s | 0,38 s | 0,33 s |
| open: advances follow-up | 0,16 s | 0,16 s | 0,27 s | 0,27 s |
| open: payroll | 0,15 s | 0,17 s | 0,16 s | 0,17 s |
| open: archive | 0,14 s | 0,14 s | 0,20 s | 0,19 s |
| open: reports | 0,25 s | 0,26 s | 0,37 s | 0,34 s |
| open: CNAS declarations | 0,25 s | 0,30 s | 0,45 s | 0,44 s |
| open: ATS/DRT | 0,29 s | 0,29 s | 0,42 s | 0,44 s |
| open: contracts | 0,32 s | 0,34 s | 0,43 s | 0,41 s |
| open: certificates | 0,27 s | 0,27 s | 0,28 s | 0,29 s |
| open: evaluation | 0,15 s | 0,14 s | 0,19 s | 0,19 s |
| open: training | 0,15 s | 0,14 s | 0,16 s | 0,18 s |
| open: equipment | 0,25 s | 0,24 s | 0,27 s | 0,28 s |
| open: recruitment | 0,09 s | 0,08 s | 0,10 s | 0,10 s |
| open: settings | 0,09 s | 0,13 s | 0,14 s | 0,15 s |
| open: companies | 0,07 s | 0,07 s | 0,10 s | 0,10 s |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | 0,18 s | 0,17 s | 0,24 s | 0,31 s |
| open one employee's card | 0,27 s | 0,28 s | 0,33 s | 0,41 s |
| attendance: switch to another month (November) | 0,05 s | 0,05 s | 0,09 s | 0,10 s |
| attendance: save one day (one employee absent today) | 0,03 s | 0,02 s | 0,02 s | 0,02 s |
| payroll: open the « whole month » window (plan of December) | 0,33 s | 0,31 s | 1,07 s | 1,06 s |
| payroll: run the whole month for everyone (December) | 1,04 s | 1,03 s | 3,69 s | 3,98 s |
| open one payslip (archive « › »: data + PDF) | 0,17 s | 0,16 s | 0,17 s | 0,17 s |
| print one payslip to PDF (Arabic) | 0,18 s | 0,17 s | 0,17 s | 0,17 s |
| batch printing: all payslips of November in one PDF | 0,68 s | 0,73 s | 2,16 s | 2,19 s |
| report: headcount | 0,17 s | 0,18 s | 0,26 s | 0,26 s |
| report: turnover | 0,12 s | 0,14 s | 0,13 s | 0,13 s |
| report: personnel_register | 0,23 s | 0,22 s | 0,31 s | 0,33 s |
| report: attendance | 0,18 s | 0,17 s | 0,25 s | 0,25 s |
| report: leave_liability | 0,16 s | 0,14 s | 0,24 s | 0,22 s |
| report: loans | 0,14 s | 0,15 s | 0,21 s | 0,18 s |
| report: training | 0,11 s | 0,09 s | 0,11 s | 0,10 s |
| report: training_expiry | 0,05 s | 0,04 s | 0,04 s | 0,04 s |
| report: training_cost | 0,14 s | 0,15 s | 0,18 s | 0,18 s |
| report: assets | 0,17 s | 0,18 s | 0,17 s | 0,18 s |
| report: asset_holders | 0,17 s | 0,17 s | 0,19 s | 0,19 s |
| report: evaluations | 0,16 s | 0,17 s | 0,16 s | 0,17 s |
| report: recruitment | 0,05 s | 0,04 s | 0,06 s | 0,05 s |
| report: without_contract | 0,06 s | 0,06 s | 0,07 s | 0,05 s |
| report: das_cacobatph | 0,13 s | 0,13 s | 0,15 s | 0,15 s |
| report: dac_cacobatph | 0,16 s | 0,16 s | 0,17 s | 0,16 s |
| declaration: CNAS readiness check (2026) | 0,06 s | 0,06 s | 0,09 s | 0,09 s |
| declaration: DAC Q4 (Oct-Nov-Dec) | 0,03 s | 0,02 s | 0,05 s | 0,04 s |
| declaration: DAC November (month) | 0,01 s | 0,01 s | 0,02 s | 0,02 s |
| declaration: CNAS movements Q4 | 0,06 s | 0,07 s | 0,22 s | 0,21 s |
| declaration: DAS annual 2026 (data + check) | 0,10 s | 0,10 s | 0,28 s | 0,21 s |
| declaration: ATS/DRT 12-month grid for one employee | 0,05 s | 0,04 s | 0,08 s | 0,08 s |
| declaration: IRG & CNAS month totals (G50 paper) | 0,03 s | 0,04 s | 0,07 s | 0,07 s |
| close the month (November: journal + totals + payment lists) | 0,36 s | 0,35 s | 0,44 s | 0,50 s |
| livre de paie, whole year 2026 | 0,05 s | 0,05 s | 0,16 s | 0,15 s |
| add one new employee (form → save) | 0,24 s | 0,21 s | 0,23 s | 0,24 s |
| import 50 employees from Excel (read + preview + import) | 0,27 s | 0,23 s | 0,18 s | 0,27 s |

Sum of the medians: 50 employees 10,64 s → 10,62 s; **200 employees 17,77 s → 18,32 s (+3 %).**

**What got slower at 200 employees, and why (measured, not guessed):**

- **Month run 3,69 s → 3,98 s** (the 9 measures overlap: 3,30–4,50 s against 3,39–5,19 s). The new program runs 224 more
  statements and opens 447 more connections: for each employee, the pay-month lookup added in 1.67.0 reads the employee again
  to find his company (`PayWindows.OfEmployee`, called by `AttendanceService.GetPaidHours`). Not the sync.
- **Employee list +0,03 s, attendance +0,05 s, employee card +0,08 s, close the month +0,06 s:** 1.67.0's 30-day bin
  (the list empties old bin entries and reads the bin) and pay-period rules read on opening. Not the sync.
- **Search by name 0,24 s → 0,31 s:** no database statement at all in either version (the list is filtered in memory),
  so this is the screen, not the data.
- The 1.68.0 sync code adds nothing measurable for a company without online users.

The 1.67.0 lookup can be given the company it already knows, which removes the 223 reads; not done yet (it changes 1.67.0 too,
and both installers would have to be checked again).

## Release checks

All on the final build `1.68.0+09a00b5` (the staged installer), on copies, 2026-12-22 / 23.

| Check | Number | Result |
|---|---|---|
| Clean build | 0 errors, 5 warnings (the same 5 as 1.66.0 and 1.67.0) | PASS |
| Whole test suite, Release build | 2 356 passed, 0 failed (226 + 230 + 1 600 + 300) | PASS |
| Screens (render smoke, Arabic screens, the new « Synchronisation » window) | 81 passed, 1 skipped (an explicit harness, as before) | PASS |
| Window height and scaling (left menu) | passed | PASS |
| Clicks | passed | PASS |
| 22 reference payslips | fingerprint `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, unchanged | PASS |
| Same month on two copies | identical; identical to 1.54/1.55; 18 computed, 2 skipped, 0 failed; brut 1 066 000,00, net 820 215,71 | PASS |
| Money balance | GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0,00, same as before | PASS |
| Nine upgrade paths (1.44.0, 1.44.1, 1.45.0–1.45.3, 1.46.0, 1.47.0, 1.48.0 → 1.68.0) | schema 44–47 → 56, integrity ok, a backup each time, loans / payslips / leave differences 0 / 0 / 0, net 1 401 313,92 = 1 401 313,92, outstanding 120 000 = 120 000 | PASS |
| Sign-in after an upgrade (16 versions from 1.39.0, every customer state) | 76 of 76 — **correction 2026-12-22:** « same as 1.63.0 on every row » compared only PASS/FAIL. 6 rows (1.39.0 and 1.40.1) ran on empty starting data and showed the activation screen instead of MAIN / SIGN-IN / MAIN. Starting data remade by those two programs themselves; rerun: 6 of 6, MAIN / SIGN-IN / MAIN, as in 1.63.0. The comparison now checks the screens too. Final build: 76 of 76, same screens as 1.63.0 on every row | PASS |
| Speed, 1.66.0 (published) and 1.68.0 in turn, 3 runs each, 20 actions, 100 employees (taken on `bb3290b`; the sync code did not change after) | nothing slower: 7,62 s and 7,36 s all together | PASS |
| Speed check, 100 employees, final build | passed | PASS |

**P20 (existing customers unharmed).** The oldest databases walked forward are those of 1.39.0 and 1.40.1 (sign-in check) and
1.44.0 to 1.48.0 (nine paths), plus the suite's real pre-update databases (schema 32 and 36, 23 and 19 migrations applied).
Every employee, payslip, loan and leave line is the same after the upgrade, and the 22-payslip fingerprint is unchanged.

The old programs used by these checks were rebuilt from their release tags on 2026-12-22, because the copies kept in my work
folder had been wiped on 2026-12-21. The nine old databases were made again by their own versions and are line for line the
same as the original ones.

**Versions that may exchange (changed 2026-12-22, C2).** The first rule (same version only) could stop a whole company because one
PC had not updated: removed. The rule now (`SyncVersions`):

- Any two programs from 1.68.0 on (database version 55 and above) exchange.
- A save from an **older** program is always applied: a newer database has every table and column an older one has.
- A save from a **newer** program is applied when every table and column it names exists here. Only the save that names something
  new waits — kept, never lost, never half-written — and the screen names the version to install. Everything else keeps flowing.
- Below 1.68.0 there is no sync at all (no change log), so nothing to refuse.
- How the late PC gets the update: the update check does not need the sync — it runs at every start and every 24 h, and from
  Paramètres › Vérifier les mises à jour.

Found while proving it: after a program update that adds a column, the office could no longer publish its changes (the comparison
of its two copies needs the same columns). Fixed: the older copy is given the new columns first (`ReplicaCopy.Align`).

**Live server.** Read on 2026-12-22 before and after the work: **825 licences, 5 activation keys**, unchanged. Nothing was written
to the live server; no test key was needed there (the proofs use the server logic on memory tables).

**Installer, staged, NOT published:** `installer/output/OptiPaie PRO Setup.exe`, 159 551 662 bytes; MSI 23 863 296 bytes,
`017c71811ba2753fbfdee84d1607ec1297061cec6776062923cd0c114d2f6826`.
