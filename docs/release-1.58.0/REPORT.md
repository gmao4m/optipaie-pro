# OptiPaie PRO 1.58.0 — the device connection, hardened and reporting back

1.58.0 carries 1.56.0 and 1.57.0 (both were local only), so publishing 1.58.0 publishes all three.
Everything below was proven on the ZKTeco **simulator** and a **temporary database**. No real device was used, and the
live data folder was never touched.

## 1. It never hangs, crashes or confuses

- Every device call (search, typed address, read, set the clock, USB file) runs **off the main thread**, under a **hard
  limit**: search 60 s, typed address 35 s, read 150 s, clock 20 s. Inside those limits each variant has 30 s and each
  answer 2.5 s.
- When the hard limit is reached, the call is abandoned: its line is closed and the customer reads one calm sentence.
- **Closing the window** cancels whatever is running and lets go of the device at once. Proof: 31 ms, on a silent
  device that would otherwise have been waited on for 120 s.
- No exception reaches the customer. The screen never shows an error number, an English word or a stack trace; the
  harness checks every text it displays.
- **« Passer par la clé USB » is on every failure screen.** The harness checks the button is visible and is the
  window's own file command, then reads a USB file from that same screen.

The real window, on the simulator misbehaving (`proof-log.txt`, `img/02…08`). For each case: how long until the
customer had an answer, and the longest the window ever paused.

| Device behaviour | Answer after | Window's longest pause | Customer reads (FR) |
|---|---|---|---|
| silence | 0.9 s | 87 ms | another program is using it |
| half a reply | 2.5 s | 125 ms | it answered in a way we don't understand yet |
| garbage | 0.9 s | 125 ms | same |
| reply after 90 seconds | 0.9 s (never waited for) | 93 ms | another program is using it |
| line dropped mid-read | 0.9 s | 115 ms | the line was cut during the read; nothing was saved |
| a different device at the address | 0.07 s | 0 ms | another device answered, not a time clock |
| nothing listening | 0.9 s | 101 ms | it does not answer at this address |

In every case, the USB file was then read from the same screen: 3 people, 3 punches. The Arabic screens are
`img/20-failed-ar.png` and `img/21-usb-worked-ar.png`. In `DeviceHardeningTests`, slow drip, endless data and
close-at-once also come back within their limits.

## 2. The first attempt tries everything and learns

**Eight protocol variants**, in order: TCP then UDP × checksum before / after the reply count × the newer (buffered) /
older (plain) command set. A typed communication code is tried as given, then as 0.

- The first variant that answers properly is **remembered per device**, and tried first next time.
- A search or a typed address only identifies the device, so it tries the four connection variants.
- The variants share a 30-second budget. Meanwhile the customer sees only « Recherche en cours… ».

Proven on the simulator:
- a well-behaved device works on variant 1;
- a device wanting the other framing is found by variant 3;
- an older firmware reads with the plain commands;
- a UDP-only device is read over UDP;
- the communication code works.

Each of those is remembered.

## 3. The report after every attempt

Saved on the customer's PC in `%LocalAppData%\OptiPaie PRO\device-reports` (the last 200 are kept).

What it holds:
- program and Windows versions;
- model, firmware and serial as the device reported them;
- every variant tried, in order, with what came back and how long it took;
- which variant succeeded;
- users and punches read, first and last punch, clock offset;
- for a USB file: its masked name, size, the **shape** of its first line, and whether it was recognised;
- the full technical error detail.

What it never holds: employee names, salaries, amounts, the company name, or anything from the payroll database.
- Device-stored names are masked as the first two letters plus the length (`BE·12`).
- A last net removes any payroll name that might still slip through.

**`DeviceReportPrivacyTests` reads ten generated reports and FAILS on anything that looks like a name or an amount.**
The ten cover a search, a typed address, a read, a clock, a dropped line, garbage, another device, a ZK file, a CSV
and an unreadable file. A planted-leak test proves the detector catches what it should.

Samples: `sample-report-worked.json`, `sample-report-failed.json`.

## 4. Sending, with consent

- After every attempt the window asks: « Envoyer ce rapport technique au support ? Il ne contient aucune donnée de vos
  employés. » with [ Envoyer ] [ Non merci ].
- **Copier le rapport** and **Enregistrer le rapport…** are always there, for WhatsApp.
- Only « Envoyer » sends anything. A failed send says so once and breaks nothing. Pressing « Envoyer » again sends
  nothing more and repeats nothing (proof: 1 send per report, note unchanged).
- A customer who never presses the button: no socket, no fingerprint row, 0 report files, no sender at all
  (`non-user-log.txt`).

## 5. Where the owner reads the attempts

**OptiPaie PRO Admin → 🖐 Rapports pointeuses** (`img/30-admin-device-reports.png`):
- newest first;
- failures in red;
- model, attempt kind, the variant that worked, customer, app version;
- the full detail on the right when a row is clicked.

**The server part is written but NOT deployed:**
- `0010_device_reports.sql` and the `device-report` function;
- the step-by-step guide: `backend/scripts/deploy-device-reports.md`.

The Supabase command-line tool on this PC is signed into another account and is refused by the licence project, so the
owner must sign in and run the guide. Until then:
- a send fails calmly and the report stays on the customer's PC;
- the admin screen says the server part is not installed yet.

## 6. Security hole found and closed (server, not deployed)

The licence tables allowed **every signed-in account** (`authenticated using (true)`). Customers create an account
from the desktop app, so any customer could, with the public key:
- read, change or delete every licence, customer and device;
- generate licences and online seats;
- publish a fake update.

`0011_admin_only_access.sql` limits all of that to the accounts in `admin_users`:
- the public read of updates, used by the desktop update check, is kept;
- the views follow the same rules;
- the four admin functions refuse anyone else;
- it refuses to run while `admin_users` is empty, so the owner cannot lock himself out.

`backend/scripts/rls-check.mjs` replays all eleven migrations on PGlite (Postgres 17). With 0011: 48 / 48 checks pass,
including every action the admin app uses. Without it: 16 failures, which is the hole itself.

## 7. What was not proven

There is no real device here, so the eight variants were only checked against the simulator's reading of the
protocol. The first customers are the real test, and the reports will show exactly what their devices did.

## 8. Final checks

- **Test suite:** 2 238 core tests passed, 0 failed (2 209 before plus 29 new). Window and render tests: 29 passed,
  0 failed (the explicit harnesses are skipped by design). `Release158Proof` passed 2 / 2, and the 1.57.0 proofs
  still pass 2 / 2.
- **Clean build of the whole solution:** 0 errors and the same 5 old warnings as 1.55.0 to 1.57.0, so 0 new. The
  installer's Release build had 0 warnings.
- **Installer:** the release guards passed (dependency closure, native interops, Windows 7 safe, fully offline). The
  program in the MSI reports `1.58.0+<commit>`.
- **The 22 reference payslips:** fingerprint `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`,
  unchanged (`docs/legal-deductions/recompute-158final.txt`).

On the program unpacked from the local MSI:
- **Nine upgrade paths** (1.44.0 → 1.48.0 databases): all nine migrated to schema 52, 36 payslips each, 0 lost,
  0 changed, money 120 000 → 120 000.
- **Same month on two copies:** byte-identical to each other and to 1.54.0 / 1.55.0 (18 succeeded, 2 skipped,
  0 failed; gross 1 066 000.00, net 820 215.71).
- **Money balance:** identical to before; GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0.00.

After publishing, the same nine upgrade paths ran again on the installer downloaded anonymously from the release
(see the publish message).
