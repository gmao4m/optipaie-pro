# OptiPaie PRO 1.63.0 — final checks (2026-12-13)

**Sign-in check after an update: 76 pass, 0 fail. No version fails.** (16 old versions × their states → 1.63.0,
`opens-as-before-after-update.txt`). Before this release 1.39.0 and 1.40.1 failed 4 rows: see the end of that file.

All on copies in the session's scratch folder; the live data folder was never opened, no licence touched.

## On the locally built installer (code of commit 33348b9)

| Check | Result |
|---|---|
| Clean build (`--no-incremental`, Release) | 0 errors, 5 warnings (the same five as 1.62.0: 2 DevExpress evaluation notices, 2 « hides inherited member », 1 Fody note) |
| Installer | `OptiPaie PRO Setup.exe` 159 396 994 bytes (sha256 5d2f9d48…c890) · `OptiPaie PRO Update.exe` 38 107 733 (9d9ed758…b7c2) · `OptiPaie PRO.msi` 23 711 744 (89f2538a…8919), 34 files, version 1.63.0 |
| 22 reference payslips | recompute-163final.txt sha256 a350e988…0dc04 = the reference |
| Nine upgrade paths (1.44.0 → 1.48.0 databases) | 9/9 ok, schema 53, 36 payslips kept, 0 lost, loans 120 000 = 120 000; every old employee reads « avec contrat » |
| Same month on two copies | identical, and identical to 1.54/1.55 (18 succeeded, 2 skipped, 0 failed; brut 1 066 000,00 · net 820 215,71) |
| Money balance | same as before; GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0,00 |
| Sign-in check | 76 pass, 0 fail |
| Suite | OptiPaie.Tests 2274/2274 · OptiPaie.UiTests 44 passed, 1 skipped (environment-only, pre-existing), 0 failed |
| « Sans contrat » proofs | `WithoutContractTests` (8) + `WithoutContractSettingsTests` (7) + `Release163WithoutContractTests` (2) |

## On the PUBLISHED file, downloaded anonymously

See `published-check.txt` (download without any account, sha256 vs GitHub's record, then the same checks on that
exact MSI).

Full local log: `final-checks-log.txt`.
