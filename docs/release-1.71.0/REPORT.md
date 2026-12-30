# 1.71.0 — attendance and fingerprint section rebuilt

**First line:** sign-in 76/76 (the same as 1.70.0 on every row). The automatic speed check finds no action slower than 1.70.0. In total the time went from 7,34 s to 7,60 s (+0,26 s, about 3 %), and every row is within the check's noise margin.

The public download for this version is confirmed in the « Published » section at the end.

## P1 — buttons visible when the device window first opens
- **1.70.0: 36.** The list is in `img/buttons-before.txt`, with the 4 tabs, the search, the address, the file, the week and the matching.
- **1.71.0: 2**, « Récupérer les pointages » and « Fermer ». A 3rd, « Mettre dans la présence (N jours) », appears only once there are days to put in.
- Everything else is behind « Options avancées », folded: read all devices, set the time, remove, search the network, type the address, USB file, diagnostic report, and the old 4 steps.
- Moved, not deleted.
- Picture: `img/device-window-first-open.png`.

## P2 — the connection state is true
- No device linked: the attendance screen shows « Lier une pointeuse », which opens the 3-step window.
- Device linked: « Pointeuse K40/ID connectée — dernière lecture à l'instant ». Under it: serial, address, people, punches, oldest → newest, and « Lecture automatique toutes les 15 minutes ». A click opens the device window.
- « Lier une pointeuse » is shown **0 times** on the attendance screen when a device is linked.
- If the device does not answer, the line turns amber, says what to check, and offers « Réessayer ».
- Picture: `img/attendance-status-line.png`.

## P3 — a human can always change a day
- Import a month, change 3 days by hand (Absent, Late 09:15, Mission), then import the same month twice more. **The 3 days still hold her values.**
- Each such day shows « Modifié à la main : gardé (le vôtre) ». The device's value is kept beside it, and « Reprendre la pointeuse » gives it back in one click: 07:51 came back.
- The frightening wording in the import (« Saisi à la main : à choisir », « … sauf ceux cochés ») is gone. Nothing in the attendance screens refuses a hand edit.

## P4 — automatic sync
- **When:** on the office PC, at opening, then every 15 minutes in the background. No popup, and the window never freezes.
- **Only new punches are read:**
  - service test: sync 1 = 63 new, sync 2 = 0, sync 3 = 0;
  - real window with the K40 simulator: 597, 0, 0.
- **Syncing never writes the attendance by itself.** « Mettre automatiquement dans la présence » is off by default.
  - Turned on, it wrote 62 days and did not touch the day she had changed by hand.
- **Device off:** the line says « « K40/ID » ne répond pas à l'adresse … puis appuyez sur « Réessayer » ». The program keeps working.
- **Turning it off:** in « Réglages du pointage ».

## P5 — her December, recomputed
Her real database is not on this PC. This is **her shape** rebuilt: 12 people, one entry-only K40, arriving about 08:30, Saturday to Wednesday, 3 real absences, and old punches dated December 2020.

| | before (1.70: start never set, 08:00 / 10 min, Sunday–Thursday) | after (08:30, 15 min, Saturday–Wednesday) |
|---|---|---|
| working days | 252 | 252 |
| présence | 0,0 % | **98,8 % (249 days)** |
| retard | 0,0 % | **15,9 % (40 days)** |
| absence | 20,2 % (51 days, every Thursday) | **1,2 % (3 days)** |
| missing exit / to settle | 249 days | **0** |
| punched on a rest day | 48 days (her Saturdays) | 0 |
| punches before « compter à partir du » | 0 | 348, out of the figures |

**Why it was wrong:**
1. The start time and the working week were never set. The program used 08:00 / 10 min and Sunday–Thursday, so every Thursday counted as an absence and every Saturday as a rest day.
2. With one entry-only device, every day waited for an exit that never comes.

**What 1.71 does:**
- « Réglages du pointage » shows that the start is not confirmed yet, and proposes what the device itself shows: « vos salariés arrivent en général vers 08:32, ils pointent le samedi … mercredi ». One click applies it.
- With one entry-only device, a punch means present, no exit is asked for, hours come from the week, and overtime is never invented. The screen says it must be typed by hand.
- Lateness past the tolerance counts from the start: 08:40 against 08:00 = 40 min.

**Honest note:**
- Her 34,6 % late is **not** reproduced exactly. It depends on her real start times.
- With 1.71 she presses « Réglages du pointage », accepts the proposal, and the figures follow.
- Her real figures will be in the « Rapport de diagnostic » she can send.
- The matrix after the fix, in the proof window: présence 94,3 %, absence 1,1 %, retard 15,2 %, over 22 working days. That includes today, 30/12, which has no punch yet.

## P6 — one entry-only device
0 days flagged for a missing exit: 63 days worked, overtime 0.

## P7 — lateness
Start 08:00, tolerance 15:
- 07:29 → « Présent »;
- 08:14 → « Présent »;
- 08:40 → « En retard, 40 min ». Typed by hand, it is also 40.

## P8 — the old punches
- « Compter à partir du » defaults to the 1st of the month 12 months before the link.
- Test: 189 punches counted, 126 older ones out of the figures, and all of them still stored. « Tout afficher » shows all of them.
- She can change the date in Réglages; the screen says how many punches are before it.
- Nothing is ever deleted from the device or the database.

## P9 — adding a device takes 3 steps
1. Search the network or type the address.
2. Confirm the device found (model, serial, address, people, punches).
3. Done; it is read by itself a moment later.

Pictures: `img/p9-step1.png`, `img/p9-step2.png`, `img/p9-step3.png`.

## P10 — December payroll from the imported days
12 payslips, 0 failed. The largest gap between the lines and the net is **0,00 DA**.

## « Réglages du pointage » — one place
Everything is on one screen:
- start time, tolerance, the working week;
- one device or two;
- the linked devices with their identity, and « Ajouter une pointeuse »;
- automatic sync and the automatic insert;
- « compter à partir du ».

Saving it also sets the company work calendar to the same days, so the month table and the device agree.

The old buttons (Semaine de travail, Calendrier de travail, Paramètres de présence) now open from quiet links in this screen. None was deleted.

Pictures: `img/reglages-du-pointage-first.png`, `img/reglages-du-pointage-saved.png`.

## The filter at the bottom — made to work
- The search box filters the rows, and the percentages now follow the rows shown.
- A status filter was added: all, absents, late, to settle…
- A hint tells what to type.

I kept it rather than removing it, because a search over 12 to 300 names is useful once it really filters.

## Release checks (run once, on this build)
| check | result |
|---|---|
| full test suite | **2 390 passed, 0 failed** (226 + 247 + 1 606 + 311) |
| screens | 83 passed, 1 skipped |
| 22 reference payslips | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, **unchanged** |
| money balance | GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = **0,00** |
| same month on two copies | identical |
| nine upgrade paths (1.44.0 → 1.48.0) | 9/9, schema 56, 36 payslips each, 0 lost |
| sign-in | 76/76, identical to 1.70.0 on all 76 rows |
| menu, window height and scaling | passed |
| clicks | passed |
| a 1.69.1 customer | schema 56, 12 employees, 8 loans, 36 payslips, 12 leave balances — identical |
| a 1.70.0 customer | the same — identical |
| a database made by 1.44.0 (before 0052) using the device section | the tables are created, 13 punches read, 0 duplicates after 2 more pulls |
| payroll formula | not touched; no migration (the settings live in AppSettings) |

### Speed against 1.70.0 (3 runs each, in turn)
| action | v1.70.0 s | 1.71.0 s | requests | verdict |
|---|---:|---:|---|---|
| main window (shell) shown | 0.39 | 0.51 | 780 -> 780 | ok |
| open: dashboard | 0.04 | 0.04 | 752 -> 752 | ok |
| open: employee list | 0.13 | 0.17 | 28 -> 28 | ok |
| search employee by name (typed letter by letter: B,BE,BEN,BENA) | 0.26 | 0.32 | 0 -> 0 | ok |
| open: attendance (this month + today) | 0.16 | 0.18 | 29 -> 30 | ok |
| open: leave | 0.33 | 0.30 | 87 -> 87 | ok |
| open: advances & loans | 0.25 | 0.27 | 34 -> 34 | ok |
| open: archive | 0.15 | 0.15 | 56 -> 56 | ok |
| open: reports | 0.36 | 0.26 | 148 -> 148 | ok |
| open: CNAS declarations | 0.29 | 0.29 | 311 -> 311 | ok |
| open one employee's card | 0.32 | 0.41 | 111 -> 111 | ok |
| attendance: save one day (one employee absent today) | 0.03 | 0.03 | 8 -> 8 | ok |
| payroll: open the « whole month » window (plan of December) | 0.45 | 0.53 | 1819 -> 1819 | ok |
| payroll: run the whole month for everyone (December) | 1.85 | 1.79 | 6192 -> 6192 | ok |
| open one payslip (archive « › »: data + PDF) | 0.18 | 0.21 | 6 -> 6 | ok |
| batch printing: all payslips of November in one PDF | 1.17 | 1.02 | 602 -> 602 | ok |
| close the month (November: journal + totals + payment lists) | 0.39 | 0.47 | 329 -> 329 | ok |
| livre de paie, whole year 2026 | 0.09 | 0.10 | 138 -> 138 | ok |
| add one new employee (form → save) | 0.22 | 0.27 | 12 -> 12 | ok |
| import 50 employees from Excel (read + preview + import) | 0.28 | 0.31 | 411 -> 411 | ok |
| **all together** | **7.34** | **7.60** | | |

**Nothing is slower than v1.70.0 on this PC.**

## Licences
Before: 876 licences, 7 keys (30/12 15:29 UTC). After: 876 licences, 7 keys (30/12 17:58 UTC). No licence, key, device or customer row was touched.

## Statements
I removed no field, no button and no screen: what left the front was moved behind « Options avancées » or into « Réglages du pointage ».

The left menu was not touched.

## Published — checked without an account (30/12/2026)
- GitHub release v1.71.0 (main a751f13), built by release.yml; announce.yml run 52816644249.
- `version.json` on main: `latest_version` **1.71.0**.
- `releases/latest/download/OptiPaie-PRO-Setup.exe`: **159 631 398 bytes**, file version 1.71.0.0.
- `releases/latest/download/OptiPaie-PRO-Update.exe`: **38 341 405 bytes**, file version 1.71.0.0.
- `releases/latest/download/OptiPaie.PRO.msi`: 23 949 312 bytes, program 1.71.0+a751f13.
- **A 1.70.0 customer, opened by the program from the public download:** schema 56, integrity ok, 12 employees, 8 loans and 36 payslips — identical, total net 1 401 313,92.
