# OptiPaie PRO 1.61.1 — release checks, run on the file downloaded anonymously (2026-12-10)

Release: https://github.com/gmao4m/optipaie-pro/releases/tag/v1.61.1 (CI run 48624861211, success).
Downloaded without signing in, compared with the checksums GitHub publishes:

| File | sha256 | Same as published |
|---|---|---|
| OptiPaie.PRO.msi (23 687 168 bytes) | 45567d897ab5876d56be4ac338b9c4e0cc9fd16c8ae8e04510ac9c607b53d742 | yes |
| OptiPaie-PRO-Setup.exe | 888c4a8b…cde | yes |
| OptiPaie-PRO-Update.exe | ec44d5b8…7e4 | yes |

Inside the MSI: 34 files, version `1.61.1+7f7b6e8`.

| Check on the downloaded build | Result |
|---|---|
| 22 reference payslips (fingerprint) | identical, `a350e98843f8…dc04` |
| Nine upgrade paths (customers on 1.44.0 → 1.48.0 databases) | all 9: schema → 52, 36 payslips kept, 0 lost, money 120 000 = 120 000 |
| Same month on two copies | identical; same month as 1.54/1.55: identical (18 run, 2 skipped, 0 failed; brut 1 066 000,00, net 820 215,71) |
| Money balance | granted − deducted − remaining − written off = 0,00 |
| Program opens (render smoke test) | passed |

A customer who never switches the online option on:
automated test `Switched_off_nothing_is_written_and_nothing_is_sent` (nothing written, nothing sent) and
`Nobody_asks_the_server_when_nothing_happens`. The lifetime promise is guarded by `LifetimeNeverLocksTests`
and was shown by hand in B6 (`04-journey-1.61.1.md`): with the online subscription expired, then deleted, the program
opened, calculated, printed and saved.

Final full suite on the final code: see the end of this file.

## Final full suite (final code 7f7b6e8, nothing else running), 2026-12-10 21:43–22:06

- Build: 0 errors, 5 warnings (the same old ones: 2 « hides inherited member », 2 DevExpress evaluation notices, 1 Fody).
- OptiPaie.Tests: **2245 passed, 0 failed**, 17 min 55 s.
- OptiPaie.UiTests: **38 passed, 0 failed, 1 skipped**, 4 min 57 s.
- The one test that failed once earlier (`AFullMonth_IsImported_…`) failed only while the machine was busy with a second run; it passes alone and in this full run.
