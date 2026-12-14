# 1.64.0 — release checks (2026-12-14)

On the FINAL installer built locally (61fe675) and again on the file DOWNLOADED anonymously from the published
release (9d9206b, `OptiPaie.PRO.msi` sha256 e14e772c…3c905 = the digest GitHub records):

| check | result |
|---|---|
| suite | 2283 / 2283 · UiTests 51 pass, 1 skipped (CI) |
| clean Release build | 0 errors, 5 warnings (the same 5 as 1.63.x: 2 CS0108, 2 DevExpress evaluation, 1 Fody); installer 0 warnings |
| 22 reference payslips | a350e988…dc04 — identical |
| 9 upgrade paths (1.44.0 → 1.48.0) | 9 / 9 ok, schema 53, 36 payslips kept |
| sign-in after an update (16 old versions × states) | 76 pass, 0 fail, same as 1.63.0 on every row |
| money balance | same as before, GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0.00 |
| same month on two copies | identical, and identical to 1.54/1.55 |
| speed check (CI, the baseline machine) | passed |
| Arabic screens (CI, permanent) | 0 French word on 19 sections + 9 dialogs |
| search at 200 employees, downloaded build | 160 keystrokes, median 30 ms, max 310 ms, always responding (1.63.0: frozen 120 s) |
| month close at 200 employees, downloaded build | 12 / 12 months with an unpaid absence closed; livre + IRG/CNAS printed FR + AR (48 PDF), totals = saved payslips to the dinar |

Pictures: `screens-*.png` (French left, Arabic right, 1366×720) and the November livre de paie (200 employees).
