# OptiPaie PRO 1.62.0 — final checks on the installer (2026-12-11, NOT published)

All on copies in the session's scratch folder; the live data folder was never opened.

| Check | Result |
|---|---|
| Clean build (`--no-incremental`, Release) | 0 errors, 5 warnings (the same five as 1.61.2: 2 DevExpress evaluation notices, 2 « hides inherited member », 1 Fody note) |
| Installer | `installer/output/OptiPaie PRO Setup.exe` 159 379 732 bytes · `OptiPaie PRO Update.exe` 38 089 999 · `OptiPaie PRO.msi` 23 691 264 (sha256 ea4d9257…87d7), 34 files, version 1.62.0 |
| 22 reference payslips | recompute-162final.txt sha256 a350e988…0dc04 = the reference |
| Nine upgrade paths (1.44.0 → 1.48.0 databases) | 9/9 ok, schema 52, 36 payslips kept, 0 lost, loans 120 000 = 120 000 |
| Same month on two copies | identical, and identical to 1.54/1.55 |
| Money balance | same as before (docs/release-1.54.0/money-balance.txt) |
| Opens as before after an update (16 old versions × up to 5 states → 1.62.0) | 72 pass, 4 fail (`opens-as-before-after-update.txt`). The 4 fails are 1.39.0/1.40.1 data: the one-time recovery-code notice, and the owner-account window when there is no account. The published 1.61.2 gives exactly the same 4 on the same data, so they are not new. A user whose password was reset with 1.61.x: 1.61.x asks at every opening, 1.62.0 asks right after he types his password (never on a silent reopen), per the earlier « stop throwing my customers out » rule; the mark is kept. |
| Suite | OptiPaie.Tests 2259/2259 · OptiPaie.UiTests 42 passed, 1 skipped (environment-only, pre-existing), 0 failed |
| Licence server | test licence deleted (with its 40 activation lines, 2 test PCs, 2 online members); 823 / 7610 / 107 / 1 with the same four fingerprints; 0 test accounts |

All checks above were run a second time after the last code change (the « must change password » marks fix); the figures are from that run (`final-checks-log.txt`).
