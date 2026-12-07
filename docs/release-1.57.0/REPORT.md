# OptiPaie PRO 1.57.0 — the fingerprint device (« Lier une pointeuse »)

**Status: built and verified locally, one local commit, NOT published.**

## The six answers

1. **Wrong automatic matches: 0.** There were 0 of 77 in the name table and 0 of 31 in the simulated month.
2. **Of the 77 names (48 employees, 5 doors):**
   - **35 matched by themselves**: 4 certain and 31 very strong.
   - **42 needed the user**: 24 one-click proposals, all 24 correct, and 18 the user chooses.
   - In the simulated month (31 device users, 30 employees), 28 linked by themselves, 1 was a one-click proposal and 2 were the user's choice.
3. **Cable or WiFi: one route.** The device has a network address either way. Our reader only asks for an address and a port (TCP 4370, with a UDP fallback for older firmware).
4. **Can the library ship legally?** There is no library to ship.
   - The reader is our own C# code, written from public protocol facts (packet layout, command numbers).
   - No ZKTeco DLL, no GPL code and no copied library code is in the installer.
   - The EU Court of Justice (SAS Institute v World Programming, C-406/10) held that a program's functions and data formats are not protected.
   - A lawyer should confirm the Algerian side.
5. **Does reading leave another program untouched?**
   - **On the simulator: yes, proven.**
     - We connect for about one second, read, and let go.
     - Only read commands can be sent: the client refuses every destructive command.
     - A second program holding the device keeps its session.
     - When the device is held, we get one calm sentence and change nothing.
   - **On a real device: not proven by this build.** No real device was available here.
     - The design follows the one-session behaviour seen at a customer's site: the device answered TCP but stayed silent while H-ATTENDENCE was running.
6. **What is proven only against the simulator:** see section 4. In short, everything that talks to a real device over the network.

## 1. Research page (written before building)

**Reading a ZKTeco device**
- The program talks to the device over TCP on port 4370 (older firmware uses UDP).
- Each exchange is a short "connect → read → disconnect".
- **Cable and WiFi are one route for us.** The device just has a network address either way. No source compares the two, but every library only asks for an address and a port.
- Sources: [adrobinoga/zk-protocol](https://github.com/adrobinoga/zk-protocol), [openzk protocol reference](https://kengggg.github.io/openzk/reference/protocol/), [fananimi/pyzk](https://github.com/fananimi/pyzk).

**How many connections at once (the central question)**
- No official ZKTeco document states a number.
- Community evidence agrees with our own earlier field test:
  - [zk-bridge](https://github.com/farzanhossan/zk-bridge): "the K40 handles one client at a time";
  - at a customer's site, the device answered TCP but stayed **silent** while H-ATTENDENCE was running.
- So the design rule is **one client at a time**: connect for about a second, read, disconnect.
  - If the device stays silent, we say "another program is using it now" and offer "retry" or "import from USB".
- ZKTime.Net ([manual](https://www.bezpeka-shop.com/download/manuals/zkteco_zktime-net_user-manual_en.pdf)) and the device's own USB menu both have a **"delete after download"** option. A device log can therefore be empty or start late, and we must say so.

**Finding the device automatically**
- No broadcast search is documented for attendance terminals; the broadcast one is for access panels.
- What works is to scan the PC's own local networks on port 4370 with short timeouts.
- A device that accepts TCP but does not answer is **still listed**, as "busy". The earlier tool called that "no device".

**Libraries and the licence**
- **Official zkemkeeper SDK:** no published redistribution licence, and its [end-user terms](https://zkteco.com/en/notices/END_USER_LICENSE_AGREEMENT_FOR_THIS_SOFTWARE) forbid reverse engineering. Do not ship it.
- **pyzk:** GPL. Do not ship it.
- **Several MIT/ISC JavaScript libraries** ([node-zklib](https://raw.githubusercontent.com/caobo171/node-zklib/master/package.json), [zkteco-js](https://www.npmjs.com/package/zkteco-js)): wrong language for this program.
- **Our approach:** our own C# code, written from the public protocol facts. Nothing needs a licence.

**USB and export files**
- ZKTeco writes `1_attlog.dat` or `<serial>_attlog.dat` (sometimes `.txt`).
  - Tab-separated, no header: user number, date-time, then status columns.
- Older firmware writes `AGL_001.TXT` / `GLOG.TXT` with a header line `No Mchn EnNo Name Mode IOMd DateTime`.
- One tolerant reader handles both.
- Files encrypted on the device ([an F18 option](https://www.manualslib.com/manual/3008180/Zkteco-F18.html?page=58)) cannot be read. We say exactly that.
- Anything else (Excel, CSV, other brands) goes through the column-mapping screen, which is the 1.53.0 employee-import reader.

**Brands in Algeria:** mostly ZKTeco and its rebadged models ([Ouedkniss listing 1](https://www.ouedkniss.com/autre-pointeuse-biometrique-zkteco-uface-800-plus-draria-alger-algerie-d54013319), [listing 2](https://www.ouedkniss.com/reseau-connexion-pointeuse-biometrique-zkteco-ma300-bt-alger-centre-bab-ezzouar-ben-aknoun-cheraga-dely-brahim-algerie-d31827184)), plus some Hikvision. I found no Algerian evidence for Anviz, Suprema or Realand.

**What the old OptiPresence code got wrong, in one line:** its first packet checksum was one the real device ignored, it called a device "not found" whenever the device did not answer, and it kept retrying a second session on a single-session terminal that another program already held. None of its code was reused.

## 2. What was built

**One button.** « Lier une pointeuse » / « ربط جهاز البصمة » sits on the attendance screen header, beside the manual entry. There is no new menu entry and no new section.
- Images: `img/00-attendance-button-fr.png` and `-ar.png`.

The window has four steps. Law 1 is shown at the top of every step, in the customer's language: « Nous ne supprimons et ne modifions rien sur votre pointeuse. Votre programme actuel continue de fonctionner exactement comme avant. »

| Step | What it does | Images |
|---|---|---|
| 1. Pointeuses | Searches the network by itself when nothing is linked yet. Lists model, address and user count. Linking is done once, for ever, and several devices are supported. Typing the address is the fallback only. When nothing is found, it shows exactly 3 causes, each with its answer: USB / retry or USB / type the address. A USB file can also be read here: ZKTeco files with no mapping, anything else through the 1.53.0 column mapping. A file that is not understood says what is wrong and imports nothing. | `01-nothing-found-*`, `02-found-fr`, `03-linked-read-*` |
| 2. Correspondances | Three groups, each with its reason: linked by themselves (L1/L2), proposed with one click (L3), to choose (L4, with the refusal sentence). Plus the ignored list (undoable) and the reverse list of employees with no device user. Per device user: ASSIGN (searchable), CREATE (prefilled employee form, linked on save), IGNORE FOR EVER (undoable), and « Ce n'est pas lui » (remembered for ever; the line goes back to "to choose"). | `04-matching-*` |
| 3. Semaine de travail | One screen: Full / Half / Rest per day with times, a break or a split day, tolerances and the shortest overtime block. Each rule is a setting with a default and one plain line. It also holds a date-range override (Ramadan, summer) and employees with their own hours (night shifts after midnight count for the day they start). Holidays come from the existing list. A change applies from the first open day; a closed month is never touched, and the screen says so. | `05-week-*` |
| 4. Importer | Before the first import, a **dry run of one day with names** is required; nothing is saved. Then the period preview, then « Enregistrer ». | `06-dry-run-*`, `07-preview-*` |

**How punches become days:**
- First punch = arrival, last punch = departure. Late, early and overtime are computed.
- A missing punch is flagged and settled in one click, never invented.
- Two punches less than a minute apart are one event.
- No punch on a working day = absent, flagged. This is a setting.
- Approved leave is never contradicted.
- Rest-day and holiday punches become overtime through the existing mechanism.
- The device clock is checked; « Mettre l'heure à jour » is the only write we ever make.

**How days are written (the SAME attendance records):**
- Importing twice changes nothing.
- A day typed by a person is never overwritten: both are shown and the user chooses per day.
- A day changed by someone after the preview is skipped.
- A closed month is never touched.
- Every punch is kept in our own record (`TimeClockPunches`), so the month survives if someone clears the device. A cleared log gives: "we can read from that day onward; nothing is assumed before".

**The code:**
- Migration `0052_TimeClock.sql` (4 new tables, purely additive): `TimeClockDevices`, `TimeClockLinks`, `TimeClockPunches`, `TimeClockDays`.
- `OptiPaie.Services/TimeClock/`:
  - `ZkProtocol` / `ZkClock` (the reader; a whitelist of read commands, plus SetTime only from the button);
  - `ClockDiscovery`, `ClockFiles`, `NameMatcher`, `PunchDays`, `TimeClockService`.
- Desktop: `TimeClockWindow`, `TimeClockViewModel` and `TimeClockWeekEditor`, plus one command on `AttendanceMatrixViewModel`. There are 144 new FR/AR text keys; both language files hold the same 2 017 keys.

**Two defects the proofs found and fixed in this build:**
- The matcher merged a doubled letter across the space on the device side only.
  - « BRAHIMI IMANE » was therefore only proposed instead of linked.
  - Worse: a device name could have linked by itself to a **different** employee named « BRAHIM Imane », because only that pair would have read as "exact".
  - Both sides are now normalised the same way. When two employees then read the same, the user chooses. New test: `ADoubledLetterAcrossTheSpace_StaysAnExactName`.
- « Ce n'est pas lui » on an automatic link did nothing (the next check linked it again).
  - It is now remembered for ever and sends nothing to that employee. New test: `NotHim_IsRememberedForEver_AndTheUserChoosesInstead`.

## 3. Proofs

**Tests (new, 63):**
- `ZkProtocolTests` (15):
  - checksum and time round trip; record sizes 72/40, 28/16 and 28/8;
  - Law 1: the client refuses destructive commands, and SetClock only runs from the button;
  - comm key; unreachable device; cleared log; chunked large log;
  - a single-session device held by another program, with that program untouched;
  - two-session coexistence; reading after release; discovery free and busy.
- `NameMatchingTests` (9): the 77-name table, zero wrong automatic matches, safety cases, L3 only with exactly one candidate, no duplicate target, learning, re-check of a leaver, the refusal sentence, and the doubled letter.
- `PunchDaysTests` (15), `ClockFilesTests` (9).
- `TimeClockServiceTests` (15):
  - a full month, with idempotence and the payroll summary;
  - missing punch settled; typed day kept; changed after the preview; closed month;
  - cleared log; our own record survives a clear; busy device; two doors;
  - dry run saves nothing; unmatched users; name changed on the device; not him;
  - a non-user; a USB file = the same door.

**The screen proof** (`Release157Proof`, [Explicit], on a temporary database it creates itself, the simulator, FR and AR). Log: `proof-log.txt`.
- **Setup:** 30 employees and one simulated month.
  - The month includes late arrivals, a missing punch, double punches, a night shift (set in the week screen) and a Friday worked.
  - The device clock is 60 minutes off, and 3 device names are not exact.
- **Matching:**
  - 28 linked by themselves, all correct.
  - 1 proposed (BOUDIAF YASSIN → BOUDIAF Yacine).
  - 2 to choose: BENALI M (two Benali) and HADJ AHMED (nobody).
  - « Ce n'est pas lui » was tried and undone.
- **The dry run of 04/11:**
  - 28 employees, 27 days would be written, 1 flagged.
  - Nothing was saved: the 3 rows already there before stayed exactly 3.
- **Preview:**
  - 585 days to write; 1 typed-day conflict; 4 flagged; 2 leave days kept.
  - The message about the clock being off is shown.
  - Before the 1 November holiday was added, the "log starts on 02/11" message showed, which was right. After it was added, it went away, which is also right.
- **Saved and imported again:**
  - Saved: 585 days written, 1 322 punches kept, the typed day kept, the leave kept, the missing punch left as it is.
  - Imported again: 0 days, 0 punches.
  - Device log after both imports: 1 322 punches (never cleared). Refused commands: 0.
- **Payroll** (existing mechanism only):
  - KHELIFI, one day without a punch: « Absence non rémunérée » 1 500,00, net 36 581,60.
  - SAIDI, a Friday worked: « Jour de repos travaillé +100 % » 2 076,96.
  - Others: 45 000,00 unchanged.
  - Payslip PDF: `fiche-khelifi-nov-2026.pdf`. Attendance sheet PDF: `attendance-sheet-nov-2026.pdf`.
  - The dashboard's November payroll total, 1 350 576,96, equals the sum of the 30 payslips.
- **A customer who never presses the button** (`non-user-log.txt`):
  - The app starts and the attendance screen opens.
  - This process's sockets are the same before and after, and none goes to port 4370.
  - The fingerprint tables hold 0 rows, and the import flag is off.

## 4. Proven ONLY against the simulator (said plainly)

The simulator is our own: it speaks the protocol as the public documentation describes it. These points have **not** been checked against a real ZKTeco device in this build:
- that a real firmware accepts our packets, comm key and buffered read, including large logs read in chunks;
- that reading takes about one second on a real device and network;
- what a real device does when ZKTime.Net, ZKBioTime or H-ATTENDENCE holds it. The simulator follows the observed behaviour (TCP accepted, then silence), but we did not run the real programs side by side;
- that the real clock is set correctly by « Mettre l'heure à jour »;
- UTF-8 (Arabic) names on newer firmware, and the 28-byte record names on older firmware;
- the UDP variant on old firmware;
- automatic search on a real office network (multiple adapters, firewalls, VLANs);
- real USB files from a real device. The readers were tested on lines in the documented formats, not on a file taken from a customer's device.

**Before the first customer:** connect to one real device at a customer's site while their program is running, and read once.

## 5. Final checks (on the program unpacked from the final MSI)

- **Installer** (local only, NOT published): `installer\output\OptiPaie PRO Setup.exe`, about 152 MB, plus `OptiPaie PRO.msi` and `OptiPaie PRO Update.exe`.
  - It is built from this very commit, so its checksums cannot be written inside the commit; they are given in the staging message.
  - The release guard passed: 2 embedded payloads, nothing downloaded, so it installs fully offline. The program reports `1.57.0+<commit>`.
- **Clean build of the whole solution:** 0 errors and the same 5 old warnings as 1.55.0 / 1.56.0, so 0 new warnings. The installer's Release build had 0 warnings.
- **Test suite:** 2 238 passed, 0 failed. That is 2 209 core tests (2 146 before, plus 63 new) and 29 window and render tests (one explicit harness skipped by design).
- **The 22 reference payslips:** the fingerprint `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04` is unchanged (`docs/legal-deductions/recompute-157final.txt`).

Every check below ran on the program unpacked from **this** MSI:
- **Nine upgrade paths** (1.44.0 → 1.48.0 databases): all nine opened and migrated to **schema 52**, with 36 payslips each. 0 lost, 0 changed, and the money totals are identical (120 000 → 120 000).
- **Money balance:** identical to 1.54.0 / 1.55.0 / 1.56.0. GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0.00.
- **Same month on two copies:** byte-identical to each other and to 1.54.0 / 1.55.0 (18 succeeded, 2 skipped, 0 failed; gross 1 066 000.00, net 820 215.71).
- **A customer who does not use the feature:**
  - The month above runs on a database that never touched the device: same payslips, same totals, byte for byte.
  - The only visible difference is the one new button.
  - No socket is opened, and no table is filled (`non-user-log.txt`).
  - The migration only adds 4 empty tables.
- **Demo company removal:** the 4 new tables are in the deletion plan. The schema-wide test found this gap during this build; it is fixed.

## 6. Matching table

See `matching-table.md` (77 device names, 48 employees, 5 doors). Levels: L1 4, L2 31, L3 24, L4 18. **Wrong automatic matches: 0.** Wrong L3 proposals: 0.
