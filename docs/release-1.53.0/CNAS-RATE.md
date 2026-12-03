# The employer CNAS rate: every place, one source (report only, the rate is NOT decided)

**Your question:** 26 % (what the program applies) or 25,5 % (the sum of the official branch split).
On an assiette of 1 546 000 DA, the half-point difference is 7 730 DA. **The rate is not decided here.** Your accountant decides it.

## What changed in 1.53.0

- **Before:** the program held two employer rates.
  - The payslip engine, month close and every report read `CNAS_EMPLOYER_RATE` (26 %).
  - The DAC screen also compared against a fixed constant of 25,5 % (`OfficialPatronaleRate = 0.255m` in `CnasDeclarationService.cs`).
- **Now:** there is ONE source, the legal parameter `CNAS_EMPLOYER_RATE` in the `LegalParameters` table, read through `IConfigurationService.GetCnasEmployerRate()`.
  - The default is unchanged: **0,26**.
  - The fixed 0,255 constant is gone.
  - The branch split (115 + 12,5 + 110 + 2,5 + 10 + 5 per mille = 25,5 %) stays as a reference marked « à confirmer », shown only on the DAC screen. It is never applied to a payslip.
- **The 22 reference payslips are byte-identical:** each payslip keeps the rate it was computed with (`CnasEmployerRateUsed`).

## Every place, file and line (as of this commit)

| # | Place | File:line | Which rate it uses |
|---|---|---|---|
| 1 | The source: default value when the parameter is missing | `src/OptiPaie.Services/ConfigurationService.cs:22` | `DefaultCnasEmployerRate = 0.26m` |
| 2 | Read for the DAC and the screens | `src/OptiPaie.Services/ConfigurationService.cs:97-101` | parameter `CNAS_EMPLOYER_RATE`, else 0,26 |
| 3 | Read for payroll (the legal snapshot of a run) | `src/OptiPaie.Services/ConfigurationService.cs:126` | same parameter |
| 4 | The database value (seeded at installation) | `src/OptiPaie.Data/Sql/Migrations/0002_SeedReferenceData.sql:39` | `'CNAS_EMPLOYER_RATE', '0.26'`, valid from 01/01/2026 |
| 5 | The key name | `src/OptiPaie.Common/Constants/LegalParameterKeys.cs:14` | — |
| 6 | Payslip computation | `src/OptiPaie.PayrollEngine/Rules/CnasRule.cs:22` | `legal.CnasEmployerRate` (from 3) |
| 7 | Frozen on each payslip | `src/OptiPaie.Core/Entities/Payslip.cs:51`, written by `PayslipFactory.cs:45`, `PayrollService.cs:463`, `PayslipRevisionService.cs:146` | the rate of the run |
| 8 | Month close (journal, totals) | `src/OptiPaie.Services/MonthCloseService.cs:357` | the rate frozen on the payslips (7) |
| 9 | DAC: applied rate | `src/OptiPaie.Services/CnasDeclarationService.cs:186` | (2) |
| 10 | DAC: the « official » comparison rate | `src/OptiPaie.Services/CnasDeclarationService.cs:197` | **was 0,255 fixed; now (2)** |
| 11 | DAC: reference branch split (display only) | `src/OptiPaie.Services/CnasDeclarationService.cs:32-40` | adds up to 25,5 % (documentary) |
| 12 | DAC figures and gap | `src/OptiPaie.Core/Dtos/CnasDacReport.cs:57, 69, 78, 81` | (9) and (10). With one source the gap is 0 and the gap block stays hidden |
| 13 | DAC screen | `src/OptiPaie.Desktop/ViewModels/CnasDacViewModel.cs:245, 265, 290` | (9)/(10); the split's rounding check only when the split equals the rate |
| 14 | DAC PDF | `src/OptiPaie.Desktop/Documents/CnasDacDocument.cs:86` | prints (9) |
| 15 | Diagnostic window | `src/OptiPaie.App/Diagnostic/DiagnosticForm.cs:84` | (3) |
| 16 | Explanatory text | `Strings.resx:439` (`Cnas_Dac_GapHint`) | mentions 26 % vs 25 % + 0,5 % (shown only when a gap exists) |

## To change it once the accountant answers

- There is **no field on the screens** for the employer rate today. Paramètres shows only the employee rate.
- The change is one value: the `CNAS_EMPLOYER_RATE` row in `LegalParameters`, a new row with its effective date (the table is dated).
- Every place above follows it. Payslips already saved keep their own rate.
- Adding a screen field is one step, once the rate is known. It was not done here because your brief said to report only.
