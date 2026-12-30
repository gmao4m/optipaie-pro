# 1.70.0 — the fingerprint window shows everything the device holds

Published and announced on 2026-12-30 (main cbca973).

## Part 1: the punch table
- `TimeClockPunches` is **not new**. Migration `0052_TimeClock.sql` creates it, and that migration first shipped in 1.58.0. 1.70.0 adds **no** migration; the highest is still 0056.
- Proof: a database made by 1.44.0 (no TimeClock tables) was opened by 1.70.0. It reached schema 56 with the 4 TimeClock tables. The device file was read (13 punches, including unknown number 999), and all 13 were kept and shown. An empty period was explained ("the device still holds 13"). Two more pulls kept 0 + 0 more.

## Part 2: her error
- Her exact message was not given in the brief, so it cannot be named line by line.
- In 1.69.1, the read worked. But punches of numbers tied to nobody were skipped silently, and the window showed only the current month. A device with short names (matching nobody) or a wrong clock therefore looked empty.
- 1.70.0 shows every punch the device holds, from the oldest to the newest. Unknown numbers appear as marked rows, a wrong clock is shown in days with a one-click correction, and an empty period explains itself with a « Tout afficher » button.
- Her case was rebuilt as a test: 20 480 punches over 5 months, 16 short names, and the clock 3 days off. The read took 132 ms, the history 737 ms, and nothing was dropped.

## Release checks (run once, on this build)
| check | result |
|---|---|
| full suite | 226 + 247 + 1 606 + 303 = **2 382 passed, 0 failed** |
| screens | 83 passed, 1 skipped |
| 22-payslip fingerprint | `a350e98843f82777be95e4fbe066da2c2b176e099d9c4933ba5e15bda0f0dc04`, **unchanged** |
| money balance | **0,00** (recovery lines 195 000,00 = loan deductions 195 000,00) |
| same month on two copies | identical (18 succeeded, gross 1 066 000,00, net 820 215,71) |
| nine upgrade paths | 9/9 to schema 56, 36 payslips each |
| sign-in check | 76 pass, 0 fail; **76/76 identical to 1.69.1** |
| speed against 1.69.1 | nothing slower; 8,31 s → 7,58 s in all (one row per operation in the release notes) |
| menu height and scaling | passed |
| clicks | passed |
| customers 1.66.2, 1.69.0, 1.69.1 → 1.70.0 | employees, loans, payslips, leave **identical** |
| 1.69.1 customer → the **published** MSI | identical (12 employees, 36 payslips) |

## Published (checked without an account)
- version.json `latest_version` = 1.70.0
- `OptiPaie-PRO-Setup.exe`: 159 602 680 bytes, version 1.70.0.0
- `OptiPaie-PRO-Update.exe`: 38 313 203 bytes, version 1.70.0.0
- `OptiPaie.PRO.msi`: 23 916 544 bytes, 1.70.0+cbca973

## Licences
Before: 875 licences, 7 keys. After: 876 licences, 7 keys. The one extra licence was made by the owner's own separate session (a Multi-sociétés licence), not by this release.

No field, no button and no screen was removed. The left menu was not touched (its labels are back exactly as in 1.69.1).
