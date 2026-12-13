# OptiPaie PRO 1.63.0 — final checks on the installer (2026-12-13, NOT published)

All on copies in the session's scratch folder; the live data folder was never opened, no licence touched.

| Check | Result |
|---|---|
| Clean build (`--no-incremental`, Release) | 0 errors, 5 warnings (the same five as 1.62.0: 2 DevExpress evaluation notices, 2 « hides inherited member », 1 Fody note) |
| Installer | `installer/output/OptiPaie PRO Setup.exe` 159 392 960 bytes (sha256 55a4274c…d989) · `OptiPaie PRO Update.exe` 38 103 147 (sha256 2d562cb0…a93d) · `OptiPaie PRO.msi` 23 707 648 (sha256 8bf1b8fb…30c2), 34 files, version 1.63.0 |
| 22 reference payslips | recompute-163final.txt sha256 a350e988…0dc04 = the reference |
| Nine upgrade paths (1.44.0 → 1.48.0 databases) | 9/9 ok, schema 53, 36 payslips kept, 0 lost, loans 120 000 = 120 000; every old employee reads « avec contrat » (no row in the new table = with contract) |
| Same month on two copies | identical, and identical to 1.54/1.55 (18 succeeded, 2 skipped, 0 failed; brut 1 066 000,00 · net 820 215,71) |
| Money balance | same as before; GRANTED − DEDUCTED − REMAINING − WRITTEN OFF = 0,00 |
| Opens as before after an update (16 old versions × states → 1.63.0) | 72 pass, 4 fail — the same result as 1.62.0 on every row (`opens-as-before-after-update.txt`); the 4 fails are the known 1.39.0/1.40.1 cases |
| Suite | OptiPaie.Tests 2267/2267 · OptiPaie.UiTests 44 passed, 1 skipped (environment-only, pre-existing), 0 failed |
| « Sans contrat » proofs | `WithoutContractTests` (8) + `Release163WithoutContractTests` (2): figures in `REPORT.md` |

Full log: `final-checks-log.txt`.
